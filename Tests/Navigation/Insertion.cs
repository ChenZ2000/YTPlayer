using Newtonsoft.Json;
using YTPlayer.Core;
using YTPlayer.Core.Playback;
using YTPlayer.Models;
using YTPlayer.Models.Auth;
using YTPlayer.Utils;

internal static partial class Program
{
    private static async Task CollectionInsertionAsync()
    {
        Console.WriteLine("Insertion menus, home shortcuts, album and podcast paging, stale loads");
        var originalQueue = Get<PlaybackQueueManager>("_playbackQueue");
        var originalUser = Get<AccountState?>("_accountState");
        var originalUserId = Get<long>("_loggedInUserId");
        var originalLikes = Get<PlaylistInfo?>("_userLikedPlaylist");
        var originalSpeaker = TtsHelper.NarratorFallbackSpeaker;
        var messages = new List<string>();
        var queue = new PlaybackQueueManager();
        var context = Get<ContextMenuStrip>("songContextMenu");
        var item = Get<ToolStripMenuItem>("insertPlayMenuItem");
        var owner = Get<ToolStripMenuItem>("viewSongAlbumMenuItem");
        const Keys insert = Keys.Control | Keys.I;
        var radio = new PodcastRadioInfo { Id = 8, Name = "测试播客", ProgramCount = 3 };
        var album = new AlbumInfo { Id = "42", Name = "测试专辑", Songs = Songs().Take(1).ToList(), TrackCount = 3 };
        var episode = new PodcastEpisodeInfo
        {
            ProgramId = 888, RadioId = 8, Name = "单期节目",
            Song = new SongInfo { Id = "312", Name = "单期节目", Duration = 120, IsPodcastEpisode = true,
                PodcastProgramId = 888, PodcastRadioId = 8 }
        };
        static ListItemInfo Category(string id) => new() { Type = ListItemType.Category, CategoryId = id, CategoryName = id };
        static object Track(int id) => new { id, name = "Track " + id, ar = new[] { new { id = 11, name = "Artist" } },
            al = new { id = 42, name = "Album" }, dt = 120000 };
        static object Episode(int id) => new { id = id + 1000, name = "Episode " + id, radio = new { id = 8, name = "Radio" },
            mainSong = Track(id) };
        static string Json(object response) => JsonConvert.SerializeObject(response);
        int albumReads = 0, podcastReads = 0, detailReads = 0, likedReads = 0;
        string[] Ids() => queue.InjectionChain.Select(t => t.Id).ToArray();
        bool HasSource(string id, string source) => queue.TryGetInjectionSource(id, out var actual) && actual == source;
        void Row(object tag, string source)
        {
            context.Close();
            Context(source);
            Call("DisableVirtualSongList");
            list.Items.Clear();
            list.Items.Add(new ListViewItem("菜单测试") { Tag = tag });
            Select(0);
        }
        void Menu(string? caption, bool click = false)
        {
            context.Show(list, new System.Drawing.Point(8, 8));
            if (caption == null)
                Check(!item.Available && item.Tag == null, "a folder has no leftover insertion command");
            else
            {
                Check(item.Available && item.Enabled && item.Text == caption + "(&I)" &&
                    item.AccessibilityObject.Name?.Contains(caption) == true && item.ShowShortcutKeys &&
                    item.ShortcutKeyDisplayString == "Ctrl+I", "accessible name and shortcut for " + caption);
                Check(context.Items.Cast<ToolStripItem>().Count(s => s.Available && Control.IsMnemonic('I', s.Text)) == 1,
                    "only the insertion command uses I in " + caption);
                if (click) item.PerformClick();
            }
            context.Close();
            list.Focus();
        }
        void Clear() => queue.SetPendingInjection(null!, "");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Set("_accountState", new AccountState { IsLoggedIn = true, UserId = "42" });
            Set("_loggedInUserId", 42L);
            Set("_userLikedPlaylist", null);
            Set("_playbackQueue", queue);
            TtsHelper.NarratorFallbackSpeaker = (text, _) => { messages.Add(text); return true; };
            var original = new SongInfo { Id = "501", Name = "Original" };
            var next = new SongInfo { Id = "502", Name = "Next" };
            queue.ManualSelect(original, new[] { original, next }, "base");
            handler.InsertionResponse = (path, _) =>
            {
                string? reply = null;
                if (path.EndsWith("/user/playlist"))
                {
                    Interlocked.Increment(ref likedReads);
                    reply = Json(new { code = 200, playlist = new[] { new { id = 790, name = "测试喜欢的音乐", userId = 42, trackCount = 3 } } });
                }
                else if (path.EndsWith("/v3/playlist/detail"))
                    reply = Json(new { code = 200, playlist = new { trackIds = new[] { 75, 22, 90 }.Select(id => new { id }) } });
                else if (path.EndsWith("/song/like/get"))
                    reply = Json(new { code = 200, ids = new[] { 22, 75, 90 } });
                else if (path.EndsWith("/album/42"))
                {
                    Interlocked.Increment(ref albumReads);
                    reply = Json(new { code = 200, songs = new[] { Track(109), Track(101), Track(105) } });
                }
                else if (path.EndsWith("/dj/program/byradio"))
                {
                    int read = Interlocked.Increment(ref podcastReads);
                    reply = read % 2 == 1
                        ? Json(new { code = 200, hasMore = true, programs = new[] { Episode(304), Episode(302) } })
                        : Json(new { code = 200, hasMore = false, count = 3, programs = new[] { Episode(301) } });
                }
                else if (path.EndsWith("/dj/program/detail"))
                {
                    Interlocked.Increment(ref detailReads);
                    reply = Json(new { code = 200, program = Episode(314) });
                }
                return Task.FromResult(reply);
            };
            Row(Category("user_liked_songs"), "homepage");
            Menu("插播歌单");
            Check(likedReads == 0, "opening the home menu does not load the playlist");
            Check(DispatchShortcut(list, insert), "Liked songs accepts Ctrl+I before home metadata arrives");
            await Until(() => Ids().Length == 3);
            Check(Ids().SequenceEqual(new[] { "75", "22", "90" }) && likedReads == 1 &&
                HasSource("75", "user_liked_songs") && Source == "homepage",
                "home uses the current account's liked IDs without navigating or treating a user ID as a playlist ID");
            Clear();
            var liked = new PlaylistInfo { Id = "790", CreatorId = 42, Name = "喜欢的音乐", Songs = Songs(), TrackCount = 3 };
            Set("_userLikedPlaylist", liked);
            Menu("插播歌单", true);
            await Until(() => Ids().Length == 3);
            Check(Ids().SequenceEqual(liked.Songs.Select(s => s.Id)) && likedReads == 1 && HasSource("101", "user_liked_songs"),
                "home menu reuses the account's complete playlist and keeps its home source");
            Clear();
            Row(new ListItemInfo { Type = ListItemType.Playlist, Playlist = liked }, "user_playlists");
            Menu("插播歌单", true);
            Check(Ids().Length == 3 && HasSource("102", "playlist:790"), "saved playlist row supports insertion");
            Clear();
            Row(new ListItemInfo { Type = ListItemType.Album, Album = album }, "user_albums");
            Menu("插播专辑", true);
            await Until(() => Ids().Length == 3);
            Check(Ids().SequenceEqual(new[] { "109", "101", "105" }) && albumReads == 1 && HasSource("105", "album:42"),
                "partial album uses all server tracks in release order");
            Check(messages.LastOrDefault() == "已插播专辑《测试专辑》，共 3 首。", "album insertion status has its type and count");
            foreach (string id in new[] { "109", "101", "105" })
                Check(queue.MoveNext(PlayMode.Sequential, false, "").Song?.Id == id, "play each album track once");
            Check(queue.MoveNext(PlayMode.Sequential, false, "").Song == next, "return to original successor after album");
            album.Songs = Songs();
            Row(album, "recent_albums");
            Check(DispatchShortcut(list, insert) && Ids().Length == 3 && albumReads == 1, "Ctrl+I reuses a complete album");
            Clear();
            await CheckSongAlbumMenuAsync();

            Row(radio, "user_podcasts");
            Menu("插播播客");
            Check(podcastReads == 0, "opening a podcast menu is local");
            Check(DispatchShortcut(list, insert), "podcast accepts Ctrl+I");
            await Until(() => Ids().Length == 3);
            Check(podcastReads == 2 && Ids().SequenceEqual(new[] { "304", "302", "301" }) &&
                queue.InjectionChain.All(s => s.IsPodcastEpisode && s.PodcastProgramId == 1000 + int.Parse(s.Id)) &&
                HasSource("301", "podcast:8:offset0"), "podcast follows hasMore even without a count, preserving audio IDs and order");
            Check(queue.QueueSource == "base" && queue.QueueIndex == 1, "podcast leaves base cursor and source intact");
            Clear();
            Row(new ListItemInfo { Type = ListItemType.Podcast, Podcast = radio }, "recent_podcasts");
            Menu("插播播客", true);
            await Until(() => Ids().Length == 3);
            Check(podcastReads == 4, "mixed results use the same paged podcast loader");
            Clear();
            Row(new ListItemInfo { Type = ListItemType.PodcastEpisode, PodcastEpisode = episode }, "podcast:8:offset0");
            Menu("插播节目", true);
            Check(!owner.Available && owner.DropDownItems.Count == 0, "episodes have no stale album submenu");
            Check(Ids().SequenceEqual(new[] { "312" }) && detailReads == 0 && podcastReads == 4,
                "the episode menu queues only the chosen program using its audio track");
            Clear();
            Row(episode.Song, "recent_play");
            Menu("插播节目");
            Check(DispatchShortcut(list, insert) && queue.PendingInjection == episode.Song, "episode represented as a song stays an episode");
            Clear();
            Row(new PodcastEpisodeInfo { ProgramId = 1314, Name = "无音轨预览", RadioId = 8 }, "search");
            Check(DispatchShortcut(list, insert), "program without preview may fetch its detail");
            await Until(() => Ids().Length == 1);
            Check(queue.PendingInjection?.Id == "314" && queue.PendingInjection.PodcastProgramId == 1314 &&
                detailReads == 1, "fetch episode audio, never play the program ID");
            Clear();

            var normalResponse = handler.InsertionResponse;
            handler.InsertionResponse = async (path, token) => path.EndsWith("/dj/program/byradio")
                ? Json(new { code = 200, hasMore = false,
                    programs = new object[] { Episode(312), new { id = 1314, name = "简略节目", radioId = 8 }, Episode(315) } })
                : await normalResponse(path, token);
            Row(radio, "user_podcasts");
            Menu("插播播客", true);
            await Until(() => Ids().Length == 3);
            Check(Ids().SequenceEqual(new[] { "312", "314", "315" }) && detailReads == 2 &&
                HasSource("314", "podcast:8:offset0"), "a missing audio ID is resolved in place within a podcast");
            Clear();
            handler.InsertionResponse = normalResponse;
            Row(Category("daily_recommend_songs"), "daily_recommend");
            Menu("插播歌曲");
            Row(Category("personalized_newsongs"), "personalized");
            Menu("插播歌曲", true);
            await Until(() => Ids().Length > 0);
            Check(Ids()[0] == "101", "direct recommendation entry queues songs");
            Clear();
            foreach (var id in new[] { "recent_play", "new_songs_chinese", "artist_top_12", "artist_songs_12", "user_cloud" })
            {
                Row(Category(id), "homepage");
                Menu("插播歌曲");
            }
            foreach (var id in new[] { "user_playlists", "user_albums", "user_podcasts", "daily_recommend", "personal_fm", "artist_albums_12" })
            {
                Row(Category(id), "homepage");
                Menu(null);
                Check(!DispatchShortcut(list, insert) && Ids().Length == 0, "folder or continuous feed cannot reuse a previous action: " + id);
            }

            // A delayed first page may not expose a partial batch. Subsequent user
            // selections still come after the complete batch, even across navigation.
            int pages = 0;
            handler.InsertionResponse = async (path, token) =>
            {
                if (!path.EndsWith("/dj/program/byradio")) return null;
                if (Interlocked.Increment(ref pages) == 1)
                    return Json(new { code = 200, hasMore = true, programs = new[] { Episode(301) } });
                await gate.Task.WaitAsync(token);
                return Json(new { code = 200, hasMore = false, programs = new[] { Episode(302) } });
            };
            Row(radio, "user_podcasts");
            Menu("插播播客", true);
            await Until(() => pages == 2);
            Row(album, "user_albums");
            Check(DispatchShortcut(list, insert) && Ids().Length == 0, "a pending collection and later inserts wait together");
            gate.SetResult();
            await Until(() => Ids().Length == 5);
            Check(Ids().SequenceEqual(new[] { "301", "302", "101", "102", "103" }),
                "slow podcast completes before the next album, despite a different active view");
            Clear();

            var switchEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var switchGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            handler.InsertionResponse = async (path, token) =>
            {
                if (!path.EndsWith("/album/42")) return null;
                switchEntered.TrySetResult();
                await switchGate.Task.WaitAsync(token);
                return Json(new { code = 200, songs = new[] { Track(402) } });
            };
            int beforeSwitch = messages.Count;
            Task changingAccount = Run("QueueInsertionAsync", new AlbumInfo { Id = "42" }, Source);
            await switchEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Set("_loggedInUserId", 43L);
            switchGate.TrySetResult();
            await changingAccount;
            Check(Ids().Length == 0 && messages.Count == beforeSwitch, "an old account's album response is silent and discarded");
            Set("_loggedInUserId", 42L);

            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            handler.InsertionResponse = async (path, token) =>
            {
                if (!path.EndsWith("/dj/program/byradio")) return null;
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                return null;
            };
            int beforeCancel = messages.Count;
            Task old = Run("QueueInsertionAsync", radio, Source);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Task pending = Run("QueueInsertionAsync", album, Source);
            Call("CancelPendingInsertions");
            await Task.WhenAll(old, pending).WaitAsync(TimeSpan.FromSeconds(3));
            Check(Ids().Length == 0 && messages.Count == beforeCancel, "new context cancels both active and waiting work silently");
            handler.InsertionResponse = (path, token) => Task.FromResult<string?>(
                path.EndsWith("/dj/program/byradio") ? Json(new { code = 200, hasMore = true, programs = new[] { Episode(301) } }) : null);
            await Run("QueueInsertionAsync", radio, Source);
            Check(Ids().Length == 0 && messages.Last().Contains("未能完整加载"),
                "repeating incomplete pages stop without silently inserting a partial list");
            await Run("QueueInsertionAsync", album, Source);
            Check(Ids().Length == 3 && queue.QueueIndex == 1, "a failed load cannot obstruct the next insert");
            await Run("QueueInsertionAsync", album, Source);
            Check(Ids().Length == 3 && messages.Last() == "已在插播列表中。", "repeated album does not duplicate tracks");
            Clear();
        }
        finally
        {
            gate.TrySetResult();
            context.Close();
            Call("CancelPendingInsertions");
            handler.InsertionResponse = null;
            Set("_accountState", originalUser);
            Set("_loggedInUserId", originalUserId);
            Set("_userLikedPlaylist", originalLikes);
            Set("_playbackQueue", originalQueue);
            TtsHelper.NarratorFallbackSpeaker = originalSpeaker;
        }

