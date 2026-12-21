using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using YTPlayer.Core;
using YTPlayer.Core.ListenTogether;
using YTPlayer.Core.Playback;
using YTPlayer.Models;
using YTPlayer.Utils;

namespace YTPlayer
{
    public partial class MainForm
    {
        private const string ListenTogetherViewSource = "listen_together";
        private readonly SemaphoreSlim _listenTogetherOperationLock = new SemaphoreSlim(1, 1);
        private ToolStripMenuItem? _listenTogetherMenuItem;
        private ListenTogetherDialog? _listenTogetherDialog;
        private ListenTogetherSession? _listenTogetherSession;
        private volatile PlaybackQueueManager? _queueBeforeListenTogether;
        private PlayMode _modeBeforeListenTogether;
        private PlayMode _listenTogetherLocalMode;
        private string? _lastRoomSongEnded;
        private bool FollowingRoomQueue => _queueBeforeListenTogether != null &&
            _listenTogetherSession is { IsActive: true, IsPlaybackOwner: false };

        private void StartLocalRoomQueue()
        {
            if (_queueBeforeListenTogether == null || _listenTogetherSession is not { IsReady: true } session) return;
            session.BeginLocalQueue();
            _lastRoomSongEnded = null;
            _audioEngine.PlayMode = _listenTogetherLocalMode;
            UpdatePlaybackOrderMenuCheck();
        }

        private void NotifyRoomSeekCompleted()
        {
            Interlocked.Increment(ref _listenTogetherSeekVersion);
            _listenTogetherSession?.RequestSync();
        }

        private SongInfo? _finishingRoomSong;
        private CancellationTokenSource? _listenTogetherCancellation;
        private Task? _listenTogetherLoop;
        private bool _listenTogetherBusy;
        private bool _listenTogetherClosing;
        private bool _listenTogetherCloseReady;
        private long _listenTogetherSeekVersion;
        private long _listenTogetherPlayPauseVersion;
        private long _listenTogetherLocalControlVersion;
        private CancellationTokenSource? _listenTogetherApplyCancellation;
        private string _listenTogetherStatus = L.T("Not in a Listen Together room");

        private void InitializeListenTogetherFeature()
        {
            if (fileMenuItem == null || _listenTogetherMenuItem != null) return;
            _listenTogetherMenuItem = new ToolStripMenuItem
            {
                Text = L.T("Listen &Together"), Name = "listenTogetherMenuItem",
                ShortcutKeys = Keys.Control | Keys.Shift | Keys.T,
                ShortcutKeyDisplayString = "Ctrl+Shift+T", ShowShortcutKeys = true
            };
            _listenTogetherMenuItem.Click += (_, _) => OpenListenTogetherDialog();
            int index = _listenRecognitionMenuItem == null ? -1 : fileMenuItem.DropDownItems.IndexOf(_listenRecognitionMenuItem);
            if (index >= 0) index++;
            else index = Math.Max(0, fileMenuItem.DropDownItems.IndexOf(downloadManagerMenuItem));
            fileMenuItem.DropDownItems.Insert(index, _listenTogetherMenuItem);
        }

        private void OpenListenTogetherDialog()
        {
            if (_listenTogetherDialog != null && !_listenTogetherDialog.IsDisposed)
            {
                _listenTogetherDialog.Activate();
                return;
            }
            var dialog = new ListenTogetherDialog();
            dialog.StartHostingRequested += async (_, _) => await StartOfficialListenTogetherAsync(null);
            dialog.ConnectRequested += async (_, url) => await StartOfficialListenTogetherAsync(url);
            dialog.CopyUrlRequested += (_, _) => CopyListenTogetherUrl();
            dialog.StopHostingRequested += async (_, _) => await StopOfficialListenTogetherAsync();
            dialog.DisconnectRequested += async (_, _) => await StopOfficialListenTogetherAsync();
            dialog.FormClosed += (_, _) => _listenTogetherDialog = null;
            _listenTogetherDialog = dialog;
            RefreshListenTogetherDialog();
            dialog.Show(this);
        }

