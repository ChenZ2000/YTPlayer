using System;
using System.Collections.Generic;
using System.Linq;
using YTPlayer.Models;

#pragma warning disable CS8600, CS8601, CS8602, CS8603, CS8604, CS8625

namespace YTPlayer.Core.Playback
{
    /// <summary>
    /// 播放流向（原队列/插播/返回原队列等）
    /// </summary>
    public enum PlaybackRoute
    {
        None,
        Queue,
        Injection,
        PendingInjection,
        ReturnToQueue
    }

    /// <summary>
    /// 手动播放选择的结果
    /// </summary>
    public class PlaybackSelectionResult
    {
        private PlaybackSelectionResult(PlaybackRoute route, SongInfo song, int queueIndex, int injectionIndex, bool queueChanged, bool clearedInjection)
        {
            Route = route;
            Song = song;
            QueueIndex = queueIndex;
            InjectionIndex = injectionIndex;
            QueueChanged = queueChanged;
            ClearedInjection = clearedInjection;
        }

        public PlaybackRoute Route { get; }

        public SongInfo Song { get; }

        public int QueueIndex { get; }

        public int InjectionIndex { get; }

        public bool QueueChanged { get; }

        public bool ClearedInjection { get; }

        public static PlaybackSelectionResult ForQueue(SongInfo song, int queueIndex, bool queueChanged, bool clearedInjection)
        {
            return new PlaybackSelectionResult(PlaybackRoute.Queue, song, queueIndex, -1, queueChanged, clearedInjection);
        }

        public static PlaybackSelectionResult ForInjection(SongInfo song, int injectionIndex)
        {
            return new PlaybackSelectionResult(PlaybackRoute.Injection, song, -1, injectionIndex, false, false);
        }

        public static PlaybackSelectionResult None { get; } =
            new PlaybackSelectionResult(PlaybackRoute.None, null, -1, -1, false, false);
    }

    /// <summary>
    /// 播放跳转的结果（上一首/下一首）
    /// </summary>
    public class PlaybackMoveResult
    {
        private PlaybackMoveResult(
            PlaybackRoute route,
            SongInfo song,
            int queueIndex,
            int injectionIndex,
            bool wrapped,
            bool reachedBoundary,
            bool queueEmpty,
            bool clearedInjection)
        {
            Route = route;
            Song = song;
            QueueIndex = queueIndex;
            InjectionIndex = injectionIndex;
            Wrapped = wrapped;
            ReachedBoundary = reachedBoundary;
            QueueEmpty = queueEmpty;
            ClearedInjection = clearedInjection;
        }

        public PlaybackRoute Route { get; }

        public SongInfo Song { get; }

        public int QueueIndex { get; }

        public int InjectionIndex { get; }

        public bool Wrapped { get; }

        public bool ReachedBoundary { get; }

        public bool QueueEmpty { get; }

        public bool ClearedInjection { get; }

        public bool HasSong => Song != null;

        public static PlaybackMoveResult ForQueue(SongInfo song, int queueIndex, bool wrapped, bool clearedInjection = false)
        {
            return new PlaybackMoveResult(PlaybackRoute.Queue, song, queueIndex, -1, wrapped, false, false, clearedInjection);
        }

        public static PlaybackMoveResult ForReturnToQueue(SongInfo song, int queueIndex)
        {
            return new PlaybackMoveResult(PlaybackRoute.ReturnToQueue, song, queueIndex, -1, false, false, false, true);
        }

        public static PlaybackMoveResult ForInjection(SongInfo song, int injectionIndex, PlaybackRoute route)
        {
            return new PlaybackMoveResult(route, song, -1, injectionIndex, false, false, false, false);
        }

        public static PlaybackMoveResult Boundary(bool queueEmpty = false)
        {
            return new PlaybackMoveResult(PlaybackRoute.None, null, -1, -1, false, true, queueEmpty, false);
        }

        public static PlaybackMoveResult None { get; } =
            new PlaybackMoveResult(PlaybackRoute.None, null, -1, -1, false, false, false, false);
    }

    /// <summary>
    /// 播放队列状态快照
    /// </summary>
    public class PlaybackSnapshot
    {
        public PlaybackSnapshot(
            IReadOnlyList<SongInfo> queue,
            int queueIndex,
            string queueSource,
            IReadOnlyList<SongInfo> injectionChain,
            int injectionIndex,
            IReadOnlyDictionary<string, string> injectionSources,
            SongInfo pendingInjection)
        {
            Queue = queue;
            QueueIndex = queueIndex;
            QueueSource = queueSource;
            InjectionChain = injectionChain;
            InjectionIndex = injectionIndex;
            InjectionSources = injectionSources;
            PendingInjection = pendingInjection;
        }

        public IReadOnlyList<SongInfo> Queue { get; }

        public int QueueIndex { get; }

        public string QueueSource { get; }

        public IReadOnlyList<SongInfo> InjectionChain { get; }

        public int InjectionIndex { get; }

