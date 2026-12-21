using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using YTPlayer.Utils;

namespace YTPlayer.Core.ListenTogether
{
    public sealed class ListenTogetherLocalState
    {
        public ListenTogetherPlaybackSnapshot Playback { get; set; } = new ListenTogetherPlaybackSnapshot();
        public string[] Queue { get; set; } = Array.Empty<string>();
        public string PlayMode { get; set; } = "ORDER_LOOP";
        public bool StopAtEnd { get; set; }
        public string[] Insertions { get; set; } = Array.Empty<string>();
        public int InsertionIndex { get; set; } = -1;
        public long? SeekVersion { get; set; }
        public long PlayPauseVersion { get; set; }
        public bool IsChangingPlayback { get; set; }
    }

    public sealed class ListenTogetherRemoteState
    {
        public ListenTogetherPlaybackSnapshot? Playback { get; set; }
        public string[]? Queue { get; set; }
        public string? PlayMode { get; set; }
        public bool StopAtEnd { get; set; }
        public string[]? Insertions { get; set; }
        public int InsertionIndex { get; set; } = -1;
        public bool StartsQueue { get; set; }
        public bool QueueCompleted { get; set; }
    }

    public sealed class ListenTogetherRoomClosedException : Exception
    {
        public ListenTogetherRoomClosedException() : base(L.T("The Listen Together room has ended or this account left the room on another device.")) { }
    }

    /// <summary>A local user action superseded an asynchronous remote playback update.</summary>
    public sealed class ListenTogetherLocalChangeException : OperationCanceledException { }

    /// <summary>
    /// One serialized room session. The caller owns cancellation and pacing.
    /// The official playlist snapshot carries both playCommand and versioned queue; no local HTTP server is used.
    /// Callbacks resume on the caller's synchronization context so playback stays on the UI thread.
    /// </summary>
    public sealed class ListenTogetherSession
    {
        // Older peers seek exactly to the decoder's end if a playing seek
        // arrives late. Give them a playable tail covering an active poll and
        // network transit. Current peers undo this offset before extrapolation.
        private const long TailSeekOffsetMs = 2500;
        private readonly ListenTogetherApi _api;
        private readonly string _userId;
        private readonly Func<long> _now;
        private string[] _queue = Array.Empty<string>();
        private string? _mode;
        // Room snapshots can contain the playing ID separately from the playlist.
        // Compare edits against the actual local list, not a synthesized wire list.
        private string[] _localQueue = Array.Empty<string>();
        private string _localMode = "ORDER_LOOP";
        private bool _stopAtEnd;
        private string[] _insertions = Array.Empty<string>();
        private int _insertionIndex = -1;
        private int? _unconfirmedAppendStart;
        private string? _transportAnchor;
        private ListenTogetherRevision _revisions = new();
        private readonly SemaphoreSlim _wake = new(0, 1);
        private long _selection;
        private long _sentSelection;
        private ListenTogetherPlaybackSnapshot? _stoppedAt;
        private bool _stopPending;
        private ListenTogetherPlaybackSnapshot? _lastLocal;
        private long _lastSentSeq;
        private long _serverSeq;
        private long _clockOffset;
        private long _nextHeartbeat;
        private long _nextStatus;
        private long _membershipGraceUntil;
        private bool _membershipConfirmed;
        private bool _hasServerClock;
        private bool _receivedPlayback;
        private long? _lastSeekVersion;
        private long _lastPlayPauseVersion;
        private long _nextCorrection;
        private long _awaitingTrackUntil;
        private ListenTogetherPlaybackSnapshot? _followerEnd;
        private long _recentActivityUntil;

