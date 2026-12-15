using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using YTPlayer;
using YTPlayer.Core;
using YTPlayer.Core.Lyrics;
using YTPlayer.Core.Playback;
using YTPlayer.Models;
using YTPlayer.Utils;

internal static partial class Program
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int passed;
    private static MainForm form = null!;
    private static readonly List<string> speech = new();
    private static readonly List<string> globalSpeech = new();

    [STAThread]
    private static int Main()
    {
        YTPlayer.L.Initialize("zh-CN");
        string root = Path.Combine(AppContext.BaseDirectory, "test-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("YTPLAYER_ROOT", root);
        Control.CheckForIllegalCrossThreadCalls = true;
        try
        {
            TestCache();
            TestCoordinator();
            TestPlayer();
            Console.WriteLine($"PASS {passed} lyric checks.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            TtsHelper.NarratorFallbackSpeaker = null;
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label + " (spoken: " + string.Join(", ", speech) + ")");
        passed++;
    }

    private static T Get<T>(string name) => (T)typeof(MainForm).GetField(name, Instance)!.GetValue(form)!;
    private static void Set(string name, object? value) => typeof(MainForm).GetField(name, Instance)!.SetValue(form, value);
    private static object? Call(string method, params object?[] args) => typeof(MainForm).GetMethod(method, Instance)!.Invoke(form, args);
    private static EventHandler<T> Handler<T>(string method) where T : EventArgs =>
        typeof(MainForm).GetMethod(method, Instance)!.CreateDelegate<EventHandler<T>>(form);
    private static void Wait(Func<bool> ready, string label)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 3000)
        {
            Application.DoEvents();
            if (ready()) return;
            Thread.Sleep(5);
        }
        throw new TimeoutException(label);
    }

    private static LyricsData Lines() => new("fixture")
    {
        Lines = new[]
        {
            (1.0, "intro"), (1.025, "go"), (1.05, "go"), (1.06, "same"), (1.06, "stamp"),
            (2.02, "early"), (4.0, "first"), (7.0, "second"), (12.0, "third"),
            (23.0, "verse"), (33.1, "after"), (42.0, "ending")
        }.Select(row => new EnhancedLyricLine(TimeSpan.FromSeconds(row.Item1), row.Item2)).ToList()
    };

    private static void TestCache()
    {
        var data = Lines();
        var cache = new LyricsCacheManager();
        using var display = new LyricsDisplayManager(cache);
        display.LoadLyrics(data);
        var changes = new List<string?>();
        display.LyricUpdated += (_, args) => { if (args.IsNewLine) changes.Add(args.CurrentLine?.Text); };
        foreach (double time in new[] { 1d, 41.9, 59, 59, .999, 1.06, 1.06, 1.059 })
            display.UpdatePosition(TimeSpan.FromSeconds(time));
        Check(changes.SequenceEqual(new[] { "intro", "after", "ending", null, "stamp", "go" }), "only the destination, including a cleared intro");
        Check(cache.GetLinesAtTime(TimeSpan.FromSeconds(1.07)).Count == 2, "preserve simultaneous lines");
        Check(cache.GetLinesBetween(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1.06)).Count == 4, "normal tick includes short lines");
        var random = new Random(230);
        var positions = Enumerable.Range(0, 4000).Select(_ => TimeSpan.FromMilliseconds(random.Next(60000)));
        foreach (TimeSpan time in positions.Concat(data.Lines.Select(l => l.Time)))
            Check(cache.GetCurrentLine(time, out _) == data.Lines.LastOrDefault(l => l.Time <= time), "arbitrary seek at " + time);
        display.Clear();
        Check(!cache.HasLyrics && changes[^1] == null, "clearing empties display and cursor");
    }

    private static void TestCoordinator()
    {
        var coordinator = new PositionCoordinator();
        coordinator.ResetForTrack("fixture");
        coordinator.OnSeekRequested(12, false, 6);
        coordinator.OnSeekRequested(36, false, 7);
        coordinator.OnSeekExecuted(12, true, false, 6);
        Check(coordinator.GetEffectivePosition(12, 60, false) == 36, "ignore a stale decoder completion");
        coordinator.OnSeekExecuted(36, false, false, 7);
        Check(coordinator.GetEffectivePosition(12, 60, false) == 12, "failed seek rolls back immediately");
        coordinator.OnSeekRequested(42, false, 8);
        coordinator.ResetForTrack("fixture");
        coordinator.OnSeekExecuted(42, true, false, 8);
        Check(coordinator.GetEffectivePosition(0, 60, false) == 0, "same-ID restart invalidates a completion");
    }

    [DllImport("bass.dll")]
    private static extern int BASS_StreamCreateFile(bool memory, IntPtr data, long offset, long length, uint flags);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    // One minute of in-memory PCM silence, also used to verify live playback.
    private static byte[] Wave()
    {
        const int bytes = 8000 * 2 * 60;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8); writer.Write(bytes + 36); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(8000);
        writer.Write(16000); writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(bytes); writer.Write(new byte[bytes]);
        return stream.ToArray();
    }

    private static void TestPlayer()
    {
        var pcm = Wave();
        var pin = GCHandle.Alloc(pcm, GCHandleType.Pinned);
        try
        {
            using var engine = new BassAudioEngine();
            engine.SetVolume(0);
            int stream = BASS_StreamCreateFile(true, pin.AddrOfPinnedObject(), 0, pcm.Length, 0);
            Check(stream != 0, "silent BASS fixture");
            typeof(BassAudioEngine).GetField("_currentStream", Instance)!.SetValue(engine, stream);
            var song = new SongInfo { Id = "fixture", Name = "Lyric fixture", Artist = "YTPlayer", Duration = 60 };
            typeof(BassAudioEngine).GetField("_currentSong", Instance)!.SetValue(engine, song);
            using var seeks = new SeekManager(engine);
            bool hasFocus = true;
            using var window = new MainForm(false)
            {
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                HasLyricKeyboardFocus = () => hasFocus,
                GlobalLyricSpeaker = text => { globalSpeech.Add(text); return true; }
            };
            form = window;
            window.Show();
            window.Location = new Point(-20000, -20000);
            var cache = new LyricsCacheManager();
            using var display = new LyricsDisplayManager(cache);
            display.LyricUpdated += Handler<LyricUpdateEventArgs>("OnLyricUpdated");
            seeks.SeekRequested += Handler<SeekManager.SeekRequestEventArgs>("OnSeekRequested");
            seeks.SeekExecuted += Handler<SeekManager.SeekExecutionEventArgs>("OnSeekExecuted");
            Set("_lyricsCacheManager", cache);
            Set("_lyricsDisplayManager", display);
            Set("_seekManager", seeks);
            Set("_audioEngine", engine);
            Set("_positionCoordinator", new PositionCoordinator());
            Set("_cachedDuration", 60d);
            TtsHelper.NarratorFallbackSpeaker = (text, _) => { speech.Add(text); return true; };
            var ctx = new LoadedLyricsContext(song.Id, new LyricInfo(), new LyricLanguageProfile(song.Id, [], []), [], Lines(), "");
            var label = Get<Label>("lyricsLabel");
            var slider = Get<AccessibleTrackBar>("progressTrackBar");
            void Tick(double time) => Call("UpdateLyricsAt", time, false, false);
            void Seek(double goal) => Call("RequestSeekAndResetLyrics", goal, false);
            void Settled() => Wait(() => Get<double?>("_lyricSeekTarget") == null, "pending seek did not settle");
            Call("ApplyLoadedLyricsContext", ctx, true);
            Check(label.Text == "" && speech.Count == 0, "silent before first line");
            Tick(1); Tick(1.07); Tick(1.08);
            Check(speech.SequenceEqual(new[] { "intro", "go，go，same，stamp" }), "short, repeated, and simultaneous phrases read once in order");
            speech.Clear();
            hasFocus = false;
            Tick(2.02); Tick(4);
            Check(label.Text == "first" && speech.Count == 0 && globalSpeech.Count == 0,
                "ordinary lyrics advance visually but never notify a background reader");
            hasFocus = true;
            Tick(4.01);
            Check(speech.Count == 0, "no backlog when keyboard focus returns");
            Tick(7);
            Check(speech.SequenceEqual(new[] { "second" }), "resume with only the next line");
            speech.Clear();
            Seek(4.5); Seek(14); Seek(38.2);
            Check(label.Text == "after" && speech.Count == 0, "rapid seek previews destination before native decoder finishes");
            Call("UpdateTimer_Tick", form, EventArgs.Empty);
            Check(label.Text == "after", "a stale timer sample cannot flash the old lyric");
            Call("ApplyLoadedLyricsContext", ctx, true);
            Check(label.Text == "after" && speech.Count == 0, "loading during a seek uses the pending destination");
            Settled();
            Check(Math.Abs(engine.GetPosition() - 38.2) < .001 && speech.SequenceEqual(new[] { "after" }), "time jump into the middle speaks only the final line");
            Call("UpdateTimer_Tick", form, EventArgs.Empty);
            Check(speech.Count == 1, "timer cannot repeat the committed frame");
            speech.Clear();
            Call("ScheduleSeek", -5d, false);
            Check(label.Text == "after", "short left movement in same line");
            Call("ScheduleSeek", -1d, true);
            Check(label.Text == "verse", "held left arrow preview");
            Settled();
            Check(speech.Count == 0, "keyboard scrubbing does not queue intermediate speech");
            Call("FinishDirectionalSeek");
            Settled();
            Check(speech.SequenceEqual(new[] { "verse" }) && Math.Abs(engine.GetPosition() - 32.2) < .001, "key release commits held target");
            speech.Clear();
            Seek(0);
            Check(label.Text == "", "rewinding to intro clears immediately");
            Settled();
            Check(speech.Count == 0, "silent intro is not a line");

            int y = (int)slider.GetThumbCenter().Y;
            void Mouse(int message, int x) => SendMessage(slider.Handle, message, message == 0x202 ? 0 : 1, (y << 16) | (x & 65535));
            Mouse(0x201, slider.Width / 4);
            Mouse(0x200, 3 * slider.Width / 4);
            Check(Get<bool>("_isUserDragging") && label.Text == "ending", "mouse preview updates immediately");
            int x = slider.Width / 2 + 7;
            Mouse(0x200, x);
            double target = slider.VisualPosition;
            Check(label.Text == "verse" && speech.Count == 0, "mouse preview skips intermediate speech");
            Settled();
            Check(label.Text == "verse" && speech.Count == 0, "in-drag decoder completions remain previews");
            Mouse(0x202, x);
            Settled();
            Check(Math.Abs(engine.GetPosition() - target) < .001 && speech.SequenceEqual(new[] { "verse" }), "fractional mouse release matches decoder and reads once");
            speech.Clear();
            Mouse(0x201, slider.Width / 4);
            Mouse(0x200, slider.Width / 3);
            Call("CancelProgressGestureForTrackChange");
            Call("ResetTrackLyrics");
            seeks.CancelPendingSeeks();
            Mouse(0x202, slider.Width / 3);
            Check(label.Text == "暂无歌词" && !cache.HasLyrics && speech.Count == 0, "track switch invalidates drag and lyric");
            Call("ApplyLoadedLyricsContext", new LoadedLyricsContext("old", new LyricInfo(), ctx.LanguageProfile, [], ctx.LyricsData, ""), true);
            Check(!cache.HasLyrics, "late results for a different song rejected");
            TestDesktopLyrics(engine);
            Set("_audioEngine", null);
            Set("_seekManager", null);
        }
        finally { pin.Free(); }
    }
}