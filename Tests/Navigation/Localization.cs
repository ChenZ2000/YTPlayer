using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YTPlayer.Forms;
using YTPlayer.Forms.Download;
using YTPlayer.Utils;
using Newtonsoft.Json.Linq;
using YTPlayer;
using YTPlayer.Core;
using YTPlayer.Models;

internal static partial class Program
{
    private static bool ContainsChinese(string? text) => text?.Any(c => c is >= '\u3400' and <= '\u9fff') == true;

    private static void CheckLanguageFiles()
    {
        Check(L.Language == "en-US" && L.DefaultLanguage == "en-US" && L.T("Error") == "Error",
            "English remains the source language");
        Check(new ConfigModel().UiLanguage == L.SystemLanguage, "new settings use the original Windows display language");
        foreach (string tag in new[] { "zh-CN", "zh-Hans", "zh-TW", "zh-HK", "zh-MO", "zh-SG" })
            Check(L.MatchDisplayLanguage(CultureInfo.GetCultureInfo(tag)) == "zh-CN", "Chinese UI for " + tag);
        Check(L.MatchDisplayLanguage(CultureInfo.GetCultureInfo("en-GB")) == "en-US" &&
            L.MatchDisplayLanguage(CultureInfo.InvariantCulture) == "en-US", "English variants and invariant fallback");
        var assembly = typeof(MainForm).Assembly;
        var resources = assembly.GetManifestResourceNames();
        Check(resources.Contains("YTPlayer.Icon.png") && resources.Contains("YTPlayer.WeChatQRCode.jpg") &&
            new[] { "en-US", "zh-CN" }.All(tag => new[] { "About.md", "KeyboardShortcuts.md" }
                .All(doc => resources.Contains(L.ResourcePrefix + tag + "." + doc))), "both help sets and images embedded");
        using var reader = new StreamReader(assembly.GetManifestResourceStream(L.ResourcePrefix + "zh-CN.json")!,
            new UTF8Encoding(false, true));
        var chinese = (JObject)JObject.Parse(reader.ReadToEnd())["strings"]!;
        var culture = CultureInfo.CurrentCulture;
        string testRoot = Environment.GetEnvironmentVariable("YTPLAYER_ROOT")!;
        var oldFolder = Directory.CreateDirectory(Path.Combine(testRoot, "languages")).FullName;
        File.WriteAllText(Path.Combine(oldFolder, "fr-FR.json"),
            """{"locale":"fr-FR","name":"exterior","strings":{"Error":"incorrect"}}""");
        File.WriteAllText(Path.Combine(oldFolder, "zh-CN.json"), "{broken");
        Directory.CreateDirectory(Path.Combine(oldFolder, "zh-CN"));
        File.WriteAllText(Path.Combine(oldFolder, "zh-CN", "About.md"), "external override");
        try
        {
            L.Initialize("fr-FR");
            Check(L.Language == "en-US" && L.T("Error") == "Error" && !L.AvailableLanguages().ContainsKey("fr-FR"),
                "loose language packs cannot override or add a locale");
            L.Initialize("xx/../../zh-CN");
            Check(L.Language == "en-US", "invalid configuration falls back to English");
            L.Initialize("ZH-cn");
            Check(L.Language == "zh-CN" && L.T("Error") == "错误" && L.T("Untranslated") == "Untranslated" &&
                L.T("Chinese") == "中文" && L.T("Chinese", "music category") == "华语", "embedded Chinese and English fallback, including context");
            Check(CultureInfo.CurrentCulture.Equals(culture) && CultureInfo.CurrentUICulture.Name == "zh-CN",
                "changing UI language does not change protocol or storage formats");
            var failed = chinese.Properties().Where(pair =>
            {
                string key = pair.Name;
                string? value = (string?)pair.Value;
                return ContainsChinese(key) || string.IsNullOrWhiteSpace(value) || !L.HasMatchingSlots(key, value)
                    || L.T(key) != value || key.Count(c => c == '&') != value.Count(c => c == '&')
                    || key.Count(c => c == '\t') != value.Count(c => c == '\t')
                    || key.Count(c => c == '\r') != value.Count(c => c == '\r');
            }).Select(pair => pair.Name).ToList();
            Check(chinese.Count > 2000 && failed.Count == 0, "English source keys and complete translations: " + string.Join(" | ", failed.Take(8)));
            Console.WriteLine($"Verified {chinese.Count} embedded translations and their English source keys.");
            Check(L.HasMatchingSlots("{0} and {1}", "{1} 和 {0}") && !L.HasMatchingSlots("{0:F1}", "{0}") &&
                !L.HasMatchingSlots("{0}", "{0} {0}") && !L.HasMatchingSlots("{0}", "{0}}"),
                "reordering allowed without losing slots, duplicating arguments or damaging formats");
            Check(DocumentationLoader.ReadMarkdown("About.md").Contains("易听"), "embedded Chinese help ignores old external files");
            string help = DocumentationLoader.ReadMarkdown("KeyboardShortcuts.md");
            int expectedRows = help.Split('\n').Count(line => line.StartsWith("- ") && line.Contains('|'));
            L.Initialize("en-US");
            using var shortcuts = new KeyboardShortcutsDialog();
            using var about = new AboutDialog();
            var shortcutDocument = Descend(shortcuts).OfType<AccessibleDocumentView>().Single().Document!;
            var aboutDocument = Descend(about).OfType<AccessibleDocumentView>().Single().Document!;
            Check(!ContainsChinese(aboutDocument.PlainText + shortcutDocument.PlainText) && aboutDocument.PlainText.Contains(YTPlayer.VersionInfo.Version),
                "About and shortcut help localized, version resolved");
            Check(Regex.Matches(shortcutDocument.BodyHtml, "<tr>").Count - Regex.Matches(shortcutDocument.BodyHtml, "<thead>").Count == expectedRows &&
                shortcutDocument.PlainText.Contains("Desktop lyrics") && shortcutDocument.PlainText.Contains("Ctrl + Alt + Up / Down"),
                "English help covers all Chinese shortcuts and desktop lyrics");
            Check(SemanticDocumentBuilder.Wrap(aboutDocument, ThemeManager.Current, 12).Contains("lang=\"en-US\""), "screen reader document language");
        }
        finally { L.Initialize("en-US"); }
    }

