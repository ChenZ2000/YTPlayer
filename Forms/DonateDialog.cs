using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using YTPlayer.Utils;

namespace YTPlayer.Forms
{
    internal sealed class DonateDialog : Form
    {
        private static string DonatePrompt => L.T("Scan with WeChat to buy ChenZ a snack!");
        private readonly PictureBox _qrPictureBox;
        private readonly Label _subtitleLabel;

        public DonateDialog()
        {
            _qrPictureBox = new PictureBox();
            _subtitleLabel = new Label();

            InitializeComponent();
            ThemeManager.ApplyTheme(this);
            TryLoadQrImage();
        }

        private void InitializeComponent()
        {
            SuspendLayout();
            Text = DonatePrompt;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Regular, GraphicsUnit.Point, 134);
            ClientSize = new Size(420, 520);
            KeyPreview = true;
            KeyDown += HandleEscKey;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(20)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _subtitleLabel.AutoSize = true;
            _subtitleLabel.Dock = DockStyle.Fill;
            _subtitleLabel.TextAlign = ContentAlignment.MiddleCenter;
            _subtitleLabel.Margin = new Padding(0, 0, 0, 12);
            _subtitleLabel.Text = L.T("Loading QR code…");

            _qrPictureBox.Dock = DockStyle.Fill;
            _qrPictureBox.SizeMode = PictureBoxSizeMode.Zoom;
            _qrPictureBox.BorderStyle = BorderStyle.FixedSingle;
            _qrPictureBox.Margin = new Padding(0, 0, 0, 12);

            var closeButton = new Button
            {
                Text = L.T("Close"),
                AutoSize = true,
                DialogResult = DialogResult.OK,
                Anchor = AnchorStyles.Right
            };

            var buttonPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            buttonPanel.Controls.Add(closeButton);

            layout.Controls.Add(_subtitleLabel, 0, 0);
            layout.Controls.Add(_qrPictureBox, 0, 1);
            layout.Controls.Add(buttonPanel, 0, 2);

            Controls.Add(layout);
            AcceptButton = closeButton;
            ResumeLayout(true);
        }

        private void TryLoadQrImage()
        {
            try
            {
                _qrPictureBox.Image = LoadQrImage();
                _subtitleLabel.Text = DonatePrompt;
            }
            catch (Exception ex)
            {
                _qrPictureBox.Visible = false;
                _subtitleLabel.Text = L.F($"Could not load the QR code. {ex.Message}");
            }
        }

        private static Image LoadQrImage()
        {
            using var fileStream = typeof(DonateDialog).Assembly.GetManifestResourceStream("YTPlayer.WeChatQRCode.jpg")
                ?? throw new FileNotFoundException(L.T("QR code resource not found."));
            using var originalImage = Image.FromStream(fileStream);
            return (Image)originalImage.Clone();
        }

        private void HandleEscKey(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Close();
            }
        }
    }
}


