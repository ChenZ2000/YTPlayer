using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using YTPlayer;
using YTPlayer.Core;
using YTPlayer.Core.Playback;
using YTPlayer.Models;
using static Program;

internal static class PlaybackModeTests
{
    private static SongInfo Track(int id, int size = 0) => new()
    {
        Id = id.ToString(), Name = $"Fixture {id}", Artist = "Fixture", Duration = 1,
        Url = $"http://127.0.0.1:1/original/{id}", Level = "standard", Size = size, IsAvailable = true
    };

    private static void CheckInsertions()
    {
        var queue = new PlaybackQueueManager();
        var original = new[] { Track(1), Track(2), Track(3) };
        var first = Track(8);
        var second = Track(9);
        var last = Track(10);
        queue.ManualSelect(original[0], original, "original");
        Check(queue.EnqueueInjections(new[] { first, second, original[2] }, "other") == 3,
            "insertion can contain a song in the main playlist");
        queue.SetPendingInjection(last, "third");
        Check(queue.PendingInjection == first && queue.PredictNext(PlayMode.Sequential) == first &&
            queue.CaptureSnapshot().PendingInjection == first, "adding a second selection does not replace the pending playlist");
        Check(queue.AdvanceForPlayback(first, PlayMode.Sequential, "").Route == PlaybackRoute.PendingInjection &&
            queue.QueueIndex == 0 && queue.IsInInjection, "preload consumes exactly the first pending track");
        Check(queue.MovePrevious(PlayMode.Sequential, true, "").Song == original[0] &&
            queue.MoveNext(PlayMode.Sequential, true, "").Song == first, "previous across the boundary preserves the playlist");
        Check(queue.MoveNext(PlayMode.Sequential, false, "").Song == second && queue.RemoveSongById(second.Id) &&
            queue.PredictNext(PlayMode.Sequential) == original[2], "missing inserted track does not discard the rest");
        Check(queue.AdvanceForPlayback(original[2], PlayMode.Sequential, "").Route == PlaybackRoute.Injection &&
            queue.QueueIndex == 0 && original[2].ViewSource == "original", "overlapping IDs do not advance or rename the main playlist");
        Check(queue.TryGetInjectionSource(last.Id, out var source) && source == "third" &&
            queue.MoveNext(PlayMode.Sequential, true, "").Song == last, "additional inserts run in request order with their own source");
        Check(queue.MoveNext(PlayMode.Sequential, false, "").Song == original[1] && !queue.IsInInjection &&
            !queue.HasPendingInjection, "batch resumes at the original successor once");
        var shuffled = queue.PredictNext(PlayMode.Random);
        queue.EnqueueInjections(new[] { first, last }, "other");
        Check(queue.MoveNext(PlayMode.Random, false, "").Song == first &&
            queue.MoveNext(PlayMode.Random, false, "").Song == last &&
            queue.MoveNext(PlayMode.Random, false, "").Song == shuffled, "inserted list preserves the predicted shuffle successor");
        queue.ManualSelect(original[2], original, "original");
        queue.EnqueueInjections(new[] { first, last }, "other");
        queue.MoveNext(PlayMode.Sequential, false, "");
        queue.MoveNext(PlayMode.Sequential, false, "");
        Check(queue.MoveNext(PlayMode.Sequential, false, "").ReachedBoundary && !queue.IsInInjection,
            "insert at end of an ordered playlist finishes without wrapping");
        queue.EnqueueInjections(new[] { first, last }, "other");
        queue.ManualSelect(original[1], original, "new");
        Check(!queue.HasPendingInjection && queue.PredictNext(PlayMode.Sequential) == original[2],
            "new explicit selection clears the old context's insertions");
        queue.EnqueueInjections(new[] { original[0], last }, "other");
        queue.MoveNext(PlayMode.Sequential, false, "");
        Check(queue.RemoveSongById(original[0].Id) && queue.QueueCount == 3 && queue.QueueIndex == 1 &&
            queue.MoveNext(PlayMode.Sequential, false, "").Song == last, "failed interlude leaves overlapping main-list rows intact");
    }

