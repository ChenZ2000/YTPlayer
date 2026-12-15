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
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint hwnd, int index);

    private static void TestDesktopLyrics(BassAudioEngine engine)
    {
        var config = ConfigManager.Instance.Load();
        using var client = new NeteaseApiClient(config);
        Set("_config", config);
        Set("_configManager", ConfigManager.Instance);
        Set("_apiClient", client);
        Check(config.LyricOutputMode == LyricOutputMode.InApp && config.DesktopLyricsTopMost &&
            Get<Label>("lyricsLabel").Visible, "default is a visible in-app lyric and no global speech");
        Get<ToolStripMenuItem>("_desktopLyricsMenu").PerformClick();
        var panel = Get<DesktopLyricsForm>("_desktopLyrics");
        Check(panel != null && panel.Visible && panel.Pinned && !panel.ShowInTaskbar, "overlay opens pinned without a taskbar button");
        var ex = GetWindowLongPtrW(panel!.Handle, -20).ToInt64();
        Check((ex & 0x08000088) == 0x08000088 && !panel.CanSelect, "passive window style");
        Check(GetForegroundWindow() != panel.Handle && !panel.ContainsFocus && panel.Controls.Count == 0, "no activation or focusable children");
        Check(SendMessage(panel.Handle, 0x21, 0, 0) == 3, "mouse activation is rejected");
        panel.Location = new Point(-24000, -24000);
        Check(!Get<ToolStripMenuItem>("_desktopLyricsTranslation").Enabled, "no translation toggle without a track");
        Check(Get<ToolStripMenuItem>("_desktopLyricsMenu").Checked && !Get<Label>("lyricsLabel").Visible &&
            config.LyricOutputMode == LyricOutputMode.Desktop, "desktop replaces the in-app lyric");
        form.WindowState = FormWindowState.Minimized;
        Application.DoEvents();
        Check(panel.Visible && panel.WindowState == FormWindowState.Normal && panel.Owner == null, "panel survives player minimization");
        TestSpeechRoutingWhileMinimized(panel, config);
        panel = Get<DesktopLyricsForm>("_desktopLyrics");
        panel.Location = new Point(-24000, -24000);
        form.WindowState = FormWindowState.Normal;
        var lyric = new LyricInfo { Lyric = "[00:01.00]枕着月色，听穿过树林的风", TLyric = "[00:01.00]As moonlight falls, the wind moves through the trees" };
        var profile = LyricLanguagePipeline.BuildProfile("fixture", lyric);
        var context = new LoadedLyricsContext("fixture", lyric, profile, ["orig"],
            LyricLanguagePipeline.BuildLyricsData("fixture", profile, ["orig"]), "");
        engine.SetPosition(22);
        Call("ApplyLoadedLyricsContext", context, true);
        var original = Get<ToolStripMenuItem>("_desktopLyricsOriginal");
        var translated = Get<ToolStripMenuItem>("_desktopLyricsTranslation");
        Check(original.Enabled && original.Checked && translated.Enabled && !translated.Checked, "menu reflects per-song preferences");
        translated.PerformClick();
        Check(translated.Checked && original.Checked && context.ExportLyricContent.Contains("As moonlight"), "translation toggles update LRC and menu together");
        string PanelLine(string field) => (string)typeof(DesktopLyricsForm).GetField(field, Instance)!.GetValue(panel)!;
        Check(PanelLine("_primary").StartsWith("枕着月色") && PanelLine("_secondary").Contains("As moonlight"),
            "desktop bilingual display follows the language selection");
        CapturePanel(panel, "desktop-bilingual");
        Call("InitializeLanguageMenu");
        var languages = Get<ToolStripMenuItem>("_languageMenu").DropDownItems.OfType<ToolStripMenuItem>().ToList();
        double position = engine.GetPosition();
        int frames = globalSpeech.Count;
        string currentLyric = PanelLine("_primary");
        var originalHandle = panel.Handle;
        languages.Single(item => item.Text == "English").PerformClick();
        Check(panel.Handle == originalHandle && panel.Text == "YTPlayer desktop lyrics" &&
            panel.AccessibleName == panel.Text && original.Text == "Original" && original.Checked && translated.Checked,
            "active overlay and its menu switch language in place");
        Check(ReferenceEquals(engine, Get<BassAudioEngine>("_audioEngine")) && Math.Abs(engine.GetPosition() - position) < 0.001 &&
            PanelLine("_primary") == currentLyric && Get<Label>("lyricsLabel").Text == "" && !Get<Label>("lyricsLabel").Visible &&
            globalSpeech.Count == frames && !panel.ContainsFocus, "no seek, lyric replay, loss of lyric languages or overlay focus on UI language change");
        languages.Single(item => item.Text == "简体中文").PerformClick();
        Check(globalSpeech.Count == frames && panel.Handle == originalHandle && panel.Text == "易听桌面歌词" &&
            original.Text == "原文" && config.UiLanguage == "zh-CN", "return to Chinese without interrupting playback");
        var state = (PlaybackStateMachine)typeof(BassAudioEngine).GetField("_stateMachine", Instance)!.GetValue(engine)!;
        state.TransitionTo(PlaybackState.Loading);
        try
        {
            engine.Resume();
            Wait(() => engine.GetPosition() > position + 0.04, "silent playback did not start");
            Call("CycleLyricOutputMode");
            var lyricBar = Get<Label>("lyricsLabel");
            Check(panel.IsDisposed && config.LyricOutputMode == LyricOutputMode.InApp && lyricBar.Visible &&
                lyricBar.Text.Contains(" | As moonlight") && lyricBar.AccessibleName!.Contains("月色"),
                "desktop to in-app renders the current selection without a seek");
            Call("LayoutPlayerControls");
            int withBar = Get<Control>("controlPanel").Height;
            Call("CycleLyricOutputMode");
            Check(!lyricBar.Visible && lyricBar.Text == "" && lyricBar.AccessibleName == "" &&
                Get<Control>("controlPanel").Height < withBar && config.LyricOutputMode == LyricOutputMode.Off,
                "off hides and collapses the lyric row and its accessible name");
            Call("UpdateLyricsAt", engine.GetPosition(), false, false);
            Call("CycleLyricOutputMode");
            panel = Get<DesktopLyricsForm>("_desktopLyrics");
            panel.Location = new Point(-24000, -24000);
            originalHandle = panel.Handle;
            Check(!lyricBar.Visible && config.LyricOutputMode == LyricOutputMode.Desktop && panel.Visible,
                "off to global reopens one overlay");
            languages.Single(item => item.Text == "English").PerformClick();
            languages.Single(item => item.Text == "简体中文").PerformClick();
            double after = engine.GetPosition();
            Wait(() => engine.GetPosition() > after + 0.04, "playback stopped during live switches");
            Call("UpdateLyricsAt", engine.GetPosition(), false, false);
            Check(engine.GetPlaybackState() == PlaybackState.Playing && after > position &&
                panel.Handle == originalHandle && globalSpeech.Count == frames && !panel.ContainsFocus,
                "live playback, same desktop and one lyric across F11 and language changes");
        }
        finally
        {
            engine.Pause();
        }
        original.PerformClick();
        Check(!original.Checked && translated.Checked && PanelLine("_primary").StartsWith("As moonlight"), "translation-only");
        translated.PerformClick();
        Check(translated.Checked && context.SelectedLanguageKeys.SequenceEqual(new[] { "trans" }), "cannot hide the final language");
        Get<ToolStripMenuItem>("_desktopLyricsPin").PerformClick();
        Check(!panel.Pinned && !config.DesktopLyricsTopMost && (GetWindowLongPtrW(panel.Handle, -20).ToInt64() & 8) == 0, "pin state independent of visibility");
        CapturePanel(panel, "desktop-single");
        int x = panel.Width - (int)Math.Round(70 * panel.DeviceDpi / 96d), y = (int)Math.Round(23 * panel.DeviceDpi / 96d);
        void Click() { SendMessage(panel.Handle, 0x201, 1, (y << 16) | x); SendMessage(panel.Handle, 0x202, 0, (y << 16) | x); }
        Click();
        Check(panel.Pinned && !panel.ContainsFocus && GetForegroundWindow() != panel.Handle && (GetWindowLongPtrW(panel.Handle, -20).ToInt64() & 8) != 0, "mouse pin command preserves foreground");
        panel.Place(new Point(99999, -99999), 200);
        Check(Screen.FromControl(panel).WorkingArea.Contains(panel.Bounds), "invalid saved coordinates are recovered");
        panel.Location = new Point(-24000, -24000);
        ThemeManager.HighContrastOverride = true;
        try { CapturePanel(panel, "desktop-contrast"); }
        finally { ThemeManager.HighContrastOverride = null; }
        Call("SaveDesktopPlacement", new Point(80, 120), 635);
        var saved = ConfigManager.Instance.Load();
        Check(saved.LyricOutputMode == LyricOutputMode.Desktop && saved.DesktopLyricsBoundsWidth == 635 && saved.DesktopLyricsBoundsY == 120,
            "overlay placement and visibility persisted");
        x = panel.Width - (int)Math.Round(34 * panel.DeviceDpi / 96d);
        Click();
        Check(panel.IsDisposed && config.LyricOutputMode == LyricOutputMode.Off &&
            ConfigManager.Instance.Load().LyricOutputMode == LyricOutputMode.Off &&
            Get<ToolStripMenuItem>("_lyricsOffMenu").Checked, "mouse close switches off both lyric surfaces");
        Get<ToolStripMenuItem>("_desktopLyricsMenu").PerformClick();
        panel = Get<DesktopLyricsForm>("_desktopLyrics");
        Check(panel.Visible && panel.Pinned && panel.Location == new Point(80, 120), "overlay reopens at saved position");
        Get<ToolStripMenuItem>("_inAppLyricsMenu").PerformClick();
        Check(panel.IsDisposed && Get<Label>("lyricsLabel").Visible && config.LyricOutputMode == LyricOutputMode.InApp,
            "direct menu command restores in-app lyrics");
    }

    private static void TestSpeechRoutingWhileMinimized(DesktopLyricsForm panel, ConfigModel config)
    {
        void Tick(double time) => Call("UpdateLyricsAt", time, false, false);
        void Choose(string name)
        {
            Get<ToolStripMenuItem>(name).PerformClick();
            speech.Clear(); // the single mode announcement
        }
        var context = new LoadedLyricsContext("fixture", new LyricInfo(),
            new LyricLanguageProfile("fixture", [], []), [], Lines(), "");
        Call("ApplyLoadedLyricsContext", context, false);
        globalSpeech.Clear();
        speech.Clear();
        Tick(1);
        Check(globalSpeech.SequenceEqual(new[] { "intro" }) && speech.Count == 0, "desktop alone speaks while minimized");
        Choose("_desktopLyricsMenu");
        Tick(1); Tick(2.02);
        Check(globalSpeech.SequenceEqual(new[] { "intro", "go，go，same，stamp，early" }) && speech.Count == 0 &&
            ReferenceEquals(panel, Get<DesktopLyricsForm>("_desktopLyrics")), "reselect does not recreate or repeat");
        Choose("_inAppLyricsMenu");
        Tick(4);
        Check(panel.IsDisposed && config.LyricOutputMode == LyricOutputMode.InApp &&
            globalSpeech.Count == 2 && speech.Count == 0 && Get<Label>("lyricsLabel").Text == "first",
            "in-app minimized: visual cursor advances without notifying a reader");
        Choose("_lyricsOffMenu");
        Tick(7);
        Check(Get<Label>("lyricsLabel").Text == "" && !Get<Label>("lyricsLabel").Visible &&
            speech.Count == 0 && globalSpeech.Count == 2, "off is silent with no visible or queryable row");
        Choose("_desktopLyricsMenu");
        Tick(7); Tick(12);
        Check(globalSpeech.Count == 3 && globalSpeech.Last() == "third" && speech.Count == 0,
            "back to desktop reads the next line once, skipping the disabled interval");
        Choose("_inAppLyricsMenu");
        Tick(23);
        Check(speech.Count == 0 && globalSpeech.Count == 3, "ordinary mode cannot leak through the fallback");
        Choose("_desktopLyricsMenu");
        Tick(33.1);
        Check(globalSpeech.Count == 4 && globalSpeech.Last() == "after", "global output resumes after the switch");
        int uia = 0;
        Check(TtsHelper.SpeakLyric("sample", _ => { uia++; return true; }, _ => false) && uia == 1,
            "missing controller leaves one UIA notification for ZDSR");
        Check(TtsHelper.SpeakLyric("sample", _ => { uia++; return true; }, _ => true) && uia == 1,
            "successful controller suppresses UIA even when UIA would report success");
    }

    private static void CapturePanel(DesktopLyricsForm panel, string name)
    {
        using var bitmap = new Bitmap(panel.Width, panel.Height);
        panel.DrawToBitmap(bitmap, panel.ClientRectangle);
        Check(bitmap.GetPixel(5, panel.Height / 2) != bitmap.GetPixel(panel.Width / 2, panel.Height / 2) ||
            bitmap.GetPixel(23, 24) != bitmap.GetPixel(panel.Width - 5, panel.Height / 2) || ThemeManager.IsHighContrast, "rendered overlay content");
        bitmap.Save(Path.Combine(AppContext.BaseDirectory, name + ".png"));
    }
}