        async Task CheckSongAlbumMenuAsync()
        {
            ToolStripMenuItem ExpandSongAlbum()
            {
                context.Show(list, new System.Drawing.Point(8, 8));
                Check(item.Available && item.Text == "插播歌曲(&I)" && item.Tag is SongInfo,
                    "the parent menu still queues the individual song");
                owner.ShowDropDown();
                var actions = owner.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.Available).ToArray();
                Check(owner.DropDown.Visible && actions.Length >= 2 && actions[0].Text == "查看专辑" &&
                    actions[1].Text == "插播专辑(&I)", "the song's album submenu offers album insertion after View album");
                var insertAlbum = actions[1];
                Check(insertAlbum.Enabled && insertAlbum.AccessibilityObject.Name?.Contains("插播专辑") == true &&
                    actions.Count(i => Control.IsMnemonic('I', i.Text)) == 1 && insertAlbum.ShortcutKeys == Keys.None &&
                    string.IsNullOrEmpty(insertAlbum.ShortcutKeyDisplayString), "unique, accessible album action without claiming the song shortcut");
                return insertAlbum;
            }

            int readsBefore = albumReads, songLookups = 0;
            var cursorBefore = queue.QueueIndex;
            var baseResponse = handler.InsertionResponse!;
            handler.InsertionResponse = async (path, token) =>
            {
                if (!path.EndsWith("/v3/song/detail")) return await baseResponse(path, token);
                Interlocked.Increment(ref songLookups);
                return Json(new { code = 200, songs = new[] { Track(101) } });
            };
            var songOnAlbum = new SongInfo { Id = "101", Name = "歌曲", AlbumId = "42", Album = "测试专辑" };
            Row(songOnAlbum, "search");
            var albumAction = ExpandSongAlbum();
            Check(albumAction.Tag is AlbumInfo { Id: "42" } && owner.DropDownItems.OfType<ToolStripItem>().Any(i => i.Text == "收藏专辑") &&
                albumReads == readsBefore && songLookups == 0, "opening the submenu preserves Save album and requires no network");
            Check((bool)typeof(ToolStripDropDown).GetMethod("ProcessMnemonic", Instance)!.Invoke(owner.DropDown, new object[] { 'i' })!,
                "I in the album submenu invokes the album command");
            context.Close();
            await Until(() => Ids().Length == 3);
            Check(Ids().SequenceEqual(new[] { "109", "101", "105" }) && HasSource("109", "album:42") &&
                albumReads == readsBefore + 1 && songLookups == 0 && queue.QueueSource == "base" && queue.QueueIndex == cursorBefore && Source == "search",
                "the submenu enqueues the full album once in order, without opening it or changing the underlying queue");
            Clear();
            list.Focus();
            Check(DispatchShortcut(list, insert) && Ids().SequenceEqual(new[] { "101" }) && albumReads == readsBefore + 1,
                "Ctrl+I in the list still inserts just the song after using the album submenu");
            Clear();