        private void RefreshListenTogetherDialog()
        {
            var session = _listenTogetherSession;
            _listenTogetherDialog?.SetSession(session?.IsActive == true, session?.IsHost == true, _listenTogetherBusy,
                session?.IsReady == true ? session.InviteUrl(_audioEngine?.CurrentSong?.Id ?? "") : "");
            _listenTogetherDialog?.SetStatus(_listenTogetherStatus);
            RefreshListenTogetherPlaybackDisplay();
        }

        private void RefreshListenTogetherPlaybackDisplay()
        {
            if (_listenTogetherDialog == null || _listenTogetherDialog.IsDisposed) return;
            if (_listenTogetherSession?.IsReady != true || _audioEngine == null || _listenTogetherCancellation?.IsCancellationRequested != false)
            {
                _listenTogetherDialog.SetPlaybackSummary(null);
                return;
            }
            var song = _audioEngine.CurrentSong;
            var state = _audioEngine.GetPlaybackState();
            string stateText = GetPlaybackStatusText(state);
            var timeline = NormalizePlaybackTimelineForUi(_audioEngine.GetPosition(), _audioEngine.GetDuration());
            var (index, count) = _playbackQueue.InsertionPosition;
            string batch = count == 0 ? "" : "\r\n" + (index < 0
                ? L.F($"Queued to play next: {count}")
                : L.F($"Playing inserted track {index + 1} of {count}"));
            _listenTogetherDialog.SetPlaybackSummary(
                L.F($"Current song: {song?.Name ?? L.T("Waiting for a song")} - {song?.Artist ?? ""}\r\n") +
                L.F($"Playback: {stateText}. Position: {FormatTimeFromSeconds(timeline.Position)} / {FormatTimeFromSeconds(timeline.Duration)}\r\n") +
                L.F($"Playback order: {PlaybackOrderDisplayName(PlaybackOrderKey(_audioEngine.PlayMode))}. Songs in queue: {_playbackQueue.QueueCount}") + batch);
        }

