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
	private async Task<(List<SongInfo> Songs, List<PlaylistInfo> Playlists)> FetchDailyRecommendBundleAsync(CancellationToken token, bool allowCache = true)
	{
		if (!IsUserLoggedIn())
		{
			return (Songs: new List<SongInfo>(), Playlists: new List<PlaylistInfo>());
		}
		if (allowCache && _dailyRecommendSongsCache != null && _dailyRecommendPlaylistsCache != null && IsRecommendationCacheFresh(_dailyRecommendSongsFetchedUtc) && IsRecommendationCacheFresh(_dailyRecommendPlaylistsFetchedUtc))
		{
			return (Songs: _dailyRecommendSongsCache, Playlists: _dailyRecommendPlaylistsCache);
		}
                Task<List<SongInfo>> songsTask = _apiClient.GetDailyRecommendSongsAsync(token);
                Task<List<PlaylistInfo>> playlistsTask = _apiClient.GetDailyRecommendPlaylistsAsync();
                await Task.WhenAll(songsTask, playlistsTask).ConfigureAwait(continueOnCapturedContext: false);
                token.ThrowIfCancellationRequested();
                List<SongInfo> songs = await songsTask.ConfigureAwait(false);
                List<PlaylistInfo> playlists = await playlistsTask.ConfigureAwait(false);
                _dailyRecommendSongsCache = CloneList(songs);
                _dailyRecommendPlaylistsCache = CloneList(playlists);
		_dailyRecommendSongsFetchedUtc = (_dailyRecommendPlaylistsFetchedUtc = DateTime.UtcNow);
		_dailyRecommendCacheFetchedUtc = _dailyRecommendSongsFetchedUtc;
		return (Songs: _dailyRecommendSongsCache, Playlists: _dailyRecommendPlaylistsCache);
	}

	private async Task<(List<PlaylistInfo> Playlists, List<SongInfo> Songs)> FetchPersonalizedBundleAsync(CancellationToken token, bool allowCache = true)
	{
		if (allowCache && _personalizedPlaylistsCache != null && _personalizedNewSongsCache != null && IsRecommendationCacheFresh(_personalizedCacheFetchedUtc))
		{
			return (Playlists: _personalizedPlaylistsCache, Songs: _personalizedNewSongsCache);
		}
                Task<List<PlaylistInfo>> playlistsTask = _apiClient.GetPersonalizedPlaylistsAsync();
                Task<List<SongInfo>> songsTask = _apiClient.GetPersonalizedNewSongsAsync(20);
                await Task.WhenAll(playlistsTask, songsTask).ConfigureAwait(continueOnCapturedContext: false);
                token.ThrowIfCancellationRequested();
                List<PlaylistInfo> playlists = await playlistsTask.ConfigureAwait(false);
                List<SongInfo> songs = await songsTask.ConfigureAwait(false);
                _personalizedPlaylistsCache = CloneList(playlists);
                _personalizedNewSongsCache = CloneList(songs);
		_personalizedCacheFetchedUtc = DateTime.UtcNow;
		return (Playlists: _personalizedPlaylistsCache, Songs: _personalizedNewSongsCache);
	}

	private async Task LoadDailyRecommend(int pendingFocusIndex = -1)
	{
		try
		{
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			ViewLoadRequest request = new ViewLoadRequest("daily_recommend", L.T("Daily recommendations"), L.T("Loading daily recommendations…"), cancelActiveNavigation: true, pendingFocusIndex: requestFocusIndex);
			ViewLoadResult<(List<ListItemInfo> Items, string StatusText)> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken viewToken)
			{
				(List<SongInfo> Songs, List<PlaylistInfo> Playlists) bundle = await FetchDailyRecommendBundleAsync(viewToken);
				viewToken.ThrowIfCancellationRequested();
				int songCount = bundle.Songs?.Count ?? 0;
				int playlistCount = bundle.Playlists?.Count ?? 0;
				_homeCachedDailyRecommendSongCount = songCount;
				_homeCachedDailyRecommendPlaylistCount = playlistCount;
				List<ListItemInfo> items = new List<ListItemInfo>
				{
					new ListItemInfo
					{
						Type = ListItemType.Category,
						CategoryId = "daily_recommend_songs",
						CategoryName = L.T("Daily song recommendations"),
						ItemCount = ((songCount > 0) ? new int?(songCount) : ((int?)null)),
						ItemUnit = ((songCount > 0) ? L.T("songs") : null)
					},
					new ListItemInfo
					{
						Type = ListItemType.Category,
						CategoryId = "daily_recommend_playlists",
						CategoryName = L.T("Daily playlist recommendations"),
						ItemCount = ((playlistCount > 0) ? new int?(playlistCount) : ((int?)null)),
						ItemUnit = ((playlistCount > 0) ? L.T("items") : null)
					}
				};
				string status = ((checked(songCount + playlistCount) > 0) ? L.F($"Daily recommendations. Songs: {songCount} / Playlists: {playlistCount}") : L.T("Daily recommendations"));
				return (Items: items, StatusText: status);
			}, L.T("Canceled loading daily recommendations")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				(List<ListItemInfo> Items, string StatusText) data = loadResult.Value;
				DisplayListItems(data.Items, request.ViewSource, request.AccessibleName, preserveSelection: true);
				UpdateStatusBar(data.StatusText);
				FocusListAfterEnrich(request.PendingFocusIndex, request.ViewSource);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			Debug.WriteLine($"[LoadDailyRecommend] 异常: {ex3}");
			throw;
		}
	}

	private async Task LoadPersonalized(int pendingFocusIndex = -1)
	{
		try
		{
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			ViewLoadRequest request = new ViewLoadRequest("personalized", L.T("For you"), L.T("Loading recommendations for you…"), cancelActiveNavigation: true, pendingFocusIndex: requestFocusIndex);
			ViewLoadResult<(List<ListItemInfo> Items, string StatusText)> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken viewToken)
			{
				(List<PlaylistInfo> Playlists, List<SongInfo> Songs) bundle = await FetchPersonalizedBundleAsync(viewToken);
				viewToken.ThrowIfCancellationRequested();
				int playlistCount = bundle.Playlists?.Count ?? 0;
				int songCount = bundle.Songs?.Count ?? 0;
				_homeCachedPersonalizedPlaylistCount = playlistCount;
				_homeCachedPersonalizedSongCount = songCount;
				List<ListItemInfo> items = new List<ListItemInfo>
				{
					new ListItemInfo
					{
						Type = ListItemType.Category,
						CategoryId = "personalized_newsongs",
						CategoryName = L.T("Recommended new songs"),
						ItemCount = ((songCount > 0) ? new int?(songCount) : ((int?)null)),
						ItemUnit = ((songCount > 0) ? L.T("songs") : null)
					},
					new ListItemInfo
					{
						Type = ListItemType.Category,
						CategoryId = "personalized_playlists",
						CategoryName = L.T("Recommended playlists"),
						ItemCount = ((playlistCount > 0) ? new int?(playlistCount) : ((int?)null)),
						ItemUnit = ((playlistCount > 0) ? L.T("items") : null)
					}
				};
				string status = ((checked(playlistCount + songCount) > 0) ? L.F($"For you. Playlists: {playlistCount} / Songs: {songCount}") : L.T("For you"));
				return (Items: items, StatusText: status);
			}, L.T("Canceled loading personalized recommendations")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				(List<ListItemInfo> Items, string StatusText) data = loadResult.Value;
				DisplayListItems(data.Items, request.ViewSource, request.AccessibleName, preserveSelection: true);
				UpdateStatusBar(data.StatusText);
				FocusListAfterEnrich(request.PendingFocusIndex, request.ViewSource);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			Debug.WriteLine($"[LoadPersonalized] 异常: {ex3}");
			throw;
		}
	}

	private async Task LoadPersonalFm(int pendingFocusIndex = -1)
	{
		if (!IsUserLoggedIn())
		{
			MessageBox.Show(L.T("Sign in to use Personal FM."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			await LoadHomePageAsync(skipSave: true, showErrorDialog: false);
			return;
		}
		try
		{
			var mode = CapturePersonalFmMode();
			int requestFocusIndex = ResolvePersonalFmFocusIndexForEntry(pendingFocusIndex);
			ViewLoadRequest request = new ViewLoadRequest(PersonalFmCategoryId, PersonalFmAccessibleName, L.T("Loading Personal FM…"), cancelActiveNavigation: true, pendingFocusIndex: requestFocusIndex);
			ViewLoadResult<List<SongInfo>> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken viewToken)
			{
				try
				{
					viewToken.ThrowIfCancellationRequested();
					mode.Token.ThrowIfCancellationRequested();
					List<SongInfo> cachedSongs = GetPersonalFmCachedSongsSnapshot();
					if (cachedSongs.Count > 0)
					{
						return cachedSongs;
					}
					SongInfo firstSong = await FetchNextPersonalFmSongAsync(viewToken, allowDuplicateFallback: true).ConfigureAwait(continueOnCapturedContext: false);
					if (firstSong == null)
					{
						return new List<SongInfo>();
					}
					List<SongInfo> initialSongs = new List<SongInfo> { firstSong };
					lock (_personalFmStateLock)
					{
						viewToken.ThrowIfCancellationRequested();
						mode.Token.ThrowIfCancellationRequested();
						if (mode.Generation != _personalFmModeGeneration) throw new OperationCanceledException();
						ResetPersonalFmCache(initialSongs, focusedIndex: 0);
					}
					return CloneList(initialSongs);
				}
				catch (Exception) when (mode.Token.IsCancellationRequested || mode.Generation != _personalFmModeGeneration)
				{
					// A new mode owns the list and its status. Do not let the superseded load
					// promote an error placeholder or announce cancellation over its result.
					return new List<SongInfo>();
				}
			}, L.T("Canceled loading Personal FM")).ConfigureAwait(continueOnCapturedContext: true);
			if (loadResult.IsCanceled || mode.Token.IsCancellationRequested || mode.Generation != _personalFmModeGeneration)
			{
				return;
			}
			List<SongInfo> songs = CloneList(loadResult.Value ?? new List<SongInfo>());
			ApplyViewSourceToSongs(songs, PersonalFmCategoryId);
			if (songs.Count == 0)
			{
				ShowListRetryPlaceholderCore(PersonalFmCategoryId, PersonalFmAccessibleName, PersonalFmAccessibleName, announceHeader: true, suppressFocus: false);
				UpdateStatusBar(L.T("No Personal FM tracks. Refresh to try again."));
				return;
			}
			int effectiveFocusIndex = ResolvePersonalFmFocusIndexForEntry(request.PendingFocusIndex, songs.Count);
			RequestListFocus(PersonalFmCategoryId, effectiveFocusIndex);
			DisplaySongs(songs, showPagination: false, hasNextPage: false, 1, preserveSelection: false, PersonalFmCategoryId, PersonalFmAccessibleName, skipAvailabilityCheck: false, announceHeader: true, suppressFocus: false);
			ResetPersonalFmCache(songs, effectiveFocusIndex);
			UpdateStatusBar(PersonalFmStatusName + L.F($". Songs: {songs.Count}"));
			FocusListAfterEnrich(effectiveFocusIndex, PersonalFmCategoryId);
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (TryHandleOperationCancelled(ex3, L.T("Canceled loading Personal FM")))
			{
				return;
			}
			Debug.WriteLine($"[LoadPersonalFm] 异常: {ex3}");
			MessageBox.Show(L.F($"Could not load Personal FM. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not load Personal FM"));
			ShowListRetryPlaceholderCore(PersonalFmCategoryId, resultListView?.AccessibleName, PersonalFmAccessibleName, announceHeader: true, suppressFocus: false);
		}
	}

	private async Task LoadToplist(int pendingFocusIndex = 0, int offset = 0, bool skipSave = false)
	{
		try
		{
			List<PlaylistInfo> cached;
			lock (_toplistCacheLock)
			{
				cached = (_toplistCache.Count > 0) ? new List<PlaylistInfo>(_toplistCache) : null;
			}
			if (cached != null && cached.Count > 0)
			{
				bool offsetClamped;
				int normalizedOffset = NormalizeOffsetWithTotal(cached.Count, ToplistPageSize, offset, out offsetClamped);
				if (offsetClamped)
				{
					int page = (normalizedOffset / ToplistPageSize) + 1;
					UpdateStatusBar(L.F($"Page number too high. Moved to page {page}."));
				}
			}
			offset = 0;
			if (!skipSave)
			{
				SaveNavigationState();
			}
			string viewSource = BuildToplistViewSource(offset);
			const int page2 = 1;
			ViewLoadRequest request = new ViewLoadRequest(viewSource, L.T("Official charts"), L.T("Loading official charts…"), cancelActiveNavigation: true, pendingFocusIndex);
			ViewLoadResult<SearchViewData<PlaylistInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("Toplist", request.ViewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(L.T("Official charts"), "歌单", page2, offset + 1, _currentPlaylists));
				}
			}, L.T("Canceled loading charts")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<PlaylistInfo> skeleton = loadResult.Value;
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplayPlaylists(skeleton.Items, preserveSelection: false, request.ViewSource, request.AccessibleName, skeleton.StartIndex, showPagination: false, hasNextPage: false, announceHeader: false, suppressFocus: true);
				}
				UpdateStatusBar(request.LoadingText);
				EnrichToplistAsync(request.ViewSource, request.AccessibleName, request.PendingFocusIndex, offset);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (TryHandleOperationCancelled(ex3, L.T("Canceled loading charts")))
			{
				return;
			}
			Debug.WriteLine($"[LoadToplist] 异常: {ex3}");
			throw;
		}
	}

	private async Task EnrichToplistAsync(string viewSource, string accessibleName, int pendingFocusIndex, int offset)
	{
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("Toplist", viewSource))
		{
			try
			{
				List<PlaylistInfo> playlists;
				lock (_toplistCacheLock)
				{
					playlists = (_toplistCache.Count > 0) ? new List<PlaylistInfo>(_toplistCache) : null;
				}
				if (playlists == null)
				{
					playlists = (await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetToplistAsync(), "toplist", viewToken, delegate(int attempt, Exception _)
					{
						SafeInvoke(delegate
						{
							UpdateStatusBar(L.F($"Could not load charts. Retrying (attempt {attempt})…"));
						});
					}).ConfigureAwait(continueOnCapturedContext: true)) ?? new List<PlaylistInfo>();
					lock (_toplistCacheLock)
					{
						_toplistCache.Clear();
						_toplistCache.AddRange(playlists);
					}
				}
				int totalCount = playlists.Count;
				int normalizedOffset = 0;
				List<PlaylistInfo> pageItems = playlists;
				bool hasMore = false;
				string paginationKey = BuildToplistPaginationKey();
				if (TryHandlePaginationEmptyResult(paginationKey, normalizedOffset, ToplistPageSize, totalCount, pageItems.Count, hasMore, viewSource, accessibleName))
				{
					return;
				}
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载排行榜"))
					{
						_currentPlaylists = CloneList(pageItems);
						_currentToplistHasMore = false;
						_currentToplistTotalCount = Math.Max(totalCount, _currentPlaylists.Count);
						PatchPlaylists(_currentPlaylists, 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex);
						FocusListAfterEnrich((pendingFocusIndex >= 0) ? pendingFocusIndex : (-1), viewSource);
						if (_currentPlaylists.Count == 0)
						{
							MessageBox.Show(L.T("No chart data available."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
							UpdateStatusBar(L.T("No charts"));
						}
						else if (totalCount > 0)
						{
							UpdateStatusBar(L.F($"Official charts: {_currentPlaylists.Count}"));
						}
						else
						{
							UpdateStatusBar(L.F($"Charts loaded on this page: {_currentPlaylists.Count}"));
						}
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Playlists);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading charts")))
				{
					return;
				}
				Debug.WriteLine($"[LoadToplist] 异常: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载排行榜"))
					{
						MessageBox.Show(L.F($"Could not load charts. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Could not load charts"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task LoadDailyRecommendSongs(int pendingFocusIndex = -1)
	{
		try
		{
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			ViewLoadRequest request = new ViewLoadRequest("daily_recommend_songs", L.T("Daily song recommendations"), L.T("Loading daily song recommendations…"), cancelActiveNavigation: true, pendingFocusIndex: requestFocusIndex);
			if (!(await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("DailyRecommendSongs", request.ViewSource))
				{
					return Task.FromResult(result: true);
				}
			}, L.T("Canceled loading daily song recommendations")).ConfigureAwait(continueOnCapturedContext: true)).IsCanceled)
			{
				List<SongInfo> cachedSongs = (IsRecommendationCacheFresh(_dailyRecommendSongsFetchedUtc) ? _dailyRecommendSongsCache : null);
				if (cachedSongs != null && cachedSongs.Count > 0)
				{
					DisplaySongs(cachedSongs, showPagination: false, hasNextPage: false, 1, preserveSelection: true, request.ViewSource, request.AccessibleName, skipAvailabilityCheck: true);
					UpdateStatusBar(L.F($"Daily song recommendations (cached): {cachedSongs.Count}. Refreshing…"));
					FocusListAfterEnrich(request.PendingFocusIndex, request.ViewSource);
				}
				else
				{
					UpdateStatusBar(request.LoadingText);
				}
				EnrichDailyRecommendSongsAsync(request.ViewSource, request.AccessibleName, request.PendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (TryHandleOperationCancelled(ex3, L.T("Canceled loading daily song recommendations")))
			{
				return;
			}
			Debug.WriteLine($"[LoadDailyRecommendSongs] 异常: {ex3}");
			throw;
		}
	}

	private async Task EnrichDailyRecommendSongsAsync(string viewSource, string accessibleName, int pendingFocusIndex)
	{
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("DailyRecommendSongs", viewSource))
		{
			try
			{
				if (_dailyRecommendSongsCache != null && _dailyRecommendSongsCache.Count > 0 && IsRecommendationCacheFresh(_dailyRecommendSongsFetchedUtc))
				{
					List<SongInfo> cachedSongs = _dailyRecommendSongsCache;
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(viewToken, "每日推荐歌曲"))
						{
							DisplaySongs(cachedSongs, showPagination: false, hasNextPage: false, 1, preserveSelection: true, viewSource, accessibleName, skipAvailabilityCheck: false, announceHeader: false);
							FocusListAfterEnrich(pendingFocusIndex, viewSource);
							UpdateStatusBar((cachedSongs.Count == 0) ? L.T("No daily song recommendations") : L.F($"Daily song recommendations (cached): {cachedSongs.Count}"));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
					return;
				}
                List<SongInfo> songsResult = (await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetDailyRecommendSongsAsync(ct), "daily_recommend:songs", viewToken, delegate(int attempt, Exception _)
				{
					SafeInvoke(delegate
					{
						UpdateStatusBar(L.F($"Could not load daily song recommendations. Retrying (attempt {attempt})…"));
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
					if (!ShouldAbortViewRender(viewToken, "每日推荐歌曲"))
					{
						DisplaySongs(songsResult, showPagination: false, hasNextPage: false, 1, preserveSelection: true, viewSource, accessibleName, skipAvailabilityCheck: false, announceHeader: false);
						FocusListAfterEnrich(pendingFocusIndex, viewSource);
						if (songsResult.Count == 0)
						{
							MessageBox.Show(L.T("No song recommendations today."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
							UpdateStatusBar(L.T("No daily song recommendations"));
						}
						else
						{
							UpdateStatusBar(L.F($"Songs loaded: {songsResult.Count}"));
						}
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Songs);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading daily song recommendations")))
				{
					return;
				}
				Debug.WriteLine($"[LoadDailyRecommendSongs] 异常: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "每日推荐歌曲"))
					{
						MessageBox.Show(L.F($"Could not load daily song recommendations. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Could not load daily song recommendations"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task LoadDailyRecommendPlaylists(int pendingFocusIndex = -1)
	{
		try
		{
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			ViewLoadRequest request = new ViewLoadRequest("daily_recommend_playlists", L.T("Daily playlist recommendations"), L.T("Loading daily playlist recommendations…"), cancelActiveNavigation: true, pendingFocusIndex: requestFocusIndex);
			if (!(await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("DailyRecommendPlaylists", request.ViewSource))
				{
					return Task.FromResult(result: true);
				}
			}, L.T("Canceled loading daily playlist recommendations")).ConfigureAwait(continueOnCapturedContext: true)).IsCanceled)
			{
				List<PlaylistInfo> cachedPlaylists = (IsRecommendationCacheFresh(_dailyRecommendPlaylistsFetchedUtc) ? _dailyRecommendPlaylistsCache : null);
				if (cachedPlaylists != null && cachedPlaylists.Count > 0)
				{
					DisplayPlaylists(cachedPlaylists, preserveSelection: true, request.ViewSource, request.AccessibleName, 1, showPagination: false, hasNextPage: false, announceHeader: false);
					UpdateStatusBar(L.F($"Daily playlist recommendations (cached): {cachedPlaylists.Count}. Refreshing…"));
					FocusListAfterEnrich(request.PendingFocusIndex, request.ViewSource);
				}
				else
				{
					UpdateStatusBar(request.LoadingText);
				}
				EnrichDailyRecommendPlaylistsAsync(request.ViewSource, request.AccessibleName, request.PendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (TryHandleOperationCancelled(ex3, L.T("Canceled loading daily playlist recommendations")))
			{
				return;
			}
			Debug.WriteLine($"[LoadDailyRecommendPlaylists] 异常: {ex3}");
			throw;
		}
	}

	private async Task EnrichDailyRecommendPlaylistsAsync(string viewSource, string accessibleName, int pendingFocusIndex)
	{
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("DailyRecommendPlaylists", viewSource))
		{
			try
			{
				if (_dailyRecommendPlaylistsCache != null && _dailyRecommendPlaylistsCache.Count > 0 && IsRecommendationCacheFresh(_dailyRecommendPlaylistsFetchedUtc))
				{
					List<PlaylistInfo> cachedPlaylists = _dailyRecommendPlaylistsCache;
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(viewToken, "每日推荐歌单"))
						{
							DisplayPlaylists(cachedPlaylists, preserveSelection: true, viewSource, accessibleName, 1, showPagination: false, hasNextPage: false, announceHeader: false);
							FocusListAfterEnrich(pendingFocusIndex, viewSource);
							UpdateStatusBar((cachedPlaylists.Count == 0) ? L.T("No daily playlist recommendations") : L.F($"Daily playlist recommendations (cached): {cachedPlaylists.Count}"));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
					return;
				}
				List<PlaylistInfo> playlistsResult = (await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetDailyRecommendPlaylistsAsync(), "daily_recommend:playlists", viewToken, delegate(int attempt, Exception _)
				{
					SafeInvoke(delegate
					{
						UpdateStatusBar(L.F($"Could not load daily playlist recommendations. Retrying (attempt {attempt})…"));
					});
				}).ConfigureAwait(continueOnCapturedContext: true)) ?? new List<PlaylistInfo>();
				_dailyRecommendPlaylistsCache = CloneList(playlistsResult);
				_dailyRecommendPlaylistsFetchedUtc = DateTime.UtcNow;
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "每日推荐歌单"))
					{
						DisplayPlaylists(playlistsResult, preserveSelection: true, viewSource, accessibleName, 1, showPagination: false, hasNextPage: false, announceHeader: false);
						FocusListAfterEnrich(pendingFocusIndex, viewSource);
						if (playlistsResult.Count == 0)
						{
							MessageBox.Show(L.T("No playlist recommendations today."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
							UpdateStatusBar(L.T("No daily playlist recommendations"));
						}
						else
						{
							UpdateStatusBar(L.F($"Playlists loaded: {playlistsResult.Count}"));
						}
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Playlists);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading daily playlist recommendations")))
				{
					return;
				}
				Debug.WriteLine($"[LoadDailyRecommendPlaylists] 异常: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "每日推荐歌单"))
					{
						MessageBox.Show(L.F($"Could not load daily playlist recommendations. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Could not load daily playlist recommendations"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task LoadPersonalizedPlaylists(int pendingFocusIndex = -1)
	{
		try
		{
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			ViewLoadRequest request = new ViewLoadRequest("personalized_playlists", L.T("Recommended playlists"), L.T("Loading recommended playlists…"), cancelActiveNavigation: true, pendingFocusIndex: requestFocusIndex);
			if (!(await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("PersonalizedPlaylists", request.ViewSource))
				{
					return Task.FromResult(result: true);
				}
			}, L.T("Canceled loading recommended playlists")).ConfigureAwait(continueOnCapturedContext: true)).IsCanceled)
			{
				List<PlaylistInfo> cachedPlaylists = (IsRecommendationCacheFresh(_personalizedCacheFetchedUtc) ? _personalizedPlaylistsCache : null);
				if (cachedPlaylists != null && cachedPlaylists.Count > 0)
				{
					DisplayPlaylists(cachedPlaylists, preserveSelection: true, request.ViewSource, request.AccessibleName, 1, showPagination: false, hasNextPage: false, announceHeader: false);
					UpdateStatusBar(L.F($"Recommended playlists (cached): {cachedPlaylists.Count}. Refreshing…"));
					FocusListAfterEnrich(request.PendingFocusIndex, request.ViewSource);
				}
				else
				{
					UpdateStatusBar(request.LoadingText);
				}
				EnrichPersonalizedPlaylistsAsync(request.ViewSource, request.AccessibleName, request.PendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (TryHandleOperationCancelled(ex3, L.T("Canceled loading recommended playlists")))
			{
				return;
			}
			Debug.WriteLine($"[LoadPersonalizedPlaylists] 异常: {ex3}");
			throw;
		}
	}

	private async Task EnrichPersonalizedPlaylistsAsync(string viewSource, string accessibleName, int pendingFocusIndex)
	{
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("PersonalizedPlaylists", viewSource))
		{
			try
			{
				if (_personalizedPlaylistsCache != null && _personalizedPlaylistsCache.Count > 0 && IsRecommendationCacheFresh(_personalizedCacheFetchedUtc))
				{
					List<PlaylistInfo> cachedPlaylists = _personalizedPlaylistsCache;
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(viewToken, "推荐歌单"))
						{
							DisplayPlaylists(cachedPlaylists, preserveSelection: true, viewSource, accessibleName, 1, showPagination: false, hasNextPage: false, announceHeader: false);
							FocusListAfterEnrich(pendingFocusIndex, viewSource);
							UpdateStatusBar((cachedPlaylists.Count == 0) ? L.T("No recommended playlists") : L.F($"Recommended playlists (cached): {cachedPlaylists.Count}"));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
					return;
				}
				List<PlaylistInfo> playlistsResult = (await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetPersonalizedPlaylistsAsync(), "personalized:playlists", viewToken, delegate(int attempt, Exception _)
				{
					SafeInvoke(delegate
					{
						UpdateStatusBar(L.F($"Could not load recommended playlists. Retrying (attempt {attempt})…"));
					});
				}).ConfigureAwait(continueOnCapturedContext: true)) ?? new List<PlaylistInfo>();
				_personalizedPlaylistsCache = CloneList(playlistsResult);
				_personalizedCacheFetchedUtc = DateTime.UtcNow;
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "推荐歌单"))
					{
						DisplayPlaylists(playlistsResult, preserveSelection: true, viewSource, accessibleName, 1, showPagination: false, hasNextPage: false, announceHeader: false);
						FocusListAfterEnrich(pendingFocusIndex, viewSource);
						if (playlistsResult.Count == 0)
						{
							MessageBox.Show(L.T("No recommended playlists."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
							UpdateStatusBar(L.T("No recommended playlists"));
						}
						else
						{
							UpdateStatusBar(L.F($"Playlists loaded: {playlistsResult.Count}"));
						}
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Playlists);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading recommended playlists")))
				{
					return;
				}
				Debug.WriteLine($"[LoadPersonalizedPlaylists] 异常: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "推荐歌单"))
					{
						MessageBox.Show(L.F($"Could not load recommended playlists. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Could not load recommended playlists"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task LoadPersonalizedNewSongs(int pendingFocusIndex = -1)
	{
		try
		{
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			ViewLoadRequest request = new ViewLoadRequest("personalized_newsongs", L.T("Recommended new songs"), L.T("Loading new song recommendations…"), cancelActiveNavigation: true, pendingFocusIndex: requestFocusIndex);
			if (!(await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("PersonalizedNewSongs", request.ViewSource))
				{
					return Task.FromResult(result: true);
				}
			}, L.T("Canceled loading new song recommendations")).ConfigureAwait(continueOnCapturedContext: true)).IsCanceled)
			{
				List<SongInfo> cachedSongs = (IsRecommendationCacheFresh(_personalizedCacheFetchedUtc) ? _personalizedNewSongsCache : null);
				if (cachedSongs != null && cachedSongs.Count > 0)
				{
					DisplaySongs(cachedSongs, showPagination: false, hasNextPage: false, 1, preserveSelection: true, request.ViewSource, request.AccessibleName, skipAvailabilityCheck: false, announceHeader: false);
					UpdateStatusBar(L.F($"Recommended new songs (cached): {cachedSongs.Count}. Refreshing…"));
					FocusListAfterEnrich(request.PendingFocusIndex, request.ViewSource);
				}
				else
				{
					UpdateStatusBar(request.LoadingText);
				}
				EnrichPersonalizedNewSongsAsync(request.ViewSource, request.AccessibleName, request.PendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			if (TryHandleOperationCancelled(ex3, L.T("Canceled loading new song recommendations")))
			{
				return;
			}
			Debug.WriteLine($"[LoadPersonalizedNewSongs] 异常: {ex3}");
			throw;
		}
	}

	private async Task EnrichPersonalizedNewSongsAsync(string viewSource, string accessibleName, int pendingFocusIndex)
	{
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("PersonalizedNewSongs", viewSource))
		{
			try
			{
				if (_personalizedNewSongsCache != null && _personalizedNewSongsCache.Count > 0 && IsRecommendationCacheFresh(_personalizedCacheFetchedUtc))
				{
					List<SongInfo> cachedSongs = _personalizedNewSongsCache;
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(viewToken, "推荐新歌"))
						{
							DisplaySongs(cachedSongs, showPagination: false, hasNextPage: false, 1, preserveSelection: true, viewSource, accessibleName, skipAvailabilityCheck: false, announceHeader: false);
							FocusListAfterEnrich(pendingFocusIndex, viewSource);
							UpdateStatusBar((cachedSongs.Count == 0) ? L.T("No recommended new songs") : L.F($"Recommended new songs (cached): {cachedSongs.Count}"));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
					return;
				}
				List<SongInfo> songsResult = (await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetPersonalizedNewSongsAsync(20), "personalized:newsongs", viewToken, delegate(int attempt, Exception _)
				{
					SafeInvoke(delegate
					{
						UpdateStatusBar(L.F($"Could not load recommended new songs. Retrying (attempt {attempt})…"));
					});
				}).ConfigureAwait(continueOnCapturedContext: true)) ?? new List<SongInfo>();
				_personalizedNewSongsCache = CloneList(songsResult);
				_personalizedCacheFetchedUtc = DateTime.UtcNow;
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "推荐新歌"))
					{
						DisplaySongs(songsResult, showPagination: false, hasNextPage: false, 1, preserveSelection: true, viewSource, accessibleName, skipAvailabilityCheck: false, announceHeader: false);
						FocusListAfterEnrich(pendingFocusIndex, viewSource);
						if (songsResult.Count == 0)
						{
							MessageBox.Show(L.T("No recommended new songs."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
							UpdateStatusBar(L.T("No recommended new songs"));
						}
						else
						{
							UpdateStatusBar(L.F($"Songs loaded: {songsResult.Count}"));
						}
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Songs);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading new song recommendations")))
				{
					return;
				}
				Debug.WriteLine($"[LoadPersonalizedNewSongs] 异常: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "推荐新歌"))
					{
						MessageBox.Show(L.F($"Could not load recommended new songs. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Could not load recommended new songs"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

}
}