        public ListenTogetherSession(ListenTogetherApi api, string userId, Func<long>? now = null)
        {
            _api = api;
            if (!ListenTogetherInvitation.IsSongId(userId)) throw new InvalidOperationException(L.T("Sign in to NetEase Cloud Music first."));
            _userId = userId;
            _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        public string RoomId { get; private set; } = "";
        public string UserId => _userId;
        public bool IsHost { get; private set; }
        public bool IsActive => RoomId.Length > 0;
        private volatile bool _isPlaybackOwner;
        public bool IsPlaybackOwner { get => _isPlaybackOwner; private set => _isPlaybackOwner = value; }
        public bool HasPeer { get; private set; }
        internal bool IsStopped => _stoppedAt != null;
        private bool HasLocalSelection => _sentSelection != _selection;

        // Membership and playlist control are independent. Only an explicit
        // selection starts a new context, including reselecting the exact same IDs.
        internal void BeginLocalQueue()
        {
            _selection++;
            _followerEnd = null;
            _awaitingTrackUntil = 0;
            IsPlaybackOwner = true;
            _stoppedAt = null;
            _stopPending = false;
            RequestSync();
        }

        internal void CompleteSequentialQueue(string? lastSongId)
        {
            if (!IsPlaybackOwner || !IsReady) return;
            string? id = ListenTogetherInvitation.IsSongId(lastSongId) ? lastSongId : _lastLocal?.SongId;
            if (!ListenTogetherInvitation.IsSongId(id)) return;
            _stoppedAt = new ListenTogetherPlaybackSnapshot { SongId = id!, UpdatedUnixMilliseconds = _now() };
            _stopPending = true;
            RequestSync();
        }

        internal void RequestSync()
        {
            try { _wake.Release(); }
            catch (SemaphoreFullException) { } // coalesce keys, seeks and track events
        }

        [System.Diagnostics.Conditional("DEBUG")]
        private static void TraceSync(string message) =>
            DebugLogger.Log(DebugLogger.LogLevel.Info, "ListenTogether", message);

        internal void AwaitOwnerTransition(string songId, double duration)
        {
            // BASS may release the stream before the coalesced seek is sent.
            // Remember the real endpoint, but never infer a user seek from EOF.
            if (!IsReady || IsPlaybackOwner || !ListenTogetherInvitation.IsSongId(songId)) return;
            _followerEnd = new ListenTogetherPlaybackSnapshot
            {
                SongId = songId, IsPlaying = true, UpdatedUnixMilliseconds = _now(),
                PositionSeconds = double.IsFinite(duration) ? Math.Max(0, duration) : 0
            };
            TraceSync($"Waiting at EOF: position={_followerEnd.PositionSeconds:F2}, insertion={_insertionIndex}/{_insertions.Length}");
            _awaitingTrackUntil = _now() + 3000;
            RequestSync();
        }

        internal async Task WaitForSyncAsync(ListenTogetherSyncHealth health, bool playing, CancellationToken token)
        {
            long now = _now();
            bool waiting = now < _awaitingTrackUntil;
            int delay = health.DelayFor(HasPeer && (playing || waiting || now < _recentActivityUntil), waiting);
            if (health.IsBackingOff)
            {
                await Task.Delay(delay, token);
                _wake.Wait(0);
            }
            else if (await _wake.WaitAsync(delay, token))
            {
                // Let the UI commit its change before sampling. A burst of key
                // repeats produces one serialized read, not parallel HTTP calls.
                await Task.Delay(150, token);
                _wake.Wait(0);
            }
        }

        public bool IsReady { get; private set; }
        private Func<string> _statusText = () => L.T("Not in a room");
        public string StatusText => _statusText();
        public string InviteUrl(string songId) => new ListenTogetherInvitation(RoomId, _userId, songId).ToString();

        public async Task StartAsync(ListenTogetherInvitation? invitation, Func<ListenTogetherLocalState> capture,
            Func<ListenTogetherRemoteState, CancellationToken, Task> apply, CancellationToken token)
        {
            if (IsActive) throw new InvalidOperationException(L.T("Leave the current Listen Together room first."));
            var status = await _api.StatusAsync(token);
            token.ThrowIfCancellationRequested();
            if (status.Value<bool?>("inRoom") == true)
                throw new InvalidOperationException(L.T("You’re already in a room. Leave it in the original app before starting or joining another."));

            _localQueue = _queue = Array.Empty<string>();
            _mode = null;
            _localMode = "ORDER_LOOP";
            _revisions = new ListenTogetherRevision();
            _insertions = Array.Empty<string>();
            _insertionIndex = -1;
            _unconfirmedAppendStart = null;
            _transportAnchor = null;
            _selection = _sentSelection = 0;
            _stoppedAt = null;
            _stopAtEnd = _stopPending = false;
            _lastLocal = _followerEnd = null;
            _lastSeekVersion = null;
            _lastPlayPauseVersion = 0;
            _lastSentSeq = _serverSeq = _nextHeartbeat = _nextCorrection = 0;
            _receivedPlayback = _hasServerClock = IsReady = false;
            _clockOffset = _awaitingTrackUntil = _recentActivityUntil = 0;

            IsPlaybackOwner = IsHost = invitation == null;
            HasPeer = !IsHost;
            if (invitation == null)
            {
                if (capture().IsChangingPlayback)
                    throw new InvalidOperationException(L.T("Wait for the current track change or seek to finish before creating a room."));
                if (!ListenTogetherInvitation.IsSongId(capture().Playback.SongId))
                    throw new InvalidOperationException(L.T("Select an online NetEase Cloud Music song before creating a room."));
                JObject created = await _api.CreateAsync(token);
                RoomId = created["roomInfo"]?.Value<string>("roomId") ?? "";
                if (!IsActive) throw new InvalidOperationException(L.T("Cannot start Listen Together because the service did not return a room ID."));
            }
            else
            {
                JObject check = await _api.CheckAsync(invitation.RoomId, token);
                if (check.Value<bool?>("joinable") == false)
                    throw new InvalidOperationException(check.Value<string>("copywriting") ?? L.T("This invitation has expired or the room cannot be joined."));
                await _api.JoinAsync(invitation.RoomId, invitation.InviterId, token);
                RoomId = invitation.RoomId;
            }

            token.ThrowIfCancellationRequested();
            _nextStatus = _now() + 2000;
            _membershipGraceUntil = _now() + 15000;
            _membershipConfirmed = false;
            _statusText = () => IsHost ? L.T("Listen Together room created. Waiting for others to join.") : L.T("Joined the room. Waiting for playback status.");
            if (IsHost)
            {
                var local = capture();
                await HeartbeatAsync(local.Playback, token);
                await PublishQueueAsync(local, newSelection: true, token);
                await PublishPlaybackAsync(local.Playback, "PLAY", CurrentFlags(local) | ListenTogetherFlags.NewSelection, token);
                _insertionIndex = local.InsertionIndex;
                _lastLocal = local.Playback;
                _lastSeekVersion = local.SeekVersion;
                _lastPlayPauseVersion = local.PlayPauseVersion;
                _receivedPlayback = true;
            }
            else
            {
                // The heartbeat endpoint rejects songId=-1. Load the room's current
                // song before reporting playback; never report the guest's unrelated local song.
                try { await ReceiveAsync(capture, apply, token); }
                catch (ListenTogetherCachePendingException) when (!token.IsCancellationRequested)
                {
                    // Membership already succeeded. Let the regular loop retry
                    // this snapshot without leaving and rejoining the room.
                }
                if (_receivedPlayback) await HeartbeatAsync(capture().Playback, token);
            }
            IsReady = true;
            if (!IsHost && _receivedPlayback) _statusText = () => L.T("Joined the room. Playback is in sync.");
        }

        public async Task TickAsync(Func<ListenTogetherLocalState> capture,
            Func<ListenTogetherRemoteState, CancellationToken, Task> apply, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!IsActive) return;
            // Check membership even when a closed room's playlist endpoint starts failing.
            if (_now() >= _nextStatus)
            {
                _nextStatus = _now() + 5000;
                var status = await _api.StatusAsync(token);
                token.ThrowIfCancellationRequested();
                bool inRoom = status.Value<bool>("inRoom");
                if ((!inRoom && (_membershipConfirmed || _now() >= _membershipGraceUntil)) ||
                    (inRoom && status["roomInfo"]?.Value<string>("roomId") is string current && current != RoomId))
                    throw new ListenTogetherRoomClosedException();
                if (inRoom)
                {
                    _membershipConfirmed = true;
                    int members = (status["roomInfo"]?["roomUsers"] as JArray)?.Count ?? 1;
                    HasPeer = members > 1;
                    _statusText = () => members > 1 ? L.F($"Connected to Listen Together. Participants: {members}.") : L.T("Connected to the room. Waiting for others to join.");
                }
            }
            if (capture().IsChangingPlayback)
            {
                if (_now() >= _nextHeartbeat && _lastLocal != null) await HeartbeatAsync(_lastLocal, token);
                return;
            }
            await ReceiveAsync(capture, apply, token);
            token.ThrowIfCancellationRequested();
            var local = capture();
            if (local.IsChangingPlayback) return;
            if (_receivedPlayback && _stopPending && _stoppedAt is { } end)
            {
                // The engine already released the final stream. Keep its real ID
                // for PAUSE and the heartbeat, including the end of an interlude.
                if (_insertions.Length > 0 || _revisions.LastWriter != _userId || HasLocalSelection || !_stopAtEnd ||
                    (!_queue.Contains(end.SongId) && _transportAnchor != end.SongId))
                    await PublishQueueAsync(local, HasLocalSelection, token, end.SongId, completed: true);
                if (!ReferenceEquals(_stoppedAt, end)) return;
                await PublishPlaybackAsync(end, "PAUSE", ListenTogetherFlags.Completed | ListenTogetherFlags.Sequential, token);
                if (ReferenceEquals(_stoppedAt, end))
                {
                    _stopPending = false;
                    _sentSelection = _selection;
                    _lastLocal = local.Playback;
                    _insertionIndex = -1;
                }
            }
            else if (_receivedPlayback && ListenTogetherInvitation.IsSongId(local.Playback.SongId))
            {
                long selection = _selection;
                bool selected = HasLocalSelection;
                string? command = selected ? "GOTO" : DetectLocalCommand(local);
                bool insertionChanged = !SameIds(local.Insertions, _insertions) || NeedsTransportAnchorUpdate(local);
                bool queueChanged = IsPlaybackOwner && local.Insertions.Length == 0 &&
                    (!SameIds(local.Queue, _localQueue) ||
                    (command == "GOTO" && !IncludeCurrent(_localQueue, local.Playback.SongId).SequenceEqual(_queue)));
                var flags = CurrentFlags(local);
                if (selected) flags |= ListenTogetherFlags.NewSelection;
                if (selected || insertionChanged || queueChanged || (IsPlaybackOwner &&
                    (local.PlayMode != _localMode || local.StopAtEnd != _stopAtEnd)))
                    await PublishQueueAsync(local, selected, token);
                if (selection != _selection || _stopPending) return;
                if (command != null)
                {
                    await PublishPlaybackAsync(local.Playback, command, flags, token);
                    if (!_stopPending) _stoppedAt = null;
                }
                _sentSelection = selection;
                _insertionIndex = local.InsertionIndex;
                if (!local.Playback.IsBuffering) _lastSeekVersion = local.SeekVersion;
                _lastPlayPauseVersion = local.PlayPauseVersion;
                _lastLocal = local.Playback;
            }
            else if (!IsPlaybackOwner && _followerEnd is { } tail && _lastLocal?.SongId == tail.SongId)
            {
                // Read the room first. A newer GOTO, Enter or terminal PAUSE
                // clears _followerEnd and must win over this late local seek.
                if (!SameIds(local.Insertions, _insertions))
                    await PublishQueueAsync(local, false, token, tail.SongId);
                if (ReferenceEquals(tail, _followerEnd) && tail.PositionSeconds > 0 &&
                    local.SeekVersion.HasValue && local.SeekVersion != _lastSeekVersion)
                {
                    await PublishPlaybackAsync(tail, "seek", CurrentFlags(local), token);
                    _lastSeekVersion = local.SeekVersion;
                    _lastLocal = tail;
                }
            }
            if (_now() >= _nextHeartbeat)
                await HeartbeatAsync(_stoppedAt ?? (_receivedPlayback && local.Playback.HasSong
                    ? local.Playback : _lastLocal ?? new ListenTogetherPlaybackSnapshot()), token);
        }

