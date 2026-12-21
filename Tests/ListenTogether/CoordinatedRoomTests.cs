using Newtonsoft.Json.Linq;
using YTPlayer.Core.ListenTogether;
using static Program;

// Both sessions see the same versioned snapshots, but have independent local state.
internal static class CoordinatedRoomTests
{
    private sealed class Player
    {
        private readonly FakeRoom _server;
        internal readonly ListenTogetherSession Session;
        internal ListenTogetherLocalState State;
        internal int Stops;
        internal int Starts;
        internal Func<Task>? BeforePlaylistWrite;

        internal Player(FakeRoom server, string id)
        {
            _server = server;
            State = Local("1", 0, false, server.Now, new[] { "1", "2", "3" });
            State.SeekVersion = 0;
            bool joined = false;
            Session = new ListenTogetherSession(new ListenTogetherApi(async (path, payload, token) =>
            {
                server.Now += 20;
                if (!joined && path.EndsWith("status/get")) return Ok(new JObject { ["inRoom"] = false });
                if (path.EndsWith("sync/list/command/report") && BeforePlaylistWrite is { } overlap)
                {
                    BeforePlaylistWrite = null;
                    await overlap();
                }
                var response = await server.Send(path, payload, token);
                if (path.EndsWith("play/command/report")) server.Command["userId"] = id;
                if (path.EndsWith("room/create") || path.EndsWith("invitation/accept")) joined = true;
                return response;
            }), id, () => server.Now);
        }

        // Independent samples, as in MainForm. Mutating the player after a
        // poll must not change the sample against which the next one is compared.
        private ListenTogetherLocalState Capture() => new()
        {
            Playback = new()
            {
                SongId = State.Playback.SongId, IsPlaying = State.Playback.IsPlaying,
                PositionSeconds = State.Playback.PositionSeconds, DurationSeconds = State.Playback.DurationSeconds,
                UpdatedUnixMilliseconds = _server.Now
            },
            Queue = State.Queue, Insertions = State.Insertions, InsertionIndex = State.InsertionIndex,
            PlayMode = State.PlayMode, StopAtEnd = State.StopAtEnd, SeekVersion = State.SeekVersion,
            PlayPauseVersion = State.PlayPauseVersion
        };

        private Task Apply(ListenTogetherRemoteState update, CancellationToken token)
        {
            if (update.StartsQueue) Starts++;
            if (update.Queue != null) State.Queue = update.Queue;
            if (update.Insertions != null)
            {
                State.Insertions = update.Insertions;
                State.InsertionIndex = update.InsertionIndex;
            }
            if (update.PlayMode != null)
            {
                State.PlayMode = update.PlayMode;
                State.StopAtEnd = update.StopAtEnd;
            }
            if (update.QueueCompleted)
            {
                State.Playback = new();
                Stops++;
            }
            else if (update.Playback != null) State.Playback = update.Playback;
            return Task.CompletedTask;
        }

        internal Task Start(bool host) => Session.StartAsync(host ? null : new ListenTogetherInvitation("fixture", "123"), Capture, Apply, default);
        internal Task Tick() => Session.TickAsync(Capture, Apply, default);
        internal Task InterruptPauseWithResume() => Session.TickAsync(Capture, (update, _) =>
        {
            Check(update.Playback is { IsPlaying: false }, "the incoming pause reached the transport");
            // The engine paused before waiting for a remote seek. The user
            // resumed during that wait, before the pause became the baseline.
            State.Playback.IsPlaying = true;
            State.PlayPauseVersion++;
            throw new ListenTogetherLocalChangeException();
        }, default);
        internal void StartList(string[] list, bool sequential)
        {
            Session.BeginLocalQueue();
            State = Local(list[0], 0, true, _server.Now, list);
            State.SeekVersion = 0;
            State.StopAtEnd = sequential;
        }
        internal void Move(string id, int insertionIndex = -1)
        {
            State.Playback = new() { SongId = id, IsPlaying = true, UpdatedUnixMilliseconds = _server.Now };
            State.InsertionIndex = insertionIndex;
            if (insertionIndex < 0) State.Insertions = Array.Empty<string>();
        }
        internal void End()
        {
            Session.CompleteSequentialQueue(State.Playback.SongId);
            State.Playback = new();
            State.InsertionIndex = -1;
            State.Insertions = Array.Empty<string>();
        }
    }

