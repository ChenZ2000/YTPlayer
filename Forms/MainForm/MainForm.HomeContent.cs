#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using YTPlayer.Core;
using YTPlayer.Forms;
using YTPlayer.Models;
using YTPlayer.Utils;
#pragma warning disable CS0219, CS8600, CS8601, CS8602, CS8603, CS8604, CS8618, CS8622, CS8625, CS8632, CS4014

namespace YTPlayer
{
public partial class MainForm
{
	private async Task<bool> LoadHomePageAsync(bool skipSave = false, bool showErrorDialog = true, bool isInitialLoad = false, CancellationToken cancellationToken = default(CancellationToken))
	{
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (!skipSave)
			{
				_navigationHistory.Clear();
				Debug.WriteLine("[Navigation] 加载主页，清空导航历史");
			}
			ViewLoadRequest request = new ViewLoadRequest("homepage", L.T("Home"), L.T("Loading home page…"), !skipSave);
			ViewLoadResult<HomePageViewData?> loadResult = await RunViewLoadAsync(request, delegate(CancellationToken viewToken)
			{
				CancellationTokenSource linkedCts = null;
				CancellationToken cancellationToken2 = LinkCancellationTokens(viewToken, cancellationToken, out linkedCts);
				try
				{
					cancellationToken2.ThrowIfCancellationRequested();
					return Task.FromResult(BuildHomePageSkeletonViewData());
				}
				finally
				{
					linkedCts?.Dispose();
				}
			}, L.T("Canceled loading the home page")).ConfigureAwait(continueOnCapturedContext: true);
			if (loadResult.IsCanceled)
			{
				return false;
			}
			HomePageViewData data = loadResult.Value ?? BuildHomePageSkeletonViewData();
			DisplayListItems(data.Items, "homepage", L.T("Home"));
			_currentSongs.Clear();
			_currentPlaylists.Clear();
			_currentAlbums.Clear();
			_currentPlaylist = null;
			_isHomePage = true;
			UpdateStatusBar(data.StatusText);
			EnrichHomePageAsync(isInitialLoad, cancellationToken);
			if (isInitialLoad)
			{
				_initialHomeLoadCompleted = true;
			}
			return true;
		}
		catch (OperationCanceledException)
		{
			UpdateStatusBar(L.T("Canceled loading the home page"));
			return false;
		}
		catch (Exception ex2)
		{
			Exception ex3 = ex2;
			Exception ex4 = ex3;
			Debug.WriteLine($"[HomePage] 加载失败: {ex4}");
			if (showErrorDialog)
			{
				MessageBox.Show(L.F($"Could not load the home page. {ex4.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			}
			UpdateStatusBar(L.T("Could not load home page"));
			return false;
		}
	}

	private async Task<HomePageViewData> BuildHomePageEnrichedViewDataAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		List<ListItemInfo> homeItems = new List<ListItemInfo>();
		bool isLoggedIn = _accountState?.IsLoggedIn ?? false;
		int userPlaylistCount = 0;
		int userAlbumCount = 0;
		int artistFavoritesCount = 0;
		int podcastFavoritesCount = 0;
		PlaylistInfo likedPlaylist = null;
		int playlistCategoryCount = _homePlaylistCategoryPresets.Length;
		int artistCategoryTypeCount = ArtistMetadataHelper.GetTypeOptions().Count;
		int albumCategoryTypeCount = ArtistMetadataHelper.GetNewAlbumPeriodOptions().Count;
		Task<List<PlaylistInfo>> toplistTask = _apiClient.GetToplistAsync();
		Task<List<AlbumInfo>> newAlbumsTask = _apiClient.GetNewAlbumsAsync();
		int toplistCount = 0;
		int newAlbumCount = 0;
		int dailyRecommendSongCount = 0;
		int dailyRecommendPlaylistCount = 0;
		int personalizedPlaylistCount = 0;
		int personalizedSongCount = 0;
		int podcastCategoryCount = 0;
		int highQualityCount = 0;
		Task<int> highQualityCountTask = null;
		Task<List<PodcastCategoryInfo>> podcastCategoriesTask = _apiClient.GetPodcastCategoriesAsync(cancellationToken);
		Task<(List<SongInfo> Songs, List<PlaylistInfo> Playlists)> dailyRecommendTask = null;
		Task<(List<PlaylistInfo> Playlists, List<SongInfo> Songs)> personalizedTask = null;
		if (IsHighQualityCountFresh() && _homeCachedHighQualityCount.HasValue)
		{
			highQualityCount = _homeCachedHighQualityCount.Value;
		}
		else
		{
			highQualityCountTask = FetchHighQualityPlaylistsCountAsync(cancellationToken);
		}
		if (isLoggedIn)
		{
			dailyRecommendTask = FetchDailyRecommendBundleAsync(cancellationToken);
			personalizedTask = FetchPersonalizedBundleAsync(cancellationToken);
		}
		checked
		{
			if (isLoggedIn)
			{
				try
				{
					UserAccountInfo userInfo = await _apiClient.GetUserAccountAsync();
					ThrowIfHomeLoadCancelled();
					if (userInfo != null && userInfo.UserId > 0)
					{
						_loggedInUserId = userInfo.UserId;
						var (summaryLikedPlaylist, summaryPlaylistCount) = await FetchUserPlaylistSummaryAsync(userInfo.UserId, cancellationToken);
						ThrowIfHomeLoadCancelled();
						likedPlaylist = summaryLikedPlaylist;
						userPlaylistCount = summaryPlaylistCount;
						try
						{
							int albumCount = (await _apiClient.GetUserAlbumsAsync(1)).Item2;
							ThrowIfHomeLoadCancelled();
							userAlbumCount = albumCount;
						}
						catch (Exception ex)
						{
							Debug.WriteLine("[HomePage] 获取收藏专辑数量失败: " + ex.Message);
						}
						try
						{
							SearchResult<ArtistInfo> favoriteArtists = await _apiClient.GetArtistSubscriptionsAsync(1);
							ThrowIfHomeLoadCancelled();
							artistFavoritesCount = favoriteArtists?.TotalCount ?? favoriteArtists?.Items.Count ?? 0;
						}
						catch (Exception ex2)
						{
							Debug.WriteLine("[HomePage] 获取收藏歌手数量失败: " + ex2.Message);
						}
						try
						{
							int podcastCount = (await _apiClient.GetSubscribedPodcastsAsync(1)).Item2;
							ThrowIfHomeLoadCancelled();
							podcastFavoritesCount = podcastCount;
						}
						catch (Exception ex3)
						{
							Debug.WriteLine("[HomePage] 获取收藏播客数量失败: " + ex3.Message);
						}
					}
				}
				catch (Exception ex4)
				{
					Exception ex5 = ex4;
					Exception ex6 = ex5;
					Debug.WriteLine("[HomePage] 预加载用户数据失败: " + ex6.Message);
				}
			}
			else
			{
				_loggedInUserId = 0L;
				_recentSongsCache.Clear();
				_recentPlaylistsCache.Clear();
				_recentAlbumsCache.Clear();
				_recentPodcastsCache.Clear();
				_recentPlayCount = 0;
				_recentPlaylistCount = 0;
				_recentAlbumCount = 0;
				_recentPodcastCount = 0;
				_recentSummaryReady = false;
			}
			try
			{
				List<PlaylistInfo> toplist = await toplistTask;
				ThrowIfHomeLoadCancelled();
				toplistCount = toplist?.Count ?? 0;
			}
			catch (Exception ex7)
			{
				Debug.WriteLine("[HomePage] 获取排行榜数量失败: " + ex7.Message);
			}
			try
			{
				List<AlbumInfo> newAlbums = await newAlbumsTask;
				ThrowIfHomeLoadCancelled();
				newAlbumCount = newAlbums?.Count ?? 0;
			}
			catch (Exception ex8)
			{
				Debug.WriteLine("[HomePage] 获取新碟数量失败: " + ex8.Message);
			}
			try
			{
				List<PodcastCategoryInfo> podcastCategories = await podcastCategoriesTask.ConfigureAwait(continueOnCapturedContext: false);
				ThrowIfHomeLoadCancelled();
				podcastCategoryCount = podcastCategories?.Count ?? 0;
				if (podcastCategories != null)
				{
					lock (_podcastCategoryLock)
					{
						_podcastCategories.Clear();
						foreach (PodcastCategoryInfo cat in podcastCategories)
						{
							if (cat != null && cat.Id > 0 && !string.IsNullOrWhiteSpace(cat.Name))
							{
								_podcastCategories[cat.Id] = cat;
							}
						}
					}
				}
			}
			catch (Exception ex9)
			{
				Debug.WriteLine("[HomePage] 获取播客分类失败: " + ex9.Message);
			}
			if (dailyRecommendTask != null)
			{
				try
				{
					(List<SongInfo> Songs, List<PlaylistInfo> Playlists) dailyData = await dailyRecommendTask.ConfigureAwait(continueOnCapturedContext: false);
					ThrowIfHomeLoadCancelled();
					dailyRecommendSongCount = dailyData.Songs?.Count ?? 0;
					dailyRecommendPlaylistCount = dailyData.Playlists?.Count ?? 0;
				}
				catch (Exception ex4)
				{
					Exception ex10 = ex4;
					Exception ex11 = ex10;
					Debug.WriteLine("[HomePage] 获取每日推荐摘要失败: " + ex11.Message);
				}
			}
			if (personalizedTask != null)
			{
				try
				{
					(List<PlaylistInfo> Playlists, List<SongInfo> Songs) personalizedData = await personalizedTask.ConfigureAwait(continueOnCapturedContext: false);
					ThrowIfHomeLoadCancelled();
					personalizedPlaylistCount = personalizedData.Playlists?.Count ?? 0;
					personalizedSongCount = personalizedData.Songs?.Count ?? 0;
				}
				catch (Exception ex4)
				{
					Exception ex12 = ex4;
					Exception ex13 = ex12;
					Debug.WriteLine("[HomePage] 获取为您推荐摘要失败: " + ex13.Message);
				}
			}
			if (highQualityCountTask != null)
			{
				try
				{
					highQualityCount = await highQualityCountTask.ConfigureAwait(continueOnCapturedContext: false);
					ThrowIfHomeLoadCancelled();
					_homeCachedHighQualityCount = (highQualityCount > 0) ? highQualityCount : (int?)null;
					_highQualityCountFetchedUtc = DateTime.UtcNow;
				}
				catch (Exception ex4)
				{
					Exception ex16 = ex4;
					Exception ex17 = ex16;
					Debug.WriteLine("[HomePage] 获取精品歌单数量失败: " + ex17.Message);
				}
			}
			_userLikedPlaylist = likedPlaylist;
			await RefreshRecentSummariesAsync(isLoggedIn, cancellationToken);
			if (isLoggedIn)
			{
				CloudSongPageResult cloudSummary = null;
				try
				{
					_cloudTotalCount = 0;
					_cloudUsedSize = 0L;
					_cloudMaxSize = 0L;
					cloudSummary = await _apiClient.GetCloudSongsAsync(1);
					ThrowIfHomeLoadCancelled();
					_cloudTotalCount = cloudSummary.TotalCount;
					_cloudUsedSize = cloudSummary.UsedSize;
					_cloudMaxSize = cloudSummary.MaxSize;
				}
				catch (Exception ex4)
				{
					Exception ex14 = ex4;
					Exception ex15 = ex14;
					Debug.WriteLine("[Home] 获取云盘摘要失败: " + ex15.Message);
				}
				int? likedCount = _userLikedPlaylist?.TrackCount ?? likedPlaylist?.TrackCount;
				string dailyDescription = ((dailyRecommendSongCount + dailyRecommendPlaylistCount > 0) ? L.F($"Songs: {dailyRecommendSongCount} / Playlists: {dailyRecommendPlaylistCount}") : L.T("Updated daily at 6 AM"));
				string personalizedDescription = ((personalizedPlaylistCount + personalizedSongCount > 0) ? L.F($"Playlists: {personalizedPlaylistCount} / Songs: {personalizedSongCount}") : L.T("Recommended playlists and new songs"));
				string cloudDescription = ((cloudSummary != null) ? (L.F($"Used {FormatSize(_cloudUsedSize)} of {FormatSize(_cloudMaxSize)}")) : L.T("Upload and manage your personal music"));
				homeItems.Add(BuildHomeCategoryItem("user_liked_songs", L.T("Liked songs"), likedCount, L.T("All your liked songs")));
				homeItems.Add(BuildHomeCategoryItem("recent_listened", L.T("Listening history"), null, BuildRecentListenedDescription()));
				homeItems.Add(BuildHomeCategoryItem("user_playlists", L.T("Created and saved playlists"), userPlaylistCount));
				homeItems.Add(BuildHomeCategoryItem("user_albums", L.T("Saved albums"), userAlbumCount));
				homeItems.Add(BuildHomeCategoryItem("artist_favorites", L.T("Artists you follow"), artistFavoritesCount));
				homeItems.Add(BuildHomeCategoryItem("user_podcasts", L.T("Saved podcasts"), podcastFavoritesCount));
				homeItems.Add(BuildHomeCategoryItem(PersonalFmCategoryId, PersonalFmAccessibleName, null, L.T("A continuous stream of songs picked for you")));
				homeItems.Add(BuildHomeCategoryItem("user_cloud", L.T("Cloud drive"), _cloudTotalCount, cloudDescription));
				homeItems.Add(BuildHomeCategoryItem("daily_recommend", L.T("Daily recommendations"), null, dailyDescription));
				homeItems.Add(BuildHomeCategoryItem("personalized", L.T("For you"), null, personalizedDescription));
				homeItems.Add(BuildHomeCategoryItem("highquality_playlists", L.T("Featured playlists"), (highQualityCount > 0) ? highQualityCount : (int?)null));
				homeItems.Add(BuildHomeCategoryItem("new_songs", L.T("New songs"), 5));
				homeItems.Add(BuildHomeCategoryItem("new_albums", L.T("New albums"), newAlbumCount));
				homeItems.Add(BuildHomeCategoryItem("new_album_categories", L.T("New album categories"), albumCategoryTypeCount));
				homeItems.Add(BuildHomeCategoryItem("playlist_category", L.T("Playlist categories"), playlistCategoryCount));
				homeItems.Add(BuildHomeCategoryItem("podcast_categories", L.T("Podcast categories"), podcastCategoryCount));
				homeItems.Add(BuildHomeCategoryItem("artist_categories", L.T("Artist categories"), artistCategoryTypeCount));
				homeItems.Add(BuildHomeCategoryItem("toplist", L.T("Official charts"), toplistCount));
			}
			else
			{
				_cloudTotalCount = 0;
				_cloudUsedSize = 0L;
				_cloudMaxSize = 0L;
				homeItems.Add(BuildHomeCategoryItem("highquality_playlists", L.T("Featured playlists"), (highQualityCount > 0) ? highQualityCount : (int?)null));
				homeItems.Add(BuildHomeCategoryItem("new_songs", L.T("New songs"), 5));
				homeItems.Add(BuildHomeCategoryItem("new_albums", L.T("New albums"), newAlbumCount));
				homeItems.Add(BuildHomeCategoryItem("new_album_categories", L.T("New album categories"), albumCategoryTypeCount));
				homeItems.Add(BuildHomeCategoryItem("playlist_category", L.T("Playlist categories"), playlistCategoryCount));
				homeItems.Add(BuildHomeCategoryItem("podcast_categories", L.T("Podcast categories"), podcastCategoryCount));
				homeItems.Add(BuildHomeCategoryItem("artist_categories", L.T("Artist categories"), artistCategoryTypeCount));
				homeItems.Add(BuildHomeCategoryItem("toplist", L.T("Official charts"), toplistCount));
			}
			_homeCachedToplistCount = toplistCount;
			_homeCachedNewAlbumCount = newAlbumCount;
			_homeCachedPodcastCategoryCount = podcastCategoryCount;
			_homeCachedHighQualityCount = (highQualityCount > 0) ? highQualityCount : (int?)null;
			if (isLoggedIn)
			{
				_homeCachedUserPlaylistCount = userPlaylistCount;
				_homeCachedUserAlbumCount = userAlbumCount;
				_homeCachedArtistFavoritesCount = artistFavoritesCount;
				_homeCachedPodcastFavoritesCount = podcastFavoritesCount;
				_homeCachedDailyRecommendSongCount = dailyRecommendSongCount;
				_homeCachedDailyRecommendPlaylistCount = dailyRecommendPlaylistCount;
				_homeCachedPersonalizedPlaylistCount = personalizedPlaylistCount;
				_homeCachedPersonalizedSongCount = personalizedSongCount;
			}
			else
			{
				_homeCachedUserPlaylistCount = null;
				_homeCachedUserAlbumCount = null;
				_homeCachedArtistFavoritesCount = null;
				_homeCachedPodcastFavoritesCount = null;
				_homeCachedDailyRecommendSongCount = null;
				_homeCachedDailyRecommendPlaylistCount = null;
				_homeCachedPersonalizedPlaylistCount = null;
				_homeCachedPersonalizedSongCount = null;
			}
			string statusText = (isLoggedIn ? L.F($"Home page loaded. Items: {homeItems.Count}") : L.T("Welcome to YTPlayer. Sign in for more content."));
			return new HomePageViewData(homeItems, statusText);
		}
		void ThrowIfHomeLoadCancelled()
		{
			cancellationToken.ThrowIfCancellationRequested();
		}
	}

	private async Task HandleListItemActivate(ListItemInfo listItem)
	{
		switch (listItem.Type)
		{
                case ListItemType.Song:
                        if (listItem.Song != null)
                        {
                                AnnounceSongLoadingForActivation(listItem.Song);
                                await PlaySong(listItem.Song);
                        }
                        break;
		case ListItemType.Playlist:
			if (listItem.Playlist != null)
			{
				await OpenPlaylist(listItem.Playlist);
			}
			break;
		case ListItemType.Album:
			if (listItem.Album != null)
			{
				await OpenAlbum(listItem.Album);
			}
			break;
		case ListItemType.Artist:
			if (listItem.Artist != null)
			{
				if (IsArtistIntroEntryContext(listItem.Artist))
				{
					await ShowArtistIntroductionDialog(listItem.Artist);
				}
				else
				{
					await OpenArtistAsync(listItem.Artist);
				}
			}
			break;
		case ListItemType.Podcast:
			if (listItem.Podcast != null)
			{
				await OpenPodcastRadioAsync(listItem.Podcast);
			}
			break;
                case ListItemType.PodcastEpisode:
                        if (listItem.PodcastEpisode?.Song != null)
                        {
                                AnnounceSongLoadingForActivation(listItem.PodcastEpisode.Song);
                                await PlaySong(listItem.PodcastEpisode.Song);
                        }
                        break;
		case ListItemType.Listener:
			if (listItem.ListenerId > 0)
			{
				TryOpenLinkInDefaultBrowser("https://music.163.com/#/user/home?id=" + listItem.Id, L.T("Opened the listener’s profile in the browser"));
			}
			break;
		case ListItemType.Category:
			await LoadCategoryContent(listItem.CategoryId);
			break;
		}
	}

	private bool IsArtistIntroEntryContext(ArtistInfo artist)
	{
		if (artist == null || string.IsNullOrWhiteSpace(_currentViewSource))
		{
			return false;
		}
		if (!_currentViewSource.StartsWith("artist_entries:", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		long num = ParseArtistIdFromViewSource(_currentViewSource, "artist_entries:");
		if (num > 0)
		{
			return num == artist.Id;
		}
		if (_currentArtist != null && _currentArtist.Id == artist.Id)
		{
			return true;
		}
		if (_currentArtistDetail != null && _currentArtistDetail.Id == artist.Id)
		{
			return true;
		}
		return false;
	}

	private async Task ShowArtistIntroductionDialog(ArtistInfo artist)
	{
		try
		{
			ArtistDetail artistDetail = ((_currentArtistDetail != null && _currentArtistDetail.Id == artist.Id) ? _currentArtistDetail : (await _apiClient.GetArtistDetailAsync(artist.Id)));
			ArtistDetail detail = artistDetail;
			if (detail == null)
			{
				MessageBox.Show(L.T("Artist biography unavailable."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				return;
			}
			if (string.IsNullOrWhiteSpace(detail.Name))
			{
				detail.Name = artist.Name;
			}
			if (string.IsNullOrWhiteSpace(detail.Alias))
			{
				detail.Alias = artist.Alias;
			}
			using ArtistDetailDialog dialog = new ArtistDetailDialog(detail);
			dialog.ShowDialog(this);
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			MessageBox.Show(L.F($"Could not load the artist’s biography. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	private Task LoadRecentPlayedSongs(bool preserveSelection = false)
	{
		return LoadRecentPlayedSongsAsync();
	}

	private async Task LoadHighQualityPlaylists(int offset = 0, bool skipSave = false, int pendingFocusIndex = -1)
	{
		if (_enableHighQualityPlaylistsAll)
		{
			await LoadHighQualityPlaylistsAll(skipSave, pendingFocusIndex);
			return;
		}
		try
		{
			_currentHighQualityLoadedAll = false;
			string paginationKey = BuildHighQualityPaginationKey();
			bool offsetClamped;
			int normalizedOffset = NormalizeOffsetWithCap(paginationKey, HighQualityPlaylistsPageSize, offset, out offsetClamped);
			if (offsetClamped)
			{
				int page = (normalizedOffset / HighQualityPlaylistsPageSize) + 1;
				UpdateStatusBar(L.F($"Page number too high. Moved to page {page}."));
			}
			offset = normalizedOffset;
			if (!skipSave)
			{
				SaveNavigationState();
			}
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			string viewSource = BuildHighQualityViewSource(offset);
			int page2 = (offset / HighQualityPlaylistsPageSize) + 1;
			ViewLoadRequest request = new ViewLoadRequest(viewSource, L.T("Featured playlists"), L.T("Loading featured playlists…"), !skipSave, requestFocusIndex);
			ViewLoadResult<SearchViewData<PlaylistInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("HighQualityPlaylists", request.ViewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(L.T("Featured playlists"), "歌单", page2, offset + 1, _currentPlaylists));
				}
			}, L.T("Canceled loading featured playlists")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<PlaylistInfo> skeleton = loadResult.Value;
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplayPlaylists(skeleton.Items, preserveSelection: false, request.ViewSource, request.AccessibleName, skeleton.StartIndex, showPagination: false, hasNextPage: false, announceHeader: true, suppressFocus: true);
				}
				UpdateStatusBar(request.LoadingText);
				EnrichHighQualityPlaylistsAsync(offset, request.ViewSource, request.AccessibleName, request.PendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (!TryHandleOperationCancelled(ex3, L.T("Canceled loading featured playlists")))
			{
				Debug.WriteLine($"[LoadHighQualityPlaylists] 异常: {ex3}");
				MessageBox.Show(L.F($"Could not load featured playlists. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Loading failed"));
			}
		}
	}

	private async Task LoadHighQualityPlaylistsAll(bool skipSave = false, int pendingFocusIndex = -1)
	{
		try
		{
			if (!skipSave)
			{
				SaveNavigationState();
			}
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			const int page = 1;
			const int startIndex = 1;
			ViewLoadRequest request = new ViewLoadRequest("highquality_playlists", L.T("Featured playlists"), L.T("Loading featured playlists…"), !skipSave, requestFocusIndex);
			ViewLoadResult<SearchViewData<PlaylistInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("HighQualityPlaylistsAll", request.ViewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(L.T("Featured playlists"), "歌单", page, startIndex, _currentPlaylists));
				}
			}, L.T("Canceled loading featured playlists")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<PlaylistInfo> skeleton = loadResult.Value;
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplayPlaylists(skeleton.Items, preserveSelection: false, request.ViewSource, request.AccessibleName, skeleton.StartIndex, showPagination: false, hasNextPage: false, announceHeader: true, suppressFocus: true);
				}
				UpdateStatusBar(request.LoadingText);
				EnrichHighQualityPlaylistsAllAsync(request.ViewSource, request.AccessibleName, request.PendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (!TryHandleOperationCancelled(ex3, L.T("Canceled loading featured playlists")))
			{
				Debug.WriteLine($"[LoadHighQualityPlaylistsAll] 异常: {ex3}");
				MessageBox.Show(L.F($"Could not load featured playlists. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Loading failed"));
			}
		}
	}

	private async Task EnrichHighQualityPlaylistsAllAsync(string viewSource, string accessibleName, int pendingFocusIndex = -1)
	{
		const int pageSize = HighQualityPlaylistsPageSize;
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("HighQualityPlaylistsAll", viewSource))
		{
			try
			{
				List<PlaylistInfo> all = new List<PlaylistInfo>();
				long before = 0;
				bool hasMore = true;
				bool firstApplied = false;
				int safety = 0;
				while (hasMore && safety < 200)
				{
					viewToken.ThrowIfCancellationRequested();
					(List<PlaylistInfo> Items, long LastTime, bool HasMore) result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetHighQualityPlaylistsAsync("全部", pageSize, before), $"highquality:all:before{before}:page{(safety + 1)}", viewToken, delegate(int attempt, Exception _)
					{
						SafeInvoke(delegate
						{
							UpdateStatusBar(L.F($"Could not load featured playlists. Retrying (attempt {attempt})…"));
						});
					}).ConfigureAwait(continueOnCapturedContext: false);
					List<PlaylistInfo> pageItems = result.Items ?? new List<PlaylistInfo>();
					if (pageItems.Count == 0)
					{
						hasMore = false;
						break;
					}
					all.AddRange(pageItems);
					long nextBefore = result.LastTime;
					hasMore = result.HasMore;
					if (pageItems.Count < pageSize || nextBefore <= 0 || nextBefore == before)
					{
						hasMore = false;
					}
					before = nextBefore;
					safety++;
					bool currentHasMore = hasMore;
					bool allowSelection = !firstApplied;
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(viewToken, "加载精品歌单"))
						{
							_currentPlaylists = CloneList(all);
							_currentHighQualityLoadedAll = !currentHasMore;
							_currentHighQualityHasMore = false;
							_currentHighQualityOffset = 0;
							_currentHighQualityTotalCount = _currentPlaylists.Count + (currentHasMore ? 1 : 0);
							_homeCachedHighQualityCount = _currentPlaylists.Count;
							_highQualityCountFetchedUtc = DateTime.UtcNow;
							PatchPlaylists(_currentPlaylists, 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex, allowSelection);
							if (allowSelection)
							{
								FocusListAfterEnrich(pendingFocusIndex, viewSource);
							}
							UpdateStatusBar(currentHasMore ? L.F($"Featured playlists: {_currentPlaylists.Count} loaded. Loading more…") : L.F($"Featured playlists: {_currentPlaylists.Count}"));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
					firstApplied = true;
					await Task.Yield();
				}
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				if (all.Count == 0)
				{
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(viewToken, "加载精品歌单"))
						{
							MessageBox.Show(L.T("No featured playlists"), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
							UpdateStatusBar(L.T("No featured playlists"));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
				}
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Playlists);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading featured playlists")))
				{
					return;
				}
				Debug.WriteLine($"[LoadHighQualityPlaylistsAll] 异常: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载精品歌单"))
					{
						MessageBox.Show(L.F($"Could not load featured playlists. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Loading failed"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task EnrichHighQualityPlaylistsAsync(int offset, string viewSource, string accessibleName, int pendingFocusIndex = -1)
	{
		const int pageSize = HighQualityPlaylistsPageSize;
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("HighQualityPlaylists", viewSource))
		{
			try
			{
				List<PlaylistInfo> playlists = null;
				bool hasMore = false;
				lock (_highQualityCacheLock)
				{
					if (_highQualityPlaylistsCache.TryGetValue(offset, out var cached))
					{
						playlists = new List<PlaylistInfo>(cached);
						_highQualityHasMoreByOffset.TryGetValue(offset, out hasMore);
					}
				}
				if (playlists == null)
				{
					long before = await ResolveHighQualityBeforeAsync(offset, viewToken).ConfigureAwait(continueOnCapturedContext: false);
					(List<PlaylistInfo> Items, long LastTime, bool HasMore) result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetHighQualityPlaylistsAsync("全部", pageSize, before), $"highquality:before{before}:offset{offset}", viewToken, delegate(int attempt, Exception _)
					{
						SafeInvoke(delegate
						{
							UpdateStatusBar(L.F($"Could not load featured playlists. Retrying (attempt {attempt})…"));
						});
					}).ConfigureAwait(continueOnCapturedContext: false);
					playlists = result.Items ?? new List<PlaylistInfo>();
					hasMore = result.HasMore;
					if (playlists.Count > 0)
					{
						CacheHighQualityPage(offset, playlists, hasMore, before, result.LastTime);
					}
					if (!hasMore)
					{
						SetPaginationOffsetCap(BuildHighQualityPaginationKey(), offset);
					}
				}
				string paginationKey = BuildHighQualityPaginationKey();
				if (playlists.Count == 0 && offset > 0)
				{
					HandleHighQualityEmptyPage(offset, viewSource, accessibleName);
					return;
				}
				if (playlists.Count > 0 && playlists.Count < pageSize)
				{
					hasMore = false;
					SetPaginationOffsetCap(paginationKey, offset);
				}
				int totalCount = _currentHighQualityTotalCount;
				if (!hasMore)
				{
					totalCount = Math.Max(totalCount, offset + playlists.Count);
				}
				if (TryHandlePaginationEmptyResult(paginationKey, offset, pageSize, totalCount, playlists.Count, hasMore, viewSource, accessibleName))
				{
					return;
				}
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载精品歌单"))
					{
						_currentPlaylists = CloneList(playlists);
						_currentHighQualityHasMore = false;
						_currentHighQualityOffset = offset;
						if (!hasMore)
						{
							_currentHighQualityTotalCount = Math.Max(totalCount, offset + _currentPlaylists.Count);
						}
						PatchPlaylists(_currentPlaylists, offset + 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex);
						FocusListAfterEnrich(pendingFocusIndex, viewSource);
						if (_currentPlaylists.Count == 0)
						{
							MessageBox.Show(L.T("No featured playlists"), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
							UpdateStatusBar(L.T("No featured playlists"));
						}
						else
						{
							int page = (offset / pageSize) + 1;
							int loadedCount = offset + _currentPlaylists.Count;
							UpdateStatusBar(hasMore ? L.F($"Featured playlists: {loadedCount} loaded. More available.") : L.F($"Featured playlists: {loadedCount} loaded"));
						}
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Playlists);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				string paginationKey = BuildHighQualityPaginationKey();
				if (TryHandlePaginationOffsetError(ex2, paginationKey, offset, pageSize, viewSource, accessibleName))
				{
					return;
				}
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading featured playlists")))
				{
					return;
				}
				Debug.WriteLine($"[LoadHighQualityPlaylists] 异常: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载精品歌单"))
					{
						MessageBox.Show(L.F($"Could not load featured playlists. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Loading failed"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task<long> ResolveHighQualityBeforeAsync(int targetOffset, CancellationToken token)
	{
		if (targetOffset <= 0)
		{
			return 0;
		}
		lock (_highQualityCacheLock)
		{
			if (_highQualityBeforeByOffset.TryGetValue(targetOffset, out var before))
			{
				return before;
			}
			if (!_highQualityBeforeByOffset.ContainsKey(0))
			{
				_highQualityBeforeByOffset[0] = 0;
			}
		}
		int currentOffset = 0;
		long currentBefore = 0;
		lock (_highQualityCacheLock)
		{
			foreach (var kv in _highQualityBeforeByOffset)
			{
				if (kv.Key <= targetOffset && kv.Key >= currentOffset)
				{
					currentOffset = kv.Key;
					currentBefore = kv.Value;
				}
			}
		}
		while (currentOffset < targetOffset)
		{
			token.ThrowIfCancellationRequested();
			bool hasMore = false;
			long nextBefore = 0;
			lock (_highQualityCacheLock)
			{
				_highQualityHasMoreByOffset.TryGetValue(currentOffset, out hasMore);
				_highQualityBeforeByOffset.TryGetValue(currentOffset + HighQualityPlaylistsPageSize, out nextBefore);
			}
			if (nextBefore == 0 && (currentOffset + HighQualityPlaylistsPageSize) <= targetOffset)
			{
				(List<PlaylistInfo> Items, long LastTime, bool HasMore) result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetHighQualityPlaylistsAsync("全部", HighQualityPlaylistsPageSize, currentBefore), $"highquality:before{currentBefore}:offset{currentOffset}", token, delegate(int attempt, Exception _)
				{
					SafeInvoke(delegate
					{
						UpdateStatusBar(L.F($"Could not load featured playlists. Retrying (attempt {attempt})…"));
					});
				}).ConfigureAwait(continueOnCapturedContext: false);
				List<PlaylistInfo> pageItems = result.Items ?? new List<PlaylistInfo>();
				hasMore = result.HasMore;
				if (pageItems.Count == 0)
				{
					hasMore = false;
				}
				nextBefore = result.LastTime;
				lock (_highQualityCacheLock)
				{
					_highQualityHasMoreByOffset[currentOffset] = hasMore;
					if (!_highQualityBeforeByOffset.ContainsKey(currentOffset))
					{
						_highQualityBeforeByOffset[currentOffset] = currentBefore;
					}
					if (nextBefore > 0)
					{
						_highQualityBeforeByOffset[currentOffset + HighQualityPlaylistsPageSize] = nextBefore;
					}
				}
				if (pageItems.Count == 0)
				{
					int capOffset = Math.Max(0, currentOffset - HighQualityPlaylistsPageSize);
					SetPaginationOffsetCap(BuildHighQualityPaginationKey(), capOffset);
					_currentHighQualityTotalCount = Math.Max(_currentHighQualityTotalCount, capOffset + ResolveHighQualityCachedCount(capOffset));
					return currentBefore;
				}
				if (!hasMore)
				{
					SetPaginationOffsetCap(BuildHighQualityPaginationKey(), currentOffset);
					_currentHighQualityTotalCount = Math.Max(_currentHighQualityTotalCount, currentOffset + pageItems.Count);
					if (currentOffset + HighQualityPlaylistsPageSize < targetOffset)
					{
						return currentBefore;
					}
				}
			}
			if (!hasMore && currentOffset + HighQualityPlaylistsPageSize < targetOffset)
			{
				SetPaginationOffsetCap(BuildHighQualityPaginationKey(), currentOffset);
				return currentBefore;
			}
			currentOffset = checked(currentOffset + HighQualityPlaylistsPageSize);
			currentBefore = nextBefore;
			if (currentBefore == 0 && currentOffset < targetOffset)
			{
				SetPaginationOffsetCap(BuildHighQualityPaginationKey(), Math.Max(0, currentOffset - HighQualityPlaylistsPageSize));
				break;
			}
		}
		lock (_highQualityCacheLock)
		{
			if (_highQualityBeforeByOffset.TryGetValue(targetOffset, out var resolved))
			{
				return resolved;
			}
		}
		return currentBefore;
	}

	private Task LoadNewSongs()
	{
		try
		{
			UpdateStatusBar(L.T("Loading new songs…"));
			List<ListItemInfo> items = new List<ListItemInfo>
			{
				new ListItemInfo
				{
					Type = ListItemType.Category,
					CategoryId = "new_songs_all",
					CategoryName = L.T("All")
				},
				new ListItemInfo
				{
					Type = ListItemType.Category,
					CategoryId = "new_songs_chinese",
					CategoryName = L.T("Chinese", "music category")
				},
				new ListItemInfo
				{
					Type = ListItemType.Category,
					CategoryId = "new_songs_western",
					CategoryName = L.T("Western")
				},
				new ListItemInfo
				{
					Type = ListItemType.Category,
					CategoryId = "new_songs_japan",
					CategoryName = L.T("Japanese", "music category")
				},
				new ListItemInfo
				{
					Type = ListItemType.Category,
					CategoryId = "new_songs_korea",
					CategoryName = L.T("Korean", "music category")
				}
			};
			DisplayListItems(items, "new_songs", L.T("New song categories"));
			UpdateStatusBar(L.T("Select a region"));
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"[LoadNewSongs] 异常: {ex}");
			MessageBox.Show(L.F($"Could not load new songs. {ex.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Loading failed"));
		}
		return Task.CompletedTask;
	}

	private Task LoadNewSongsAll(int offset = 0, bool skipSave = false, int pendingFocusIndex = -1)
	{
		return LoadNewSongsByArea(0, L.T("All"), "new_songs_all", offset, skipSave, pendingFocusIndex);
	}

	private Task LoadNewSongsChinese(int offset = 0, bool skipSave = false, int pendingFocusIndex = -1)
	{
		return LoadNewSongsByArea(7, L.T("Chinese", "music category"), "new_songs_chinese", offset, skipSave, pendingFocusIndex);
	}

	private Task LoadNewSongsWestern(int offset = 0, bool skipSave = false, int pendingFocusIndex = -1)
	{
		return LoadNewSongsByArea(96, L.T("Western"), "new_songs_western", offset, skipSave, pendingFocusIndex);
	}

	private Task LoadNewSongsJapan(int offset = 0, bool skipSave = false, int pendingFocusIndex = -1)
	{
		return LoadNewSongsByArea(8, L.T("Japanese", "music category"), "new_songs_japan", offset, skipSave, pendingFocusIndex);
	}

	private Task LoadNewSongsKorea(int offset = 0, bool skipSave = false, int pendingFocusIndex = -1)
	{
		return LoadNewSongsByArea(16, L.T("Korean", "music category"), "new_songs_korea", offset, skipSave, pendingFocusIndex);
	}

	private async Task LoadNewSongsByArea(int areaType, string areaName, string viewSource, int offset = 0, bool skipSave = false, int pendingFocusIndex = -1)
	{
		try
		{
			if (string.IsNullOrWhiteSpace(viewSource))
			{
				viewSource = ResolveNewSongsViewSource(areaType);
			}
			List<SongInfo> cached = null;
			lock (_newSongsCacheLock)
			{
				_newSongsCacheByArea.TryGetValue(areaType, out cached);
			}
			if (cached != null && cached.Count > 0)
			{
				bool offsetClamped;
				int normalizedOffset = NormalizeOffsetWithTotal(cached.Count, NewSongsPageSize, offset, out offsetClamped);
				if (offsetClamped)
				{
					int page = (normalizedOffset / NewSongsPageSize) + 1;
					UpdateStatusBar(L.F($"Page number too high. Moved to page {page}."));
				}
			}
			offset = 0;
			if (!skipSave)
			{
				SaveNavigationState();
			}
			string requestViewSource = BuildNewSongsViewSource(areaType, offset);
			const int page2 = 1;
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			ViewLoadRequest request = new ViewLoadRequest(requestViewSource, L.F($"New releases · {areaName}"), L.F($"Loading new songs · {areaName}…"), !skipSave, requestFocusIndex);
			ViewLoadResult<SearchViewData<SongInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("NewSongs", request.ViewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(L.F($"New songs · {areaName}"), "歌曲", page2, offset + 1, _currentSongs));
				}
			}, L.F($"Canceled loading new songs for {areaName}")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<SongInfo> skeleton = loadResult.Value;
				_currentPlaylist = null;
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplaySongs(skeleton.Items, showPagination: false, hasNextPage: false, skeleton.StartIndex, preserveSelection: false, request.ViewSource, request.AccessibleName);
				}
				UpdateStatusBar(request.LoadingText);
				EnrichNewSongsByAreaAsync(areaType, areaName, offset, request.ViewSource, request.AccessibleName, pendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (!TryHandleOperationCancelled(ex3, L.F($"Canceled loading new songs for {areaName}")))
			{
				Debug.WriteLine($"[LoadNewSongsByArea] 异常: {ex3}");
				MessageBox.Show(L.F($"Could not load new songs for {areaName}. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Loading failed"));
			}
		}
	}

	private async Task EnrichNewSongsByAreaAsync(int areaType, string areaName, int offset, string viewSource, string accessibleName, int pendingFocusIndex = -1)
	{
		const int pageSize = NewSongsPageSize;
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("NewSongs", viewSource))
		{
			try
			{
				List<SongInfo> songs;
				lock (_newSongsCacheLock)
				{
					_newSongsCacheByArea.TryGetValue(areaType, out songs);
				}
				if (songs == null || songs.Count == 0)
				{
					songs = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetNewSongsAsync(areaType), $"new_songs:{areaType}", viewToken, delegate(int attempt, Exception _)
					{
						SafeInvoke(delegate
						{
							UpdateStatusBar(L.F($"Could not load new songs. Retrying (attempt {attempt})…"));
						});
					}).ConfigureAwait(continueOnCapturedContext: true);
					songs ??= new List<SongInfo>();
					lock (_newSongsCacheLock)
					{
						_newSongsCacheByArea[areaType] = songs;
					}
				}
				int totalCount = songs.Count;
				int normalizedOffset = 0;
				List<SongInfo> pageItems = songs;
				bool hasMore = false;
				string paginationKey = BuildNewSongsPaginationKey(areaType);
				if (TryHandlePaginationEmptyResult(paginationKey, normalizedOffset, pageSize, totalCount, pageItems.Count, hasMore, viewSource, accessibleName))
				{
					return;
				}
				int page2 = (normalizedOffset / pageSize) + 1;
				int maxPage = (totalCount > 0) ? Math.Max(1, (int)Math.Ceiling((double)totalCount / pageSize)) : page2;
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载新歌速递"))
					{
						_currentPlaylist = null;
						_currentSongs = CloneList(pageItems);
						_currentNewSongsHasMore = false;
						_currentNewSongsTotalCount = Math.Max(totalCount, _currentSongs.Count);
						_currentNewSongsAreaType = areaType;
						_currentNewSongsAreaName = areaName;
						PatchSongs(_currentSongs, 1, skipAvailabilityCheck: false, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex);
						FocusListAfterEnrich(pendingFocusIndex, viewSource);
						if (_currentSongs.Count == 0)
						{
							UpdateStatusBar(L.F($"New releases · {areaName}"));
						}
						else
						{
							UpdateStatusBar(L.F($"New songs · {areaName}: {_currentSongs.Count}"));
						}
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Songs);
				Debug.WriteLine($"[LoadNewSongs] 成功加载 {pageItems.Count} 首{areaName}新歌");
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				if (TryHandleOperationCancelled(ex2, L.F($"Canceled loading new songs for {areaName}")))
				{
					return;
				}
				Debug.WriteLine($"[LoadNewSongsByArea] 异常: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载新歌速递"))
					{
						MessageBox.Show(L.F($"Could not load new songs for {areaName}. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Loading failed"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task LoadPersonalizedNewSong(int pendingFocusIndex = -1)
	{
		try
		{
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			ViewLoadRequest request = new ViewLoadRequest("personalized_newsong", L.T("Recommended new songs"), L.T("Loading new song recommendations…"), cancelActiveNavigation: true, pendingFocusIndex: requestFocusIndex);
			if (!(await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("PersonalizedNewSong", request.ViewSource))
				{
					return Task.FromResult(result: true);
				}
			}, L.T("Canceled loading new song recommendations")).ConfigureAwait(continueOnCapturedContext: true)).IsCanceled)
			{
				UpdateStatusBar(request.LoadingText);
				EnrichPersonalizedNewSongAsync(request.ViewSource, request.AccessibleName, request.PendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (!TryHandleOperationCancelled(ex3, L.T("Canceled loading new song recommendations")))
			{
				Debug.WriteLine($"[LoadPersonalizedNewSong] 异常: {ex3}");
				MessageBox.Show(L.F($"Could not load recommended new songs. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Loading failed"));
			}
		}
	}

	private async Task EnrichPersonalizedNewSongAsync(string viewSource, string accessibleName, int pendingFocusIndex)
	{
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("PersonalizedNewSong", viewSource))
		{
			try
			{
				List<SongInfo> songsResult = (await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetPersonalizedNewSongsAsync(), "personalized:new_song", viewToken, delegate(int attempt, Exception _)
				{
					SafeInvoke(delegate
					{
						UpdateStatusBar(L.F($"Could not load recommended new songs. Retrying (attempt {attempt})…"));
					});
				}).ConfigureAwait(continueOnCapturedContext: true)) ?? new List<SongInfo>();
				_dailyRecommendSongsCache = CloneList(songsResult);
				_dailyRecommendSongsFetchedUtc = DateTime.UtcNow;
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "推荐新歌"))
					{
						DisplaySongs(songsResult, showPagination: false, hasNextPage: false, 1, preserveSelection: true, viewSource, accessibleName, skipAvailabilityCheck: false, announceHeader: false);
						_currentPlaylist = null;
						FocusListAfterEnrich(pendingFocusIndex, viewSource);
						if (songsResult.Count == 0)
						{
							MessageBox.Show(L.T("No recommended new songs"), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
							UpdateStatusBar(L.T("No recommended new songs"));
						}
						else
						{
							UpdateStatusBar(L.F($"New song recommendations loaded: {songsResult.Count}"));
						}
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Songs);
				Debug.WriteLine($"[LoadPersonalizedNewSong] 成功加载 {songsResult.Count} 首推荐新歌");
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading new song recommendations")))
				{
					return;
				}
				Debug.WriteLine($"[LoadPersonalizedNewSong] 异常: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "推荐新歌"))
					{
						MessageBox.Show(L.F($"Could not load recommended new songs. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Loading failed"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

    private static string PlaylistCategoryDisplayName(string key) =>
        _homePlaylistCategoryPresets.FirstOrDefault(category => category.Cat == key).DisplayName ?? key;

	private Task LoadPlaylistCategory()
	{
		try
		{
			UpdateStatusBar(L.T("Loading playlist categories…"));
			List<ListItemInfo> items = _homePlaylistCategoryPresets.Select(((string Cat, string DisplayName, string Description) preset) => new ListItemInfo
			{
				Type = ListItemType.Category,
				CategoryId = "playlist_cat_" + preset.Cat,
				CategoryName = preset.DisplayName
			}).ToList();
			DisplayListItems(items, "playlist_category", L.T("Playlist categories"));
			UpdateStatusBar(L.T("Select a playlist category"));
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"[LoadPlaylistCategory] 异常: {ex}");
			MessageBox.Show(L.F($"Could not load playlist categories. {ex.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Loading failed"));
		}
		return Task.CompletedTask;
	}

	private async Task LoadPlaylistsByCat(string cat, int offset = 0, bool skipSave = false, int pendingFocusIndex = -1)
	{
		try
		{
			string paginationKey = BuildPlaylistCategoryPaginationKey(cat);
			bool offsetClamped;
			int normalizedOffset = NormalizeOffsetWithCap(paginationKey, PlaylistCategoryPageSize, offset, out offsetClamped);
			if (offsetClamped)
			{
				int page = (normalizedOffset / PlaylistCategoryPageSize) + 1;
				UpdateStatusBar(L.F($"Page number too high. Moved to page {page}."));
			}
			offset = normalizedOffset;
			if (!skipSave)
			{
				SaveNavigationState();
			}
			string viewSource = BuildPlaylistCategoryViewSource(cat, offset);
			int page2 = (offset / PlaylistCategoryPageSize) + 1;
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			ViewLoadRequest request = new ViewLoadRequest(viewSource, L.F($"{PlaylistCategoryDisplayName(cat)} playlists"), L.F($"Loading playlists · {PlaylistCategoryDisplayName(cat)}…"), !skipSave, requestFocusIndex);
			ViewLoadResult<SearchViewData<PlaylistInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("PlaylistCategory", viewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(cat, "歌单", page2, offset + 1, _currentPlaylists));
				}
			}, L.F($"Canceled loading playlists for {PlaylistCategoryDisplayName(cat)}")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<PlaylistInfo> skeleton = loadResult.Value;
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplayPlaylists(skeleton.Items, preserveSelection: false, viewSource, request.AccessibleName, skeleton.StartIndex, showPagination: false, hasNextPage: false, announceHeader: true, suppressFocus: true);
				}
				UpdateStatusBar(request.LoadingText);
				EnrichPlaylistsByCatAsync(cat, offset, viewSource, request.AccessibleName, pendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (!TryHandleOperationCancelled(ex3, L.F($"Canceled loading playlists for {PlaylistCategoryDisplayName(cat)}")))
			{
				Debug.WriteLine($"[LoadPlaylistsByCat] 异常: {ex3}");
				MessageBox.Show(L.F($"Could not load playlists for {PlaylistCategoryDisplayName(cat)}. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Loading failed"));
			}
		}
	}

	private async Task EnrichPlaylistsByCatAsync(string cat, int offset, string viewSource, string accessibleName, int pendingFocusIndex = -1)
	{
		const int pageSize = PlaylistCategoryPageSize;
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("PlaylistCategory", viewSource))
		{
			try
			{
				List<PlaylistInfo> all = new List<PlaylistInfo>();
				int fetchOffset = Math.Max(0, offset);
				int totalCount = 0;
				bool hasMore = true;
				bool firstApplied = false;
				int safety = 0;
				while (hasMore && safety < 200)
				{
					viewToken.ThrowIfCancellationRequested();
					int currentOffset = fetchOffset;
					(List<PlaylistInfo> Items, long TotalCount, bool HasMore) result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetPlaylistsByCategoryAsync(cat, "hot", pageSize, currentOffset), $"playlist_cat:{cat}:offset{currentOffset}", viewToken, delegate(int attempt, Exception _)
					{
						SafeInvoke(delegate
						{
							UpdateStatusBar(L.F($"Could not load playlist categories. Retrying (attempt {attempt})…"));
						});
					}).ConfigureAwait(continueOnCapturedContext: false);
					List<PlaylistInfo> pageItems = result.Items ?? new List<PlaylistInfo>();
					totalCount = Math.Max(totalCount, (result.TotalCount > int.MaxValue) ? int.MaxValue : (int)result.TotalCount);
					hasMore = result.HasMore;
					if (pageItems.Count == 0)
					{
						hasMore = false;
						break;
					}
					all.AddRange(pageItems);
					fetchOffset = checked(fetchOffset + pageItems.Count);
					if (pageItems.Count < pageSize)
					{
						hasMore = false;
					}
					safety++;
					bool currentHasMore = hasMore;
					bool allowSelection = !firstApplied;
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(viewToken, "加载歌单分类"))
						{
							_currentPlaylists = CloneList(all);
							_currentPlaylistCategoryHasMore = false;
							_currentPlaylistCategoryTotalCount = offset + _currentPlaylists.Count + (currentHasMore ? 1 : 0);
							_currentPlaylistCategoryOffset = offset;
							_currentPlaylistCategoryName = cat;
							PatchPlaylists(_currentPlaylists, offset + 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex, allowSelection);
							if (allowSelection)
							{
								FocusListAfterEnrich(pendingFocusIndex, viewSource);
							}
							UpdateStatusBar(currentHasMore ? L.F($"{PlaylistCategoryDisplayName(cat)} playlists: {_currentPlaylists.Count} loaded. Loading more…") : L.F($"{PlaylistCategoryDisplayName(cat)} playlists: {_currentPlaylists.Count}"));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
					firstApplied = true;
					await Task.Yield();
				}
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				if (all.Count == 0)
				{
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(viewToken, "加载歌单分类"))
						{
							UpdateStatusBar(L.F($"No playlists in {PlaylistCategoryDisplayName(cat)}"));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
				}
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Playlists);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				string paginationKey = BuildPlaylistCategoryPaginationKey(cat);
				if (TryHandlePaginationOffsetError(ex2, paginationKey, offset, pageSize, viewSource, accessibleName))
				{
					return;
				}
				if (TryHandleOperationCancelled(ex2, L.F($"Canceled loading playlists for {PlaylistCategoryDisplayName(cat)}")))
				{
					return;
				}
				Debug.WriteLine($"[LoadPlaylistsByCat] 异常: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载歌单分类"))
					{
						MessageBox.Show(L.F($"Could not load playlists for {PlaylistCategoryDisplayName(cat)}. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Loading failed"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task LoadPodcastCategoriesAsync()
	{
		try
		{
			ViewLoadRequest request = new ViewLoadRequest("podcast_categories", L.T("Podcast categories"), L.T("Loading podcast categories…"));
			ViewLoadResult<List<PodcastCategoryInfo>?> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken token)
			{
				List<PodcastCategoryInfo> categories2 = await _apiClient.GetPodcastCategoriesAsync(token).ConfigureAwait(continueOnCapturedContext: false);
				token.ThrowIfCancellationRequested();
				return categories2 ?? new List<PodcastCategoryInfo>();
			}, L.T("Canceled loading podcast categories")).ConfigureAwait(continueOnCapturedContext: true);
			if (loadResult.IsCanceled)
			{
				return;
			}
			List<PodcastCategoryInfo> categories = loadResult.Value ?? new List<PodcastCategoryInfo>();
			lock (_podcastCategoryLock)
			{
				_podcastCategories.Clear();
				foreach (PodcastCategoryInfo cat in categories)
				{
					if (cat != null && cat.Id > 0 && !string.IsNullOrWhiteSpace(cat.Name))
					{
						_podcastCategories[cat.Id] = cat;
					}
				}
			}
			_currentPodcastCategoryId = 0;
			_currentPodcastCategoryName = string.Empty;
			_currentPodcastCategoryOffset = 0;
			_currentPodcastCategoryHasMore = false;
			List<ListItemInfo> items = categories.Select((PodcastCategoryInfo podcastCategoryInfo) => new ListItemInfo
			{
				Type = ListItemType.Category,
				CategoryId = "podcast_cat_" + podcastCategoryInfo.Id,
				CategoryName = podcastCategoryInfo.Name
			}).ToList();
			DisplayListItems(items, request.ViewSource, request.AccessibleName);
			if (items.Count == 0)
			{
				MessageBox.Show(L.T("No podcast categories are available right now."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				UpdateStatusBar(L.T("No podcast categories"));
				return;
			}
			UpdateStatusBar(L.F($"Podcast categories: {items.Count}"));
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			if (!TryHandleOperationCancelled(ex2, L.T("Canceled loading podcast categories")))
			{
				Debug.WriteLine($"[LoadPodcastCategories] 异常: {ex2}");
				MessageBox.Show(L.F($"Could not load podcast categories. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Loading failed"));
			}
		}
	}

	private async Task LoadPodcastsByCategoryAsync(int categoryId, int offset, bool skipSave = false)
	{
		if (categoryId <= 0)
		{
			MessageBox.Show(L.T("Cannot identify the podcast category."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		checked
		{
			string viewSource = string.Empty;
			string accessibleName = L.T("Podcasts");
			try
			{
				UpdateStatusBar(L.T("Loading podcasts…"));
				if (!skipSave)
				{
					SaveNavigationState();
				}
				offset = Math.Max(0, offset);
				string paginationKey = BuildPodcastCategoryPaginationKey(categoryId);
				bool offsetClamped;
				int normalizedOffset = NormalizeOffsetWithCap(paginationKey, PodcastCategoryPageSize, offset, out offsetClamped);
				if (offsetClamped)
				{
					int page = (normalizedOffset / PodcastCategoryPageSize) + 1;
					UpdateStatusBar(L.F($"Page number too high. Moved to page {page}."));
				}
				offset = normalizedOffset;
				if (offset == 0 && !skipSave)
				{
					ClearPodcastCategoryFetchOffsets(categoryId);
				}
				string categoryName = ResolvePodcastCategoryName(categoryId);
				viewSource = $"podcast_cat_{categoryId}:offset{offset}";
				accessibleName = (string.IsNullOrWhiteSpace(categoryName) ? L.T("Podcasts") : (L.F($"{categoryName} podcasts")));
				int logicalOffset = offset;
				int fetchOffsetSeed = ResolvePodcastCategoryFetchOffset(categoryId, logicalOffset);
				ViewLoadRequest request = new ViewLoadRequest(viewSource, accessibleName, L.T("Loading podcasts…"));
				ViewLoadResult<(List<PodcastRadioInfo> Items, bool HasMore, int TotalCount, int FetchOffsetStart, int FetchOffsetNext)> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken token)
				{
					return await FetchPodcastCategoryPageAsync(categoryId, fetchOffsetSeed, token).ConfigureAwait(continueOnCapturedContext: false);
				}, L.T("Canceled loading podcasts")).ConfigureAwait(continueOnCapturedContext: true);
				if (loadResult.IsCanceled)
				{
					return;
				}
				(List<PodcastRadioInfo> Items, bool HasMore, int TotalCount, int FetchOffsetStart, int FetchOffsetNext) data = loadResult.Value;
				List<PodcastRadioInfo> podcasts = data.Items ?? new List<PodcastRadioInfo>();
				int totalCount = Math.Max(data.TotalCount, logicalOffset + podcasts.Count);
				bool hasMore = data.HasMore;
				if (hasMore && totalCount <= logicalOffset + podcasts.Count)
				{
					totalCount = logicalOffset + podcasts.Count + 1;
				}
				bool hasMoreFinal = hasMore;
				SetPodcastCategoryFetchOffset(categoryId, logicalOffset, Math.Max(0, data.FetchOffsetStart));
				if (podcasts.Count > 0)
				{
					SetPodcastCategoryFetchOffset(categoryId, checked(logicalOffset + 50), Math.Max(0, data.FetchOffsetNext));
				}
				int paginationGuardTotal = logicalOffset + podcasts.Count + (hasMoreFinal ? 1 : 0);
				if (TryHandlePaginationEmptyResult(paginationKey, logicalOffset, PodcastCategoryPageSize, paginationGuardTotal, podcasts.Count, hasMoreFinal, viewSource, accessibleName))
				{
					return;
				}
				_currentPodcastCategoryId = categoryId;
				_currentPodcastCategoryName = categoryName;
				_currentPodcastCategoryOffset = logicalOffset;
				_currentPodcastCategoryHasMore = false;
				_currentPodcastCategoryTotalCount = logicalOffset + podcasts.Count + (hasMoreFinal ? 1 : 0);
				int currentPage = unchecked(logicalOffset / 50) + 1;
				int totalPages = Math.Max(1, (int)Math.Ceiling((double)Math.Max(totalCount, logicalOffset + podcasts.Count + (hasMoreFinal ? 1 : 0)) / 50.0));
				await ExecuteOnUiThreadAsync(delegate
				{
					DisplayPodcasts(podcasts, showPagination: false, hasNextPage: false, logicalOffset + 1, preserveSelection: false, viewSource, accessibleName);
					if (podcasts.Count == 0)
					{
						MessageBox.Show(L.T("No podcasts in this category yet."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
						UpdateStatusBar(L.T("No podcasts"));
						return;
					}
					UpdateStatusBar(hasMoreFinal ? L.F($"{accessibleName}: {podcasts.Count} loaded. Loading more…") : L.F($"{accessibleName}: {podcasts.Count} podcasts"));
				});
				if (hasMoreFinal && podcasts.Count > 0)
				{
					LoadRemainingPodcastsByCategoryAsync(categoryId, logicalOffset, data.FetchOffsetNext, podcasts, viewSource, accessibleName, totalCount).SafeFireAndForget("podcast category proactive load");
				}
			}
			catch (Exception ex)
			{
				string paginationKey = BuildPodcastCategoryPaginationKey(categoryId);
				if (TryHandlePaginationOffsetError(ex, paginationKey, offset, PodcastCategoryPageSize, viewSource, accessibleName))
				{
					return;
				}
				if (!TryHandleOperationCancelled(ex, L.T("Canceled loading podcasts")))
				{
					Debug.WriteLine($"[LoadPodcastsByCategory] 异常: {ex}");
					MessageBox.Show(L.F($"Could not load podcasts. {ex.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
					UpdateStatusBar(L.T("Loading failed"));
				}
			}
		}
	}

	private async Task<(List<PodcastRadioInfo> Items, bool HasMore, int TotalCount, int FetchOffsetStart, int FetchOffsetNext)> FetchPodcastCategoryPageAsync(int categoryId, int fetchOffsetSeed, CancellationToken token)
	{
		const int pageSize = PodcastCategoryPageSize;
		int fetchOffset = Math.Max(0, fetchOffsetSeed);
		int fetchOffsetStart = fetchOffset;
		int totalCount = 0;
		bool hasMore = true;
		int safety = 0;
		List<PodcastRadioInfo> podcasts = new List<PodcastRadioInfo>();
		while (podcasts.Count < pageSize && hasMore && !token.IsCancellationRequested && safety < pageSize * 4)
		{
			int need = pageSize - podcasts.Count;
			(List<PodcastRadioInfo> Podcasts, bool HasMore, int TotalCount) batch = await _apiClient.GetPodcastsByCategoryAsync(categoryId, need, fetchOffset, token).ConfigureAwait(continueOnCapturedContext: false);
			token.ThrowIfCancellationRequested();
			List<PodcastRadioInfo> batchItems = batch.Podcasts ?? new List<PodcastRadioInfo>();
			totalCount = Math.Max(totalCount, batch.TotalCount);
			if (batchItems.Count == 0)
			{
				hasMore = batch.HasMore;
				if (hasMore)
				{
					fetchOffset = checked(fetchOffset + Math.Max(1, need));
					safety++;
					continue;
				}
				break;
			}
			podcasts.AddRange(batchItems);
			fetchOffset = checked(fetchOffset + batchItems.Count);
			hasMore = batch.HasMore;
			safety++;
		}
		return (Items: podcasts, HasMore: hasMore, TotalCount: totalCount, FetchOffsetStart: fetchOffsetStart, FetchOffsetNext: fetchOffset);
	}

	private async Task LoadRemainingPodcastsByCategoryAsync(int categoryId, int baseLogicalOffset, int fetchOffsetSeed, List<PodcastRadioInfo> seedItems, string viewSource, string accessibleName, int knownTotalCount)
	{
		using var population = TrackListPopulation();
		CancellationToken viewToken = GetCurrentViewContentToken();
		List<PodcastRadioInfo> all = CloneList(seedItems);
		int fetchOffset = Math.Max(0, fetchOffsetSeed);
		int logicalOffset = checked(baseLogicalOffset + all.Count);
		int totalCount = Math.Max(knownTotalCount, logicalOffset);
		bool hasMore = true;
		int safety = 0;
		try
		{
			while (hasMore && safety < 200)
			{
				viewToken.ThrowIfCancellationRequested();
				if (!string.Equals(_currentViewSource, viewSource, StringComparison.OrdinalIgnoreCase))
				{
					return;
				}
				UpdateStatusBar(L.T("Loading more podcasts…"));
				var page = await FetchPodcastCategoryPageAsync(categoryId, fetchOffset, viewToken).ConfigureAwait(continueOnCapturedContext: false);
				List<PodcastRadioInfo> pageItems = page.Items ?? new List<PodcastRadioInfo>();
				if (pageItems.Count == 0)
				{
					hasMore = false;
					break;
				}
				all.AddRange(pageItems);
				fetchOffset = Math.Max(0, page.FetchOffsetNext);
				logicalOffset = checked(baseLogicalOffset + all.Count);
				totalCount = Math.Max(Math.Max(totalCount, page.TotalCount), logicalOffset);
				hasMore = page.HasMore;
				SetPodcastCategoryFetchOffset(categoryId, logicalOffset, fetchOffset);
				if (pageItems.Count < PodcastCategoryPageSize)
				{
					hasMore = false;
				}
				bool currentHasMore = hasMore;
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!viewToken.IsCancellationRequested && string.Equals(_currentViewSource, viewSource, StringComparison.OrdinalIgnoreCase))
					{
						_currentPodcastCategoryId = categoryId;
						_currentPodcastCategoryOffset = baseLogicalOffset;
						_currentPodcastCategoryHasMore = false;
						_currentPodcastCategoryTotalCount = baseLogicalOffset + all.Count + (currentHasMore ? 1 : 0);
						PatchPodcasts(all, baseLogicalOffset + 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: -1, allowSelection: false);
						UpdateStatusBar(currentHasMore ? L.F($"{accessibleName}: {_currentPodcasts.Count} loaded. Loading more…") : L.F($"{accessibleName}: {_currentPodcasts.Count} podcasts"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				safety++;
				await Task.Yield();
			}
		}
		catch (Exception ex)
		{
			if (!TryHandleOperationCancelled(ex, L.T("Canceled loading podcasts")))
			{
				Debug.WriteLine($"[LoadPodcastsByCategory] 自动加载更多失败: {ex}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!viewToken.IsCancellationRequested && string.Equals(_currentViewSource, viewSource, StringComparison.OrdinalIgnoreCase))
					{
						UpdateStatusBar(L.T("Could not load more podcasts. Refresh to retry."));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task LoadNewAlbums()
	{
		try
		{
			ViewLoadRequest request = new ViewLoadRequest("new_albums", L.T("New albums"), L.T("Loading new album releases…"));
			ViewLoadResult<List<AlbumInfo>?> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken token)
			{
				List<AlbumInfo> albums = await _apiClient.GetNewAlbumsAsync().ConfigureAwait(continueOnCapturedContext: false);
				token.ThrowIfCancellationRequested();
				return albums ?? new List<AlbumInfo>();
			}, L.T("Canceled loading new albums")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				List<AlbumInfo> albumsResult = loadResult.Value ?? new List<AlbumInfo>();
				DisplayAlbums(albumsResult, preserveSelection: false, request.ViewSource, request.AccessibleName);
				UpdateStatusBar((albumsResult.Count == 0) ? L.T("New albums") : L.F($"New albums loaded: {albumsResult.Count}"));
				Debug.WriteLine($"[LoadNewAlbums] 成功加载 {albumsResult.Count} 个新专辑");
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (!TryHandleOperationCancelled(ex3, L.T("Canceled loading new albums")))
			{
				Debug.WriteLine($"[LoadNewAlbums] 异常: {ex3}");
				MessageBox.Show(L.F($"Could not load new albums. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Loading failed"));
			}
		}
	}


}
}