        private ListenTogetherFlags CurrentFlags(ListenTogetherLocalState local) =>
            (IsPlaybackOwner ? ListenTogetherFlags.None : ListenTogetherFlags.Follower) |
            (local.InsertionIndex >= 0 ? ListenTogetherFlags.Insertion : ListenTogetherFlags.None) |
            ((IsPlaybackOwner ? local.StopAtEnd : _stopAtEnd) ? ListenTogetherFlags.Sequential : ListenTogetherFlags.None);

        private async Task ReceiveAsync(Func<ListenTogetherLocalState> capture,
            Func<ListenTogetherRemoteState, CancellationToken, Task> apply, CancellationToken token)
        {
            var data = await _api.PlaylistAsync(RoomId, token);
            token.ThrowIfCancellationRequested();
            if (capture().IsChangingPlayback) return;
            var command = data["playCommand"] as JObject;
            long sequence = command?.Value<long?>("serverSeq") ?? 0;
            var update = new ListenTogetherRemoteState();
            ListenTogetherRevision.TryRead(command?.Value<long?>("clientSeq") ?? 0, out var commandFlags);
            await ReadPlaybackAsync(command, sequence, commandFlags, capture, update, token);
            var playlist = data["playlist"] as JObject;
            var vector = playlist?["version"] as JArray;
            var revision = _revisions.Inspect(vector);
            // A REPLACE from the previous owner may finish after our Enter.
            // It can even hide the GOTO by removing its target. Reassert the
            // selection when the server echoes it or returns the zero-sequence
            // placeholder. A genuine new selection still takes precedence.
            if (revision.Changed && revision.Writer != _userId && IsPlaybackOwner && !HasLocalSelection &&
                _stoppedAt == null && _lastSentSeq != 0 &&
                ListenTogetherRevision.TryRead(revision.Number, out var flags) &&
                (flags & (ListenTogetherFlags.NewSelection | ListenTogetherFlags.Follower)) == 0)
            {
                bool echo = command?.Value<string>("userId") == _userId && command.Value<long?>("clientSeq") == _lastSentSeq;
                bool hiddenSelection = sequence <= 0 && ListenTogetherRevision.TryRead(_lastSentSeq, out var sent) &&
                    sent.HasFlag(ListenTogetherFlags.NewSelection);
                if (echo || hiddenSelection) _selection++;
            }

            bool? owner = ReadPlaylist(revision.Stale ? null : playlist, revision, update);

            // A fresh Enter wins over the snapshot that was already in flight.
            if (!HasLocalSelection)
            {
                var pending = capture();
                if (_stoppedAt is { } stopped && !update.StartsQueue)
                {
                    // A follower's in-flight REPLACE can arrive after the final
                    // PAUSE. Restore the owner's list without scheduling it again.
                    if (update.Insertions is { Length: > 0 })
                    {
                        update.Insertions = null;
                        if (IsPlaybackOwner) _stopPending = true;
                    }
                    if (update.QueueCompleted && update.Playback?.SongId == stopped.SongId && !pending.Playback.HasSong)
                    {
                        // A reasserted stop must not announce completion twice.
                        update.Playback = null;
                        update.QueueCompleted = false;
                    }
                    else if (update.Playback != null && !update.QueueCompleted &&
                        IsPlaybackOwner && !commandFlags.HasFlag(ListenTogetherFlags.NewSelection))
                    {
                        // A peer might have wrapped using an older order.
                        _stopPending = true;
                        update.Playback = null;
                    }
                }

                var mergedBase = _receivedPlayback ? ProtectPendingChanges(pending, update) : null;
                AlignInsertionCursor(pending, commandFlags, update);
                if (update.Playback != null || update.Queue != null || update.PlayMode != null || update.Insertions != null)
                {
                    if (!await ApplyRemoteAsync(owner, update, capture, apply, token)) return;
                    CommitRemoteState(update, pending, capture(), mergedBase);
                }
            }
            if (!revision.Stale && revision.Writer != null) _unconfirmedAppendStart = null;
            _revisions.Accept(vector, revision);
            _serverSeq = Math.Max(_serverSeq, sequence);
        }