    internal static async Task RunAsync()
    {
        await FollowerSeekWithPendingSongAsync();
        await FollowerEndBeforeSeekReportAsync();
        await LastFrameCompatibilityAsync();
        await ResumeDuringPauseAsync();
        await PendingListTransportAsync();
        var server = new FakeRoom { Members = 2, RequireListedCommandTarget = true };
        var host = new Player(server, "123");
        var guest = new Player(server, "456");
        await host.Start(true);
        guest.State.PlayMode = "RANDOM";
        await guest.Start(false);
        Check(host.Session.IsHost && host.Session.IsPlaybackOwner && !guest.Session.IsHost &&
            !guest.Session.IsPlaybackOwner && guest.State.PlayMode == "ORDER_LOOP", "join follows host");
        var list = new[] { "10", "11", "12" };
        guest.StartList(list, sequential: true);
        await guest.Tick();
        await host.Tick();
        Check(host.Session.IsHost && !host.Session.IsPlaybackOwner && !guest.Session.IsHost && guest.Session.IsPlaybackOwner &&
            host.State.StopAtEnd && host.State.Queue.SequenceEqual(list), "guest Enter owns order without changing membership role");
        Check(server.PlayMode == "ORDER_LOOP" && server.PlaylistVersion?.Count == 2,
            "sequential uses the compatible server mode and both writers stay in the version vector");
        int commands = server.Commands;
        int Reports() => server.Calls.Count(call => call.Path.EndsWith("sync/list/command/report"));
        int reports = Reports();
        host.State.PlayMode = "RANDOM";
        host.State.StopAtEnd = false;
        await host.Tick();
        Check(Reports() == reports && server.Commands == commands, "follower cannot replace the owner's mode");
        // Even a stale local mode must not leak into a follower's list report.
        host.State.Insertions = new[] { "10", "21", "12" };
        await host.Tick();
        await guest.Tick();
        Check(server.PlayMode == "ORDER_LOOP" && server.PlaylistVersion!.OfType<JObject>()
            .Any(v => v.Value<string>("userId") == "123" && ListenTogetherRevision.TryRead(v.Value<long>("version"), out var f) &&
                f.HasFlag(ListenTogetherFlags.Sequential)), "follower publishes the owner's order with an insertion");
        host.State.PlayMode = "ORDER_LOOP";
        host.State.StopAtEnd = true;
        Check(guest.State.Queue.SequenceEqual(list) && guest.State.Insertions.SequenceEqual(host.State.Insertions) &&
            guest.State.InsertionIndex == -1 && guest.State.StopAtEnd && guest.Session.IsPlaybackOwner && server.Commands == commands,
            "overlap and current song inside pending insert do not advance the main list");
        foreach (var (id, index) in new[] { ("10", 0), ("21", 1), ("12", 2) })
        {
            guest.Move(id, index);
            await guest.Tick();
            await host.Tick();
            Check(host.State.Playback.SongId == id && host.State.InsertionIndex == index &&
                host.State.Queue.SequenceEqual(list) && !host.Session.IsPlaybackOwner, $"insertion {index} keeps base queue and owner");
        }
        guest.Move("11");
        await guest.Tick();
        await host.Tick();
        Check(host.State.Insertions.Length == 0 && host.State.InsertionIndex == -1 && host.State.Playback.SongId == "11" &&
            host.State.Queue.SequenceEqual(list) && guest.Session.IsPlaybackOwner, "host insertion returns to guest's original successor");
        int stable = server.Commands + Reports();
        for (int i = 0; i < 4; i++) { await guest.Tick(); await host.Tick(); }
        Check(server.Commands + Reports() == stable, "restored batch does not bounce back as a playlist change");

        guest.State.StopAtEnd = false;
        await guest.Tick(); await host.Tick();
        Check(!host.State.StopAtEnd, "sequential to loop changes even though the wire mode is identical");
        guest.State.StopAtEnd = true;
        await guest.Tick(); await host.Tick();
        Check(host.State.StopAtEnd, "loop to sequential is observable independently of the song");
        guest.Move("12");
        await guest.Tick(); await host.Tick();
        guest.End();
        await guest.Tick();
        Check(server.Command.Value<string>("commandType") == "PAUSE" && server.Command.Value<long>("progress") == 0 &&
            server.Command.Value<string>("targetSongId") == "12", "natural end keeps a valid song for the final PAUSE");
        host.Move("10"); // simulated late local wrap
        await host.Tick();
        Check(!host.State.Playback.HasSong && host.Stops == 1 && host.Session.IsStopped, "terminal command beats a pending local wrap");
        int endingCommands = server.Commands;
        await host.Tick(); await guest.Tick();
        Check(server.Commands == endingCommands && host.Stops == 1, "end is applied once without an echo");
        server.Command = FakeRoom.Remote("10", true, ++server.Now, 0);
        server.Command["userId"] = "123";
        await guest.Tick();
        Check(!guest.State.Playback.HasSong && server.Commands == endingCommands + 1 &&
            server.Command.Value<string>("playStatus") == "PAUSE", "a conflicting wrap is explicitly stopped again");
        await host.Tick();
        host.StartList(list, sequential: false);
        await host.Tick(); await guest.Tick();
        Check(guest.State.Playback.SongId == "10" && !guest.State.StopAtEnd && !guest.Session.IsPlaybackOwner &&
            host.Session.IsPlaybackOwner && !guest.Session.IsStopped, "explicit Enter after a stop starts a new order");
        guest.StartList(list, sequential: true);
        int before = host.Starts;
        await guest.Tick(); await host.Tick();
        Check(host.Starts == before + 1 && !host.Session.IsPlaybackOwner && host.State.StopAtEnd,
            "same track and list explicitly reselected transfers control");
        guest.State.PlayMode = "SINGLE_LOOP";
        guest.State.StopAtEnd = false;
        await guest.Tick(); await host.Tick();
        host.State.Insertions = new[] { "31", "32" };
        await host.Tick(); await guest.Tick();
        guest.Move("31", 0);
        await guest.Tick(); await host.Tick();
        guest.Move("32", 1);
        await guest.Tick(); await host.Tick();
        guest.Move("10");
        await guest.Tick(); await host.Tick();
        Check(host.State.PlayMode == "SINGLE_LOOP" && host.State.Playback.SongId == "10" && host.State.Insertions.Length == 0,
            "repeat-one interlude returns to the original song with repeat-one intact");
        guest.StartList(new[] { "51" }, sequential: true);
        await guest.Tick(); await host.Tick();
        host.State.Insertions = new[] { "52" };
        await host.Tick(); await guest.Tick();
        guest.Move("52", 0);
        await guest.Tick(); await host.Tick();
        guest.End();
        await guest.Tick(); await host.Tick();
        Check(server.VisibleCommand().Value<string>("targetSongId") == "52" &&
            server.VisibleCommand().Value<string>("commandType") == "PAUSE", "final inserted track remains addressable for PAUSE");
        Check(host.Session.IsStopped && host.State.Insertions.Length == 0 && host.State.Queue.SequenceEqual(new[] { "51" }),
            "sequential last-track insertion restores the original list before stopping");
        guest.StartList(list, sequential: false);
        await guest.Tick(); await host.Tick();
        guest.State.Insertions = new[] { "90", "91" };
        host.State.Insertions = new[] { "80", "81" };
        await host.Tick(); await guest.Tick(); await host.Tick();
        var expected = new[] { "80", "81", "90", "91" };
        Check(guest.State.Insertions.SequenceEqual(expected) && host.State.Insertions.SequenceEqual(expected),
            "both players can enqueue before receiving the earlier insertion");
        guest.Move("80", 0);
        await guest.Tick(); await host.Tick();
        host.StartList(new[] { "50", "51" }, sequential: true);
        await host.Tick(); await guest.Tick();
        Check(!guest.Session.IsPlaybackOwner && guest.State.Playback.SongId == "50" && guest.State.StopAtEnd &&
            guest.State.Insertions.Length == 0 && guest.State.Queue.SequenceEqual(new[] { "50", "51" }),
            "new Enter mid-interlude cancels the suspended context on both players");
        Check(!ListenTogetherRevision.TryRead(1, out _) && !ListenTogetherRevision.TryRead(1792000000000L, out _),
            "untagged native and legacy sequence numbers stay untagged");
        await host.Session.LeaveAsync(default);
        CheckVersionVector();
        await FailedPublicationAsync();
        await AppendDuringTransitionAsync();
        await ConcurrentInsertionsAsync();
        await EnterDuringAppendAsync();
        await LateAppendAfterStopAsync();
    }

