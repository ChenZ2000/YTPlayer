using System.Diagnostics;
using System.Runtime.InteropServices;
using Newtonsoft.Json;
using YTPlayer.Models;
using YTPlayer.Utils;

internal static partial class Program
{
    private delegate void WinEventProc(nint hook, uint id, nint hwnd, int objectId, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);

    private sealed class ListEvents : IDisposable
    {
        private readonly nint _hwnd = list.Handle;
        private readonly WinEventProc _callback;
        private readonly nint _hook;
        internal readonly List<(uint Id, int Index)> Events = new();
        internal IEnumerable<int> Focus => Events.Where(e => e.Id == 0x8005).Select(e => e.Index);

        public ListEvents()
        {
            _callback = (_, id, window, obj, child, _, _) =>
            {
                if (window == _hwnd && obj == -4 && child > 0 && id is 0x8005 or 0x800C)
                    Events.Add((id, child - 1));
            };
            _hook = SetWinEventHook(0x8005, 0x800C, 0, _callback, (uint)Environment.ProcessId, 0, 0);
            Check(_hook != 0, "WinEvent hook for this test process");
        }

        public void Dispose()
        {
            UnhookWinEvent(_hook);
            GC.KeepAlive(_callback);
        }
    }

    private static async Task LongPlaylistFocusAsync(ListEvents probe)
    {
        const int target = 835;
        var pending = new List<int> { 0, 200, 800 };
        Select(220);
        var choose = (Task<int>)Call("TakeNextPlaylistBatchAsync", pending, true, CancellationToken.None)!;
        await Task.Delay(80);
        Select(target);
        Check(await choose == 800 && pending.SequenceEqual([0, 200]), "latest focus wins after throttling");
        using var cts = new CancellationTokenSource();
        var cancelled = (Task<int>)Call("TakeNextPlaylistBatchAsync", pending, true, cts.Token)!;
        cts.Cancel();
        try { await cancelled; } catch (OperationCanceledException) { }
        Check(cancelled.IsCanceled && pending.Count == 2, "leaving a view cancels the wait without taking a batch");

        var songs = Enumerable.Range(0, 1050).Select(i => new SongInfo { Id = (i + 5000).ToString(),
            Name = "Song" + i, Artist = "Artist" + i, Album = "Album" + i, Duration = 184 }).ToList();
        songs[target] = new SongInfo { Id = "101", Name = "测试歌曲" };
        var playlist = new PlaylistInfo { Id = "789", Name = "批次测试", TrackCount = songs.Count, Songs = songs };
        string source = "playlist:" + playlist.Id;
        Call("DisplaySongs", songs, false, false, 1, false, source, playlist.Name, true);
        Select(target);
        var row = list.FocusedItem;
        await Task.Delay(160);
        probe.Events.Clear();
        handler.PlaylistTrackIdsFixture = JsonConvert.SerializeObject(new { code = 200,
            playlist = new { trackIds = songs.Select(s => new { id = s.Id }) } });
        try
        {
            await Run("EnrichCurrentPlaylistSongsAsync", playlist, songs, source, playlist.Name);
            await Task.Delay(650);
            string? name = AccessibleChildName(list.Handle, target + 1);
            Console.WriteLine($"Long playlist: detail requests={handler.FixtureDetailRequests}, focus={string.Join(',', probe.Focus)}, name={name}");
            Check(handler.FixtureDetailRequests == 1 && name?.Contains("测试歌曲, 测试歌手, 测试专辑, 03:00") == true,
                "a title with an ID still requests details without re-fetching the full playlist");
            Check(ReferenceEquals(row, list.FocusedItem) && probe.Focus.SequenceEqual([target]),
                "actual asynchronous playlist loading updates the focused native row exactly once");
        }
        finally { handler.PlaylistTrackIdsFixture = null; }
    }

