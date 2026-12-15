using System.Reflection;
using System.Text;
using YTPlayer.Core;
using YTPlayer.Core.Download;
using YTPlayer.Forms.Download;
using YTPlayer.Models;
using YTPlayer.Models.Download;

internal static partial class Program
{
    private static void DownloadTests()
    {
        Console.WriteLine("Download names, collisions and controls");
        Manager.Reset();
        var song = new SongInfo { Id = "123456", Name = "海边的风", Artist = "林夏", Album = "夏日来信", PublishTime = "2025-06-01" };
        Check(DownloadFileHelper.FormatName(song, null) == "海边的风 - 林夏", "default single");
        Check(DownloadFileHelper.FormatName(song, null, 3) == "03. 海边的风 - 林夏", "default numbered track");
        var parts = DownloadNamePart.Defaults();
        parts.Reverse();
        foreach (var p in parts) p.Enabled = true;
        Check(DownloadFileHelper.FormatName(song, parts, 3) == "123456 - 2025 - 夏日来信 - 林夏 - 海边的风 - 03", "all fields in specified order");
        string downloadPath = ConfigManager.GetFullDownloadPath(Manager.Load().DownloadDirectory);
        Check(downloadPath == Path.Combine(Root, "Downloads") && !Directory.Exists(downloadPath), "loading settings leaves Downloads uncreated");
        DownloadFileHelper.BuildLyricFilePath(downloadPath, song);
        Check(Directory.Exists(downloadPath), "first lyric download creates the configured destination");
        string audio = DownloadFileHelper.BuildFilePath(Root, song, QualityLevel.Master, parts: parts);
        string lrc = DownloadFileHelper.BuildLyricFilePath(Root, song, parts);
        Check(Path.ChangeExtension(audio, ".lrc") == lrc, "audio and lyrics agree");
        var longSong = new SongInfo { Name = string.Concat(Enumerable.Repeat("🌠星", 200)), Artist = "A/B" };
        string longPath = DownloadFileHelper.BuildFilePath(Root, longSong, QualityLevel.High);
        Check(Path.ChangeExtension(longPath, ".lrc") == DownloadFileHelper.BuildLyricFilePath(Root, longSong) &&
            longPath.Length < 240 && new UTF8Encoding(false, true).GetByteCount(longPath) > 0, "long Unicode filenames are paired and well formed");
        var titleOnly = new[] { new DownloadNamePart { Key = "title", Enabled = true } };
        Check(DownloadFileHelper.FormatName(new SongInfo { Name = "NUL.mp3" }, titleOnly) == "_NUL.mp3", "Windows reserved component");
        Check(DownloadFileHelper.FormatName(new SongInfo { Name = "a:b/?" }, titleOnly) == "a_b__", "unsafe characters cannot become paths");
        Check(DownloadFileHelper.CreateSafeDirName("..") == "_", "relative traversal is never a batch directory");
        Check(DownloadFileHelper.FormatName(song, new[] { new DownloadNamePart { Key = "nonsense" } }) == "海边的风 - 林夏", "invalid rules fall back safely");

        longSong.IsTrial = true;
        Check(DownloadFileHelper.FormatName(longSong, titleOnly, maxLength: 32).EndsWith(" (试听版)"), "truncation preserves the preview marker");
        var sameName = new DownloadTask { DestinationPath = audio, Quality = QualityLevel.Standard, Song = song };
        var other = new DownloadTask { DestinationPath = audio, Quality = QualityLevel.Standard, Song = new SongInfo { Id = "124" } };
        Check(sameName.TempFilePath != other.TempFilePath, "same-name tracks never share partial audio");
        other = new DownloadTask { DestinationPath = audio, Quality = QualityLevel.Master, Song = song };
        Check(sameName.TempFilePath != other.TempFilePath, "same-name qualities never share partial audio");
        Check(sameName.TempFilePath == new DownloadTask { DestinationPath = audio, Quality = QualityLevel.Standard, Song = song }.TempFilePath, "a resumed track finds its own partial file");

        File.WriteAllText(audio, "old");
        File.WriteAllText(audio + ".downloading", "new");
        string moved = DownloadFileHelper.RenameTempFile(audio + ".downloading", audio);
        Check(moved.EndsWith(" (1).flac") && File.ReadAllText(moved) == "new" && File.ReadAllText(audio) == "old", "no destructive audio overwrite");
        var executor = new DownloadExecutor();
        try
        {
            VerifyPartialDownload(executor, sameName);
            var lyrics = new DownloadTask { ContentType = DownloadContentType.Lyrics, LyricContent = "[00:00.00]风", Song = song, DestinationPath = lrc };
            File.WriteAllText(lrc, "old");
            Check(executor.ExecuteAsync(lyrics, CancellationToken.None).GetAwaiter().GetResult() && lyrics.DestinationPath.EndsWith(" (1).lrc") &&
                File.ReadAllText(lrc) == "old" && File.ReadAllText(lyrics.DestinationPath).Contains("风"), "lyrics allocated without overwriting previous file");
        }
        finally { executor.Dispose(); }

        using var dialog = new DownloadNameDialog { StartPosition = FormStartPosition.Manual, Location = new(-32000, -32000) };
        var list = (CheckedListBox)dialog.Controls.Find("fileNameParts", true).Single();
        var preview = (TextBox)dialog.Controls.Find("fileNamePreview", true).Single();
        bool Dispatch(Keys key)
        {
            var msg = Message.Create(list.Handle, 0x0100, (IntPtr)(key & Keys.KeyCode), IntPtr.Zero);
            if (key == Keys.Escape) return list.PreProcessMessage(ref msg) && dialog.DialogResult == DialogResult.Cancel;
            return (bool)typeof(DownloadNameDialog).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(dialog, new object[] { msg, key })!;
        }
        Exception? failure = null;
        dialog.Shown += (_, _) =>
        {
            try
            {
                list.Focus();
                Check(list.Items.Count == 6 && list.CheckedIndices.Count == 3, "all choices are available once");
                Check(list.AccessibleDescription == "Ctrl+Alt+上下光标调整顺序。", "only the reorder shortcut is described");
                Check(preview.ReadOnly && preview.Multiline && preview.TabStop && !preview.WordWrap &&
                    preview.AccessibleName == "预览" && preview.AccessibleDescription == "预览", "named, line-readable preview");
                Check(preview.Lines.SequenceEqual(new[] { "月亮代表我的心 - 邓丽君.mp3", "吻别 - 张学友.lrc", "03. 海阔天空 - Beyond.mp3" }),
                    "three bare filenames with a number only on the batch example");
                int changes = 0;
                preview.TextChanged += (_, _) => changes++;
                list.SelectedIndex = 2;
                Check(changes == 0, "browsing fields leaves the preview untouched");
                Check(Dispatch(Keys.Control | Keys.Alt | Keys.Up) && list.SelectedIndex == 1 && list.GetItemChecked(1), "reorder maintains focus and check");
                Check(changes == 1 && preview.Lines[0] == "邓丽君 - 月亮代表我的心.mp3", "reordering updates the preview once");
                list.SetItemChecked(2, false);
                Check(preview.Lines.SequenceEqual(new[] { "邓丽君.mp3", "张学友.lrc", "03. Beyond.mp3" }),
                    "ItemCheck applies to all examples immediately");
                list.SetItemChecked(1, false);
                Check(list.GetItemChecked(1), "at least one non-number field remains");
                list.SetItemChecked(3, true);
                Check(Dispatch(Keys.Control | Keys.Alt | Keys.Down) && list.SelectedIndex == 2, "move down");
                var saved = Manager.Load().DownloadNameParts;
                var ballad = new SongInfo { Name = "吻别", Artist = "张学友", Album = "吻别", Id = "190449", PublishTime = "1993" };
                Check(preview.Lines[1] == DownloadFileHelper.FormatName(ballad, saved) + ".lrc" &&
                    saved.Count == 6 && saved[3].Enabled && !saved[1].Enabled, "preview, persisted preferences and path builder agree");
                list.SetItemChecked(0, false);
                Check(preview.Lines.Length == 3 && preview.Lines[2] == "Beyond - 乐与怒.mp3", "turning off batch numbering keeps the third example");
                Check(dialog.SelectNextControl(list, true, true, true, false) && preview.Focused, "Tab reaches the preview directly");
                list.Focus();
                Check(Dispatch(Keys.Escape), "Esc closes the modal dialog");
            }
            catch (Exception ex) { failure = ex; }
            finally { if (dialog.DialogResult == DialogResult.None) dialog.Close(); }
        };
        dialog.ShowDialog();
        if (failure != null) throw failure;
        using var transfers = new DownloadManagerForm { StartPosition = FormStartPosition.Manual, Location = new(-32000, -32000), ShowInTaskbar = false };
        transfers.Show();
        Application.DoEvents();
        var open = (Button)transfers.Controls.Find("btnOpenDownloadDirectory", true).Single();
        var tabs = (TabControl)transfers.Controls.Find("tabControl", true).Single();
        foreach (TabPage page in tabs.TabPages)
        {
            tabs.SelectedTab = page;
            Check(open.Visible && open.TabStop && open.CanFocus && tabs.Bottom <= open.Parent!.Top, "folder button reachable outside " + page.Text);
        }
        transfers.Close();
    }

    private static void VerifyPartialDownload(DownloadExecutor executor, DownloadTask task)
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (System.Net.IPEndPoint)listener.LocalEndpoint;
        task.DownloadUrl = $"http://127.0.0.1:{endpoint.Port}/file";
        File.WriteAllText(task.TempFilePath, "partial");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(timeout.Token);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            bool sawRange = false;
            while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } line)
                sawRange |= line.Equals("Range: bytes=7-", StringComparison.OrdinalIgnoreCase);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 206 Partial Content\r\nContent-Length: 4\r\nContent-Range: bytes 7-10/11\r\nConnection: close\r\n\r\ndata"), timeout.Token);
            return sawRange;
        });
        bool ok = executor.ExecuteAsync(task, timeout.Token).GetAwaiter().GetResult();
        Check(server.GetAwaiter().GetResult() && ok && task.TotalBytes == 11 && task.DownloadedBytes == 11 &&
            File.ReadAllText(task.DestinationPath) == "partialdata" && File.ReadAllText(Path.Combine(Root, Path.GetFileName(task.DestinationPath).Replace(" (2)", ""))) == "old",
            "HTTP resume selects the right bytes and preserves older copies");
    }
}