    private static async Task FollowerSeekWithPendingSongAsync()
    {
        var server = new FakeRoom { Members = 2, RequireListedCommandTarget = true };
        var host = new Player(server, "123");
        var guest = new Player(server, "456");
        await host.Start(true);
        await guest.Start(false);
        string[] songs = { "10", "11", "12" };
        guest.StartList(songs, sequential: false);
        guest.State.PlayMode = "SINGLE_LOOP";
        await guest.Tick(); await host.Tick();
        host.State.Insertions = new[] { "99" };
        await host.Tick(); await guest.Tick();
        Check(host.State.Insertions.SequenceEqual(new[] { "99" }) && guest.State.Insertions.SequenceEqual(new[] { "99" }),
            "only the requested song should be queued, with no copy of the current track");

        host.State.Playback.PositionSeconds = 270;
        host.State.SeekVersion++;
        await host.Tick(); await guest.Tick();
        Check(guest.State.Playback.SongId == "10" && Math.Abs(guest.State.Playback.PositionSeconds - 270) < 1 &&
            server.VisibleCommand().Value<string>("commandType") == "seek",
            "host seek reaches guest while an unrelated insertion is pending in repeat-one");
        Check(guest.Session.IsPlaybackOwner && !host.Session.IsPlaybackOwner && guest.State.Queue.SequenceEqual(songs) &&
            guest.State.PlayMode == "SINGLE_LOOP" && guest.State.InsertionIndex == -1, "seeking cannot transfer control or start the insert");
        host.State.Playback = new() { SongId = "10", IsPlaying = false, PositionSeconds = 270 };
        await host.Tick(); await guest.Tick();
        Check(!guest.State.Playback.IsPlaying, "pause is visible with a pending insert");
        guest.State.Playback = new() { SongId = "10", IsPlaying = true, PositionSeconds = 270 };
        await guest.Tick(); await host.Tick();
        Check(host.State.Playback.IsPlaying, "resume travels in the opposite direction while pending");

        host.State.Playback = new(); // follower reached EOF before the owner's transition
        host.Session.AwaitOwnerTransition("10", 278.6);
        guest.Move("99", 0);
        await guest.Tick(); await host.Tick(); await guest.Tick();
        Check(host.State.Playback.SongId == "99" && host.State.InsertionIndex == 0 &&
            guest.State.Insertions.SequenceEqual(new[] { "99" }), "both players enter the insertion exactly once");
        guest.Move("10");
        await guest.Tick(); await host.Tick();
        Check(host.State.Playback.SongId == "10" && host.State.Queue.SequenceEqual(songs) && host.State.Insertions.Length == 0 &&
            host.State.PlayMode == "SINGLE_LOOP", "repeat-one returns to the suspended track after a follower seek");
        await host.Session.LeaveAsync(default);
    }