        private async Task ReadPlaybackAsync(JObject? command, long sequence, ListenTogetherFlags commandFlags,
            Func<ListenTogetherLocalState> capture, ListenTogetherRemoteState update, CancellationToken token)
        {
            bool own = command?.Value<string>("userId") == _userId && _lastSentSeq > 0 &&
                (command.Value<long?>("clientSeq") ?? long.MaxValue) <= _lastSentSeq;
            bool ended = commandFlags.HasFlag(ListenTogetherFlags.Completed) &&
                !commandFlags.HasFlag(ListenTogetherFlags.Follower) && command?.Value<string>("playStatus") == "PAUSE";
            if (sequence > 0 && sequence >= _serverSeq)
            {
                string songId = command!.Value<string>("targetSongId") ?? "";
                string playStatus = command.Value<string>("playStatus") ?? "";
                if (!ListenTogetherInvitation.IsSongId(songId) || (playStatus != "PLAY" && playStatus != "PAUSE"))
                    throw new InvalidOperationException(L.T("The room returned an unrecognized playback state."));
                double progressMs = Math.Max(0, command.Value<double?>("progress") ?? 0);
                if (playStatus == "PLAY" && commandFlags.HasFlag(ListenTogetherFlags.TailSeek))
                    progressMs += TailSeekOffsetMs;

                // Obtain the room clock with a valid song before applying the first snapshot.
                // Otherwise joining an already-playing room starts at the old command position.
                if (!_hasServerClock)
                    await HeartbeatAsync(new ListenTogetherPlaybackSnapshot
                    {
                        SongId = songId, IsPlaying = playStatus == "PLAY",
                        PositionSeconds = progressMs / 1000.0
                    }, token);
                long localCommandTime = sequence - _clockOffset;
                // Observed serverSeq is an epoch-millisecond timestamp. Do not extrapolate opaque/future sequences.
                long age = _hasServerClock && Math.Abs(_now() - localCommandTime) < 7L * 86400000
                    ? Math.Max(0, _now() - localCommandTime) : 0;
                var snapshot = new ListenTogetherPlaybackSnapshot
                {
                    SessionId = RoomId, Sequence = sequence, SongId = songId,
                    PositionSeconds = progressMs / 1000.0 + (playStatus == "PLAY" ? age / 1000.0 : 0),
                    IsPlaying = playStatus == "PLAY", UpdatedUnixMilliseconds = _now()
                };
                if (sequence > _serverSeq && !own)
                {
                    update.Playback = snapshot;
                    update.QueueCompleted = ended;
                }
                else if (sequence == _serverSeq && _receivedPlayback && _now() >= _nextCorrection)
                {
                    var current = capture();
                    // Explicit seek events distinguish user intent from an audio buffer stall.
                    // Reconcile idle drift only; never override a local action waiting to be sent.
                    if (current.SeekVersion.HasValue && current.SeekVersion == _lastSeekVersion &&
                        !current.Playback.IsBuffering && current.Playback.SongId == snapshot.SongId &&
                        current.Playback.IsPlaying == snapshot.IsPlaying &&
                        _lastLocal?.SongId == current.Playback.SongId && _lastLocal.IsPlaying == current.Playback.IsPlaying)
                    {
                        _nextCorrection = _now() + 10000;
                        if (Math.Abs(current.Playback.PositionSeconds - snapshot.PositionSeconds) >= 2)
                            update.Playback = snapshot;
                    }
                }
            }
        }

