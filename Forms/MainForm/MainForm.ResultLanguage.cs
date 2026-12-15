using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using YTPlayer.Core;
using YTPlayer.Models;
using YTPlayer.Utils;

namespace YTPlayer
{
    public partial class MainForm
    {
        // Relabel existing rows without rerunning a view load, touching the queue,
        // or resetting selection, focus, scroll or navigation state.
        private void RefreshResultLanguage(ListViewItem? loadingRow)
        {
            _lastAnnouncedHeader = null;
            _pendingListHeaderPrefix = null;
            if (ResolveResultTitle(_currentViewSource) is string title && title.Length > 0)
                resultListView.AccessibleName = title;

            MarkListViewLayoutDataChanged();
            if (resultListView.VirtualMode)
            {
                ResetVirtualItemCache();
                ApplyResultListViewLayout();
                RefreshListViewAccessibilityProperties();
                resultListView.Invalidate();
                return;
            }

            if (resultListView.Items.Count == 0) return;
            var categories = _currentViewSource switch
            {
                "homepage" => BuildHomePageSkeletonViewData().Items,
                "recent_listened" => BuildRecentListenedEntries(),
                _ when _currentListItems.FirstOrDefault()?.Artist is ArtistInfo artist &&
                       _currentListItems.Any(item => item.Type == ListItemType.Category) => BuildArtistEntryItems(artist, null),
                _ => null
            };
            resultListView.BeginUpdate();
            try
            {
                foreach (ListViewItem row in resultListView.Items)
                {
                    if (row.SubItems.Count < 6) continue;
                    int number = Math.Max(1, _currentSequenceStartIndex) + row.Index;
                    switch (row.Tag)
                    {
                        case int index when index >= 0 && index < _currentSongs.Count:
                            FillListViewItemFromSongInfo(row, _currentSongs[index], Math.Max(1, _currentSequenceStartIndex) + index);
                            break;
                        case -2:
                        case -3:
                        case -4:
                            row.SubItems[1].Text = row.Tag switch
                            {
                                -2 => L.T("Previous page"),
                                -3 => L.T("Next page"),
                                _ => L.T("Go to page")
                            };
                            SetListViewItemPrimaryText(row, row.SubItems[1].Text);
                            break;
                        case ListRetryPlaceholderTag:
                        case null when ReferenceEquals(row, loadingRow):
                            row.SubItems[2].Text = row == loadingRow ? ListLoadingPlaceholderText : ListRetryPlaceholderText;
                            SetListViewItemPrimaryText(row, row.SubItems[2].Text);
                            break;
                        case ListItemInfo entry:
                            if (entry.Type == ListItemType.Category) RefreshCategoryLanguage(entry, categories);
                            var labels = BuildListItemLabels(entry, _currentViewSource);
                            row.SubItems[2].Text = labels.Name;
                            row.SubItems[3].Text = labels.Creator;
                            row.SubItems[4].Text = labels.Extra;
                            row.SubItems[5].Text = labels.Description;
                            SetListViewItemPrimaryText(row, labels.Name);
                            break;
                        case AlbumInfo album:
                            var albumLabels = BuildAlbumDisplayLabels(album);
                            row.SubItems[3].Text = albumLabels.ArtistLabel;
                            row.SubItems[4].Text = albumLabels.TrackLabel;
                            row.SubItems[5].Text = albumLabels.DescriptionLabel;
                            break;
                        case ArtistInfo artist:
                            row.SubItems[3].Text = BuildArtistStatsLabel(artist.MusicCount, artist.AlbumCount);
                            row.SubItems[4].Text = ResolveArtistIntroText(artist);
                            break;
                        case PlaylistInfo playlist:
                            row.SubItems[4].Text = playlist.TrackCount > 0 ? L.F($"Songs: {playlist.TrackCount}") : string.Empty;
                            break;
                        case PodcastRadioInfo radio:
                            row.SubItems[4].Text = radio.ProgramCount > 0 ? L.F($"Episodes: {radio.ProgramCount}") : string.Empty;
                            break;
                        case PodcastEpisodeInfo episode:
                            FillListViewItemFromPodcastEpisodeInfo(row, episode, number);
                            break;
                    }
                }
            }
            finally { EndListViewUpdateAndRefreshAccessibility(); }
            ApplyResultListViewLayout();
        }