    private static async Task FollowerEndBeforeSeekReportAsync()
    {
        var server = new FakeRoom { Members = 2, RequireListedCommandTarget = true };
        var owner = new Player(server, "123");
        var follower = new Player(server, "456");
        await owner.Start(true); await follower.Start(false);
        owner.StartList(new[] { "40", "41" }, sequential: true);
        await owner.Tick(); await follower.Tick();
        int commands = server.Commands;
        follower.State.Insertions = new[] { "60" };
        follower.State.Playback = new();
        follower.Session.AwaitOwnerTransition("40", 278.6);
        await follower.Tick();
        Check(server.Commands == commands, "natural follower EOF does not manufacture a seek or play");
        follower.State.SeekVersion++; // the UI completes its last seek after BASS released the stream
        await follower.Tick(); await owner.Tick(); await follower.Tick();
        Check(server.Commands == commands + 1 && owner.State.Playback.SongId == "40" &&
            owner.State.Playback.PositionSeconds >= 278.5 && owner.State.Insertions.SequenceEqual(new[] { "60" }) &&
            server.VisibleCommand().Value<string>("commandType") == "seek",
            "an insertion and a committed seek racing EOF are delivered exactly once");
        Check(server.VisibleCommand().Value<long>("progress") is > 275000 and < 277000,
            "a delayed peer still has playable audio when the stream ended before the seek report");
        owner.Move("60", 0);
        await owner.Tick(); await follower.Tick();
        Check(follower.State.Playback.SongId == "60" && follower.State.InsertionIndex == 0,
            "the owner still advances normally after the late seek");
        follower.State.Playback = new();
        follower.Session.AwaitOwnerTransition("60", 312);
        follower.State.SeekVersion++;
        owner.Move("41");
        await owner.Tick();
        commands = server.Commands;
        await follower.Tick(); await follower.Tick();
        Check(server.Commands == commands && follower.State.Playback.SongId == "41" && follower.State.Insertions.Length == 0,
            "a newer owner transition invalidates an unsent seek from the previous track");
        await owner.Session.LeaveAsync(default);
    }

