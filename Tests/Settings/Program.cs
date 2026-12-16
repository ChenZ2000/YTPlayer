using System.Diagnostics;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;
using YTPlayer.Core;
using YTPlayer.Models;
using YTPlayer.Models.Auth;
using YTPlayer.Utils;

internal static partial class Program
{
    private static int _assertions;
    private static string Root => Environment.GetEnvironmentVariable("YTPLAYER_ROOT")!;
    private static ConfigManager Manager => ConfigManager.Instance;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--first-language", string display, string expected])
            return CheckFirstLanguage(display, expected);

        YTPlayer.L.Initialize("zh-CN");
        if (args is ["--writer", string index])
        {
            try { return RunWriter(int.Parse(index)); }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        string folder = Path.Combine(AppContext.BaseDirectory, "test-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Environment.SetEnvironmentVariable("YTPLAYER_ROOT", folder);
        ProfilePaths.CurrentUserDirectory = () => Path.Combine(Root, "test-user", "Documents", "YTPlayer");
        try
        {
            if (!args.Contains("--downloads-only"))
            {
                FirstLanguageTests();
                LyricModeMigration();
                StorageTests();
                UserProfileTests();
                PortableLayoutTests();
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

    private static void FirstLanguageTests()
    {
        // Each process must see its UI culture before the shared catalog loads.
        foreach (var (display, expected) in new[] {
            ("zh-CN", "zh-CN"), ("zh-TW", "zh-CN"), ("en-GB", "en-US"), ("ja-JP", "en-US") })
        {
            using var child = Process.Start(new ProcessStartInfo
            {
                FileName = Environment.ProcessPath!, UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "--first-language", display, expected }
            })!;
            Check(child.WaitForExit(20000) && child.ExitCode == 0, "first launch and stored preference for " + display);
        }
    }

    private static int CheckFirstLanguage(string display, string expected)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(display);
        string manual = expected == "en-US" ? "zh-CN" : "en-US";
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(manual);
        string profile = Directory.CreateDirectory(Path.Combine(Root, display)).FullName;
        Environment.SetEnvironmentVariable("YTPLAYER_ROOT", profile);
        string path = Path.Combine(profile, "config.json");
        JObject Read() => JObject.Parse(File.ReadAllText(path));
        try
        {
            var first = Manager.Load();
            YTPlayer.L.Initialize(first.UiLanguage);
            Check(first.UiLanguage == expected && (string?)Read()["UiLanguage"] == expected &&
                YTPlayer.L.Language == expected && CultureInfo.CurrentCulture.Name == manual,
                "use Windows display language, independently of regional format");
            first.UiLanguage = manual;
            first.Volume = 0.31;
            Manager.Save(first);
            YTPlayer.L.Initialize(manual);
            Check(Manager.Load().UiLanguage == manual && (string?)Read()["UiLanguage"] == manual,
                "keep an explicit choice across loads");
            foreach (var missing in new JToken?[] { null, JValue.CreateNull(), new JValue("  "), new JArray(1) })
            {
                var old = Read();
                if (missing == null) old.Remove("UiLanguage");
                else old["UiLanguage"] = missing;
                old["future"] = 7;
                File.WriteAllText(path, old.ToString());
                var migrated = Manager.Load();
                Check(migrated.UiLanguage == expected && (string?)Read()["UiLanguage"] == expected &&
                    migrated.Volume == 0.31 && (int?)Read()["future"] == 7,
                    "repair language without resetting the profile, even after a language switch");
            }
            Console.WriteLine($"PASS {display} -> {expected}, manual {manual}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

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
            File.ReadAllText(Directory.GetFiles(Path.Combine(Root, "libs"), "account.corrupted.*.json").Single()) == "{invalid", "back up malformed state before recovering");
        var stable = Manager.Load();
        string prior = File.ReadAllText(path);
        using (var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)))
        {
            stable.Volume = .88;
            Manager.Save(stable);
            Check(reader.ReadToEnd() == prior && Manager.Load().Volume == .88, "a reader's snapshot survives a save");
        }

        // Simulate a migration performed by a second installation, always inside this test root.
        string target = Directory.CreateDirectory(ProfilePaths.CurrentUserDirectory()).FullName;
        File.Copy(path, Path.Combine(target, "config.json"));
        ApplicationStorage.WriteModePointer(ApplicationStorageMode.CurrentUser);
        string pointer = Path.Combine(Root, "libs", "YTPlayer.storage.json");
        string oldPointer = Path.Combine(Root, "YTPlayer.storage.json");
        Check(File.Exists(pointer) && !File.Exists(oldPointer), "current-user pointer lives under libs");
        File.Move(pointer, oldPointer);
        ApplicationStorage.RefreshMode();
        Check(ApplicationStorage.CurrentDataDirectory == target && File.Exists(pointer) && !File.Exists(oldPointer),
            "old storage pointer survives a portable upgrade");
        using (var locked = new FileStream(ApplicationStorage.ModeFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { Manager.Save(first); throw new Exception("ignored a locked storage pointer"); }
            catch (IOException) { Check(true, "no writes to another directory when pointer is locked"); }
        }
        first.ControlBarHidden = true;
        Manager.Save(first);
        Check(Manager.GetConfigFilePath() == Path.Combine(target, "config.json") && Manager.Load().ControlBarHidden, "next operation observes changed storage pointer");
        ApplicationStorage.WriteModePointer(ApplicationStorageMode.Portable);
        Check(!File.Exists(pointer) && !File.Exists(oldPointer), "portable mode has no leftover pointer");
        Manager.Reset();
        Check(Manager.GetConfigFilePath() == Path.Combine(Root, "config.json") &&
            store.GetFilePath() == Path.Combine(Root, "account.json"), "portable account and preferences stay at the root");
    }

    private static void PortableLayoutTests()
    {
        string root = Directory.CreateDirectory(Path.Combine(Root, "portable")).FullName;
        string libs = Directory.CreateDirectory(Path.Combine(root, "libs")).FullName;
        string native = Directory.CreateDirectory(Path.Combine(root, "runtimes", "win-x64", "native")).FullName;
        File.WriteAllText(Path.Combine(root, "YTPlayer.exe"), "launcher");
        File.WriteAllText(Path.Combine(libs, "YTPlayer.App.exe"), "player");
        File.WriteAllText(Path.Combine(root, "YTPlayer.exe.config"), "default");
        File.WriteAllText(Path.Combine(libs, "YTPlayer.exe.config"), "default");
        File.WriteAllText(Path.Combine(libs, "YTPlayer.Updater.exe.config"), "default");
        File.WriteAllText(Path.Combine(libs, "YTPlayer.pdb"), "symbols");
        File.WriteAllText(Path.Combine(libs, "WebView2Loader.dll"), "native");
        string[] personal = { "config.json", "account.json", "YTPlayer.Updater.exe.config", "YTPlayer.pdb",
            Path.Combine("runtimes", "win-x64", "native", "WebView2Loader.dll"), "custom.txt" };
        foreach (string file in personal) File.WriteAllText(Path.Combine(root, file), "preserve");

        YTPlayer.Utils.PortableUpgrade.RetireOldOutputs(root);
        YTPlayer.Utils.PortableUpgrade.RetireOldOutputs(root);
        Check(!File.Exists(Path.Combine(root, "YTPlayer.exe.config")) &&
            File.ReadAllText(Path.Combine(libs, "YTPlayer.exe.config")) == "default", "only retire a duplicate launcher configuration");
        Check(personal.All(file => File.ReadAllText(Path.Combine(root, file)) == "preserve"),
            "upgrades keep profiles, custom settings, unknown binaries and personal files");
        File.Delete(Path.Combine(native, "WebView2Loader.dll"));
        YTPlayer.Utils.PortableUpgrade.RetireOldOutputs(root);
        Check(!Directory.Exists(Path.Combine(root, "runtimes")), "old runtime folders are retired only when empty");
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