    private static IEnumerable<Control> Descend(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
            foreach (var next in Descend(child))
                yield return next;
    }

    private static void CheckEnglishLabels()
    {
        using var names = new DownloadNameDialog();
        var preview = (TextBoxBase)names.Controls.Find("fileNamePreview", true).Single();
        var fields = (CheckedListBox)names.Controls.Find("fileNameParts", true).Single();
        Check(fields.AccessibleDescription == "Press Ctrl+Alt+Up or Down to reorder." &&
            preview.ReadOnly && preview.Multiline && preview.AccessibleName == "Preview" && preview.AccessibleDescription == "Preview" &&
            preview.Lines.SequenceEqual(new[] { "The Moon Represents My Heart - Teresa Teng.mp3", "The Goodbye Kiss - Jacky Cheung.lrc",
                "03. Boundless Oceans, Vast Skies - Beyond.mp3" }), "English reorder hint and three unlabelled filenames");
        var texts = Descend(form).Concat(Descend(names))
            .SelectMany(c => new[] { c.Text, c.AccessibleName, c.AccessibleDescription })
            .Concat(typeof(MainForm).GetFields(Instance).Select(f => f.GetValue(form))
                .OfType<ToolStripItem>().SelectMany(i => new[] { i.Text, i.AccessibleName, i.AccessibleDescription }))
            .Where(ContainsChinese).Distinct().ToArray();
        Check(texts.Length == 0, "main controls and menu accessibility text translated: " + string.Join(" | ", texts));
    }

    private static void CheckOpenWindowLanguages(List<ToolStripMenuItem> languages)
    {
        using var room = new ListenTogetherDialog { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual };
        using var transfers = new DownloadManagerForm { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual };
        Set("_listenTogetherDialog", room);
        Set("_downloadManagerForm", transfers);
        room.Location = transfers.Location = new Point(-24000, -24000);
        try
        {
            room.Show(form);
            transfers.Show(form);
            var url = Descend(room).OfType<TextBox>().Single(box => !box.ReadOnly);
            url.Text = "invite & Search";
            var tabs = Descend(transfers).OfType<TabControl>().Single();
            tabs.SelectedIndex = 1;
            var uploads = Descend(transfers).OfType<ListView>().Single(list => list.Name == "lvUpload");
            var column = uploads.Columns[3];
            column.Width = 450;
            languages.Single(item => item.Text == "简体中文").PerformClick();
            Check(room.Text == "一起听" && url.AccessibleName == "粘贴一起听完整邀请链接" && url.Text == "invite & Search",
                "open Listen Together dialog rebinds names without changing input");
            Check(transfers.Text == "传输管理" && uploads.AccessibleName == "上传任务列表" && tabs.SelectedIndex == 1 &&
                ReferenceEquals(column, uploads.Columns[3]) && column.Width >= 450 && column.Text == "名称",
                "active transfer tab, column identity and user width preserved");
            languages.Single(item => item.Text == "English").PerformClick();
            Check(room.Text == "Listen Together" && transfers.Text == "Transfer manager" && column.Text == "Name" &&
                url.Text == "invite & Search" && tabs.SelectedIndex == 1, "open dialogs switch back in place");
        }
        finally
        {
            Set("_listenTogetherDialog", null);
            Set("_downloadManagerForm", null);
            room.Close();
            transfers.Close();
            form.Activate();
        }
    }

