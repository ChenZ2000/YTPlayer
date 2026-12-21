using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using YTPlayer;
using YTPlayer.Core;
using YTPlayer.Core.ListenTogether;
using YTPlayer.Core.Playback;
using YTPlayer.Models;
using static Program;
using Peer = DualAccountProbe.Peer;

// Opt-in two-process test. Each STA owns one muted production player, API
// session and independent profile. No invitation or profile is printed by the controller.
internal static class PlayerPairProbe
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    internal static void RunWorker(string path)
    {
        Control.CheckForIllegalCrossThreadCalls = true;
        using var form = new MainForm(initializeRuntime: false);
        _ = form.Handle;
        var run = WorkerAsync(form, path);
        while (!run.IsCompleted) { Application.DoEvents(); Thread.Sleep(5); }
        run.GetAwaiter().GetResult();
    }

    private static async Task WorkerAsync(MainForm form, string path)
    {
        object? Call(string name, params object?[] args) => typeof(MainForm).GetMethod(name, Private)!.Invoke(form, args);
        T Get<T>(string name) => (T)typeof(MainForm).GetField(name, Private)!.GetValue(form)!;
        void Set(string name, object value) => typeof(MainForm).GetField(name, Private)!.SetValue(form, value);
        PlaybackQueueManager Queue() => Get<PlaybackQueueManager>("_playbackQueue");
        ListenTogetherSession? Room() => Get<ListenTogetherSession?>("_listenTogetherSession");
        using var client = new NeteaseApiClient();
        var saved = JObject.Parse(File.ReadAllText(path));
        client.SetCookieString(saved.Value<string>("Cookie")!);
        var api = client.CreateListenTogetherApi();
        using var engine = new BassAudioEngine();
        engine.SetVolume(0);
        CheckAudioRuntime(engine);
        using var seeks = new SeekManager(engine);
        seeks.SeekRequested += (s, e) => Call("OnSeekRequested", s, e);
        seeks.SeekExecuted += (s, e) => Call("OnSeekExecuted", s, e);
        seeks.SeekCompleted += (s, e) => Call("OnSeekCompleted", s, e);
        Set("_seekManager", seeks);
        Set("_positionCoordinator", new PositionCoordinator());
        using var preloader = new NextSongPreloader(client, (song, quality, token) =>
            (Task<SongResolveResult>)Call("ResolveSongPlaybackAsync", song, quality, token, true, false)!);
        var config = new ConfigModel { DefaultQuality = "标准音质", PlaybackReportingEnabled = false, FocusFollowPlayback = false };
        Set("_audioEngine", engine);
        Set("_apiClient", client);
        Set("_loggedInUserId", saved.Value<long>("UserId"));
        Set("_nextSongPreloader", preloader);
        Set("_config", config);
        Call("SetupEventHandlers");
        int errors = 0, repeats = 0, transitions = 0;
        using var dialogs = new System.Windows.Forms.Timer { Interval = 100 };
        dialogs.Tick += (_, _) =>
        {
            foreach (var dialog in Application.OpenForms.Cast<Form>().Where(f => f.GetType().Name == "ThemedMessageBoxForm").ToArray())
            {
                errors++;
                dialog.DialogResult = DialogResult.Cancel;
            }
        };
        dialogs.Start();
        engine.GaplessTransitionCompleted += (_, e) =>
        {
            if (e.IsRepeat) Interlocked.Increment(ref repeats);
            else Interlocked.Increment(ref transitions);
        };
        Console.WriteLine(new JObject { ["ok"] = true, ["userId"] = saved.Value<string>("UserId") }.ToString(Formatting.None));
        try
        {
            while (await Task.Run(Console.ReadLine) is string line)
            {
                var request = JObject.Parse(line);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var token = timeout.Token;
                var ids = request["ids"]?.Values<string>().Select(id => id!).ToArray() ?? Array.Empty<string>();
                try
                {
                    var data = new JObject();
                    switch (request.Value<string>("op"))
                    {
                        case "status":
                            data["inRoom"] = (await api.StatusAsync(token)).Value<bool>("inRoom");
                            break;
                        case "available":
                            if (ids.Length == 0)
                                ids = (await client.GetDailyRecommendSongsAsync(token))
                                    .Where(s => s.Duration > 45 && s.Duration < 400).Select(s => s.Id).Distinct().Take(16).ToArray();
                            var urls = await client.GetSongUrlAsync(ids, QualityLevel.Standard, true, token);
                            data["ids"] = new JArray(ids.Where(id => urls.TryGetValue(id, out var song) &&
                                !string.IsNullOrEmpty(song.Url) && song.FreeTrialInfo == null));
                            break;
                        case "insertLikes":
                            Check(Room() == null, "check personal collection only before entering a room");
                            var likes = Call("SongCollectionForInsertion", "user_liked_songs", true)!;
                            await (Task)Call("QueueInsertionAsync", likes, "homepage")!;
                            var localIds = Queue().InjectionChain.Select(s => s.Id).ToArray();
                            var summary = await (Task<(PlaylistInfo?, int)>)Call("FetchUserPlaylistSummaryAsync",
                                saved.Value<long>("UserId"), token)!;
                            if (summary.Item1 != null)
                            {
                                var ordered = await (Task<List<string>>)Call("FetchPlaylistTrackIdsAsync", summary.Item1.Id, token)!;
                                data["matching"] = localIds.SequenceEqual(ordered.Distinct());
                                data["sameSet"] = localIds.ToHashSet().SetEquals(ordered);
                            }
                            data["nonempty"] = localIds.Length > 0;
                            Queue().SetPendingInjection(null!, "");
                            break;
                        case "insertSongAlbum":
                            // Start with just a song ID, so both the album lookup and the submenu click run in the room.
                            Call("ConfigureSongAlbumMenu", new SongInfo { Id = request.Value<string>("id")! }, null, false);
                            var albumMenu = Get<ToolStripMenuItem>("viewSongAlbumMenuItem");
                            albumMenu.DropDownItems.OfType<ToolStripMenuItem>()
                                .Single(i => i.Available && i.Enabled && Control.IsMnemonic('I', i.Text)).PerformClick();
                            break;
                        case "insertPodcast":
                            await (Task)Call("QueueInsertionAsync", new PodcastRadioInfo { Id = request.Value<long>("id") }, "user_podcasts")!;
                            break;
                        case "chart":
                            // Populate a long queue without requesting another user's private list.
                            var chart = (await client.GetToplistAsync()).First(s => s.TrackCount >= 140);
                            data["ids"] = new JArray((await (Task<List<string>>)Call("FetchPlaylistTrackIdsAsync", chart.Id, token)!)
                                .Distinct().Take(140));
                            break;
                        case "order":
                            Call("SelectPlaybackOrder", Enum.Parse<PlayMode>(request.Value<string>("mode")!));
                            break;
                        case "cycle":
                            Call("TryHandleCyclePlaybackOrderShortcut");
                            break;
                        case "play":
                        case "insertSong":
                        case "insert":
                            var found = (await client.GetSongDetailAsync(ids, token)).ToDictionary(s => s.Id);
                            var tracks = ids.Select(id => found[id]).ToList();
                            if (request.Value<string>("op") == "play")
                            {
                                Set("_currentViewSource", "fixture");
                                Set("_currentSongs", tracks);
                                int first = request.Value<int?>("index") ?? 0;
                                await (Task)Call("PlaySong", tracks[first])!;
                                Check(engine.IsPlaying && engine.CurrentSong?.Id == tracks[first].Id, "play failed");
                            }
                            else if (request.Value<string>("op") == "insertSong")
                            {
                                Call("insertPlayMenuItem_Click", tracks[0], EventArgs.Empty);
                                Check(Queue().HasPendingInjection, "single-track insertion was not queued");
                            }
                            else
                            {
                                var playlist = new PlaylistInfo { Name = "fixture", Id = "42", Songs = tracks, TrackCount = tracks.Count };
                                await (Task)Call("QueueInsertionAsync", playlist, "")!;
                                Check(Queue().HasPendingInjection, "insertion was not queued");
                            }
                            break;
                        case "start":
                            await (Task)Call("StartOfficialListenTogetherAsync", request.Value<string>("invite"))!;
                            Check(Room()?.IsReady == true, "failed to start");
                            data["invite"] = Room()!.InviteUrl(engine.CurrentSong?.Id ?? "");
                            break;
                        case "toggle":
                            await (Task)Call("TogglePlayPauseAsync")!;
                            break;
                        case "drag":
                            var duration = engine.GetDuration();
                            Check(duration > 8 && engine.IsPlaying, "drag needs an active stream");
                            Set("_cachedDuration", duration);
                            var bar = Get<AccessibleTrackBar>("progressTrackBar");
                            Call("ProgressGestureStarted", bar, new SliderGestureEventArgs(engine.GetPosition()));
                            Call("ProgressGestureEnded", bar, new SliderGestureEventArgs(duration - request.Value<double>("remaining")));
                            break;
                        case "nearEnd":
                            var end = engine.GetDuration();
                            var remaining = request.Value<double?>("remaining") ?? 3.5;
                            Call("NotifyListenTogetherLocalControl");
                            Set("_isUserDragging", true);
                            try
                            {
                                Check(end > 8 && await engine.SetPositionWithCacheWaitAsync(end - remaining, 12000, token, waitTargetOnly: true),
                                    "seek to final seconds failed");
                                Call("NotifyRoomSeekCompleted");
                            }
                            finally { Set("_isUserDragging", false); }
                            break;
                        case "quality":
                            config.DefaultQuality = request.Value<string>("name")!;
                            config.FocusFollowPlayback = request.Value<bool>("follow");
                            break;
                        case "wire":
                            var room = Room()!;
                            var snapshot = await api.PlaylistAsync(room.RoomId, token);
                            var command = snapshot["playCommand"] as JObject;
                            data["op"] = command?.Value<string>("commandType");
                            data["status"] = command?.Value<string>("playStatus");
                            data["progress"] = command?.Value<long>("progress");
                            data["mine"] = command?.Value<string>("userId") == room.UserId;
                            data["received"] = command?.Value<long>("serverSeq") ==
                                (long)typeof(ListenTogetherSession).GetField("_serverSeq", Private)!.GetValue(room)!;
                            data["current"] = command?.Value<string>("targetSongId") == engine.CurrentSong?.Id;
                            data["inList"] = ((JArray?)snapshot["playlist"]?["displayList"]?["result"])?.Values<string>()
                                .Contains(command?.Value<string>("targetSongId"));
                            data["items"] = snapshot["playlist"]?["displayList"]?["result"]?.Count();
                            break;
                        case "cache":
                            if (engine.CurrentCacheManager is { } cache)
                            {
                                var target = engine.GetEstimatedFileOffset(request.Value<double>("seconds"));
                                var provider = typeof(BassAudioEngine).GetField("_currentStreamProvider", Private)!
                                    .GetValue(engine) as YTPlayer.Core.Streaming.BassStreamProvider;
                                data["range"] = (bool)cache.GetType().GetField("_supportsRange", Private)!.GetValue(cache)!;
                                data["targetReady"] = cache.CheckCacheHealth(target, false).IsReady;
                                data["fill"] = Math.Round(cache.CacheFillFraction, 3);
                                data["stats"] = provider?.GetStats();
                            }
                            break;
                        case "snapshot":
                            var state = (ListenTogetherLocalState)Call("CaptureListenTogetherState")!;
                            data["song"] = engine.CurrentSong?.Id ?? "";
                            data["playing"] = engine.IsPlaying;
                            data["nearStart"] = engine.GetPosition() < 5;
                            data["position"] = Math.Round(engine.GetPosition(), 1);
                            data["duration"] = Math.Round(engine.GetDuration(), 1);
                            data["changing"] = state.IsChangingPlayback;
                            data["applying"] = Get<CancellationTokenSource?>("_listenTogetherApplyCancellation") != null;
                            data["seek"] = state.SeekVersion;
                            if (Room() is { } active)
                            {
                                data["sent"] = (long?)typeof(ListenTogetherSession).GetField("_lastSeekVersion", Private)!.GetValue(active);
                                data["loop"] = Get<Task?>("_listenTogetherLoop")?.Status.ToString();
                            }
                            data["paused"] = engine.IsPaused;
                            data["mode"] = engine.PlayMode.ToString();
                            data["owner"] = Room()?.IsPlaybackOwner;
                            data["host"] = Room()?.IsHost;
                            data["completed"] = Room()?.IsStopped;
                            data["index"] = Queue().QueueIndex;
                            data["size"] = state.Queue.Length;
                            data["batch"] = state.Insertions.Length;
                            data["insertions"] = new JArray(state.Insertions);
                            data["insert"] = state.InsertionIndex;
                            data["repeats"] = repeats;
                            data["gapless"] = transitions;
                            data["errors"] = errors;
                            break;
                        case "leave":
                            await (Task)Call("StopOfficialListenTogetherAsync")!;
                            break;
                        case "exit": return;
                        default: throw new ArgumentException();
                    }
                    Console.WriteLine(new JObject { ["ok"] = true, ["data"] = data }.ToString(Formatting.None));
                }
                catch (Exception ex)
                {
                    Console.WriteLine(new JObject { ["ok"] = false, ["error"] = ex.GetBaseException().GetType().Name }.ToString(Formatting.None));
                }
            }
        }
        finally
        {
            if (Room() != null) await (Task)Call("StopOfficialListenTogetherAsync")!;
            Call("StopPlayback");
        }
    }

    // Opt-in live check with short public collections. Personal likes are
    // compared locally and cleared before either player joins the test room.
    private static async Task TestCollectionsAsync(Peer host, Peer guest, string profile, string[] common)
    {
        using var client = new NeteaseApiClient();
        client.SetCookieString(JObject.Parse(File.ReadAllText(profile)).Value<string>("Cookie")!);
        foreach (var peer in new[] { host, guest })
        {
            var check = await peer.Call("insertLikes");
            Console.WriteLine($"PAIR home likes nonempty={check["nonempty"]} orderMatches={check["matching"]} sameSet={check["sameSet"]}");
            Check(check.Value<bool>("matching"), "home insertion must follow the actual Liked Songs playlist order");
        }
        static JObject Ids(params string[] ids) => new() { ["ids"] = new JArray(ids) };
        async Task<bool> Playable(List<SongInfo> tracks)
        {
            if (tracks.Count is < 1 or > 6 || tracks.Any(s => s.Duration <= 12 || s.Duration > 1200 ||
                !ListenTogetherInvitation.IsSongId(s.Id) || common.Contains(s.Id))) return false;
            var ids = tracks.Select(s => s.Id).ToArray();
            foreach (var peer in new[] { host, guest })
                if ((await peer.Call("available", Ids(ids)))["ids"]!.Count() != ids.Length) return false;
            return true;
        }
        var samples = new List<(string Operation, string Id, string[] Tracks)>();
        var albums = await client.GetNewAlbumsAsync();
        foreach (var album in albums.Where(a => a.TrackCount is >= 1 and <= 5 && a.Id != null)
            .OrderBy(a => Math.Abs(a.TrackCount - 2)).Take(6))
        {
            var tracks = await client.GetAlbumSongsAsync(album.Id!);
            if (!await Playable(tracks)) continue;
            samples.Add(("insertSongAlbum", tracks[0].Id, tracks.Select(s => s.Id).ToArray()));
            break;
        }
        Console.WriteLine($"PAIR public album found={samples.Count == 1}");
        foreach (var category in (await client.GetPodcastCategoriesAsync()).Take(5))
        {
            var radios = (await client.GetPodcastsByCategoryAsync(category.Id, 100)).Podcasts;
            foreach (var radio in radios.Where(r => r.RadioFeeType == 0 && r.ProgramCount is >= 2 and <= 6)
                .OrderBy(r => Math.Abs(r.ProgramCount - 2)).Take(4))
            {
                var page = await client.GetPodcastEpisodesAsync(radio.Id, 100);
                var tracks = page.Episodes.Select(e => e.Song).ToList();
                if (page.HasMore || tracks.Count < 2 || !await Playable(tracks)) continue;
                samples.Add(("insertPodcast", radio.Id.ToString(), tracks.Select(s => s.Id).ToArray()));
                break;
            }
            if (samples.Any(s => s.Operation == "insertPodcast")) break;
        }
        Check(samples.Count == 2, "need one short public album and one podcast playable by both accounts");
        Console.WriteLine("PAIR public podcast found");
        string original = common[0];
        await host.Call("order", new JObject { ["mode"] = "LoopOne" });
        await host.Call("play", Ids(original, common[1]));
        await guest.Call("play", Ids(common[2], common[3]));
        async Task WaitFor(string step, Func<JObject, bool> match)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                var a = await host.Call("snapshot");
                var b = await guest.Call("snapshot");
                if (new[] { a, b }.All(s => match(s) && s.Value<bool>("playing") && s.Value<int>("errors") == 0 &&
                    s.Value<string>("mode") == "LoopOne" && s.Value<int>("index") == 0 && s.Value<int>("size") == 2)
                    && a.Value<bool>("owner") && !b.Value<bool>("owner"))
                {
                    Console.WriteLine($"PAIR {step} elapsedMs={watch.ElapsedMilliseconds}");
                    return;
                }
                if (watch.Elapsed.TotalSeconds > 20)
                    throw new InvalidOperationException($"{step} timeout: host={a["insert"]}/{a["batch"]}, guest={b["insert"]}/{b["batch"]}, " +
                        $"errors={a["errors"]}/{b["errors"]}, playing={a["playing"]}/{b["playing"]}");
                await Task.Delay(100);
            }
        }
        try
        {
            var invitation = await host.Call("start");
            await guest.Call("start", new JObject { ["invite"] = invitation.Value<string>("invite") });
            await WaitFor("joined", s => s.Value<string>("song") == original && s.Value<int>("batch") == 0);
            foreach (var sample in samples)
            {
                await guest.Call(sample.Operation, new JObject { ["id"] = sample.Id });
                await WaitFor(sample.Operation + " pending", s => s.Value<string>("song") == original &&
                    s["insertions"]!.Values<string>().SequenceEqual(sample.Tracks));
                for (int i = 0; i < sample.Tracks.Length; i++)
                {
                    await guest.Call("drag", new JObject { ["remaining"] = 4 });
                    await WaitFor($"{sample.Operation} {i + 1}/{sample.Tracks.Length}", s =>
                        s.Value<string>("song") == sample.Tracks[i] && s.Value<int>("insert") == i);
                }
                await guest.Call("drag", new JObject { ["remaining"] = 4 });
                await WaitFor(sample.Operation + " returned to original", s =>
                    s.Value<string>("song") == original && s.Value<int>("batch") == 0 && s.Value<int>("insert") == -1);
            }
        }
        finally
        {
            try { await guest.Call("leave"); }
            finally { await host.Call("leave"); }
        }
        foreach (var peer in new[] { host, guest })
        {
            var state = await peer.Call("snapshot");
            Check(state.Value<string>("song") == original && state.Value<bool>("playing") && state.Value<int>("size") == 2,
                "collection test restores queue and keeps the song playing");
        }
    }

    internal static async Task RunAsync(string[] accounts, bool collections = false)
    {
        if (accounts.Length != 2) throw new ArgumentException("--dual-players <first profile> <second profile>");
        var hashes = accounts.Select(p => SHA256.HashData(File.ReadAllBytes(p))).ToArray();
        await using var host = await Peer.StartAsync(accounts[0], "--player-worker");
        await using var guest = await Peer.StartAsync(accounts[1], "--player-worker");
        async Task<bool> Outside() => !(await host.Call("status")).Value<bool>("inRoom") &&
            !(await guest.Call("status")).Value<bool>("inRoom");
        Check(host.UserId != guest.UserId && await Outside(), "two distinct accounts free of existing rooms");
        Console.WriteLine("PAIR isolated players ready");
        static JObject Ids(params string[] ids) => new() { ["ids"] = new JArray(ids) };
        static JObject Mode(string mode) => new() { ["mode"] = mode };
        var candidates = (await host.Call("available"))["ids"]!.Values<string>().Select(id => id!).ToArray();
        Check(candidates.Length >= 5, "five full tracks for first account");
        var common = (await guest.Call("available", Ids(candidates)))["ids"]!.Values<string>().Select(id => id!).Take(5).ToArray();
        Check(common.Length == 5, "five accessible full tracks");
        string a = common[0], b = common[1], c = common[2], d = common[3], e = common[4];
        string Describe(JObject s) => $"songIndex={Array.IndexOf(common, s.Value<string>("song"))}, playing={s["playing"]}, " +
            $"mode={s["mode"]}, atStart={s["nearStart"]}, owner={s["owner"]}, at={s["index"]}/{s["size"]}, insertion={s["insert"]}/{s["batch"]}, " +
            $"stop={s["completed"]}, repeats={s["repeats"]}, gapless={s["gapless"]}, errors={s["errors"]}";
        async Task<(JObject A, JObject B)> Until(string label, Func<JObject, JObject, bool> ready, int seconds = 20)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                var left = await host.Call("snapshot");
                var right = await guest.Call("snapshot");
                if (ready(left, right))
                {
                    Console.WriteLine($"PAIR {label} elapsedMs={sw.ElapsedMilliseconds}");
                    return (left, right);
                }
                if (sw.Elapsed.TotalSeconds > seconds)
                    throw new Exception(label + " timed out. Host " + Describe(left) + " / guest " + Describe(right));
                await Task.Delay(80);
            }
        }
        bool Playing(JObject state, string id, int index, int insertion, string mode) =>
            state.Value<string>("song") == id && state.Value<bool>("playing") && state.Value<string>("mode") == mode &&
            state.Value<int>("index") == index && state.Value<int>("insert") == insertion;
        async Task Match(string label, string id, int index, int insertion = -1, string mode = "Sequential")
        {
            await Until(label, (left, right) => Playing(left, id, index, insertion, mode) && Playing(right, id, index, insertion, mode) &&
                !left.Value<bool>("owner") && left.Value<bool>("host") && right.Value<bool>("owner") && !right.Value<bool>("host"));
        }

        if (collections)
        {
            await TestCollectionsAsync(host, guest, accounts[0], common);
            Check(await Outside(), "both left the collection test room");
            Check(accounts.Select((path, i) => hashes[i].SequenceEqual(SHA256.HashData(File.ReadAllBytes(path)))).All(x => x),
                "original profiles unchanged");
            Console.WriteLine("PAIR both left, local queues restored, profiles unchanged");
            return;
        }

        await host.Call("order", Mode("Loop"));
        await guest.Call("order", Mode("Sequential"));
        await host.Call("play", Ids(a, b));
        await guest.Call("play", Ids(d, e));
        try
        {
            var invitation = await host.Call("start");
            await guest.Call("start", new JObject { ["invite"] = invitation.Value<string>("invite") });
            await Until("joined", (left, right) => Playing(left, a, 0, -1, "Loop") && Playing(right, a, 0, -1, "Loop"));
            var elapsed = Stopwatch.StartNew();
            await guest.Call("toggle");
            await Until("pause", (left, right) => left.Value<bool>("paused") && right.Value<bool>("paused"));
            Console.WriteLine($"PAIR pause totalMs={elapsed.ElapsedMilliseconds}");
            elapsed.Restart();
            await host.Call("toggle");
            await Until("resume", (left, right) => left.Value<bool>("playing") && right.Value<bool>("playing"));
            Console.WriteLine($"PAIR resume totalMs={elapsed.ElapsedMilliseconds}");
            await guest.Call("insert", Ids(c, d));
            await Until("guest inserted into host list", (l, r) => l.Value<int>("batch") == 2 && r.Value<int>("batch") == 2 &&
                l.Value<bool>("owner") && !r.Value<bool>("owner"));
            await host.Call("nearEnd");
            await Until("playing guest insertion", (l, r) => Playing(l, c, 0, 0, "Loop") && Playing(r, c, 0, 0, "Loop"));
            await Task.WhenAll(host.Call("insert", Ids(a, b)), guest.Call("insert", Ids(e)));
            await Until("both appended without interrupting", (l, r) => l.Value<int>("batch") == 5 &&
                JToken.DeepEquals(l["insertions"], r["insertions"]) && l["insertions"]!.Values<string>().Order().SequenceEqual(common.Order()) &&
                Playing(l, c, 0, 0, "Loop") && Playing(r, c, 0, 0, "Loop") && l.Value<bool>("owner") && !r.Value<bool>("owner"));
            await guest.Call("play", Ids(b, c, d));
            await Match("guest Enter cancels insertion and takes control", b, 0);
            Check((await host.Call("snapshot")).Value<int>("batch") == 0 && (await guest.Call("snapshot")).Value<int>("batch") == 0,
                "old insertion cleared on Enter");
            await host.Call("cycle");
            await host.Call("insert", Ids(e, d));
            await Until("host inserted two tracks", (left, right) => left.Value<int>("batch") == 2 && right.Value<int>("batch") == 2 &&
                left.Value<string>("mode") == "Sequential" && right.Value<string>("mode") == "Sequential" &&
                left.Value<int>("size") == 3 && right.Value<int>("size") == 3);
            await guest.Call("nearEnd");
            await Match("first insertion", e, 0, 0);
            await guest.Call("nearEnd");
            await Match("second insertion overlaps main list", d, 0, 1);
            await guest.Call("nearEnd");
            await Match("resumed guest successor", c, 1);
            await guest.Call("nearEnd");
            await Match("guest last track", d, 2);
            await guest.Call("nearEnd");
            static bool Stopped(JObject state) => state.Value<bool>("completed") && state.Value<string>("song") == "" && !state.Value<bool>("playing");
            await Until("both stopped", (left, right) => Stopped(left) && Stopped(right));
            await Task.Delay(2500);
            Check(Stopped(await host.Call("snapshot")) && Stopped(await guest.Call("snapshot")), "no wrap after stop");
            await guest.Call("play", Ids(d));
            await Match("single-song sequential queue", d, 0);
            await host.Call("insertSong", Ids(a));
            await Until("insertion on final track", (l, r) => l.Value<int>("batch") == 1 && r.Value<int>("batch") == 1);
            await host.Call("drag", new JObject { ["remaining"] = 4 });
            await Match("final track followed by interlude", a, 0, 0);
            await host.Call("drag", new JObject { ["remaining"] = 4 });
            await Until("end after interlude", (l, r) => Stopped(l) && Stopped(r) &&
                l.Value<int>("size") == 1 && r.Value<int>("size") == 1 && l.Value<int>("batch") == 0 && r.Value<int>("batch") == 0);
            var stop = await host.Call("wire");
            Check(stop.Value<string>("op") == "PAUSE" && stop.Value<bool>("inList") && stop.Value<bool>("received"),
                "server exposes terminal PAUSE on the final insertion");
            await guest.Call("order", Mode("Random"));
            await guest.Call("play", Ids(b, c, d));
            await Match("shuffle active", b, 0, -1, "Random");
            await guest.Call("nearEnd");
            await Until("both use the same shuffled successor", (l, r) =>
                l.Value<string>("song") == r.Value<string>("song") && l.Value<string>("song") != b &&
                l.Value<bool>("playing") && r.Value<bool>("playing") &&
                l.Value<int>("index") == r.Value<int>("index") && l.Value<int>("index") > 0);
            await guest.Call("order", Mode("LoopOne"));
            await guest.Call("play", Ids(b, c, d));
            await Match("repeat-one active", b, 0, -1, "LoopOne");
            // Regression: the host is now the follower. The old test only
            // sought on the queue owner, who can advance even if sync fails.
            await host.Call("insertSong", Ids(e));
            await Until("single insert pending in repeat-one", (l, r) =>
                l.Value<int>("batch") == 1 && r.Value<int>("batch") == 1);
            await host.Call("toggle");
            await Until("follower paused with insertion pending", (l, r) => l.Value<bool>("paused") && r.Value<bool>("paused"));
            await guest.Call("toggle");
            await Match("owner resumed with insertion pending", b, 0, -1, "LoopOne");
            await host.Call("drag", new JObject { ["remaining"] = 6 });
            await Until("follower drag reached owner", (l, r) =>
                Playing(l, b, 0, -1, "LoopOne") && Playing(r, b, 0, -1, "LoopOne") &&
                r.Value<double>("duration") - r.Value<double>("position") < 7 &&
                Math.Abs(l.Value<double>("position") - r.Value<double>("position")) < 2);
            var seek = await guest.Call("wire");
            Check(seek.Value<string>("op") == "seek" && seek.Value<bool>("inList") && seek.Value<bool>("current") &&
                seek.Value<bool>("received") && !seek.Value<bool>("mine"), "server exposes host seek on the suspended track");
            await Match("single inserted track", e, 0, 0, "LoopOne");
            await host.Call("drag", new JObject { ["remaining"] = 0 });
            await Match("last-instant follower drag back to original", b, 0, -1, "LoopOne");
            await host.Call("insert", Ids(d, e));
            await Until("repeat-one insert pending", (l, r) => l.Value<int>("batch") == 2 && r.Value<int>("batch") == 2);
            await guest.Call("nearEnd");
            await Match("repeat-one first insertion", d, 0, 0, "LoopOne");
            await guest.Call("nearEnd");
            await Match("repeat-one second insertion", e, 0, 1, "LoopOne");
            await guest.Call("nearEnd");
            await Match("repeat-one returns to original", b, 0, -1, "LoopOne");
            int repeated = (await guest.Call("snapshot")).Value<int>("repeats");
            int mirrored = (await host.Call("snapshot")).Value<int>("repeats");
            await guest.Call("nearEnd");
            var end = await Until("repeat-one original repeats", (l, r) => r.Value<int>("repeats") > repeated &&
                l.Value<int>("repeats") > mirrored && l.Value<bool>("nearStart") && r.Value<bool>("nearStart") &&
                Playing(l, b, 0, -1, "LoopOne") && Playing(r, b, 0, -1, "LoopOne"));
            Check(end.A.Value<int>("errors") == 0 && end.B.Value<int>("errors") == 0, "no error dialogs");
            Console.WriteLine($"PAIR owner gapless={end.B["gapless"]}, follower gapless={end.A["gapless"]}");
            Console.WriteLine($"PAIR before exit host {Describe(end.A)} / guest {Describe(end.B)}");
        }
        finally
        {
            try { await guest.Call("leave"); }
            finally { await host.Call("leave"); }
        }
        Check(await Outside(), "both left the room");
        var afterHost = await host.Call("snapshot");
        var afterGuest = await guest.Call("snapshot");
        Console.WriteLine($"PAIR after exit host {Describe(afterHost)} / guest {Describe(afterGuest)}");
        Check(afterHost.Value<int>("size") == 2 && afterHost.Value<string>("mode") == "Loop" &&
            afterGuest.Value<int>("size") == 2 && afterGuest.Value<string>("mode") == "Sequential" &&
            afterHost.Value<bool>("playing") && afterGuest.Value<bool>("playing") &&
            afterHost.Value<string>("song") == b && afterGuest.Value<string>("song") == b, "restored local queues without stopping");
        Check(accounts.Select((path, i) => hashes[i].SequenceEqual(SHA256.HashData(File.ReadAllBytes(path)))).All(x => x),
            "original profiles unchanged");
        Console.WriteLine("PAIR both left, local queues restored, profiles unchanged");
    }
}