            // A current-track menu may close before Click while an unrelated row is focused.
            var oldEngine = Get<BassAudioEngine?>("_audioEngine");
            var signedIn = Get<AccountState>("_accountState");
            long signedInId = Get<long>("_loggedInUserId");
            try
            {
                var brief = new SongInfo { Id = "101", Name = "简略歌曲", ViewSource = "recent_play" };
                Row(new SongInfo { Id = "200", AlbumId = "99", Album = "别的专辑" }, "search");
                var engine = (BassAudioEngine)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(BassAudioEngine));
                typeof(BassAudioEngine).GetField("_syncRoot", Instance)!.SetValue(engine, new object());
                typeof(BassAudioEngine).GetField("_currentSong", Instance)!.SetValue(engine, brief);
                Set("_audioEngine", engine);
                Set("_accountState", new AccountState());
                Set("_loggedInUserId", 0L);
                Set("_isCurrentPlayingMenuActive", true);
                var lookupAction = ExpandSongAlbum();
                Check(item.Tag == brief && owner.DropDownItems.Count == 2 && songLookups == 0,
                    "signed-out current track offers album insertion without saving or fetching the album up front");
                context.Close();
                int beforeClick = messages.Count;
                lookupAction.PerformClick();
                await Until(() => Ids().Length == 3);
                Check(songLookups == 1 && albumReads == readsBefore + 2 && HasSource("105", "album:42") &&
                    messages.Count == beforeClick + 1 && messages.Last() == "已插播专辑《Album》，共 3 首。", "the playing song's album is resolved after menu close and announced once");
                Clear();
            }
            finally
            {
                context.Close();
                Set("_audioEngine", oldEngine);
                Set("_accountState", signedIn);
                Set("_loggedInUserId", signedInId);
            }

            handler.InsertionResponse = (path, _) => Task.FromResult<string?>(path.EndsWith("/v3/song/detail")
                ? Json(new { code = 200, songs = Array.Empty<object>() }) : null);
            Row(new SongInfo { Id = "102", Name = "没有专辑信息" }, "recent_play");
            int previousMessages = messages.Count;
            ExpandSongAlbum().PerformClick();
            context.Close();
            await Until(() => messages.Count > previousMessages);
            Check(Ids().Length == 0 && messages.Count == previousMessages + 1 && messages.Last() == "未找到该歌曲的专辑信息。",
                "a missing album cannot fall back to inserting the song or a previously opened album");

            var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            handler.InsertionResponse = async (path, token) =>
            {
                if (!path.EndsWith("/v3/song/detail")) return null;
                lookupStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                return null;
            };
            var pendingLookup = ExpandSongAlbum();
            context.Close();
            previousMessages = messages.Count;
            var lookup = Run("QueueInsertionAsync", pendingLookup.Tag, Source);
            await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Call("CancelPendingInsertions");
            await lookup.WaitAsync(TimeSpan.FromSeconds(3));
            Check(messages.Count == previousMessages && Ids().Length == 0, "a new queue cancels the album lookup silently");
            handler.InsertionResponse = baseResponse;

            Row(new SongInfo { Id = "404", IsCloudSong = true, CloudSongId = "404" }, "user_cloud");
            context.Show(list, new System.Drawing.Point(8, 8));
            Check(!owner.DropDownItems.OfType<ToolStripMenuItem>().Any(i => Control.IsMnemonic('I', i.Text)),
                "unmatched cloud songs cannot inherit the last album action");
            context.Close();
        }
    }
}
