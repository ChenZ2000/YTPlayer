using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;
using YTPlayer.Models;
using YTPlayer.Utils;

namespace YTPlayer
{
    public partial class MainForm
    {
        private sealed record FocusedResult(int Index, ListViewItem Item, string? Key, string? View,
            CancellationToken ViewToken, string Speech);

        private readonly Dictionary<int, (string Name, int? Role)> _annotatedRows = new();
        private System.Windows.Forms.Timer? _focusedResultTimer;
        private FocusedResult? _pendingFocusedResult;
        private bool _interruptFocusedResult;
        private bool _refreshSongFocus;

        // Compare the actual displayed columns, not _currentSongs or the cached
        // accessible name. The model may already have been updated by the caller.
        private FocusedResult? CaptureFocusedResult()
        {
            if (_isFormClosing || resultListView == null || !resultListView.IsHandleCreated ||
                !resultListView.ContainsFocus || MessageBox.IsThemedModalDialogActive || IsKeyboardMenuActive()) return null;
            int index = resultListView.FocusedItem?.Index ?? GetFocusedListViewIndex();
            if (index < 0 || index >= resultListView.Items.Count) return null;
            var row = resultListView.Items[index];
            return new FocusedResult(index, row, GetNavigationItemKey(index), _currentViewSource,
                GetCurrentViewContentToken(), BuildListViewItemSpeech(row));
        }

        private bool StillFocused(FocusedResult original, FocusedResult current)
        {
            return original.Index == current.Index && !original.ViewToken.IsCancellationRequested &&
                original.ViewToken == current.ViewToken && original.View == current.View &&
                (resultListView.VirtualMode || ReferenceEquals(original.Item, current.Item));
        }

        private static bool IsSongResult(ListViewItem item) =>
            item.Tag is int index && index >= 0 || item.Tag is ListItemInfo { Type: ListItemType.Song };

        private void FinishFocusedResultUpdate(FocusedResult? before)
        {
            if (before == null) return;
            FocusedResult? current = CaptureFocusedResult();
            if (current == null || !StillFocused(before, current)) return;
            // A loading row can legitimately acquire a key. Only allow the
            // original row or its completed placeholder to request speech.
            if (before.Key != null && current.Key != before.Key) return;
            if (current.Speech == before.Speech || IsListViewLoadingPlaceholderItem(current.Item) ||
                IsListViewRetryPlaceholderItem(current.Item)) return;
            QueueFocusedResult(current, interrupt: true, refreshSongFocus: IsSongResult(current.Item));
        }

        private void QueueFocusedListViewItemRefreshAnnouncement(int expectedIndex, bool interruptAnnouncement = true)
        {
            FocusedResult? current = CaptureFocusedResult();
            if (current != null && current.Index == expectedIndex) QueueFocusedResult(current, interruptAnnouncement);
        }

        private void QueueFocusedResult(FocusedResult current, bool interrupt, bool refreshSongFocus = false)
        {
            // Make a manual query correct immediately, without waiting for the
            // large-list layout/accessibility debounce. Never move focus to speak.
            bool nvda = IsNvdaRunningCached();
            UpdateListViewItemAccessibilityProperties(current.Item, nvda,
                updateAccessibleObjectName: ShouldUpdateAccessibleObjectNameForSelection(nvda));
            _pendingFocusedResult = current;
            _interruptFocusedResult = interrupt;
            _refreshSongFocus = refreshSongFocus;
            if (_focusedResultTimer == null)
            {
                _focusedResultTimer = new System.Windows.Forms.Timer { Interval = 120 };
                _focusedResultTimer.Tick += AnnouncePendingFocusedResult;
            }
            _focusedResultTimer.Stop();
            _focusedResultTimer.Start();
        }

        private void CancelFocusedResultAnnouncement()
        {
            _focusedResultTimer?.Stop();
            _pendingFocusedResult = null;
        }

        private void AnnouncePendingFocusedResult(object? sender, EventArgs args)
        {
            FocusedResult? pending = _pendingFocusedResult;
            CancelFocusedResultAnnouncement();
            if (pending == null) return;
            FocusedResult? current = CaptureFocusedResult();
            if (current == null || !StillFocused(pending, current) || current.Key != pending.Key ||
                (!_refreshSongFocus && current.Speech != pending.Speech) ||
                string.IsNullOrWhiteSpace(current.Speech) || IsListViewLoadingPlaceholderItem(current.Item) ||
                IsListViewRetryPlaceholderItem(current.Item)) return;
            if (_refreshSongFocus && !TtsHelper.IsBoyPcReaderActive())
            {
                // The row can receive another field after the last patch callback.
                // Announce the current contents once, with the real MSAA child ID.
                // Reselecting it would move the scroll position and fire more events.
                if (!current.Item.Focused) return;
                // A held arrow at the first or last row may have a buffered
                // delta, but cannot move away from this completed song.
                if ((_nvdaBufferedNavigationDelta < 0 && current.Index > 0) ||
                    (_nvdaBufferedNavigationDelta > 0 && current.Index < resultListView.Items.Count - 1)) return;
                bool nvda = IsNvdaRunningCached();
                UpdateListViewItemAccessibilityProperties(current.Item, nvda,
                    updateAccessibleObjectName: ShouldUpdateAccessibleObjectNameForSelection(nvda));
                NativeMethods.NotifyWinEvent(NativeMethods.EVENT_OBJECT_FOCUS, resultListView.Handle,
                    NativeMethods.OBJID_CLIENT, checked(current.Index + 1));
                RecordAccessibilityWinEventCall(1);
                return;
            }
            // Boy uses an index-only hidden column. For this reader, other list
            // types and explicit commands use one spoken notification instead.
            AnnounceUiMessage(current.Speech, _interruptFocusedResult);
        }

        private void SetResultRowProperties(int index, string text, int? role)
        {
            if (index < 0 || !resultListView.IsHandleCreated) return;
            if (_annotatedRows.TryGetValue(index, out var old) && old.Name == text && (role == null || role == old.Role)) return;
            AccessibilityPropertyService.TrySetListItemProperties(resultListView.Handle, index, text, role);
            _annotatedRows[index] = (text, role ?? old.Role);
        }

        private void ResetResultRowProperties()
        {
            CancelFocusedResultAnnouncement();
            if (resultListView.IsHandleCreated)
                foreach (int index in _annotatedRows.Keys)
                    AccessibilityPropertyService.ClearItemProperties(resultListView.Handle, index);
            _annotatedRows.Clear();
        }
    }
}
