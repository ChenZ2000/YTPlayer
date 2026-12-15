using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using YTPlayer.Core.Recognition;
using YTPlayer.Models;
using YTPlayer.Utils;

namespace YTPlayer.Forms
{
    internal sealed class SongRecognitionDialog : Form
    {
        private readonly ComboBox _device = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = L.T("Audio input") };
        private readonly ComboBox _duration = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = L.T("Maximum listening time") };
        private readonly TextBox _status = new ReadOnlyTextBox { Dock = DockStyle.Fill, AccessibleName = L.T("Recognition status"), Text = L.T("Use a microphone to identify music around you, or system audio for music on your PC. Listening stops at the first match.") };
        private readonly Button _start = new() { Text = L.T("&Start"), AutoSize = true, AccessibleName = L.T("Start song recognition") };
        private readonly Button _cancel = new() { Text = L.T("&Cancel (Esc)"), AutoSize = true, AccessibleName = L.T("Cancel song recognition"), DialogResult = DialogResult.Cancel };
        private readonly Func<AudioInputDeviceInfo, int, CancellationToken, IProgress<SongRecognitionProgress>, Task<SongRecognitionResult>> _recognize;
        private readonly CancellationToken _ownerToken;
        private CancellationTokenSource? _running;
        private bool _closeRequested;
        public AudioInputDeviceInfo? SelectedDevice => _device.SelectedItem as AudioInputDeviceInfo;
        public int SelectedDurationSeconds => new[] { 6, 15, 24 }[Math.Max(0, _duration.SelectedIndex)];
        public SongRecognitionResult? Result { get; private set; }

        public SongRecognitionDialog(IReadOnlyList<AudioInputDeviceInfo> devices, string? preferredDeviceId,
            Func<AudioInputDeviceInfo, int, CancellationToken, IProgress<SongRecognitionProgress>, Task<SongRecognitionResult>> recognize,
            CancellationToken ownerToken = default)
        {
            if (devices.Count == 0) throw new ArgumentException(L.T("Select at least one device."), nameof(devices));
            SuspendLayout();
            _recognize = recognize; _ownerToken = ownerToken;
            Text = L.T("Song recognition"); AccessibleName = Text;
            AccessibleDescription = L.T("Press Esc to cancel. If there’s no match, YTPlayer keeps listening.");
            StartPosition = FormStartPosition.CenterParent; MinimizeBox = MaximizeBox = false; ShowInTaskbar = false;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi; Font = new Font("Microsoft YaHei UI", 10F);
            ClientSize = new Size(500, 290); MinimumSize = new Size(480, 320);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 6 };
            layout.AutoScroll = true;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _status.MinimumSize = new Size(0, 60);
            for (int i = 0; i < 6; i++) layout.RowStyles.Add(new RowStyle(i == 4 ? SizeType.Percent : SizeType.AutoSize, i == 4 ? 100 : 0));
            layout.Controls.Add(new Label { Text = L.T("Audio input"), AutoSize = true }, 0, 0);
            layout.Controls.Add(_device, 0, 1);
            layout.Controls.Add(new Label { Text = L.T("Maximum listening time"), AutoSize = true, Margin = new Padding(0, 8, 0, 0) }, 0, 2);
            layout.Controls.Add(_duration, 0, 3);
            _status.Margin = new Padding(0, 12, 0, 12); layout.Controls.Add(_status, 0, 4);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.Add(_cancel); buttons.Controls.Add(_start); layout.Controls.Add(buttons, 0, 5);
            DialogLayout.EnableVerticalScrolling(layout, 4);
            Controls.Add(layout); AcceptButton = _start; CancelButton = _cancel;
            foreach (var d in devices.GroupBy(d => d.DeviceId).Select(g => g.First())) _device.Items.Add(d);
            int selected = devices.ToList().FindIndex(d => d.DeviceId == preferredDeviceId);
            if (selected < 0 && preferredDeviceId?.StartsWith("rec:", StringComparison.Ordinal) == true && int.TryParse(preferredDeviceId[4..], out int oldIndex))
                selected = devices.ToList().FindIndex(d => d.BassDeviceIndex == oldIndex);
            _device.SelectedIndex = Math.Max(0, selected);
            _duration.Items.AddRange(new object[] { L.T("Quick: up to 6 seconds"), L.T("Standard: up to 15 seconds"), L.T("Extended: up to 24 seconds") });
            _duration.SelectedIndex = 1;
            _start.Click += async (_, _) => await RecognizeAsync();
            Shown += (_, _) => _device.Focus();
            ResumeLayout(true);
            ThemeManager.ApplyTheme(this);
        }

        private async Task RecognizeAsync()
        {
            if (_running != null || SelectedDevice == null) return;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_ownerToken);
            _running = cancellation; _closeRequested = false;
            _device.Enabled = _duration.Enabled = _start.Enabled = false;
            // Keep focus off frequently changing text while recording, so a screen
            // reader does not continuously feed progress speech back into the input.
            _cancel.Focus();
            var progress = new Progress<SongRecognitionProgress>(p =>
            {
                if (!IsDisposed && _running == cancellation && !cancellation.IsCancellationRequested)
                    _status.Text = p.Message + L.F($"\r\nListening for up to {p.MaximumSeconds} seconds. Press Esc to cancel.");
            });
            bool success = false;
            try
            {
                Result = await _recognize(SelectedDevice, SelectedDurationSeconds, cancellation.Token, progress);
                cancellation.Token.ThrowIfCancellationRequested();
                if (Result.Matches.Count > 0) success = true;
                else _status.Text = L.T("No match. Try listening longer or adjusting the volume. For system audio, select the device playing the music.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { _closeRequested = true; }
            catch (Exception ex) { _status.Text = L.F($"Song recognition failed. {ex.Message}"); }
            finally
            {
                _running = null;
                if (!IsDisposed)
                {
                    _device.Enabled = _duration.Enabled = _start.Enabled = _cancel.Enabled = true;
                    if (success || _closeRequested) { DialogResult = success ? DialogResult.OK : DialogResult.Cancel; Close(); }
                    else _status.Focus();
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_running != null)
            {
                e.Cancel = true; _closeRequested = true;
                _running.Cancel(); _cancel.Enabled = false;
                _status.Text = L.T("Canceling and releasing the audio device…");
            }
            base.OnFormClosing(e);
        }
    }
}