    private static async Task CheckLiveResultsAsync(List<ToolStripMenuItem> languages)
    {
        void Switch(string locale) => languages.Single(item => (string?)item.Tag == locale).PerformClick();
        var home = Call("BuildHomePageSkeletonViewData")!;
        var items = (List<ListItemInfo>)home.GetType().GetProperty("Items")!.GetValue(home)!;
        Call("DisplayListItems", items, "homepage", "Home");
        Select(2);
        int depth = History.Count;
        var selected = list.Items[2];
        var featured = list.Items.Cast<ListViewItem>().Single(row => ((ListItemInfo)row.Tag!).CategoryId == "highquality_playlists");
        Switch("zh-CN");
        Check(list.AccessibleName == "主页" && featured.SubItems[2].Text == "精品歌单" && featured.Text.Contains("精品歌单"),
            "home labels and MSAA text refreshed");
        Check(list.SelectedIndices.Cast<int>().SequenceEqual([2]) && ReferenceEquals(selected, list.FocusedItem) &&
            list.ContainsFocus && History.Count == depth && Source == "homepage", "switch leaves the existing focused home row in place");
        Switch("en-US");
        Check(list.AccessibleName == "Home" && featured.SubItems[2].Text == "Featured playlists", "home restored");
        var song = Songs()[0];
        song.Name = "Search";
        song.Artist = "Home";
        song.Album = "歌曲";
        var mixed = new List<ListItemInfo>
        {
            new() { Type = ListItemType.Song, Song = song },
            new() { Type = ListItemType.Listener, ListenerName = "Artist" }
        };
        Set("_similarOrigin", ("similar:99", "Home {0} & Search"));
        Call("DisplayListItems", mixed, "similar:99", "More like this");
        Select(1);
        Switch("zh-CN");
        Check(list.AccessibleName == "《Home {0} & Search》的相似推荐", "original similar track name retained");
        Check(list.Items[0].SubItems[2].Text == "歌曲：Search" && list.Items[0].SubItems[3].Text == "Home" &&
            list.Items[1].SubItems[2].Text == "听友：Artist" && song.Name == "Search" && song.Album == "歌曲",
            "literal user metadata matching message IDs is never translated");
        Switch("en-US");
        Check(list.Items[0].SubItems[2].Text == "Song: Search" && list.Items[1].SubItems[2].Text == "Listener: Artist",
            "typed prefixes switch back in place");
        Check(list.AccessibleName == "More like “Home {0} & Search”", "similar title switches back");
        Set("_currentArtist", new ArtistInfo { Id = 4, Name = "Home {0} & Search" });
        Call("DisplaySongs", Songs(), false, false, 1, false, "artist_songs:4:orderhot:offset0", "Songs by Home {0} & Search", true);
        Switch("zh-CN");
        Check(list.AccessibleName == "Home {0} & Search 的歌曲", "artist name preserved in localized title");
        Call("DisplaySongs", Songs(), false, false, 1, false, "artist_songs:4:orderhot:offset0", "Songs by Home {0} & Search", true);
        Check(list.AccessibleName == "Home {0} & Search 的歌曲", "late page cannot overwrite the active language");
        Switch("en-US");
        Set("_currentArtist", null);
        var many = Enumerable.Range(0, 150).Select(i => new SongInfo { Id = (i + 1).ToString(), Name = "Name", Artist = "Search" }).ToList();
        Call("DisplaySongs", many, true, true, 151, false, "search:song:Home:page2", "Search: Home", true);
        Select(98);
        list.Items[98].EnsureVisible();
        var row = list.Items[98];
        int top = list.TopItem!.Index;
        Switch("zh-CN");
        Check(list.AccessibleName!.Contains("搜索") && list.AccessibleName.Contains("Home") && list.Items[98].SubItems[2].Text == "Name" &&
            list.Items[98].SubItems[3].Text == "Search" && ReferenceEquals(row, list.FocusedItem) && list.TopItem!.Index == top,
            "paged search retains row, scroll offset and literal keyword");
        Check(list.Items.Cast<ListViewItem>().Any(item => item.SubItems[1].Text == "下一页"), "pagination labels refreshed");
        Switch("en-US");
        var search = Get<TextBox>("searchTextBox");
        var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.SearchWait = wait;
        handler.SearchRequested = false;
        try
        {
            search.Text = "Home";
            Get<ComboBox>("searchTypeComboBox").SelectedIndex = 0;
            search.Focus();
            Check(DispatchShortcut(search, Keys.Enter), "start delayed search");
            await Until(() => handler.SearchRequested && list.Items.Count > 0 && !HasLoadedResults);
            Switch("zh-CN");
            Check(!HasLoadedResults && list.Items[0].SubItems[2].Text.Contains("正在加载"), "pending placeholder uses the current language");
            wait.SetResult();
            await Until(() => HasLoadedResults && list.Items[0].SubItems[3].Text.Contains("测试歌手"));
            Check(list.AccessibleName!.Contains("搜索") && list.AccessibleName.Contains("Home"), "delayed response uses the new language in the accessible title");
        }
        finally
        {
            wait.TrySetResult();
            handler.SearchWait = null;
            Switch("en-US");
            search.Text = "";
            History.Clear();
        }
    }

