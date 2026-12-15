using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;
using YTPlayer.Core;
using YTPlayer.Models;

namespace YTPlayer
{
    public partial class MainForm
    {
        private const string SimilarSourcePrefix = "similar:";
        private (string Source, string? TrackName) _similarOrigin;

        private string SimilarResultsTitle(string source) =>
            source == _similarOrigin.Source && !string.IsNullOrWhiteSpace(_similarOrigin.TrackName)
                ? L.F($"More like “{_similarOrigin.TrackName}”")
                : L.T("More like this");
        private readonly ToolStripMenuItem similarMenuItem = new ToolStripMenuItem()
        {
            Name = "similarMenuItem",
            Visible = false
        };

        private void ConfigureSimilarMenu(SongInfo? song)
        {
            string? id = song?.IsPodcastEpisode == false ? ResolveSongIdForLibraryState(song) : null;
            bool available = long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out long numeric)
                && numeric > 0;
            similarMenuItem.Tag = available ? song : null;
            similarMenuItem.Visible = available;
        }

        private async void SimilarMenuItem_Click(object? sender, EventArgs e)
        {
            if (similarMenuItem.Tag is not SongInfo song || ResolveSongIdForLibraryState(song) is not string songId)
                return;

            await LoadSimilarRecommendationsAsync(songId, song.Name);
        }

        private async Task<bool> LoadSimilarRecommendationsAsync(string songId, string? trackName = null,
            bool skipSave = false, int pendingFocusIndex = 0)
        {
            if (!skipSave) SaveNavigationState();
            string source = SimilarSourcePrefix + songId;
            if (trackName != null || _similarOrigin.Source != source) _similarOrigin = (source, trackName);
            var request = new ViewLoadRequest(source, SimilarResultsTitle(source), L.T("Finding more like this…"), !skipSave, pendingFocusIndex);
            try
            {
                var load = await RunViewLoadAsync(request, token => _apiClient.GetSimilarRecommendationsAsync(songId, token),
                    L.T("Canceled loading related recommendations"));
                if (load.IsCanceled || IsDisposed || !string.Equals(_currentViewSource, source, StringComparison.Ordinal))
                    return false;

                SimilarRecommendations result = load.Value;
                // Keep songs contiguous at the start so that playlist rows never
                // shift playback queue indices or steal playback-follow focus.
                var rows = new List<ListItemInfo>();
                foreach (SongInfo item in result.Songs)
                {
                    item.ViewSource = source;
                    rows.Add(new ListItemInfo { Type = ListItemType.Song, Song = item });
                }
                foreach (PlaylistInfo item in result.Playlists)
                    rows.Add(new ListItemInfo { Type = ListItemType.Playlist, Playlist = item });
                foreach (var listener in result.Listeners)
                    rows.Add(new ListItemInfo { Type = ListItemType.Listener, ListenerId = listener.Id, ListenerName = listener.Name });

                DisplayListItems(rows, source, request.AccessibleName);
                _currentSongs.AddRange(result.Songs);
                if (rows.Count == 0)
                {
                    AnnounceStatusBarMessage(L.T("No related recommendations found."));
                }
                else
                {
                    string summary = L.F($"More like this. Songs: {result.Songs.Count}. Playlists: {result.Playlists.Count}");
                    if (result.Listeners.Count > 0) summary += L.F($". Listeners: {result.Listeners.Count}");
                    UpdateStatusBar(result.IsPartial ? L.F($"{summary}. Some recommendations could not be loaded.") : summary);
                }
                return true;
            }
            catch (Exception ex)
            {
                if (!IsDisposed && string.Equals(_currentViewSource, source, StringComparison.Ordinal))
                    AnnounceStatusBarMessage(L.F($"Could not load related recommendations. {ex.Message}"));
                return false;
            }
        }
    }
}
