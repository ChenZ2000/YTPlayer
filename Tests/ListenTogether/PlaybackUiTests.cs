using YTPlayer.Core.ListenTogether;
using YTPlayer.Core.Playback;

internal static class PlaybackUiTests
{
    public static async Task RunAsync()
    {
        var buttonText = typeof(YTPlayer.MainForm).GetMethod("BuildPlayPauseButtonText", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var statusText = typeof(YTPlayer.MainForm).GetMethod("GetPlaybackStatusText", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        foreach (var (state, button, status) in new[] {
            (PlaybackState.Playing, "暂停", "正在播放"), (PlaybackState.Paused, "播放", "已暂停"),
            (PlaybackState.Buffering, "缓冲中...", "正在缓冲"), (PlaybackState.Loading, "加载中...", "正在加载"),
            (PlaybackState.Stopped, "播放", "已停止") })
            Program.Check(Equals(buttonText.Invoke(null, new object?[] { state, null }), button) &&
                Equals(statusText.Invoke(null, new object[] { state }), status), "main button, tray and room summary status: " + state);
        var positions = new PositionCoordinator();
        positions.ResetForTrack("186016");
        positions.OnSeekRequested(90, false, 1);
        positions.OnSeekExecuted(90, true, false, 1);
        positions.OnPositionSynchronized("186016", 12);
        Program.Check(positions.GetEffectivePosition(12, 180, false) == 12 &&
            positions.GetSeekBasePosition(12, 180, false) == 12, "room seek replaces stale UI progress and next keyboard-seek base");
        positions.OnSeekRequested(30, false, 2);
        Program.Check(positions.GetSeekBasePosition(12, 180, false) == 30, "local seek still works after room progress update");

        var machine = new PlaybackStateMachine();
        machine.TransitionTo(PlaybackState.Loading); machine.TransitionTo(PlaybackState.Buffering);
        Program.Check(machine.TransitionTo(PlaybackState.Paused) && machine.CurrentState == PlaybackState.Paused,
            "buffering can transition to paused for synchronized transport and UI");

        SyncHealthTests();
        long now = 100000;
        ListenTogetherPlaybackSnapshot Snapshot(bool playing, double position = 42) => new()
        { SongId = "186016", IsPlaying = playing, PositionSeconds = position, UpdatedUnixMilliseconds = now };
        var player = new Player { State = PlaybackState.Buffering };
        await ListenTogetherPlaybackApplier.ApplyAsync(Snapshot(false), player, () => { }, default, () => now);
        Program.Check(player.Events.SequenceEqual(new[] { "pause", "seek", "refresh" }), "remote pause takes effect before cache wait and UI refresh");
        Program.Check(player.Presentation == (PlaybackState.Paused, 42.0) && player.TimelineChanged, "UI receives final paused progress");

        player = new Player { State = PlaybackState.Paused };
        player.OnSeek = _ => { if (player.Seeks.Count == 1) now += 5000; };
        await ListenTogetherPlaybackApplier.ApplyAsync(Snapshot(true, 30), player, () => { }, default, () => now);
        Program.Check(player.Seeks.SequenceEqual(new[] { 30.0, 35.0 }), "cache wait recalculates current playing room position");
        Program.Check(player.Events[^2] == "resume" && player.Presentation == (PlaybackState.Playing, 35.0),
            "resume and presentation occur after fresh seek");

        player = new Player { State = PlaybackState.Playing };
        await ListenTogetherPlaybackApplier.ApplyAsync(Snapshot(true, 182), player, () => { }, default, () => now);
        Program.Check(player.Seeks.Count == 1 && player.Seeks[0] < 180 && player.Seeks[0] > 179.5,
            "a late near-end seek leaves the decoder a playable tail instead of seeking past EOF");

        player = new Player { State = PlaybackState.Stopped };
        await ListenTogetherPlaybackApplier.ApplyAsync(Snapshot(false), player, () => { }, default, () => now);
        Program.Check(player.Events[0] == "load" && player.Presentation.State == PlaybackState.Paused,
            "same song with stopped stream reloads before synchronized pause");

        player = new Player { SeekSucceeds = false };
        await ExpectFailure(() => ListenTogetherPlaybackApplier.ApplyAsync(Snapshot(false), player, () => { }, default, () => now));
        Program.Check(player.State == PlaybackState.Paused && !player.Events.Contains("refresh"), "failed seek stays paused and is not acknowledged by UI");

        player = new Player { SeekSucceeds = false };
        player.OnSeek = pos => { now += 12000; player.Position = pos + 11.6; };
        await ListenTogetherPlaybackApplier.ApplyAsync(Snapshot(true), player, () => { }, default, () => now);
        Program.Check(player.Events.Last() == "refresh", "a cache timeout is harmless if audio caught up to the current room clock");

        player = new Player { State = PlaybackState.Paused, ResumeSucceeds = false, Position = 42 };
        await ExpectFailure(() => ListenTogetherPlaybackApplier.ApplyAsync(Snapshot(true), player, () => { }, default, () => now));
        Program.Check(!player.Events.Contains("refresh"), "failed resume cannot be reported as synchronized playing");

        bool superseded = false;
        player = new Player { State = PlaybackState.Paused, OnSeek = _ => superseded = true };
        try
        {
            await ListenTogetherPlaybackApplier.ApplyAsync(Snapshot(true), player,
                () => { if (superseded) throw new ListenTogetherLocalChangeException(); }, default, () => now);
            throw new Exception("Expected local action supersession");
        }
        catch (ListenTogetherLocalChangeException) { }
        Program.Check(!player.Events.Contains("resume") && !player.Events.Contains("refresh"), "late remote seek does not resume or redraw over a newer user action");

        using var cancellation = new CancellationTokenSource();
        player = new Player { OnSeek = _ => cancellation.Cancel() };
        try
        {
            await ListenTogetherPlaybackApplier.ApplyAsync(Snapshot(false), player, () => { }, cancellation.Token, () => now);
            throw new Exception("Expected cancelled room update");
        }
        catch (OperationCanceledException) { }
        Program.Check(!player.Events.Contains("refresh"), "leaving during cache wait prevents late UI update");
    }

    private static void SyncHealthTests()
    {
        var health = new ListenTogetherSyncHealth();
        var playback = new ListenTogetherPlaybackSnapshot { IsPlaying = true, SongId = "123" };
        var cache = new ListenTogetherCachePendingException();
        var network = new HttpRequestException("offline");
        int interruptions = 0;
        for (int i = 0; i < 90; i++)
        {
            playback.PositionSeconds = i * 2;
            Exception? error = (i % 5) switch { 0 => cache, 3 => network, _ => null };
            if (health.Observe(i * 2000, playback, error) != null) interruptions++;
        }
        Program.Check(interruptions == 0 && !health.WarningActive, "three minutes of jitter: no user-visible failure");
        for (int i = 0; i < 10; i++)
        {
            playback.PositionSeconds += 14;
            if (health.Observe(180000 + 14000 * i, playback, cache) != null) interruptions++;
        }
        Program.Check(interruptions == 0 && health.NextDelayMs == 2000, "audio continues during cache waits: no warning or backoff");
        playback.IsBuffering = true;
        playback.PositionSeconds = 3;
        Program.Check(health.Observe(320000, playback, cache) == null && health.Observe(343999, playback) == null,
            "short cache stalls have no visible side effects");
        Program.Check(health.Observe(344000, playback, cache)?.Contains("缓存") == true && health.WarningActive,
            "stationary playback is reported after the grace period");
        Program.Check(health.Observe(410000, playback, cache) == null && health.WarningActive, "persistent wait is announced once");
        playback.IsBuffering = false;
        playback.PositionSeconds = 5;
        health.Observe(412000, playback);
        Program.Check(health.WarningActive && health.Observe(440000, playback, cache) == null, "one good poll does not re-arm announcements");
        for (int i = 0; i < 3; i++) { playback.PositionSeconds += 2; health.Observe(442000 + i * 2000, playback); }
        Program.Check(!health.WarningActive, "stable recovery restores ordinary status");
        Program.Check(health.Observe(448000, playback, network) == null && health.NextDelayMs == 4000 &&
            health.Observe(452000, playback, network) == null && health.NextDelayMs == 6000, "isolated network errors retry quietly");
        Program.Check(health.Observe(458000, playback, network)?.Contains("offline") == true &&
            health.Observe(466000, playback, network) == null, "sustained transport failure reported only once");
        Program.Check(health.Observe(468000, playback) == null && health.NextDelayMs == 2000 && health.WarningActive,
            "backoff clears before a warning is re-armed");
        health.Observe(468150, playback);
        health.Observe(468300, playback);
        Program.Check(health.WarningActive && health.Observe(468450, playback, network) == null,
            "a burst of local changes cannot re-arm a speech warning");
        Program.Check(health.IsBackingOff && health.DelayFor(true) == 4000 && health.DelayFor(true, true) == 4000,
            "even waiting for the next track cannot bypass backoff");
        for (int i = 0; i < 5; i++) health.Observe(473000 + i * 1000, playback);
        Program.Check(!health.WarningActive && health.DelayFor(true) == 1000 && health.DelayFor(false) == 2000 &&
            health.DelayFor(true, true) == 400 && health.DelayFor(false, true) == 2000,
            "four seconds of healthy samples restore fast paired and quiet idle cadence");
        int reports = 0;
        for (int i = 0; i < 240; i++)
        {
            if (health.Observe(480000 + i * 150, playback, i % 8 == 0 ? network : null) != null) reports++;
        }
        Program.Check(reports == 0 && !health.WarningActive, "fast key bursts and intermittent network errors stay silent");
    }

    private static async Task ExpectFailure(Func<Task> operation)
    {
        try { await operation(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Expected playback application failure");
    }

    private sealed class Player : IListenTogetherPlaybackTarget
    {
        public string SongId { get; private set; } = "186016";
        public PlaybackState State { get; set; } = PlaybackState.Playing;
        public double Position { get; set; }
        public double Duration => 180;
        public bool SeekSucceeds = true, ResumeSucceeds = true, TimelineChanged;
        public Action<double>? OnSeek;
        public readonly List<string> Events = new();
        public readonly List<double> Seeks = new();
        public (PlaybackState State, double Position) Presentation;
        public Task LoadAsync(string id, CancellationToken token)
        { Events.Add("load"); SongId = id; State = PlaybackState.Playing; return Task.CompletedTask; }
        public void Pause() { Events.Add("pause"); State = PlaybackState.Paused; }
        public void Resume() { Events.Add("resume"); if (ResumeSucceeds) State = PlaybackState.Playing; }
        public async Task<bool> SeekAsync(double position, CancellationToken token)
        {
            Events.Add("seek"); Seeks.Add(position);
            await Task.Yield(); OnSeek?.Invoke(position);
            if (SeekSucceeds) Position = position;
            return SeekSucceeds;
        }
        public void RefreshPresentation(bool timelineChanged)
        { Events.Add("refresh"); Presentation = (State, Position); TimelineChanged = timelineChanged; }
    }
}