        public IReadOnlyDictionary<string, string> InjectionSources { get; }

        public SongInfo PendingInjection { get; }

        public bool HasQueue => Queue != null && Queue.Count > 0;

        public bool IsInInjection => InjectionIndex >= 0 && InjectionChain != null && InjectionIndex < InjectionChain.Count;
    }

    /// <summary>
    /// 播放队列管理器，统一管理原队列、插播链表和候选插播。
    /// </summary>
    public sealed class PlaybackQueueManager
    {
        private readonly object _syncRoot = new object();
        private readonly List<SongInfo> _queue = new List<SongInfo>();
        private int _queueIndex = -1;
        private string _queueSource = string.Empty;

        private readonly List<SongInfo> _injectionChain = new List<SongInfo>();
        private int _injectionIndex = -1;
        private bool _scheduledInjections;
        private readonly Dictionary<string, string> _injectionSources = new Dictionary<string, string>();

        private readonly Random _random = new Random();
        private const int RandomTimelineLimit = 8192;
        private readonly List<int> _randomTimeline = new List<int>();
        private int _randomTimelineCursor = -1;
        private readonly List<int> _randomCycleRemaining = new List<int>();
        private readonly List<int> _randomPreviousRemaining = new List<int>();

        // Keep the local cursor, shuffle history and pending insertion intact while a
        // temporary session navigates independently. The visible view owns its SongInfo
        // objects, so creating a second queue must never rewrite their ViewSource.
        internal PlaybackQueueManager CreateSessionCopy()
        {
            lock (_syncRoot)
            {
                var copy = new PlaybackQueueManager
                {
                    _queueSource = _queueSource,
                    _queueIndex = _queueIndex,
                    _injectionIndex = _injectionIndex,
                    _randomTimelineCursor = _randomTimelineCursor
                };
                copy._queue.AddRange(_queue);
                // The local "play next" list belongs to the saved context. Only
                // copy the part through the track that is already playing.
                foreach (var song in _injectionChain.Take(_injectionIndex + 1))
                {
                    copy._injectionChain.Add(song);
                    if (_injectionSources.TryGetValue(song.Id, out var source))
                        copy._injectionSources[song.Id] = source;
                }
                copy._randomTimeline.AddRange(_randomTimeline);
                copy._randomCycleRemaining.AddRange(_randomCycleRemaining);
                copy._randomPreviousRemaining.AddRange(_randomPreviousRemaining);
                return copy;
            }
        }

        internal void ReplaceSharedQueue(IReadOnlyList<SongInfo> songs, string source, SongInfo? current, bool newSelection = false)
        {
            lock (_syncRoot)
            {
                // An FM peer frequently appends one recommendation. Keep the
                // listener's pending "play next" and shuffle history in that case.
                if (!newSelection && _queueSource == source && songs.Count > _queue.Count &&
                    _queue.Select(song => song.Id).SequenceEqual(songs.Take(_queue.Count).Select(song => song.Id)))
                {
                    int previousCount = _queue.Count;
                    _queue.AddRange(songs.Skip(previousCount));
                    IncludeNewShuffleItems(previousCount);
                    return;
                }
                _queue.Clear();
                _queue.AddRange(songs);
                _queueSource = source;
                _queueIndex = current == null ? -1 : FindSongIndex(_queue, current);
                ClearInjectionInternal();
                ResetRandomNavigationState();
                SyncRandomHistoryWithQueueIndex();
            }
        }

        public PlaybackSelectionResult ManualSelect(SongInfo song, IReadOnlyList<SongInfo> viewSongs, string viewSource)
        {
            if (song == null)
            {
                return PlaybackSelectionResult.None;
            }

            lock (_syncRoot)
            {
                int indexInView = FindSongIndex(viewSongs, song);
                int indexInQueue = FindSongIndex(_queue, song);

                if (indexInView >= 0)
                {
                    RebuildQueueFromView(viewSongs, viewSource, indexInView);
                    return PlaybackSelectionResult.ForQueue(song, _queueIndex, true, true);
                }

                if (indexInQueue >= 0)
                {
                    _queueIndex = indexInQueue;
                    bool cleared = ClearInjectionInternal();
                    SyncRandomHistoryWithQueueIndex();
                    return PlaybackSelectionResult.ForQueue(song, _queueIndex, false, cleared);
                }

                int injectionIndex = AppendInjection(song, viewSource);
                return PlaybackSelectionResult.ForInjection(song, injectionIndex);
            }
        }

        public bool TrySyncQueueWithView(IReadOnlyList<SongInfo> viewSongs, string viewSource, int anchorIndex)
        {
            if (viewSongs == null || viewSongs.Count == 0 || anchorIndex < 0 || anchorIndex >= viewSongs.Count)
            {
                return false;
            }

            lock (_syncRoot)
            {
                RebuildQueueFromView(viewSongs, viewSource, anchorIndex,
                    preserveInjections: string.Equals(viewSource, _queueSource, StringComparison.OrdinalIgnoreCase));
                return _queue.Count > 0;
            }
        }

