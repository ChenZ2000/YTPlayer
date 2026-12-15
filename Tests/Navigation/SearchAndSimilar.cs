using System.Net;
using System.Text;
using Newtonsoft.Json.Linq;
using YTPlayer;
using YTPlayer.Core;
using YTPlayer.Models;
using YTPlayer.Utils;

internal static partial class Program
{
    private static async Task SearchAndSimilarAsync()
    {
        Console.WriteLine("Search focus, Ctrl+A and similar recommendations");
        var search = Get<TextBox>("searchTextBox");
        var type = Get<ComboBox>("searchTypeComboBox");
        var button = Get<Button>("searchButton");
        string expectedLabel = L.Language == "en-US" ? "Search type" : "搜索类型";
        Check(type.AccessibleName == expectedLabel && type.AccessibleDescription == expectedLabel, "search type has an accessible label");
        search.Focus();
        var language = InputLanguage.CurrentInputLanguage;
        type.SelectedIndex = 0;
        type.Focus();
        Check(DispatchShortcut(type, Keys.Control | Keys.A) && type.SelectedIndex == 0, "noneditable combo consumes Ctrl+A without changing the value");
        Check(form.SelectNextControl(type, true, true, true, true) && button.Focused, "Tab reaches search button");
        Check((ImeMode)typeof(Control).GetProperty("DefaultImeMode", Instance)!.GetValue(button)! == ImeMode.NoControl &&
            InputLanguage.CurrentInputLanguage.Equals(language), "button keeps the input context and keyboard layout");
        Check(form.SelectNextControl(button, false, true, true, true) && type.Focused, "Shift+Tab returns to type");
        History.Clear();
        ShowSongs();
        Select(1);
        var item = Get<ToolStripMenuItem>("similarMenuItem");
        Call("ConfigureSimilarMenu", new SongInfo { Id = "1", IsPodcastEpisode = true });
        Check(!item.Available && item.Tag == null, "not offered for podcast episodes");
        Call("ConfigureSimilarMenu", new SongInfo { Id = "22", CloudSongId = "22", IsCloudSong = true });
        Check(!item.Available, "unmatched cloud file has no public recommendation ID");
        Call("ConfigureSimilarMenu", Songs()[1]);
        Check(item.Available && item.Tag is SongInfo { Id: "102" }, "available on public tracks without a login");
        item.PerformClick();
        await Until(() => Source == "similar:102" && list.Items.Count == 2);
        Check(list.Items[0].Tag is ListItemInfo { Song: { Id: "501", Album: "专辑", Artist: "歌手", Duration: 180 } }
            && list.Items[1].Tag is ListItemInfo { Playlist.Id: "702" }, "legacy song fields and playlists parsed independently of guest simiUser rejection");
        Check(Get<List<SongInfo>>("_currentSongs").Single().ViewSource == Source, "only songs belong to the playback queue");
        Check(State().PageType == "similar" && State().SongId == "102", "recommendations can be saved to history");
        Select(1);
        int before = handler.SimilarRequests;
        await Run("RefreshCurrentViewAsync", false);
        Check(handler.SimilarRequests == before + 1 && list.FocusedItem?.Index == 1, "F5 reloads the seed and keeps playlist selection");
        await Back();
        Check(Source == "album:42" && History.Count == 0, "Backspace restores the source");
        var client = Get<NeteaseApiClient>("_apiClient");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        before = handler.SimilarRequests;
        try { await client.GetSimilarRecommendationsAsync("102", cancelled.Token); throw new Exception("ignored cancellation"); }
        catch (OperationCanceledException) { Check(handler.SimilarRequests == before, "cancelled request not sent"); }
        try { await client.GetSimilarRecommendationsAsync("102,3"); throw new Exception("bad song id"); }
        catch (ArgumentException) { Check(handler.SimilarRequests == before, "invalid id not sent"); }
        handler.SimilarResponse = """{"code":200,"/api/discovery/simiPlaylist":{"code":200,"playlists":[]},"/api/v1/discovery/simiSong":{"code":200,"songs":[]}}""";
        var empty = await client.GetSimilarRecommendationsAsync("102");
        Check(!empty.IsPartial && empty.Songs.Count == 0 && empty.Playlists.Count == 0, "valid empty is not a transport failure");
        handler.SimilarResponse = """{"code":200,"/api/discovery/simiPlaylist":{"code":500},"/api/v1/discovery/simiSong":{"code":200,"songs":"malformed"}}""";
        try { await client.GetSimilarRecommendationsAsync("102"); throw new Exception("malformed response accepted"); }
        catch (InvalidOperationException) { Check(true, "malformed result rejected"); }
        handler.SimilarResponse = null;
        History.Clear();
    }

    private sealed partial class FixtureHandler
    {
        internal int SimilarRequests;
        internal string? SimilarResponse;
        internal async Task<HttpResponseMessage> SimilarAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref SimilarRequests);
            string data = await request.Content!.ReadAsStringAsync(token);
            string[] signed = EncryptionHelper.DecryptEapi(Convert.FromHexString(Uri.UnescapeDataString(data.Split('=')[1]))).Split("-36cd479b6b5-");
            Check(request.Method == HttpMethod.Post && request.RequestUri?.Host == "interface3.music.163.com" &&
                signed[0] == "/api/batch", "APK batch transport and path");
            JObject payload = JObject.Parse(signed[1]);
            Check(payload.Value<string>("e_r") == "true" && new[]{ "/api/discovery/simiPlaylist",
                "/api/v1/discovery/simiSong", "/api/discovery/simiUser" }.All(key => payload.Value<string>(key) == "{'songid':102}"),
                "APK batch string parameters, casing and numeric songid");
            string body = SimilarResponse ?? """
                {"code":200,"/api/discovery/simiPlaylist":{"code":200,"playlists":[{"id":702,"name":"歌单"}]},
                 "/api/v1/discovery/simiSong":{"code":200,"songs":[{"id":501,"name":"相似歌曲","artists":[{"name":"歌手"}],"album":{"name":"专辑"},"duration":180000}]},
                 "/api/discovery/simiUser":{"code":301}}
                """;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
