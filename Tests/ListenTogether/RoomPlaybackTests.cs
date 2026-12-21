using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using YTPlayer;
using YTPlayer.Core;
using YTPlayer.Core.ListenTogether;
using YTPlayer.Core.Playback;
using YTPlayer.Models;
using static Program;

internal static class RoomPlaybackTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    internal static async Task CheckPlaylistSyncAsync()
    {
        var fake = new FakeRoom();
        var room = new ListenTogetherSession(fake.Api, "123", () => fake.Now);
        var local = Local("185924", 0, false, fake.Now, new[] { "185924", "186016" });
        int Reports() => fake.Calls.Count(call => call.Path.EndsWith("sync/list/command/report"));
        Task Apply(ListenTogetherRemoteState update, CancellationToken token)
        {
            if (update.Playback != null) local.Playback = update.Playback;
            if (update.Queue != null) local.Queue = update.Queue;
            if (update.PlayMode != null) local.PlayMode = update.PlayMode;
            return Task.CompletedTask;
        }

        await room.StartAsync(null, () => local, Apply, default);
        var oldVersion = fake.PlaylistVersion;
        local.Queue = new[] { "185924", "186016", "347230" };
        await room.TickAsync(() => local, Apply, default);
        Check(Reports() == 2 && fake.Queue.Count == 3, "FM expansion publishes once");
        fake.PlaylistVersion = oldVersion;
        fake.Queue = new JArray("185924", "186016");
        fake.Command = FakeRoom.Remote("186016", false, ++fake.Now, 0);
        await room.TickAsync(() => local, Apply, default);
        Check(local.Queue.Length == 3 && local.Playback.SongId == "186016",
            "an older playlist cannot truncate FM or hide a newer transport command");
        await room.LeaveAsync(default);

        fake = new FakeRoom { Queue = new JArray(), PlayMode = "" };
        local.PlayMode = "RANDOM";
        fake.Command = FakeRoom.Remote("347230", false, fake.Now, 0);
        room = new ListenTogetherSession(fake.Api, "123", () => fake.Now);
        await room.StartAsync(new ListenTogetherInvitation("fixture", "456"), () => local, Apply, default);
        await room.TickAsync(() => local, Apply, default);
        Check(Reports() == 0 && local.Queue.SequenceEqual(new[] { "347230" }),
            "a late guest playlist cannot cause publication of the guest's unrelated local queue");
        fake.PlayMode = "ORDER_LOOP";
        fake.Queue = new JArray("186016", "347230", "347230", "invalid");
        await room.TickAsync(() => local, Apply, default);
        Check(Reports() == 0 && local.PlayMode == "ORDER_LOOP" && local.Queue.SequenceEqual(new[] { "186016", "347230" }),
            "apply a delayed list once, using the same ID normalization as on send");
        fake.Command = FakeRoom.Remote("185924", false, ++fake.Now, 0);
        await room.TickAsync(() => local, Apply, default);
        Check(Reports() == 0 && local.Playback.SongId == "185924", "a remote song outside the current list never echoes as REPLACE");
        fake.Queue.Add("185924");
        await room.TickAsync(() => local, Apply, default);
        Check(Reports() == 0 && local.Queue.Length == 3, "a subsequent real playlist can still supply the missing song");
        await room.LeaveAsync(default);
    }

    // Use real WinForms controls and the form's production capture/apply callbacks. No device,
    // account or stream is needed for an already-paused song at position zero.
    internal static void Run()
    {
        using var form = new MainForm(initializeRuntime: false);
        _ = form.Handle;
        object? Call(string name, params object[] args) => typeof(MainForm).GetMethod(name, Private)!.Invoke(form, args);
        T Get<T>(string name) => (T)typeof(MainForm).GetField(name, Private)!.GetValue(form)!;
        static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, Private)!.SetValue(target, value);

        var engine = (BassAudioEngine)RuntimeHelpers.GetUninitializedObject(typeof(BassAudioEngine));
        Set(engine, "_syncRoot", new object());
        var state = new PlaybackStateMachine();
        state.TransitionTo(PlaybackState.Loading);
        state.TransitionTo(PlaybackState.Playing);
        state.TransitionTo(PlaybackState.Paused);
        Set(engine, "_stateMachine", state);
        Set(form, "_audioEngine", engine);
        var config = new ConfigModel { PlaybackOrder = "顺序播放" };
        Set(form, "_config", config);
        engine.PlayMode = PlayMode.Sequential;
        var queue = Get<PlaybackQueueManager>("_playbackQueue");
        var songs = new[] { "185924", "186016", "347230" }.Select(id => new SongInfo { Id = id, Name = "Fixture " + id }).ToArray();
        Call("ResetPersonalFmCache", songs, 1);
        queue.TrySyncQueueWithView(songs, "personal_fm", 1);
        var localQueue = queue;
        Set(engine, "_currentSong", songs[1]);
        Call("PersistPlaybackState", true, false);
        var fake = new FakeRoom();
        var room = new ListenTogetherSession(fake.Api, "123", () => fake.Now);
        Set(form, "_listenTogetherSession", room);
        using var dialog = new ListenTogetherDialog();
        var summary = (TextBox)typeof(ListenTogetherDialog).GetField("_playbackTextBox", Private)!.GetValue(dialog)!;
        Set(form, "_listenTogetherDialog", dialog);
        Set(form, "_listenTogetherCancellation", new CancellationTokenSource());
        Call("BeginListenTogetherPlayback");
        queue = Get<PlaybackQueueManager>("_playbackQueue");
        ListenTogetherLocalState Capture() => (ListenTogetherLocalState)Call("CaptureListenTogetherState")!;
        Task Apply(ListenTogetherRemoteState update, CancellationToken token) =>
            (Task)Call("ApplyOfficialListenTogetherStateAsync", update, token)!;
        room.StartAsync(null, Capture, Apply, default).GetAwaiter().GetResult();
        Call("RefreshListenTogetherDialog");
        bool enabled = Get<ToolStripMenuItem>("sequentialMenuItem").Enabled;
        var menu = Get<ToolStripMenuItem>("playbackMenuItem").DropDownItems.OfType<ToolStripMenuItem>().ToArray();
        Check(menu.Length == 4 && menu.All(item => item.Enabled && item.Available &&
            !string.IsNullOrWhiteSpace(item.AccessibilityObject.Name)), "all four orders have enabled, named accessible menu entries");
        var modes = new List<PlayMode>();
        for (int i = 0; i < 4; i++)
        {
            var message = Message.Create(form.Handle, 0x0100, (IntPtr)Keys.R, IntPtr.Zero);
            Check((bool)Call("ProcessCmdKey", message, Keys.Control | Keys.R)!, "main form handles Ctrl+R with the room open");
            modes.Add(engine.PlayMode);
            Check(menu.Count(item => item.Checked) == 1 && menu[(i + 1) % 4].Checked,
                "Ctrl+R leaves exactly the selected order checked");
        }
        Get<ToolStripMenuItem>("sequentialMenuItem").PerformClick();
        fake.Command = FakeRoom.Remote(songs[1].Id, false, ++fake.Now, 0);
        room.TickAsync(Capture, Apply, default).GetAwaiter().GetResult();
        var more = new SongInfo { Id = "186017", Name = "Next recommendation" };
        int added = (int)Call("ApplyPersonalFmBatch", new List<SongInfo> { more }, true)!;
        Console.WriteLine($"Room controls: sequential enabled={enabled}, Ctrl+R={string.Join(",", modes)}, " +
            $"queue after remote pause={queue.QueueSource}, cursor={queue.QueueIndex}, changed view items={songs.Count(s => s.ViewSource != "personal_fm")}, " +
            $"FM added={added}, queue count={queue.QueueCount}, effective order={Call("ResolveEffectivePlayModeForPlayback", PlayMode.Random, songs[1])}");
        Check(enabled, "room keeps sequential menu accessible");
        Check(modes.SequenceEqual(new[] { PlayMode.Loop, PlayMode.LoopOne, PlayMode.Random, PlayMode.Sequential }),
            "Ctrl+R includes all four orders in a room");
        Check(queue.QueueSource == "personal_fm" && queue.QueueIndex == 1 && songs.All(s => s.ViewSource == "personal_fm"),
            "remote pause does not rebrand the host's FM feed or change its cursor");
        Check(added == 1 && queue.QueueCount == 4 && queue.CurrentQueue.Last() == more,
            "fresh recommendations reach the FM playback queue after a remote pause");
        Check(Equals(Call("ResolveEffectivePlayModeForPlayback", PlayMode.Random, songs[1]), PlayMode.Sequential),
            "FM still advances in recommendation order after a remote pause");
        room.TickAsync(Capture, Apply, default).GetAwaiter().GetResult();
        Check(fake.Queue.Count == 4, "a live FM expansion reaches the peer");
        Get<ToolStripMenuItem>("randomMenuItem").PerformClick();
        Check(engine.PlayMode == PlayMode.Random && Capture().PlayMode == "ORDER_LOOP" &&
            config.PlaybackOrder == "顺序播放", "FM reports the effective mode without saving the temporary choice");
        Get<ToolStripMenuItem>("sequentialMenuItem").PerformClick();
        Check(engine.PlayMode == PlayMode.Sequential && Get<ToolStripMenuItem>("sequentialMenuItem").Checked,
            "menu can return to ordered playback while in the room");
        Set(engine, "_currentSong", songs[2]);
        Apply(new ListenTogetherRemoteState { Playback = Capture().Playback }, default).GetAwaiter().GetResult();
        Check(queue.QueueIndex == 2 && queue.PredictNext(PlayMode.Sequential) == more, "remote switch predicts the correct FM successor");
        Apply(new ListenTogetherRemoteState { PlayMode = "SINGLE_LOOP" }, default).GetAwaiter().GetResult();
        Check(engine.PlayMode == PlayMode.LoopOne && Get<ToolStripMenuItem>("loopOneMenuItem").Checked &&
            config.PlaybackOrder == "顺序播放", "room mode updates live menu without changing local preference");
        Check(summary.ReadOnly && summary.Text.Contains("单曲循环") && summary.Text.Contains("4"),
            "accessible playback summary reports the active order and room count");
        Call("PersistPlaybackState", true, false);
        Check(config.LastPlayingSource == "personal_fm" && config.LastPlayingQueue.Count == 3 &&
            config.LastPlayingSongId == songs[1].Id, "saving other settings in a room preserves the last local resume state");
        ((Task)Call("StopOfficialListenTogetherAsync")!).GetAwaiter().GetResult();
        Check(Get<PlaybackQueueManager>("_playbackQueue") == localQueue && localQueue.QueueCount == 3 &&
            localQueue.QueueIndex == 2 && engine.CurrentSong == songs[2] && engine.PlayMode == PlayMode.Sequential,
            "exit restores original FM queue and order, anchoring a song that is in both lists");
        ((Task)Call("EnsurePersonalFmQueueExpandedForNextAsync", songs[2], true, CancellationToken.None)!).GetAwaiter().GetResult();
        Check(localQueue.PredictNext(PlayMode.Sequential) == more, "FM reuses previously fetched continuation after restoring a shorter queue");

        var pending = new SongInfo { Id = "919", Name = "Pending" };
        localQueue.SetPendingInjection(pending, "search:pending");
        var outside = new SongInfo { Id = "910", Name = "Guest track", ViewSource = "listen_together" };
        fake = new FakeRoom { FailEnd = true, Queue = new JArray(songs[0].Id, outside.Id), PlayMode = "RANDOM" };
        fake.Command = FakeRoom.Remote(outside.Id, false, fake.Now, 0);
        room = new ListenTogetherSession(fake.Api, "123", () => fake.Now);
        Set(form, "_listenTogetherSession", room);
        Set(form, "_listenTogetherCancellation", new CancellationTokenSource());
        Call("BeginListenTogetherPlayback");
        Set(engine, "_currentSong", outside);
        room.StartAsync(new ListenTogetherInvitation("fixture", "456"), Capture, Apply, default).GetAwaiter().GetResult();
        queue = Get<PlaybackQueueManager>("_playbackQueue");
        Check(queue.QueueCount == 2 && queue.QueueIndex == 1 && !queue.HasPendingInjection &&
            engine.PlayMode == PlayMode.Random && songs.All(song => song.ViewSource == "personal_fm"),
            "joining another playlist cannot mutate shared view entries or inherit a local pending song");
        var orderKey = Message.Create(form.Handle, 0x0100, (IntPtr)Keys.R, IntPtr.Zero);
        Check((bool)Call("ProcessCmdKey", orderKey, Keys.Control | Keys.R)! &&
            engine.PlayMode == PlayMode.Random && Get<PlayMode>("_listenTogetherLocalMode") == PlayMode.Loop &&
            config.PlaybackOrder == "顺序播放" && menu.All(item => item.Enabled && item.Available),
            "listener Ctrl+R selects a private next order without overriding the shared order");
        queue.SetPendingInjection(more, "personal_fm");
        Call("RefreshListenTogetherPlaybackDisplay");
        Check(summary.Text.Contains("待插播 1 首"), "room summary exposes the pending song count without announcing a warning");
        Apply(new ListenTogetherRemoteState { Queue = new[] { songs[0].Id, outside.Id, "912" } }, default).GetAwaiter().GetResult();
        Check(queue.QueueCount == 3 && queue.PredictNext(PlayMode.Random) == more,
            "appending a room recommendation preserves the listener's pending insertion");
        Apply(new ListenTogetherRemoteState { Queue = new[] { songs[0].Id, songs[1].Id } }, default).GetAwaiter().GetResult();
        Check(queue.IsInInjection && queue.PredictNext(PlayMode.Sequential) == songs[0],
            "if the current track is outside the new playlist, its first item is not skipped");
        Call("StartLocalRoomQueue");
        Check(engine.PlayMode == PlayMode.Loop && room.IsPlaybackOwner && !room.IsHost &&
            Get<ToolStripMenuItem>("loopMenuItem").Checked, "the next Enter applies the listener's preselected order while still a guest");
        ((Task)Call("StopOfficialListenTogetherAsync")!).GetAwaiter().GetResult();
        Check(room.IsActive && Get<PlaybackQueueManager>("_playbackQueue") == localQueue &&
            localQueue.IsInInjection && engine.CurrentSong == outside && engine.PlayMode == PlayMode.Sequential &&
            localQueue.PredictNext(PlayMode.Sequential) == pending, "failed leave restores local playback and retains retry");
        Call("PersistPlaybackState", true, false);
        Check(config.LastPlayingSource == "personal_fm" && config.LastPlayingSongId == songs[2].Id,
            "finishing an outside track cannot replace the saved local resume row");
        Get<ToolStripMenuItem>("loopMenuItem").PerformClick();
        fake.FailEnd = false;
        ((Task)Call("StopOfficialListenTogetherAsync")!).GetAwaiter().GetResult();
        Check(!room.IsActive && engine.PlayMode == PlayMode.Loop && config.PlaybackOrder == "列表循环",
            "retrying leave cannot roll back subsequent local choices");
        Check(localQueue.MoveNext(PlayMode.Sequential, true, "").Song == pending &&
            localQueue.MoveNext(PlayMode.Sequential, true, "").Song == more, "pending song then original FM successor play once");

        // A server-side end has no Exit button callback. Drive the production poll
        // loop so the test fails if restoration only happens on an explicit leave.
        Set(engine, "_currentSong", more);
        Set(form, "_loggedInUserId", 123L);
        fake = new FakeRoom { Queue = new JArray(localQueue.CurrentQueue.Select(s => s.Id)), PlayMode = "SINGLE_LOOP" };
        fake.Command = FakeRoom.Remote(more.Id, false, fake.Now, 0);
        room = new ListenTogetherSession(fake.Api, "123", () => fake.Now);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        Set(form, "_listenTogetherCancellation", lifetime);
        Set(form, "_listenTogetherSession", room);
        Call("BeginListenTogetherPlayback");
        room.StartAsync(new ListenTogetherInvitation("fixture", "456"), Capture, Apply, lifetime.Token).GetAwaiter().GetResult();
        Check(Get<PlaybackQueueManager>("_playbackQueue").QueueSource == "listen_together" && engine.PlayMode == PlayMode.LoopOne,
            "matching initial IDs do not make a guest extend its own FM feed");
        fake.InRoom = false;
        fake.Now += 20000;
        var loop = (Task)Call("RunListenTogetherLoopAsync", room, lifetime.Token)!;
        while (!loop.IsCompleted) { Application.DoEvents(); Thread.Sleep(10); }
        loop.GetAwaiter().GetResult();
        Check(Get<PlaybackQueueManager>("_playbackQueue") == localQueue && engine.PlayMode == PlayMode.Loop &&
            engine.CurrentSong == more && Get<ListenTogetherSession?>("_listenTogetherSession") == null,
            "room closed remotely restores queue and previous order without stopping audio");
    }
}