        private bool? ReadPlaylist(JObject? playlist, ListenTogetherRevision.PlaylistVersion revision, ListenTogetherRemoteState update)
        {
            bool tagged = ListenTogetherRevision.TryRead(revision.Number, out var flags);
            bool fromFollower = tagged && flags.HasFlag(ListenTogetherFlags.Follower);
            bool newRemoteList = tagged && revision.Writer != _userId && revision.Changed;
            bool newSelection = newRemoteList && !fromFollower && flags.HasFlag(ListenTogetherFlags.NewSelection);
            bool? owner = newRemoteList && (!fromFollower || !_receivedPlayback) ? fromFollower : null;
            // Even the same track and IDs can be a fresh Enter action. An insertion,
            // on the other hand, suspends the list without changing its owner.
            update.StartsQueue = newSelection || (owner.HasValue && owner.Value != IsPlaybackOwner);
            if (playlist?["displayList"]?["result"] is JArray list)
            {
                // An unchanged version can be returned with every poll. Avoid
                // validating and allocating the same large playlist every second.
                var existing = flags.HasFlag(ListenTogetherFlags.Insertion) ? _insertions : _queue;
                _transportAnchor = flags.HasFlag(ListenTogetherFlags.TransportAnchor) && list.Count > 1
                    ? list.Last?.Value<string>() : null;
                int count = list.Count - (_transportAnchor == null ? 0 : 1);
                var visible = list.Values<string>().Take(count);
                var ids = !revision.Changed && count == existing.Length && visible.SequenceEqual(existing)
                    ? existing : QueueIds(visible);
                if (ids.Length > 0 && tagged && flags.HasFlag(ListenTogetherFlags.Insertion))
                {
                    if (!_insertions.SequenceEqual(ids) || update.StartsQueue)
                        update.Insertions = ids;
                }
                else if (ids.Length > 0)
                {
                    if (update.StartsQueue || !ids.SequenceEqual(_queue)) update.Queue = ids;
                    if (_insertions.Length > 0 || update.StartsQueue) update.Insertions = Array.Empty<string>();
                }
            }
            if ((!_receivedPlayback && _queue.Length == 0 || update.StartsQueue && update.Insertions is { Length: > 0 }) &&
                update.Playback != null && update.Queue == null)
                update.Queue = new[] { update.Playback.SongId };
            string? mode = playlist?.Value<string>("playMode");
            bool stopAtEnd = mode == "ORDER_LOOP" && tagged && flags.HasFlag(ListenTogetherFlags.Sequential);
            if ((!fromFollower || !_receivedPlayback) && mode is "ORDER_LOOP" or "SINGLE_LOOP" or "RANDOM" &&
                (mode != _mode || stopAtEnd != _stopAtEnd || update.StartsQueue))
            {
                update.PlayMode = mode;
                update.StopAtEnd = stopAtEnd;
            }
            return owner;
        }

