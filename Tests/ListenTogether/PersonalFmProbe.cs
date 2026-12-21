using System.Diagnostics;
using System.Reflection;
using Newtonsoft.Json.Linq;
using YTPlayer;
using YTPlayer.Core;
using YTPlayer.Core.ListenTogether;
using YTPlayer.Core.Playback;
using YTPlayer.Models;
using static Program;

// Opt-in only. One actual, muted WinForms player and a separate room peer.
// The worker and this process each have a disposable YTPLAYER_ROOT.
internal static class PersonalFmProbe
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    internal static void Run(string[] accounts)
    {
        if (accounts.Length != 2) throw new ArgumentException("--dual-fm <host account> <guest account>");
        Control.CheckForIllegalCrossThreadCalls = true;
        using var form = new MainForm(initializeRuntime: false);
        _ = form.Handle;
        using var dialogs = new System.Windows.Forms.Timer { Interval = 100 };
        int errors = 0;
        dialogs.Tick += (_, _) =>
        {
            foreach (Form dialog in Application.OpenForms.Cast<Form>().Where(f => f.GetType().Name == "ThemedMessageBoxForm").ToArray())
            {
                errors++;
                dialog.DialogResult = DialogResult.Cancel;
            }
        };
        dialogs.Start();
        var test = RunAsync(form, accounts);
        while (!test.IsCompleted) { Application.DoEvents(); Thread.Sleep(5); }
        test.GetAwaiter().GetResult();
        Check(errors == 0, "no error dialogs during FM playback");
    }

    private static async Task RunAsync(MainForm form, string[] accounts)
    {
        object? Call(string name, params object?[] args) => typeof(MainForm).GetMethod(name, Private)!.Invoke(form, args);
        T Get<T>(string name) => (T)typeof(MainForm).GetField(name, Private)!.GetValue(form)!;
        void Set(string name, object value) => typeof(MainForm).GetField(name, Private)!.SetValue(form, value);
        PlaybackQueueManager Queue() => Get<PlaybackQueueManager>("_playbackQueue");
        async Task Until(Func<bool> predicate, string label, int seconds = 15)
        {
            var elapsed = Stopwatch.StartNew();
            while (!predicate() && elapsed.Elapsed.TotalSeconds < seconds) await Task.Delay(80);
            Check(predicate(), label);
        }

        var saved = JObject.Parse(File.ReadAllText(accounts[0]));
        using var client = new NeteaseApiClient();
        client.SetCookieString(saved.Value<string>("Cookie") ?? throw new Exception("Missing Cookie"));
        var api = client.CreateListenTogetherApi();
        await using var peer = await DualAccountProbe.Peer.StartAsync(accounts[1]);
        Check(peer.UserId != saved.Value<string>("UserId") &&
            (await api.StatusAsync(default)).Value<bool?>("inRoom") == false &&
            (await peer.Call("status")).Value<bool?>("inRoom") == false, "two distinct available accounts");
        using var engine = new BassAudioEngine();
        engine.SetVolume(0);
        CheckAudioRuntime(engine);
        engine.PlayMode = PlayMode.Sequential;
        string? failPreloadFor = null;
        int failedPreloads = 0;
        using var preloader = new NextSongPreloader(client, (song, quality, token) =>
        {
            if (song.Id == failPreloadFor)
            {
                Interlocked.Increment(ref failedPreloads);
                return Task.FromResult(SongResolveResult.Failed());
            }
            return (Task<SongResolveResult>)Call("ResolveSongPlaybackAsync", song, quality, token, true, false)!;
        });
        Set("_audioEngine", engine);
        Set("_apiClient", client);
        Set("_loggedInUserId", saved.Value<long>("UserId"));
        Set("_nextSongPreloader", preloader);
        Set("_config", new ConfigModel { PlaybackOrder = "顺序播放", DefaultQuality = "标准音质", PlaybackReportingEnabled = false, FocusFollowPlayback = false });
        Call("SetupEventHandlers");
        int transitions = 0;
        engine.GaplessTransitionCompleted += (_, e) => { if (!e.IsRepeat) Interlocked.Increment(ref transitions); };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var first = await (Task<SongInfo?>)Call("FetchNextPersonalFmSongAsync", timeout.Token, false)!
            ?? throw new Exception("No FM tracks available");
        Call("ResetPersonalFmCache", new List<SongInfo> { first }, 0);
        Queue().TrySyncQueueWithView(new[] { first }, "personal_fm", 0);
        await (Task)Call("PlaySongDirectWithCancellation", first, true, null, 0, timeout.Token)!;
        Check(engine.IsPlaying, "BASS started FM");
        await Until(() => Queue().QueueCount >= 3, "initial FM expansion");
        var original = Queue().CurrentQueue.Select(song => song.Id).ToArray();
        SongInfo? playingAtExit = null;
        Console.WriteLine($"FM initial: playing={engine.IsPlaying}, count={original.Length}, mode={engine.PlayMode}");
        try
        {
            await (Task)Call("StartOfficialListenTogetherAsync", (object?)null)!;
            var session = Get<ListenTogetherSession>("_listenTogetherSession");
            Check(session?.IsReady == true, "host started");
            await peer.Call("start", new JObject { ["invite"] = session!.InviteUrl(first.Id) });
            Check((await peer.Call("status"))["roomInfo"]?["roomUsers"]?.Count() == 2, "two participants");
            await peer.Call("set", new JObject { ["playing"] = false });
            await Until(() => engine.IsPaused, "real FM engine paused by guest");
            bool enabled = Get<ToolStripMenuItem>("sequentialMenuItem").Enabled;
            Console.WriteLine($"FM remote pause: paused={engine.IsPaused}, source={Queue().QueueSource}, mode={engine.PlayMode}, sequential={enabled}, cursor={Queue().QueueIndex}, count={Queue().QueueCount}");
            Check(Queue().QueueSource == "personal_fm" && engine.PlayMode == PlayMode.Sequential && enabled, "FM source and order retained");
            await peer.Call("set", new JObject { ["songId"] = original[1], ["position"] = 0.0, ["playing"] = true });
            await Until(() => engine.IsPlaying && engine.CurrentSong?.Id == original[1] && Queue().QueueIndex == 1,
                "remote next anchors the FM cursor");
            Check(ReferenceEquals(Queue().CurrentQueue[1], engine.CurrentSong), "FM track retains metadata and preload");
            await Until(() => Queue().QueueCount > original.Length, "FM recommendations appended");
            Console.WriteLine($"FM remote next: cursor={Queue().QueueIndex}, count={Queue().QueueCount}, source={Queue().QueueSource}");
            // Use already-known FM songs for the guest's insertion. Matching
            // IDs must not reposition the recommendation feed on either move.
            string second = Queue().CurrentQueue[3].Id;
            await peer.Call("set", new JObject { ["insertions"] = new JArray(original[0], second) });
            await Until(() => Queue().HasPendingInjection && Queue().InjectionChain.Count == 2,
                "guest insertion reaches FM owner");
            foreach (string id in new[] { original[0], second })
            {
                await (Task)Call("PlayNextAsync", true)!;
                Check(engine.IsPlaying && engine.CurrentSong?.Id == id && Queue().QueueIndex == 1 &&
                    Queue().IsInInjection && Queue().QueueSource == "personal_fm", "overlapping insertion does not move FM cursor");
            }
            Console.WriteLine("FM guest inserted two overlapping tracks, FM source and cursor preserved");
            await (Task)Call("PlayNextAsync", true)!;
            Check(engine.IsPlaying && engine.CurrentSong?.Id == original[2] && Queue().QueueIndex == 2, "manual FM next in order");
            await Until(() => typeof(BassAudioEngine).GetField("_gaplessPreload", Private)!.GetValue(engine) != null, "FM preload ready", 30);
            for (int attempt = 0; attempt < 5; attempt++)
            {
                await Task.Delay(1500);
                await peer.Call("tick");
                var snapshot = await peer.Call("snapshot");
                if (snapshot["Playback"]?.Value<string>("SongId") == original[2] && snapshot["Queue"]?.Count() == Queue().QueueCount) break;
                Check(attempt != 4, "room has next FM song and extended queue");
            }
            Console.WriteLine($"FM manual next: cursor={Queue().QueueIndex}, count={Queue().QueueCount}, peer in sync");
            double end = engine.GetDuration();
            // Mirror a committed UI seek. A direct decoder jump without the seek
            // version is correctly treated as clock drift by the faster room loop.
            Call("NotifyListenTogetherLocalControl");
            Set("_isUserDragging", true);
            try
            {
                Check(end > 5 && await engine.SetPositionWithCacheWaitAsync(end - 2, 12000, timeout.Token, waitTargetOnly: true), "seek near natural end");
                Call("NotifyRoomSeekCompleted");
            }
            finally { Set("_isUserDragging", false); }
            var next = Queue().CurrentQueue[3];
            await Until(() => engine.CurrentSong?.Id == next.Id, "natural end plays preloaded FM neighbor", 20);
            Check(Queue().QueueIndex == 3 && engine.IsPlaying && transitions > 0, "BASS gapless queue advanced");
            playingAtExit = engine.CurrentSong;
            Console.WriteLine($"FM natural next: cursor={Queue().QueueIndex}, count={Queue().QueueCount}, gapless={transitions}");
        }
        finally
        {
            try { await peer.Call("leave"); }
            finally { await (Task)Call("StopOfficialListenTogetherAsync")!; }
            bool left = !(await api.StatusAsync(default)).Value<bool>("inRoom") && !(await peer.Call("status")).Value<bool>("inRoom");
            Console.WriteLine($"FM exit: both left={left}, source={Queue().QueueSource}, count={Queue().QueueCount}, mode={engine.PlayMode}, playing={engine.IsPlaying}");
            Check(left, "both exited");
        }
        Check(engine.IsPlaying && ReferenceEquals(engine.CurrentSong, playingAtExit) && Queue().CurrentQueue.Select(s => s.Id).SequenceEqual(original)
            && engine.PlayMode == PlayMode.Sequential, "leaving restores local queue without stopping current playback");
        Check(Queue().IsInInjection && Queue().PredictNext(PlayMode.Sequential).Id == original[1], "foreign current song returns to the local cursor's successor");
        var localQueue = Queue();
        failPreloadFor = playingAtExit!.Id;
        var guestSongs = new JArray(original[1], playingAtExit!.Id);
        await peer.Call("set", new JObject { ["songId"] = original[1], ["playing"] = false, ["position"] = 0, ["queue"] = guestSongs });
        var invitation = await peer.Call("start", new JObject { ["mode"] = "ORDER_LOOP" });
        try
        {
            await (Task)Call("StartOfficialListenTogetherAsync", invitation.Value<string>("invite"))!;
            Check(Get<ListenTogetherSession>("_listenTogetherSession")?.IsReady == true && engine.IsPaused &&
                engine.CurrentSong?.Id == original[1] && Queue().QueueSource == "listen_together" &&
                Queue().QueueCount == 2 && Queue().QueueIndex == 0, "guest joined a different paused playlist");
            Check(failedPreloads > 0, "simulated guest preload failure reached the resolver");
            await (Task)Call("PlayNextAsync", true)!;
            Check(engine.IsPlaying && engine.CurrentSong?.Id == playingAtExit.Id && Queue().QueueIndex == 1, "guest can advance the shared queue");
            Console.WriteLine($"FM guest: simulated preload failures={failedPreloads}, playing={engine.IsPlaying}, count={Queue().QueueCount}, cursor={Queue().QueueIndex}, metadata={engine.CurrentSong?.Name == playingAtExit.Name}");
            Check(engine.CurrentSong?.Name == playingAtExit.Name, "guest manual next resolves the actual title");
            await Task.Delay(3500);
            await peer.Call("tick");
            Check((await peer.Call("snapshot"))["Playback"]?.Value<string>("SongId") == playingAtExit.Id, "guest next reaches host");
            await peer.Call("set", new JObject { ["mode"] = "SINGLE_LOOP" });
            await Until(() => engine.PlayMode == PlayMode.LoopOne, "remote single loop received");
            Check(Get<ToolStripMenuItem>("loopOneMenuItem").Checked && Get<ConfigModel>("_config").PlaybackOrder == "顺序播放",
                "menu follows remote order, preferences stay local");
            playingAtExit = engine.CurrentSong;
        }
        finally
        {
            try { await (Task)Call("StopOfficialListenTogetherAsync")!; }
            finally { if ((await peer.Call("status")).Value<bool>("inRoom")) await peer.Call("leave"); }
            bool left = !(await api.StatusAsync(default)).Value<bool>("inRoom") && !(await peer.Call("status")).Value<bool>("inRoom");
            Console.WriteLine($"FM guest exit: both left={left}, source={Queue().QueueSource}, count={Queue().QueueCount}, mode={engine.PlayMode}, playing={engine.IsPlaying}");
            Check(left, "both exited the second room");
        }
        Check(engine.IsPlaying && engine.CurrentSong == playingAtExit && Queue() == localQueue && engine.PlayMode == PlayMode.Sequential,
            "guest exit restores local FM and order without a restart");
        Call("StopPlayback");
    }
}
