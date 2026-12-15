using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using YTPlayer.Core;
using YTPlayer.Core.Download;
using YTPlayer.Models;
using YTPlayer.Models.Download;
using YTPlayer.Utils;

namespace YTPlayer.Forms.Download
{
    internal static class DownloadDirectory
    {
        internal static void Open(IWin32Window owner)
        {
            try
            {
                string path = ConfigManager.GetFullDownloadPath(ConfigManager.Instance.Load().DownloadDirectory);
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, L.F($"Could not open the download folder. {ex.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    internal sealed class DownloadNameDialog : Form
    {
        private readonly ConfigModel _settings = ConfigManager.Instance.Load();
        private readonly CheckedListBox _parts = new CheckedListBox
        {
            Name = "fileNameParts", AccessibleName = L.T("Filename fields and order"),
            TabIndex = 0, CheckOnClick = true, IntegralHeight = false, MinimumSize = new Size(200, 150)
        };
        private readonly ReadOnlyTextBox _preview = new ReadOnlyTextBox
        {
            Name = "fileNamePreview", TabIndex = 1, WordWrap = false, ScrollBars = ScrollBars.Both,
            MinimumSize = new Size(200, 88)
        };
        private readonly Button _up = new Button { Text = L.T("Move &up"), TabIndex = 0 };
        private readonly Button _down = new Button { Text = L.T("Move &down"), TabIndex = 1 };
        private bool _rebuilding;
        private bool _queued;
        private string _message = string.Empty;
        private readonly string _reorderHint = L.T("Press Ctrl+Alt+Up or Down to reorder.");
        private readonly SongInfo _songExample = new()
        {
            Name = L.T("The Moon Represents My Heart"), Artist = L.T("Teresa Teng"),
            Album = L.T("Love in Hong Kong"), PublishTime = "1977", Id = "4871918"
        };
        private readonly SongInfo _lyricsExample = new()
        {
            Name = L.T("The Goodbye Kiss"), Artist = L.T("Jacky Cheung"),
            Album = L.T("The Goodbye Kiss"), PublishTime = "1993", Id = "190449"
        };
        private readonly SongInfo _batchExample = new()
        {
            Name = L.T("Boundless Oceans, Vast Skies"), Artist = "Beyond",
            Album = L.T("Rock and Roll", "Beyond album"), PublishTime = "1993", Id = "347351"
        };

        internal DownloadNameDialog()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = L.T("Customize download filenames");
            Name = nameof(DownloadNameDialog);
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(590, 475);
            MinimumSize = new Size(420, 340);
            var close = new Button { Text = L.T("&Close"), DialogResult = DialogResult.Cancel, TabIndex = 2, Tag = "Primary" };
            var buttons = DialogLayout.CreateButtonRow(close, _down, _up);
            buttons.TabIndex = 2;
            CancelButton = close;
            _parts.AccessibleDescription = _reorderHint;
            string previewLabel = L.T("Preview");
            _preview.AccessibleName = _preview.AccessibleDescription = previewLabel;
            DialogLayout.CreateVertical(this, 1,
                new Label { Text = _reorderHint, UseMnemonic = false },
                _parts, new Label { Text = previewLabel }, _preview, buttons);
            ResumeLayout(true);
            ThemeManager.ApplyTheme(this);
            Rebuild(0);
            UpdatePreview();
            _parts.ItemCheck += OnPartCheck;
            _parts.SelectedIndexChanged += (_, _) =>
            {
                if (_rebuilding) return;
                UpdateMoveButtons();
                Announce(_reorderHint);
            };
            _up.Click += (_, _) => MovePart(-1);
            _down.Click += (_, _) => MovePart(1);
            Shown += (_, _) => _parts.Focus();
        }

        private void Rebuild(int selected)
        {
            _rebuilding = true;
            _parts.BeginUpdate();
            try
            {
                _parts.Items.Clear();
                foreach (var part in _settings.DownloadNameParts) _parts.Items.Add(part, part.Enabled);
                _parts.SelectedIndex = selected;
            }
            finally
            {
                _parts.EndUpdate();
                _rebuilding = false;
            }
            UpdateMoveButtons();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_parts.ContainsFocus && (keyData == (Keys.Control | Keys.Alt | Keys.Up) ||
                keyData == (Keys.Control | Keys.Alt | Keys.Down)))
            {
                MovePart((keyData & Keys.KeyCode) == Keys.Up ? -1 : 1);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void MovePart(int direction)
        {
            int index = _parts.SelectedIndex;
            int next = index + direction;
            var items = _settings.DownloadNameParts;
            if (index < 0 || next < 0 || next >= items.Count)
            {
                Announce(direction < 0 ? L.T("Already first.") : L.T("Already last."));
                return;
            }
            (items[index], items[next]) = (items[next], items[index]);
            Rebuild(next);
            _parts.Focus();
            SaveAndPreview();
        }

        private void OnPartCheck(object? sender, ItemCheckEventArgs e)
        {
            if (_rebuilding) return;
            var parts = _settings.DownloadNameParts;
            var part = parts[e.Index];
            if (e.NewValue == CheckState.Unchecked && !parts.Any(p => p != part && p.Enabled && p.Key != "track"))
            {
                e.NewValue = e.CurrentValue;
                Announce(L.T("Select at least one field other than the track number."));
                return;
            }
            // ItemCheck fires before CheckedItems contains the new value.
            part.Enabled = e.NewValue == CheckState.Checked;
            SaveAndPreview();
        }

        private void SaveAndPreview()
        {
            try
            {
                ConfigManager.Instance.Save(_settings);
                UpdatePreview();
                Announce(_reorderHint);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, L.F($"Could not save filename settings. {ex.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void UpdateMoveButtons()
        {
            _up.Enabled = _parts.SelectedIndex > 0;
            _down.Enabled = _parts.SelectedIndex >= 0 && _parts.SelectedIndex < _parts.Items.Count - 1;
        }

        private void UpdatePreview()
        {
            var parts = _settings.DownloadNameParts;
            string example = string.Join(Environment.NewLine,
                DownloadFileHelper.FormatName(_songExample, parts) + ".mp3",
                DownloadFileHelper.FormatName(_lyricsExample, parts) + ".lrc",
                DownloadFileHelper.FormatName(_batchExample, parts, 3) + ".mp3");
            if (_preview.Text != example) _preview.Text = example;
        }

        private void Announce(string message)
        {
            // Selection and ItemCheck can arrive together. Keep the preview out
            // of live notifications and speak only while the list has focus.
            _message = message;
            if (_queued || !IsHandleCreated) return;
            _queued = true;
            BeginInvoke(new Action(() =>
            {
                _queued = false;
                if (IsDisposed || !_parts.IsHandleCreated || !_parts.ContainsFocus) return;
                if (TtsHelper.IsBoyPcReaderActive() && TtsHelper.SpeakText(_message, interrupt: false)) return;
                AccessibilityAnnouncement.TryNotify(_parts, _message, AutomationNotificationProcessing.CurrentThenMostRecent);
            }));
        }
    }
}