        // Returns the remote baseline before any still-unpublished local additions.
        private string[]? ProtectPendingChanges(ListenTogetherLocalState pending, ListenTogetherRemoteState update)
        {
            string[]? mergedBase = null;
            // UI actions can happen while the snapshot request is in flight. Preserve
            // those pending changes so TickAsync can publish them after this read.
            string? pendingCommand = DetectLocalCommand(pending);
            if (!update.StartsQueue && !update.QueueCompleted)
            {
                if (ListenTogetherInvitation.IsSongId(pending.Playback.SongId) && pendingCommand != null &&
                    (pendingCommand != "seek" || pending.SeekVersion.HasValue))
                    update.Playback = null;
                if (IsPlaybackOwner && update.Queue != null && !SameIds(pending.Queue, _localQueue)) update.Queue = null;
                if (IsPlaybackOwner && (pending.PlayMode != _localMode || pending.StopAtEnd != _stopAtEnd))
                    update.PlayMode = null;
                if (update.Insertions is { } offered &&
                    (_unconfirmedAppendStart.HasValue || !SameIds(pending.Insertions, _insertions)))
                {
                    var pendingIds = QueueIds(pending.Insertions);
                    // An accepted REPLACE may have raced another REPLACE based
                    // on the same snapshot. Until the first fresh read, protect
                    // our just-submitted additions as well as new UI requests.
                    int shared = _unconfirmedAppendStart ?? _insertions.Length;
                    // Preserve additions that race the last inserted track ending.
                    // The completed prefix must never be scheduled for a second time.
                    if (offered.Length == 0 && pendingIds.Length > _insertions.Length &&
                        pendingIds.Take(_insertions.Length).SequenceEqual(_insertions))
                    {
                        mergedBase = offered;
                        update.Insertions = pendingIds[_insertions.Length..];
                    }
                    else if (pendingIds.Length == 0 && offered.Length > _insertions.Length &&
                        offered.Take(_insertions.Length).SequenceEqual(_insertions))
                    {
                        mergedBase = offered;
                        update.Insertions = offered[_insertions.Length..];
                    }
                    else if (offered.Length > 0 && pendingIds.Length > shared && offered.Length >= shared &&
                        pendingIds.Take(shared).SequenceEqual(_insertions.Take(shared)) &&
                        offered.Take(shared).SequenceEqual(_insertions.Take(shared)))
                    {
                        mergedBase = offered;
                        update.Insertions = offered.Concat(pendingIds.Skip(shared)).Distinct().ToArray();
                    }
                    else if (!SameIds(pendingIds, _insertions)) update.Insertions = null;
                }
            }
            return mergedBase;
        }

        private void AlignInsertionCursor(ListenTogetherLocalState pending, ListenTogetherFlags commandFlags,
            ListenTogetherRemoteState update)
        {
            if (update.QueueCompleted)
            {
                update.Insertions = Array.Empty<string>();
                return;
            }
            var batch = update.Insertions ?? _insertions;
            if (batch.Length == 0 || (update.Playback == null && update.Insertions == null)) return;

            // A playlist-only append can arrive just after our decoder advanced.
            // Only use the remote cursor when actually applying its command.
            // An ID may refer to both the suspended song and an inserted song.
            bool inserted = update.Playback != null ? commandFlags.HasFlag(ListenTogetherFlags.Insertion)
                : !update.StartsQueue && pending.InsertionIndex >= 0;
            int index = inserted ? Array.IndexOf(batch, (update.Playback ?? pending.Playback).SongId) : -1;
            if (update.Insertions != null || index != _insertionIndex)
            {
                update.Insertions = batch;
                update.InsertionIndex = index;
            }
        }

        private async Task<bool> ApplyRemoteAsync(bool? owner, ListenTogetherRemoteState update, Func<ListenTogetherLocalState> capture,
            Func<ListenTogetherRemoteState, CancellationToken, Task> apply, CancellationToken token)
        {
            bool previousOwner = IsPlaybackOwner;
            if (owner.HasValue) IsPlaybackOwner = owner.Value;
            try { await apply(update, token); }
            catch (ListenTogetherLocalChangeException) when (!token.IsCancellationRequested)
            {
                if (!HasLocalSelection) IsPlaybackOwner = previousOwner;
                return false;
            }
            catch (ListenTogetherCachePendingException)
            {
                token.ThrowIfCancellationRequested();
                // A remote track load or pause may already have taken effect.
                // Don't publish that partial application as a new local action.
                // Leave _serverSeq untouched and retry even a drift correction.
                var pending = capture();
                _lastLocal = pending.Playback;
                _lastSeekVersion = pending.SeekVersion;
                _lastPlayPauseVersion = pending.PlayPauseVersion;
                _nextCorrection = 0;
                if (_now() >= _nextHeartbeat) await HeartbeatAsync(pending.Playback, token);
                throw;
            }
            token.ThrowIfCancellationRequested();
            return true;
        }