    private static async Task ResumeDuringPauseAsync()
    {
        var server = new FakeRoom { Members = 2, RequireListedCommandTarget = true };
        var host = new Player(server, "123");
        var guest = new Player(server, "456");
        await host.Start(true); await guest.Start(false);
        guest.StartList(new[] { "41", "42" }, sequential: false);
        guest.State.PlayMode = "SINGLE_LOOP";
        await guest.Tick(); await host.Tick();
        host.State.Insertions = new[] { "51" };
        await host.Tick(); await guest.Tick();
        host.State.Playback.IsPlaying = false;
        host.State.PlayPauseVersion++;
        await host.Tick();
        int commands = server.Commands;
        await guest.InterruptPauseWithResume();
        await host.Tick(); await guest.Tick(); await host.Tick();
        Check(server.Commands == commands + 1 && server.VisibleCommand().Value<string>("commandType") == "PLAY" &&
            host.State.Playback.IsPlaying && guest.State.Playback.IsPlaying && guest.Session.IsPlaybackOwner &&
            host.State.Insertions.SequenceEqual(new[] { "51" }),
            "an explicit resume interrupting a remote pause reaches both players exactly once");
        await host.Session.LeaveAsync(default);
    }

    private static async Task LastFrameCompatibilityAsync()
    {
        var server = new FakeRoom { Members = 2, RequireListedCommandTarget = true };
        var owner = new Player(server, "123");
        var follower = new Player(server, "456");
        await owner.Start(true); await follower.Start(false);
        owner.StartList(new[] { "41", "42" }, sequential: false);
        owner.State.PlayMode = "SINGLE_LOOP";
        await owner.Tick(); await follower.Tick();
        follower.State.Insertions = new[] { "50" };
        await follower.Tick(); await owner.Tick();
        owner.Move("50", 0);
        await owner.Tick(); await follower.Tick();
        int commands = server.Commands;
        follower.State.Playback.DurationSeconds = 312;
        follower.State.Playback.PositionSeconds = 312.1;
        follower.State.SeekVersion++;
        await follower.Tick();
        server.Now += 1300; // A legacy peer extrapolates across the poll and request time.
        var command = server.VisibleCommand();
        double oldTarget = (command.Value<long>("progress") + server.Now - command.Value<long>("serverSeq")) / 1000.0;
        Check(oldTarget is > 310 and < 312, "an older owner receiving an insertion seek late is still before the decoder end");
        await owner.Tick();
        Check(owner.State.Playback.PositionSeconds is > 313 and < 314 && owner.State.Playback.IsPlaying &&
            !owner.Session.IsStopped && owner.State.InsertionIndex == 0,
            "a current owner restores the actual playing seek before normal endpoint clamping");
        follower.State.Playback = new();
        follower.Session.AwaitOwnerTransition("50", 312);
        await follower.Tick(); await follower.Tick();
        Check(server.Commands == commands + 1, "an end-adjacent seek is a single command, with no completion or retry loop");
        owner.Move("41");
        await owner.Tick(); await follower.Tick();
        follower.State.Playback.DurationSeconds = 278;
        follower.State.Playback.IsPlaying = false;
        follower.State.Playback.PositionSeconds = 277.9;
        await follower.Tick(); await owner.Tick();
        follower.State.SeekVersion++;
        await follower.Tick(); await owner.Tick();
        Check(server.VisibleCommand().Value<long>("progress") == 277900 &&
            !owner.State.Playback.IsPlaying && !owner.Session.IsStopped,
            "a paused seek keeps its exact value and is not interpreted as a stop");
        await owner.Session.LeaveAsync(default);
    }