        public bool TryAppendQueueSongs(IReadOnlyList<SongInfo> songs, string expectedQueueSource)
        {
            if (songs == null || songs.Count == 0 || string.IsNullOrWhiteSpace(expectedQueueSource))
            {
                return false;
            }

            lock (_syncRoot)
            {
                if (!string.Equals(_queueSource, expectedQueueSource, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                HashSet<string> existingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (SongInfo item in _queue)
                {
                    string itemKey = BuildQueueAppendKey(item);
                    if (!string.IsNullOrWhiteSpace(itemKey))
                    {
                        existingKeys.Add(itemKey);
                    }
                }

                int originalCount = _queue.Count;
                bool appended = false;
                foreach (SongInfo song in songs)
                {
                    if (song == null)
                    {
                        continue;
                    }

                    string songKey = BuildQueueAppendKey(song);
                    if (!string.IsNullOrWhiteSpace(songKey) && existingKeys.Contains(songKey))
                    {
                        continue;
                    }

                    AssignSongViewSource(song, expectedQueueSource);
                    _queue.Add(song);
                    appended = true;

                    if (!string.IsNullOrWhiteSpace(songKey))
                    {
                        existingKeys.Add(songKey);
                    }
                }

                if (appended) IncludeNewShuffleItems(originalCount);
                if (appended && _queueIndex < 0 && _queue.Count > 0)
                {
                    _queueIndex = 0;
                    SyncRandomHistoryWithQueueIndex();
                }

                return appended;
            }
        }

        public bool TryEnsureQueueLengthWithPlaceholders(string expectedQueueSource, int desiredCount)
        {
            if (string.IsNullOrWhiteSpace(expectedQueueSource) || desiredCount <= 0)
            {
                return false;
            }

            lock (_syncRoot)
            {
                if (!string.Equals(_queueSource, expectedQueueSource, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (_queue.Count >= desiredCount)
                {
                    return false;
                }

                int originalCount = _queue.Count;
                while (_queue.Count < desiredCount)
                {
                    var placeholder = new SongInfo
                    {
                        Name = L.T("Loading…", "list placeholder"),
                        ViewSource = expectedQueueSource
                    };
                    _queue.Add(placeholder);
                }
                IncludeNewShuffleItems(originalCount);

                if (_queueIndex < 0 && _queue.Count > 0)
                {
                    _queueIndex = 0;
                    SyncRandomHistoryWithQueueIndex();
                }

                return true;
            }
        }

        private static string BuildQueueAppendKey(SongInfo? song)
        {
            if (song == null)
            {
                return string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(song.Id))
            {
                return "id:" + song.Id.Trim();
            }

            string name = (song.Name ?? string.Empty).Trim();
            string artist = (song.Artist ?? string.Empty).Trim();
            string album = (song.Album ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name) &&
                string.IsNullOrWhiteSpace(artist) &&
                string.IsNullOrWhiteSpace(album))
            {
                return string.Empty;
            }

            return $"meta:{name}|{artist}|{album}";
        }

        // The prefix through _injectionIndex is playback history. Everything
        // after it is pending. Moving through either part never moves _queueIndex.
        public void SetPendingInjection(SongInfo? song, string source)
        {
            lock (_syncRoot)
            {
                if (song == null) TrimInjectionTail();
                else EnqueueInjections(new[] { song }, source);
            }
        }

        public int EnqueueInjections(IEnumerable<SongInfo> songs, string source)
        {
            lock (_syncRoot)
            {
                int before = _injectionChain.Count;
                var seen = new HashSet<string>(_injectionChain.Select(s => s.Id), StringComparer.Ordinal);
                foreach (var song in songs)
                {
                    if (song == null || string.IsNullOrWhiteSpace(song.Id) || !seen.Add(song.Id)) continue;
                    _injectionChain.Add(song);
                    // A song can appear in the original playlist too. Changing its
                    // ViewSource here would redirect focus and FM after the insert.
                    UpdateInjectionSource(song, string.IsNullOrWhiteSpace(source) ? song.ViewSource : source);
                }
                if (_injectionChain.Count > before) _scheduledInjections = true;
                return _injectionChain.Count - before;
            }
        }

        internal void SetSharedInjections(IReadOnlyList<SongInfo> songs, int playingIndex, string source)
        {
            lock (_syncRoot)
            {
                var oldSources = new Dictionary<string, string>(_injectionSources);
                ClearInjectionInternal();
                foreach (var song in songs)
                {
                    _injectionChain.Add(song);
                    UpdateInjectionSource(song, oldSources.TryGetValue(song.Id, out var known) ? known : source);
                }
                _scheduledInjections = _injectionChain.Count > 0;
                _injectionIndex = playingIndex >= 0 && playingIndex < songs.Count ? playingIndex : -1;
            }
        }

        internal (int Index, int Count) InsertionPosition
        {
            get { lock (_syncRoot) return (_injectionIndex, _injectionChain.Count); }
        }

        internal bool HasInjections
        {
            get { lock (_syncRoot) return _injectionChain.Count != 0; }
        }

        public bool HasPendingInjection
        {
            get { lock (_syncRoot) return _injectionIndex + 1 < _injectionChain.Count; }
        }

        public PlaybackMoveResult MoveNext(PlayMode playMode, bool isManual, string currentViewSource)
        {
            lock (_syncRoot)
            {
                // Loop-one repeats the base song only. An explicitly queued
                // interlude plays once, then returns to the same base cursor.
                if (playMode == PlayMode.LoopOne && !isManual && _injectionChain.Count == 0 && _queueIndex >= 0)
                    return PlaybackMoveResult.ForQueue(_queue[_queueIndex], _queueIndex, false);

                if (_injectionIndex + 1 < _injectionChain.Count)
                {
                    int index = ++_injectionIndex;
                    return PlaybackMoveResult.ForInjection(_injectionChain[index], index,
                        index == 0 ? PlaybackRoute.PendingInjection : PlaybackRoute.Injection);
                }

                if (_injectionIndex >= 0)
                {
                    // A manual Next at the final sequential boundary leaves the
                    // current insertion intact. A natural end actually finishes it.
                    if (isManual && playMode == PlayMode.Sequential && _queueIndex + 1 >= _queue.Count)
                        return PlaybackMoveResult.Boundary(_queue.Count == 0);
                    ClearInjectionInternal();
                    if (playMode == PlayMode.LoopOne && _queueIndex >= 0)
                        return PlaybackMoveResult.ForReturnToQueue(_queue[_queueIndex], _queueIndex);
                }

                if (_queue.Count == 0)
                {
                    return PlaybackMoveResult.Boundary(queueEmpty: true);
                }

                if (_queueIndex < 0)
                {
                    _queueIndex = 0;
                    SyncRandomHistoryWithQueueIndex();
                    var currentSong = _queue[_queueIndex];
                    return PlaybackMoveResult.ForQueue(currentSong, _queueIndex, false);
                }

                bool wrapped;
                bool reachedBoundary;
                int? candidate = GetNextQueueIndex(playMode, consume: true, out wrapped, out reachedBoundary);
                if (!candidate.HasValue)
                {
                    return reachedBoundary
                        ? PlaybackMoveResult.Boundary()
                        : PlaybackMoveResult.None;
                }

                _queueIndex = candidate.Value;
                SyncRandomHistoryWithQueueIndex();
                var queueSong = _queue[_queueIndex];
                return PlaybackMoveResult.ForQueue(queueSong, _queueIndex, wrapped);
            }
        }

        public PlaybackMoveResult MovePrevious(PlayMode playMode, bool isManual, string currentViewSource)
        {
            lock (_syncRoot)
            {
                if (_injectionIndex >= 0)
                {
                    int prevIndex = _injectionIndex - 1;
                    if (prevIndex >= 0)
                    {
                        _injectionIndex = prevIndex;
                        var injectionSong = _injectionChain[prevIndex];
                        return PlaybackMoveResult.ForInjection(injectionSong, prevIndex, PlaybackRoute.Injection);
                    }

                    // Stepping back across the insertion boundary leaves the
                    // batch queued so Next is the inverse of Previous.
                    if (_queueIndex >= 0 && _queueIndex < _queue.Count)
                    {
                        _injectionIndex = -1;
                        SyncRandomHistoryWithQueueIndex();
                        var currentQueueSong = _queue[_queueIndex];
                        return PlaybackMoveResult.ForReturnToQueue(currentQueueSong, _queueIndex);
                    }

                    return PlaybackMoveResult.Boundary(queueEmpty: _queue.Count == 0);
                }

                if (_queue.Count == 0)
                {
                    return PlaybackMoveResult.Boundary(queueEmpty: true);
                }

                if (_queueIndex < 0)
                {
                    _queueIndex = 0;
                    SyncRandomHistoryWithQueueIndex();
                }

                if (playMode == PlayMode.Random)
                {
                    if (!TryGetRandomPreviousQueueIndex(allowExpand: isManual, out int randomPreviousIndex))
                    {
                        return isManual
                            ? PlaybackMoveResult.Boundary()
                            : PlaybackMoveResult.None;
                    }

                    _queueIndex = randomPreviousIndex;
                    SyncRandomHistoryWithQueueIndex();
                    var randomPreviousSong = _queue[_queueIndex];
                    return PlaybackMoveResult.ForQueue(randomPreviousSong, _queueIndex, wrapped: false);
                }

                int prevCandidate = _queueIndex - 1;
                bool wrapped = false;

                if (prevCandidate < 0)
                {
                    if (playMode == PlayMode.Sequential)
                    {
                        return PlaybackMoveResult.Boundary();
                    }

                    prevCandidate = Math.Max(_queue.Count - 1, 0);
                    wrapped = true;
                }

                _queueIndex = prevCandidate;
                SyncRandomHistoryWithQueueIndex();
                var previousQueueSong = _queue[_queueIndex];
                return PlaybackMoveResult.ForQueue(previousQueueSong, _queueIndex, wrapped);
            }
        }

        // Inspecting the next item must not move the cursor or consume shuffle history.
        public SongInfo PredictNext(PlayMode playMode)
        {
            lock (_syncRoot)
            {
                if (_injectionIndex + 1 < _injectionChain.Count)
                    return _injectionChain[_injectionIndex + 1];
                return PredictFromQueue(playMode);
            }
        }

        public SongInfo PredictFromQueue(PlayMode playMode)
        {
            lock (_syncRoot)
            {
                if (_queue.Count == 0) return null;
                if (_queueIndex < 0) return _queue[0];
                if (playMode == PlayMode.LoopOne) return _queue[_queueIndex];
                int? next = GetNextQueueIndex(playMode, consume: false, out _, out _);
                return next.HasValue ? _queue[next.Value] : null;
            }
        }

        // A previous availability check can be stale. Leave the actual decision to the
        // resolver, so that a recovered track is never skipped by gapless playback.
        public SongInfo PredictNextAvailable(PlayMode playMode, int maxAttempts = 10) =>
            maxAttempts > 0 ? PredictNext(playMode) : null;

        internal bool IsOnlyQueueSong(SongInfo current)
        {
            lock (_syncRoot)
                return _queue.Count == 1 && _queueIndex == 0 && _injectionIndex < 0 &&
                    _injectionChain.Count == 0 && _queue[0].Id == current.Id;
        }

        public PlaybackMoveResult AdvanceForPlayback(SongInfo actualSong, PlayMode playMode, string currentViewSource)
        {
            if (actualSong == null)
            {
                return PlaybackMoveResult.None;
            }

            lock (_syncRoot)
            {
                // A successful preload commits the exact move a cold start would make,
                // including the shuffle cursor and the pending injection's source.
                var predicted = PredictNext(playMode);
                if (predicted != null && (ReferenceEquals(predicted, actualSong) ||
                    (!string.IsNullOrEmpty(actualSong.Id) && actualSong.Id == predicted.Id)))
                    return MoveNext(playMode, isManual: false, currentViewSource);

                // The mode, queue or pending insertion changed during preload.
                // Do not reposition the queue to match a stale prediction.
                return PlaybackMoveResult.None;
            }
        }

        internal PlaybackMoveResult SynchronizeCurrent(SongInfo actualSong, string currentViewSource)
        {
            lock (_syncRoot)
            {
                if (_injectionIndex >= 0)
                {
                    if (_injectionIndex < _injectionChain.Count && _injectionChain[_injectionIndex]?.Id == actualSong.Id)
                    {
                        UpdateInjectionSource(actualSong, currentViewSource);
                        return PlaybackMoveResult.ForInjection(actualSong, _injectionIndex, PlaybackRoute.Injection);
                    }

                    // Keep the pending suffix when a room closes on a different
                    // song, or a manual seek returns to the original queue.
                    _injectionChain.RemoveRange(0, _injectionIndex + 1);
                    _injectionIndex = -1;
                    foreach (var id in _injectionSources.Keys.Except(_injectionChain.Select(s => s.Id)).ToArray())
                        _injectionSources.Remove(id);
                }

                int indexInQueue = _queueIndex >= 0 && _queue[_queueIndex].Id == actualSong.Id
                    ? _queueIndex : FindSongIndex(_queue, actualSong);
                if (indexInQueue >= 0)
                {
                    _queueIndex = indexInQueue;
                    SyncRandomHistoryWithQueueIndex();
                    return PlaybackMoveResult.ForQueue(actualSong, _queueIndex, false);
                }

                int appendedIndex = AppendInjection(actualSong, currentViewSource);
                return PlaybackMoveResult.ForInjection(actualSong, appendedIndex, PlaybackRoute.Injection);
            }
        }

        // Take both lists and the cursor under the same lock as a gapless
        // commit. A foreign stream being finished after leave is not a request.
        internal (string[] Queue, string[] Insertions, int Index) CaptureRoomQueue()
        {
            lock (_syncRoot)
            {
                return (_queue.Select(s => s.Id).ToArray(),
                    _scheduledInjections ? _injectionChain.Select(s => s.Id).ToArray() : Array.Empty<string>(),
                    _scheduledInjections ? _injectionIndex : -1);
            }
        }

        public PlaybackSnapshot CaptureSnapshot()
        {
            lock (_syncRoot)
            {
                return new PlaybackSnapshot(
                    _queue.ToList(),
                    _queueIndex,
                    _queueSource,
                    _injectionChain.ToList(),
                    _injectionIndex,
                    new Dictionary<string, string>(_injectionSources),
                    PendingInjection);
            }
        }

        public string QueueSource
        {
            get
            {
                lock (_syncRoot)
                {
                    return _queueSource;
                }
            }
        }

        public int QueueCount
        {
            get { lock (_syncRoot) return _queue.Count; }
        }

        public int QueueIndex
        {
            get
            {
                lock (_syncRoot)
                {
                    return _queueIndex;
                }
            }
        }

        public bool TryGetInjectionSource(string songId, out string source)
        {
            lock (_syncRoot)
            {
                if (songId != null && _injectionSources.TryGetValue(songId, out source))
                {
                    return true;
                }

                source = null;
                return false;
            }
        }

        public bool IsInInjection
        {
            get
            {
                lock (_syncRoot)
                {
                    return _injectionIndex >= 0 && _injectionIndex < _injectionChain.Count;
                }
            }
        }

        public IReadOnlyList<SongInfo> CurrentQueue
        {
            get
            {
                lock (_syncRoot)
                {
                    return _queue.ToList();
                }
            }
        }

        public IReadOnlyList<SongInfo> InjectionChain
        {
            get
            {
                lock (_syncRoot)
                {
                    return _injectionChain.ToList();
                }
            }
        }

        /// <summary>
        /// 跳过失效的插播项时保留原歌单和游标，普通队列仍按歌曲 ID 移除。
        /// </summary>
        public bool RemoveSongById(string songId)
        {
            if (string.IsNullOrWhiteSpace(songId))
            {
                return false;
            }

            lock (_syncRoot)
            {
                bool removed = false;
                bool removedFromQueue = false;
                bool inserted = _injectionIndex >= 0 && _injectionChain[_injectionIndex].Id == songId;

                for (int i = _injectionChain.Count - 1; i >= 0; i--)
                {
                    if (_injectionChain[i]?.Id != songId) continue;
                    _injectionChain.RemoveAt(i);
                    if (i <= _injectionIndex) _injectionIndex--;
                    _injectionSources.Remove(songId);
                    removed = true;
                }
                if (_injectionChain.Count == 0) _scheduledInjections = false;
                if (inserted) return removed;

                for (int i = _queue.Count - 1; i >= 0; i--)
                {
                    if (_queue[i]?.Id == songId)
                    {
                        _queue.RemoveAt(i);
                        _randomTimelineCursor = RemoveShuffleIndex(_randomTimeline, i, _randomTimelineCursor);
                        RemoveShuffleIndex(_randomCycleRemaining, i);
                        RemoveShuffleIndex(_randomPreviousRemaining, i);
                        removed = true;
                        removedFromQueue = true;

                        if (_queueIndex >= i)
                        {
                            _queueIndex--;
                        }
                    }
                }

                if (_queue.Count == 0)
                {
                    _queueIndex = -1;
                    _queueSource = string.Empty;
                }

                if (removedFromQueue)
                {
                    // In shuffle the previous item is the last one actually played,
                    // not the neighbor of a failed candidate in the original list.
                    // Ordered playback can also be just before the new first item.
                    if (_randomTimelineCursor >= 0) _queueIndex = _randomTimeline[_randomTimelineCursor];
                    SyncRandomHistoryWithQueueIndex();
                }

                return removed;
            }
        }

        public bool TryUpdateSongDetail(SongInfo updated)
        {
            if (updated == null || string.IsNullOrWhiteSpace(updated.Id))
            {
                return false;
            }
            bool changed = false;
            lock (_syncRoot)
            {
                changed |= ReplaceSongIfMatch(_queue, updated);
                changed |= ReplaceSongIfMatch(_injectionChain, updated);
            }
            return changed;
        }


        public bool TryReplaceQueueSongAt(int queueIndex, SongInfo updated, string? expectedQueueSource = null)
        {
            if (updated == null || queueIndex < 0)
            {
                return false;
            }

            lock (_syncRoot)
            {
                if (queueIndex < 0 || queueIndex >= _queue.Count)
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(expectedQueueSource) &&
                    !string.Equals(_queueSource, expectedQueueSource, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                string effectiveSource = string.IsNullOrWhiteSpace(updated.ViewSource)
                    ? _queueSource
                    : updated.ViewSource;
                AssignSongViewSource(updated, effectiveSource);
                _queue[queueIndex] = updated;

                if (!string.IsNullOrWhiteSpace(updated.Id))
                {
                    ReplaceSongIfMatch(_injectionChain, updated);
                }

                return true;
            }
        }

        private static bool ReplaceSongIfMatch(List<SongInfo> list, SongInfo updated)
        {
            if (list == null || list.Count == 0)
            {
                return false;
            }
            bool changed = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i]?.Id == updated.Id)
                {
                    list[i] = updated;
                    changed = true;
                }
            }
            return changed;
        }

        public SongInfo PendingInjection
        {
            get
            {
                lock (_syncRoot)
                {
                    return _injectionIndex + 1 < _injectionChain.Count ? _injectionChain[_injectionIndex + 1] : null;
                }
            }
        }

        private void RebuildQueueFromView(IReadOnlyList<SongInfo> viewSongs, string viewSource, int selectedIndex,
            bool preserveInjections = false)
        {
            _queue.Clear();

            if (viewSongs != null)
            {
                foreach (var item in viewSongs)
                {
                    if (item != null)
                    {
                        AssignSongViewSource(item, viewSource);
                        _queue.Add(item);
                    }
                }
            }

            if (_queue.Count == 0 && viewSongs != null && viewSongs.Count > 0)
            {
                // 防御：至少把选中歌曲加入队列
                var selected = viewSongs[selectedIndex];
                AssignSongViewSource(selected, viewSource);
                _queue.Add(selected);
            }

            _queueSource = viewSource ?? string.Empty;
            _queueIndex = Math.Max(0, Math.Min(selectedIndex, _queue.Count - 1));
            ResetRandomNavigationState();
            SyncRandomHistoryWithQueueIndex();
            if (!preserveInjections) ClearInjectionInternal();
        }

        private int AppendInjection(SongInfo song, string viewSource)
        {
            if (song == null)
            {
                return -1;
            }

            // An already-playing outside song goes before, never instead of,
            // the songs the user queued for later.
            _injectionChain.Insert(++_injectionIndex, song);
            UpdateInjectionSource(song, viewSource);
            return _injectionIndex;
        }

        private void TrimInjectionTail()
        {
            if (_injectionIndex + 1 >= _injectionChain.Count)
            {
                return;
            }

            for (int i = _injectionIndex + 1; i < _injectionChain.Count; i++)
            {
                var removed = _injectionChain[i];
                if (removed != null && !string.IsNullOrEmpty(removed.Id))
                {
                    _injectionSources.Remove(removed.Id);
                }
            }

            _injectionChain.RemoveRange(_injectionIndex + 1, _injectionChain.Count - _injectionIndex - 1);
            if (_injectionChain.Count == 0) _scheduledInjections = false;
        }

        private bool ClearInjectionInternal()
        {
            _scheduledInjections = false;
            if (_injectionChain.Count == 0 && _injectionIndex < 0 && _injectionSources.Count == 0)
            {
                return false;
            }

            _injectionChain.Clear();
            _injectionIndex = -1;
            _injectionSources.Clear();
            return true;
        }

        private int? GetNextQueueIndex(PlayMode playMode, bool consume, out bool wrapped, out bool reachedBoundary)
        {
            wrapped = false;
            reachedBoundary = false;

            if (_queue.Count == 0)
            {
                reachedBoundary = true;
                return null;
            }

            int nextIndex;

            switch (playMode)
            {
                case PlayMode.Sequential:
                    nextIndex = _queueIndex + 1;
                    if (nextIndex >= _queue.Count)
                    {
                        reachedBoundary = true;
                        return null;
                    }
                    break;

                case PlayMode.Random:
                    return GetRandomNextQueueIndex(consume);

                default:
                    nextIndex = _queueIndex + 1;
                    if (nextIndex >= _queue.Count)
                    {
                        wrapped = true;
                        nextIndex = 0;
                    }
                    break;
            }

            return nextIndex;
        }

        private static int RemoveShuffleIndex(List<int> indices, int removed, int cursor = -1)
        {
            int count = 0, newCursor = -1;
            for (int i = 0; i < indices.Count; i++)
            {
                int index = indices[i];
                if (index == removed) continue;
                if (i <= cursor) newCursor = count;
                indices[count++] = index > removed ? index - 1 : index;
            }
            indices.RemoveRange(count, indices.Count - count);
            return newCursor;
        }

        private void ResetRandomNavigationState()
        {
            _randomTimeline.Clear();
            _randomTimelineCursor = -1;
            _randomCycleRemaining.Clear();
            _randomPreviousRemaining.Clear();
        }

        private void SyncRandomHistoryWithQueueIndex()
        {
            if (_queue.Count == 0 || _queueIndex < 0 || _queueIndex >= _queue.Count)
            {
                ResetRandomNavigationState();
                return;
            }

            if (_randomTimelineCursor >= 0 &&
                _randomTimelineCursor < _randomTimeline.Count &&
                _randomTimeline[_randomTimelineCursor] == _queueIndex)
            {
                return;
            }

            _randomTimeline.Clear();
            _randomTimeline.Add(_queueIndex);
            _randomTimelineCursor = 0;
            // Defer the O(n) shuffle until it is needed, especially in ordered playback.
            _randomCycleRemaining.Clear();
            _randomPreviousRemaining.Clear();
        }

        private void IncludeNewShuffleItems(int originalCount)
        {
            _randomPreviousRemaining.Clear();
            if (_randomCycleRemaining.Count == 0) return;
            // Keep the already predicted next item at the end of the bag.
            for (int i = originalCount; i < _queue.Count; i++)
            {
                int slot = _random.Next(_randomCycleRemaining.Count);
                _randomCycleRemaining.Add(_randomCycleRemaining[^1]);
                _randomCycleRemaining[^2] = _randomCycleRemaining[slot];
                _randomCycleRemaining[slot] = i;
            }
        }

        private int PeekShuffleIndex(List<int> remaining)
        {
            if (remaining.Count == 0 || (remaining.Count == 1 && remaining[0] == _queueIndex))
            {
                // The very first cycle already includes the song selected by the user.
                remaining.Clear();
                for (int i = 0; i < _queue.Count; i++)
                {
                    if (_randomTimeline.Count > 1 || i != _queueIndex) remaining.Add(i);
                }
                _random.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(remaining));
            }

            // Never repeat at a cycle boundary, even after a deletion or history trim.
            if (remaining[^1] == _queueIndex)
            {
                int swap = _random.Next(remaining.Count - 1);
                (remaining[^1], remaining[swap]) = (remaining[swap], remaining[^1]);
            }
            return remaining[^1];
        }