    private static async Task BufferedAndMixedResultsAsync(ListEvents probe, List<string> spoken)
    {
        Set("_isNvdaRunningCached", true);
        Set("_lastNvdaCheckAt", DateTime.UtcNow.AddMinutes(1));
        var songs = Songs();
        Call("DisplaySongs", songs, false, false, 1, false, "playlist:222", "列表边界", true);
        Select(2);
        await Task.Delay(160);
        // The next key repeats at a boundary. Its pending delta cannot change focus.
        Set("_lastNvdaListViewNavigationUtc", DateTime.UtcNow);
        SendMessage(list.Handle, 0x100, (nint)Keys.Down, 1);
        probe.Events.Clear();
        spoken.Clear();
        songs[2].Artist = "最后一首的歌手";
        Call("PatchSongItemsInPlace", new Dictionary<int, SongInfo> { [2] = songs[2] });
        await Task.Delay(200);
        SendMessage(list.Handle, 0x101, (nint)Keys.Down, 1);
        await Task.Delay(120);
        Check(probe.Focus.SequenceEqual([2]) && list.FocusedItem?.Index == 2 && spoken.Count == 0,
            "holding Down at the end of the list does not discard a completed row: " + string.Join(',', probe.Focus));

        // If a queued step can move the focus, never reread the old row before key-up.
        Set("_lastNvdaListViewNavigationUtc", DateTime.UtcNow);
        SendMessage(list.Handle, 0x100, (nint)Keys.Up, 1);
        probe.Events.Clear();
        songs[2].Album = "不再朗读";
        Call("PatchSongItemsInPlace", new Dictionary<int, SongInfo> { [2] = songs[2] });
        await Task.Delay(220);
        Check(!probe.Focus.Any() && !spoken.Any(s => s.Contains("不再朗读")), "pending steps suppress old song details");
        SendMessage(list.Handle, 0x101, (nint)Keys.Up, 1);
        await Task.Delay(210);
        Check(list.FocusedItem?.Index == 1 && !probe.Focus.Contains(2) && list.FocusedItem.Text.Contains("测试歌手"),
            "key-up applies the queued move with full details");

        Set("_isNvdaRunningCached", false);
        await Task.Delay(640);
        var accessible = list.AccessibilityObject.GetChild(1);
        probe.Events.Clear();
        songs[1].Album = "后补的小列表专辑";
        Call("PatchSongs", songs, 1, true);
        await Task.Delay(690);
        Check(probe.Focus.SequenceEqual([1]) && accessible?.Name?.Contains("后补的小列表专辑") == true &&
            AccessibleChildName(list.Handle, 2)?.Contains("后补的小列表专辑") == true,
            "delayed accessibility refresh keeps the complete name and does not refire focus");

        probe.Events.Clear();
        songs[1].Album = "已过期";
        Call("PatchSongs", songs, 1, true);
        songs[1] = new SongInfo { Id = "300", Name = "不同歌曲", Artist = "其他人", Album = "新专辑", Duration = 185 };
        Call("PatchSongs", songs, 1, true);
        await Task.Delay(230);
        Check(!probe.Focus.Any() && !spoken.Any(s => s.Contains("已过期")), "replacement at the same index cancels a stale patch");

        var mixed = Enumerable.Range(0, 240).Select(i => new ListItemInfo { Type = ListItemType.Song,
            Song = new SongInfo { Id = (2000 + i).ToString(), Name = "Title" + i, Artist = "Artist" + i,
                Album = "Album" + i, Duration = 70 } }).ToList();
        mixed[1] = new ListItemInfo { Type = ListItemType.Playlist, Playlist = new PlaylistInfo { Id = "123", Name = "歌单" } };
        Call("DisplayListItems", mixed, "similar:123", "相似推荐");
        Check(AccessibleChildName(list.Handle, 235)?.Contains("Title234, Artist234, Album234") == true,
            "songs in a mixed list expose the full name before the first focus");
        Select(234);
        await Task.Delay(165);
        probe.Events.Clear();
        spoken.Clear();
        mixed[234] = new ListItemInfo { Type = ListItemType.Song,
            Song = new SongInfo { Id = "2234", Name = "Title234", Artist = "补齐歌手", Album = "补齐专辑", Duration = 70 } };
        Call("PatchListItems", mixed, false, false, false, -1, true);
        await Task.Delay(240);
        Check(probe.Focus.SequenceEqual([234]) && spoken.Count == 0 &&
            AccessibleChildName(list.Handle, 235)?.Contains("补齐歌手, 补齐专辑") == true, "mixed songs use the same focus refresh");
    }