        private void CommitRemoteState(ListenTogetherRemoteState update, ListenTogetherLocalState pending,
            ListenTogetherLocalState applied, string[]? mergedBase)
        {
            if (update.Queue != null)
            {
                _queue = update.Queue;
                _localQueue = QueueIds(applied.Queue);
            }
            if (update.Insertions != null)
            {
                _insertions = mergedBase ?? update.Insertions;
                // Leave a pending local GOTO visible to DetectLocalCommand, even
                // if the insertion and the original song have the same ID.
                if (update.Playback != null || update.StartsQueue || pending.InsertionIndex == _insertionIndex)
                    _insertionIndex = applied.InsertionIndex;
            }
            if (update.Playback != null || update.StartsQueue)
            {
                _stopPending = false;
                _stoppedAt = update.QueueCompleted ? update.Playback : null;
                _awaitingTrackUntil = 0;
                _followerEnd = null;
                _recentActivityUntil = _now() + 5000;
            }
            if (update.PlayMode != null)
            {
                _mode = update.PlayMode;
                _stopAtEnd = update.StopAtEnd;
                _localMode = applied.PlayMode;
            }
            else if (!_receivedPlayback && _mode == null)
            {
                // A guest may get playCommand before the room publishes its mode.
                // Its existing preference is not an edit to the room.
                _localMode = applied.PlayMode;
            }
            _receivedPlayback |= update.Playback != null;
            // Remote changes become the local baseline; never echo them back as a new command.
            if (update.Playback != null)
            {
                _lastLocal = applied.Playback;
                _lastSeekVersion = applied.SeekVersion;
                _lastPlayPauseVersion = applied.PlayPauseVersion;
                TraceSync($"Applied playback: playing={applied.Playback.IsPlaying}, position={applied.Playback.PositionSeconds:F2}, " +
                    $"ended={update.QueueCompleted}, owner={IsPlaybackOwner}, insertion={_insertionIndex}/{_insertions.Length}");
            }
        }

        private string? DetectLocalCommand(ListenTogetherLocalState local)
        {
            if (local.InsertionIndex != _insertionIndex) return "GOTO";
            string? command = DetectCommand(_lastLocal, local.Playback);
            // A remote pause takes effect before its seek finishes. If the
            // listener immediately resumes, both samples can say "playing".
            // Preserve that explicit action even when the earlier apply was cancelled.
            if (command != "GOTO" && local.PlayPauseVersion != _lastPlayPauseVersion)
                return local.Playback.IsPlaying ? "PLAY" : "PAUSE";
            if (local.SeekVersion.HasValue)
            {
                if (command == "seek" && local.SeekVersion == _lastSeekVersion) command = null;
                if (command == null && local.SeekVersion != _lastSeekVersion && !local.Playback.IsBuffering) command = "seek";
            }
            return command;
        }

        public static string? DetectCommand(ListenTogetherPlaybackSnapshot? previous, ListenTogetherPlaybackSnapshot current)
        {
            if (previous == null || previous.SongId != current.SongId) return "GOTO";
            if (previous.IsPlaying != current.IsPlaying) return current.IsPlaying ? "PLAY" : "PAUSE";
            if (previous.IsBuffering || current.IsBuffering) return null;
            double expected = previous.PositionSeconds + (previous.IsPlaying
                ? Math.Max(0, current.UpdatedUnixMilliseconds - previous.UpdatedUnixMilliseconds) / 1000.0 : 0);
            // The backend's maintained host example uses the lower-case seek command.
            return Math.Abs(current.PositionSeconds - expected) >= 1.5 ? "seek" : null;
        }

        private static bool SameIds(string[] raw, string[] normalized) =>
            raw.SequenceEqual(normalized) || QueueIds(raw).SequenceEqual(normalized);

        private static string[] QueueIds(IEnumerable<string?> ids) =>
            ids.Where(ListenTogetherInvitation.IsSongId).Select(id => id!).Distinct().ToArray();

        private static string[] IncludeCurrent(string[] ids, string current) =>
            ListenTogetherInvitation.IsSongId(current) && !ids.Contains(current) ? ids.Append(current).ToArray() : ids;

        private bool NeedsTransportAnchorUpdate(ListenTogetherLocalState local)
        {
            if (local.Insertions.Length == 0) return false;
            if (local.InsertionIndex >= 0)
                // Only the publisher removes the extra ID on entry. This also
                // prevents older players from playing it as a second insertion.
                return _transportAnchor != null && _revisions.LastWriter == _userId;

            // Previous can change the suspended song while the batch is pending.
            // Also repair a list from a peer that omitted the current song.
            string id = local.Playback.SongId;
            return _transportAnchor != id && !local.Insertions.Contains(id);
        }