    internal static void CheckQueue()
    {
        CheckInsertions();
        var queue = new PlaybackQueueManager();
        var songs = Enumerable.Range(1, 5).Select(id => Track(id)).ToArray();
        foreach (var mode in Enum.GetValues<PlayMode>())
            Check(queue.PredictNext(mode) == null && queue.MoveNext(mode, false, "").QueueEmpty, $"{mode} empty queue");

        queue.TrySyncQueueWithView(songs, "list", 0);
        Check(queue.MovePrevious(PlayMode.Sequential, true, "").ReachedBoundary, "ordered playback stays at the start");
        Check(queue.MovePrevious(PlayMode.Loop, true, "").Song == songs[^1], "repeat all wraps backwards");
        Check(queue.PredictNext(PlayMode.Sequential) == null && queue.MoveNext(PlayMode.Sequential, false, "").ReachedBoundary,
            "ordered playback stops at the end");
        Check(queue.MoveNext(PlayMode.Loop, true, "").Song == songs[0], "repeat all wraps forwards");

        var inserted = Track(20);
        queue.SetPendingInjection(inserted, "other");
        Check(queue.PredictNext(PlayMode.LoopOne) == inserted && queue.MoveNext(PlayMode.LoopOne, false, "").Song == inserted,
            "even repeat one starts a pending insertion on the next natural end");
        Check(queue.PredictNext(PlayMode.LoopOne) == songs[0] && queue.MoveNext(PlayMode.LoopOne, false, "").Song == songs[0] &&
            queue.MoveNext(PlayMode.LoopOne, false, "").Song == songs[0] && !queue.HasPendingInjection,
            "repeat one resumes the original track after the insertion");
        queue.SetPendingInjection(inserted, "other");
        Check(queue.MoveNext(PlayMode.LoopOne, true, "").Song == inserted, "manual next can enter an insertion early");
        Check(queue.AdvanceForPlayback(songs[1], PlayMode.Loop, "other").QueueIndex == 1 && !queue.IsInInjection,
            "gapless return from injection uses the original queue");
        queue.TrySyncQueueWithView(songs, "list", 4);
        queue.MoveNext(PlayMode.Loop, false, "");
        queue.RemoveSongById(songs[0].Id);
        Check(queue.MoveNext(PlayMode.Loop, false, "").Song == songs[1], "missing first track after wrapping does not skip the new first item");

        queue.TrySyncQueueWithView(songs, "list", 0);
        Check(!queue.AdvanceForPlayback(songs[3], PlayMode.Loop, "").HasSong && queue.QueueIndex == 0,
            "an obsolete preload cannot move the queue");

        var duplicate = Track(1);
        queue.ManualSelect(duplicate, new[] { songs[0], duplicate, songs[2] }, "list");
        Check(queue.QueueIndex == 1, "manual selection of a repeated ID uses its own row");
        queue.MovePrevious(PlayMode.Loop, true, "");
        Check(queue.AdvanceForPlayback(duplicate, PlayMode.Loop, "").QueueIndex == 1 &&
            queue.PredictNext(PlayMode.Loop) == songs[2], "duplicate IDs cannot trap gapless playback on the first occurrence");

        queue.TrySyncQueueWithView(songs[..3], "list", 0);
        var promised = queue.PredictNext(PlayMode.Random);
        queue.TryAppendQueueSongs(songs[3..], "list");
        Check(queue.PredictNext(PlayMode.Random) == promised, "growing a shuffle queue preserves its planned next track");
        var expanded = new HashSet<int> { 0 };
        for (int n = 0; n < 4; n++) expanded.Add(queue.MoveNext(PlayMode.Random, false, "").QueueIndex);
        Check(expanded.Count == 5, "appended tracks participate in the current shuffle cycle");

        for (int turn = 0; turn < 100; turn++)
        {
            queue.TrySyncQueueWithView(songs, "list", turn % songs.Length);
            var heard = new HashSet<string> { songs[turn % songs.Length].Id };
            heard.Add(queue.MoveNext(PlayMode.Random, false, "").Song.Id);
            var missing = queue.MoveNext(PlayMode.Random, false, "").Song;
            queue.RemoveSongById(missing.Id);
            for (int i = 0; i < songs.Length - 3; i++)
                heard.Add(queue.MoveNext(PlayMode.Random, false, "").Song.Id);
            Check(heard.Count == songs.Length - 1 && !heard.Contains(missing.Id),
                "skipping a shuffle entry preserves the remaining permutation");
        }

        for (int size = 2; size <= songs.Length; size++)
        {
            queue.TrySyncQueueWithView(songs[..size], "list", 0);
            var forward = queue.PredictNext(PlayMode.Random);
            queue.MovePrevious(PlayMode.Random, true, "");
            Check(queue.MoveNext(PlayMode.Random, true, "").QueueIndex == 0 && queue.PredictNext(PlayMode.Random) == forward,
                "expanding previous history preserves the predicted next entry");
            int last = 0;
            for (int i = 0; i < 120; i++)
            {
                // Travel beyond both ends of the recorded shuffle history.
                int count = i * 2 + 1;
                for (int j = 0; j < count; j++)
                {
                    var step = i % 2 == 0 ? queue.MovePrevious(PlayMode.Random, true, "") : queue.MoveNext(PlayMode.Random, true, "");
                    if (step.QueueIndex == last || !step.HasSong)
                        throw new Exception($"Shuffle repeated at a history boundary (size={size}, turn={i})");
                    last = step.QueueIndex;
                }
            }
        }

        queue.TrySyncQueueWithView(songs, "list", 0);
        // Exercise the history cap as well as a mixture of preloaded and cold advances.
        var seen = new HashSet<int> { 0 };
        int previous = 0;
        for (int i = 1; i <= 10000; i++)
        {
            var predicted = queue.PredictNextAvailable(PlayMode.Random);
            if (predicted != queue.PredictNext(PlayMode.Random) || queue.QueueIndex != previous)
                throw new Exception("Shuffle prediction moved the cursor or re-rolled the next track");
            var move = i % 2 == 0 ? queue.AdvanceForPlayback(predicted, PlayMode.Random, "") : queue.MoveNext(PlayMode.Random, false, "");
            if (move.Song != predicted || move.QueueIndex == previous || !seen.Add(move.QueueIndex))
                throw new Exception($"Shuffle mismatch or repeat in cycle at step {i}");
            if (seen.Count == songs.Length) seen.Clear();
            previous = move.QueueIndex;
        }
        Check(seen.Count == 1, "10,000 shuffle advances match prediction, with a full permutation each cycle");
        var current = queue.QueueIndex;
        queue.MovePrevious(PlayMode.Random, true, "");
        Check(queue.PredictNext(PlayMode.Random) == songs[current] && queue.MoveNext(PlayMode.Random, true, "").QueueIndex == current,
            "previous and next follow actual shuffle history");
    }

