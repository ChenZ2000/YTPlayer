using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using YTPlayer.Core;
using YTPlayer.Core.Lyrics;
using YTPlayer.Models;
using YTPlayer.Utils;

namespace YTPlayer
{
    public partial class MainForm
    {
        // The UI thread owns the lyric cursor. Only the normal UI timer consumes
        // playback samples. Input previews and final seek results bypass the timer.
        private long _lyricLoadVersion;
        private long _lyricSeekVersion;
        private long _lyricGestureEpoch;
        private long _timelineRevision;
        private double? _lyricSeekTarget;
        private double? _keyboardScrubTarget;
        private TimeSpan? _lastLyricPlaybackPosition;
        private bool _lyricPreview;
        private bool _lyricSpeechActive;
        private long _lyricSpeechStarted;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal Func<string, bool> GlobalLyricSpeaker { get; init; } = TtsHelper.TrySpeakNvdaLyric;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal Func<bool> HasLyricKeyboardFocus { get; init; } = ForegroundWindowHelper.HasKeyboardFocusInProcess;

        private bool CanSpeakCurrentLyric => CurrentLyricMode switch
        {
            LyricOutputMode.Desktop => _desktopLyrics?.Visible == true,
            LyricOutputMode.InApp => Visible && WindowState != System.Windows.Forms.FormWindowState.Minimized &&
                HasLyricKeyboardFocus(),
            _ => false
        };

