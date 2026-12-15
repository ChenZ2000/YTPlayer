using System.Diagnostics;
using System.Text;
using Newtonsoft.Json.Linq;
using YTPlayer.Core;
using YTPlayer.Models;
using YTPlayer.Models.Auth;

internal static partial class Program
{
    private static int _assertions;
    private static string Root => Environment.GetEnvironmentVariable("YTPLAYER_ROOT")!;
    private static ConfigManager Manager => ConfigManager.Instance;

    [STAThread]
    private static int Main(string[] args)
    {
        YTPlayer.L.Initialize("zh-CN");
        if (args is ["--writer", string index])
        {
            try { return RunWriter(int.Parse(index)); }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        string folder = Path.Combine(AppContext.BaseDirectory, "test-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Environment.SetEnvironmentVariable("YTPLAYER_ROOT", folder);
        try
        {
            if (!args.Contains("--downloads-only"))
            {
                LyricModeMigration();
                StorageTests();
                RaceIndependentWriters();
            }
            if (!args.Contains("--storage-only")) DownloadTests();
            Console.WriteLine($"PASS: {_assertions} checks in isolated storage.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        _assertions++;
    }

    private static SongLyricLanguagePreference Choice(string id) =>
        new() { SongId = id, SelectedLanguageKeys = new() { "original" } };

    private static void LyricModeMigration()
    {
        Check(Manager.Load().LyricOutputMode == LyricOutputMode.InApp, "new profiles use in-app lyrics");
        var path = Manager.GetConfigFilePath();
        void Verify(JObject saved, LyricOutputMode expected)
        {
            saved["Volume"] = 0.31;
            saved["FutureSetting"] = "keep";
            saved["DesktopLyricsTopMost"] = false;
            File.WriteAllText(path, saved.ToString());
            var loaded = Manager.Load();
            var raw = JObject.Parse(File.ReadAllText(path));
            Check(loaded.LyricOutputMode == expected && Manager.Load().LyricOutputMode == expected &&
                (string?)raw["LyricOutputMode"] == expected.ToString() &&
                raw["LyricsReadingEnabled"] == null && raw["DesktopLyricsEnabled"] == null,
                "one persisted lyric mode for " + saved);
            Check(loaded.Volume == 0.31 && !loaded.DesktopLyricsTopMost && (string?)raw["FutureSetting"] == "keep",
                "preserve unrelated profile and desktop settings");
        }
        Verify(new(), LyricOutputMode.InApp);
        foreach (bool desktop in new[] { true, false })
        foreach (bool ordinary in new[] { true, false })
            Verify(new() { ["DesktopLyricsEnabled"] = desktop, ["LyricsReadingEnabled"] = ordinary },
                desktop ? LyricOutputMode.Desktop : ordinary ? LyricOutputMode.InApp : LyricOutputMode.Off);
        Verify(new() { ["LyricsReadingEnabled"] = false }, LyricOutputMode.Off);
        Verify(new() { ["LyricOutputMode"] = "Off", ["DesktopLyricsEnabled"] = true }, LyricOutputMode.Off);
        Verify(new() { ["LyricOutputMode"] = "desktop" }, LyricOutputMode.Desktop);
        Verify(new() { ["LyricOutputMode"] = "invalid", ["DesktopLyricsEnabled"] = true }, LyricOutputMode.InApp);
        Verify(new() { ["LyricOutputMode"] = new JArray(1, 2) }, LyricOutputMode.InApp);
        Verify(new() { ["LyricOutputMode"] = 1 }, LyricOutputMode.InApp);
    }

    private static void StorageTests()
    {
        var first = Manager.Load();
        var second = Manager.Load();
        first.Volume = .27;
        first.LastPlayingSongId = "42";
        first.LastPlayingQueue = new() { "41", "42" };
        first.LastPlayingQueueIndex = 1;
        first.SearchHistory.Insert(0, "初夏");
        Manager.Save(first);
        second.SequenceNumberHidden = true;
        second.SearchHistory.Insert(0, "late summer");
        Manager.Save(second);
        first.LyricOutputMode = LyricOutputMode.Desktop;
        Manager.Save(first);
        var merged = Manager.Load();
        Check(merged.SequenceNumberHidden && merged.LyricOutputMode == LyricOutputMode.Desktop && merged.Volume == .27, "unrelated fields survive stale writes");
        Check(merged.SearchHistory.SequenceEqual(new[] { "late summer", "初夏" }), "two writers retain newest-first search history");
        second.LastPlayingQueue = new() { "30" };
        second.LastPlayingSongId = "30";
        second.LastPlayingQueueIndex = 0;
        Manager.Save(second);
        merged = Manager.Load();
        Check(merged.LastPlayingQueue.Count == 1 && merged.LastPlayingQueueIndex == 0 && merged.LastPlayingSongId == "30", "resume fields committed as one unit");
        merged.SearchHistory.Clear();
        Manager.Save(merged);
        first.SearchHistory.Insert(0, "after clear");
        Manager.Save(first);
        Check(Manager.Load().SearchHistory.SequenceEqual(new[] { "after clear" }), "stale writer cannot resurrect cleared history");
        var path = Manager.GetConfigFilePath();
        JObject raw = JObject.Parse(File.ReadAllText(path));
        raw["FutureSetting"] = new JObject { ["value"] = 3 };
        File.WriteAllText(path, raw.ToString());
        second.Volume = .67;
        Manager.Save(second);
        Check((int?)JObject.Parse(File.ReadAllText(path))["FutureSetting"]?["value"] == 3, "retain keys introduced by another version");

        var store = new AccountStateStore();
        store.Save(new AccountState { IsLoggedIn = true, UserId = "11", MusicU = "fixture", DeviceId = "device" });
        var a = store.Load();
        var b = store.Load();
        a.SongLyricLanguagePreferences["1"] = Choice("1");
        b.SongLyricLanguagePreferences["2"] = Choice("2");
        store.Save(a);
        store.Save(b);
        Check(store.Load().SongLyricLanguagePreferences.Count == 2, "per-song choices merge");
        a.SongLyricLanguagePreferences.Remove("1");
        store.Save(a);
        Check(store.Load().SongLyricLanguagePreferences.Keys.SequenceEqual(new[] { "2" }), "restore default on one track preserves other choices");
        store.Clear();
        b.Nickname = "stale";
        store.Save(b);
        Check(!store.Load().IsLoggedIn && store.Load().DeviceId == "device" && store.Load().MusicU == null, "old window cannot restore logged-out session");
        store.Save(new AccountState { IsLoggedIn = true, UserId = "22", MusicU = "other-fixture" });
        b.SongLyricLanguagePreferences["3"] = Choice("3");
        store.Save(b);
        Check(!store.Clear(b) && store.Load().UserId == "22" && store.Load().SongLyricLanguagePreferences.Count == 0, "account switch excludes outdated prefs and logout");

        File.WriteAllText(store.GetFilePath(), "{invalid");
        var recovered = store.Load();
        recovered.DeviceId = "after corruption";
        store.Save(recovered);
        Check(store.Load().DeviceId == recovered.DeviceId &&
            File.ReadAllText(Directory.GetFiles(Root, "account.corrupted.*.json").Single()) == "{invalid", "back up malformed state before recovering");
        var stable = Manager.Load();
        string prior = File.ReadAllText(path);
        using (var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)))
        {
            stable.Volume = .88;
            Manager.Save(stable);
            Check(reader.ReadToEnd() == prior && Manager.Load().Volume == .88, "a reader's snapshot survives a save");
        }

        // Simulate a migration performed by a second installation, always inside this test root.
        string target = Directory.CreateDirectory(Path.Combine(Root, "migrated")).FullName;
        File.Copy(path, Path.Combine(target, "config.json"));
        ApplicationStorage.WriteModePointer(ApplicationStorageMode.CurrentUser, target);
        using (var locked = new FileStream(ApplicationStorage.ModeFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { Manager.Save(first); throw new Exception("ignored a locked storage pointer"); }
            catch (IOException) { Check(true, "no writes to another directory when pointer is locked"); }
        }
        first.ControlBarHidden = true;
        Manager.Save(first);
        Check(Manager.GetConfigFilePath() == Path.Combine(target, "config.json") && Manager.Load().ControlBarHidden, "next operation observes changed storage pointer");
        ApplicationStorage.WriteModePointer(ApplicationStorageMode.Portable, Root);
        Manager.Reset();
    }

    private static void RaceIndependentWriters()
    {
        const int count = 4;
        var processes = Enumerable.Range(0, count).Select(i => Process.Start(new ProcessStartInfo
        {
            FileName = Environment.ProcessPath!, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            ArgumentList = { "--writer", i.ToString() }
        })!).ToList();
        try
        {
            var clock = Stopwatch.StartNew();
            while (Directory.GetFiles(Root, "ready-*").Length < count && clock.Elapsed < TimeSpan.FromSeconds(30))
            {
                if (processes.Any(p => p.HasExited)) throw new InvalidOperationException("writer failed to initialize");
                Thread.Sleep(25);
            }
            Check(Directory.GetFiles(Root, "ready-*").Length == count, "all writers started from the same baseline");
            File.WriteAllText(Path.Combine(Root, "go"), "");
            int observations = 0;
            while (processes.Any(p => !p.HasExited) && clock.Elapsed < TimeSpan.FromSeconds(60))
            {
                // No coordination on this reader: a partially written file would fail JSON parsing.
                using var reader = new StreamReader(new FileStream(Manager.GetConfigFilePath(), FileMode.Open,
                    FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
                _ = JObject.Parse(reader.ReadToEnd());
                observations++;
                Thread.Sleep(1);
            }
            foreach (var writer in processes)
            {
                Check(writer.HasExited, "writer timed out");
                Check(writer.ExitCode == 0, "writer failed: " + writer.StandardError.ReadToEnd());
            }
            Check(observations > 0, "observed concurrent reads");
            var result = Manager.Load();
            Check(result.Volume == .29 && result.LyricsFontSize == 21 && result.SeekMinIntervalMs == 119 &&
                  result.OutputDevice == "fixture19", "all four independent updates committed");
            Check(result.SearchHistory.Count == count && result.SearchHistory.Distinct().Count() == count, "concurrent history remained complete");
            Check(Directory.GetFiles(Root, "*.tmp").Length == 0, "no temporary files left behind");
            Console.WriteLine($"4 processes, 80 saves, {observations} concurrent reads");
        }
        finally
        {
            foreach (var process in processes)
            {
                if (!process.HasExited) { process.Kill(); process.WaitForExit(); }
                process.Dispose();
            }
        }
    }

    private static int RunWriter(int index)
    {
        var config = Manager.Load();
        File.WriteAllText(Path.Combine(Root, "ready-" + index), "");
        if (!SpinWait.SpinUntil(() => File.Exists(Path.Combine(Root, "go")), TimeSpan.FromSeconds(35))) return 2;
        config.SearchHistory.Insert(0, "worker" + index);
        for (int i = 0; i < 20; i++)
        {
            switch (index)
            {
                case 0: config.Volume = (10 + i) / 100d; break;
                case 1: config.LyricsFontSize = i % 2 == 0 ? 20 : 21; break;
                case 2: config.SeekMinIntervalMs = 100 + i; break;
                case 3: config.OutputDevice = "fixture" + i; break;
            }
            Manager.Save(config);
        }
        return 0;
    }
}
