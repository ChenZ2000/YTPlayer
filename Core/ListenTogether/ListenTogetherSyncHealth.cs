using System;

namespace YTPlayer.Core.ListenTogether
{
    // A late seek is retryable. Do not commit the sequence or label the
    // connection as broken simply because the local audio cache is behind.
    internal sealed class ListenTogetherCachePendingException : InvalidOperationException
    {
        internal ListenTogetherCachePendingException() : base(L.T("Buffering the Listen Together track…")) { }
    }

    /// <summary>One instance per room. Times are elapsed milliseconds, not the room clock.</summary>
    internal sealed class ListenTogetherSyncHealth
    {
        private int _failures;
        private long _firstFailure;
        private long? _stationarySince;
        private string? _track;
        private double _position;
        private int _healthySamples;
        private long _healthySince;

        internal bool WarningActive { get; private set; }
        internal int NextDelayMs => 2000 * (1 + _failures);
        internal bool IsBackingOff => _failures > 0;
        internal int DelayFor(bool activePair, bool awaitingTrack = false)
        {
            if (WarningActive || IsBackingOff || !activePair) return NextDelayMs;
            return awaitingTrack ? 400 : 1000;
        }

        // A non-null message is a transition, never an instruction to repeat
        // the last announcement. Keep the warning visible through brief recoveries.
        internal string? Observe(long now, ListenTogetherPlaybackSnapshot playback, Exception? error = null)
        {
            if (error != null && error is not ListenTogetherCachePendingException)
            {
                _healthySamples = 0;
                _stationarySince = null;
                if (_failures == 0) _firstFailure = now;
                _failures = Math.Min(_failures + 1, 6);
                long elapsed = now - _firstFailure;
                if (WarningActive || !(elapsed >= 10000 && _failures >= 3 || elapsed >= 25000 && _failures >= 2))
                    return null;
                WarningActive = true;
                return L.F($"Listen Together sync failed again. Retrying automatically. {error.Message}");
            }

            _failures = 0;
            bool cachePending = error is ListenTogetherCachePendingException || playback.IsBuffering;
            bool moved = _track != playback.SongId || Math.Abs(playback.PositionSeconds - _position) >= 0.5;
            if (moved || _stationarySince == null)
            {
                _track = playback.SongId;
                _position = playback.PositionSeconds;
                _stationarySince = now;
            }

            // A cache wait can outlive several polls while the song continues
            // playing normally. Only a lack of actual progress merits a warning.
            if (cachePending)
            {
                _healthySamples = 0;
                if (WarningActive || now - _stationarySince.Value < 24000) return null;
                WarningActive = true;
                return L.T("Listen Together playback stalled. Buffering and retrying automatically.");
            }

            if (!playback.IsPlaying || !playback.HasSong) _stationarySince = null;
            // Local actions can wake us well before the next scheduled sample.
            // Three quick actions must not re-arm the same spoken warning.
            if (WarningActive)
            {
                if (_healthySamples++ == 0) _healthySince = now;
                if (_healthySamples >= 3 && now - _healthySince >= 4000) WarningActive = false;
            }
            return null;
        }
    }
}