        private void NotifyListenTogetherLocalControl()
        {
            Interlocked.Increment(ref _listenTogetherLocalControlVersion);
            _listenTogetherSession?.RequestSync();
            try { Volatile.Read(ref _listenTogetherApplyCancellation)?.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private void SetListenTogetherStatus(string message, bool announce = false)
        {
            if (_isFormClosing || IsDisposed) return;
            bool changed = _listenTogetherStatus != message;
            _listenTogetherStatus = message;
            RefreshListenTogetherDialog();
            if (changed)
            {
                if (announce) AnnounceStatusBarMessage(message);
                else UpdateStatusBar(message);
            }
        }

        private void BeginListenTogetherPlayback()
        {
            if (_queueBeforeListenTogether != null || _audioEngine == null) return;
            if (!IsSwitchingTrack) PersistPlaybackState();
            _modeBeforeListenTogether = _audioEngine.PlayMode;
            _listenTogetherLocalMode = _modeBeforeListenTogether;
            _lastRoomSongEnded = null;
            CancelPendingInsertions();
            _queueBeforeListenTogether = _playbackQueue;
            _playbackQueue = _playbackQueue.CreateSessionCopy();
            if (_queueBeforeListenTogether.HasPendingInjection) RefreshNextSongPreload();
            LogListenTogetherQueue("enter");
        }

        private void RestorePlaybackAfterListenTogether()
        {
            var saved = _queueBeforeListenTogether;
            if (saved == null) return;
            _lastRoomSongEnded = null;
            CancelPendingInsertions();
            _playbackQueue = saved;
            _queueBeforeListenTogether = null;
            if (_audioEngine == null) return;
            // Keep the playing stream. If it is outside the saved list, treat it as
            // an insertion so Next can resume at the original cursor's successor.
            if (_audioEngine.CurrentSong is SongInfo song)
            {
                var move = saved.SynchronizeCurrent(song, song.ViewSource);
                _finishingRoomSong = move.Route == PlaybackRoute.Injection ? song : null;
            }
            _audioEngine.PlayMode = _modeBeforeListenTogether;
            UpdatePlaybackOrderMenuCheck();
            PrepareNextSongPreload(qualityChanged: false, expandPersonalFm: false);
            LogListenTogetherQueue("restore");
        }

        private void LogListenTogetherQueue(string action)
        {
            var queue = _playbackQueue;
            string source = IsPersonalFmViewSource(queue.QueueSource) ? "fm" :
                queue.QueueSource == ListenTogetherViewSource ? "room" : "local";
            var (index, count) = queue.InsertionPosition;
            DebugLogger.Log(DebugLogger.LogLevel.Info, "ListenTogether",
                $"{action}: source={source}, count={queue.QueueCount}, index={queue.QueueIndex}, mode={_audioEngine?.PlayMode}, " +
                $"following={FollowingRoomQueue}, insertion={index}/{count}");
        }

        private async Task StartOfficialListenTogetherAsync(string? inviteText)
        {
            if (_listenTogetherBusy || _listenTogetherSession?.IsActive == true || _listenTogetherClosing) return;
            await _listenTogetherOperationLock.WaitAsync();
            _listenTogetherBusy = true;
            _listenTogetherCancellation?.Dispose();
            _listenTogetherCancellation = new CancellationTokenSource();
            var token = _listenTogetherCancellation.Token;
            try
            {
                SetListenTogetherStatus(inviteText == null ? L.T("Creating a Listen Together room…") : L.T("Checking the Listen Together invite link…"), true);
                var invitation = inviteText == null ? null : await ListenTogetherInvitation.ResolveAsync(inviteText, token);
                _listenTogetherSession = new ListenTogetherSession(_apiClient.CreateListenTogetherApi(),
                    GetCurrentUserId().ToString(CultureInfo.InvariantCulture));
                SetListenTogetherStatus(invitation == null ? L.T("Creating a Listen Together room…") : L.T("Joining the room…"), true);
                BeginListenTogetherPlayback();
                await _listenTogetherSession.StartAsync(invitation, CaptureListenTogetherState, ApplyOfficialListenTogetherStateAsync, token);
                token.ThrowIfCancellationRequested();
                SetListenTogetherStatus(_listenTogetherSession.StatusText, true);
                _listenTogetherLoop = RunListenTogetherLoopAsync(_listenTogetherSession, token);
            }
            catch (Exception ex)
            {
                RestorePlaybackAfterListenTogether();
                bool cancelled = token.IsCancellationRequested;
                string message = cancelled ? L.T("Listen Together canceled.") : L.F($"Could not connect to Listen Together. {ex.Message}");
                if (_listenTogetherSession?.IsActive == true)
                {
                    try
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await _listenTogetherSession.LeaveAsync(cleanup.Token);
                    }
                    catch { message += L.T(" Leaving the room has not been confirmed. Check the NetEase Cloud Music app."); }
                }
                if (_listenTogetherSession?.IsActive != true) _listenTogetherSession = null;
                _listenTogetherCancellation.Cancel();
                _listenTogetherCancellation.Dispose();
                _listenTogetherCancellation = null;
                SetListenTogetherStatus(message, cancelled || _listenTogetherClosing);
                if (!cancelled && !_listenTogetherClosing)
                    MessageBox.Show(this, message, L.T("Listen Together"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _listenTogetherBusy = false;
                RefreshListenTogetherDialog();
                _listenTogetherOperationLock.Release();
            }
        }

        private async Task RunListenTogetherLoopAsync(ListenTogetherSession session, CancellationToken token)
        {
            var health = new ListenTogetherSyncHealth();
            while (!token.IsCancellationRequested)
            {
                Exception? issue = null;
                try
                {
                    await session.WaitForSyncAsync(health, _audioEngine?.IsPlaying == true, token);
                    if (GetCurrentUserId().ToString(CultureInfo.InvariantCulture) != session.UserId)
                        throw new ListenTogetherApiException(301, L.T("Listen Together sync stopped because you signed out or switched accounts."));
                    await session.TickAsync(CaptureListenTogetherState, ApplyOfficialListenTogetherStateAsync, token);
                    token.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) break;
                    if (ex is ListenTogetherRoomClosedException || ex is ListenTogetherApiException { Code: 301 })
                    {
                        _listenTogetherCancellation?.Cancel();
                        _listenTogetherCancellation?.Dispose();
                        _listenTogetherCancellation = null;
                        _listenTogetherSession = null;
                        RestorePlaybackAfterListenTogether();
                        SetListenTogetherStatus(ex.Message, true);
                        break;
                    }
                    if (!health.IsBackingOff && ex is not ListenTogetherCachePendingException)
                    {
                        string reason = ex is ListenTogetherApiException apiError
                            ? $"{apiError.Operation} ({apiError.Code})" : ex.GetType().Name;
                        DebugLogger.Log(DebugLogger.LogLevel.Warning, "ListenTogether", $"Retrying sync after {reason}");
                    }
                    issue = ex;
                }

                if (token.IsCancellationRequested || !ReferenceEquals(_listenTogetherSession, session)) break;
                string? warning = health.Observe(Environment.TickCount64, CaptureListenTogetherState().Playback, issue);
                if (warning != null) SetListenTogetherStatus(warning, announce: true);
                else if (!health.WarningActive && issue == null) SetListenTogetherStatus(session.StatusText);
                else RefreshListenTogetherPlaybackDisplay();
            }
        }

        private async Task StopOfficialListenTogetherAsync()
        {
            _listenTogetherCancellation?.Cancel();
            await _listenTogetherOperationLock.WaitAsync();
            _listenTogetherBusy = true;
            RefreshListenTogetherDialog();
            try
            {
                if (_listenTogetherLoop != null) await _listenTogetherLoop;
                _listenTogetherLoop = null;
                if (_listenTogetherSession?.IsActive == true)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await _listenTogetherSession.LeaveAsync(timeout.Token);
                }
                _listenTogetherSession = null;
                SetListenTogetherStatus(L.T("You left the Listen Together room."), true);
            }
            catch (Exception ex)
            {
                // Retain the Exit button so a failed end request can be retried.
                SetListenTogetherStatus(L.F($"Local sync stopped. Could not confirm that you left the room. Try leaving again. {ex.Message}"), true);
            }
            finally
            {
                RestorePlaybackAfterListenTogether();
                _listenTogetherCancellation?.Dispose();
                _listenTogetherCancellation = null;
                _listenTogetherBusy = false;
                RefreshListenTogetherDialog();
                _listenTogetherOperationLock.Release();
            }
        }

        private void CopyListenTogetherUrl()
        {
            if (_listenTogetherSession?.IsReady != true) return;
            try
            {
                Clipboard.SetText(_listenTogetherSession.InviteUrl(_audioEngine?.CurrentSong?.Id ?? ""));
                SetListenTogetherStatus(L.T("Listen Together invite link copied."), true);
            }
            catch (Exception ex) { SetListenTogetherStatus(L.F($"Could not copy the invite link. {ex.Message}"), true); }
        }

        private bool IsChangingListenTogetherPlayback(PlaybackState state) =>
            IsSwitchingTrack || _isPlaybackLoading || _isUserDragging || state == PlaybackState.Loading ||
            Volatile.Read(ref _playPauseCommandInFlight) != 0 || _seekManager?.IsSeeking == true ||
            _seekManager?.IsSeekingLong == true || _seekManager?.HasPendingDeferredSeek == true;

        private ListenTogetherLocalState CaptureListenTogetherState()
        {
            var song = _audioEngine?.CurrentSong;
            var state = _audioEngine?.GetPlaybackState() ?? PlaybackState.Stopped;
            var order = ResolveEffectivePlayModeForPlayback(_audioEngine?.PlayMode ?? ConfiguredPlaybackMode, song);
            var (queue, insertions, index) = _playbackQueue.CaptureRoomQueue();
            return new ListenTogetherLocalState
            {
                Playback = new ListenTogetherPlaybackSnapshot
                {
                    SongId = song?.Id ?? "", SongName = song?.Name ?? "", Artist = song?.Artist ?? "", Album = song?.Album ?? "",
                    DurationSeconds = song?.Duration ?? 0, PositionSeconds = Math.Max(0, _audioEngine?.GetPosition() ?? 0),
                    IsPlaying = state == PlaybackState.Playing || state == PlaybackState.Buffering,
                    IsBuffering = state == PlaybackState.Buffering,
                    UpdatedUnixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                },
                Queue = queue,
                Insertions = insertions,
                InsertionIndex = index,
                StopAtEnd = order == PlayMode.Sequential,
                SeekVersion = Interlocked.Read(ref _listenTogetherSeekVersion),
                PlayPauseVersion = Interlocked.Read(ref _listenTogetherPlayPauseVersion),
                IsChangingPlayback = IsChangingListenTogetherPlayback(state),
                // Personal FM advances in recommendation order even if the user's
                // ordinary playlist preference is shuffle. Send what actually plays.
                PlayMode = order switch
                {
                    PlayMode.Random => "RANDOM", PlayMode.LoopOne => "SINGLE_LOOP", _ => "ORDER_LOOP"
                }
            };
        }

        private async Task ApplyOfficialListenTogetherStateAsync(ListenTogetherRemoteState update, CancellationToken token)
        {
            long localVersion = Interlocked.Read(ref _listenTogetherLocalControlVersion);
            using var applying = CancellationTokenSource.CreateLinkedTokenSource(token);
            _listenTogetherApplyCancellation = applying;
            try { await ApplyListenTogetherStateCoreAsync(update, localVersion, applying.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested &&
                localVersion != Interlocked.Read(ref _listenTogetherLocalControlVersion))
            { throw new ListenTogetherLocalChangeException(); }
            finally { _listenTogetherApplyCancellation = null; }
        }

        private async Task ApplyListenTogetherStateCoreAsync(ListenTogetherRemoteState update, long localVersion, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_audioEngine == null || _isApplicationExitRequested) return;
            void EnsureCurrent()
            {
                token.ThrowIfCancellationRequested();
                if (_isApplicationExitRequested || IsDisposed) throw new OperationCanceledException(token);
                if (localVersion != Interlocked.Read(ref _listenTogetherLocalControlVersion) ||
                    IsChangingListenTogetherPlayback(_audioEngine.GetPlaybackState()))
                    throw new ListenTogetherLocalChangeException();
            }
            EnsureCurrent();
            var previousSong = _audioEngine.CurrentSong;
            if (update.QueueCompleted)
            {
                // A stopped room must never reload the last track just to pause it.
                _nextSongPreloader?.Clear();
                if (previousSong != null) _audioEngine.Stop();
                HandleSequentialPlaybackCompleted();
            }
            else if (update.Playback != null)
                await ListenTogetherPlaybackApplier.ApplyAsync(update.Playback,
                    new ListenTogetherPlaybackTarget(this, EnsureCurrent), EnsureCurrent, token);
            EnsureCurrent();
            var selected = _audioEngine.CurrentSong;
            // A joining guest must adopt the room even when the first IDs happen
            // to match its own FM feed. Only the FM owner should extend that feed.
            bool queueChanged = update.Queue is { Length: > 0 } ids &&
                (update.StartsQueue || _listenTogetherSession is { IsHost: false, IsReady: false } ||
                 !ids.SequenceEqual(_playbackQueue.CurrentQueue.Select(song => song.Id)));
            if (update.StartsQueue) CancelPendingInsertions();
            bool batchChanged = update.Insertions != null;
            if (queueChanged || batchChanged)
            {
                var known = _playbackQueue.CurrentQueue.Concat(_playbackQueue.InjectionChain)
                    .GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
                if (selected != null) known[selected.Id] = selected;
                SongInfo Resolve(string id) => known.TryGetValue(id, out var song) ? song :
                    new SongInfo { Id = id, Name = L.T("Listen Together song"), ViewSource = ListenTogetherViewSource };
                if (queueChanged)
                    _playbackQueue.ReplaceSharedQueue(update.Queue!.Select(Resolve).ToList(),
                        ListenTogetherViewSource, selected, update.StartsQueue);
                if (batchChanged)
                    _playbackQueue.SetSharedInjections(update.Insertions!.Select(Resolve).ToList(),
                        update.InsertionIndex, ListenTogetherViewSource);
            }

            // A remote pause/seek is not a manual selection. Rebuilding from the
            // current queue here used to rename the entire FM feed and lose its cursor.
            bool moved = !ReferenceEquals(previousSong, selected);
            if (selected != null && (update.Playback != null || queueChanged))
            {
                int previousIndex = _playbackQueue.QueueIndex;
                bool wasInserted = _playbackQueue.IsInInjection;
                var move = _playbackQueue.SynchronizeCurrent(selected, selected.ViewSource);
                moved |= previousIndex != _playbackQueue.QueueIndex || wasInserted != _playbackQueue.IsInInjection;
                if (moved && move.Route == PlaybackRoute.Queue && IsPersonalFmViewSource(_playbackQueue.QueueSource))
                    UpdatePersonalFmPlaybackFocus(selected, move.QueueIndex);
            }

            var previousMode = _audioEngine.PlayMode;
            if (update.PlayMode != null)
            {
                _audioEngine.PlayMode = update.PlayMode switch
                {
                    "RANDOM" => PlayMode.Random,
                    "SINGLE_LOOP" => PlayMode.LoopOne,
                    "ORDER_LOOP" => update.StopAtEnd ? PlayMode.Sequential : PlayMode.Loop,
                    _ => previousMode
                };
                UpdatePlaybackOrderMenuCheck();
            }
            if (queueChanged || batchChanged || moved || previousMode != _audioEngine.PlayMode)
                RefreshNextSongPreload();
            LogListenTogetherQueue(update.QueueCompleted ? "end" : queueChanged ? "playlist" :
                batchChanged ? "insertion" : moved ? "track" : "sync");
            RefreshListenTogetherPlaybackDisplay();
        }

        private async Task LoadQueuedSongDetailsAsync(SongInfo song, CancellationToken token)
        {
            // The playlist contains IDs only. Enrich the item in place when it is
            // actually needed, including when a gapless preload is the first consumer.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var details = await _apiClient.GetSongDetailAsync(new[] { song.Id }, timeout.Token).ConfigureAwait(false);
                timeout.Token.ThrowIfCancellationRequested();
                var detail = details.FirstOrDefault(item => item.Id == song.Id);
                if (detail == null) return;
                song.Name = detail.Name;
                song.Artist = detail.Artist;
                song.ArtistIds = detail.ArtistIds;
                song.ArtistNames = detail.ArtistNames;
                song.Album = detail.Album;
                song.AlbumId = detail.AlbumId;
                song.Duration = detail.Duration;
                song.PicUrl = detail.PicUrl;
                song.RequiresVip = detail.RequiresVip;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                // The ID may still be playable when the metadata service times out.
                DebugLogger.Log(DebugLogger.LogLevel.Warning, "ListenTogether", $"Song details unavailable: {ex.GetType().Name}");
            }
        }

