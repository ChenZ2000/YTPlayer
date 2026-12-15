using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using YTPlayer.Utils;
using MessageBox = YTPlayer.MessageBox;

namespace YTPlayer.Forms
{
    internal sealed class PurchaseLinkDialog : Form
    {
        private readonly string _purchaseUrl;
        private readonly ReadOnlyTextBox _messageTextBox;
        private readonly Button _openButton;
        private readonly Button _cancelButton;

        public bool PurchaseRequested { get; private set; }

        public PurchaseLinkDialog(string songName, string albumName, string purchaseUrl)
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            _purchaseUrl = purchaseUrl ?? throw new ArgumentNullException(nameof(purchaseUrl));
            PurchaseRequested = false;

            string albumDisplay = string.IsNullOrWhiteSpace(albumName) ? L.T("This album") : L.F($"“{albumName}”", "music title");
            string songDisplay = string.IsNullOrWhiteSpace(songName) ? L.T("this song") : L.F($"“{songName}”", "music title");
            string description = L.F($"{albumDisplay} is a paid album on NetEase Cloud Music. Buy the album to play {songDisplay}.\n\n") +
                                 L.T("Select “Purchase” to open NetEase Cloud Music in your browser. Sign in with the same account, buy the album, then return here to play the track.");

            Text = L.T("Purchase digital album");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(460, 260);

            _messageTextBox = new ReadOnlyTextBox
            {
                AutoSize = false,
                Location = new Point(15, 15),
                Size = new Size(390, 100),
                MinimumSize = new Size(0, 100),
                Text = description,
                AccessibleName = L.T("Purchase instructions"),
                TabIndex = 0,
                TabStop = true
            };

            _openButton = new Button
            {
                Text = L.T("Purchase"),
                TabIndex = 1,
                DialogResult = DialogResult.OK,
                Location = new Point(220, 130),
                Size = new Size(90, 30)
            };
            _openButton.Click += (_, __) => OpenPurchaseLink(true);

            _cancelButton = new Button
            {
                Text = L.T("Cancel"),
                TabIndex = 2,
                DialogResult = DialogResult.Cancel,
                Location = new Point(320, 130),
                Size = new Size(90, 30)
            };
            _cancelButton.Click += (_, __) =>
            {
                PurchaseRequested = false;
                Close();
            };

            var buttons = DialogLayout.CreateButtonRow(_cancelButton, _openButton);
            buttons.TabIndex = 1;
            DialogLayout.CreateVertical(this, 0, _messageTextBox, buttons);
            AcceptButton = _openButton;
            CancelButton = _cancelButton;
            Load += (_, __) =>
            {
                ActiveControl = _messageTextBox;
                _messageTextBox.Select(0, 0);
            };
            ResumeLayout(true);
            ThemeManager.ApplyTheme(this);
        }

        private void OpenPurchaseLink(bool closeAfterLaunch)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _purchaseUrl,
                    UseShellExecute = true
                });

                PurchaseRequested = true;
                if (closeAfterLaunch)
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    L.F($"Could not open the purchase link. {ex.Message}"),
                    L.T("Error"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
    }
}