        private int? GetRandomNextQueueIndex(bool consume)
        {
            SyncRandomHistoryWithQueueIndex();
            if (_queue.Count == 0) return null;
            if (_queue.Count == 1) return 0;

            if (_randomTimelineCursor + 1 < _randomTimeline.Count)
            {
                int index = _randomTimeline[_randomTimelineCursor + 1];
                if (consume) _randomTimelineCursor++;
                return index;
            }

            int next = PeekShuffleIndex(_randomCycleRemaining);
            if (consume)
            {
                _randomCycleRemaining.RemoveAt(_randomCycleRemaining.Count - 1);
                AppendRandomTimeline(next);
            }
            return next;
        }

        private bool TryGetRandomPreviousQueueIndex(bool allowExpand, out int previousIndex)
        {
            previousIndex = -1;
            SyncRandomHistoryWithQueueIndex();

            if (_queue.Count <= 1)
            {
                previousIndex = _queue.Count - 1;
                return previousIndex == 0;
            }

            if (_randomTimelineCursor > 0)
            {
                _randomTimelineCursor--;
                previousIndex = _randomTimeline[_randomTimelineCursor];
                System.Diagnostics.Debug.WriteLine($"[PlaybackQueue][Random] previous from timeline: index={previousIndex}, cursor={_randomTimelineCursor}/{_randomTimeline.Count - 1}");
                return previousIndex >= 0 && previousIndex < _queue.Count;
            }

            if (!allowExpand) return false;
            // Going further back than the recorded history must not consume
            // a promised next track or distort the forward shuffle cycle.
            previousIndex = PeekShuffleIndex(_randomPreviousRemaining);
            _randomPreviousRemaining.RemoveAt(_randomPreviousRemaining.Count - 1);
            PrependRandomTimeline(previousIndex);
            return true;
        }