        private void RefreshListenTogetherPlaybackUi(bool timelineChanged)
        {
            if (_audioEngine == null || _isApplicationExitRequested) return;
            var song = _audioEngine.CurrentSong;
            var state = _audioEngine.GetPlaybackState();
            var timeline = NormalizePlaybackTimelineForUi(_audioEngine.GetPosition(), _audioEngine.GetDuration());
            if (timelineChanged)
            {
                _positionCoordinator?.OnPositionSynchronized(song?.Id, timeline.Position);
                _lyricSeekVersion = 0;
                _lyricSeekTarget = _keyboardScrubTarget = null;
                CancelPendingLyricSpeech();
            }

            lock (_stateCacheLock)
            {
                Interlocked.Increment(ref _timelineRevision);
                _cachedPosition = timeline.Position;
                _cachedDuration = timeline.Duration;
                _cachedPlaybackState = state;
            }
            UpdateUIForPlaybackState(state);
            currentSongLabel.Text = song == null ? L.T("Nothing playing") : (song.IsTrial ? L.F($"{song.Name} (preview)") : song.Name) + " - " + song.Artist;
            UpdatePlayButtonDescription(song);
            UpdateTrayIconTooltip(song);
            if (!_isUserDragging && !_lyricSeekTarget.HasValue && !_keyboardScrubTarget.HasValue)
            {
                UpdateProgressTrackBarDisplay(timeline.Position, timeline.Duration, announceWhenFocused: true);
                UpdateLyricsAt(timeline.Position, force: timelineChanged);
            }

            RefreshListenTogetherPlaybackDisplay();
        }