        private async Task PublishQueueAsync(ListenTogetherLocalState local, bool newSelection, CancellationToken token,
            string? transportSong = null, bool completed = false)
        {
            var localIds = QueueIds(local.Queue);
            var insertions = completed ? Array.Empty<string>() : QueueIds(local.Insertions);
            bool temporary = insertions.Length != 0;
            var ids = temporary ? insertions : localIds;
            // The service accepts commands for off-list songs but returns a
            // synthetic PLAY at zero with no serverSeq instead of those commands.
            // Keep the real target addressable during an interlude and on the
            // final PAUSE, without adding it to either logical queue.
            var wire = IncludeCurrent(ids, transportSong ?? local.Playback.SongId);
            if (wire.Length == 0) return;
            bool anchored = (temporary || completed) && ids.Length != 0 && wire.Length > ids.Length;
            var flags = CurrentFlags(local);
            if (newSelection) flags |= ListenTogetherFlags.NewSelection;
            if (temporary) flags |= ListenTogetherFlags.Insertion;
            else flags &= ~ListenTogetherFlags.Insertion;
            if (anchored) flags |= ListenTogetherFlags.TransportAnchor;
            string playMode = IsPlaybackOwner ? local.PlayMode : _mode ?? local.PlayMode;
            long version = _revisions.Next(flags);
            await _api.ReportPlaylistAsync(RoomId, new JObject
            {
                ["commandType"] = "REPLACE", ["version"] = new JArray(new JObject { ["userId"] = _userId, ["version"] = version }),
                ["anchorSongId"] = "", ["anchorPosition"] = -1, ["randomList"] = new JArray(wire),
                ["displayList"] = new JArray(wire), ["playMode"] = playMode
            }, token);
            _revisions.Published(_userId, version);
            _transportAnchor = anchored ? wire[^1] : null;
            TraceSync($"Published list: owner={IsPlaybackOwner}, queue={localIds.Length}, inserts={insertions.Length}, " +
                $"wire={wire.Length}, retainedTarget={anchored}, completed={completed}");
            if (!newSelection && insertions.Length > _insertions.Length &&
                insertions.Take(_insertions.Length).SequenceEqual(_insertions))
                _unconfirmedAppendStart ??= _insertions.Length;
            else _unconfirmedAppendStart = null;
            _insertions = insertions;
            if (!temporary)
            {
                _queue = anchored ? ids : wire;
                _localQueue = localIds;
            }
            _stopAtEnd = flags.HasFlag(ListenTogetherFlags.Sequential);
            _localMode = _mode = playMode;
        }

        private async Task PublishPlaybackAsync(ListenTogetherPlaybackSnapshot local, string command,
            ListenTogetherFlags flags, CancellationToken token)
        {
            long progressMs = Math.Max(0, (long)(local.PositionSeconds * 1000));
            if (command == "seek" && local.IsPlaying && flags.HasFlag(ListenTogetherFlags.Follower) &&
                progressMs >= TailSeekOffsetMs && (ReferenceEquals(local, _followerEnd) ||
                    local.DurationSeconds > 0 && local.PositionSeconds >= local.DurationSeconds - 2))
            {
                flags |= ListenTogetherFlags.TailSeek;
                progressMs -= TailSeekOffsetMs;
            }
            long clientSeq = _revisions.Next(flags);
            if (command == "PLAY" && !local.IsPlaying) command = "PAUSE";
            await _api.CommandAsync(RoomId, new JObject
            {
                ["commandType"] = command,
                ["progress"] = progressMs, ["playStatus"] = local.IsPlaying ? "PLAY" : "PAUSE",
                ["formerSongId"] = _lastLocal?.SongId ?? "-1", ["targetSongId"] = local.SongId, ["clientSeq"] = clientSeq
            }, token);
            _lastSentSeq = clientSeq;
            TraceSync($"Sent {command}: position={local.PositionSeconds:F2}, owner={IsPlaybackOwner}, " +
                $"inserted={flags.HasFlag(ListenTogetherFlags.Insertion)}, tailSeek={flags.HasFlag(ListenTogetherFlags.TailSeek)}, " +
                $"completed={command == "PAUSE" && flags.HasFlag(ListenTogetherFlags.Completed)}");
            _recentActivityUntil = _now() + 5000;
            _nextHeartbeat = 0; // Song/transport changes should also refresh the server heartbeat.
        }

        private async Task HeartbeatAsync(ListenTogetherPlaybackSnapshot local, CancellationToken token)
        {
            if (!ListenTogetherInvitation.IsSongId(local.SongId))
            {
                _nextHeartbeat = _now() + 5000;
                return;
            }
            long sent = _now();
            var data = await _api.HeartbeatAsync(RoomId, local.SongId,
                local.IsPlaying, Math.Max(0, (long)(local.PositionSeconds * 1000)), token);
            long received = _now();
            if (data.Value<long?>("time") is long serverTime)
            {
                _clockOffset = serverTime - (sent + received) / 2;
                _hasServerClock = true;
            }
            _nextHeartbeat = received + Math.Clamp(data.Value<int?>("timeSpan") ?? 30, 5, 60) * 1000L;
        }

        public async Task LeaveAsync(CancellationToken token)
        {
            if (!IsActive) return;
            await _api.EndAsync(RoomId, token);
            RoomId = "";
            IsReady = false;
            _statusText = () => L.T("You left the Listen Together room.");
        }
    }
}