    private static async Task PendingListTransportAsync()
    {
        var server = new FakeRoom { Members = 2, RequireListedCommandTarget = true };
        var owner = new Player(server, "123");
        var peer = new Player(server, "456");
        await owner.Start(true); await peer.Start(false);
        var list = new[] { "21", "22", "23" };
        owner.StartList(list, sequential: false);
        await owner.Tick(); await peer.Tick();
        peer.State.Insertions = new[] { "44", "45" };
        await peer.Tick(); await owner.Tick();
        Check(server.Queue.Values<string>().SequenceEqual(new[] { "44", "45", "21" }) &&
            owner.State.Insertions.SequenceEqual(new[] { "44", "45" }) && owner.State.Queue.SequenceEqual(list),
            "an extra wire target never appears as a third insertion or changes the main list");
        // Moving backwards before the interlude changes the command target.
        peer.State.Playback = new() { SongId = "23", IsPlaying = true };
        await peer.Tick(); await owner.Tick();
        Check(owner.State.Playback.SongId == "23" && owner.State.InsertionIndex == -1 &&
            owner.State.Insertions.SequenceEqual(new[] { "44", "45" }) && server.Queue.Last!.Value<string>() == "23",
            "the retained ID follows a different suspended song");
        // The retained song is now deliberately requested in the middle.
        peer.State.Insertions = new[] { "44", "45", "23", "46" };
        await peer.Tick(); await owner.Tick();
        Check(owner.State.Insertions.SequenceEqual(peer.State.Insertions) &&
            server.Queue.Values<string>().SequenceEqual(peer.State.Insertions),
            "requesting the retained song preserves its real order and the following item");
        int calls = server.Calls.Count;
        for (int i = 0; i < 3; i++) { await owner.Tick(); await peer.Tick(); }
        Check(!server.Calls.Skip(calls).Any(c => c.Path.EndsWith("command/report")),
            "a stable pending list does not generate more playlist or playback reports");
        await owner.Session.LeaveAsync(default);
    }

    private static async Task EnterDuringAppendAsync()
    {
        foreach (bool selectionLast in new[] { true, false })
        {
            var server = new FakeRoom { Members = 2, RequireListedCommandTarget = true };
            var host = new Player(server, "123");
            var guest = new Player(server, "456");
            await host.Start(true);
            await guest.Start(false);
            var newList = new[] { "90", "91" };
            guest.StartList(newList, sequential: true);
            host.State.Insertions = new[] { "22", "23" };
            var last = selectionLast ? guest : host;
            last.BeforePlaylistWrite = selectionLast ? host.Tick : guest.Tick;
            await last.Tick();
            for (int pass = 0; pass < 3; pass++) { await host.Tick(); await guest.Tick(); }
            Check(guest.Session.IsPlaybackOwner && !host.Session.IsPlaybackOwner &&
                guest.State.Queue.SequenceEqual(newList) && host.State.Queue.SequenceEqual(newList) &&
                guest.State.Insertions.Length == 0 && host.State.Insertions.Length == 0 &&
                host.State.StopAtEnd && guest.State.StopAtEnd && host.State.Playback.SongId == "90",
                $"a late insertion of the old queue cannot take ownership away from Enter, selectionLast={selectionLast}");
            await host.Session.LeaveAsync(default);
        }
    }

