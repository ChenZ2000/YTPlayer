#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;
using YTPlayer.Core;
using YTPlayer.Models;
using YTPlayer.Utils;
#pragma warning disable CS0219, CS8600, CS8601, CS8602, CS8603, CS8604, CS8618, CS8622, CS8625, CS8632, CS4014

namespace YTPlayer
{
public partial class MainForm
{
	private string GetSelectedSearchType()
	{
		if (_isMixedSearchTypeActive)
		{
			return _lastExplicitSearchType;
		}
        if (searchTypeComboBox.SelectedIndex >= 0 && searchTypeComboBox.SelectedIndex < searchTypeComboBox.Items.Count)
        {
                string text = searchTypeComboBox.Items[searchTypeComboBox.SelectedIndex]?.ToString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                        return text;
                }
        }
        return _lastExplicitSearchType;
	}

	private string NormalizeSearchTypeName(string? searchType)
	{
		string text = (string.IsNullOrWhiteSpace(searchType) ? "歌曲" : searchType.Trim());
		if (string.Equals(text, "混合", StringComparison.OrdinalIgnoreCase))
		{
			text = (string.IsNullOrWhiteSpace(_lastExplicitSearchType) ? "歌曲" : _lastExplicitSearchType);
		}
		switch (text)
		{
		case "歌单":
		case "专辑":
		case "歌手":
		case "播客":
		case "歌曲":
			return text;
		default:
			return "歌曲";
		}
	}

private void EnsureSearchTypeSelection(string searchType)
{
        if (string.IsNullOrWhiteSpace(searchType))
        {
                return;
        }
        if (string.Equals(searchType, MixedSearchTypeDisplayName, StringComparison.OrdinalIgnoreCase))
        {
                ActivateMixedSearchTypeOption();
                return;
        }
        _lastExplicitSearchType = searchType;
        _isMixedSearchTypeActive = false;
        UpdateSearchTypeCombo(delegate
        {
                int num = searchTypeComboBox.Items.IndexOf(searchType);
                if (num >= 0)
                {
                        if (searchTypeComboBox.SelectedIndex != num)
                        {
                                searchTypeComboBox.SelectedIndex = num;
                        }
                }
                else
                {
                        int fallbackIndex = searchTypeComboBox.Items.IndexOf("歌曲");
                        if (fallbackIndex < 0)
                        {
                                fallbackIndex = 0;
                        }
                        if (searchTypeComboBox.Items.Count > 0 && fallbackIndex < searchTypeComboBox.Items.Count)
                        {
                                searchTypeComboBox.SelectedIndex = fallbackIndex;
                        }
                }
                RemoveMixedSearchTypeOptionCore();
        });
}

private void ActivateMixedSearchTypeOption()
{
        ShowMixedSearchTypeOption();
}

        private void UpdateSearchTypeCombo(Action update)
        {
                if (_suppressSearchTypeComboEvents)
                {
                        update();
                        return;
                }
                _suppressSearchTypeComboEvents = true;
                try
                {
                        update();
                }
                finally
                {
                        _suppressSearchTypeComboEvents = false;
                }
        }

        private void ShowMixedSearchTypeOption()
        {
                if (searchTypeComboBox == null)
                {
                        return;
                }
                UpdateSearchTypeCombo(delegate
                {
                        int mixedIndex = searchTypeComboBox.Items.IndexOf(MixedSearchTypeDisplayName);
                        if (mixedIndex < 0)
                        {
                                searchTypeComboBox.Items.Add(MixedSearchTypeDisplayName);
                                mixedIndex = searchTypeComboBox.Items.Count - 1;
                        }
                        _isMixedSearchTypeActive = true;
                        if (mixedIndex >= 0 && searchTypeComboBox.SelectedIndex != mixedIndex)
                        {
                                searchTypeComboBox.SelectedIndex = mixedIndex;
                        }
                });
        }

        private void HideMixedSearchTypeOption()
        {
                UpdateSearchTypeCombo(delegate
                {
                        RemoveMixedSearchTypeOptionCore();
                });
        }

        private void RemoveMixedSearchTypeOptionCore()
        {
                if (searchTypeComboBox == null)
                {
                        return;
                }
                int mixedIndex = searchTypeComboBox.Items.IndexOf(MixedSearchTypeDisplayName);
                if (mixedIndex < 0)
                {
                        return;
                }
                if (searchTypeComboBox.SelectedIndex == mixedIndex)
                {
                        return;
                }
                searchTypeComboBox.Items.RemoveAt(mixedIndex);
        }

	private static List<string> SplitMultiSearchInput(string? rawInput)
	{
		if (string.IsNullOrWhiteSpace(rawInput))
		{
			return new List<string>();
		}
		return (from part in rawInput.Split(MultiUrlSeparators, StringSplitOptions.RemoveEmptyEntries)
			select part.Trim() into part
			where !string.IsNullOrEmpty(part)
			select part).ToList();
	}

	private bool TryParseMultiUrlInput(List<string> segments, out List<NeteaseUrlMatch> matches, out string errorMessage)
	{
		matches = new List<NeteaseUrlMatch>();
		errorMessage = string.Empty;
		if (segments == null || segments.Count == 0)
		{
			return false;
		}
		List<string> list = new List<string>();
		foreach (string segment in segments)
		{
			if (!NeteaseUrlParser.TryParse(segment, out NeteaseUrlMatch match) || match == null)
			{
				list.Add(segment);
			}
			else
			{
				matches.Add(match);
			}
		}
		if (list.Count > 0)
		{
			IEnumerable<string> values = list.Take(5).Select((string value, int index) => $"{checked(index + 1)}. {value}");
			string text = ((list.Count > 5) ? "\n..." : string.Empty);
			errorMessage = L.F($"Could not parse these links:\n{string.Join("\n", values)}{text}");
			matches.Clear();
			return false;
		}
		return matches.Count > 0;
	}

	private string ResolveSearchTypeForMatches(IReadOnlyCollection<NeteaseUrlMatch> matches)
	{
		if (matches == null || matches.Count == 0)
		{
			return "歌曲";
		}
		List<NeteaseUrlType> list = matches.Select((NeteaseUrlMatch m) => m.Type).Distinct().Take(2)
			.ToList();
		if (list.Count > 1)
		{
			return "混合";
		}
		return MapUrlTypeToSearchType(list[0]);
	}

	private void ApplySearchTypeDisplayForMatches(IReadOnlyCollection<NeteaseUrlMatch> matches)
	{
		string text = ResolveSearchTypeForMatches(matches);
		if (string.Equals(text, "混合", StringComparison.OrdinalIgnoreCase))
		{
			ActivateMixedSearchTypeOption();
		}
		else
		{
			EnsureSearchTypeSelection(text);
		}
	}

	private string BuildMixedQueryKey(IEnumerable<NeteaseUrlMatch> matches)
	{
		if (matches == null)
		{
			return string.Empty;
		}
		return string.Join(";", matches.Select((NeteaseUrlMatch m) => $"{m.Type}:{m.ResourceId}"));
	}

