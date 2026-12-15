#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using YTPlayer.Models;
#pragma warning disable CS0219, CS8600, CS8601, CS8602, CS8603, CS8604, CS8618, CS8622, CS8625, CS8632, CS4014

namespace YTPlayer
{
public partial class MainForm
{
	private void ConfigureListViewForPodcasts()
	{
		DisableVirtualSongList();
		columnHeader0.Text = string.Empty;
		columnHeader1.Text = string.Empty;
		columnHeader2.Text = string.Empty;
		columnHeader3.Text = string.Empty;
		columnHeader4.Text = string.Empty;
		columnHeader5.Text = string.Empty;
	}

	private void ConfigureListViewForPodcastEpisodes()
	{
		DisableVirtualSongList();
		columnHeader0.Text = string.Empty;
		columnHeader1.Text = string.Empty;
		columnHeader2.Text = string.Empty;
		columnHeader3.Text = string.Empty;
		columnHeader4.Text = string.Empty;
		columnHeader5.Text = string.Empty;
	}

	private void DisplayPodcasts(List<PodcastRadioInfo> podcasts, bool showPagination = false, bool hasNextPage = false, int startIndex = 1, bool preserveSelection = false, string? viewSource = null, string? accessibleName = null, bool announceHeader = true, bool suppressFocus = false, bool allowSelection = true, bool includeNavigationRows = true)
	{
		MarkListViewLayoutDataChanged();
		ConfigureListViewForPodcasts();
		UpdateSequenceStartIndex(startIndex);
		int num = -1;
		if (preserveSelection && resultListView.SelectedIndices.Count > 0)
		{
			num = resultListView.SelectedIndices[0];
		}
		_currentSongs.Clear();
		_currentPlaylists.Clear();
		_currentAlbums.Clear();
		_currentArtists.Clear();
		_currentListItems.Clear();
		List<PodcastRadioInfo> list = (_currentPodcasts = CloneList(podcasts));
		_currentPodcastSounds.Clear();
		_currentPodcast = null;
		ApplyPodcastSubscriptionState(_currentPodcasts);
		if (list.Count == 0)
		{
			ShowListRetryPlaceholderCore(viewSource, accessibleName, L.T("Podcasts"), announceHeader, suppressFocus: IsSearchViewSource(viewSource));
			return;
		}
		resultListView.BeginUpdate();
		ResetListViewSelectionState();
		resultListView.Items.Clear();
		int num2 = startIndex;
		foreach (PodcastRadioInfo item in list)
		{
			string text = item?.DjName ?? string.Empty;
			if (!string.IsNullOrWhiteSpace(item?.SecondCategory))
			{
				text = (string.IsNullOrWhiteSpace(text) ? item.SecondCategory : (text + " / " + item.SecondCategory));
			}
			else if (!string.IsNullOrWhiteSpace(item?.Category))
			{
				text = (string.IsNullOrWhiteSpace(text) ? item.Category : (text + " / " + item.Category));
			}
			string text2 = ((item != null && item.ProgramCount > 0) ? L.F($"Episodes: {item.ProgramCount}") : string.Empty);
			ListViewItem value = new ListViewItem(new string[6]
			{
				string.Empty,
				FormatIndex(num2),
				item?.Name ?? L.T("Unknown"),
				text,
				text2,
				item?.Description ?? string.Empty
			})
			{
				Tag = item
			};
			SetListViewItemPrimaryText(value, value.SubItems[2].Text);
			resultListView.Items.Add(value);
			num2 = checked(num2 + 1);
		}
		if (showPagination && includeNavigationRows)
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
		EndListViewUpdateAndRefreshAccessibility();
                        string accessibleName2 = accessibleName ?? L.T("Podcasts");
                        ApplyListViewContext(viewSource, accessibleName2, announceHeader);
        int fallbackIndex = ((num >= 0) ? Math.Min(num, checked(resultListView.Items.Count - 1)) : 0);
        ApplyStandardListViewSelection(fallbackIndex, allowSelection, suppressFocus);
	}