    private static async Task LateAppendAfterStopAsync()
    {
        foreach (bool inserted in new[] { false, true })
        {
            var server = new FakeRoom { Members = 2, RequireListedCommandTarget = true };
            var owner = new Player(server, "123");
            var peer = new Player(server, "456");
            await owner.Start(true); await peer.Start(false);
            var original = new[] { "21" };
            owner.StartList(original, sequential: true);
            await owner.Tick(); await peer.Tick();
            if (inserted)
            {
                peer.State.Insertions = new[] { "31" };
                await peer.Tick(); await owner.Tick();
                owner.Move("31", 0);
                await owner.Tick(); await peer.Tick();
            }
            // The peer sent an append just before learning that the queue had
            // ended. The service receives its REPLACE after the owner's PAUSE.
            peer.State.Insertions = peer.State.Insertions.Append("32").ToArray();
            owner.End();
            peer.BeforePlaylistWrite = owner.Tick;
            await peer.Tick();
            await peer.Tick();
            await owner.Tick();
            for (int pass = 0; pass < 3; pass++) { await peer.Tick(); await owner.Tick(); }
            Check(owner.Session.IsStopped && peer.Session.IsStopped &&
                owner.State.Insertions.Length == 0 && peer.State.Insertions.Length == 0 &&
                owner.State.Queue.SequenceEqual(original) && peer.State.Queue.SequenceEqual(original) &&
                !server.Queue.Values<string>().Contains("32") &&
                server.VisibleCommand().Value<string>("commandType") == "PAUSE",
                $"an append arriving after the stop cannot restore a stale insertion, inserted={inserted}");
            Check(peer.Stops == 1, "repairing a stale list does not announce the same stop twice");
            int calls = server.Calls.Count;
            await owner.Tick(); await peer.Tick();
            Check(!server.Calls.Skip(calls).Any(c => c.Path.EndsWith("command/report")),
                "stopped sessions converge after a late insertion");
            peer.StartList(new[] { "32", "33" }, sequential: false);
            await peer.Tick(); await owner.Tick();
            Check(peer.Session.IsPlaybackOwner && !owner.Session.IsPlaybackOwner && !owner.Session.IsStopped &&
                owner.State.Playback.SongId == "32", "a new Enter is accepted after repairing the stopped list");
            await owner.Session.LeaveAsync(default);
        }
    }

    private static async Task ConcurrentInsertionsAsync()
    {
        foreach (bool ownerLast in new[] { true, false })
        {
            var server = new FakeRoom { Members = 2, RequireListedCommandTarget = true };
            var owner = new Player(server, "123");
            var peer = new Player(server, "456");
            await owner.Start(true);
            await peer.Start(false);
            owner.State.Insertions = new[] { "20", "21" };
            peer.State.Insertions = new[] { "30", "31" };
            // Both reads finish before either REPLACE, so the server's last
            // writer initially hides the other person's additions.
            var last = ownerLast ? owner : peer;
            var first = ownerLast ? peer : owner;
            last.BeforePlaylistWrite = first.Tick;
            await last.Tick();
            for (int pass = 0; pass < 3; pass++) { await owner.Tick(); await peer.Tick(); }
            Check(owner.State.Insertions.SequenceEqual(peer.State.Insertions) &&
                owner.State.Insertions.Order().SequenceEqual(new[] { "20", "21", "30", "31" }) &&
                owner.Session.IsPlaybackOwner && !peer.Session.IsPlaybackOwner,
                $"simultaneous playlist writes converge without losing tracks, ownerLast={ownerLast}");
            int reports = server.Calls.Count;
            await owner.Tick(); await peer.Tick();
            Check(!server.Calls.Skip(reports).Any(call => call.Path.EndsWith("command/report")),
                "the combined playlist is not continually republished");
            await owner.Session.LeaveAsync(default);
        }
    }