        // Recompute localized captions from their source and original metadata.
        // An asynchronous result may have been requested in a different language.
        private string? ResolveResultTitle(string? source)
        {
            if (string.IsNullOrEmpty(source)) return null;
            if (source == "homepage") return L.T("Home");
            if (source == "personalized") return L.T("For you");
            if (source.StartsWith(SimilarSourcePrefix, StringComparison.OrdinalIgnoreCase)) return SimilarResultsTitle(source);
            if (source.StartsWith("url:song:", StringComparison.OrdinalIgnoreCase))
            {
                string? name = _currentSongs.FirstOrDefault()?.Name;
                return L.F($"Track: {(string.IsNullOrWhiteSpace(name) ? source.Substring("url:song:".Length) : name)}");
            }
            if (source.StartsWith("artist_category_type:", StringComparison.Ordinal)) return L.T("Filter artists by region");
            if (source.StartsWith("artist_category_list:", StringComparison.Ordinal)) return L.T("Artists by category");
            if (source.StartsWith("artist_", StringComparison.Ordinal))
            {
                ParseArtistListViewSource(source, out long artistId, out _, out _);
                string? artistName = _currentArtist?.Id == artistId ? _currentArtist.Name :
                    _currentArtistDetail?.Id == artistId ? _currentArtistDetail.Name : null;
                if (!string.IsNullOrWhiteSpace(artistName))
                {
                    if (source.StartsWith("artist_songs_top:", StringComparison.Ordinal) ||
                        source.StartsWith("artist_top:", StringComparison.Ordinal)) return L.F($"Top 50 by {artistName}");
                    if (source.StartsWith("artist_songs:", StringComparison.Ordinal)) return L.F($"Songs by {artistName}");
                    if (source.StartsWith("artist_albums:", StringComparison.Ordinal)) return L.F($"Albums by {artistName}");
                }
            }
            if (source.StartsWith("url:mixed:", StringComparison.OrdinalIgnoreCase)) return L.T("Results");
            if (source.StartsWith("search:", StringComparison.OrdinalIgnoreCase))
            {
                ParseSearchViewSource(source, out var type, out var keyword, out _);
                return SearchResultsTitle(type, keyword);
            }
            return TryResolveViewSourceCaptionFromStaticRules(source, null);
        }

        private static string SearchResultsTitle(string type, string keyword) => type switch
        {
            "歌单" => L.F($"Playlist search: {keyword}"),
            "专辑" => L.F($"Album search: {keyword}"),
            "歌手" => L.F($"Artist search: {keyword}"),
            "播客" => L.F($"Podcast search: {keyword}"),
            _ => L.F($"Search: {keyword}")
        };

        private static void RefreshCategoryLanguage(ListItemInfo entry, List<ListItemInfo>? categories)
        {
            if (entry.CategoryId is not string id) return;
            var localized = categories?.FirstOrDefault(item => item.CategoryId == id);
            if (localized != null)
            {
                entry.CategoryName = localized.CategoryName;
                entry.CategoryDescription = localized.CategoryDescription;
                entry.ItemUnit = entry.ItemCount > 0 ? ResolveHomeCategoryUnit(id) ?? localized.ItemUnit : null;
                return;
            }

            if (NewSongsAreaMap.TryGetValue(id, out var area)) entry.CategoryName = area.AreaName();
            else if (id.StartsWith("playlist_cat_", StringComparison.Ordinal))
                entry.CategoryName = PlaylistCategoryDisplayName(id.Substring("playlist_cat_".Length));
            else if (id is "daily_recommend_songs" or "daily_recommend_playlists" or "personalized_newsongs" or "personalized_playlists")
            {
                entry.CategoryName = ResolveStaticViewSourceCaption(id);
                if (entry.ItemCount > 0) entry.ItemUnit = id.EndsWith("songs", StringComparison.Ordinal) ? L.T("songs") : L.T("items");
            }
            else if (int.TryParse(id.Substring(id.LastIndexOf('_') + 1), out int code))
            {
                // Podcast categories and other server-provided names are content.
                IReadOnlyList<ArtistCategoryOption>? options =
                    id.StartsWith("artist_type_", StringComparison.Ordinal) ? ArtistMetadataHelper.GetTypeOptions() :
                    id.StartsWith("artist_area_", StringComparison.Ordinal) ? ArtistMetadataHelper.GetAreaOptions() :
                    id.StartsWith("new_album_period_", StringComparison.Ordinal) ? ArtistMetadataHelper.GetNewAlbumPeriodOptions() :
                    id.StartsWith("new_album_area_", StringComparison.Ordinal) ? ArtistMetadataHelper.GetNewAlbumAreaOptions() : null;
                if (options?.FirstOrDefault(option => option.Code == code) is ArtistCategoryOption selected)
                    entry.CategoryName = selected.DisplayName;
            }
        }
    }
}