	private void PatchPodcasts(List<PodcastRadioInfo> podcasts, int startIndex, bool showPagination = false, bool hasPreviousPage = false, bool hasNextPage = false, int pendingFocusIndex = -1, bool allowSelection = true, bool includeNavigationRows = true)
	{
		MarkListViewLayoutDataChanged();
		UpdateSequenceStartIndex(startIndex);
		int num = ((resultListView.SelectedIndices.Count > 0) ? resultListView.SelectedIndices[0] : pendingFocusIndex);
		_currentSongs.Clear();
		_currentPlaylists.Clear();
		_currentAlbums.Clear();
		_currentArtists.Clear();
		_currentListItems.Clear();
		List<PodcastRadioInfo> list = (_currentPodcasts = CloneList(podcasts));
		_currentPodcastSounds.Clear();
		_currentPodcast = null;
		ApplyPodcastSubscriptionState(_currentPodcasts);
		if (list.Count == 0)
		{
			ShowListRetryPlaceholderCore(_currentViewSource, resultListView?.AccessibleName, L.T("Podcasts"), announceHeader: true, suppressFocus: IsSearchViewSource(_currentViewSource));
			return;
		}
		var focusedBefore = CaptureFocusedResult();
		resultListView.BeginUpdate();
		int count = list.Count;
		int count2 = resultListView.Items.Count;
		int num2 = Math.Min(count, count2);
		checked
		{
			for (int i = 0; i < num2; i++)
			{
				PodcastRadioInfo podcastRadioInfo = list[i];
				ListViewItem listViewItem = resultListView.Items[i];
				EnsureSubItemCount(listViewItem, 6);
				string text = podcastRadioInfo?.DjName ?? string.Empty;
				if (!string.IsNullOrWhiteSpace(podcastRadioInfo?.SecondCategory))
				{
					text = (string.IsNullOrWhiteSpace(text) ? podcastRadioInfo.SecondCategory : (text + " / " + podcastRadioInfo.SecondCategory));
				}
				else if (!string.IsNullOrWhiteSpace(podcastRadioInfo?.Category))
				{
					text = (string.IsNullOrWhiteSpace(text) ? podcastRadioInfo.Category : (text + " / " + podcastRadioInfo.Category));
				}
				string text2 = ((podcastRadioInfo != null && podcastRadioInfo.ProgramCount > 0) ? L.F($"Episodes: {podcastRadioInfo.ProgramCount}") : string.Empty);
				listViewItem.SubItems[1].Text = FormatIndex(startIndex + i);
				listViewItem.SubItems[2].Text = podcastRadioInfo?.Name ?? L.T("Unknown");
				listViewItem.SubItems[3].Text = text;
				listViewItem.SubItems[4].Text = text2;
				listViewItem.SubItems[5].Text = podcastRadioInfo?.Description ?? string.Empty;
				listViewItem.Tag = podcastRadioInfo;
				SetListViewItemPrimaryText(listViewItem, listViewItem.SubItems[2].Text);
			}
			for (int j = count2; j < count; j++)
			{
				PodcastRadioInfo podcastRadioInfo2 = list[j];
				string text3 = podcastRadioInfo2?.DjName ?? string.Empty;
				if (!string.IsNullOrWhiteSpace(podcastRadioInfo2?.SecondCategory))
				{
					text3 = (string.IsNullOrWhiteSpace(text3) ? podcastRadioInfo2.SecondCategory : (text3 + " / " + podcastRadioInfo2.SecondCategory));
				}
				else if (!string.IsNullOrWhiteSpace(podcastRadioInfo2?.Category))
				{
					text3 = (string.IsNullOrWhiteSpace(text3) ? podcastRadioInfo2.Category : (text3 + " / " + podcastRadioInfo2.Category));
				}
				string text4 = ((podcastRadioInfo2 != null && podcastRadioInfo2.ProgramCount > 0) ? L.F($"Episodes: {podcastRadioInfo2.ProgramCount}") : string.Empty);
				ListViewItem value = new ListViewItem(new string[6]
				{
					string.Empty,
					FormatIndex(startIndex + j),
					podcastRadioInfo2?.Name ?? L.T("Unknown"),
					text3,
					text4,
					podcastRadioInfo2?.Description ?? string.Empty
				})
				{
					Tag = podcastRadioInfo2
				};
				SetListViewItemPrimaryText(value, value.SubItems[2].Text);
				resultListView.Items.Add(value);
			}
			for (int num3 = resultListView.Items.Count - 1; num3 >= count; num3--)
			{
				resultListView.Items.RemoveAt(num3);
			}
			if (unchecked(showPagination && includeNavigationRows))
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
			EndListViewUpdateAndRefreshAccessibility();
			if (allowSelection && resultListView.Items.Count > 0)
			{
				int fallbackIndex = ((num >= 0) ? Math.Min(num, resultListView.Items.Count - 1) : 0);
				fallbackIndex = ResolvePendingListFocusIndex(fallbackIndex);
				EnsureListSelectionWithoutFocus(fallbackIndex);
			}
			FinishFocusedResultUpdate(focusedBefore);
		}
	}