    private static async Task AppendDuringTransitionAsync()
    {
        var server = new FakeRoom { Members = 2, RequireListedCommandTarget = true };
        var owner = new Player(server, "123");
        var peer = new Player(server, "456");
        await owner.Start(true);
        await peer.Start(false);
        peer.State.Insertions = new[] { "1", "11" };
        await peer.Tick(); await owner.Tick();

        // The same ID occurs in both lists. A peer's playlist-only edit still
        // contains the old transport command until the owner publishes GOTO.
        owner.Move("1", 0);
        peer.State.Insertions = new[] { "1", "11", "12" };
        await peer.Tick(); await owner.Tick(); await peer.Tick();
        Check(owner.State.InsertionIndex == 0 && peer.State.InsertionIndex == 0 &&
            server.Command.Value<string>("commandType") == "GOTO" &&
            owner.State.Insertions.SequenceEqual(new[] { "1", "11", "12" }),
            "append cannot rewind a pending transition even when both songs have the same ID");

        owner.Move("11", 1);
        peer.State.Insertions = new[] { "1", "11", "12", "13" };
        await peer.Tick(); await owner.Tick(); await peer.Tick();
        Check(owner.State.InsertionIndex == 1 && peer.State.InsertionIndex == 1 &&
            peer.State.Playback.SongId == "11", "append while changing tracks preserves the new insertion cursor");

        owner.Move("13", 3);
        await owner.Tick(); await peer.Tick();
        peer.State.Insertions = new[] { "1", "11", "12", "13", "14" };
        owner.Move("2");
        await owner.Tick(); await peer.Tick(); await owner.Tick();
        Check(owner.State.Insertions.SequenceEqual(new[] { "14" }) && peer.State.Insertions.SequenceEqual(new[] { "14" }) &&
            peer.State.Playback.SongId == "2", "unsent addition survives restoration without replaying the completed batch");

        owner.Move("14", 0);
        await owner.Tick(); await peer.Tick();
        peer.State.Insertions = new[] { "14", "15" };
        owner.Move("3");
        await peer.Tick(); await owner.Tick(); await peer.Tick();
        Check(owner.State.Insertions.SequenceEqual(new[] { "15" }) && peer.State.Insertions.SequenceEqual(new[] { "15" }) &&
            peer.State.Playback.SongId == "3", "received addition at restoration is scheduled after the new song");
        await owner.Session.LeaveAsync(default);
    }

    private static void CheckVersionVector()
    {
        var first = new ListenTogetherRevision();
        var second = new ListenTogetherRevision();
        static JObject Entry(string writer, long version) => new() { ["userId"] = writer, ["version"] = version };
        var initial = new JArray(Entry("123", first.Next(ListenTogetherFlags.NewSelection)));
        second.Accept(initial, second.Inspect(initial));
        long next = second.Next(ListenTogetherFlags.Sequential | ListenTogetherFlags.NewSelection);
        second.Published("456", next);
        Check(second.Inspect(initial).Stale, "cached snapshot missing the publishing participant is stale");
        var vector = new JArray(Entry("456", next), initial[0]!.DeepClone());
        var latest = first.Inspect(vector);
        Check(latest.Changed && latest.Writer == "456" && latest.Number == next,
            "version selection does not depend on the last item in the server vector");
        Check(first.Inspect(vector).Changed, "a version remains retryable until it has been applied");
        first.Accept(vector, latest);
        var reordered = new JArray(vector.Reverse().Select(t => t.DeepClone()));
        Check(!first.Inspect(reordered).Changed && first.Inspect(reordered).Writer == "456",
            "participant reordering alone cannot hand off control");
        long revision = first.Next(ListenTogetherFlags.Insertion | ListenTogetherFlags.Follower);
        Check(revision > next && revision < 1L << 53, "revisions advance across publishers and stay JSON-safe");
        first.Published("123", revision);
        Check(first.Inspect(reordered).Stale, "an old participant entry cannot undo an accepted insertion");
    }

    private static async Task FailedPublicationAsync()
    {
        var server = new FakeRoom();
        bool reject = false;
        var room = new ListenTogetherSession(new ListenTogetherApi((path, data, token) =>
        {
            if (reject && path.EndsWith("play/command/report")) throw new HttpRequestException("fixture");
            return server.Send(path, data, token);
        }), "123", () => server.Now);
        var state = Local("77", 0, true, server.Now);
        state.StopAtEnd = true;
        Task Apply(ListenTogetherRemoteState update, CancellationToken token) => Task.CompletedTask;
        await room.StartAsync(null, () => state, Apply, default);
        int before = server.Commands;
        room.CompleteSequentialQueue("77");
        state.Playback = new();
        reject = true;
        try { await room.TickAsync(() => state, Apply, default); }
        catch (HttpRequestException) { }
        Check(server.Commands == before && room.IsStopped, "failed terminal PAUSE leaves a retry pending");
        reject = false;
        server.Now += 12000;
        await room.TickAsync(() => state, Apply, default);
        await room.TickAsync(() => state, Apply, default);
        Check(server.Commands == before + 1 && server.Command.Value<string>("playStatus") == "PAUSE" &&
            server.Command.Value<string>("targetSongId") == "77", "a terminal stop retries once with the last valid song");
        await room.LeaveAsync(default);
    }
}