    private static async Task RapidFocusAsync()
    {
        const int count = 2400, start = 1610;
        var original = TtsHelper.NarratorFallbackSpeaker;
        var spoken = new List<string>();
        using var probe = new ListEvents();
        var events = probe.Events;
        nint hwnd = list.Handle;
        static void Down(Keys key) => SendMessage(list.Handle, 0x100, (nint)key, 1);
        static void Up(Keys key) => SendMessage(list.Handle, 0x101, (nint)key, 1);
        try
        {
            TtsHelper.NarratorFallbackSpeaker = (text, _) => { spoken.Add(text); return true; };
            foreach (bool nvda in new[] { true, false })
            {
                Set("_isNvdaRunningCached", nvda);
                Set("_lastNvdaCheckAt", DateTime.UtcNow.AddMinutes(1));
                var songs = Enumerable.Range(0, count).Select(i => new SongInfo { Id = (i + 100).ToString(),
                    Name = "Song" + i, Artist = "Artist" + i, Album = "Album" + i, Duration = 184 }).ToList();
                var sw = Stopwatch.StartNew();
                Call("DisplaySongs", songs, false, false, 1, false, "playlist:789", "大歌单", true);
                double renderMs = sw.Elapsed.TotalMilliseconds;
                Select(start);
                await Task.Delay(170);
                Console.WriteLine("Before navigation " + list.Items[start+40].Text + ", native offscreen name " + AccessibleChildName(hwnd, start+41));
                var timings = new List<double>();
                int incomplete = 0;
                for (int i = 0; i < 150; i++)
                {
                    var key = i < 110 ? Keys.Down : Keys.Up;
                    sw.Restart();
                    Down(key);
                    timings.Add(sw.Elapsed.TotalMilliseconds);
                    int at = list.FocusedItem!.Index;
                    if (!list.FocusedItem.Text.Contains("Album" + at)) incomplete++;
                    sw.Restart();
                    Up(key);
                    timings.Add(sw.Elapsed.TotalMilliseconds);
                }
                timings.Sort();
                Console.WriteLine($"NVDA={nvda}: {count} rows rendered in {renderMs:F1} ms; key P95={timings[(int)(timings.Count * .95)]:F3} ms, max={timings.Last():F3} ms; incomplete at KeyDown={incomplete}");
                int expected = start + 70;
                Check(list.FocusedItem!.Index == expected && list.SelectedIndices.Count == 1, "final row after rapid arrows");
                await Task.Delay(270);
                int partialDuringHold = 0;
                for (int i = 0; i < 48; i++)
                {
                    // Multiple delivered moves while Windows is auto-repeating a held key.
                    Set("_lastNvdaListViewNavigationUtc", DateTime.MinValue);
                    Down(Keys.Down);
                    var row = list.FocusedItem!;
                    if (!row.Text.Contains("Album" + row.Index)) partialDuringHold++;
                }
                int last = list.FocusedItem!.Index;
                string? beforeRelease = AccessibleChildName(hwnd, last + 1);
                Up(Keys.Down);
                Console.WriteLine($"Held Down: partial={partialDuringHold} final={last} native before key-up={beforeRelease}");
                expected += 48;
                Check(last == expected, "held key reaches target");
                await Task.Delay(190);
                events.Clear();
                spoken.Clear();
                var focused = list.FocusedItem;
                var child = list.AccessibilityObject.GetChild(expected);
                songs[expected].Artist = "新歌手";
                Call("PatchSongItemsInPlace", new Dictionary<int, SongInfo> { [expected] = songs[expected] });
                songs[expected].Album = "新专辑";
                Call("PatchSongItemsInPlace", new Dictionary<int, SongInfo> { [expected] = songs[expected] });
                string? updated = AccessibleChildName(hwnd, expected + 1);
                await Task.Delay(670);
                Console.WriteLine($"Patch: {updated}; focus={events.Count(e => e.Id == 0x8005)} names={events.Count(e => e.Id == 0x800C)} speech={spoken.Count}");
                Check(ReferenceEquals(list.FocusedItem, focused) && updated?.Contains("新歌手, 新专辑") == true, "focused details queryable immediately");
                Check(child?.Name?.Contains("新歌手, 新专辑") == true, "WinForms accessibility name is current: " + child?.Name);
                Check(incomplete == 0 && partialDuringHold == 0 && beforeRelease?.Contains("Album" + last) == true,
                    "full name is available before key-up even when burst updates are suppressed");
                Check(probe.Focus.SequenceEqual([expected]) && spoken.Count == 0,
                    "two batches produce a single native focus event and no competing notification");

                events.Clear();
                songs[9].Album = "远处更新";
                sw.Restart();
                Call("PatchSongs", songs, 1, true);
                Console.WriteLine($"Refresh: {count} rows, one changed in {sw.Elapsed.TotalMilliseconds:F2} ms");
                await Task.Delay(180);
                Check(!probe.Focus.Any() && ReferenceEquals(list.FocusedItem, focused) &&
                    AccessibleChildName(hwnd, 10)?.Contains("远处更新") == true,
                    "an offscreen patch updates its accessible name without replaying the focused song");
                const int distant = count - 12;
                await Run("ToggleSequenceNumberHiddenAsync");
                Check(AccessibleChildName(hwnd, distant + 1)?.StartsWith("Song" + distant + ", Artist" + distant, StringComparison.Ordinal) == true,
                    "an offscreen row immediately reflects hidden numbering");
                await Run("ToggleSequenceNumberHiddenAsync");
                Check(AccessibleChildName(hwnd, distant + 1)?.StartsWith((distant + 1) + ", Song" + distant, StringComparison.Ordinal) == true,
                    "an offscreen row immediately reflects restored numbering");
            }
            await LongPlaylistFocusAsync(probe);
            await BufferedAndMixedResultsAsync(probe, spoken);
        }
        finally
        {
            TtsHelper.NarratorFallbackSpeaker = original;
            Set("_lastNvdaCheckAt", DateTime.MinValue);
            ShowSongs();
        }
    }
}