	private void DisplayPodcastEpisodes(List<PodcastEpisodeInfo> episodes, bool showPagination = false, bool hasNextPage = false, int startIndex = 1, bool preserveSelection = false, string? viewSource = null, string? accessibleName = null)
	{
		ConfigureListViewForPodcastEpisodes();
		UpdateSequenceStartIndex(startIndex);
		int num = -1;
		if (preserveSelection && resultListView.SelectedIndices.Count > 0)
		{
			num = resultListView.SelectedIndices[0];
		}
		List<PodcastEpisodeInfo> list = new List<PodcastEpisodeInfo>();
		if (episodes != null)
		{
			foreach (PodcastEpisodeInfo episode in episodes)
			{
				if (episode != null)
				{
					EnsurePodcastEpisodeSong(episode);
					list.Add(episode);
				}
			}
		}
		_currentPodcastSounds = list;
		_currentSongs = _currentPodcastSounds.Select((PodcastEpisodeInfo e) => e.Song ?? new SongInfo()).ToList();
		_currentPlaylists.Clear();
		_currentAlbums.Clear();
		_currentArtists.Clear();
		_currentListItems.Clear();
		_currentPodcasts.Clear();
		if (_currentPodcastSounds.Count == 0)
		{
			ShowListRetryPlaceholderCore(viewSource, accessibleName, L.T("Podcast episodes"), announceHeader: true, suppressFocus: IsSearchViewSource(viewSource));
			return;
		}
		resultListView.BeginUpdate();
		ResetListViewSelectionState();
		resultListView.Items.Clear();
		int num2 = startIndex;
		checked
		{
			foreach (PodcastEpisodeInfo currentPodcastSound in _currentPodcastSounds)
			{
				string text = string.Empty;
				if (!string.IsNullOrWhiteSpace(currentPodcastSound.RadioName))
				{
					text = currentPodcastSound.RadioName;
				}
				if (!string.IsNullOrWhiteSpace(currentPodcastSound.DjName))
				{
					text = (string.IsNullOrWhiteSpace(text) ? currentPodcastSound.DjName : (text + " / " + currentPodcastSound.DjName));
				}
				string text2 = currentPodcastSound.PublishTime?.ToString("yyyy-MM-dd") ?? string.Empty;
				if (currentPodcastSound.Duration > TimeSpan.Zero)
				{
					string text3 = $"{currentPodcastSound.Duration:mm\\:ss}";
					text2 = (string.IsNullOrEmpty(text2) ? text3 : (text2 + " | " + text3));
				}
				ListViewItem value = new ListViewItem(new string[6]
				{
					string.Empty,
					FormatIndex(num2),
					currentPodcastSound.Name ?? L.T("Unknown"),
					text,
					text2,
					currentPodcastSound.Description ?? string.Empty
				})
				{
					Tag = currentPodcastSound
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
                EndListViewUpdateAndRefreshAccessibility();
                ApplyListViewContext(viewSource, accessibleName, L.T("Podcast episodes"), announceHeader: true);
			if (IsListAutoFocusSuppressed || resultListView.Items.Count <= 0)
			{
				return;
			}
			int num3 = -1;
			bool flag = false;
			if (CanApplyPendingSongFocusForView(viewSource ?? _currentViewSource))
			{
				num3 = _currentSongs.FindIndex((SongInfo s) => s != null && string.Equals(s.Id, _pendingSongFocusId, StringComparison.OrdinalIgnoreCase));
				if (num3 < 0)
				{
					num3 = _currentSongs.FindIndex((SongInfo s) => s != null && s.IsCloudSong && !string.IsNullOrEmpty(s.CloudSongId) && string.Equals(s.CloudSongId, _pendingSongFocusId, StringComparison.OrdinalIgnoreCase));
				}
				flag = num3 >= 0;
			}
			if (num3 < 0)
			{
				num3 = ((num >= 0) ? Math.Min(num, resultListView.Items.Count - 1) : 0);
			}
			if (flag)
			{
				_pendingListFocusIndex = -1;
				_pendingListFocusViewSource = null;
			}
			num3 = ResolvePendingListFocusIndex(num3);
			EnsureListSelectionWithoutFocus(num3);
			if (flag)
			{
				MarkPlaybackFocusSatisfied(viewSource ?? _currentViewSource);
				if (resultListView != null && resultListView.CanFocus)
				{
					resultListView.Focus();
				}
			}
		}
	}

	private static (string CreatorLabel, string DetailLabel, string DescriptionLabel) BuildPodcastEpisodeDisplayLabels(PodcastEpisodeInfo? episode)
	{
		if (episode == null)
		{
			return (string.Empty, string.Empty, string.Empty);
		}
		string creator = string.Empty;
		if (!string.IsNullOrWhiteSpace(episode.RadioName))
		{
			creator = episode.RadioName;
		}
		if (!string.IsNullOrWhiteSpace(episode.DjName))
		{
			creator = string.IsNullOrWhiteSpace(creator) ? episode.DjName : (creator + " / " + episode.DjName);
		}
		string detail = episode.PublishTime?.ToString("yyyy-MM-dd") ?? string.Empty;
		if (episode.Duration > TimeSpan.Zero)
		{
			string duration = $"{episode.Duration:mm\\:ss}";
			detail = string.IsNullOrEmpty(detail) ? duration : (detail + " | " + duration);
		}
		return (creator, detail, episode.Description ?? string.Empty);
	}

	private void FillListViewItemFromPodcastEpisodeInfo(ListViewItem item, PodcastEpisodeInfo? episode, int displayIndex)
	{
		EnsureSubItemCount(item, 6);
		var labels = BuildPodcastEpisodeDisplayLabels(episode);
		item.SubItems[1].Text = FormatIndex(displayIndex);
		item.SubItems[2].Text = episode?.Name ?? L.T("Unknown");
		item.SubItems[3].Text = labels.CreatorLabel;
		item.SubItems[4].Text = labels.DetailLabel;
		item.SubItems[5].Text = labels.DescriptionLabel;
		item.Tag = episode;
		SetListViewItemPrimaryText(item, item.SubItems[2].Text);
	}

	private void PatchPodcastEpisodes(List<PodcastEpisodeInfo> episodes, int startIndex = 1, int pendingFocusIndex = -1, bool allowSelection = true)
	{
		MarkListViewLayoutDataChanged();
		ConfigureListViewForPodcastEpisodes();
		UpdateSequenceStartIndex(startIndex);
		int selectedIndex = (resultListView.SelectedIndices.Count > 0) ? resultListView.SelectedIndices[0] : pendingFocusIndex;
		List<PodcastEpisodeInfo> list = new List<PodcastEpisodeInfo>();
		if (episodes != null)
		{
			foreach (PodcastEpisodeInfo episode in episodes)
			{
				if (episode != null)
				{
					EnsurePodcastEpisodeSong(episode);
					list.Add(episode);
				}
			}
		}
		_currentPodcastSounds = list;
		_currentSongs = _currentPodcastSounds.Select((PodcastEpisodeInfo e) => e.Song ?? new SongInfo()).ToList();
		_currentPlaylists.Clear();
		_currentAlbums.Clear();
		_currentArtists.Clear();
		_currentListItems.Clear();
		_currentPodcasts.Clear();
		if (_currentPodcastSounds.Count == 0)
		{
			ShowListRetryPlaceholderCore(_currentViewSource, resultListView?.AccessibleName, L.T("Podcast episodes"), announceHeader: true, suppressFocus: IsSearchViewSource(_currentViewSource));
			return;
		}
		var focusedBefore = CaptureFocusedResult();
		resultListView.BeginUpdate();
		checked
		{
			int count = _currentPodcastSounds.Count;
			int itemCount = resultListView.Items.Count;
			int updateCount = Math.Min(count, itemCount);
			for (int i = 0; i < updateCount; i++)
			{
				ListViewItem item = resultListView.Items[i];
				FillListViewItemFromPodcastEpisodeInfo(item, _currentPodcastSounds[i], startIndex + i);
			}
			for (int i = itemCount; i < count; i++)
			{
				ListViewItem item = new ListViewItem(new string[6]);
				FillListViewItemFromPodcastEpisodeInfo(item, _currentPodcastSounds[i], startIndex + i);
				resultListView.Items.Add(item);
			}
			for (int i = resultListView.Items.Count - 1; i >= count; i--)
			{
				resultListView.Items.RemoveAt(i);
			}
			EndListViewUpdateAndRefreshAccessibility();
			if (allowSelection && resultListView.Items.Count > 0)
			{
				int fallbackIndex = (selectedIndex >= 0) ? Math.Min(selectedIndex, resultListView.Items.Count - 1) : 0;
				fallbackIndex = ResolvePendingListFocusIndex(fallbackIndex);
				EnsureListSelectionWithoutFocus(fallbackIndex);
			}
			FinishFocusedResultUpdate(focusedBefore);
		}
	}

}
}
