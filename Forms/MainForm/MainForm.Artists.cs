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
using YTPlayer.Utils;
#pragma warning disable CS0219, CS8600, CS8601, CS8602, CS8603, CS8604, CS8618, CS8622, CS8625, CS8632, CS4014

namespace YTPlayer
{
public partial class MainForm
{
	private void ConfigureListViewForArtists()
	{
		DisableVirtualSongList();
		columnHeader0.Text = string.Empty;
		columnHeader1.Text = string.Empty;
		columnHeader2.Text = string.Empty;
		columnHeader3.Text = string.Empty;
		columnHeader4.Text = string.Empty;
		columnHeader5.Text = string.Empty;
	}

	private static string BuildArtistStatsLabel(int musicCount, int albumCount)
	{
		bool flag = musicCount > 0;
		bool flag2 = albumCount > 0;
		if (flag && flag2)
		{
			return L.F($"Songs: {musicCount} / Albums: {albumCount}");
		}
		if (flag)
		{
			return L.F($"Song {musicCount}");
		}
		if (flag2)
		{
			return L.F($"Album {albumCount}");
		}
		return string.Empty;
	}

	private static string ResolveArtistIntroText(ArtistInfo? artist)
	{
		if (artist == null)
		{
			return string.Empty;
		}
		if (!string.IsNullOrWhiteSpace(artist.Description))
		{
			return artist.Description;
		}
		if (!string.IsNullOrWhiteSpace(artist.BriefDesc))
		{
			return artist.BriefDesc;
		}
		return string.Empty;
	}

	private void DisplayArtists(List<ArtistInfo> artists, bool showPagination = false, bool hasNextPage = false, int startIndex = 1, bool preserveSelection = false, string? viewSource = null, string? accessibleName = null, bool announceHeader = true, bool suppressFocus = false, bool allowSelection = true)
	{
		MarkListViewLayoutDataChanged();
		CancellationToken currentViewContentToken = GetCurrentViewContentToken();
		if (ShouldAbortViewRender(currentViewContentToken, "DisplayArtists"))
		{
			return;
		}
		ResetPendingListFocusIfViewChanged(viewSource);
		UpdateSequenceStartIndex(startIndex);
		int num = -1;
		if (preserveSelection && resultListView.SelectedIndices.Count > 0)
		{
			num = resultListView.SelectedIndices[0];
		}
		List<ArtistInfo> list = (_currentArtists = CloneList(artists));
		_currentSongs.Clear();
		_currentPlaylists.Clear();
		_currentAlbums.Clear();
		_currentListItems.Clear();
		_currentPodcasts.Clear();
		_currentPodcastSounds.Clear();
		_currentPodcast = null;
		ApplyArtistSubscriptionStates(list);
		bool flag = list.Count > 0;
		if (!flag)
		{
			if (ShouldAbortViewRender(currentViewContentToken, "DisplayArtists"))
			{
				return;
			}
			ConfigureListViewForArtists();
			ShowListRetryPlaceholderCore(viewSource, accessibleName, L.T("Artists"), announceHeader, suppressFocus: IsSearchViewSource(viewSource));
			return;
		}
		resultListView.BeginUpdate();
		checked
		{
			try
			{
				ResetListViewSelectionState();
				resultListView.Items.Clear();
				if (ShouldAbortViewRender(currentViewContentToken, "DisplayArtists"))
				{
					return;
				}
				int num2 = startIndex;
				foreach (ArtistInfo item in list)
				{
					if (ShouldAbortViewRender(currentViewContentToken, "DisplayArtists"))
					{
						return;
					}
					if ((item.MusicCount <= 0 || item.AlbumCount <= 0) && TryGetCachedArtistStats(item.Id, out (int, int) stats))
					{
						if (item.MusicCount <= 0)
						{
							(item.MusicCount, _) = stats;
						}
						if (item.AlbumCount <= 0)
						{
							item.AlbumCount = stats.Item2;
						}
					}
						string text = BuildArtistStatsLabel(item.MusicCount, item.AlbumCount);
						string text2 = ResolveArtistIntroText(item);
						ListViewItem value = new ListViewItem(new string[6]
						{
							string.Empty,
							FormatIndex(num2),
							item.Name ?? L.T("Unknown"),
							text,
							text2 ?? string.Empty,
							string.Empty
						})
					{
						Tag = item
					};
					SetListViewItemPrimaryText(value, value.SubItems[2].Text);
					resultListView.Items.Add(value);
					num2++;
				}
				if (showPagination)
				{
					if (startIndex > 1)
					{
						ListViewItem listViewItem = resultListView.Items.Add(new ListViewItem(new string[6]
						{
							string.Empty,
							L.T("Previous page"),
							string.Empty,
							string.Empty,
							string.Empty,
							string.Empty
						}));
						listViewItem.Tag = -2;
						SetListViewItemPrimaryText(listViewItem, L.T("Previous page"));
					}
					if (hasNextPage)
					{
						ListViewItem listViewItem2 = resultListView.Items.Add(new ListViewItem(new string[6]
						{
							string.Empty,
							L.T("Next page"),
							string.Empty,
							string.Empty,
							string.Empty,
							string.Empty
						}));
						listViewItem2.Tag = -3;
						SetListViewItemPrimaryText(listViewItem2, L.T("Next page"));
					}
					if (startIndex > 1 || hasNextPage)
					{
						ListViewItem listViewItem3 = resultListView.Items.Add(new ListViewItem(new string[6]
						{
							string.Empty,
							L.T("Go to page"),
							string.Empty,
							string.Empty,
							string.Empty,
							string.Empty
						}));
						listViewItem3.Tag = -4;
						SetListViewItemPrimaryText(listViewItem3, L.T("Go to page"));
					}
				}
			}
			finally
			{
				EndListViewUpdateAndRefreshAccessibility();
			}
			if (ShouldAbortViewRender(currentViewContentToken, "DisplayArtists"))
			{
				return;
			}
			ConfigureListViewForArtists();
			ScheduleArtistStatsRefresh(_currentArtists);
			ApplyListViewContext(viewSource, accessibleName, L.T("Artists"), announceHeader);
			int fallbackIndex = ((num >= 0) ? Math.Min(num, resultListView.Items.Count - 1) : 0);
			ApplyStandardListViewSelection(fallbackIndex, allowSelection, suppressFocus);
		}
	}