        private sealed class ListenTogetherPlaybackTarget : IListenTogetherPlaybackTarget
        {
            private readonly MainForm _owner;
            private readonly Action _ensureCurrent;
            public ListenTogetherPlaybackTarget(MainForm owner, Action ensureCurrent) { _owner = owner; _ensureCurrent = ensureCurrent; }
            public string SongId => _owner._audioEngine.CurrentSong?.Id ?? "";
            public PlaybackState State => _owner._audioEngine.GetPlaybackState();
            public double Position => _owner._audioEngine.GetPosition();
            public double Duration => _owner._audioEngine.GetDuration();
            public async Task LoadAsync(string songId, CancellationToken token)
            {
                // Reuse the queue item, including the FM recommendation context and any
                // prepared URL. Only a genuinely unknown song needs a detail request.
                var detail = _owner._playbackQueue.InjectionChain.Concat(_owner._playbackQueue.CurrentQueue)
                    .FirstOrDefault(song => song.Id == songId &&
                    !NeedsPlaylistSongDetails(song));
                if (detail == null)
                {
                    detail = (await _owner._apiClient.GetSongDetailAsync(new[] { songId }, token)).FirstOrDefault(s => s.Id == songId)
                        ?? throw new InvalidOperationException(L.T("Could not retrieve the song playing in the room."));
                    _ensureCurrent();
                    detail.ViewSource = ListenTogetherViewSource;
                    _owner._playbackQueue.TryUpdateSongDetail(detail);
                }
                await _owner.PlaySongDirectWithCancellation(detail, parentToken: token);
            }
            public void Pause() => _owner._audioEngine.Pause();
            public void Resume() => _owner._audioEngine.Resume();
            public Task<bool> SeekAsync(double position, CancellationToken token) =>
                _owner._audioEngine.SetPositionWithCacheWaitAsync(position, 12000, token, waitTargetOnly: true);
            public void RefreshPresentation(bool timelineChanged) => _owner.RefreshListenTogetherPlaybackUi(timelineChanged);
        }

        private bool DeferCloseForListenTogether(FormClosingEventArgs e)
        {
            if (_listenTogetherCloseReady || (!_listenTogetherClosing && _listenTogetherSession == null && !_listenTogetherBusy)) return false;
            e.Cancel = true;
            if (_listenTogetherClosing) return true;
            _listenTogetherClosing = true;
            FinishListenTogetherBeforeCloseAsync().SafeFireAndForget("close listen together");
            return true;
        }

        private async Task FinishListenTogetherBeforeCloseAsync()
        {
            try { await StopOfficialListenTogetherAsync(); }
            finally
            {
                _listenTogetherCloseReady = true;
                if (!IsDisposed) BeginInvoke(new Action(Close));
            }
        }
    }
}