    // --mode-tests needs no account, external service, encoder or audio file.
    // A short MP3, WAV, OGG or FLAC can also be supplied for codec coverage.
    internal static byte[] SilentWave()
    {
        const int rate = 44100, dataLength = rate * 2 / 5; // 200 ms, mono PCM16
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataLength);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataLength);
        writer.Write(new byte[dataLength]);
        return stream.ToArray();
    }

    [DllImport("bass.dll")]
    private static extern bool BASS_PluginFree(int handle);

    internal static void CheckPlayback(byte[] bytes, int repeats)
    {
        // The isolated profile doubles as the portable application root in these tests.
        var libs = Directory.CreateDirectory(Path.Combine(Environment.GetEnvironmentVariable("YTPLAYER_ROOT")!, "libs"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "bassflac.dll"), Path.Combine(libs.FullName, "bassflac.dll"));
        try { RunPlayerTests(bytes, repeats); }
        finally { BASS_PluginFree(0); }
    }

    private static void RunPlayerTests(byte[] bytes, int repeats)
    {
        Control.CheckForIllegalCrossThreadCalls = true;
        foreach (bool changeQuality in new[] { false, true })
        {
            using var player = new Player(bytes, PlayMode.Sequential, 2, preload: true);
            player.Play(0);
            player.Engine.Pause();
            player.ChangeQuality(); // Requests high. The service fixture can only provide standard.
            player.Until(() => player.HasPreload && player.Media.Renewals > 0, "fallback quality prepared");
            int resolutions = player.Media.Renewals;
            player.Songs[1].SetQualityUrl("lossless", "http://127.0.0.1:1/lossless/2", bytes.Length, true);
            // A remote GOTO consumes the prepared item through the foreground path.
            player.Play(1, requestedQuality: changeQuality ? QualityLevel.Lossless : null);
            Check(player.Media.Renewals == resolutions, "a valid fallback preload is not resolved a second time");
            Check(player.Engine.CurrentSong?.Id == "2" && player.Engine.CurrentSong.Level == (changeQuality ? "lossless" : "standard"),
                "a quality override takes priority over a prepared fallback");
        }

        foreach (var mode in new[] { PlayMode.LoopOne, PlayMode.Loop, PlayMode.Random })
        {
            using var player = new Player(bytes, mode, mode == PlayMode.LoopOne ? 3 : 1);
            player.Play(0);
            var cache = player.Engine.CurrentCacheManager;
            int requests = player.Media.Reads;
            player.Media.ExpiredId = "1";
            player.Until(() => player.Repeats >= repeats, $"{mode} repeated {repeats} times", 3 + repeats * 2);
            Check(player.Engine.CurrentCacheManager == cache && player.Media.Reads == requests && player.Media.Renewals == 0,
                $"{mode} reuses the stream after the original URL is rejected (cache={player.Engine.CurrentCacheManager == cache}, reads={requests}/{player.Media.Reads}, refresh={player.Media.Renewals})");
            Check(player.Queue.QueueIndex == 0 && player.Starts.All(id => id == "1"), $"{mode} keeps the same song");
            player.Engine.Pause();
            int count = player.Repeats;
            Pump(350);
            Check(player.Engine.IsPaused && player.Repeats == count, $"{mode} pause remains effective");
            player.Engine.Resume();
            player.Until(() => player.Repeats > count, $"{mode} resumes");
            player.Stop();
            Pump(350);
            Check(player.Engine.CurrentSong == null && !player.Engine.IsPlaying, $"{mode} stop remains effective");
            Console.WriteLine($"PASS {mode} {player.Repeats} repeats, {requests} media read(s)");
        }

        foreach (bool preload in new[] { false, true })
        {
            using var player = new Player(bytes, PlayMode.Loop, 3, preload);
            player.Media.ExpiredId = "2";
            player.Play(0);
            player.Until(() => player.Starts.Count >= repeats + 1, "loop continues after expired link", 5 + repeats * 2);
            Check(player.Starts.Select((id, i) => id == (i % 3 + 1).ToString()).All(x => x), "repeat all wraps in order");
            Check(player.Media.Renewals == 1 && player.Songs[1].Url.Contains("/fresh/"), "refresh bypasses both URL caches exactly once");
            Check(player.Errors.IsEmpty, "a recovered URL does not cause a false error");
            if (preload) Check(player.Transitions > 0, "actual gapless path exercised");
            Console.WriteLine($"PASS repeat all, preload={preload}, starts={player.Starts.Count}, gapless={player.Transitions}");
        }

        using (var player = new Player(bytes, PlayMode.Sequential, 3, true))
        {
            player.Play(0);
            player.Until(() => player.Starts.Count >= 3 && player.Engine.CurrentSong == null, "ordered queue finishes", 8);
            Pump(250);
            Check(player.Starts.SequenceEqual(new[] { "1", "2", "3" }), "ordered playback plays each song exactly once");
        }

        using (var player = new Player(bytes, PlayMode.Loop, 3, true))
        {
            player.Play(2);
            player.Engine.Pause();
            player.Until(() => player.Media.Reads >= 2, "first item preloaded at list end");
            player.ChangeMode(PlayMode.Sequential);
            player.Engine.Resume();
            player.Until(() => player.Engine.CurrentSong == null, "mode change discards obsolete wrap");
            Pump(250);
            Check(player.Starts.SequenceEqual(new[] { "3" }), "old preload cannot restart ordered playback");
        }

        using (var player = new Player(bytes, PlayMode.Loop, 3, true))
        {
            player.Play(0);
            player.Engine.Pause();
            player.Until(() => player.HasPreload, "next item ready before switching to repeat one");
            player.ChangeMode(PlayMode.LoopOne);
            player.Engine.Resume();
            player.Until(() => player.Repeats >= 2, "new repeat mode takes priority over the prepared song");
            Check(player.Queue.QueueIndex == 0 && player.Starts.All(id => id == "1"), "obsolete preload was discarded");
            player.Engine.Pause();
            var cache = player.Engine.CurrentCacheManager;
            player.ChangeQuality();
            player.Engine.Resume();
            player.Until(() => player.Engine.CurrentSong?.Level == "exhigh" && player.Engine.CurrentCacheManager != cache,
                "repeat reopens at the requested quality");
            int oldRepeats = player.Repeats, reads = player.Media.Reads;
            player.Until(() => player.Repeats >= oldRepeats + 2, "new quality loops");
            Check(player.Media.Reads == reads && player.Starts.All(id => id == "1"),
                "quality change only reopens the current song once");
        }

        using (var player = new Player(bytes, PlayMode.Loop, 1, true))
        {
            player.Play(0);
            player.Until(() => player.Repeats > 0, "single-entry queue loops");
            player.Queue.TryAppendQueueSongs(new[] { Track(2, bytes.Length) }, "fixture");
            player.Until(() => player.Starts.Contains("2"), "growing the queue ends single-track looping");
            player.Until(() => player.Engine.CurrentSong?.Id == "1", "expanded list wraps");
        }

        foreach (bool preload in new[] { false, true })
        {
            using var player = new Player(bytes, PlayMode.LoopOne, 3, preload);
            player.Play(0);
            player.Until(() => player.Repeats >= 1, "repeat one active before insertion");
            player.Queue.EnqueueInjections(new[] { Track(10, bytes.Length), Track(11, bytes.Length) }, "other");
            player.ChangeMode(PlayMode.LoopOne); // refresh the native loop flag and preload, as Ctrl+I does
            player.Until(() => player.Starts.Contains("11") && player.Engine.CurrentSong?.Id == "1",
                "batch overrides repeat one once and returns to the original track", 8);
            int count = player.Repeats;
            player.Until(() => player.Repeats > count, "native repeat resumes after the final insertion");
            Check(player.Starts.Where(id => id != "1").SequenceEqual(new[] { "10", "11" }) &&
                !player.Queue.IsInInjection && player.Queue.QueueIndex == 0, "batch plays in order without changing the cursor");
        }

        using (var player = new Player(bytes, PlayMode.Loop, 3))
        {
            player.Songs[0].IsAvailable = false;
            player.Play(2);
            player.Until(() => player.Starts.Count >= 4, "loop continues after missing first item", 9);
            Check(player.Starts.Take(4).SequenceEqual(new[] { "3", "2", "3", "2" }), "missing item skipped without losing its neighbor");
        }

        using (var player = new Player(bytes, PlayMode.Loop, 2))
        {
            player.Play(0);
            // Let the native end queue its UI notification, but stop before pumping it.
            Check(SpinWait.SpinUntil(() => player.Engine.CurrentSong == null, 3000), "natural end is pending");
            player.Stop();
            Pump(400);
            Check(player.Starts.Count == 1 && player.Engine.CurrentSong == null, "late natural end cannot undo stop");
        }

        using (var player = new Player(bytes, PlayMode.Loop, 2))
        {
            player.Play(0);
            player.Engine.Pause();
            player.Songs[1].ClearAllQualityUrls();
            player.Songs[1].IsAvailable = true;
            player.Media.HoldResolution = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var next = player.Next();
            player.Until(() => player.Media.Renewals == 1, "manual next is awaiting a link");
            player.Stop();
            player.Media.HoldResolution.TrySetResult();
            player.Until(() => next.IsCompleted, "stopped navigation unwinds");
            next.GetAwaiter().GetResult();
            Pump(300);
            Check(player.Starts.Count == 1 && player.Engine.CurrentSong == null, "late link cannot undo stop");
        }

        using (var player = new Player(bytes, PlayMode.Loop, 3, true))
        {
            player.Play(0);
            player.Engine.Pause();
            player.Until(() => player.HasPreload, "second track ready before UI stall");
            player.Engine.Resume();
            // Simulate a busy UI lasting longer than the entire preloaded track.
            Check(SpinWait.SpinUntil(() => player.Starts.Count >= 2 && player.Engine.CurrentSong == null, 5000),
                "two tracks finished before the UI pumped");
            player.Until(() => player.Starts.Count >= 3, "normal queue resumes after the UI stall");
            Check(player.Starts.Take(3).SequenceEqual(new[] { "1", "2", "3" }), "UI delay does not replay a preloaded track");
        }

        using (var player = new Player(bytes, PlayMode.Random, 3))
        {
            player.Play(0, playlistCount: 20);
            player.Until(() => player.Starts.Count >= 4, "shuffle advances while playlist metadata is incomplete", 10);
            Check(player.Starts.Take(3).Distinct().Count() == 3, "shuffle uses the available queue");
            player.Engine.Pause();
            string currentId = player.Engine.CurrentSong!.Id;
            var manual = player.Next();
            player.Until(() => manual.IsCompleted, "manual shuffle works with a stale playlist count");
            manual.GetAwaiter().GetResult();
            Check(player.Engine.CurrentSong != null && player.Engine.CurrentSong.Id != currentId,
                "incomplete metadata cannot block manual shuffle indefinitely");
        }

        using (var player = new Player(bytes, PlayMode.Random, 3))
        {
            player.Songs[1].IsAvailable = player.Songs[2].IsAvailable = false;
            player.Play(0, playlistCount: 3);
            player.Until(() => player.Repeats >= 2, "shuffle removes both missing tracks without reinserting them", 8);
            Check(player.Queue.CurrentQueue.Count == 1 && player.Starts.All(id => id == "1"),
                "shuffle repeats the only playable track");
        }

        using (var player = new Player(bytes, PlayMode.Random, 5, true))
        {
            player.Play(0);
            player.Until(() => player.Starts.Count >= 10, "shuffle completes two rounds", 22);
            var order = player.Starts.ToArray();
            Check(order[..5].Distinct().Count() == 5 && order[5..10].Distinct().Count() == 5 && order[4] != order[5],
                "gapless shuffle follows complete cycles without adjacent repeats");
            Check(player.Transitions > 0, "preloaded shuffle used");
        }
    }

    private static void Pump(int ms)
    {
        var sw = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(4); } while (sw.ElapsedMilliseconds < ms);
    }

    private sealed class Player : IDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly MainForm _form = new(initializeRuntime: false);
        private readonly NeteaseApiClient _api = new();
        private readonly NextSongPreloader? _preloader;
        internal readonly BassAudioEngine Engine = new();
        internal readonly ConcurrentQueue<string> Starts = new();
        internal readonly ConcurrentQueue<string> Errors = new();
        internal readonly PlaybackQueueManager Queue;
        internal readonly SongInfo[] Songs;
        internal readonly Fixture Media;
        internal int Repeats, Transitions;

        internal Player(byte[] bytes, PlayMode mode, int count, bool preload = false)
        {
            _ = _form.Handle;
            Songs = Enumerable.Range(1, count).Select(i => Track(i, bytes.Length)).ToArray();
            foreach (var song in Songs) song.SetQualityUrl(song.Level, song.Url, song.Size, true);
            Media = new Fixture(bytes);
            Engine.SetVolume(0);
            Engine.PlayMode = mode;
            ReplaceClient(Engine, "_httpClient");
            foreach (var field in typeof(NeteaseApiClient).GetFields(Private).Where(f => f.FieldType == typeof(HttpClient)))
                ReplaceClient(_api, field.Name);
            RegressionTests.Set(_form, "_audioEngine", Engine);
            RegressionTests.Set(_form, "_apiClient", _api);
            RegressionTests.Set(_form, "_config", new ConfigModel { DefaultQuality = "标准音质", PlaybackReportingEnabled = false, FocusFollowPlayback = false });
            Queue = (PlaybackQueueManager)typeof(MainForm).GetField("_playbackQueue", Private)!.GetValue(_form)!;
            if (preload)
            {
                _preloader = new NextSongPreloader(_api, (song, quality, token) =>
                    (Task<SongResolveResult>)Call("ResolveSongPlaybackAsync", song, quality, token, true, false)!);
                ReplaceClient(_preloader, "_httpClient");
                RegressionTests.Set(_form, "_nextSongPreloader", _preloader);
            }
            Call("SetupEventHandlers");
            Engine.PlaybackStarted += (_, song) => Starts.Enqueue(song.Id);
            Engine.PlaybackError += (_, error) => Errors.Enqueue(error);
            Engine.GaplessTransitionCompleted += (_, e) =>
            {
                if (e.IsRepeat) Interlocked.Increment(ref Repeats);
                else Interlocked.Increment(ref Transitions);
            };
        }

        private void ReplaceClient(object owner, string name)
        {
            var field = owner.GetType().GetField(name, Private)!;
            ((HttpClient)field.GetValue(owner)!).Dispose();
            field.SetValue(owner, new HttpClient(Media, disposeHandler: false));
        }

        private object? Call(string method, params object[] args) =>
            typeof(MainForm).GetMethod(method, Private)!.Invoke(_form, args);

        internal bool HasPreload => typeof(BassAudioEngine).GetField("_gaplessPreload", Private)!.GetValue(Engine) != null;

        internal void Play(int index, int? playlistCount = null, QualityLevel? requestedQuality = null)
        {
            string source = playlistCount.HasValue ? "playlist:42" : "fixture";
            if (playlistCount.HasValue)
            {
                RegressionTests.Set(_form, "_currentViewSource", source);
                RegressionTests.Set(_form, "_currentSongs", Songs.ToList());
                RegressionTests.Set(_form, "_currentPlaylist", new PlaylistInfo { Id = "42", TrackCount = playlistCount.Value });
            }
            Queue.TrySyncQueueWithView(Songs, source, index);
            var task = (Task)Call("PlaySongDirectWithCancellation", Songs[index], true, requestedQuality!, index, CancellationToken.None)!;
            Until(() => task.IsCompleted, "initial request completes");
            task.GetAwaiter().GetResult();
            Until(() => !Starts.IsEmpty, "initial track plays");
        }

        internal void Until(Func<bool> done, string description, int seconds = 4)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.Elapsed.TotalSeconds < seconds && Errors.IsEmpty) Pump(5);
            Check(done() && Errors.IsEmpty, $"{description} (starts={Starts.Count}, errors={string.Join(", ", Errors)})");
        }

        internal void ChangeMode(PlayMode mode)
        {
            Engine.PlayMode = mode;
            Call("RefreshNextSongPreload", false);
        }

        internal void ChangeQuality()
        {
            var config = (ConfigModel)typeof(MainForm).GetField("_config", Private)!.GetValue(_form)!;
            config.DefaultQuality = NeteaseApiClient.QualityOrder[1];
            Songs[0].SetQualityUrl("exhigh", "http://127.0.0.1:1/high/1", Songs[0].Size, true);
            Call("RefreshNextSongPreload", true);
        }

        internal Task Next() => (Task)Call("PlayNextAsync", true)!;
        internal void Stop() => Call("StopPlayback");

        public void Dispose()
        {
            Stop();
            Pump(20);
            _preloader?.Dispose();
            Engine.Dispose();
            _form.Dispose();
            _api.Dispose();
            Media.Dispose();
        }
    }

    private sealed class Fixture(byte[] bytes) : HttpMessageHandler
    {
        internal volatile string? ExpiredId;
        internal int Reads, Renewals;
        internal TaskCompletionSource? HoldResolution;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/song"))
            {
                Interlocked.Increment(ref Renewals);
                if (HoldResolution != null) await HoldResolution.Task.WaitAsync(token);
                var id = JObject.Parse(await request.Content!.ReadAsStringAsync(token)).Value<string>("url");
                var json = new JObject { ["success"] = true, ["data"] = new JObject {
                    ["url"] = $"http://127.0.0.1:1/fresh/{id}", ["level"] = "standard", ["size"] = bytes.Length } };
                return new(HttpStatusCode.OK) { Content = new StringContent(json.ToString()) };
            }

            if (!request.RequestUri!.IsLoopback) return new(HttpStatusCode.NotFound);
            if (request.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = bytes.Length;
                head.Headers.AcceptRanges.Add("bytes");
                return head;
            }
            var range = request.Headers.Range?.Ranges.Single();
            if (range?.To != 0) Interlocked.Increment(ref Reads);
            if (ExpiredId != null && request.RequestUri!.AbsolutePath == "/original/" + ExpiredId)
                return new(HttpStatusCode.Forbidden);
            if (range == null) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            int start = (int)(range.From ?? 0), end = (int)Math.Min(range.To ?? bytes.Length - 1, bytes.Length - 1);
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bytes[start..(end + 1)]) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, bytes.Length);
            return response;
        }
    }
}