    private static void CheckEnglishLyricPrompts(TextBox search)
    {
        var previous = TtsHelper.NarratorFallbackSpeaker;
        var spoken = new List<string>();
        try
        {
            TtsHelper.NarratorFallbackSpeaker = (message, _) => { spoken.Add(message); return true; };
            var status = Get<nint>("_nvdaStatusBarProxyHandle");
            foreach (var (field, label) in new[]
            {
                ("_lyricsOffMenu", "Lyrics off"),
                ("_desktopLyricsMenu", "Desktop lyrics (read anywhere)"),
                ("_inAppLyricsMenu", "In-app lyrics (read only in YTPlayer)")
            })
            {
                spoken.Clear();
                var item = Get<ToolStripMenuItem>(field);
                Check(item.Text == label && DispatchShortcut(search, Keys.F11) && item.Checked &&
                    spoken.SequenceEqual([label]) && AccessibleChildName(status, 1) == label,
                    "English F11 prompt matches the selected menu item and status exactly: " + label);
            }
        }
        finally { TtsHelper.NarratorFallbackSpeaker = previous; }
    }

    private static async Task EnglishInterfaceAsync()
    {
        Check(L.Language == "en-US", "English pack loaded");
        CheckLanguageFiles();
        CheckEnglishLabels();
        Check(L.T("Error") == "Error" && L.F($"More like “{"原名 {0} & original"}”") == "More like “原名 {0} & original”",
            "templates retain literal braces, ampersands and Chinese titles");
        var type = Get<ComboBox>("searchTypeComboBox");
        string[] keys = ["歌曲", "歌单", "专辑", "歌手", "播客"];
        string[] labels = ["Song", "Playlist", "Album", "Artist", "Podcast"];
        for (int i = 0; i < keys.Length; i++)
        {
            type.SelectedIndex = i;
            Check(type.GetItemText(type.SelectedItem) == labels[i] && type.Text == labels[i], "native search combo displays " + labels[i]);
            Check(Equals(Call("GetSelectedSearchType"), keys[i]), "search key remains stable for " + labels[i]);
        }
        Check(Get<ToolStripMenuItem>("similarMenuItem").Text!.Replace("&", "") == "More like this", "English song context menu");
        Check(Get<ToolStripMenuItem>("_lyricOutputMenu").Text == "Lyrics\tF11", "English lyrics submenu and shortcut");
        Check(Get<Button>("searchButton").Text == "Search", "English search button");
        Check(Get<ToolStripMenuItem>("_languageMenu").Text == "Language", "language selector visible in English");
        Set("_configManager", ConfigManager.Instance);
        var config = ConfigManager.Instance.Load();
        config.UiLanguage = "en-US";
        Set("_config", config);
        Call("InitializeLanguageMenu");
        var languages = Get<ToolStripMenuItem>("_languageMenu").DropDownItems.OfType<ToolStripMenuItem>().ToList();
        Check(languages.Any(i => i.Checked && i.Text == "English") && languages.Any(i => i.Text == "简体中文"), "languages discovered in the assembly");
        var quality = Get<ToolStripMenuItem>("highQualityMenuItem");
        quality.PerformClick();
        Check(quality.Checked && config.DefaultQuality == "极高音质" && quality.Text == "Very high" &&
            NeteaseApiClient.GetQualityDisplayName("exhigh") == "Very high", "quality persists unchanged machine key");
        var search = Get<TextBox>("searchTextBox");
        var handle = form.Handle;
        search.Text = "Search & 搜索 {1}";
        search.Focus();
        search.Select(2, 3);
        CheckEnglishLyricPrompts(search);
        var theme = ThemeManager.Current;
        var mode = PersonalFmMode.Default;
        var insertItem = Get<ToolStripMenuItem>("insertPlayMenuItem");
        var previousInsertTarget = insertItem.Tag;
        insertItem.Tag = new AlbumInfo { Id = "42" };
        for (int turn = 0; turn < 2; turn++)
        {
            languages.Single(i => i.Text == "简体中文").PerformClick();
            Check(ConfigManager.Instance.Load().UiLanguage == "zh-CN" && L.Language == "zh-CN" &&
                Get<Button>("searchButton").Text == "搜索" && type.AccessibleName == "搜索类型" && type.Text == "播客",
                "Chinese takes effect immediately and is persisted");
            Check(insertItem.Text == "插播专辑(&I)" && Control.IsMnemonic('I', insertItem.Text),
                "Chinese insertion caption reflects the menu target");
            Check(languages.Single(i => i.Checked).Text == "简体中文" && quality.Checked && quality.Text == "极高音质" &&
                Get<ToolStripMenuItem>("_desktopLyricsMenu").Text == "桌面歌词（全局朗读）" &&
                Get<ToolStripMenuItem>("_inAppLyricsMenu").Text == "应用歌词（前台朗读）" &&
                Get<ToolStripMenuItem>("_lyricsOffMenu").Text == "关闭歌词" &&
                Get<ToolStripMenuItem>("hideSequenceMenuItem").Text == "序号" && Get<ToolStripMenuItem>("hideControlBarMenuItem").Text == "控制栏",
                "existing menu objects are translated in place with their checked state");
            Check(ContainsChinese(theme.Name) && ContainsChinese(mode.Name) && ContainsChinese(DocumentationLoader.ReadMarkdown("KeyboardShortcuts.md")),
                "pre-existing theme and FM mode plus document language");
            Check(form.Handle == handle && search.Focused && search.SelectionStart == 2 && search.SelectionLength == 3 &&
                search.Text == "Search & 搜索 {1}" && type.SelectedIndex == 4, "switch preserves HWND, focus, selection, input and search type");
            languages.Single(i => i.Text == "English").PerformClick();
            Check(ConfigManager.Instance.Load().UiLanguage == "en-US" && L.Language == "en-US" && type.Text == "Podcast" &&
                languages.Single(i => i.Checked).Text == "English" && quality.Text == "Very high" && quality.Checked &&
                !ContainsChinese(theme.Name + mode.Name) && type.AccessibleName == "Search type" &&
                Get<ToolStripMenuItem>("hideSequenceMenuItem").Text == "Row numbers", "restore English in the same session");
            Check(insertItem.Text == "Play album next (&I)" && Control.IsMnemonic('I', insertItem.Text),
                "English insertion caption keeps the access key");
        }
        var song = new SongInfo { Id = "101", AlbumId = "42", Album = "Album" };
        Call("ConfigureSongAlbumMenu", song, insertItem.Tag, false);
        var albumActions = Get<ToolStripMenuItem>("viewSongAlbumMenuItem").DropDownItems;
        Check(albumActions.Count == 2 && albumActions[0].Text == "View album" &&
            albumActions[1].Text == "Play album next (&I)" && Control.IsMnemonic('I', albumActions[1].Text),
            "song album submenu uses the translated album action after switching languages");
        insertItem.Tag = previousInsertTarget;
        Call("ApplyMainWindowLanguage");
        CheckEnglishLyricPrompts(search);
        search.Text = "";
        CheckOpenWindowLanguages(languages);
        await CheckLiveResultsAsync(languages);
        await SearchAndSimilarAsync();
        await SearchNavigationAsync();
    }
}
