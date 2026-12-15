using System.Runtime.InteropServices;
using YTPlayer.Models;
using YTPlayer.Utils;

internal static partial class Program
{
    private static bool HasLoadedResults => list.Items.Count > 0 && !(bool)Call("IsListViewLoadingPlaceholderItem", list.Items[0])!;

    private sealed partial class FixtureHandler
    {
        internal volatile bool SearchRequested;
        internal TaskCompletionSource? SearchWait;
    }

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint hwnd, uint objectId, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out Accessibility.IAccessible accessible);

    private static string? AccessibleChildName(nint hwnd, int childId)
    {
        var iid = typeof(Accessibility.IAccessible).GUID;
        Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(hwnd, 0xFFFFFFFC, ref iid, out var accessible));
        try { return accessible.get_accName(childId); }
        finally { Marshal.ReleaseComObject(accessible); }
    }

    private static async Task FocusedResultAccessibilityAsync()
    {
        Console.WriteLine("Delayed search, focused row enrichment and Windows accessibility properties");
        var previous = TtsHelper.NarratorFallbackSpeaker;
        var messages = new List<string>();
        var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var search = Get<TextBox>("searchTextBox");
        try
        {
            TtsHelper.NarratorFallbackSpeaker = (text, _) => { messages.Add(text); return true; };
            History.Clear();
            ShowSongs();
            search.Focus();
            void CheckSwitch(string field, string label, Keys key, bool enabled)
            {
                var item = Get<ToolStripMenuItem>(field);
                Check(item.Text == label && item.ShortcutKeys == key && item.Checked == enabled &&
                    item.AccessibilityObject.State.HasFlag(AccessibleStates.Checked) == enabled,
                    $"{key}: fixed positive name and actual checked state in MSAA");
            }
            var parent = Get<ToolStripMenuItem>("_lyricOutputMenu");
            var modes = parent.DropDownItems.OfType<ToolStripMenuItem>().Take(3).ToArray();
            Check(parent.OwnerItem == Get<ToolStripMenuItem>("playControlMenuItem") &&
                parent.Text!.Contains("F11") && Get<ToolStripMenuItem>("_desktopLyricsSettings").OwnerItem == parent &&
                parent.DropDownItems.Count == 5, "single lyrics submenu with settings");
            void CheckMode(int expected)
            {
                Check(modes.Single(x => x.Checked) == modes[expected] &&
                    modes.All(item => item.AccessibilityObject.Role == AccessibleRole.RadioButton &&
                        item.AccessibilityObject.State.HasFlag(AccessibleStates.Checked) == item.Checked),
                    "lyric modes are exclusive, including MSAA state " + expected);
            }
            CheckMode(1);
            Check(DispatchShortcut(search, Keys.F11), "F11 cycles with the search box focused");
            CheckMode(2);
            Check(DispatchShortcut(search, Keys.F11, repeat: true) && modes[2].Checked,
                "holding F11 never enters global lyrics by accident");
            var proxy = Get<nint>("_nvdaStatusBarProxyHandle");
            void CheckLyricPrompt(int count, string expected)
            {
                Check(messages.Count == count && messages.Last() == expected &&
                    Get<ToolStripStatusLabel>("toolStripStatusLabel1").Text == expected &&
                    AccessibleChildName(proxy, 1) == expected,
                    "F11 announces the exact state once and exposes the same status: " + expected);
            }
            CheckLyricPrompt(1, "关闭歌词显示");
            Check(DispatchShortcut(search, Keys.F11), "F11 enters desktop mode");
            CheckMode(0);
            CheckLyricPrompt(2, "桌面歌词显示（全局朗读）");
            Check(DispatchShortcut(search, Keys.F11), "F11 returns to in-app mode");
            CheckMode(1);
            CheckLyricPrompt(3, "应用歌词显示（前台朗读）");
            await Run("ToggleSequenceNumberHiddenAsync");
            CheckSwitch("hideSequenceMenuItem", "序号", Keys.F8, !Get<bool>("_hideSequenceNumbers"));
            await Run("ToggleSequenceNumberHiddenAsync");
            CheckSwitch("hideSequenceMenuItem", "序号", Keys.F8, !Get<bool>("_hideSequenceNumbers"));
            Check(messages.Count == 5 && messages.Distinct().Count() == 5 && AccessibleChildName(proxy, 1) == messages.Last(),
                "each F11/F8 toggle has one report and the pane is current");

            Call("ToggleControlBarHidden");
            CheckSwitch("hideControlBarMenuItem", "控制栏", Keys.F7, Get<Control>("controlPanel").Visible);
            Call("ToggleControlBarHidden");
            CheckSwitch("hideControlBarMenuItem", "控制栏", Keys.F7, Get<Control>("controlPanel").Visible);
            Check(messages.Count == 7, "two F7 state changes give exactly two additional notices");

            handler.SearchWait = wait;
            handler.SearchRequested = false;
            search.Text = "焦点补读测试";
            Get<ComboBox>("searchTypeComboBox").SelectedIndex = 0;
            search.Focus();
            Check(DispatchShortcut(search, Keys.Enter), "search box Enter starts real search");
            await Until(() => handler.SearchRequested && list.Items.Count > 0);
            Check(!HasLoadedResults && search.Focused && list.FocusedItem?.Index == 0, "search box retains keyboard focus while loading");
            messages.Clear();
            wait.SetResult();
            await Until(() => HasLoadedResults && list.Items[0].SubItems[3].Text.Contains("测试歌手"));
            Check(list.ContainsFocus && list.FocusedItem?.Index == 0, "no refocus needed after search");
            string initial = AccessibleChildName(list.Handle, 1) ?? "";
            Check(initial.Contains("测试专辑") && initial.Contains("测试歌手") && list.Items[0].Text.Contains("测试专辑"),
                "manual and initial focus speech include artist and album immediately: " + initial);
            await Task.Delay(260);
            Check(messages.All(s => !s.Contains("测试歌曲")), "do not duplicate the initial focus when all fields arrived before focus");

            wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            handler.SearchWait = wait;
            handler.SearchRequested = false;
            search.Focus();
            search.Text = "占位项更新";
            Check(DispatchShortcut(search, Keys.Enter), "second search starts");
            await Until(() => handler.SearchRequested && list.Items.Count > 0 && !HasLoadedResults);
            list.Focus();
            await Task.Delay(80);
            using var probe = new ListEvents();
            messages.Clear();
            wait.SetResult();
            await Until(() => HasLoadedResults && list.Items[0].SubItems[3].Text.Contains("测试歌手"));
            await Task.Delay(310);
            Check(probe.Focus.SequenceEqual([0]) && !messages.Any(s => s.Contains("测试歌曲")) &&
                AccessibleChildName(list.Handle, 1)?.Contains("测试专辑") == true,
                "focused placeholder refreshes with one native event " + string.Join(",", probe.Focus));
            handler.SearchWait = null;

            var basic = Songs();
            basic[0].Artist = basic[0].Album = string.Empty;
            Call("DisplaySongs", basic, false, false, 1, false, "playlist:123", "测试页", true);
            Select(0);
            var first = list.FocusedItem!;
            await Task.Delay(90);
            probe.Events.Clear();
            messages.Clear();
            basic[0].Artist = "晚到的歌手";
            Call("PatchSongs", basic, 1, true);
            basic[0].Album = "晚到的专辑";
            Call("PatchSongs", basic, 1, true, false, false, false, -1, false);
            Check(AccessibleChildName(list.Handle, 1)?.Contains("晚到的专辑") == true, "manual query reflects enrichment immediately");
            await Task.Delay(250);
            Check(probe.Focus.SequenceEqual([0]) && messages.Count == 0 &&
                AccessibleChildName(list.Handle, 1)?.Contains("晚到的歌手, 晚到的专辑") == true &&
                list.FocusedItem == first, "merge bursts and keep the same focused row");

            probe.Events.Clear();
            messages.Clear();
            Call("PatchSongItemsInPlace", new Dictionary<int, SongInfo> { [0] = basic[0] });
            basic[1].Artist = "不在焦点";
            Call("PatchSongs", basic, 1, true);
            await Task.Delay(245);
            Check(!probe.Focus.Any() && messages.Count == 0, "unchanged updates and nonfocused details are silent");
            basic[0].Album = "过期的专辑";
            Call("PatchSongItemsInPlace", new Dictionary<int, SongInfo> { [0] = basic[0] });
            Select(1);
            Select(0);
            await Task.Delay(45);
            probe.Events.Clear();
            await Task.Delay(200);
            Check(!probe.Focus.Any() && !messages.Any(s => s.Contains("过期的专辑")), "leaving and returning does not revive an old notification");
            basic[0].Artist = "已换视图";
            Call("PatchSongs", basic, 1, true);
            ShowSongs("album:122");
            await Task.Delay(45);
            probe.Events.Clear();
            await Task.Delay(200);
            Check(!probe.Focus.Any() && !messages.Any(s => s.Contains("已换视图")), "recycled index in another view cannot speak stale data");
            messages.Clear();
            basic[0].Artist = "切走焦点";
            Call("PatchSongs", basic, 1, true);
            search.Focus();
            await Task.Delay(245);
            Check(!probe.Focus.Any() && !messages.Any(s => s.Contains("切走焦点")) && search.Focused, "background enrichment never takes focus");

            var artists = new List<ArtistInfo> { new() { Id = 1234, Name = "歌手甲" } };
            Context("search:artist:甲:page1");
            Call("PatchArtists", artists, 1, false, false, false, 0, true, false);
            Select(0);
            messages.Clear();
            Call("UpdateArtistStatsInView", 1234L, 80, 7);
            Call("UpdateArtistIntroInView", 1234L, "歌手介绍");
            await Task.Delay(280);
            Check(messages.Count == 1 && messages[0].Contains("歌手甲") && messages[0].Contains("歌手介绍") &&
                messages[0].Contains("80"), "artist statistics and intro also merge into one complete announcement");
        }
        finally
        {
            wait.TrySetResult();
            handler.SearchWait = null;
            TtsHelper.NarratorFallbackSpeaker = previous;
            History.Clear();
            ShowSongs();
        }
    }
}