        private void PrependRandomTimeline(int queueIndex)
        {
            if (_randomTimelineCursor > 0 && _randomTimelineCursor < _randomTimeline.Count)
            {
                _randomTimeline.RemoveRange(0, _randomTimelineCursor);
                _randomTimelineCursor = 0;
            }

            _randomTimeline.Insert(0, queueIndex);
            _randomTimelineCursor = 0;

            int overflow = _randomTimeline.Count - RandomTimelineLimit;
            if (overflow <= 0)
            {
                return;
            }

            _randomTimeline.RemoveRange(_randomTimeline.Count - overflow, overflow);
        }

        private void AppendRandomTimeline(int queueIndex)
        {
            if (_randomTimelineCursor >= 0 && _randomTimelineCursor < _randomTimeline.Count - 1)
            {
                _randomTimeline.RemoveRange(_randomTimelineCursor + 1, _randomTimeline.Count - _randomTimelineCursor - 1);
            }

            _randomTimeline.Add(queueIndex);
            _randomTimelineCursor = _randomTimeline.Count - 1;

            int overflow = _randomTimeline.Count - RandomTimelineLimit;
            if (overflow <= 0)
            {
                return;
            }

            _randomTimeline.RemoveRange(0, overflow);
            _randomTimelineCursor = Math.Max(0, _randomTimelineCursor - overflow);
        }

        private static int FindSongIndex(IReadOnlyList<SongInfo> list, SongInfo song)
        {
            string songId = song.Id;
            if (list == null || list.Count == 0 || string.IsNullOrEmpty(songId))
            {
                return -1;
            }

            int firstMatch = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], song)) return i;
                if (firstMatch < 0 && list[i]?.Id == songId) firstMatch = i;
            }
            return firstMatch;
        }

        private void UpdateInjectionSource(SongInfo song, string viewSource)
        {
            if (song == null || string.IsNullOrEmpty(song.Id))
            {
                return;
            }

            if (_injectionSources.TryGetValue(song.Id, out var existing) &&
                !string.IsNullOrWhiteSpace(existing))
            {
                return;
            }

            _injectionSources[song.Id] = viewSource ?? string.Empty;
        }

        private static void AssignSongViewSource(SongInfo song, string viewSource)
        {
            if (song == null)
            {
                return;
            }

            song.ViewSource = string.IsNullOrWhiteSpace(viewSource) ? string.Empty : viewSource;
        }

    }
}

#pragma warning restore CS8600, CS8601, CS8602, CS8603, CS8604, CS8625








