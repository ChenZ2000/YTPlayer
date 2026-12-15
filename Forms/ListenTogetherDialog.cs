using System;
using System.Drawing;
using System.Windows.Forms;

namespace YTPlayer
{
    public sealed class ListenTogetherDialog : Form
    {
        private readonly TextBox _hostUrlTextBox;
        private readonly Button _startHostButton;
        private readonly Button _copyUrlButton;
        private readonly Button _stopHostButton;
        private readonly TextBox _connectUrlTextBox;
        private readonly Button _connectButton;
        private readonly Button _disconnectButton;
        private readonly Label _statusLabel;
        private readonly Label _hostLabel;
        private readonly Label _connectLabel;
        private readonly Button _closeButton;
        private readonly TextBox _playbackTextBox;

        public ListenTogetherDialog()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            Size = new Size(700, 470);
            MinimumSize = new Size(620, 450);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                Padding = new Padding(12),
                ColumnCount = 1,
                RowCount = 7
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _hostLabel = new Label
            {
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            };

            _hostUrlTextBox = new TextBox
            {
                ReadOnly = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, 8)
            };

            var hostButtonPanel = new FlowLayoutPanel
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                Margin = new Padding(0, 0, 0, 14)
            };

            _startHostButton = new Button
            {
                AutoSize = true,
            };
            _copyUrlButton = new Button
            {
                AutoSize = true,
            };
            _stopHostButton = new Button
            {
                AutoSize = true,
                Enabled = false
            };
            hostButtonPanel.Controls.Add(_startHostButton);
            hostButtonPanel.Controls.Add(_copyUrlButton);
            hostButtonPanel.Controls.Add(_stopHostButton);

            _connectLabel = new Label
            {
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            };

            _connectUrlTextBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, 8)
            };

            var connectButtonPanel = new FlowLayoutPanel
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                Margin = new Padding(0, 0, 0, 14)
            };
            _connectButton = new Button
            {
                AutoSize = true,
            };
            _disconnectButton = new Button
            {
                AutoSize = true,
                Enabled = false
            };
            connectButtonPanel.Controls.Add(_connectButton);
            connectButtonPanel.Controls.Add(_disconnectButton);

            _statusLabel = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.TopLeft
            };

            root.Controls.Add(_hostLabel, 0, 0);
            root.Controls.Add(_hostUrlTextBox, 0, 1);
            root.Controls.Add(hostButtonPanel, 0, 2);

            var connectPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 3,
                Margin = new Padding(0)
            };
            connectPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            connectPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            connectPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            connectPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            connectPanel.Controls.Add(_connectLabel, 0, 0);
            connectPanel.Controls.Add(_connectUrlTextBox, 0, 1);
            connectPanel.Controls.Add(connectButtonPanel, 0, 2);

            root.Controls.Add(connectPanel, 0, 3);
            root.Controls.Add(_statusLabel, 0, 4);
            _playbackTextBox = new Utils.ReadOnlyTextBox
            {
                ReadOnly = true, Multiline = true, Dock = DockStyle.Fill,
                MinimumSize = new Size(0, 60),
                ScrollBars = ScrollBars.Vertical,
                Margin = new Padding(0, 8, 0, 8)
            };
            root.Controls.Add(_playbackTextBox, 0, 5);
            _closeButton = new Button
            {
                AutoSize = true, DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right
            };
            _closeButton.Click += (_, _) => Close();
            CancelButton = _closeButton;
            root.Controls.Add(_closeButton, 0, 6);
            Utils.DialogLayout.EnableVerticalScrolling(root, 5);
            Controls.Add(root);

            _startHostButton.Click += (_, _) => StartHostingRequested?.Invoke(this, EventArgs.Empty);
            _copyUrlButton.Click += (_, _) => CopyUrlRequested?.Invoke(this, EventArgs.Empty);
            _stopHostButton.Click += (_, _) => StopHostingRequested?.Invoke(this, EventArgs.Empty);
            _connectButton.Click += (_, _) => ConnectRequested?.Invoke(this, _connectUrlTextBox.Text);
            _disconnectButton.Click += (_, _) => DisconnectRequested?.Invoke(this, EventArgs.Empty);
            RefreshLanguage();
            SetStatus(string.Empty);
            SetPlaybackSummary(null);
            ResumeLayout(true);
        }

        internal void RefreshLanguage()
        {
            Text = L.T("Listen Together");
            AccessibleName = L.T("Listen Together");
            AccessibleDescription = L.T("Create a room and share the invite link, or paste a full invite link to join. Press Esc to close this window and stay in the room.");
            _hostLabel.Text = L.T("Listen Together invite link");
            _hostUrlTextBox.AccessibleName = L.T("Listen Together invite link");
            _startHostButton.Text = L.T("&Start a room");
            _startHostButton.AccessibleName = L.T("Create a Listen Together room");
            _copyUrlButton.Text = L.T("&Copy invite link");
            _copyUrlButton.AccessibleName = L.T("Copy Listen Together invite link");
            _stopHostButton.Text = L.T("Leave Lis&ten Together");
            _stopHostButton.AccessibleName = L.T("Leave the Listen Together room");
            _connectLabel.Text = L.T("Paste the full Listen Together invite link");
            _connectUrlTextBox.AccessibleName = L.T("Paste the full Listen Together invite link");
            _connectButton.Text = L.T("&Join room");
            _connectButton.AccessibleName = L.T("Join a Listen Together room");
            _disconnectButton.Text = L.T("Leave room (&D)");
            _disconnectButton.AccessibleName = L.T("Leave the Listen Together room");
            _statusLabel.AccessibleName = L.T("Listen Together status");
            _playbackTextBox.AccessibleName = L.T("Room playback");
            _closeButton.Text = L.T("Close (Esc) (&X)");
            _closeButton.AccessibleName = L.T("Close this window and stay in the room");
        }

        public event EventHandler? StartHostingRequested;

        public event EventHandler? CopyUrlRequested;

        public event EventHandler? StopHostingRequested;

        public event EventHandler<string>? ConnectRequested;

        public event EventHandler? DisconnectRequested;

        public void SetSession(bool connected, bool host, bool busy, string inviteUrl)
        {
            if (_hostUrlTextBox.Text != inviteUrl) _hostUrlTextBox.Text = inviteUrl;
            _startHostButton.Enabled = !connected && !busy;
            _copyUrlButton.Enabled = connected && !busy && inviteUrl.Length > 0;
            _stopHostButton.Enabled = connected && host && !busy;
            _connectButton.Enabled = !connected && !busy;
            _connectUrlTextBox.Enabled = !connected && !busy;
            _disconnectButton.Enabled = connected && !host && !busy;
        }

        public void SetStatus(string status)
        {
            string text = string.IsNullOrWhiteSpace(status) ? L.T("Not in a Listen Together room") : status;
            if (_statusLabel.Text == text && !string.IsNullOrEmpty(_statusLabel.AccessibleName)) return;
            _statusLabel.Text = text;
            _statusLabel.AccessibleName = L.F($"Listen Together status: {_statusLabel.Text}");
        }

        public void SetPlaybackSummary(string? summary)
        {
            string text = Utils.ReadOnlyTextBox.NormalizeLineEndings(string.IsNullOrWhiteSpace(summary) ? L.T("After you join, the song, playback status and position appear here.") : summary);
            if (_playbackTextBox.Text == text) return;
            int start = _playbackTextBox.SelectionStart, length = _playbackTextBox.SelectionLength;
            _playbackTextBox.Text = text;
            _playbackTextBox.Select(Math.Min(start, text.Length), Math.Min(length, Math.Max(0, text.Length - start)));
        }
    }
}