        private async Task LoadLyrics(SongInfo song, CancellationToken cancellationToken = default)
        {
            long previous = Interlocked.Read(ref _lyricLoadVersion);
            if (cancellationToken.IsCancellationRequested || !ReferenceEquals(song, _audioEngine?.CurrentSong)) return;
            long request = previous + 1;
            if (Interlocked.CompareExchange(ref _lyricLoadVersion, request, previous) != previous) return;
            string songId = song.Id;
            bool Current() => !_isFormClosing && !IsDisposed && !cancellationToken.IsCancellationRequested &&
                request == Interlocked.Read(ref _lyricLoadVersion) && ReferenceEquals(song, _audioEngine?.CurrentSong) &&
                string.Equals(song.Id, songId, StringComparison.Ordinal);
            if (!Current()) return;

            LoadedLyricsContext? context;
            try { context = await _lyricsLoader.LoadLyricsAsync(songId, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Debug.WriteLine("[Lyrics] 加载失败: " + ex.Message);
                context = null;
            }
            // A cancelled or slower request cannot clear the new track's lyrics.
            if (!Current() || !IsHandleCreated) return;
            try
            {
                SafeInvoke(() =>
                {
                    if (Current()) ApplyLoadedLyricsContext(context, forceImmediateUpdate: true);
                });
            }
            catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
        }

        private void ResetTrackLyrics()
        {
            Interlocked.Increment(ref _lyricLoadVersion);
            var song = _audioEngine?.CurrentSong;
            lock (_stateCacheLock)
            {
                Interlocked.Increment(ref _timelineRevision);
                _cachedPosition = 0;
            }
            SafeInvoke(() =>
            {
                if (IsDisposed || !ReferenceEquals(song, _audioEngine?.CurrentSong)) return;
                _lyricSeekTarget = _keyboardScrubTarget = null;
                _lyricSeekVersion = 0;
                CancelPendingLyricSpeech();
                ApplyLoadedLyricsContext(null);
            });
        }

        private void ApplyLoadedLyricsContext(LoadedLyricsContext? context, bool forceImmediateUpdate = false)
        {
            if (context != null && _audioEngine?.CurrentSong != null &&
                !string.Equals(context.SongId, _audioEngine.CurrentSong.Id, StringComparison.Ordinal)) return;
            _currentLyricsContext = context;
            _displayedLyric = null;
            RefreshDesktopLyricCommands();
            _lastLyricPlaybackPosition = null;
            if (context == null || !context.HasLyrics)
            {
                _lyricsDisplayManager?.Clear();
                return;
            }

            CacheLoadedLyricsContext(context);
            _lyricsDisplayManager.LoadLyrics(context.LyricsData);
            if (!forceImmediateUpdate) return;
            double target = _isUserDragging ? progressTrackBar.VisualPosition :
                _lyricSeekTarget ?? _keyboardScrubTarget ?? _audioEngine?.GetPosition() ?? GetCachedPosition();
            if (_isUserDragging || _lyricSeekTarget.HasValue || _keyboardScrubTarget.HasValue)
                UpdateLyricsAt(target, preview: true, force: true);
            else
                AcceptLyricPosition(target);
        }

        private void UpdateLyricsAt(double seconds, bool preview = false, bool force = false)
        {
            _desktopLyrics?.SetProgress(seconds, GetCachedDuration());
            if (_lyricsDisplayManager == null || !_lyricsCacheManager.HasLyrics || !double.IsFinite(seconds) ||
                seconds < 0 || seconds >= TimeSpan.MaxValue.TotalSeconds) return;
            if (_currentLyricsContext != null && _audioEngine?.CurrentSong != null &&
                _currentLyricsContext.SongId != _audioEngine.CurrentSong.Id) return;

            TimeSpan position = TimeSpan.FromSeconds(seconds);
            if (!preview && !force && position == _lastLyricPlaybackPosition) return;
            if (preview || force || (_lastLyricPlaybackPosition is TimeSpan last &&
                (position < last || (position - last).TotalSeconds > 1.5)))
                _lastLyricPlaybackPosition = null;

            _lyricPreview = preview;
            try
            {
                if (force) _lyricsDisplayManager.ForceUpdate(position);
                else _lyricsDisplayManager.UpdatePosition(position);
            }
            finally { _lyricPreview = false; }
            if (!preview) _lastLyricPlaybackPosition = position;
        }

        private void OnLyricUpdated(object? sender, LyricUpdateEventArgs e)
        {
            if (IsDisposed || _isFormClosing || !ReferenceEquals(sender, _lyricsDisplayManager)) return;
            if (!e.IsNewLine) return;
            _displayedLyric = e.CurrentLine;
            if (CurrentLyricMode == LyricOutputMode.Off) return;
            if (CurrentLyricMode == LyricOutputMode.InApp) RefreshInAppLyrics();
            else RefreshDesktopLyrics(e.Position.TotalSeconds);
            if (!_lyricPreview && e.CurrentLine != null) SpeakLyricFrame(e.Position);
        }

        private void RefreshInAppLyrics()
        {
            bool show = CurrentLyricMode == LyricOutputMode.InApp;
            lyricsLabel.Visible = show;
            string text = !show || (_displayedLyric == null && _lyricsCacheManager?.HasLyrics == true)
                ? string.Empty : _lyricsDisplayManager?.GetFormattedLyricText(_displayedLyric) ?? L.T("No lyrics available");
            if (lyricsLabel.Text != text) lyricsLabel.Text = text;
            lyricsLabel.AccessibleName = !show ? string.Empty :
                string.IsNullOrEmpty(text) ? L.T("No lyrics available") : L.F($"Current lyrics: {text}");
        }

        private void SpeakLyricFrame(TimeSpan position)
        {
            // Collect short intervening lines only on a normal forward tick.
            var lines = _lastLyricPlaybackPosition is TimeSpan previous && previous < position
                ? _lyricsCacheManager.GetLinesBetween(previous, position)
                : _lyricsCacheManager.GetLinesAtTime(position);
            var segments = lines.GroupBy(line => line.Time)
                .SelectMany(group => group.SelectMany(_lyricsDisplayManager.GetSpeechSegments)
                    .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal));
            string text = string.Join(L.T(", "), segments);
            // Gate the whole send, including Boy and the narrator fallback.
            // Background UIA notifications are still spoken by some readers.
            if (string.IsNullOrWhiteSpace(text) || !CanSpeakCurrentLyric) return;
            // Ordering is important: independent Task.Run calls can arrive
            // after a newer seek, or read a later line before an earlier one.
            _lyricSpeechStarted = Environment.TickCount64;
            _lyricSpeechActive = TtsHelper.SpeakLyric(text, NotifyLyric,
                CurrentLyricMode == LyricOutputMode.Desktop ? GlobalLyricSpeaker : null);
        }

