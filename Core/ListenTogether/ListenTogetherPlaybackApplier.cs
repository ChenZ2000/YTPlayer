using System;
using System.Threading;
using System.Threading.Tasks;
using YTPlayer.Core.Playback;

namespace YTPlayer.Core.ListenTogether
{
    public interface IListenTogetherPlaybackTarget
    {
        string SongId { get; }
        PlaybackState State { get; }
        double Position { get; }
        double Duration { get; }
        Task LoadAsync(string songId, CancellationToken token);
        void Pause();
        void Resume();
        Task<bool> SeekAsync(double position, CancellationToken token);
        void RefreshPresentation(bool timelineChanged);
    }

    /// <summary>Applies room transport state before publishing the resulting UI snapshot.</summary>
    public static class ListenTogetherPlaybackApplier
    {
        public static async Task ApplyAsync(ListenTogetherPlaybackSnapshot snapshot, IListenTogetherPlaybackTarget player,
            Action ensureCurrent, CancellationToken token, Func<long>? now = null)
        {
            void Check() { token.ThrowIfCancellationRequested(); ensureCurrent(); }
            // A seek sent just before EOF can arrive after the last sample.
            // Leave a short playable tail so the decoder emits its normal END
            // event and the queue owner still chooses the next song.
            double Target() => Math.Clamp(snapshot.EstimatePositionSeconds(now?.Invoke()), 0,
                player.Duration > 0 ? Math.Max(0, player.Duration - 0.15) : double.MaxValue);

            Check();
            bool changed = player.SongId != snapshot.SongId || player.State == PlaybackState.Idle || player.State == PlaybackState.Stopped;
            if (changed)
            {
                await player.LoadAsync(snapshot.SongId, token);
                Check();
                if (player.SongId != snapshot.SongId || player.State == PlaybackState.Idle || player.State == PlaybackState.Stopped)
                    throw new InvalidOperationException(L.T("Cannot play the room’s track on this device. Check your connection and access to the song."));
            }
            // Pause immediately, including during buffering, before any cache wait for a seek.
            if (!snapshot.IsPlaying) player.Pause();
            double tolerance = snapshot.IsPlaying ? 2 : 0.75;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Check();
                double position = Target();
                if (Math.Abs(player.Position - position) < tolerance) break;
                bool sought = await player.SeekAsync(position, token);
                Check();
                if (!sought)
                {
                    // The decoder can catch up while the cache waiter times out.
                    if (Math.Abs(player.Position - Target()) >= tolerance)
                        throw new ListenTogetherCachePendingException();
                    changed = true;
                    break;
                }
                changed = true;
                // A playing room advances while this device waits for cached audio. Recalculate
                // the target once before resuming, rather than resuming at the stale wait target.
                if (!snapshot.IsPlaying) break;
            }
            Check();
            if (snapshot.IsPlaying && player.State == PlaybackState.Paused) player.Resume();
            if (snapshot.IsPlaying && player.State != PlaybackState.Playing && player.State != PlaybackState.Buffering)
                throw new InvalidOperationException(L.T("Playback has not started on this device yet."));
            if (!snapshot.IsPlaying && player.State != PlaybackState.Paused)
                throw new InvalidOperationException(L.T("Playback has not paused on this device yet."));
            Check();
            player.RefreshPresentation(changed);
        }
    }
}
