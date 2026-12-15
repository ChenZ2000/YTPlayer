#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using YTPlayer.Core;
using YTPlayer.Core.Download;
using YTPlayer.Forms;
using YTPlayer.Models;
#pragma warning disable CS0219, CS8600, CS8601, CS8602, CS8603, CS8604, CS8618, CS8622, CS8625, CS8632, CS4014

namespace YTPlayer
{
public partial class MainForm
{
        private async Task OnPrevPageAsync()
        {
		checked
		{
			if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("search:", StringComparison.OrdinalIgnoreCase))
			{
				if (_currentPage > 1)
				{
					int targetPage = _currentPage - 1;
					if (!(await ReloadCurrentSearchPageAsync(targetPage)))
					{
						UpdateStatusBar(L.T("No previous page available"));
					}
				}
				else
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("artist_songs:", StringComparison.OrdinalIgnoreCase))
			{
				ParseArtistListViewSource(_currentViewSource, out var artistId, out var offset, out var order);
				if (offset <= 0)
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
				else
				{
					await LoadArtistSongsAsync(offset: Math.Max(0, offset - 100), artistId: artistId, skipSave: true, orderOverride: ResolveArtistSongsOrder(order));
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("artist_albums:", StringComparison.OrdinalIgnoreCase))
			{
				ParseArtistListViewSource(_currentViewSource, out var artistId2, out var offset2, out var order2, "latest");
				if (offset2 <= 0)
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
				else
				{
					await LoadArtistAlbumsAsync(offset: Math.Max(0, offset2 - 100), artistId: artistId2, skipSave: true, sortOverride: ResolveArtistAlbumSort(order2));
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("artist_category_list:", StringComparison.OrdinalIgnoreCase))
			{
				ParseArtistCategoryListViewSource(_currentViewSource, out var typeCode, out var areaCode, out var offset3);
				if (offset3 <= 0)
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
				else
				{
					await LoadArtistsByCategoryAsync(offset: Math.Max(0, offset3 - 100), typeCode: typeCode, areaCode: areaCode, skipSave: true);
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("new_album_category_list:", StringComparison.OrdinalIgnoreCase))
			{
				ParseAlbumCategoryListViewSource(_currentViewSource, out var albumTypeCode, out var albumAreaCode, out var albumOffset);
				if (albumOffset <= 0)
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
				else
				{
					await LoadAlbumsByCategoryAsync(albumTypeCode, albumAreaCode, Math.Max(0, albumOffset - AlbumCategoryPageSize), skipSave: true);
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("podcast:", StringComparison.OrdinalIgnoreCase))
			{
				ParsePodcastViewSource(_currentViewSource, out var podcastId, out var offset4, out var ascending);
				if (podcastId <= 0)
				{
					UpdateStatusBar(L.T("Cannot determine the podcast page"));
				}
				else if (offset4 <= 0)
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
				else
				{
					await LoadPodcastEpisodesAsync(offset: Math.Max(0, offset4 - 50), radioId: podcastId, skipSave: true, podcastInfo: null, sortAscendingOverride: ascending);
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("podcast_cat_", StringComparison.OrdinalIgnoreCase))
			{
				ParsePodcastCategoryViewSource(_currentViewSource, out var categoryId, out var offset5);
				if (offset5 <= 0)
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
				else
				{
					await LoadPodcastsByCategoryAsync(categoryId, Math.Max(0, offset5 - 50), skipSave: true);
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("playlist_cat_", StringComparison.OrdinalIgnoreCase))
			{
				ParsePlaylistCategoryViewSource(_currentViewSource, out var catName, out var offset6);
				if (offset6 <= 0)
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
				else
				{
					await LoadPlaylistsByCat(catName, Math.Max(0, offset6 - PlaylistCategoryPageSize), skipSave: true);
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("new_songs_", StringComparison.OrdinalIgnoreCase))
			{
				if (!TryParseNewSongsViewSource(_currentViewSource, out var areaType, out var areaName, out var offset7, out var baseSource))
				{
					UpdateStatusBar(L.T("Cannot determine the new songs page"));
				}
				else if (offset7 <= 0)
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
				else
				{
					await LoadNewSongsByArea(areaType, areaName, baseSource, Math.Max(0, offset7 - NewSongsPageSize), skipSave: true);
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("highquality_playlists", StringComparison.OrdinalIgnoreCase))
			{
				ParseHighQualityViewSource(_currentViewSource, out var offset8);
				if (offset8 <= 0)
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
				else
				{
					await LoadHighQualityPlaylists(Math.Max(0, offset8 - HighQualityPlaylistsPageSize), skipSave: true);
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("toplist", StringComparison.OrdinalIgnoreCase))
			{
				ParseToplistViewSource(_currentViewSource, out var offset9);
				if (offset9 <= 0)
				{
					UpdateStatusBar(L.T("Already on the first page"));
				}
				else
				{
					await LoadToplist(offset: Math.Max(0, offset9 - ToplistPageSize), skipSave: true);
				}
			}
			else if (string.Equals(_currentViewSource, "user_cloud", StringComparison.OrdinalIgnoreCase))
			{
				if (_cloudPage <= 1)
				{
					UpdateStatusBar(L.T("Already on the first page"));
					return;
				}
				_cloudPage = Math.Max(1, _cloudPage - 1);
				await LoadCloudSongsAsync(skipSave: true);
			}
			else
			{
				UpdateStatusBar(L.T("This view does not support paging"));
			}
		}
	}

        private async Task OnNextPageAsync()
        {
		checked
		{
			if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("search:", StringComparison.OrdinalIgnoreCase))
			{
				if (!_hasNextSearchPage && _currentPage >= _maxPage)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				int targetPage = _currentPage + 1;
				if (_maxPage > 0)
				{
					targetPage = Math.Min(targetPage, _maxPage);
				}
				if (!(await ReloadCurrentSearchPageAsync(targetPage)))
				{
					UpdateStatusBar(L.T("Cannot load the next page"));
				}
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("artist_songs:", StringComparison.OrdinalIgnoreCase))
			{
				if (!_currentArtistSongsHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				ParseArtistListViewSource(_currentViewSource, out var artistId, out var offset, out var order);
				int newOffset = offset + 100;
				await LoadArtistSongsAsync(artistId, newOffset, skipSave: true, ResolveArtistSongsOrder(order));
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("artist_albums:", StringComparison.OrdinalIgnoreCase))
			{
				if (!_currentArtistAlbumsHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				ParseArtistListViewSource(_currentViewSource, out var artistId2, out var offset2, out var order2, "latest");
				int newOffset2 = offset2 + 100;
				await LoadArtistAlbumsAsync(artistId2, newOffset2, skipSave: true, ResolveArtistAlbumSort(order2));
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("artist_category_list:", StringComparison.OrdinalIgnoreCase))
			{
				if (!_currentArtistCategoryHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				ParseArtistCategoryListViewSource(_currentViewSource, out var typeCode, out var areaCode, out var offset3);
				int newOffset3 = offset3 + 100;
				await LoadArtistsByCategoryAsync(typeCode, areaCode, newOffset3, skipSave: true);
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("new_album_category_list:", StringComparison.OrdinalIgnoreCase))
			{
				if (!_currentAlbumCategoryHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				ParseAlbumCategoryListViewSource(_currentViewSource, out var albumTypeCode, out var albumAreaCode, out var albumOffset);
				int newOffset3 = albumOffset + AlbumCategoryPageSize;
				await LoadAlbumsByCategoryAsync(albumTypeCode, albumAreaCode, newOffset3, skipSave: true);
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("podcast:", StringComparison.OrdinalIgnoreCase))
			{
				if (!_currentPodcastHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				ParsePodcastViewSource(_currentViewSource, out var podcastId, out var offset4, out var ascending);
				int newOffset4 = offset4 + 50;
				await LoadPodcastEpisodesAsync(podcastId, newOffset4, skipSave: true, null, ascending);
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("podcast_cat_", StringComparison.OrdinalIgnoreCase))
			{
				if (!_currentPodcastCategoryHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				ParsePodcastCategoryViewSource(_currentViewSource, out var categoryId, out var offset5);
				int newOffset5 = offset5 + 50;
				await LoadPodcastsByCategoryAsync(categoryId, newOffset5, skipSave: true);
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("playlist_cat_", StringComparison.OrdinalIgnoreCase))
			{
				if (!_currentPlaylistCategoryHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				ParsePlaylistCategoryViewSource(_currentViewSource, out var catName, out var offset6);
				int newOffset6 = offset6 + PlaylistCategoryPageSize;
				await LoadPlaylistsByCat(catName, newOffset6, skipSave: true);
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("new_songs_", StringComparison.OrdinalIgnoreCase))
			{
				if (!_currentNewSongsHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				if (!TryParseNewSongsViewSource(_currentViewSource, out var areaType, out var areaName, out var offset7, out var baseSource))
				{
					UpdateStatusBar(L.T("Cannot determine the new songs page"));
					return;
				}
				int newOffset7 = offset7 + NewSongsPageSize;
				await LoadNewSongsByArea(areaType, areaName, baseSource, newOffset7, skipSave: true);
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("highquality_playlists", StringComparison.OrdinalIgnoreCase))
			{
				if (!_currentHighQualityHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				ParseHighQualityViewSource(_currentViewSource, out var offset8);
				int newOffset8 = offset8 + HighQualityPlaylistsPageSize;
				await LoadHighQualityPlaylists(newOffset8, skipSave: true);
			}
			else if (!string.IsNullOrEmpty(_currentViewSource) && _currentViewSource.StartsWith("toplist", StringComparison.OrdinalIgnoreCase))
			{
				if (!_currentToplistHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				ParseToplistViewSource(_currentViewSource, out var offset9);
				int newOffset9 = offset9 + ToplistPageSize;
				await LoadToplist(offset: newOffset9, skipSave: true);
			}
			else if (string.Equals(_currentViewSource, "user_cloud", StringComparison.OrdinalIgnoreCase))
			{
				if (!_cloudHasMore)
				{
					UpdateStatusBar(L.T("Already on the last page"));
					return;
				}
				_cloudPage++;
				await LoadCloudSongsAsync(skipSave: true);
			}
			else
			{
				UpdateStatusBar(L.T("This view does not support paging"));
			}
		}
	}

        private async Task OnJumpPageAsync()
        {
		if (string.IsNullOrWhiteSpace(_currentViewSource))
		{
			UpdateStatusBar(L.T("Cannot jump to a page in this view"));
			return;
		}
		string viewSource = _currentViewSource;
		int currentPage = 1;
		int maxPage = -1;
		int pageSize = 0;
		string paginationKey = string.Empty;
		Func<int, Task> jumpAction = null;
		if (viewSource.StartsWith("search:", StringComparison.OrdinalIgnoreCase))
		{
			ParseSearchViewSource(viewSource, out var parsedType, out var parsedKeyword, out var _);
			string keyKeyword = (!string.IsNullOrWhiteSpace(parsedKeyword)) ? parsedKeyword : _lastKeyword;
			string keyType = (!string.IsNullOrWhiteSpace(parsedType)) ? parsedType : _currentSearchType;
			paginationKey = BuildSearchPaginationKey(keyKeyword ?? string.Empty, keyType ?? string.Empty);
			pageSize = _resultsPerPage;
			currentPage = Math.Max(1, _currentPage);
			maxPage = _maxPage;
			jumpAction = async delegate(int page)
			{
				if (!await ReloadCurrentSearchPageAsync(page))
				{
					UpdateStatusBar(L.T("Cannot load the selected page"));
				}
			};
		}
		else if (viewSource.StartsWith("artist_songs:", StringComparison.OrdinalIgnoreCase))
		{
			ParseArtistListViewSource(viewSource, out var artistId, out var offset, out var order);
			if (_currentArtistSongsTotalCount <= 0)
			{
				_currentArtistSongsTotalCount = await EnsureArtistSongsTotalCountAsync(artistId, order, GetCurrentViewContentToken());
			}
			currentPage = (offset / ArtistSongsPageSize) + 1;
			maxPage = CalculateMaxPage(_currentArtistSongsTotalCount, ArtistSongsPageSize, currentPage);
			pageSize = ArtistSongsPageSize;
			paginationKey = BuildArtistSongsPaginationKey(artistId, order);
			jumpAction = async delegate(int page)
			{
				int targetOffset = Math.Max(0, (page - 1) * ArtistSongsPageSize);
				await LoadArtistSongsAsync(artistId, targetOffset, skipSave: true, orderOverride: ResolveArtistSongsOrder(order));
			};
		}
		else if (viewSource.StartsWith("artist_albums:", StringComparison.OrdinalIgnoreCase))
		{
			ParseArtistListViewSource(viewSource, out var artistId2, out var offset2, out var order2, "latest");
			if (_currentArtistAlbumsTotalCount <= 0)
			{
				await EnsureArtistAlbumsTotalCountAsync(artistId2);
			}
			currentPage = (offset2 / ArtistAlbumsPageSize) + 1;
			maxPage = CalculateMaxPage(_currentArtistAlbumsTotalCount, ArtistAlbumsPageSize, currentPage);
			pageSize = ArtistAlbumsPageSize;
			paginationKey = BuildArtistAlbumsPaginationKey(artistId2, ResolveArtistAlbumSort(order2));
			jumpAction = async delegate(int page)
			{
				int targetOffset = Math.Max(0, (page - 1) * ArtistAlbumsPageSize);
				await LoadArtistAlbumsAsync(artistId2, targetOffset, skipSave: true, sortOverride: ResolveArtistAlbumSort(order2));
			};
		}
		else if (viewSource.StartsWith("artist_category_list:", StringComparison.OrdinalIgnoreCase))
		{
			if (_currentArtistCategoryLoadedAll)
			{
				UpdateStatusBar(L.T("All artists loaded. No more pages."));
				return;
			}
			ParseArtistCategoryListViewSource(viewSource, out var typeCode, out var areaCode, out var offset3);
			currentPage = (offset3 / ArtistSongsPageSize) + 1;
			maxPage = CalculateMaxPage(_currentArtistCategoryTotalCount, ArtistSongsPageSize, currentPage);
			pageSize = ArtistSongsPageSize;
			paginationKey = BuildArtistCategoryPaginationKey(typeCode, areaCode);
			jumpAction = async delegate(int page)
			{
				int targetOffset = Math.Max(0, (page - 1) * ArtistSongsPageSize);
				await LoadArtistsByCategoryAsync(typeCode, areaCode, targetOffset, skipSave: true);
			};
		}
		else if (viewSource.StartsWith("new_album_category_list:", StringComparison.OrdinalIgnoreCase))
		{
			if (_currentAlbumCategoryLoadedAll)
			{
				UpdateStatusBar(L.T("All albums loaded. No more pages."));
				return;
			}
			ParseAlbumCategoryListViewSource(viewSource, out var albumTypeCode, out var albumAreaCode, out var albumOffset);
			currentPage = (albumOffset / AlbumCategoryPageSize) + 1;
			maxPage = CalculateMaxPage(_currentAlbumCategoryTotalCount, AlbumCategoryPageSize, currentPage);
			pageSize = AlbumCategoryPageSize;
			paginationKey = BuildAlbumCategoryPaginationKey(albumTypeCode, albumAreaCode);
			jumpAction = async delegate(int page)
			{
				int targetOffset = Math.Max(0, (page - 1) * AlbumCategoryPageSize);
				await LoadAlbumsByCategoryAsync(albumTypeCode, albumAreaCode, targetOffset, skipSave: true);
			};
		}
		else if (viewSource.StartsWith("podcast:", StringComparison.OrdinalIgnoreCase))
		{
			ParsePodcastViewSource(viewSource, out var podcastId, out var offset4, out var ascending);
			if (podcastId <= 0)
			{
				UpdateStatusBar(L.T("Cannot determine the podcast page"));
				return;
			}
			currentPage = (offset4 / PodcastSoundPageSize) + 1;
			maxPage = CalculateMaxPage(_currentPodcastEpisodeTotalCount, PodcastSoundPageSize, currentPage);
			pageSize = PodcastSoundPageSize;
			paginationKey = BuildPodcastEpisodesPaginationKey(podcastId, ascending);
			jumpAction = async delegate(int page)
			{
				int targetOffset = Math.Max(0, (page - 1) * PodcastSoundPageSize);
				await LoadPodcastEpisodesAsync(podcastId, targetOffset, skipSave: true, podcastInfo: null, sortAscendingOverride: ascending);
			};
		}
		else if (viewSource.StartsWith("podcast_cat_", StringComparison.OrdinalIgnoreCase))
		{
			ParsePodcastCategoryViewSource(viewSource, out var categoryId, out var offset5);
			currentPage = (offset5 / PodcastCategoryPageSize) + 1;
			maxPage = CalculateMaxPage(_currentPodcastCategoryTotalCount, PodcastCategoryPageSize, currentPage);
			pageSize = PodcastCategoryPageSize;
			paginationKey = BuildPodcastCategoryPaginationKey(categoryId);
			jumpAction = async delegate(int page)
			{
				int targetOffset = Math.Max(0, (page - 1) * PodcastCategoryPageSize);
				await LoadPodcastsByCategoryAsync(categoryId, targetOffset, skipSave: true);
			};
		}
		else if (viewSource.StartsWith("playlist_cat_", StringComparison.OrdinalIgnoreCase))
		{
			ParsePlaylistCategoryViewSource(viewSource, out var catName, out var offset6);
			currentPage = (offset6 / PlaylistCategoryPageSize) + 1;
			maxPage = CalculateMaxPage(_currentPlaylistCategoryTotalCount, PlaylistCategoryPageSize, currentPage);
			pageSize = PlaylistCategoryPageSize;
			paginationKey = BuildPlaylistCategoryPaginationKey(catName);
			jumpAction = async delegate(int page)
			{
				int targetOffset = Math.Max(0, (page - 1) * PlaylistCategoryPageSize);
				await LoadPlaylistsByCat(catName, targetOffset, skipSave: true);
			};
		}
		else if (viewSource.StartsWith("new_songs_", StringComparison.OrdinalIgnoreCase))
		{
			if (!TryParseNewSongsViewSource(viewSource, out var areaType, out var areaName, out var offset7, out var baseSource))
			{
				UpdateStatusBar(L.T("Cannot determine the new songs page"));
				return;
			}
			int totalCount = _currentNewSongsTotalCount;
			if (totalCount <= 0)
			{
				lock (_newSongsCacheLock)
				{
					if (_newSongsCacheByArea.TryGetValue(areaType, out var cached) && cached != null)
					{
						totalCount = cached.Count;
					}
				}
			}
			currentPage = (offset7 / NewSongsPageSize) + 1;
			maxPage = CalculateMaxPage(totalCount, NewSongsPageSize, currentPage);
			pageSize = NewSongsPageSize;
			paginationKey = BuildNewSongsPaginationKey(areaType);
			jumpAction = async delegate(int page)
			{
				int targetOffset = Math.Max(0, (page - 1) * NewSongsPageSize);
				await LoadNewSongsByArea(areaType, areaName, baseSource, targetOffset, skipSave: true);
			};
		}
		else if (viewSource.StartsWith("highquality_playlists", StringComparison.OrdinalIgnoreCase))
		{
			if (_currentHighQualityLoadedAll)
			{
				UpdateStatusBar(L.T("All featured playlists loaded. No more pages."));
				return;
			}
			ParseHighQualityViewSource(viewSource, out var offset8);
			int totalCount = _currentHighQualityTotalCount;
			currentPage = (offset8 / HighQualityPlaylistsPageSize) + 1;
			maxPage = CalculateMaxPage(totalCount, HighQualityPlaylistsPageSize, currentPage);
			pageSize = HighQualityPlaylistsPageSize;
			paginationKey = BuildHighQualityPaginationKey();
			jumpAction = async delegate(int page)
			{
				int targetOffset = Math.Max(0, (page - 1) * HighQualityPlaylistsPageSize);
				await LoadHighQualityPlaylists(targetOffset, skipSave: true);
			};
		}
		else if (viewSource.StartsWith("toplist", StringComparison.OrdinalIgnoreCase))
		{
			ParseToplistViewSource(viewSource, out var offset9);
			int totalCount = _currentToplistTotalCount;
			if (totalCount <= 0)
			{
				lock (_toplistCacheLock)
				{
					totalCount = _toplistCache.Count;
				}
			}
			currentPage = (offset9 / ToplistPageSize) + 1;
			maxPage = CalculateMaxPage(totalCount, ToplistPageSize, currentPage);
			pageSize = ToplistPageSize;
			paginationKey = BuildToplistPaginationKey();
			jumpAction = async delegate(int page)
			{
				int targetOffset = Math.Max(0, (page - 1) * ToplistPageSize);
				await LoadToplist(offset: targetOffset, skipSave: true);
			};
		}
		else if (string.Equals(viewSource, "user_cloud", StringComparison.OrdinalIgnoreCase))
		{
			currentPage = Math.Max(1, _cloudPage);
			maxPage = CalculateMaxPage(_cloudTotalCount, CloudPageSize, currentPage);
			pageSize = CloudPageSize;
			paginationKey = BuildCloudPaginationKey();
			jumpAction = async delegate(int page)
			{
				_cloudPage = Math.Max(1, page);
				await LoadCloudSongsAsync(skipSave: true);
			};
		}
		else
		{
			UpdateStatusBar(L.T("Cannot jump to a page in this view"));
			return;
		}
		if (pageSize > 0 && !string.IsNullOrWhiteSpace(paginationKey))
		{
			maxPage = ResolveCappedMaxPage(paginationKey, pageSize, maxPage);
		}
		if (maxPage <= 0)
		{
			UpdateStatusBar(L.T("Cannot determine the last page"));
			return;
		}
		if (maxPage <= 1)
		{
			UpdateStatusBar(L.T("Only one page available"));
			return;
		}
		using PageJumpDialog dialog = new PageJumpDialog(currentPage, maxPage);
		if (dialog.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}
		int targetPage2 = dialog.TargetPage;
		if (targetPage2 < 1 || targetPage2 > maxPage)
		{
			UpdateStatusBar(L.T("Page number out of range"));
			return;
		}
		if (targetPage2 == currentPage)
		{
			UpdateStatusBar(L.T("Already on this page"));
			return;
		}
		if (jumpAction != null)
		{
			await jumpAction(targetPage2);
		}
	}

	private static int CalculateMaxPage(int totalCount, int pageSize, int fallbackPage)
	{
		if (pageSize <= 0)
		{
			return Math.Max(1, fallbackPage);
		}
		if (totalCount <= 0)
		{
			return Math.Max(1, fallbackPage);
		}
		return Math.Max(1, (int)Math.Ceiling((double)totalCount / (double)pageSize));
	}

	private string BuildSearchPaginationKey(string keyword, string searchType)
	{
		return $"search:{searchType}:{keyword}";
	}

	private string BuildArtistSongsPaginationKey(long artistId, string orderToken)
	{
		return $"artist_songs:{artistId}:order{orderToken}";
	}

	private string BuildArtistAlbumsPaginationKey(long artistId, ArtistAlbumSortOption sortOption)
	{
		return $"artist_albums:{artistId}:order{MapArtistAlbumSort(sortOption)}";
	}

	private string BuildArtistCategoryPaginationKey(int typeCode, int areaCode)
	{
		return $"artist_category_list:{typeCode}:{areaCode}";
	}

	private string BuildAlbumCategoryPaginationKey(int typeCode, int areaCode)
	{
		return $"new_album_category_list:{typeCode}:{areaCode}";
	}

	private string BuildPodcastEpisodesPaginationKey(long radioId, bool ascending)
	{
		return $"podcast:{radioId}:asc{(ascending ? 1 : 0)}";
	}

	private string BuildPodcastCategoryPaginationKey(int categoryId)
	{
		return $"podcast_cat_{categoryId}";
	}

	private string BuildPlaylistCategoryPaginationKey(string cat)
	{
		return $"playlist_cat_{cat}";
	}

	private string BuildNewSongsPaginationKey(int areaType)
	{
		return $"new_songs:{areaType}";
	}

	private string BuildHighQualityPaginationKey()
	{
		return "highquality_playlists";
	}

	private void CacheHighQualityPage(int offset, List<PlaylistInfo> playlists, bool hasMore, long before, long nextBefore)
	{
		lock (_highQualityCacheLock)
		{
			_highQualityPlaylistsCache[offset] = new List<PlaylistInfo>(playlists);
			_highQualityHasMoreByOffset[offset] = hasMore;
			if (!_highQualityBeforeByOffset.ContainsKey(offset))
			{
				_highQualityBeforeByOffset[offset] = before;
			}
			if (nextBefore > 0)
			{
				_highQualityBeforeByOffset[offset + HighQualityPlaylistsPageSize] = nextBefore;
			}
			if (!_highQualityCacheOrder.Contains(offset))
			{
				_highQualityCacheOrder.Enqueue(offset);
			}
			TrimHighQualityCacheLocked();
		}
	}

	private void TrimHighQualityCacheLocked()
	{
		while (_highQualityCacheOrder.Count > HighQualityPlaylistsCacheLimit)
		{
			int removeOffset = _highQualityCacheOrder.Dequeue();
			_highQualityPlaylistsCache.Remove(removeOffset);
			_highQualityHasMoreByOffset.Remove(removeOffset);
		}
	}

	private int ResolveHighQualityCachedCount(int offset)
	{
		lock (_highQualityCacheLock)
		{
			if (_highQualityPlaylistsCache.TryGetValue(offset, out var cached) && cached != null)
			{
				return cached.Count;
			}
		}
		return 0;
	}

	private void HandleHighQualityEmptyPage(int offset, string? viewSource, string? accessibleName)
	{
		int capOffset = Math.Max(0, offset - HighQualityPlaylistsPageSize);
		SetPaginationOffsetCap(BuildHighQualityPaginationKey(), capOffset);
		int totalCount = capOffset + ResolveHighQualityCachedCount(capOffset);
		if (totalCount > 0)
		{
			_currentHighQualityTotalCount = Math.Max(_currentHighQualityTotalCount, totalCount);
		}
		_currentHighQualityHasMore = false;
		UpdateStatusBar(L.T("Already on the last page"));
		ShowListErrorRow(viewSource, accessibleName, L.T("Already on the last page. Press Enter to jump to another page."));
	}

	private async Task<int> FetchHighQualityPlaylistsCountAsync(CancellationToken token)
	{
		int count = 0;
		long before = 0;
		bool hasMore = true;
		int safety = 0;
		while (hasMore && safety < 200)
		{
			token.ThrowIfCancellationRequested();
			(List<PlaylistInfo> Items, long LastTime, bool HasMore) result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetHighQualityPlaylistsAsync("全部", HighQualityPlaylistsPageSize, before), $"highquality:count:before{before}:page{(safety + 1)}", token).ConfigureAwait(continueOnCapturedContext: false);
			List<PlaylistInfo> pageItems = result.Items ?? new List<PlaylistInfo>();
			if (pageItems.Count == 0)
			{
				break;
			}
			count = checked(count + pageItems.Count);
			long nextBefore = result.LastTime;
			hasMore = result.HasMore;
			if (pageItems.Count < HighQualityPlaylistsPageSize || nextBefore <= 0 || nextBefore == before)
			{
				hasMore = false;
			}
			before = nextBefore;
			safety++;
		}
		return count;
	}

	private string BuildToplistPaginationKey()
	{
		return "toplist";
	}

	private string BuildCloudPaginationKey()
	{
		return "user_cloud";
	}

	private int GetPaginationOffsetCap(string key)
	{
		if (string.IsNullOrWhiteSpace(key))
		{
			return -1;
		}
		lock (_paginationLimitLock)
		{
			if (_paginationOffsetCaps.TryGetValue(key, out int cap))
			{
				return cap;
			}
		}
		return -1;
	}

	private void SetPaginationOffsetCap(string key, int capOffset)
	{
		if (string.IsNullOrWhiteSpace(key) || capOffset < 0)
		{
			return;
		}
		lock (_paginationLimitLock)
		{
			if (_paginationOffsetCaps.TryGetValue(key, out int existing))
			{
				if (existing <= 0 || capOffset < existing)
				{
					_paginationOffsetCaps[key] = capOffset;
				}
			}
			else
			{
				_paginationOffsetCaps[key] = capOffset;
			}
		}
	}

	private int ResolveCappedMaxPage(string key, int pageSize, int maxPageFromTotal)
	{
		int maxPage = Math.Max(1, maxPageFromTotal);
		if (pageSize <= 0)
		{
			return maxPage;
		}
		int cap = GetPaginationOffsetCap(key);
		if (cap >= 0)
		{
			int capMaxPage = Math.Max(1, (cap / pageSize) + 1);
			maxPage = Math.Min(maxPage, capMaxPage);
		}
		return maxPage;
	}

	private int NormalizeOffsetWithCap(string key, int pageSize, int offset, out bool clamped)
	{
		clamped = false;
		int safeOffset = Math.Max(0, offset);
		if (pageSize <= 0)
		{
			return safeOffset;
		}
		int cap = GetPaginationOffsetCap(key);
		if (cap >= 0 && safeOffset > cap)
		{
			int maxPage = Math.Max(1, (cap / pageSize) + 1);
			int normalizedOffset = Math.Max(0, (maxPage - 1) * pageSize);
			clamped = normalizedOffset != safeOffset;
			return normalizedOffset;
		}
		return safeOffset;
	}

	private int NormalizePageWithCap(string key, int pageSize, int requestedPage, int maxPageFromTotal, out bool clamped, out int cappedMaxPage)
	{
		int maxPage = ResolveCappedMaxPage(key, pageSize, maxPageFromTotal);
		int page = Math.Max(1, requestedPage);
		clamped = page > maxPage;
		if (clamped)
		{
			page = maxPage;
		}
		cappedMaxPage = maxPage;
		return page;
	}

	private static bool IsPaginationOffsetError(Exception ex)
	{
		Exception current = ex;
		while (current != null)
		{
			if (current is ArgumentException)
			{
				return true;
			}
			string message = current.Message ?? string.Empty;
			if (message.IndexOf("请求参数错误", StringComparison.OrdinalIgnoreCase) >= 0 || message.IndexOf("参数错误", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}
			current = current.InnerException;
		}
		return false;
	}

	private bool TryHandlePaginationOffsetError(Exception ex, string key, int offset, int pageSize, string? viewSource, string? accessibleName)
	{
		if (!IsPaginationOffsetError(ex))
		{
			return false;
		}
		if (pageSize > 0)
		{
			SetPaginationOffsetCap(key, Math.Max(0, offset - 1));
		}
		int cappedMaxPage = ResolveCappedMaxPage(key, pageSize, int.MaxValue);
		string hint = (cappedMaxPage > 0 && cappedMaxPage < int.MaxValue) ? L.F($"Page number too high. The last page is {cappedMaxPage}.") : L.T("Page number too high");
		UpdateStatusBar(L.F($"{hint}. Enter the page number again."));
		ShowListErrorRow(viewSource, accessibleName, L.F($"Could not load the page. {hint}. Press Enter to try another page."));
		return true;
	}

	private bool TryHandlePaginationEmptyResult(string key, int offset, int pageSize, int totalCount, int itemsCount, bool hasMore, string? viewSource, string? accessibleName)
	{
		if (pageSize <= 0)
		{
			return false;
		}
		if (itemsCount > 0)
		{
			return false;
		}
		if (totalCount <= 0)
		{
			return false;
		}
		if (totalCount <= offset)
		{
			return false;
		}
		SetPaginationOffsetCap(key, Math.Max(0, offset - 1));
		int cappedMaxPage = ResolveCappedMaxPage(key, pageSize, int.MaxValue);
		string hint = (cappedMaxPage > 0 && cappedMaxPage < int.MaxValue) ? L.F($"The service allows navigation up to page {cappedMaxPage}.") : L.T("The service does not allow navigation beyond this page.");
		UpdateStatusBar(L.F($"{hint}. Enter the page number again."));
		ShowListErrorRow(viewSource, accessibleName, L.F($"Could not load the page. {hint}. Press Enter to try another page."));
		return true;
	}

	private static int NormalizeOffsetWithTotal(int totalCount, int pageSize, int offset, out bool clamped)
	{
		clamped = false;
		int safeOffset = Math.Max(0, offset);
		if (pageSize <= 0 || totalCount <= 0)
		{
			return safeOffset;
		}
		int maxStart = ((totalCount - 1) / pageSize) * pageSize;
		if (safeOffset > maxStart)
		{
			clamped = true;
			return maxStart;
		}
		return safeOffset;
	}


}
}