        private void CancelPendingLyricSpeech()
        {
            // Avoid cancelling a reader's unrelated speech long after the lyric ended.
            if (_lyricSpeechActive && Environment.TickCount64 - _lyricSpeechStarted < 8000 && CanSpeakCurrentLyric)
                TtsHelper.StopSpeaking();
            _lyricSpeechActive = false;
            _lastLyricPlaybackPosition = null;
        }

        private void RequestSeekAndResetLyrics(double targetPosition, bool preview = false)
        {
            if (!double.IsFinite(targetPosition)) return;
            TryCancelPendingLongSeek();
            if (_seekManager != null)
            {
                _seekManager.RequestSeek(targetPosition, preview);
                return;
            }
            NotifyListenTogetherLocalControl();
            CancelPendingLyricSpeech();
            bool success = _audioEngine?.SetPosition(targetPosition) == true;
            if (success && !preview) Interlocked.Increment(ref _listenTogetherSeekVersion);
            AcceptLyricPosition(success ? targetPosition : _audioEngine?.GetPosition() ?? 0, preview);
        }

        private void OnSeekRequested(object? sender, SeekManager.SeekRequestEventArgs e)
        {
            NotifyListenTogetherLocalControl();
            _positionCoordinator?.OnSeekRequested(e.TargetSeconds, e.IsPreview, e.Version);
            _lyricGestureEpoch = Interlocked.Read(ref _progressGestureEpoch);
            _lyricSeekVersion = e.Version;
            _lyricSeekTarget = e.TargetSeconds;
            _keyboardScrubTarget = e.IsPreview ? e.TargetSeconds : null;
            CancelPendingLyricSpeech();
            double target = _isUserDragging ? progressTrackBar.VisualPosition : e.TargetSeconds;
            UpdateLyricsAt(target, preview: true);
            if (!_isUserDragging)
            {
                double duration = GetCachedDuration();
                UpdateProgressTrackBarDisplay(target, duration > 0 ? duration : _audioEngine?.GetDuration() ?? 0, announceWhenFocused: true);
            }
        }

        private void OnSeekExecuted(object? sender, SeekManager.SeekExecutionEventArgs e)
        {
            if (IsDisposed || !IsHandleCreated || _isFormClosing) return;
            try
            {
                SafeInvoke(() =>
                {
                    if (IsDisposed || _isFormClosing || e.Version != _lyricSeekVersion ||
                        _lyricGestureEpoch != Interlocked.Read(ref _progressGestureEpoch)) return;
                    _lyricSeekVersion = 0;
                    _lyricSeekTarget = null;
                    _positionCoordinator?.OnSeekExecuted(e.TargetSeconds, e.Success, e.IsPreview, e.Version);
                    if (e.Success && !e.IsPreview) Interlocked.Increment(ref _listenTogetherSeekVersion);
                    if (_isUserDragging || e.IsPreview) return;
                    double actual = _audioEngine?.GetPosition() ?? e.TargetSeconds;
                    // BASS rounds to a sample boundary. Respect a decoder which
                    // has already advanced while the UI delegate was queued.
                    double final = e.Success && (!double.IsFinite(actual) || actual < e.TargetSeconds ||
                        actual - e.TargetSeconds >= 6) ? e.TargetSeconds : actual;
                    AcceptLyricPosition(final);
                });
            }
            catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
        }

        private void AcceptLyricPosition(double position, bool preview = false)
        {
            if (!double.IsFinite(position) || position < 0) return;
            lock (_stateCacheLock)
            {
                // Reject an older state-loop sample still in transit.
                Interlocked.Increment(ref _timelineRevision);
                _cachedPosition = position;
            }
            UpdateLyricsAt(position, preview, force: true);
            if (!_isUserDragging) UpdateProgressTrackBarDisplay(position, GetCachedDuration(), announceWhenFocused: false);
        }

        private void FinishDirectionalSeek()
        {
            if (_keyboardScrubTarget is double target)
            {
                _keyboardScrubTarget = null;
                if (_lyricGestureEpoch == Interlocked.Read(ref _progressGestureEpoch))
                    RequestSeekAndResetLyrics(target);
            }
            _seekManager?.FinishSeek();
        }
    }
}