	private async Task<bool> EnsureSongAvailabilityAsync(SongInfo song, QualityLevel quality, CancellationToken cancellationToken)
	{
		if (song == null || string.IsNullOrWhiteSpace(song.Id))
		{
			return false;
		}
		if (song.IsAvailable == true)
		{
			return true;
		}
		if (song.IsAvailable == false && song.IsUnblocked)
		{
			return true;
		}
		try
		{
			bool isAvailable = false;
			if ((await _apiClient.BatchCheckSongsAvailabilityAsync(new string[1] { song.Id }, quality).ConfigureAwait(continueOnCapturedContext: false))?.TryGetValue(song.Id, out isAvailable) ?? false)
			{
				if (isAvailable)
				{
					song.IsAvailable = true;
					return true;
				}
				if (await TryRecoverSongAvailabilityByUnblockAsync(song, quality, cancellationToken).ConfigureAwait(continueOnCapturedContext: false))
				{
					return true;
				}
				song.IsAvailable = false;
				return false;
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			Debug.WriteLine("[StreamCheck] Single-song availability check failed (continue as available): " + ex.Message);
		}
		return true;
	}

	private void PatchArtists(List<ArtistInfo> artists, int startIndex = 1, bool showPagination = false, bool hasPreviousPage = false, bool hasNextPage = false, int pendingFocusIndex = -1, bool allowSelection = true, bool refreshArtistDetails = true)
	{
		MarkListViewLayoutDataChanged();
		CancellationToken currentViewContentToken = GetCurrentViewContentToken();
		if (ShouldAbortViewRender(currentViewContentToken, "PatchArtists"))
		{
			return;
		}
		ResetPendingListFocusIfViewChanged(_currentViewSource);
		UpdateSequenceStartIndex(startIndex);
		int num = ((resultListView.SelectedIndices.Count > 0) ? resultListView.SelectedIndices[0] : pendingFocusIndex);
		List<ArtistInfo> list = (_currentArtists = CloneList(artists));
		_currentSongs.Clear();
		_currentPlaylists.Clear();
		_currentAlbums.Clear();
		_currentListItems.Clear();
		_currentPodcasts.Clear();
		_currentPodcastSounds.Clear();
		_currentPodcast = null;
		ApplyArtistSubscriptionStates(list);
		bool flag = list.Count > 0;
		if (!flag)
		{
			if (ShouldAbortViewRender(currentViewContentToken, "PatchArtists"))
			{
				return;
			}
			ConfigureListViewForArtists();
			ShowListRetryPlaceholderCore(_currentViewSource, resultListView?.AccessibleName, L.T("Artists"), announceHeader: true, suppressFocus: IsSearchViewSource(_currentViewSource));
			return;
		}
		var focusedBefore = CaptureFocusedResult();
	resultListView.BeginUpdate();
		checked
		{
			try
			{
				int count = list.Count;
				int count2 = resultListView.Items.Count;
				int num2 = Math.Min(count, count2);
				for (int i = 0; i < num2; i++)
				{
					ArtistInfo artistInfo = list[i];
					ListViewItem listViewItem = resultListView.Items[i];
					EnsureSubItemCount(listViewItem, 6);
					if ((artistInfo.MusicCount <= 0 || artistInfo.AlbumCount <= 0) && TryGetCachedArtistStats(artistInfo.Id, out (int, int) stats))
					{
						if (artistInfo.MusicCount <= 0)
						{
							(artistInfo.MusicCount, _) = stats;
						}
						if (artistInfo.AlbumCount <= 0)
						{
							artistInfo.AlbumCount = stats.Item2;
						}
					}
					string text = BuildArtistStatsLabel(artistInfo.MusicCount, artistInfo.AlbumCount);
					string text2 = ResolveArtistIntroText(artistInfo);
					listViewItem.SubItems[1].Text = FormatIndex(startIndex + i);
					listViewItem.SubItems[2].Text = artistInfo.Name ?? L.T("Unknown");
					listViewItem.SubItems[3].Text = text;
					listViewItem.SubItems[4].Text = text2 ?? string.Empty;
					listViewItem.SubItems[5].Text = string.Empty;
					listViewItem.Tag = artistInfo;
					SetListViewItemPrimaryText(listViewItem, listViewItem.SubItems[2].Text);
				}
				for (int j = count2; j < count; j++)
				{
					ArtistInfo artistInfo2 = _currentArtists[j];
					if ((artistInfo2.MusicCount <= 0 || artistInfo2.AlbumCount <= 0) && TryGetCachedArtistStats(artistInfo2.Id, out (int, int) stats2))
					{
						if (artistInfo2.MusicCount <= 0)
						{
							(artistInfo2.MusicCount, _) = stats2;
						}
						if (artistInfo2.AlbumCount <= 0)
						{
							artistInfo2.AlbumCount = stats2.Item2;
						}
					}
					string text3 = BuildArtistStatsLabel(artistInfo2.MusicCount, artistInfo2.AlbumCount);
					string text4 = ResolveArtistIntroText(artistInfo2);
					ListViewItem value = new ListViewItem(new string[6]
					{
						string.Empty,
						FormatIndex(startIndex + j),
						artistInfo2.Name ?? L.T("Unknown"),
						text3,
						text4 ?? string.Empty,
						string.Empty
					})
					{
						Tag = artistInfo2
					};
					SetListViewItemPrimaryText(value, value.SubItems[2].Text);
					resultListView.Items.Add(value);
				}
				for (int num3 = resultListView.Items.Count - 1; num3 >= count; num3--)
				{
					resultListView.Items.RemoveAt(num3);
				}
				if (showPagination)
				{
					if (hasPreviousPage)
					{
						ListViewItem value2 = new ListViewItem(new string[6]
						{
							string.Empty,
							L.T("Previous page"),
							string.Empty,
							string.Empty,
							string.Empty,
							string.Empty
						})
						{
							Tag = -2
						};
						SetListViewItemPrimaryText(value2, L.T("Previous page"));
						resultListView.Items.Add(value2);
					}
				if (hasNextPage)
				{
					ListViewItem value3 = new ListViewItem(new string[6]
					{
						string.Empty,
						L.T("Next page"),
						string.Empty,
						string.Empty,
						string.Empty,
						string.Empty
					})
					{
						Tag = -3
					};
					SetListViewItemPrimaryText(value3, L.T("Next page"));
					resultListView.Items.Add(value3);
				}
				if (hasPreviousPage || hasNextPage)
				{
					ListViewItem value4 = new ListViewItem(new string[6]
					{
						string.Empty,
						L.T("Go to page"),
						string.Empty,
						string.Empty,
						string.Empty,
						string.Empty
					})
					{
						Tag = -4
					};
					SetListViewItemPrimaryText(value4, L.T("Go to page"));
					resultListView.Items.Add(value4);
				}
			}
			}
			finally
			{
				EndListViewUpdateAndRefreshAccessibility();
			}
		}
		if (refreshArtistDetails && !ShouldAbortViewRender(currentViewContentToken, "PatchArtists") && flag)
		{
			ScheduleArtistStatsRefresh(_currentArtists);
		}
	if (!ShouldAbortViewRender(currentViewContentToken, "PatchArtists") && allowSelection && resultListView.Items.Count > 0)
	{
		int fallbackIndex = ((num >= 0) ? Math.Min(num, checked(resultListView.Items.Count - 1)) : 0);
		fallbackIndex = ResolvePendingListFocusIndex(fallbackIndex);
		EnsureListSelectionWithoutFocus(fallbackIndex);
	}
	FinishFocusedResultUpdate(focusedBefore);
}

	private async Task OpenArtistAsync(ArtistInfo artist, bool skipSave = false)
	{
		if (artist == null)
		{
			return;
		}
		try
		{
			if (!skipSave)
			{
				SaveNavigationState();
			}
			_artistSongSortState.SetOption(ArtistSongSortOption.Hot);
			_artistAlbumSortState.SetOption(ArtistAlbumSortOption.Latest);
			string displayName = (string.IsNullOrWhiteSpace(artist.Name) ? L.F($"Artist {artist.Id}") : artist.Name);
			string viewSource = $"artist_entries:{artist.Id}";
			ViewLoadRequest request = new ViewLoadRequest(viewSource, displayName, L.F($"Loading artist: {displayName}…"), !skipSave);
			ViewLoadResult<ArtistEntryViewData?> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken token)
			{
				_currentArtist = artist;
				_currentArtistSongsOffset = 0;
				_currentArtistAlbumsOffset = 0;
				_currentArtistSongsHasMore = false;
				_currentArtistAlbumsHasMore = false;
				_currentArtistAlbumsTotalCount = 0;
				ClearArtistAlbumsAscendingCache(artist.Id);
				ArtistDetail currentArtistDetail = await _apiClient.GetArtistDetailAsync(artist.Id);
				_currentArtistDetail = currentArtistDetail;
				token.ThrowIfCancellationRequested();
				if (_currentArtistDetail != null)
				{
					ApplyArtistDetailToArtist(artist, _currentArtistDetail);
				}
				List<ListItemInfo> items = BuildArtistEntryItems(artist, _currentArtistDetail);
				string statusText = L.F($"Opened artist: {displayName}");
				return new ArtistEntryViewData(artist, _currentArtistDetail, items, statusText);
			}, L.T("Canceled loading artist details")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				ArtistEntryViewData data = loadResult.Value;
				if (data == null)
				{
					UpdateStatusBar(L.T("Could not load artist"));
					return;
				}
				_currentArtist = data.Artist;
				_currentArtistDetail = data.Detail;
				_artistSongSortState.SetOption(ArtistSongSortOption.Hot);
				_artistAlbumSortState.SetOption(ArtistAlbumSortOption.Latest);
				DisplayListItems(data.Items, viewSource, displayName, preserveSelection: false, announceHeader: true, suppressFocus: true);
				FocusListAfterEnrich(0, viewSource);
				UpdateStatusBar(data.StatusText);
			}
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"[Artist] 打开歌手失败: {ex}");
			MessageBox.Show(L.F($"Could not load artist details. {ex.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not load artist"));
		}
	}

	private List<ListItemInfo> BuildArtistEntryItems(ArtistInfo artist, ArtistDetail? detail)
	{
		List<ListItemInfo> list = new List<ListItemInfo>();
		ArtistInfo artistInfo = detail ?? artist;
		list.Add(new ListItemInfo
		{
			Type = ListItemType.Artist,
			Artist = new ArtistInfo
			{
				Id = artist.Id,
				Name = artistInfo.Name,
				Alias = artistInfo.Alias,
				PicUrl = artistInfo.PicUrl,
				AreaCode = artistInfo.AreaCode,
				AreaName = artistInfo.AreaName,
				TypeCode = artistInfo.TypeCode,
				TypeName = artistInfo.TypeName,
				MusicCount = artistInfo.MusicCount,
				AlbumCount = artistInfo.AlbumCount,
				MvCount = artistInfo.MvCount,
				BriefDesc = artistInfo.BriefDesc,
				Description = artistInfo.Description,
				IsSubscribed = artistInfo.IsSubscribed
			}
		});
		list.Add(new ListItemInfo
		{
			Type = ListItemType.Category,
			CategoryId = $"artist_top_{artist.Id}",
			CategoryName = L.T("Popular"),
			CategoryDescription = L.T("Top 50 on NetEase Cloud Music"),
			ItemCount = Math.Min(50, (artistInfo.MusicCount > 0) ? artistInfo.MusicCount : 50),
			ItemUnit = L.T("songs")
		});
		list.Add(new ListItemInfo
		{
			Type = ListItemType.Category,
			CategoryId = $"artist_songs_{artist.Id}",
			CategoryName = L.T("All songs"),
			CategoryDescription = L.T("Sort by popularity or release date"),
			ItemCount = artistInfo.MusicCount,
			ItemUnit = L.T("songs")
		});
		list.Add(new ListItemInfo
		{
			Type = ListItemType.Category,
			CategoryId = $"artist_albums_{artist.Id}",
			CategoryName = L.T("All albums"),
			CategoryDescription = L.T("Sort by release date"),
			ItemCount = artistInfo.AlbumCount,
			ItemUnit = L.T("albums")
		});
		return list;
	}

	private async Task<string> ResolveArtistDisplayNameAsync(long artistId)
	{
		if (artistId <= 0)
		{
			return L.T("Artist");
		}
		if (_currentArtist != null && _currentArtist.Id == artistId && !string.IsNullOrWhiteSpace(_currentArtist.Name))
		{
			return _currentArtist.Name;
		}
		if (_currentArtistDetail != null && _currentArtistDetail.Id == artistId && !string.IsNullOrWhiteSpace(_currentArtistDetail.Name))
		{
			return _currentArtistDetail.Name;
		}
		try
		{
			ArtistDetail detail = await _apiClient.GetArtistDetailAsync(artistId, includeIntroduction: false);
			if (detail != null)
			{
				_currentArtistDetail = detail;
				if (_currentArtist == null || _currentArtist.Id == artistId)
				{
					_currentArtist = new ArtistInfo
					{
						Id = artistId,
						Name = detail.Name,
						PicUrl = detail.PicUrl
					};
				}
				return string.IsNullOrWhiteSpace(detail.Name) ? L.F($"Artist {artistId}") : detail.Name;
			}
		}
		catch (Exception ex)
		{
			Exception arg = ex;
			Debug.WriteLine($"[Artist] 获取歌手信息失败: {arg}");
		}
		return L.F($"Artist {artistId}");
	}

	private async Task LoadArtistTopSongsAsync(long artistId, bool skipSave = false)
	{
		try
		{
			string artistName = await ResolveArtistDisplayNameAsync(artistId);
			if (!skipSave)
			{
				SaveNavigationState();
			}
			ViewLoadRequest request = new ViewLoadRequest($"artist_songs_top:{artistId}", L.F($"Top 50 by {artistName}"), L.F($"Loading popular songs by {artistName}…"), !skipSave);
			ViewLoadResult<ArtistSongsViewData?> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken token)
			{
				List<SongInfo> songs = await _apiClient.GetArtistTopSongsAsync(artistId).ConfigureAwait(continueOnCapturedContext: false);
				token.ThrowIfCancellationRequested();
				List<SongInfo> normalized = songs ?? new List<SongInfo>();
				string statusText = ((normalized.Count == 0) ? (L.F($"No popular songs by {artistName}")) : L.F($"Top songs by {artistName}: {normalized.Count} loaded"));
				return new ArtistSongsViewData(normalized, hasMore: false, 0, normalized.Count, statusText);
			}, L.T("Canceled loading this artist’s popular songs")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				ArtistSongsViewData data = loadResult.Value ?? new ArtistSongsViewData(new List<SongInfo>(), hasMore: false, 0, 0, L.F($"No popular songs by {artistName}"));
				_currentArtistSongsOffset = 0;
				_currentArtistSongsHasMore = false;
				DisplaySongs(data.Songs, showPagination: false, hasNextPage: false, 1, preserveSelection: false, request.ViewSource, request.AccessibleName, skipAvailabilityCheck: true, announceHeader: true, suppressFocus: true);
				FocusListAfterEnrich(0, request.ViewSource);
				UpdateStatusBar(data.StatusText);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			Debug.WriteLine($"[Artist] 加载热门歌曲失败: {ex3}");
			MessageBox.Show(L.F($"Could not load popular songs. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not load popular songs"));
		}
	}

	private async Task LoadArtistSongsByApiAsync(long artistId, int offset, bool skipSave, string orderToken, string artistName)
	{
		string paginationKey = BuildArtistSongsPaginationKey(artistId, orderToken);
		offset = 0;
		string viewSource = $"artist_songs:{artistId}:order{orderToken}:offset0";
		string accessibleName = L.F($"Songs by {artistName}");
		ViewLoadRequest request = new ViewLoadRequest(viewSource, accessibleName, L.F($"Loading songs by {artistName}…"), !skipSave);
		ViewLoadResult<ArtistSongsViewData?> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken token)
		{
			(List<SongInfo> Songs, bool HasMore, int TotalCount) result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetArtistSongsAsync(artistId, ArtistSongsPageSize, 0, orderToken, ct), $"artist_songs:{artistId}:{orderToken}:offset0", token, delegate(int attempt, Exception _)
			{
				SafeInvoke(delegate
				{
					UpdateStatusBar(L.F($"Could not load songs by this artist. Retrying (attempt {attempt})…"));
				});
			}).ConfigureAwait(continueOnCapturedContext: false);
			List<SongInfo> songs = result.Songs ?? new List<SongInfo>();
			token.ThrowIfCancellationRequested();
			int resolvedTotal = result.TotalCount;
			if (resolvedTotal <= 0)
			{
				resolvedTotal = songs.Count + (result.HasMore ? 1 : 0);
			}
			if (resolvedTotal > 0)
			{
				SetArtistSongsTotalCount(paginationKey, resolvedTotal);
			}
			bool hasMore = result.HasMore || (resolvedTotal > songs.Count);
			string statusText = BuildArtistSongsAutoStatus(artistName, songs.Count, resolvedTotal, hasMore);
			return new ArtistSongsViewData(songs, hasMore, offset, resolvedTotal, statusText);
		}, L.T("Canceled loading this artist’s songs")).ConfigureAwait(continueOnCapturedContext: true);
		if (!loadResult.IsCanceled)
		{
			ArtistSongsViewData data = loadResult.Value ?? new ArtistSongsViewData(new List<SongInfo>(), hasMore: false, offset, 0, L.F($"No songs in {artistName}"));
			_currentArtistSongsOffset = 0;
			_currentArtistSongsHasMore = false;
			_currentArtistSongsTotalCount = Math.Max(data.TotalCount, data.Offset + (data.Songs?.Count ?? 0));
			DisplaySongs(data.Songs, showPagination: false, hasNextPage: false, 1, preserveSelection: false, viewSource, accessibleName, skipAvailabilityCheck: false, announceHeader: true, suppressFocus: true);
			UpdateArtistSongsSortMenuChecks();
			FocusListAfterEnrich(0, viewSource);
			UpdateStatusBar(data.StatusText);
			if (data.HasMore && data.Songs != null && data.Songs.Count > 0)
			{
				LoadRemainingArtistSongsByApiAsync(artistId, orderToken, artistName, viewSource, accessibleName, data.Songs, data.Songs.Count, data.TotalCount).SafeFireAndForget("artist songs proactive load");
			}
		}
	}

	private async Task LoadArtistSongsByAlbumIndexAsync(long artistId, int offset, bool skipSave, string orderToken, string artistName)
	{
		string paginationKey = BuildArtistSongsPaginationKey(artistId, orderToken);
		offset = 0;
		string viewSource = $"artist_songs:{artistId}:order{orderToken}:offset0";
		string accessibleName = L.F($"Songs by {artistName}");
		ViewLoadRequest request = new ViewLoadRequest(viewSource, accessibleName, L.F($"Loading songs by {artistName}…"), !skipSave);
		ViewLoadResult<ArtistSongsViewData?> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken token)
		{
			int requiredCount = ArtistSongsPageSize;
			ArtistSongIndexCache cache = await EnsureArtistSongIndexAsync(paginationKey, artistId, newestFirst: true, requiredCount, token, artistName).ConfigureAwait(continueOnCapturedContext: false);
			List<SongInfo> songs = cache.Songs.Take(ArtistSongsPageSize).ToList();
			int resolvedTotal = GetArtistSongsTotalCount(paginationKey);
			if (cache.IsComplete && cache.Songs.Count > 0)
			{
				resolvedTotal = Math.Max(resolvedTotal, cache.Songs.Count);
			}
			if (resolvedTotal > 0)
			{
				SetArtistSongsTotalCount(paginationKey, resolvedTotal);
			}
			bool hasMore = !cache.IsComplete || (resolvedTotal > songs.Count);
			string statusText = BuildArtistSongsAutoStatus(artistName, songs.Count, resolvedTotal, hasMore);
			return new ArtistSongsViewData(songs, hasMore, offset, resolvedTotal, statusText);
		}, L.T("Canceled loading this artist’s songs")).ConfigureAwait(continueOnCapturedContext: true);
		if (!loadResult.IsCanceled)
		{
			ArtistSongsViewData data = loadResult.Value ?? new ArtistSongsViewData(new List<SongInfo>(), hasMore: false, offset, 0, L.F($"No songs in {artistName}"));
			_currentArtistSongsOffset = 0;
			_currentArtistSongsHasMore = false;
			_currentArtistSongsTotalCount = Math.Max(data.TotalCount, data.Offset + (data.Songs?.Count ?? 0));
			DisplaySongs(data.Songs, showPagination: false, hasNextPage: false, 1, preserveSelection: false, viewSource, accessibleName, skipAvailabilityCheck: false, announceHeader: true, suppressFocus: true);
			UpdateArtistSongsSortMenuChecks();
			FocusListAfterEnrich(0, viewSource);
			UpdateStatusBar(data.StatusText);
			if (data.HasMore && data.Songs != null && data.Songs.Count > 0)
			{
				LoadRemainingArtistSongsByAlbumIndexAsync(artistId, orderToken, artistName, viewSource, accessibleName, data.Songs, data.TotalCount).SafeFireAndForget("artist songs album index proactive load");
			}
		}
	}

	private async Task LoadRemainingArtistSongsByApiAsync(long artistId, string orderToken, string artistName, string viewSource, string accessibleName, List<SongInfo> seedSongs, int nextOffset, int totalCount)
	{
		CancellationToken token = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("ArtistSongsRemaining", viewSource))
		{
			List<SongInfo> allSongs = CloneList(seedSongs ?? new List<SongInfo>());
			int offset = Math.Max(0, nextOffset);
			int knownTotal = Math.Max(totalCount, allSongs.Count);
			bool hasMore = true;
			int safety = 0;
			checked
			{
				while (hasMore && safety < 200)
				{
					token.ThrowIfCancellationRequested();
					if (!string.Equals(_currentViewSource, viewSource, StringComparison.OrdinalIgnoreCase))
					{
						return;
					}
					int fetchOffset = offset;
					(List<SongInfo> Songs, bool HasMore, int TotalCount) result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetArtistSongsAsync(artistId, ArtistSongsPageSize, fetchOffset, orderToken, ct), $"artist_songs:{artistId}:{orderToken}:offset{fetchOffset}", token, delegate(int attempt, Exception _)
					{
						SafeInvoke(delegate
						{
							UpdateStatusBar(L.F($"Could not load songs by this artist. Retrying (attempt {attempt})…"));
						});
					}).ConfigureAwait(continueOnCapturedContext: false);
					List<SongInfo> pageSongs = result.Songs ?? new List<SongInfo>();
					if (pageSongs.Count == 0)
					{
						break;
					}
					allSongs.AddRange(pageSongs);
					offset = Math.Max(fetchOffset + ArtistSongsPageSize, fetchOffset + pageSongs.Count);
					knownTotal = Math.Max(knownTotal, result.TotalCount);
					hasMore = result.HasMore || (knownTotal > 0 && offset < knownTotal);
					int loadedCount = allSongs.Count;
					int totalForStatus = Math.Max(knownTotal, loadedCount);
					bool currentHasMore = hasMore;
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!token.IsCancellationRequested && string.Equals(_currentViewSource, viewSource, StringComparison.OrdinalIgnoreCase))
						{
							_currentArtistSongsOffset = 0;
							_currentArtistSongsHasMore = false;
							_currentArtistSongsTotalCount = totalForStatus;
							PatchSongs(allSongs, 1, skipAvailabilityCheck: true, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: -1, allowSelection: false);
							UpdateStatusBar(BuildArtistSongsAutoStatus(artistName, loadedCount, totalForStatus, currentHasMore));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
					safety++;
					await Task.Yield();
				}
			}
		}
	}

	private async Task LoadRemainingArtistSongsByAlbumIndexAsync(long artistId, string orderToken, string artistName, string viewSource, string accessibleName, List<SongInfo> seedSongs, int totalCount)
	{
		string paginationKey = BuildArtistSongsPaginationKey(artistId, orderToken);
		CancellationToken token = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("ArtistSongsAlbumIndexRemaining", viewSource))
		{
			List<SongInfo> allSongs = CloneList(seedSongs ?? new List<SongInfo>());
			int requiredCount = Math.Max(ArtistSongsPageSize, allSongs.Count);
			int knownTotal = Math.Max(totalCount, allSongs.Count);
			bool hasMore = true;
			int safety = 0;
			checked
			{
				while (hasMore && safety < 200)
				{
					token.ThrowIfCancellationRequested();
					if (!string.Equals(_currentViewSource, viewSource, StringComparison.OrdinalIgnoreCase))
					{
						return;
					}
					requiredCount += ArtistSongsPageSize;
					ArtistSongIndexCache cache = await EnsureArtistSongIndexAsync(paginationKey, artistId, newestFirst: true, requiredCount, token, artistName).ConfigureAwait(continueOnCapturedContext: false);
					List<SongInfo> pageSongs = cache.Songs.Skip(allSongs.Count).Take(ArtistSongsPageSize).ToList();
					if (pageSongs.Count == 0)
					{
						if (cache.IsComplete)
						{
							hasMore = false;
						}
						break;
					}
					allSongs.AddRange(pageSongs);
					if (cache.IsComplete)
					{
						knownTotal = Math.Max(knownTotal, cache.Songs.Count);
					}
					hasMore = !cache.IsComplete || (knownTotal > allSongs.Count);
					int loadedCount = allSongs.Count;
					int totalForStatus = Math.Max(knownTotal, loadedCount);
					bool currentHasMore = hasMore;
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!token.IsCancellationRequested && string.Equals(_currentViewSource, viewSource, StringComparison.OrdinalIgnoreCase))
						{
							_currentArtistSongsOffset = 0;
							_currentArtistSongsHasMore = false;
							_currentArtistSongsTotalCount = totalForStatus;
							PatchSongs(allSongs, 1, skipAvailabilityCheck: true, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: -1, allowSelection: false);
							UpdateStatusBar(BuildArtistSongsAutoStatus(artistName, loadedCount, totalForStatus, currentHasMore));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
					safety++;
					await Task.Yield();
				}
			}
		}
	}

	private static string BuildArtistSongsAutoStatus(string artistName, int loadedCount, int totalCount, bool hasMore)
	{
		int safeLoaded = Math.Max(0, loadedCount);
		int safeTotal = Math.Max(0, totalCount);
		if (safeLoaded <= 0)
		{
			return L.F($"No songs in {artistName}");
		}
		if (hasMore)
		{
			if (safeTotal > safeLoaded)
			{
				return L.F($"Songs by {artistName}: {safeLoaded} of {safeTotal} loaded. Loading more…");
			}
			return L.F($"Songs by {artistName}: {safeLoaded} loaded. Loading more…");
		}
		return L.F($"Songs loaded: {safeLoaded}");
	}

	private async Task LoadArtistSongsAsync(long artistId, int offset = 0, bool skipSave = false, ArtistSongSortOption? orderOverride = null)
	{
		checked
		{
			try
			{
				string artistName = await ResolveArtistDisplayNameAsync(artistId);
				if (!skipSave)
				{
					SaveNavigationState();
				}
				if (orderOverride.HasValue)
				{
					_artistSongSortState.SetOption(orderOverride.Value);
				}
				string orderToken = MapArtistSongsOrder(_artistSongSortState.CurrentOption);
				if (string.Equals(orderToken, "time", StringComparison.OrdinalIgnoreCase))
				{
					await LoadArtistSongsByAlbumIndexAsync(artistId, offset, skipSave, orderToken, artistName);
				}
				else
				{
					await LoadArtistSongsByApiAsync(artistId, offset, skipSave, orderToken, artistName);
				}
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				Exception ex3 = ex2;
				string orderToken = MapArtistSongsOrder(_artistSongSortState.CurrentOption);
				string fallbackName = _currentArtist?.Name ?? L.F($"Artist {artistId}");
				string accessibleName = L.F($"Songs by {fallbackName}");
				string viewSource = $"artist_songs:{artistId}:order{orderToken}:offset{offset}";
				if (IsPaginationOffsetError(ex3))
				{
					int maxPage = (_currentArtistSongsTotalCount > 0) ? CalculateMaxPage(_currentArtistSongsTotalCount, ArtistSongsPageSize, 1) : 0;
					string hint = maxPage > 0 ? L.F($"Page number too high. The last page is {maxPage}.") : L.T("Page number too high");
					UpdateStatusBar(L.F($"{hint}. Enter the page number again."));
					ShowListErrorRow(viewSource, accessibleName, L.F($"Could not load the page. {hint}. Press Enter to try another page."));
					return;
				}
				Debug.WriteLine($"[Artist] 加载歌曲失败: {ex3}");
				MessageBox.Show(L.F($"Could not load songs by this artist. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Could not load songs by this artist"));
			}
		}
	}

	private async Task LoadArtistAlbumsAsync(long artistId, int offset = 0, bool skipSave = false, ArtistAlbumSortOption? sortOverride = null)
	{
		checked
		{
			try
			{
				string artistName = await ResolveArtistDisplayNameAsync(artistId);
				if (!skipSave)
				{
					SaveNavigationState();
				}
				if (sortOverride.HasValue)
				{
					_artistAlbumSortState.SetOption(sortOverride.Value);
				}
				ArtistAlbumSortOption sortOption = _artistAlbumSortState.CurrentOption;
				string paginationKey = BuildArtistAlbumsPaginationKey(artistId, sortOption);
				bool offsetClamped;
				int normalizedOffset = NormalizeOffsetWithCap(paginationKey, ArtistAlbumsPageSize, offset, out offsetClamped);
				if (offsetClamped)
				{
					int page = (normalizedOffset / ArtistAlbumsPageSize) + 1;
					UpdateStatusBar(L.F($"Page number too high. Moved to page {page}."));
				}
				offset = 0;
				string viewSource = string.Format("artist_albums:{0}:order{1}:offset{2}", arg1: MapArtistAlbumSort(sortOption), arg0: artistId, arg2: offset);
				string accessibleName = L.F($"Albums by {artistName}");
				ViewLoadRequest request = new ViewLoadRequest(viewSource, accessibleName, L.F($"Loading albums by {artistName}…"), !skipSave);
				ViewLoadResult<ArtistAlbumsViewData?> loadResult = await RunViewLoadAsync(request, async delegate(CancellationToken token)
				{
					int normalizedOffset = offset;
					List<AlbumInfo> albums;
					bool hasMore;
					int totalCount;
					if (sortOption == ArtistAlbumSortOption.Oldest)
					{
						albums = await LoadArtistAlbumsAscendingListAsync(artistId).ConfigureAwait(continueOnCapturedContext: false);
						_artistAlbumsAscendingCache[artistId] = albums;
						TrimArtistAlbumsAscendingCache();
						normalizedOffset = 0;
						hasMore = false;
						totalCount = albums.Count;
						_currentArtistAlbumsTotalCount = totalCount;
					}
					else
					{
						(List<AlbumInfo> Albums, bool HasMore, int TotalCount) result = await _apiClient.GetArtistAlbumsAsync(artistId, ArtistAlbumsPageSize, offset).ConfigureAwait(continueOnCapturedContext: false);
						albums = result.Albums ?? new List<AlbumInfo>();
						hasMore = result.HasMore;
						totalCount = result.TotalCount;
						_currentArtistAlbumsTotalCount = totalCount;
					}
					token.ThrowIfCancellationRequested();
					string statusText = BuildArtistAlbumsAutoStatus(artistName, albums.Count, totalCount, hasMore);
					return new ArtistAlbumsViewData(albums, hasMore, normalizedOffset, totalCount, sortOption, statusText);
				}, L.T("Canceled loading this artist’s albums")).ConfigureAwait(continueOnCapturedContext: true);
				if (!loadResult.IsCanceled)
				{
					ArtistAlbumsViewData data = loadResult.Value ?? new ArtistAlbumsViewData(new List<AlbumInfo>(), hasMore: false, offset, 0, sortOption, L.F($"No albums by {artistName}"));
					if (TryHandlePaginationEmptyResult(paginationKey, data.Offset, ArtistAlbumsPageSize, data.TotalCount, data.Albums?.Count ?? 0, data.HasMore, viewSource, accessibleName))
					{
						return;
					}
					_currentArtistAlbumsOffset = data.Offset;
					_currentArtistAlbumsHasMore = false;
					_currentArtistAlbumsTotalCount = Math.Max(data.TotalCount, data.Offset + (data.Albums?.Count ?? 0));
					DisplayAlbums(data.Albums, preserveSelection: false, viewSource, accessibleName, data.Offset + 1, showPagination: false, hasNextPage: false, announceHeader: true, suppressFocus: true);
					UpdateArtistAlbumsSortMenuChecks();
					FocusListAfterEnrich(0, viewSource);
					UpdateStatusBar(data.StatusText);
					if (data.Sort != ArtistAlbumSortOption.Oldest && data.HasMore)
					{
						LoadRemainingArtistAlbumsAsync(artistId, data.Sort, artistName, viewSource, accessibleName, data.Albums, data.Offset + data.Albums.Count, data.TotalCount).SafeFireAndForget("artist albums proactive load");
					}
				}
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				Exception ex3 = ex2;
				ArtistAlbumSortOption sortOption = _artistAlbumSortState.CurrentOption;
				string paginationKey = BuildArtistAlbumsPaginationKey(artistId, sortOption);
				string fallbackName = _currentArtist?.Name ?? L.F($"Artist {artistId}");
				string accessibleName = L.F($"Albums by {fallbackName}");
				string viewSource = $"artist_albums:{artistId}:order{MapArtistAlbumSort(sortOption)}:offset{offset}";
				if (TryHandlePaginationOffsetError(ex3, paginationKey, offset, ArtistAlbumsPageSize, viewSource, accessibleName))
				{
					return;
				}
				Debug.WriteLine($"[Artist] 加载专辑失败: {ex3}");
				MessageBox.Show(L.F($"Could not load this artist’s albums. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Could not load albums by this artist"));
			}
		}
	}

	private async Task LoadRemainingArtistAlbumsAsync(long artistId, ArtistAlbumSortOption sortOption, string artistName, string viewSource, string accessibleName, List<AlbumInfo> seedAlbums, int nextOffset, int totalCount)
	{
		if (sortOption == ArtistAlbumSortOption.Oldest)
		{
			return;
		}
		CancellationToken token = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("ArtistAlbumsRemaining", viewSource))
		{
			List<AlbumInfo> allAlbums = CloneList(seedAlbums ?? new List<AlbumInfo>());
			int offset = Math.Max(0, nextOffset);
			int knownTotal = Math.Max(totalCount, allAlbums.Count);
			bool hasMore = true;
			int safety = 0;
			checked
			{
				while (hasMore && safety < 200)
				{
					token.ThrowIfCancellationRequested();
					int fetchOffset = offset;
					(List<AlbumInfo> Albums, bool HasMore, int TotalCount) result = await FetchWithRetryUntilCancel((CancellationToken _) => _apiClient.GetArtistAlbumsAsync(artistId, ArtistAlbumsPageSize, fetchOffset), $"artist:albums:{artistId}:offset{fetchOffset}", token, delegate(int attempt, Exception _)
					{
						SafeInvoke(delegate
						{
							UpdateStatusBar(L.F($"Could not load this artist’s albums. Retrying (attempt {attempt})…"));
						});
					}).ConfigureAwait(continueOnCapturedContext: false);
					List<AlbumInfo> pageAlbums = result.Albums ?? new List<AlbumInfo>();
					knownTotal = Math.Max(knownTotal, result.TotalCount);
					hasMore = result.HasMore;
					if (pageAlbums.Count == 0)
					{
						break;
					}
					allAlbums.AddRange(pageAlbums);
					offset = Math.Max(fetchOffset + ArtistAlbumsPageSize, fetchOffset + pageAlbums.Count);
					int loadedCount = allAlbums.Count;
					bool moreAfterPage = hasMore;
					int totalForStatus = Math.Max(knownTotal, loadedCount);
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(token, "歌手专辑自动加载"))
						{
							_currentArtistAlbumsOffset = 0;
							_currentArtistAlbumsHasMore = false;
							_currentArtistAlbumsTotalCount = totalForStatus;
							PatchAlbums(allAlbums, 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: -1, allowSelection: false);
							UpdateStatusBar(BuildArtistAlbumsAutoStatus(artistName, loadedCount, totalForStatus, moreAfterPage));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
					safety++;
				}
			}
		}
	}

	private static string BuildArtistAlbumsAutoStatus(string artistName, int loadedCount, int totalCount, bool hasMore)
	{
		int safeLoaded = Math.Max(0, loadedCount);
		int safeTotal = Math.Max(0, totalCount);
		if (safeLoaded == 0)
		{
			return L.F($"No albums by {artistName}");
		}
		if (hasMore)
		{
			if (safeTotal > 0)
			{
				return L.F($"Albums by {artistName}: {safeLoaded} of {safeTotal} loaded. Loading more…");
			}
			return L.F($"Albums by {artistName}: {safeLoaded} loaded. Loading more…");
		}
		int finalCount = (safeTotal > 0) ? Math.Max(safeLoaded, safeTotal) : safeLoaded;
		return L.F($"Albums loaded: {finalCount}");
	}

	private async Task LoadArtistFavoritesAsync(bool skipSave = false, bool preserveSelection = false)
	{
		try
		{
			if (!IsUserLoggedIn())
			{
				MessageBox.Show(L.T("Sign in to view artists you follow."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				UpdateStatusBar(L.T("Sign in first"));
				return;
			}
			if (!skipSave)
			{
				SaveNavigationState();
			}
			_currentArtistFavoritesNextOffset = 0;
			_currentArtistFavoritesHasMore = false;
			_currentArtistFavoritesTotalCount = 0;
			_artistFavoritesLoadMoreInFlight = false;
			_artistFavoritesProactiveLoadRunning = false;
			int proactiveLoadGeneration = ++_artistFavoritesProactiveLoadGeneration;
			await EnsureLibraryStateFreshAsync(LibraryEntityType.Artists);
			ViewLoadRequest request = new ViewLoadRequest("artist_favorites", L.T("Artists you follow"), L.T("Loading artists you follow…"));
			ViewLoadResult<SearchResult<ArtistInfo>> result = await RunViewLoadAsync(request, async delegate(CancellationToken token)
			{
				SearchResult<ArtistInfo> fetchResult = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetArtistSubscriptionsAsync(ArtistFavoritesPageSize, 0), "artist_favorites:offset0", token, delegate(int attempt, Exception _)
				{
					SafeInvoke(delegate
					{
						UpdateStatusBar(L.F($"Could not load artists you follow. Retrying (attempt {attempt})…"));
					});
				}).ConfigureAwait(continueOnCapturedContext: false);
				MarkArtistsSubscribed(fetchResult?.Items);
				return fetchResult ?? new SearchResult<ArtistInfo>(new List<ArtistInfo>(), 0, 0, ArtistFavoritesPageSize);
			}, L.T("Canceled loading artists you follow"));
			if (!result.IsCanceled)
			{
				SearchResult<ArtistInfo> favoritesData = result.Value ?? new SearchResult<ArtistInfo>(new List<ArtistInfo>(), 0, 0, ArtistFavoritesPageSize);
				List<ArtistInfo> favoriteArtists = favoritesData.Items ?? new List<ArtistInfo>();
				_currentArtistFavoritesNextOffset = favoritesData.Offset + favoriteArtists.Count;
				_currentArtistFavoritesHasMore = favoritesData.HasMore;
				_currentArtistFavoritesTotalCount = Math.Max(favoritesData.TotalCount, _currentArtistFavoritesNextOffset);
				DisplayArtists(favoriteArtists, showPagination: false, hasNextPage: false, 1, preserveSelection, "artist_favorites", L.T("Artists you follow"));
				UpdateStatusBar(BuildArtistFavoritesStatusText(_currentArtists.Count, _currentArtistFavoritesTotalCount, _currentArtistFavoritesHasMore));
				StartArtistFavoritesProactiveExpansion(proactiveLoadGeneration);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			Debug.WriteLine($"[Artist] 加载收藏歌手失败: {ex3}");
			MessageBox.Show(L.F($"Could not load artists you follow. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not load artists you follow"));
		}
	}

	private static void MarkArtistsSubscribed(IEnumerable<ArtistInfo>? artists)
	{
		if (artists == null)
		{
			return;
		}
		foreach (ArtistInfo artist in artists)
		{
			if (artist != null)
			{
				artist.IsSubscribed = true;
			}
		}
	}

	private static string BuildArtistFavoritesStatusText(int loadedCount, int totalCount, bool hasMore)
	{
		if (loadedCount <= 0)
		{
			return L.T("You are not following any artists");
		}
		if (totalCount > loadedCount)
		{
			return L.F($"Artists you follow: {loadedCount} of {totalCount} loaded");
		}
		if (hasMore)
		{
			return L.F($"Artists you follow: {loadedCount} loaded. Loading more…");
		}
		return L.F($"Artists you follow: {loadedCount}");
	}

	private void StartArtistFavoritesProactiveExpansion(int generation)
	{
		if (!string.Equals(_currentViewSource, "artist_favorites", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		if (!_currentArtistFavoritesHasMore || _artistFavoritesProactiveLoadRunning)
		{
			return;
		}
		_artistFavoritesProactiveLoadRunning = true;
		LoadRemainingArtistFavoritesAsync(generation).SafeFireAndForget("artist favorites proactive load");
	}

	private async Task LoadRemainingArtistFavoritesAsync(int generation)
	{
		using var population = TrackListPopulation();
		try
		{
			while (generation == _artistFavoritesProactiveLoadGeneration &&
				string.Equals(_currentViewSource, "artist_favorites", StringComparison.OrdinalIgnoreCase) &&
				_currentArtistFavoritesHasMore)
			{
				int beforeOffset = _currentArtistFavoritesNextOffset;
				bool loaded = await LoadMoreArtistFavoritesAsync(-1, proactive: true).ConfigureAwait(continueOnCapturedContext: false);
				if (!loaded)
				{
					break;
				}
				if (generation != _artistFavoritesProactiveLoadGeneration ||
					!string.Equals(_currentViewSource, "artist_favorites", StringComparison.OrdinalIgnoreCase) ||
					!_currentArtistFavoritesHasMore)
				{
					break;
				}
				if (_currentArtistFavoritesNextOffset <= beforeOffset)
				{
					break;
				}
				await Task.Yield();
			}
		}
		finally
		{
			if (generation == _artistFavoritesProactiveLoadGeneration)
			{
				_artistFavoritesProactiveLoadRunning = false;
			}
		}
	}

	private async Task<bool> LoadMoreArtistFavoritesAsync(int preserveSelectionIndex, bool proactive = false)
	{
		if (_artistFavoritesLoadMoreInFlight || !_currentArtistFavoritesHasMore)
		{
			return false;
		}
		_artistFavoritesLoadMoreInFlight = true;
		CancellationToken viewToken = GetCurrentViewContentToken();
		int offset = Math.Max(0, _currentArtistFavoritesNextOffset);
		bool applied = false;
		try
		{
			UpdateStatusBar(proactive ? L.T("Automatically loading more artists you follow…") : L.T("Loading more artists you follow…"));
			SearchResult<ArtistInfo> fetchResult = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetArtistSubscriptionsAsync(ArtistFavoritesPageSize, offset), $"artist_favorites:offset{offset}", viewToken, delegate(int attempt, Exception _)
			{
				SafeInvoke(delegate
				{
					UpdateStatusBar(L.F($"Could not load more artists you follow. Retrying (attempt {attempt})…"));
				});
			}).ConfigureAwait(continueOnCapturedContext: false);
			viewToken.ThrowIfCancellationRequested();
			List<ArtistInfo> pageItems = fetchResult?.Items ?? new List<ArtistInfo>();
			MarkArtistsSubscribed(pageItems);
			List<ArtistInfo> merged = CloneList(_currentArtists);
			HashSet<long> seenArtistIds = new HashSet<long>(merged.Where((ArtistInfo a) => a != null && a.Id > 0).Select((ArtistInfo a) => a.Id));
			foreach (ArtistInfo artist in pageItems)
			{
				if (artist == null)
				{
					continue;
				}
				if (artist.Id > 0 && !seenArtistIds.Add(artist.Id))
				{
					continue;
				}
				merged.Add(artist);
			}
			int nextOffset = (fetchResult == null) ? (offset + pageItems.Count) : (fetchResult.Offset + pageItems.Count);
			if (nextOffset <= offset && pageItems.Count > 0)
			{
				nextOffset = offset + pageItems.Count;
			}
			int totalCount = Math.Max(fetchResult?.TotalCount ?? 0, nextOffset);
			bool hasMore = fetchResult?.HasMore ?? false;
			if (pageItems.Count == 0)
			{
				hasMore = false;
			}
			await ExecuteOnUiThreadAsync(delegate
			{
				if (viewToken.IsCancellationRequested || !string.Equals(_currentViewSource, "artist_favorites", StringComparison.OrdinalIgnoreCase))
				{
					return;
				}
				_currentArtistFavoritesNextOffset = nextOffset;
				_currentArtistFavoritesHasMore = hasMore;
				_currentArtistFavoritesTotalCount = Math.Max(totalCount, merged.Count);
				PatchArtists(merged, 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: preserveSelectionIndex, allowSelection: false, refreshArtistDetails: false);
				UpdateStatusBar(BuildArtistFavoritesStatusText(_currentArtists.Count, _currentArtistFavoritesTotalCount, _currentArtistFavoritesHasMore));
				applied = true;
			}).ConfigureAwait(continueOnCapturedContext: false);
			return applied;
		}
		catch (Exception ex)
		{
			if (!TryHandleOperationCancelled(ex, L.T("Canceled loading more artists you follow")))
			{
				Debug.WriteLine($"[Artist] 自动加载更多收藏歌手失败: {ex}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!viewToken.IsCancellationRequested && string.Equals(_currentViewSource, "artist_favorites", StringComparison.OrdinalIgnoreCase))
					{
						UpdateStatusBar(L.T("Could not load more artists you follow. Refresh to retry."));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
			return false;
		}
		finally
		{
			if (!viewToken.IsCancellationRequested) _artistFavoritesLoadMoreInFlight = false;
		}
	}

	private async Task LoadArtistCategoryTypesAsync(bool skipSave = false)
	{
		if (!skipSave)
		{
			SaveNavigationState();
		}
		ViewLoadRequest request = new ViewLoadRequest("artist_category_types", L.T("Artist categories by type"), L.T("Loading artist types…"), !skipSave);
		ViewLoadResult<List<ListItemInfo>> loadResult = await RunViewLoadAsync(request, (CancellationToken _) => Task.FromResult((from option in ArtistMetadataHelper.GetTypeOptions()
			select new ListItemInfo
			{
				Type = ListItemType.Category,
				CategoryId = $"artist_type_{option.Code}",
				CategoryName = option.DisplayName
			}).ToList()), L.T("Canceled loading artist types")).ConfigureAwait(continueOnCapturedContext: true);
		if (!loadResult.IsCanceled)
		{
			DisplayListItems(loadResult.Value, request.ViewSource, request.AccessibleName, preserveSelection: false, announceHeader: true, suppressFocus: true);
			FocusListAfterEnrich(0, request.ViewSource);
			UpdateStatusBar(L.T("Select an artist type"));
		}
	}

	private async Task LoadArtistCategoryAreasAsync(int typeCode, bool skipSave = false)
	{
		if (!skipSave)
		{
			SaveNavigationState();
		}
		_currentArtistTypeFilter = typeCode;
		ViewLoadRequest request = new ViewLoadRequest($"artist_category_type:{typeCode}", L.T("Filter artists by region"), L.T("Loading artist regions…"), !skipSave);
		ViewLoadResult<List<ListItemInfo>> loadResult = await RunViewLoadAsync(request, (CancellationToken _) => Task.FromResult((from option in ArtistMetadataHelper.GetAreaOptions()
			select new ListItemInfo
			{
				Type = ListItemType.Category,
				CategoryId = $"artist_area_{typeCode}_{option.Code}",
				CategoryName = option.DisplayName
			}).ToList()), L.T("Canceled loading artist regions")).ConfigureAwait(continueOnCapturedContext: true);
		if (!loadResult.IsCanceled)
		{
			DisplayListItems(loadResult.Value, request.ViewSource, request.AccessibleName, preserveSelection: false, announceHeader: true, suppressFocus: true);
			FocusListAfterEnrich(0, request.ViewSource);
			UpdateStatusBar(L.T("Select an artist region"));
		}
	}

private async Task LoadArtistsByCategoryAsync(int typeCode, int areaCode, int offset = 0, bool skipSave = false, int pendingFocusIndex = -1)
{
	if (_enableArtistCategoryAll)
	{
		await LoadArtistsByCategoryAllAsync(typeCode, areaCode, skipSave, pendingFocusIndex);
		return;
	}
	try
	{
		_currentArtistCategoryLoadedAll = false;
		const int pageSize = 100;
		string paginationKey = BuildArtistCategoryPaginationKey(typeCode, areaCode);
		bool offsetClamped;
		int normalizedOffset = NormalizeOffsetWithCap(paginationKey, pageSize, offset, out offsetClamped);
		if (offsetClamped)
		{
			int normalizedPage = (normalizedOffset / pageSize) + 1;
			UpdateStatusBar(L.F($"Page number too high. Moved to page {normalizedPage}."));
		}
		offset = normalizedOffset;
			if (!skipSave)
			{
				SaveNavigationState();
			}
			_currentArtistTypeFilter = typeCode;
			_currentArtistAreaFilter = areaCode;
			string viewSource = $"artist_category_list:{typeCode}:{areaCode}:offset{offset}";
			int page = (offset / pageSize) + 1;
		int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
		ViewLoadRequest request = new ViewLoadRequest(viewSource, L.T("Artists by category"), L.T("Loading artists…"), !skipSave, requestFocusIndex);
		ViewLoadResult<SearchViewData<ArtistInfo>> loadResult = await RunViewLoadAsync(request, delegate
		{
			using (WorkScopes.BeginSkeleton("ArtistCategory", viewSource))
			{
				return Task.FromResult(BuildSearchSkeletonViewData(L.T("Artist categories"), "歌手", page, offset + 1, _currentArtists));
			}
		}, L.T("Canceled loading artist categories")).ConfigureAwait(continueOnCapturedContext: true);
		if (!loadResult.IsCanceled)
		{
			SearchViewData<ArtistInfo> skeleton = loadResult.Value;
			if (HasSkeletonItems(skeleton.Items))
			{
				DisplayArtists(skeleton.Items, showPagination: false, hasNextPage: false, skeleton.StartIndex, preserveSelection: false, viewSource, request.AccessibleName, suppressFocus: true);
			}
			UpdateStatusBar(request.LoadingText);
			EnrichArtistCategoryResultsAsync(typeCode, areaCode, offset, viewSource, request.AccessibleName, pendingFocusIndex);
		}
	}
	catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			Debug.WriteLine($"[Artist] 加载分类歌手失败: {ex3}");
			MessageBox.Show(L.F($"Could not load artist categories. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not load artist categories"));
		}
	}

private async Task LoadArtistsByCategoryAllAsync(int typeCode, int areaCode, bool skipSave = false, int pendingFocusIndex = -1)
{
	try
	{
		if (!skipSave)
		{
			SaveNavigationState();
		}
		_currentArtistTypeFilter = typeCode;
		_currentArtistAreaFilter = areaCode;
		int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
		const int page = 1;
		const int startIndex = 1;
		string viewSource = $"artist_category_list:{typeCode}:{areaCode}:offset0";
		ViewLoadRequest request = new ViewLoadRequest(viewSource, L.T("Artists by category"), L.T("Loading artists…"), !skipSave, requestFocusIndex);
		ViewLoadResult<SearchViewData<ArtistInfo>> loadResult = await RunViewLoadAsync(request, delegate
		{
			using (WorkScopes.BeginSkeleton("ArtistCategoryAll", viewSource))
			{
				return Task.FromResult(BuildSearchSkeletonViewData(L.T("Artist categories"), "歌手", page, startIndex, _currentArtists));
			}
		}, L.T("Canceled loading artist categories")).ConfigureAwait(continueOnCapturedContext: true);
		if (!loadResult.IsCanceled)
		{
			SearchViewData<ArtistInfo> skeleton = loadResult.Value;
			if (HasSkeletonItems(skeleton.Items))
			{
				DisplayArtists(skeleton.Items, showPagination: false, hasNextPage: false, skeleton.StartIndex, preserveSelection: false, viewSource, request.AccessibleName, suppressFocus: true);
			}
			UpdateStatusBar(request.LoadingText);
			EnrichArtistCategoryAllResultsAsync(typeCode, areaCode, viewSource, request.AccessibleName, pendingFocusIndex);
		}
	}
	catch (Exception ex)
	{
		Exception ex2 = ex;
		Exception ex3 = ex2;
		Debug.WriteLine($"[Artist] 加载分类歌手失败: {ex3}");
		MessageBox.Show(L.F($"Could not load artist categories. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
		UpdateStatusBar(L.T("Could not load artist categories"));
	}
}

private async Task EnrichArtistCategoryAllResultsAsync(int typeCode, int areaCode, string viewSource, string accessibleName, int pendingFocusIndex = -1)
{
	const int pageSize = 100;
	CancellationToken viewToken = GetCurrentViewContentToken();
	using (TrackListPopulation())
	using (WorkScopes.BeginEnrichment("ArtistCategoryAll", viewSource))
	{
		try
		{
			List<ArtistInfo> all = new List<ArtistInfo>();
			int offset = 0;
			int totalCount = 0;
			bool hasMore = true;
			bool firstApplied = false;
			int safety = 0;
			while (hasMore && safety < 200)
			{
				viewToken.ThrowIfCancellationRequested();
				SearchResult<ArtistInfo> result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetArtistsByCategoryAsync(typeCode, areaCode, pageSize, offset), $"artist_category:all:{typeCode}:{areaCode}:offset{offset}", viewToken, delegate(int attempt, Exception _)
				{
					SafeInvoke(delegate
					{
						UpdateStatusBar(L.F($"Could not load artist categories. Retrying (attempt {attempt})…"));
					});
				}).ConfigureAwait(continueOnCapturedContext: false);
				List<ArtistInfo> pageItems = result?.Items ?? new List<ArtistInfo>();
				if (pageItems.Count == 0)
				{
					hasMore = false;
					break;
				}
				all.AddRange(pageItems);
				offset = checked(offset + pageItems.Count);
				totalCount = Math.Max(totalCount, result?.TotalCount ?? 0);
				hasMore = result?.HasMore ?? false;
				if (pageItems.Count < pageSize)
				{
					hasMore = false;
				}
				safety++;
				bool currentHasMore = hasMore;
				bool allowSelection = !firstApplied;
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载歌手分类"))
					{
						_currentArtists = CloneList(all);
						_currentArtistCategoryLoadedAll = !currentHasMore;
						_currentArtistCategoryHasMore = false;
						_currentArtistCategoryTotalCount = _currentArtists.Count + (currentHasMore ? 1 : 0);
						PatchArtists(_currentArtists, 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex: pendingFocusIndex, allowSelection: allowSelection, refreshArtistDetails: allowSelection);
						if (allowSelection)
						{
							FocusListAfterEnrich(pendingFocusIndex, viewSource);
						}
						UpdateStatusBar(currentHasMore ? L.F($"Artists in this category: {_currentArtists.Count} loaded. Loading more…") : L.F($"Artists in this category: {_currentArtists.Count}"));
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
					if (!ShouldAbortViewRender(viewToken, "加载歌手分类"))
					{
						UpdateStatusBar(L.T("No artists"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
			await EnsureLibraryStateFreshAsync(LibraryEntityType.Artists);
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			if (TryHandleOperationCancelled(ex2, L.T("Canceled loading artist categories")))
			{
				return;
			}
			Debug.WriteLine($"[Artist] 加载分类歌手失败: {ex2}");
			await ExecuteOnUiThreadAsync(delegate
			{
				if (!ShouldAbortViewRender(viewToken, "加载歌手分类"))
				{
					MessageBox.Show(L.F($"Could not load artist categories. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
					UpdateStatusBar(L.T("Could not load artist categories"));
				}
			}).ConfigureAwait(continueOnCapturedContext: false);
		}
	}
}

	private async Task EnrichArtistCategoryResultsAsync(int typeCode, int areaCode, int offset, string viewSource, string accessibleName, int pendingFocusIndex = -1)
	{
		const int pageSize = 100;
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("ArtistCategory", viewSource))
		{
			try
			{
				SearchResult<ArtistInfo> result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetArtistsByCategoryAsync(typeCode, areaCode, pageSize, offset), $"artist_category:{typeCode}:{areaCode}:offset{offset}", viewToken, delegate(int attempt, Exception _)
				{
					SafeInvoke(delegate
					{
						UpdateStatusBar(L.F($"Could not load artist categories. Retrying (attempt {attempt})…"));
					});
				}).ConfigureAwait(continueOnCapturedContext: true);
				List<ArtistInfo> artists = result?.Items ?? new List<ArtistInfo>();
				int totalCount = result?.TotalCount ?? artists.Count;
				bool hasMore = result?.HasMore ?? false;
				string paginationKey = BuildArtistCategoryPaginationKey(typeCode, areaCode);
				if (TryHandlePaginationEmptyResult(paginationKey, offset, pageSize, totalCount, artists.Count, hasMore, viewSource, accessibleName))
				{
					return;
				}
				int page = (offset / pageSize) + 1;
				int maxPage = (totalCount > 0) ? Math.Max(1, (int)Math.Ceiling((double)totalCount / pageSize)) : page;
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载歌手分类"))
					{
						_currentArtists = CloneList(artists);
						_currentArtistCategoryHasMore = false;
						_currentArtistCategoryTotalCount = Math.Max(totalCount, offset + _currentArtists.Count);
						PatchArtists(_currentArtists, offset + 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex);
						FocusListAfterEnrich(pendingFocusIndex, viewSource);
						if (_currentArtists.Count == 0)
						{
							UpdateStatusBar(L.T("No artists"));
						}
						else
						{
							int loadedCount = offset + _currentArtists.Count;
							UpdateStatusBar(hasMore ? L.F($"Artists in this category: {loadedCount} loaded. More available.") : L.F($"Artists in this category: {loadedCount} loaded"));
						}
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Artists);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				string paginationKey = BuildArtistCategoryPaginationKey(typeCode, areaCode);
				if (TryHandlePaginationOffsetError(ex2, paginationKey, offset, pageSize, viewSource, accessibleName))
				{
					return;
				}
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading artist categories")))
				{
					return;
				}
				Debug.WriteLine($"[Artist] 加载分类歌手失败: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载歌手分类"))
					{
						MessageBox.Show(L.F($"Could not load artist categories. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Could not load artist categories"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task LoadAlbumCategoryTypesAsync(bool skipSave = false)
	{
		if (!skipSave)
		{
			SaveNavigationState();
		}
		ViewLoadRequest request = new ViewLoadRequest("new_album_category_periods", L.T("New albums by release date"), L.T("Loading release periods…"), !skipSave);
		ViewLoadResult<List<ListItemInfo>> loadResult = await RunViewLoadAsync(request, (CancellationToken _) => Task.FromResult((from option in ArtistMetadataHelper.GetNewAlbumPeriodOptions()
			select new ListItemInfo
			{
				Type = ListItemType.Category,
				CategoryId = $"new_album_period_{option.Code}",
				CategoryName = option.DisplayName
			}).ToList()), L.T("Canceled loading release periods")).ConfigureAwait(continueOnCapturedContext: true);
		if (!loadResult.IsCanceled)
		{
			DisplayListItems(loadResult.Value, request.ViewSource, request.AccessibleName, preserveSelection: false, announceHeader: true, suppressFocus: true);
			FocusListAfterEnrich(0, request.ViewSource);
			UpdateStatusBar(L.T("Select a release period"));
		}
	}

	private async Task LoadAlbumCategoryAreasAsync(int typeCode, bool skipSave = false)
	{
		if (!skipSave)
		{
			SaveNavigationState();
		}
		_currentAlbumTypeFilter = typeCode;
		ViewLoadRequest request = new ViewLoadRequest($"new_album_category_period:{typeCode}", L.T("Filter new albums by region"), L.T("Loading regions for new albums…"), !skipSave);
		ViewLoadResult<List<ListItemInfo>> loadResult = await RunViewLoadAsync(request, (CancellationToken _) => Task.FromResult((from option in ArtistMetadataHelper.GetNewAlbumAreaOptions()
			select new ListItemInfo
			{
				Type = ListItemType.Category,
				CategoryId = $"new_album_area_{typeCode}_{option.Code}",
				CategoryName = option.DisplayName
			}).ToList()), L.T("Canceled loading new album regions")).ConfigureAwait(continueOnCapturedContext: true);
		if (!loadResult.IsCanceled)
		{
			DisplayListItems(loadResult.Value, request.ViewSource, request.AccessibleName, preserveSelection: false, announceHeader: true, suppressFocus: true);
			FocusListAfterEnrich(0, request.ViewSource);
			UpdateStatusBar(L.T("Select a region for new albums"));
		}
	}

	private async Task LoadAlbumsByCategoryAsync(int typeCode, int areaCode, int offset = 0, bool skipSave = false, int pendingFocusIndex = -1)
	{
		if (_enableAlbumCategoryAll)
		{
			await LoadAlbumsByCategoryAllAsync(typeCode, areaCode, skipSave, pendingFocusIndex);
			return;
		}
		try
		{
			_currentAlbumCategoryLoadedAll = false;
			const int pageSize = AlbumCategoryPageSize;
			string paginationKey = BuildAlbumCategoryPaginationKey(typeCode, areaCode);
			bool offsetClamped;
			int normalizedOffset = NormalizeOffsetWithCap(paginationKey, pageSize, offset, out offsetClamped);
			if (offsetClamped)
			{
				int normalizedPage = (normalizedOffset / pageSize) + 1;
				UpdateStatusBar(L.F($"Page number too high. Moved to page {normalizedPage}."));
			}
			offset = normalizedOffset;
			if (!skipSave)
			{
				SaveNavigationState();
			}
			_currentAlbumTypeFilter = typeCode;
			_currentAlbumAreaFilter = areaCode;
			string viewSource = BuildAlbumCategoryViewSource(typeCode, areaCode, offset);
			int page = (offset / pageSize) + 1;
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			ViewLoadRequest request = new ViewLoadRequest(viewSource, L.T("New albums by category"), L.T("Loading new albums…"), !skipSave, requestFocusIndex);
			ViewLoadResult<SearchViewData<AlbumInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("AlbumCategory", viewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(L.T("New album categories"), "专辑", page, offset + 1, _currentAlbums));
				}
			}, L.T("Canceled loading new album categories")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<AlbumInfo> skeleton = loadResult.Value;
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplayAlbums(skeleton.Items, preserveSelection: false, viewSource, request.AccessibleName, skeleton.StartIndex, showPagination: false, hasNextPage: false, announceHeader: true, suppressFocus: true);
				}
				UpdateStatusBar(request.LoadingText);
				EnrichAlbumCategoryResultsAsync(typeCode, areaCode, offset, viewSource, request.AccessibleName, pendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			Debug.WriteLine($"[AlbumCategory] 加载分类专辑失败: {ex3}");
			MessageBox.Show(L.F($"Could not load new album categories. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not load new album categories"));
		}
	}

	private async Task LoadAlbumsByCategoryAllAsync(int typeCode, int areaCode, bool skipSave = false, int pendingFocusIndex = -1)
	{
		try
		{
			_currentAlbumCategoryLoadedAll = false;
			if (!skipSave)
			{
				SaveNavigationState();
			}
			_currentAlbumTypeFilter = typeCode;
			_currentAlbumAreaFilter = areaCode;
			int requestFocusIndex = (pendingFocusIndex >= 0) ? pendingFocusIndex : 0;
			const int page = 1;
			const int startIndex = 1;
			string viewSource = BuildAlbumCategoryViewSource(typeCode, areaCode, 0);
			ViewLoadRequest request = new ViewLoadRequest(viewSource, L.T("New albums by category"), L.T("Loading new albums…"), !skipSave, requestFocusIndex);
			ViewLoadResult<SearchViewData<AlbumInfo>> loadResult = await RunViewLoadAsync(request, delegate
			{
				using (WorkScopes.BeginSkeleton("AlbumCategoryAll", viewSource))
				{
					return Task.FromResult(BuildSearchSkeletonViewData(L.T("New album categories"), "专辑", page, startIndex, _currentAlbums));
				}
			}, L.T("Canceled loading new album categories")).ConfigureAwait(continueOnCapturedContext: true);
			if (!loadResult.IsCanceled)
			{
				SearchViewData<AlbumInfo> skeleton = loadResult.Value;
				if (HasSkeletonItems(skeleton.Items))
				{
					DisplayAlbums(skeleton.Items, preserveSelection: false, viewSource, request.AccessibleName, skeleton.StartIndex, showPagination: false, hasNextPage: false, announceHeader: true, suppressFocus: true);
				}
				UpdateStatusBar(request.LoadingText);
				EnrichAlbumCategoryAllResultsAsync(typeCode, areaCode, viewSource, request.AccessibleName, pendingFocusIndex);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			Debug.WriteLine($"[AlbumCategory] 加载分类专辑失败: {ex3}");
			MessageBox.Show(L.F($"Could not load new album categories. {ex3.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not load new album categories"));
		}
	}

	private async Task EnrichAlbumCategoryAllResultsAsync(int typeCode, int areaCode, string viewSource, string accessibleName, int pendingFocusIndex = -1)
	{
		const int pageSize = AlbumCategoryPageSize;
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("AlbumCategoryAll", viewSource))
		{
			try
			{
				List<AlbumInfo> all = new List<AlbumInfo>();
				int offset = 0;
				int totalCount = 0;
				bool hasMore = true;
				bool firstApplied = false;
				int safety = 0;
				while (hasMore && safety < 200)
				{
					viewToken.ThrowIfCancellationRequested();
					SearchResult<AlbumInfo> result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetNewAlbumsByCategoryAsync(typeCode, areaCode, pageSize, offset), $"new_album_category:all:{typeCode}:{areaCode}:offset{offset}", viewToken, delegate(int attempt, Exception _)
					{
						SafeInvoke(delegate
						{
							UpdateStatusBar(L.F($"Could not load new album categories. Retrying (attempt {attempt})…"));
						});
					}).ConfigureAwait(continueOnCapturedContext: false);
					List<AlbumInfo> pageItems = result?.Items ?? new List<AlbumInfo>();
					if (pageItems.Count == 0)
					{
						hasMore = false;
						break;
					}
					all.AddRange(pageItems);
					offset = checked(offset + pageItems.Count);
					totalCount = Math.Max(totalCount, result?.TotalCount ?? 0);
					hasMore = result?.HasMore ?? false;
					if (pageItems.Count < pageSize)
					{
						hasMore = false;
					}
					safety++;
					bool currentHasMore = hasMore;
					bool allowSelection = !firstApplied;
					await ExecuteOnUiThreadAsync(delegate
					{
						if (!ShouldAbortViewRender(viewToken, "加载新碟分类"))
						{
							_currentAlbums = CloneList(all);
							_currentAlbumCategoryLoadedAll = !currentHasMore;
							_currentAlbumCategoryHasMore = false;
							_currentAlbumCategoryTotalCount = _currentAlbums.Count + (currentHasMore ? 1 : 0);
							PatchAlbums(_currentAlbums, 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex, allowSelection);
							if (allowSelection)
							{
								FocusListAfterEnrich(pendingFocusIndex, viewSource);
							}
							UpdateStatusBar(currentHasMore ? L.F($"New albums in this category: {_currentAlbums.Count} loaded. Loading more…") : L.F($"New albums in this category: {_currentAlbums.Count}"));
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
						if (!ShouldAbortViewRender(viewToken, "加载新碟分类"))
						{
							UpdateStatusBar(L.T("No albums"));
						}
					}).ConfigureAwait(continueOnCapturedContext: false);
				}
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Albums);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading new album categories")))
				{
					return;
				}
				Debug.WriteLine($"[AlbumCategory] 加载分类专辑失败: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载新碟分类"))
					{
						MessageBox.Show(L.F($"Could not load new album categories. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Could not load new album categories"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task EnrichAlbumCategoryResultsAsync(int typeCode, int areaCode, int offset, string viewSource, string accessibleName, int pendingFocusIndex = -1)
	{
		const int pageSize = AlbumCategoryPageSize;
		CancellationToken viewToken = GetCurrentViewContentToken();
		using (TrackListPopulation())
		using (WorkScopes.BeginEnrichment("AlbumCategory", viewSource))
		{
			try
			{
				SearchResult<AlbumInfo> result = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetNewAlbumsByCategoryAsync(typeCode, areaCode, pageSize, offset), $"new_album_category:{typeCode}:{areaCode}:offset{offset}", viewToken, delegate(int attempt, Exception _)
				{
					SafeInvoke(delegate
					{
						UpdateStatusBar(L.F($"Could not load new album categories. Retrying (attempt {attempt})…"));
					});
				}).ConfigureAwait(continueOnCapturedContext: true);
				List<AlbumInfo> albums = result?.Items ?? new List<AlbumInfo>();
				int totalCount = result?.TotalCount ?? albums.Count;
				bool hasMore = result?.HasMore ?? false;
				string paginationKey = BuildAlbumCategoryPaginationKey(typeCode, areaCode);
				if (TryHandlePaginationEmptyResult(paginationKey, offset, pageSize, totalCount, albums.Count, hasMore, viewSource, accessibleName))
				{
					return;
				}
				int page = (offset / pageSize) + 1;
				int maxPage = (totalCount > 0) ? Math.Max(1, (int)Math.Ceiling((double)totalCount / pageSize)) : page;
				if (viewToken.IsCancellationRequested)
				{
					return;
				}
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载新碟分类"))
					{
						_currentAlbums = CloneList(albums);
						_currentAlbumCategoryHasMore = false;
						_currentAlbumCategoryTotalCount = Math.Max(totalCount, offset + _currentAlbums.Count);
						PatchAlbums(_currentAlbums, offset + 1, showPagination: false, hasPreviousPage: false, hasNextPage: false, pendingFocusIndex);
						FocusListAfterEnrich(pendingFocusIndex, viewSource);
						if (_currentAlbums.Count == 0)
						{
							UpdateStatusBar(L.T("No albums"));
						}
						else
						{
							int loadedCount = offset + _currentAlbums.Count;
							UpdateStatusBar(hasMore ? L.F($"New albums in this category: {loadedCount} loaded. More available.") : L.F($"New albums in this category: {loadedCount} loaded"));
						}
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
				await EnsureLibraryStateFreshAsync(LibraryEntityType.Albums);
			}
			catch (Exception ex)
			{
				Exception ex2 = ex;
				string paginationKey = BuildAlbumCategoryPaginationKey(typeCode, areaCode);
				if (TryHandlePaginationOffsetError(ex2, paginationKey, offset, pageSize, viewSource, accessibleName))
				{
					return;
				}
				if (TryHandleOperationCancelled(ex2, L.T("Canceled loading new album categories")))
				{
					return;
				}
				Debug.WriteLine($"[AlbumCategory] 加载分类专辑失败: {ex2}");
				await ExecuteOnUiThreadAsync(delegate
				{
					if (!ShouldAbortViewRender(viewToken, "加载新碟分类"))
					{
						MessageBox.Show(L.F($"Could not load new album categories. {ex2.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
						UpdateStatusBar(L.T("Could not load new album categories"));
					}
				}).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private void ConfigureArtistContextMenu(ArtistInfo artist)
	{
		insertPlayMenuItem.Visible = false;
		likeSongMenuItem.Visible = false;
		unlikeSongMenuItem.Visible = false;
		addToPlaylistMenuItem.Visible = false;
		removeFromPlaylistMenuItem.Visible = false;
		downloadSongMenuItem.Visible = false;
		downloadPlaylistMenuItem.Visible = false;
		downloadAlbumMenuItem.Visible = false;
		batchDownloadMenuItem.Visible = false;
		downloadCategoryMenuItem.Visible = false;
		batchDownloadPlaylistsMenuItem.Visible = false;
		cloudMenuSeparator.Visible = false;
		subscribePlaylistMenuItem.Visible = false;
		unsubscribePlaylistMenuItem.Visible = false;
		deletePlaylistMenuItem.Visible = false;
		subscribeSongAlbumMenuItem.Visible = false;
		subscribeSongAlbumMenuItem.Tag = null;
		subscribeSongArtistMenuItem.Visible = false;
		subscribeSongArtistMenuItem.Tag = null;
		subscribeAlbumMenuItem.Visible = false;
		unsubscribeAlbumMenuItem.Visible = false;
		shareArtistMenuItem.Visible = true;
		shareArtistMenuItem.Tag = artist;
		shareArtistCopyWebMenuItem.Tag = artist;
		shareArtistOpenWebMenuItem.Tag = artist;
		subscribeArtistMenuItem.Tag = artist;
		unsubscribeArtistMenuItem.Tag = artist;
		bool flag = shareArtistMenuItem.Visible;
		if (IsUserLoggedIn())
		{
			bool flag2 = IsArtistSubscribed(artist);
			subscribeArtistMenuItem.Visible = !flag2;
			unsubscribeArtistMenuItem.Visible = flag2;
			flag |= subscribeArtistMenuItem.Visible || unsubscribeArtistMenuItem.Visible;
		}
		else
		{
			subscribeArtistMenuItem.Visible = false;
			unsubscribeArtistMenuItem.Visible = false;
		}
		toolStripSeparatorArtist.Visible = flag;
	}

	private ArtistInfo? GetArtistFromMenuSender(object sender)
	{
		if (sender is ToolStripMenuItem { Tag: ArtistInfo tag })
		{
			return tag;
		}
		return GetSelectedArtistFromSelection();
	}

	private ArtistInfo? GetSelectedArtistFromSelection()
	{
		ListViewItem selectedListViewItemSafe = GetSelectedListViewItemSafe();
		if (selectedListViewItemSafe == null)
		{
			return null;
		}
		if (selectedListViewItemSafe.Tag is ArtistInfo result)
		{
			return result;
		}
		if (selectedListViewItemSafe.Tag is ListItemInfo { Type: ListItemType.Artist } listItemInfo)
		{
			return listItemInfo.Artist;
		}
		return null;
	}

	private void shareArtistMenuItem_Click(object sender, EventArgs e)
	{
		ArtistInfo artistFromMenuSender = GetArtistFromMenuSender(sender);
		if (artistFromMenuSender == null)
		{
			return;
		}
		try
		{
			string text = $"https://music.163.com/#/artist?id={artistFromMenuSender.Id}";
			TryCopyLinkToClipboard(text, L.T("Artist web link copied"));
		}
		catch (Exception ex)
		{
			MessageBox.Show(L.F($"Could not copy the link. {ex.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not copy link"));
		}
	}

	private void shareArtistOpenWebMenuItem_Click(object sender, EventArgs e)
	{
		ArtistInfo artistFromMenuSender = GetArtistFromMenuSender(sender);
		if (artistFromMenuSender == null || artistFromMenuSender.Id <= 0)
		{
			MessageBox.Show(L.T("Cannot open this artist’s page because their details are unavailable."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		string text = $"https://music.163.com/#/artist?id={artistFromMenuSender.Id}";
		TryOpenLinkInDefaultBrowser(text, L.T("Opened the artist’s page in the browser"));
	}

	private async void subscribeArtistMenuItem_Click(object sender, EventArgs e)
	{
		ArtistInfo artist = GetArtistFromMenuSender(sender);
		if (artist == null)
		{
			return;
		}
		await SubscribeArtistAsync(artist);
	}

	private async Task SubscribeArtistAsync(ArtistInfo artist)
	{
		if (artist == null || artist.Id <= 0)
		{
			MessageBox.Show(L.T("Cannot identify the artist. Follow canceled."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		if (!IsUserLoggedIn())
		{
			MessageBox.Show(L.T("Sign in to follow artists."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		try
		{
			UpdateStatusBar(L.T("Following artist…"));
			if (await _apiClient.SetArtistSubscriptionAsync(artist.Id, subscribe: true))
			{
				artist.IsSubscribed = true;
				UpdateArtistSubscriptionState(artist.Id, isSubscribed: true);
				MessageBox.Show(L.F($"Following {artist.Name}"), L.T("Success"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				UpdateStatusBar(L.T("Artist followed"));
				await RefreshArtistListAfterSubscriptionAsync(artist.Id);
			}
			else
			{
				MessageBox.Show(L.T("Could not follow this artist. Try again later."), L.T("Failed"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Could not follow artist"));
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show(L.F($"Could not follow this artist. {ex.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not follow artist"));
		}
	}

	private async void unsubscribeArtistMenuItem_Click(object sender, EventArgs e)
	{
		ArtistInfo artist = GetArtistFromMenuSender(sender);
		if (artist == null)
		{
			return;
		}
		if (!IsUserLoggedIn())
		{
			MessageBox.Show(L.T("Sign in to unfollow artists."), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		try
		{
			AnnounceStatusBarMessage(L.T("Unfollowing artist…"));
			if (await _apiClient.SetArtistSubscriptionAsync(artist.Id, subscribe: false))
			{
				artist.IsSubscribed = false;
				UpdateArtistSubscriptionState(artist.Id, isSubscribed: false);
				MessageBox.Show(L.F($"Unfollowed {artist.Name}"), L.T("Success"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				UpdateStatusBar(L.T("Artist unfollowed"));
				await RefreshArtistListAfterSubscriptionAsync(artist.Id);
			}
			else
			{
				MessageBox.Show(L.T("Could not unfollow this artist. Try again later."), L.T("Failed"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				UpdateStatusBar(L.T("Could not unfollow artist"));
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show(L.F($"Could not unfollow the artist. {ex.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
			UpdateStatusBar(L.T("Could not unfollow artist"));
		}
	}

	private void ApplyArtistDetailToArtist(ArtistInfo artist, ArtistDetail detail)
	{
		if (artist != null && detail != null)
		{
			bool flag = !string.IsNullOrWhiteSpace(detail.Name);
			bool flag2 = string.IsNullOrWhiteSpace(artist.Name) || string.Equals(artist.Name, L.T("Artist"), StringComparison.OrdinalIgnoreCase) || (artist.Id > 0 && string.Equals(artist.Name, L.F($"Artist {artist.Id}"), StringComparison.OrdinalIgnoreCase));
			if (flag && (flag2 || !string.Equals(artist.Name, detail.Name, StringComparison.OrdinalIgnoreCase)))
			{
				artist.Name = detail.Name;
			}
			artist.MusicCount = detail.MusicCount;
			artist.AlbumCount = detail.AlbumCount;
			artist.MvCount = detail.MvCount;
			artist.BriefDesc = (string.IsNullOrWhiteSpace(detail.BriefDesc) ? artist.BriefDesc : detail.BriefDesc);
			artist.Description = (string.IsNullOrWhiteSpace(detail.Description) ? artist.Description : detail.Description);
			artist.IsSubscribed = detail.IsSubscribed;
			UpdateArtistStatsCache(artist.Id, detail.MusicCount, detail.AlbumCount);
			UpdateArtistStatsInView(artist.Id, detail.MusicCount, detail.AlbumCount);
			string introText = ResolveArtistIntroText(artist);
			if (!string.IsNullOrWhiteSpace(introText))
			{
				UpdateArtistIntroCache(artist.Id, introText);
				UpdateArtistIntroInView(artist.Id, introText);
			}
		}
	}

	private bool TryGetCachedArtistStats(long artistId, out (int MusicCount, int AlbumCount) stats)
	{
		lock (_artistStatsCache)
		{
			return _artistStatsCache.TryGetValue(artistId, out stats);
		}
	}

	private bool TryGetCachedArtistIntro(long artistId, out string intro)
	{
		lock (_artistIntroCache)
		{
			return _artistIntroCache.TryGetValue(artistId, out intro);
		}
	}

	private void UpdateArtistStatsCache(long artistId, int musicCount, int albumCount)
	{
		if (artistId <= 0)
		{
			return;
		}
		lock (_artistStatsCache)
		{
			_artistStatsCache[artistId] = (musicCount, albumCount);
		}
	}

        private void UpdateArtistStatsInView(long artistId, int musicCount, int albumCount)
        {
                SafeInvoke(delegate
                {
                        var focusedBefore = CaptureFocusedResult();
                        bool layoutDirty = false;
                        foreach (ListViewItem item in resultListView.Items)
                        {
                                if (item.Tag is ArtistInfo artistInfo && artistInfo.Id == artistId)
                                {
                                        artistInfo.MusicCount = musicCount;
                                        artistInfo.AlbumCount = albumCount;
                                        EnsureSubItemCount(item, 6);
                                        if (item.SubItems.Count > 3)
                                        {
                                                item.SubItems[3].Text = BuildArtistStatsLabel(musicCount, albumCount);
                                                UpdateListViewItemAccessibilityProperties(item, IsNvdaRunningCached());
                                                layoutDirty = true;
                                        }
                                        break;
                                }
                        }
                        FinishFocusedResultUpdate(focusedBefore);
                        if (layoutDirty)
                        {
                                ScheduleResultListViewLayoutUpdate();
                        }
                });
        }

        private void UpdateArtistIntroInView(long artistId, string introText)
        {
                if (string.IsNullOrWhiteSpace(introText))
                {
                        return;
                }
                SafeInvoke(delegate
                {
                        var focusedBefore = CaptureFocusedResult();
                        bool layoutDirty = false;
                        foreach (ListViewItem item in resultListView.Items)
                        {
                                if (item.Tag is ArtistInfo artistInfo && artistInfo.Id == artistId)
                                {
                                        artistInfo.Description = introText;
                                        EnsureSubItemCount(item, 6);
                                        if (item.SubItems.Count > 4)
                                        {
                                                item.SubItems[4].Text = introText;
                                                UpdateListViewItemAccessibilityProperties(item, IsNvdaRunningCached());
                                                layoutDirty = true;
                                        }
                                        break;
                                }
                        }
                        FinishFocusedResultUpdate(focusedBefore);
                        if (layoutDirty)
                        {
                                ScheduleResultListViewLayoutUpdate();
                        }
                });
        }

	private void ScheduleArtistStatsRefresh(IEnumerable<ArtistInfo> artists)
	{
		if (_apiClient == null)
		{
			return;
		}
		List<ArtistInfo> pending = (from a in artists?.Where((ArtistInfo a) => a != null && a.Id > 0)
			group a by a.Id into g
			select g.First()).ToList();
		if (pending == null || pending.Count == 0)
		{
			return;
		}
		_artistStatsRefreshCts?.Cancel();
		_artistStatsRefreshCts?.Dispose();
		CancellationToken token = (_artistStatsRefreshCts = new CancellationTokenSource()).Token;
		lock (_artistStatsInFlight)
		{
			_artistStatsInFlight.Clear();
		}
		Task.Run(async delegate
		{
			try
			{
				if (TryGetListViewVisibleRange(out int visibleStart, out int visibleEnd))
				{
					HashSet<long> seen = new HashSet<long>();
					List<ArtistInfo> prioritized = new List<ArtistInfo>();
					int maxIndex = _currentArtists?.Count ?? 0;
					int start = Math.Max(0, Math.Min(visibleStart, maxIndex - 1));
					int end = Math.Max(start, Math.Min(visibleEnd, maxIndex - 1));
					for (int i = start; i <= end; i++)
					{
						ArtistInfo artistInfo = _currentArtists[i];
						if (artistInfo != null && artistInfo.Id > 0 && seen.Add(artistInfo.Id))
						{
							prioritized.Add(artistInfo);
						}
					}
					foreach (ArtistInfo artistInfo in pending)
					{
						if (artistInfo != null && artistInfo.Id > 0 && seen.Add(artistInfo.Id))
						{
							prioritized.Add(artistInfo);
						}
					}
					pending = prioritized;
				}
				SemaphoreSlim throttle = new SemaphoreSlim(Math.Max(1, ArtistDetailFetchConcurrency));
				List<Task> tasks = new List<Task>();
				foreach (ArtistInfo artist in pending)
				{
					if (token.IsCancellationRequested)
					{
						break;
					}
					bool needStats = artist.MusicCount <= 0 || artist.AlbumCount <= 0;
					bool hasIntro = !string.IsNullOrWhiteSpace(ResolveArtistIntroText(artist));
					bool introCacheHit = false;
					string cachedIntro = string.Empty;
					if (!hasIntro && TryGetCachedArtistIntro(artist.Id, out cachedIntro))
					{
						introCacheHit = true;
						if (!string.IsNullOrWhiteSpace(cachedIntro))
						{
							artist.Description = cachedIntro;
							hasIntro = true;
							UpdateArtistIntroInView(artist.Id, cachedIntro);
						}
					}
					if (TryGetCachedArtistStats(artist.Id, out var cachedStats))
					{
						UpdateArtistStatsInView(artist.Id, cachedStats.MusicCount, cachedStats.AlbumCount);
						needStats = false;
					}
					bool needIntroFetch = !hasIntro && !introCacheHit;
					if (!needStats && !needIntroFetch)
					{
						continue;
					}
					bool shouldFetch;
					lock (_artistStatsInFlight)
					{
						shouldFetch = _artistStatsInFlight.Add(artist.Id);
					}
					if (!shouldFetch)
					{
						continue;
					}
					await throttle.WaitAsync(token).ConfigureAwait(continueOnCapturedContext: false);
					bool includeIntro = needIntroFetch;
					tasks.Add(Task.Run(async delegate
					{
						try
						{
							ArtistDetail detail = await FetchWithRetryUntilCancel((CancellationToken ct) => _apiClient.GetArtistDetailAsync(artist.Id, includeIntroduction: includeIntro), $"artist_stats:{artist.Id}", token, delegate(int attempt, Exception ex7)
							{
								Debug.WriteLine($"[Artist] 刷新歌手统计失败（第 {attempt} 次）: {ex7.Message}");
							}).ConfigureAwait(continueOnCapturedContext: false);
							if (detail != null)
							{
								ApplyArtistDetailToArtist(artist, detail);
								if (includeIntro)
								{
									string introText = ResolveArtistIntroText(detail);
									if (string.IsNullOrWhiteSpace(introText))
									{
										UpdateArtistIntroCache(artist.Id, string.Empty);
									}
								}
							}
						}
						catch (OperationCanceledException)
						{
						}
						catch (Exception ex2)
						{
							Debug.WriteLine("[Artist] 刷新歌手统计放弃: " + ex2.Message);
						}
						finally
						{
							lock (_artistStatsInFlight)
							{
								_artistStatsInFlight.Remove(artist.Id);
							}
							throttle.Release();
						}
					}, token));
					if (ArtistDetailFetchDelayMs > 0)
					{
						try
						{
							await Task.Delay(ArtistDetailFetchDelayMs, token).ConfigureAwait(continueOnCapturedContext: false);
						}
						catch (OperationCanceledException)
						{
							break;
						}
					}
				}
				if (tasks.Count > 0)
				{
					await Task.WhenAll(tasks).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			catch (OperationCanceledException)
			{
			}
		}, token);
	}

	private async Task RefreshArtistListAfterSubscriptionAsync(long artistId)
	{
		try
		{
			if (string.Equals(_currentViewSource, "artist_favorites", StringComparison.OrdinalIgnoreCase))
			{
				await LoadArtistFavoritesAsync(skipSave: true, preserveSelection: true);
			}
			else if (_currentViewSource != null && _currentViewSource.StartsWith("artist_songs:", StringComparison.OrdinalIgnoreCase))
			{
				await LoadArtistSongsAsync(artistId, _currentArtistSongsOffset, skipSave: true, _artistSongSortState.CurrentOption);
			}
			else if (_currentViewSource != null && _currentViewSource.StartsWith("artist_albums:", StringComparison.OrdinalIgnoreCase))
			{
				await LoadArtistAlbumsAsync(artistId, _currentArtistAlbumsOffset, skipSave: true, _artistAlbumSortState.CurrentOption);
			}
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			Debug.WriteLine($"[Artist] 刷新列表失败: {ex3}");
		}
	}

	private static long ParseArtistIdFromViewSource(string source, string prefix)
	{
		if (!source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
		{
			return 0L;
		}
		string text = source.Substring(prefix.Length);
		int num = text.IndexOf(':');
		if (num >= 0)
		{
			text = text.Substring(0, num);
		}
		long result;
		return long.TryParse(text, out result) ? result : 0;
	}

	private static void ParseArtistListViewSource(string source, out long artistId, out int offset, out string order, string defaultOrder = "hot")
	{
		artistId = 0L;
		offset = 0;
		order = defaultOrder;
		string[] array = source.Split(':');
		if (array.Length >= 2)
		{
			long.TryParse(array[1], out artistId);
		}
		string text = array.LastOrDefault((string p) => p.StartsWith("offset", StringComparison.OrdinalIgnoreCase));
		if (!string.IsNullOrEmpty(text))
		{
			int.TryParse(text.Substring("offset".Length), out offset);
		}
		checked
		{
			for (int num = 0; num < array.Length; num++)
			{
				string text2 = array[num];
				if (text2.StartsWith("order", StringComparison.OrdinalIgnoreCase))
				{
					if (text2.Length > "order".Length)
					{
						order = text2.Substring("order".Length);
						break;
					}
					if (num + 1 < array.Length)
					{
						order = array[num + 1];
						break;
					}
				}
			}
		}
	}

	private static void ParseArtistCategoryListViewSource(string source, out int typeCode, out int areaCode, out int offset)
	{
		typeCode = -1;
		areaCode = -1;
		offset = 0;
		string[] array = source.Split(':');
		if (array.Length >= 3)
		{
			int.TryParse(array[1], out typeCode);
			int.TryParse(array[2], out areaCode);
		}
		string text = array.LastOrDefault((string p) => p.StartsWith("offset", StringComparison.OrdinalIgnoreCase));
		if (!string.IsNullOrEmpty(text))
		{
			int.TryParse(text.Substring("offset".Length), out offset);
		}
	}

	private static void ParseAlbumCategoryListViewSource(string source, out int typeCode, out int areaCode, out int offset)
	{
		typeCode = 0;
		areaCode = 0;
		offset = 0;
		string[] array = source.Split(':');
		if (array.Length >= 3)
		{
			int.TryParse(array[1], out typeCode);
			int.TryParse(array[2], out areaCode);
		}
		string text = array.LastOrDefault((string p) => p.StartsWith("offset", StringComparison.OrdinalIgnoreCase));
		if (!string.IsNullOrEmpty(text))
		{
			int.TryParse(text.Substring("offset".Length), out offset);
		}
	}

	private void UpdateArtistIntroCache(long artistId, string intro)
	{
		if (artistId <= 0)
		{
			return;
		}
		lock (_artistIntroCache)
		{
			_artistIntroCache[artistId] = intro ?? string.Empty;
		}
	}

	private static string StripOffsetSuffix(string source, out int offset)
	{
		offset = 0;
		if (string.IsNullOrWhiteSpace(source))
		{
			return source ?? string.Empty;
		}
		int index = source.LastIndexOf(":offset", StringComparison.OrdinalIgnoreCase);
		if (index < 0)
		{
			return source;
		}
		string tail = source.Substring(index + ":offset".Length);
		if (!int.TryParse(tail, out var parsed) || parsed < 0)
		{
			return source;
		}
		offset = parsed;
		return source.Substring(0, index);
	}

	private static void ParsePlaylistCategoryViewSource(string source, out string catName, out int offset)
	{
		catName = string.Empty;
		offset = 0;
		if (string.IsNullOrWhiteSpace(source))
		{
			return;
		}
		string baseSource = StripOffsetSuffix(source, out offset);
		if (!baseSource.StartsWith("playlist_cat_", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		catName = baseSource.Substring("playlist_cat_".Length);
	}

	private static bool TryResolveNewSongsArea(string baseSource, out int areaType, out string areaName)
	{
		if (NewSongsAreaMap.TryGetValue(baseSource, out var info))
		{
			areaType = info.AreaType;
			areaName = info.AreaName();
			return true;
		}
		areaType = 0;
		areaName = string.Empty;
		return false;
	}

	private static string ResolveNewSongsViewSource(int areaType)
	{
		foreach (var kv in NewSongsAreaMap)
		{
			if (kv.Value.AreaType == areaType)
			{
				return kv.Key;
			}
		}
		return "new_songs_all";
	}

	private static bool TryParseNewSongsViewSource(string source, out int areaType, out string areaName, out int offset, out string baseSource)
	{
		areaType = 0;
		areaName = string.Empty;
		offset = 0;
		baseSource = string.Empty;
		if (string.IsNullOrWhiteSpace(source))
		{
			return false;
		}
		baseSource = StripOffsetSuffix(source, out offset);
		return TryResolveNewSongsArea(baseSource, out areaType, out areaName);
	}

	private static void ParseToplistViewSource(string source, out int offset)
	{
		offset = 0;
		if (string.IsNullOrWhiteSpace(source))
		{
			return;
		}
		string baseSource = StripOffsetSuffix(source, out offset);
		if (!string.Equals(baseSource, "toplist", StringComparison.OrdinalIgnoreCase))
		{
			offset = 0;
		}
	}

	private static void ParseHighQualityViewSource(string source, out int offset)
	{
		offset = 0;
		if (string.IsNullOrWhiteSpace(source))
		{
			return;
		}
		string baseSource = StripOffsetSuffix(source, out offset);
		if (!string.Equals(baseSource, "highquality_playlists", StringComparison.OrdinalIgnoreCase))
		{
			offset = 0;
		}
	}

	private static string BuildPlaylistCategoryViewSource(string cat, int offset)
	{
		return $"playlist_cat_{cat}:offset{Math.Max(0, offset)}";
	}

	private static string BuildAlbumCategoryViewSource(int typeCode, int areaCode, int offset)
	{
		return $"new_album_category_list:{typeCode}:{areaCode}:offset{Math.Max(0, offset)}";
	}

	private static string BuildNewSongsViewSource(int areaType, int offset)
	{
		string baseSource = ResolveNewSongsViewSource(areaType);
		return $"{baseSource}:offset{Math.Max(0, offset)}";
	}

	private static string BuildToplistViewSource(int offset)
	{
		return $"toplist:offset{Math.Max(0, offset)}";
	}

	private static string BuildHighQualityViewSource(int offset)
	{
		return $"highquality_playlists:offset{Math.Max(0, offset)}";
	}

	private static string MapArtistSongsOrder(ArtistSongSortOption order)
	{
		return (order == ArtistSongSortOption.Time) ? "time" : "hot";
	}

	private static ArtistSongSortOption ResolveArtistSongsOrder(string? order)
	{
		return string.Equals(order, "time", StringComparison.OrdinalIgnoreCase) ? ArtistSongSortOption.Time : ArtistSongSortOption.Hot;
	}

	private static string MapArtistAlbumSort(ArtistAlbumSortOption sort)
	{
		return (sort == ArtistAlbumSortOption.Oldest) ? "oldest" : "latest";
	}

	private static ArtistAlbumSortOption ResolveArtistAlbumSort(string? sort)
	{
		return string.Equals(sort, "oldest", StringComparison.OrdinalIgnoreCase) ? ArtistAlbumSortOption.Oldest : ArtistAlbumSortOption.Latest;
	}

	private async Task EnsureArtistAlbumsTotalCountAsync(long artistId)
	{
		if (_currentArtistAlbumsTotalCount <= 0)
		{
			int totalCount = (await _apiClient.GetArtistAlbumsAsync(artistId, 1)).Item3;
			_currentArtistAlbumsTotalCount = totalCount;
		}
	}

	private void ClearArtistAlbumsAscendingCache(long? artistId = null)
	{
		if (artistId.HasValue)
		{
			_artistAlbumsAscendingCache.Remove(artistId.Value);
		}
		else
		{
			_artistAlbumsAscendingCache.Clear();
		}
	}

	private void TrimArtistAlbumsAscendingCache()
	{
		while (_artistAlbumsAscendingCache.Count > 4)
		{
			long num = _artistAlbumsAscendingCache.Keys.FirstOrDefault();
			if (num != 0)
			{
				_artistAlbumsAscendingCache.Remove(num);
				continue;
			}
			break;
		}
	}

	private async Task<List<AlbumInfo>> LoadArtistAlbumsAscendingListAsync(long artistId)
	{
		List<AlbumInfo> allAlbums = new List<AlbumInfo>();
		int offset = 0;
		bool hasMore = true;
		int safety = 0;
		checked
		{
			while (hasMore && safety < 200)
			{
				var (albums, more, total) = await _apiClient.GetArtistAlbumsAsync(artistId, 100, offset);
				if (albums == null || albums.Count == 0)
				{
					break;
				}
				allAlbums.AddRange(albums);
				offset += albums.Count;
				hasMore = more;
				_currentArtistAlbumsTotalCount = total;
				safety++;
			}
			allAlbums.Reverse();
			return allAlbums;
		}
	}

	private async Task<(List<AlbumInfo> Albums, int NormalizedOffset, bool HasMore)> LoadArtistAlbumsAscendingPageAsync(long artistId, int offset)
	{
		if (!_artistAlbumsAscendingCache.TryGetValue(artistId, out var cachedAlbums))
		{
			cachedAlbums = await LoadArtistAlbumsAscendingListAsync(artistId);
			_artistAlbumsAscendingCache[artistId] = cachedAlbums;
			TrimArtistAlbumsAscendingCache();
		}
		int totalCount = cachedAlbums.Count;
		if (totalCount == 0)
		{
			return (Albums: new List<AlbumInfo>(), NormalizedOffset: 0, HasMore: false);
		}
		checked
		{
			int normalizedOffset = Math.Max(0, Math.Min(offset, Math.Max(0, totalCount - 1)));
			int remaining = Math.Max(0, totalCount - normalizedOffset);
			int takeCount = Math.Min(100, remaining);
			if (takeCount <= 0)
			{
				return (Albums: new List<AlbumInfo>(), NormalizedOffset: normalizedOffset, HasMore: false);
			}
			List<AlbumInfo> page = cachedAlbums.Skip(normalizedOffset).Take(takeCount).ToList();
			bool hasMore = normalizedOffset + takeCount < totalCount;
			return (Albums: page, NormalizedOffset: normalizedOffset, HasMore: hasMore);
		}
	}


}
}