	private bool TryParseMixedQueryKey(string? key, out List<NeteaseUrlMatch> matches)
	{
		matches = new List<NeteaseUrlMatch>();
		if (string.IsNullOrWhiteSpace(key))
		{
			return false;
		}
		foreach (string entry in key.Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] parts = entry.Split(':', 2);
			if (parts.Length != 2)
			{
				return false;
			}
			// BuildMixedQueryKey writes enum names; also accept older numeric keys.
			if (!Enum.TryParse<NeteaseUrlType>(parts[0], ignoreCase: true, out var type)
				|| !Enum.IsDefined(typeof(NeteaseUrlType), type) || type == NeteaseUrlType.Unknown
				|| !long.TryParse(parts[1], out long resourceId) || resourceId <= 0)
			{
				return false;
			}
			matches.Add(new NeteaseUrlMatch(type, parts[1], parts[1]));
		}
		return matches.Count > 0;
	}

	private static string GetEntityDisplayName(NeteaseUrlType type) => type switch
	{
		NeteaseUrlType.Playlist => L.T("Playlist"),
		NeteaseUrlType.Album => L.T("Album"),
		NeteaseUrlType.Artist => L.T("Artist"),
		NeteaseUrlType.Podcast => L.T("Podcast"),
		NeteaseUrlType.PodcastEpisode => L.T("Podcast episodes"),
		_ => L.T("Song")
	};

	private async Task<List<SongInfo>> FetchRecentSongsAsync(int limit, CancellationToken cancellationToken = default(CancellationToken))
	{
		return await ExecuteWithRetryAsync(async () => (await _apiClient.GetRecentPlayedSongsAsync(limit)) ?? new List<SongInfo>(), 3, 600, "RecentSongs", cancellationToken);
	}

	private async Task<List<PlaylistInfo>> FetchRecentPlaylistsAsync(int limit, CancellationToken cancellationToken = default(CancellationToken))
	{
		return await ExecuteWithRetryAsync(async () => (await _apiClient.GetRecentPlaylistsAsync(limit)) ?? new List<PlaylistInfo>(), 3, 600, "RecentPlaylists", cancellationToken);
	}

	private async Task<List<AlbumInfo>> FetchRecentAlbumsAsync(int limit, CancellationToken cancellationToken = default(CancellationToken))
	{
		return await ExecuteWithRetryAsync(async () => (await _apiClient.GetRecentAlbumsAsync(limit)) ?? new List<AlbumInfo>(), 3, 600, "RecentAlbums", cancellationToken);
	}

	private async Task<List<PodcastRadioInfo>> FetchRecentPodcastsAsync(int limit, CancellationToken cancellationToken = default(CancellationToken))
	{
		return await ExecuteWithRetryAsync(async () => (await _apiClient.GetRecentPodcastsAsync(limit)) ?? new List<PodcastRadioInfo>(), 3, 600, "RecentPodcasts", cancellationToken);
	}

	private async Task RefreshRecentSummariesAsync(bool forceRefresh, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (!IsUserLoggedIn())
		{
			_recentSongsCache.Clear();
			_recentPlaylistsCache.Clear();
			_recentAlbumsCache.Clear();
			_recentPodcastsCache.Clear();
			_recentPlayCount = 0;
			_recentPlaylistCount = 0;
			_recentAlbumCount = 0;
			_recentPodcastCount = 0;
			_recentSummaryLastUpdatedUtc = DateTime.MinValue;
			_recentSummaryReady = false;
		}
		else
		{
			if (!forceRefresh && !(_recentSummaryLastUpdatedUtc == DateTime.MinValue) && !(DateTime.UtcNow - _recentSummaryLastUpdatedUtc > TimeSpan.FromSeconds(30.0)))
			{
				return;
			}
			Task<List<SongInfo>> songsTask = FetchRecentSongsAsync(300, cancellationToken);
			Task<List<PlaylistInfo>> playlistsTask = FetchRecentPlaylistsAsync(100, cancellationToken);
			Task<List<AlbumInfo>> albumsTask = FetchRecentAlbumsAsync(100, cancellationToken);
			Task<List<PodcastRadioInfo>> podcastsTask = FetchRecentPodcastsAsync(100, cancellationToken);
			try
			{
				_recentSongsCache = await songsTask;
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				Exception ex3 = ex2;
				Debug.WriteLine($"[RecentSummary] 获取最近歌曲失败: {ex3}");
				if (forceRefresh)
				{
					_recentSongsCache = new List<SongInfo>();
				}
			}
			_recentPlayCount = _recentSongsCache.Count;
			try
			{
				_recentPlaylistsCache = await playlistsTask;
			}
			catch (Exception ex)
			{
				Exception ex4 = ex;
				Exception ex5 = ex4;
				Debug.WriteLine($"[RecentSummary] 获取最近歌单失败: {ex5}");
				if (forceRefresh)
				{
					_recentPlaylistsCache = new List<PlaylistInfo>();
				}
			}
			_recentPlaylistCount = _recentPlaylistsCache.Count;
			try
			{
				_recentAlbumsCache = await albumsTask;
			}
			catch (Exception ex)
			{
				Exception ex6 = ex;
				Exception ex7 = ex6;
				Debug.WriteLine($"[RecentSummary] 获取最近专辑失败: {ex7}");
				if (forceRefresh)
				{
					_recentAlbumsCache = new List<AlbumInfo>();
				}
			}
			_recentAlbumCount = _recentAlbumsCache.Count;
			try
			{
				_recentPodcastsCache = await podcastsTask;
			}
			catch (Exception ex)
			{
				Exception ex8 = ex;
				Exception ex9 = ex8;
				Debug.WriteLine($"[RecentSummary] 获取最近播客失败: {ex9}");
				if (forceRefresh)
				{
					_recentPodcastsCache = new List<PodcastRadioInfo>();
				}
			}
			_recentPodcastCount = _recentPodcastsCache.Count;
			_recentSummaryLastUpdatedUtc = DateTime.UtcNow;
			_recentSummaryReady = true;
		}
	}

	private bool IsSameSearchContext(string keyword, string searchType, int page)
	{
		ParseSearchViewSource(_currentViewSource, out var searchType2, out var keyword2, out var page2);
		return string.Equals(keyword2, keyword, StringComparison.OrdinalIgnoreCase) && string.Equals(searchType2, searchType, StringComparison.OrdinalIgnoreCase) && page2 == page;
	}

	private SearchViewData<T> BuildSearchSkeletonViewData<T>(string keyword, string searchType, int page, int startIndex, IReadOnlyList<T> cachedItems)
	{
		return new SearchViewData<T>(new List<T>(), 0, hasMore: false, startIndex);
	}

	private static bool HasSkeletonItems<T>(IReadOnlyCollection<T>? items)
	{
		return items != null && items.Count > 0;
	}

	private string BuildSearchSkeletonStatus(string keyword, int cachedCount, string resourceName)
	{
		return (cachedCount > 0) ? L.F($"Refreshing {resourceName} search results. Cached: {cachedCount}…") : (L.F($"Searching for {keyword}…"));
	}

	private async Task PerformSearch()
	{
		string keyword = searchTextBox.Text.Trim();
		if (string.IsNullOrEmpty(keyword))
		{
			MessageBox.Show(L.T("Enter a search term"), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			searchTextBox.Focus();
			return;
		}
		List<string> multiSegments = SplitMultiSearchInput(keyword);
		List<NeteaseUrlMatch> multiMatches = null;
		bool isMultiUrlSearch = false;
		if (multiSegments.Count > 1)
		{
			if (!TryParseMultiUrlInput(multiSegments, out var parsedMatches, out var parseError))
			{
				MessageBox.Show(parseError, L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				return;
			}
			if (parsedMatches.Count > 1)
			{
				isMultiUrlSearch = true;
				multiMatches = parsedMatches;
			}
		}
		bool singleUrlSearch = false;
		NeteaseUrlMatch parsedUrl = null;
		if (!isMultiUrlSearch)
		{
			singleUrlSearch = NeteaseUrlParser.TryParse(keyword, out parsedUrl);
		}
		bool isUrlSearch = isMultiUrlSearch || singleUrlSearch;
		RecordSearchHistory(keyword);
		string searchType;
		if (isMultiUrlSearch && multiMatches != null)
		{
			searchType = ResolveSearchTypeForMatches(multiMatches);
			ApplySearchTypeDisplayForMatches(multiMatches);
		}
		else if (singleUrlSearch && parsedUrl != null)
		{
			searchType = MapUrlTypeToSearchType(parsedUrl.Type);
			EnsureSearchTypeSelection(searchType);
		}
		else
		{
			searchType = GetSelectedSearchType();
		}
		bool isNewKeyword = !string.Equals(keyword, _lastKeyword, StringComparison.OrdinalIgnoreCase);
		bool isTypeChanged = !string.Equals(searchType, _currentSearchType, StringComparison.OrdinalIgnoreCase);
		bool shouldSaveNavigation = !isUrlSearch && (isNewKeyword || isTypeChanged);
		CancellationTokenSource currentSearchCts = BeginSearchOperation();
		CancellationToken searchToken = currentSearchCts.Token;
		try
		{
			UpdateStatusBar(L.F($"Searching: {keyword}…"));
			_isHomePage = false;
                if (isMultiUrlSearch && multiMatches != null)
                {
                    await HandleMultipleNeteaseUrlSearchAsync(multiMatches, searchToken).ConfigureAwait(continueOnCapturedContext: true);
                    await EnsureListFocusedAfterUrlParseAsync().ConfigureAwait(continueOnCapturedContext: true);
                    _lastKeyword = keyword;
                }
                else if (singleUrlSearch && parsedUrl != null)
                {
                    await HandleNeteaseUrlSearchAsync(parsedUrl, searchToken).ConfigureAwait(continueOnCapturedContext: true);
                    await EnsureListFocusedAfterUrlParseAsync().ConfigureAwait(continueOnCapturedContext: true);
                    _lastKeyword = keyword;
                }
			else
			{
				await ExecuteSearchAsync(keyword, searchType, 1, !shouldSaveNavigation, showEmptyPrompt: true, searchToken).ConfigureAwait(continueOnCapturedContext: true);
			}
		}
		catch (OperationCanceledException) when (searchToken.IsCancellationRequested)
		{
			UpdateStatusBar(L.T("Search canceled"));
		}
		catch (Exception ex2)
		{
			Exception ex3 = ex2;
			Exception ex4 = ex3;
			Debug.WriteLine($"[Search] 执行搜索失败: {ex4}");
			MessageBox.Show(L.F($"Search failed. {ex4.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Search failed"));
		}
		finally
		{
			if (_searchCts == currentSearchCts)
			{
				_searchCts = null;
			}
			currentSearchCts.Dispose();
		}
	}

	private async Task ExecuteSearchAsync(string keyword, string searchType, int page, bool skipSaveNavigation, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		string normalizedSearchType = NormalizeSearchTypeName(searchType);
		if (!skipSaveNavigation)
		{
			SaveNavigationState();
		}
		_lastKeyword = keyword;
		bool autoExpandableItemSearch = normalizedSearchType == "歌曲" || normalizedSearchType == "歌单" || normalizedSearchType == "专辑" || normalizedSearchType == "歌手" || normalizedSearchType == "播客";
		_currentPage = autoExpandableItemSearch ? 1 : Math.Max(1, page);
		_currentSearchType = normalizedSearchType;
		_isHomePage = false;
		_currentMixedQueryKey = null;
		EnsureSearchTypeSelection(normalizedSearchType);
		switch (normalizedSearchType)
		{
		case "歌单":
			await ShowPlaylistSearchResultsAsync(keyword, _currentPage, skipSaveNavigation, showEmptyPrompt, searchToken, pendingFocusIndex).ConfigureAwait(continueOnCapturedContext: true);
			break;
		case "专辑":
			await ShowAlbumSearchResultsAsync(keyword, _currentPage, skipSaveNavigation, showEmptyPrompt, searchToken, pendingFocusIndex).ConfigureAwait(continueOnCapturedContext: true);
			break;
		case "歌手":
			await ShowArtistSearchResultsAsync(keyword, _currentPage, skipSaveNavigation, showEmptyPrompt, searchToken, pendingFocusIndex).ConfigureAwait(continueOnCapturedContext: true);
			break;
		case "播客":
			await ShowPodcastSearchResultsAsync(keyword, _currentPage, skipSaveNavigation, showEmptyPrompt, searchToken, pendingFocusIndex).ConfigureAwait(continueOnCapturedContext: true);
			break;
		default:
			await ShowSongSearchResultsAsync(keyword, _currentPage, skipSaveNavigation, showEmptyPrompt, searchToken, pendingFocusIndex).ConfigureAwait(continueOnCapturedContext: true);
			break;
		}
	}

	private async Task ShowSongSearchResultsAsync(string keyword, int page, bool skipSaveNavigation, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		checked
		{
			int offset = Math.Max(0, (page - 1) * _resultsPerPage);
			string viewSource = $"search:song:{keyword}:page{page}";
			string accessibleName = SearchResultsTitle("歌曲", keyword);
			ViewLoadRequest request = new ViewLoadRequest(viewSource, accessibleName, L.F($"Searching for {keyword}…"), !skipSaveNavigation, (pendingFocusIndex >= 0) ? pendingFocusIndex : 0);
			ViewLoadResult<SearchViewData<SongInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("SearchSong", viewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(keyword, "歌曲", page, offset + 1, _currentSongs));
				}
			}, L.T("Song search canceled")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<SongInfo> skeleton = loadResult.Value;
				string statusText = BuildSearchSkeletonStatus(keyword, skeleton.Items.Count, L.T("Song"));
				_currentPlaylist = null;
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplaySongs(skeleton.Items, showPagination: false, hasNextPage: false, skeleton.StartIndex, preserveSelection: false, viewSource, accessibleName, skipAvailabilityCheck: true);
				}
				UpdateStatusBar(statusText);
				EnrichSongSearchResultsAsync(keyword, page, offset, viewSource, accessibleName, showEmptyPrompt, searchToken, pendingFocusIndex);
			}
		}
	}

	private async Task EnrichSongSearchResultsAsync(string keyword, int page, int offset, string viewSource, string accessibleName, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		await EnrichExpandableSearchResultsAsync(keyword, page, offset, "歌曲", "song", L.T("songs"), "SearchSong", viewSource, accessibleName, showEmptyPrompt, searchToken, pendingFocusIndex, (int pageOffset, CancellationToken ct) => _apiClient.SearchSongsAsync(keyword, _resultsPerPage, pageOffset, ct), delegate(List<SongInfo> items, int startIndex, int focusIndex, bool allowSelection)
		{
			_currentSongs = CloneList(items);
			_currentPlaylist = null;
			PatchSongs(_currentSongs, startIndex, skipAvailabilityCheck: !allowSelection, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: focusIndex, allowSelection: allowSelection);
		}).ConfigureAwait(continueOnCapturedContext: true);
		await EnsureLibraryStateFreshAsync(LibraryEntityType.Songs);
	}

	private async Task ShowPlaylistSearchResultsAsync(string keyword, int page, bool skipSaveNavigation, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		checked
		{
			int offset = Math.Max(0, (page - 1) * _resultsPerPage);
			string viewSource = $"search:playlist:{keyword}:page{page}";
			string accessibleName = SearchResultsTitle("歌单", keyword);
			ViewLoadRequest request = new ViewLoadRequest(viewSource, accessibleName, L.F($"Searching for {keyword}…"), !skipSaveNavigation, (pendingFocusIndex >= 0) ? pendingFocusIndex : 0);
			ViewLoadResult<SearchViewData<PlaylistInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("SearchPlaylist", viewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(keyword, "歌单", page, offset + 1, _currentPlaylists));
				}
			}, L.T("Playlist search canceled")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<PlaylistInfo> skeleton = loadResult.Value;
				string statusText = BuildSearchSkeletonStatus(keyword, skeleton.Items.Count, L.T("Playlist"));
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplayPlaylists(skeleton.Items, preserveSelection: false, viewSource, accessibleName, skeleton.StartIndex);
				}
				UpdateStatusBar(statusText);
				EnrichPlaylistSearchResultsAsync(keyword, page, offset, viewSource, accessibleName, showEmptyPrompt, searchToken, pendingFocusIndex);
			}
		}
	}

	private async Task EnrichPlaylistSearchResultsAsync(string keyword, int page, int offset, string viewSource, string accessibleName, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		await EnrichExpandableSearchResultsAsync(keyword, page, offset, "歌单", "playlist", L.T("items"), "SearchPlaylist", viewSource, accessibleName, showEmptyPrompt, searchToken, pendingFocusIndex, (int pageOffset, CancellationToken ct) => _apiClient.SearchPlaylistsAsync(keyword, _resultsPerPage, pageOffset, ct), delegate(List<PlaylistInfo> items, int startIndex, int focusIndex, bool allowSelection)
		{
			_currentPlaylists = CloneList(items);
			PatchPlaylists(_currentPlaylists, startIndex, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: focusIndex, allowSelection: allowSelection);
		}).ConfigureAwait(continueOnCapturedContext: true);
		await EnsureLibraryStateFreshAsync(LibraryEntityType.Playlists);
	}

	private async Task ShowAlbumSearchResultsAsync(string keyword, int page, bool skipSaveNavigation, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		checked
		{
			int offset = Math.Max(0, (page - 1) * _resultsPerPage);
			string viewSource = $"search:album:{keyword}:page{page}";
			string accessibleName = SearchResultsTitle("专辑", keyword);
			ViewLoadRequest request = new ViewLoadRequest(viewSource, accessibleName, L.F($"Searching for {keyword}…"), !skipSaveNavigation, (pendingFocusIndex >= 0) ? pendingFocusIndex : 0);
			ViewLoadResult<SearchViewData<AlbumInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("SearchAlbum", viewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(keyword, "专辑", page, offset + 1, _currentAlbums));
				}
			}, L.T("Album search canceled")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<AlbumInfo> skeleton = loadResult.Value;
				string statusText = BuildSearchSkeletonStatus(keyword, skeleton.Items.Count, L.T("Album"));
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplayAlbums(skeleton.Items, preserveSelection: false, viewSource, accessibleName, skeleton.StartIndex);
				}
				UpdateStatusBar(statusText);
				EnrichAlbumSearchResultsAsync(keyword, page, offset, viewSource, accessibleName, showEmptyPrompt, searchToken, pendingFocusIndex);
			}
		}
	}

	private async Task EnrichAlbumSearchResultsAsync(string keyword, int page, int offset, string viewSource, string accessibleName, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		await EnrichExpandableSearchResultsAsync(keyword, page, offset, "专辑", "album", L.T("albums"), "SearchAlbum", viewSource, accessibleName, showEmptyPrompt, searchToken, pendingFocusIndex, (int pageOffset, CancellationToken ct) => _apiClient.SearchAlbumsAsync(keyword, _resultsPerPage, pageOffset, ct), delegate(List<AlbumInfo> items, int startIndex, int focusIndex, bool allowSelection)
		{
			_currentAlbums = CloneList(items);
			PatchAlbums(_currentAlbums, startIndex, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: focusIndex, allowSelection: allowSelection);
		}).ConfigureAwait(continueOnCapturedContext: true);
		await EnsureLibraryStateFreshAsync(LibraryEntityType.Albums);
	}

	private async Task ShowArtistSearchResultsAsync(string keyword, int page, bool skipSaveNavigation, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		checked
		{
			int offset = Math.Max(0, (page - 1) * _resultsPerPage);
			string viewSource = $"search:artist:{keyword}:page{page}";
			string accessibleName = SearchResultsTitle("歌手", keyword);
			ViewLoadRequest request = new ViewLoadRequest(viewSource, accessibleName, L.F($"Searching for {keyword}…"), !skipSaveNavigation, (pendingFocusIndex >= 0) ? pendingFocusIndex : 0);
			ViewLoadResult<SearchViewData<ArtistInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("SearchArtist", viewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(keyword, "歌手", page, offset + 1, _currentArtists));
				}
			}, L.T("Artist search canceled")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<ArtistInfo> skeleton = loadResult.Value;
				string statusText = BuildSearchSkeletonStatus(keyword, skeleton.Items.Count, L.T("Artist"));
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplayArtists(skeleton.Items, showPagination: false, hasNextPage: false, skeleton.StartIndex, preserveSelection: false, viewSource, accessibleName);
				}
				UpdateStatusBar(statusText);
				EnrichArtistSearchResultsAsync(keyword, page, offset, viewSource, accessibleName, showEmptyPrompt, searchToken, pendingFocusIndex);
			}
		}
	}

	private async Task EnrichArtistSearchResultsAsync(string keyword, int page, int offset, string viewSource, string accessibleName, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		await EnrichExpandableSearchResultsAsync(keyword, page, offset, "歌手", "artist", L.T("artists"), "SearchArtist", viewSource, accessibleName, showEmptyPrompt, searchToken, pendingFocusIndex, (int pageOffset, CancellationToken ct) => _apiClient.SearchArtistsAsync(keyword, _resultsPerPage, pageOffset, ct), delegate(List<ArtistInfo> items, int startIndex, int focusIndex, bool allowSelection)
		{
			_currentArtists = CloneList(items);
			PatchArtists(_currentArtists, startIndex, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: focusIndex, allowSelection: allowSelection, refreshArtistDetails: allowSelection);
		}).ConfigureAwait(continueOnCapturedContext: true);
		await EnsureLibraryStateFreshAsync(LibraryEntityType.Artists);
	}

	private async Task ShowPodcastSearchResultsAsync(string keyword, int page, bool skipSaveNavigation, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		checked
		{
			int offset = Math.Max(0, (page - 1) * _resultsPerPage);
			string viewSource = $"search:podcast:{keyword}:page{page}";
			string accessibleName = SearchResultsTitle("播客", keyword);
			ViewLoadRequest request = new ViewLoadRequest(viewSource, accessibleName, L.F($"Searching for {keyword}…"), !skipSaveNavigation, (pendingFocusIndex >= 0) ? pendingFocusIndex : 0);
			ViewLoadResult<SearchViewData<PodcastRadioInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("SearchPodcast", viewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(keyword, "播客", page, offset + 1, _currentPodcasts));
				}
			}, L.T("Podcast search canceled")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<PodcastRadioInfo> skeleton = loadResult.Value;
				string statusText = BuildSearchSkeletonStatus(keyword, skeleton.Items.Count, L.T("Podcast"));
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplayPodcasts(skeleton.Items, showPagination: false, hasNextPage: false, skeleton.StartIndex, preserveSelection: false, viewSource, accessibleName);
				}
				UpdateStatusBar(statusText);
				EnrichPodcastSearchResultsAsync(keyword, page, offset, viewSource, accessibleName, showEmptyPrompt, searchToken, pendingFocusIndex);
			}
		}
	}

	private async Task EnrichPodcastSearchResultsAsync(string keyword, int page, int offset, string viewSource, string accessibleName, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex = -1)
	{
		await EnrichExpandableSearchResultsAsync(keyword, page, offset, "播客", "podcast", L.T("items"), "SearchPodcast", viewSource, accessibleName, showEmptyPrompt, searchToken, pendingFocusIndex, (int pageOffset, CancellationToken ct) => _apiClient.SearchPodcastsAsync(keyword, _resultsPerPage, pageOffset, ct), delegate(List<PodcastRadioInfo> items, int startIndex, int focusIndex, bool allowSelection)
		{
			_currentPodcasts = CloneList(items);
			PatchPodcasts(_currentPodcasts, startIndex, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: focusIndex, allowSelection: allowSelection);
		}).ConfigureAwait(continueOnCapturedContext: true);
		await EnsureLibraryStateFreshAsync(LibraryEntityType.Podcasts);
	}

	private async Task EnrichExpandableSearchResultsAsync<T>(string keyword, int page, int offset, string typeName, string cacheType, string unit, string workScopeName, string viewSource, string accessibleName, bool showEmptyPrompt, CancellationToken searchToken, int pendingFocusIndex, Func<int, CancellationToken, Task<SearchResult<T>>> fetchPageAsync, Action<List<T>, int, int, bool> applyResults)
	{
		CancellationToken viewToken = GetCurrentViewContentToken();
		checked
		{
			using (TrackListPopulation())
			using (WorkScopes.BeginEnrichment(workScopeName, viewSource))
			{
				CancellationTokenSource linkedCts = null;
				CancellationToken effectiveToken = LinkCancellationTokens(viewToken, searchToken, out linkedCts);
				try
				{
					List<T> allItems = new List<T>();
					int currentOffset = Math.Max(0, offset);
					int startIndex = currentOffset + 1;
					int totalCount = 0;
					bool hasMore = true;
					bool firstPage = true;
					bool firstApplied = false;
					int safety = 0;
					while (hasMore && safety < 200)
					{
						int fetchOffset = currentOffset;
						SearchResult<T> searchResult = await FetchWithRetryUntilCancel((CancellationToken ct) => fetchPageAsync(fetchOffset, ct), $"search:{cacheType}:{keyword}:offset{fetchOffset}", effectiveToken, delegate(int attempt, Exception _)
						{
							SafeInvoke(delegate
							{
								UpdateStatusBar(L.F($"{Forms.SearchTypeComboBox.DisplayName(typeName)} search failed. Retrying (attempt {attempt})…"));
							});
						}).ConfigureAwait(continueOnCapturedContext: true);
						List<T> pageItems = searchResult?.Items ?? new List<T>();
						totalCount = Math.Max(totalCount, searchResult?.TotalCount ?? (currentOffset + pageItems.Count));
						hasMore = searchResult?.HasMore ?? false;
						if (firstPage)
						{
							firstPage = false;
							string paginationKey = BuildSearchPaginationKey(keyword, typeName);
							if (TryHandlePaginationEmptyResult(paginationKey, currentOffset, _resultsPerPage, totalCount, pageItems.Count, hasMore, viewSource, accessibleName))
							{
								return;
							}
						}
						if (effectiveToken.IsCancellationRequested)
						{
							return;
						}
						if (pageItems.Count == 0)
						{
							break;
						}
						allItems.AddRange(pageItems);
						await ExecuteOnUiThreadAsync(delegate
						{
							if (!ShouldAbortViewRender(viewToken, $"搜索{Forms.SearchTypeComboBox.DisplayName(typeName)}"))
							{
								_currentPage = Math.Max(1, page);
								_maxPage = 1;
								_hasNextSearchPage = false;
								applyResults(allItems, startIndex, firstApplied ? -1 : pendingFocusIndex, !firstApplied);
								if (!firstApplied)
								{
									FocusListAfterEnrich(pendingFocusIndex, viewSource);
								}
								UpdateStatusBar(BuildExpandableSearchStatus(typeName, allItems.Count, totalCount, hasMore, unit));
							}
						}).ConfigureAwait(continueOnCapturedContext: false);
						firstApplied = true;
						if (!hasMore)
						{
							break;
						}
						int nextOffset = Math.Max(currentOffset + _resultsPerPage, currentOffset + pageItems.Count);
						if (nextOffset <= currentOffset)
						{
							break;
						}
						currentOffset = nextOffset;
						safety++;
					}
					if (!firstApplied)
					{
						await ExecuteOnUiThreadAsync(delegate
						{
							if (!ShouldAbortViewRender(viewToken, $"搜索{Forms.SearchTypeComboBox.DisplayName(typeName)}"))
							{
								_currentPage = Math.Max(1, page);
								_maxPage = 1;
								_hasNextSearchPage = false;
								applyResults(allItems, startIndex, pendingFocusIndex, true);
								UpdateStatusBar(L.T("No results found"));
								if (showEmptyPrompt)
								{
									MessageBox.Show(L.F($"No results in {Forms.SearchTypeComboBox.DisplayName(typeName)} for “{keyword}”."), L.T("Search results"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
								}
							}
						}).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
				catch (Exception ex)
				{
					Exception ex2 = ex;
					string paginationKey = BuildSearchPaginationKey(keyword, typeName);
					if (TryHandlePaginationOffsetError(ex2, paginationKey, offset, _resultsPerPage, viewSource, accessibleName))
					{
						return;
					}
					if (TryHandleOperationCancelled(ex2, L.F($"{Forms.SearchTypeComboBox.DisplayName(typeName)} search canceled")))
					{
						return;
					}
					Debug.WriteLine($"[Search] 搜索{Forms.SearchTypeComboBox.DisplayName(typeName)}失败: {ex2}");
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(viewToken, $"搜索{Forms.SearchTypeComboBox.DisplayName(typeName)}"))
						{
							MessageBox.Show(L.F($"{Forms.SearchTypeComboBox.DisplayName(typeName)} search failed. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
							UpdateStatusBar(L.F($"{Forms.SearchTypeComboBox.DisplayName(typeName)} search failed"));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
				}
				finally
				{
					linkedCts?.Dispose();
				}
			}
		}
	}

	private static string BuildExpandableSearchStatus(string typeName, int loadedCount, int totalCount, bool hasMore, string unit)
	{
		int safeLoaded = Math.Max(0, loadedCount);
		int safeTotal = Math.Max(0, totalCount);
		if (hasMore)
		{
			if (safeTotal > 0)
			{
				return L.F($"{Forms.SearchTypeComboBox.DisplayName(typeName)} search: {safeLoaded} of {safeTotal} {unit} loaded. Loading more…");
			}
			return L.F($"{Forms.SearchTypeComboBox.DisplayName(typeName)} search: {safeLoaded} {unit} loaded. Loading more…");
		}
		int finalCount = (safeTotal > 0) ? Math.Max(safeLoaded, safeTotal) : safeLoaded;
		return L.F($"{Forms.SearchTypeComboBox.DisplayName(typeName)} search complete. Total: {finalCount} {unit}");
	}

	private async Task HandleNeteaseUrlSearchAsync(NeteaseUrlMatch match, CancellationToken cancellationToken)
	{
		switch (match.Type)
		{
		case NeteaseUrlType.Song:
			await HandleSongUrlAsync(match, cancellationToken);
			UpdateStatusBar(L.T("Song located"));
			break;
		case NeteaseUrlType.Playlist:
			await HandlePlaylistUrlAsync(match, cancellationToken);
			break;
		case NeteaseUrlType.Album:
			await HandleAlbumUrlAsync(match, cancellationToken);
			break;
		case NeteaseUrlType.Artist:
			await HandleArtistUrlAsync(match, cancellationToken);
			break;
		case NeteaseUrlType.Podcast:
			await HandlePodcastUrlAsync(match, cancellationToken);
			break;
		case NeteaseUrlType.PodcastEpisode:
			await HandlePodcastEpisodeUrlAsync(match, cancellationToken);
			break;
		default:
			MessageBox.Show(L.T("This link type is not supported yet."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			UpdateStatusBar(L.T("Unsupported link type"));
			break;
		}
	}

	private async Task HandleSongUrlAsync(NeteaseUrlMatch match, CancellationToken cancellationToken)
	{
		if (TryValidateNeteaseResourceId(match.ResourceId, L.T("Song"), out var parsedSongId))
		{
			string resolvedSongId = parsedSongId.ToString();
			List<SongInfo> songs = await _apiClient.GetSongDetailAsync(new string[1] { resolvedSongId }, cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			SongInfo song = songs?.FirstOrDefault();
			if (song == null)
			{
				MessageBox.Show(L.T("Could not find the song at this link."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				UpdateStatusBar(L.T("Song not found"));
			}
			else
			{
				DisplaySongFromUrl(song, resolvedSongId, skipSave: false);
			}
		}
	}

	private async Task<bool> LoadSongFromUrlAsync(string songId, bool skipSave = false)
	{
		if (string.IsNullOrWhiteSpace(songId))
		{
			Debug.WriteLine("[Navigation] 无法加载歌曲视图，缺少歌曲ID");
			return false;
		}
		try
		{
			SongInfo song = (await _apiClient.GetSongDetailAsync(new string[1] { songId }))?.FirstOrDefault();
			if (song == null)
			{
				MessageBox.Show(L.T("Could not find the song at this link."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				UpdateStatusBar(L.T("Song not found"));
				return false;
			}
			return DisplaySongFromUrl(song, songId, skipSave);
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"[Navigation] 加载歌曲失败: {ex}");
			MessageBox.Show(L.F($"Could not load the song. {ex.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not load song"));
			return false;
		}
	}

	private bool DisplaySongFromUrl(SongInfo song, string? fallbackSongId, bool skipSave)
	{
		if (song == null)
		{
			return false;
		}
		string text = ((!string.IsNullOrWhiteSpace(song.Id)) ? song.Id : (fallbackSongId ?? string.Empty));
		if (string.IsNullOrWhiteSpace(text))
		{
			MessageBox.Show(L.T("Cannot display the song without a valid ID."), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			return false;
		}
		if (!skipSave)
		{
			SaveNavigationState();
		}
		_isHomePage = false;
		_currentSongs = new List<SongInfo> { song };
		_currentPlaylist = null;
		_currentPage = 1;
		_maxPage = 1;
		_hasNextSearchPage = false;
		string viewSource = (_currentViewSource = "url:song:" + text);
		string accessibleName = (string.IsNullOrWhiteSpace(song.Name) ? (L.F($"Track: {text}")) : (L.F($"Track: {song.Name}")));
		DisplaySongs(_currentSongs, showPagination: false, hasNextPage: false, 1, preserveSelection: false, viewSource, accessibleName);
		FocusListAfterEnrich(0, viewSource);
		return true;
	}

	private async Task HandlePlaylistUrlAsync(NeteaseUrlMatch match, CancellationToken cancellationToken)
	{
		if (TryValidateNeteaseResourceId(match.ResourceId, L.T("Playlist"), out var parsedPlaylistId))
		{
			await LoadPlaylistById(parsedPlaylistId.ToString());
			FocusListAfterEnrich(0, "playlist:" + parsedPlaylistId);
		}
	}

	private async Task HandleAlbumUrlAsync(NeteaseUrlMatch match, CancellationToken cancellationToken)
	{
		if (TryValidateNeteaseResourceId(match.ResourceId, L.T("Album"), out var parsedAlbumId))
		{
			await LoadAlbumById(parsedAlbumId.ToString());
			FocusListAfterEnrich(0, "album:" + parsedAlbumId);
		}
	}

	private async Task HandleArtistUrlAsync(NeteaseUrlMatch match, CancellationToken cancellationToken)
	{
		if (TryValidateNeteaseResourceId(match.ResourceId, L.T("Artist"), out var artistId))
		{
			ArtistInfo artist = new ArtistInfo
			{
				Id = artistId,
				Name = L.F($"Artist {artistId}")
			};
			await OpenArtistAsync(artist);
		}
	}

	private async Task HandlePodcastUrlAsync(NeteaseUrlMatch match, CancellationToken cancellationToken)
	{
		if (TryValidateNeteaseResourceId(match.ResourceId, L.T("Podcast"), out var podcastId))
		{
			PodcastRadioInfo podcast = await _apiClient.GetPodcastRadioDetailAsync(podcastId, cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			if (podcast == null)
			{
				MessageBox.Show(L.T("Could not find this podcast."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				UpdateStatusBar(L.T("Podcast not found"));
			}
			else
			{
				await OpenPodcastRadioAsync(podcast);
				string podcastViewSource = "podcast:" + podcastId + ":offset0";
				if (_podcastSortState.CurrentOption)
				{
					podcastViewSource += ":asc1";
				}
				FocusListAfterEnrich(0, podcastViewSource);
			}
		}
	}

	private async Task HandlePodcastEpisodeUrlAsync(NeteaseUrlMatch match, CancellationToken cancellationToken)
	{
		if (TryValidateNeteaseResourceId(match.ResourceId, L.T("Podcast episodes"), out var programId))
		{
			PodcastEpisodeInfo episode = await _apiClient.GetPodcastEpisodeDetailAsync(programId, cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			if (episode == null)
			{
				MessageBox.Show(L.T("Could not find this podcast episode."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				UpdateStatusBar(L.T("Podcast episode not found"));
			}
			else if (episode.Song != null)
			{
				await PlaySong(episode.Song);
			}
			else
			{
				MessageBox.Show(L.T("No playable audio is available for this episode."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				UpdateStatusBar(L.T("Cannot play podcast episode"));
			}
		}
	}

	private async Task HandleMultipleNeteaseUrlSearchAsync(List<NeteaseUrlMatch> matches, CancellationToken cancellationToken, bool skipSave = false, string? mixedQueryKeyOverride = null)
	{
		if (matches == null || matches.Count == 0)
		{
			return;
		}
		List<NormalizedUrlMatch> normalizedMatches = new List<NormalizedUrlMatch>();
		List<string> parseFailures = new List<string>();
		foreach (NeteaseUrlMatch match in matches)
		{
			string entityName = GetEntityDisplayName(match.Type);
			if (!TryValidateNeteaseResourceId(match.ResourceId, entityName, out var parsedId))
			{
				parseFailures.Add(L.F($"{entityName} ({match.ResourceId})"));
			}
			else
			{
				normalizedMatches.Add(new NormalizedUrlMatch(match.Type, entityName, parsedId));
			}
		}
		if (normalizedMatches.Count == 0)
		{
			string failureMessage = ((parseFailures.Count > 0) ? (L.F($"Could not parse these links:\n{string.Join("\n", parseFailures.Take(5))}")) : L.T("No valid links were found."));
			MessageBox.Show(failureMessage, L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			UpdateStatusBar(L.T("Could not parse links"));
			return;
		}
		if (!skipSave)
		{
			SaveNavigationState();
		}
		ApplySearchTypeDisplayForMatches(matches);
		List<NeteaseUrlMatch> normalizedForKey = normalizedMatches.Select((NormalizedUrlMatch n) => new NeteaseUrlMatch(n.Type, n.IdText, n.IdText)).ToList();
		string targetMixedKey = mixedQueryKeyOverride ?? BuildMixedQueryKey(normalizedForKey);
		string viewSource = "url:mixed:" + targetMixedKey;
		ViewLoadRequest request = new ViewLoadRequest(viewSource, L.T("Results"), L.T("Resolving links…"), !skipSave);
		ViewLoadResult<MultiUrlViewData?> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken viewToken)
		{
			CancellationTokenSource linkedCts = null;
			CancellationToken effectiveToken = LinkCancellationTokens(viewToken, cancellationToken, out linkedCts);
			try
			{
				return await BuildMultiUrlViewDataAsync(normalizedMatches, parseFailures, effectiveToken).ConfigureAwait(continueOnCapturedContext: true);
			}
			finally
			{
				linkedCts?.Dispose();
			}
		}, L.T("Link resolution canceled")).ConfigureAwait(continueOnCapturedContext: true);
		if (loadResult.IsCanceled)
		{
			return;
		}
		MultiUrlViewData data = loadResult.Value;
		object obj;
		if (data == null || data.Items.Count == 0)
		{
			if (data != null)
			{
				List<string> failures = data.Failures;
				if (failures != null && failures.Count > 0)
				{
					obj = L.F($"No results could be loaded.\n{string.Join("\n", data.Failures.Take(5))}");
					goto IL_042c;
				}
			}
			obj = L.T("No results could be loaded.");
			goto IL_042c;
		}
		_currentMixedQueryKey = targetMixedKey;
		foreach (SongInfo song in data.AggregatedSongs)
		{
			if (song != null)
			{
				song.ViewSource = viewSource;
			}
		}
		foreach (ListItemInfo item in data.Items)
		{
			if (item?.Song != null)
			{
				item.Song.ViewSource = viewSource;
			}
			else if (item?.PodcastEpisode?.Song != null)
			{
				item.PodcastEpisode.Song.ViewSource = viewSource;
			}
		}
		DisplayListItems(data.Items, viewSource, L.T("Results"));
		_currentSongs.Clear();
		if (data.AggregatedSongs.Count > 0)
		{
			_currentSongs.AddRange(data.AggregatedSongs);
		}
		UpdateStatusBar(L.F($"Link results loaded: {data.Items.Count}"));
		if (data.Failures.Count > 0)
		{
			IEnumerable<string> preview = data.Failures.Take(5);
			MessageBox.Show(string.Concat(L.T("Some links could not be loaded:\n"), str2: (data.Failures.Count > 5) ? "\n..." : string.Empty, str1: string.Join("\n", preview)), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
		}
		FocusListAfterEnrich(0, viewSource);
		return;
		IL_042c:
		string failureMessage2 = (string)obj;
		MessageBox.Show(failureMessage2, L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
		UpdateStatusBar(L.T("Could not load links"));
	}

	private async Task<MultiUrlViewData?> BuildMultiUrlViewDataAsync(List<NormalizedUrlMatch> normalizedMatches, List<string> initialFailures, CancellationToken cancellationToken)
	{
		List<ListItemInfo> listItems = new List<ListItemInfo>();
		List<SongInfo> aggregatedSongs = new List<SongInfo>();
		Dictionary<string, PlaylistInfo> playlistCache = new Dictionary<string, PlaylistInfo>(StringComparer.OrdinalIgnoreCase);
		Dictionary<string, AlbumInfo> albumCache = new Dictionary<string, AlbumInfo>(StringComparer.OrdinalIgnoreCase);
		Dictionary<long, ArtistInfo> artistCache = new Dictionary<long, ArtistInfo>();
		List<string> failures = new List<string>(initialFailures);
		Dictionary<string, SongInfo> songMap = null;
		List<string> songIds = normalizedMatches.Where(delegate(NormalizedUrlMatch n)
		{
			NormalizedUrlMatch normalizedUrlMatch = n;
			return normalizedUrlMatch.Type == NeteaseUrlType.Song;
		}).Select(delegate(NormalizedUrlMatch n)
		{
			NormalizedUrlMatch normalizedUrlMatch = n;
			return normalizedUrlMatch.IdText;
		}).Distinct<string>(StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (songIds.Count > 0)
		{
			List<SongInfo> songDetails = await _apiClient.GetSongDetailAsync(songIds.ToArray(), cancellationToken).ConfigureAwait(continueOnCapturedContext: true);
			cancellationToken.ThrowIfCancellationRequested();
			if (songDetails != null)
			{
				songMap = songDetails.Where((SongInfo s) => !string.IsNullOrWhiteSpace(s.Id)).GroupBy<SongInfo, string>((SongInfo s) => s.Id, StringComparer.OrdinalIgnoreCase).ToDictionary<IGrouping<string, SongInfo>, string, SongInfo>((IGrouping<string, SongInfo> g) => g.Key, (IGrouping<string, SongInfo> g) => g.First(), StringComparer.OrdinalIgnoreCase);
			}
		}
		foreach (NormalizedUrlMatch normalized in normalizedMatches)
		{
			cancellationToken.ThrowIfCancellationRequested();
			SongInfo song;
			PlaylistInfo playlist;
			AlbumInfo album;
			ArtistInfo artist;
			switch (normalized.Type)
			{
			case NeteaseUrlType.Song:
				if (songMap != null && songMap.TryGetValue(normalized.IdText, out song) && song != null)
				{
					listItems.Add(new ListItemInfo
					{
						Type = ListItemType.Song,
						Song = song
					});
					aggregatedSongs.Add(song);
				}
				else
				{
					failures.Add(L.F($"{normalized.EntityName} ({normalized.IdText})"));
				}
				break;
			case NeteaseUrlType.Playlist:
				if (!playlistCache.TryGetValue(normalized.IdText, out playlist) || playlist == null)
				{
					playlist = await _apiClient.GetPlaylistDetailAsync(normalized.IdText).ConfigureAwait(continueOnCapturedContext: true);
					cancellationToken.ThrowIfCancellationRequested();
					if (playlist != null)
					{
						playlistCache[normalized.IdText] = playlist;
					}
				}
				if (playlist != null)
				{
					listItems.Add(new ListItemInfo
					{
						Type = ListItemType.Playlist,
						Playlist = playlist
					});
				}
				else
				{
					failures.Add(L.F($"{normalized.EntityName} ({normalized.IdText})"));
				}
				break;
			case NeteaseUrlType.Album:
				if (!albumCache.TryGetValue(normalized.IdText, out album) || album == null)
				{
					album = await _apiClient.GetAlbumDetailAsync(normalized.IdText, cancellationToken).ConfigureAwait(continueOnCapturedContext: true);
					cancellationToken.ThrowIfCancellationRequested();
					if (album != null)
					{
						albumCache[normalized.IdText] = album;
					}
				}
				if (album != null)
				{
					listItems.Add(new ListItemInfo
					{
						Type = ListItemType.Album,
						Album = album
					});
				}
				else
				{
					failures.Add(L.F($"{normalized.EntityName} ({normalized.IdText})"));
				}
				break;
			case NeteaseUrlType.Artist:
				if (!artistCache.TryGetValue(normalized.NumericId, out artist) || artist == null)
				{
					ArtistDetail detail = await _apiClient.GetArtistDetailAsync(normalized.NumericId).ConfigureAwait(continueOnCapturedContext: true);
					cancellationToken.ThrowIfCancellationRequested();
					if (detail != null)
					{
						artist = new ArtistInfo
						{
							Id = normalized.NumericId,
							Name = (string.IsNullOrWhiteSpace(detail.Name) ? L.F($"Artist {normalized.NumericId}") : detail.Name)
						};
						ApplyArtistDetailToArtist(artist, detail);
						artistCache[normalized.NumericId] = artist;
					}
				}
				if (artist != null)
				{
					listItems.Add(new ListItemInfo
					{
						Type = ListItemType.Artist,
						Artist = artist
					});
				}
				else
				{
					failures.Add(L.F($"{normalized.EntityName} ({normalized.IdText})"));
				}
				break;
			case NeteaseUrlType.Podcast:
			{
				PodcastRadioInfo podcastDetail = await _apiClient.GetPodcastRadioDetailAsync(normalized.NumericId, cancellationToken).ConfigureAwait(continueOnCapturedContext: true);
				cancellationToken.ThrowIfCancellationRequested();
				if (podcastDetail != null)
				{
					listItems.Add(new ListItemInfo
					{
						Type = ListItemType.Podcast,
						Podcast = podcastDetail
					});
				}
				else
				{
					failures.Add(L.F($"{normalized.EntityName} ({normalized.IdText})"));
				}
				break;
			}
			case NeteaseUrlType.PodcastEpisode:
			{
				PodcastEpisodeInfo episodeDetail = await _apiClient.GetPodcastEpisodeDetailAsync(normalized.NumericId, cancellationToken).ConfigureAwait(continueOnCapturedContext: true);
				cancellationToken.ThrowIfCancellationRequested();
				if (episodeDetail != null)
				{
					listItems.Add(new ListItemInfo
					{
						Type = ListItemType.PodcastEpisode,
						PodcastEpisode = episodeDetail
					});
					if (episodeDetail.Song != null)
					{
						aggregatedSongs.Add(episodeDetail.Song);
					}
				}
				else
				{
					failures.Add(L.F($"{normalized.EntityName} ({normalized.IdText})"));
				}
				break;
			}
			default:
				failures.Add(L.F($"{normalized.EntityName} ({normalized.IdText})"));
				break;
			}
			song = null;
			playlist = null;
			album = null;
			artist = null;
		}
		return new MultiUrlViewData(listItems, aggregatedSongs, failures);
	}

	private async Task<bool> RestoreMixedUrlStateAsync(string mixedQueryKey)
	{
		if (!TryParseMixedQueryKey(mixedQueryKey, out var matches) || matches.Count == 0)
		{
			MessageBox.Show(L.T("Could not restore mixed link results."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return false;
		}
		await HandleMultipleNeteaseUrlSearchAsync(matches, CancellationToken.None, skipSave: true, mixedQueryKey);
		return true;
	}

	private string MapUrlTypeToSearchType(NeteaseUrlType type)
	{
		switch (type)
		{
		case NeteaseUrlType.Playlist:
			return "歌单";
		case NeteaseUrlType.Album:
			return "专辑";
		case NeteaseUrlType.Artist:
			return "歌手";
		case NeteaseUrlType.Podcast:
		case NeteaseUrlType.PodcastEpisode:
			return "播客";
		default:
			return "歌曲";
		}
	}

	private bool TryValidateNeteaseResourceId(string? resourceId, string entityName, out long parsedId)
	{
		parsedId = 0L;
		if (string.IsNullOrWhiteSpace(resourceId) || !long.TryParse(resourceId, out parsedId) || parsedId <= 0)
		{
			MessageBox.Show(L.F($"Invalid link format for {entityName}."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			UpdateStatusBar(L.F($"Cannot parse the link for {entityName}"));
			return false;
		}
		return true;
	}
}
}
