using System;
using System.Collections.Generic;
using YTPlayer.Utils;
using MessageBox = YTPlayer.MessageBox;
using System.ComponentModel;
using System.Windows.Forms;
using YTPlayer.Update;

namespace YTPlayer.Forms
{
    public partial class UpdateAvailablePromptDialog : Form
    {
        private readonly UpdatePlan _plan;
        private readonly string _versionLabel;

        public UpdateAvailablePromptDialog(UpdatePlan plan, string? versionLabel = null)
        {
            _plan = plan ?? throw new ArgumentNullException(nameof(plan));
            InitializeComponent();
            ThemeManager.ApplyTheme(this);

            _versionLabel = string.IsNullOrWhiteSpace(versionLabel)
                ? UpdateFormatting.FormatVersionLabel(plan, null)
                : versionLabel!;

            summaryLabel.Text = L.F($"New version available: {_versionLabel}");
            resultView.SetDocument(BuildSummaryDocument());
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Func<UpdatePlan, bool>? UpdateLauncher { get; set; }

        private SemanticDocument BuildSummaryDocument()
        {
            var lines = new List<string>
            {
                L.F($"Current version: v{VersionInfo.Version}"),
                L.F($"Latest version: {_versionLabel}"),
                L.F($"Update package: {_plan.AssetName} ({UpdateFormatting.FormatSize(_plan.AssetSize)})")
            };

            if (!string.IsNullOrWhiteSpace(_plan.ReleaseTitle))
            {
                lines.Add(L.F($"Title: {_plan.ReleaseTitle}"));
            }

            if (_plan.PublishedAt.HasValue)
            {
                lines.Add(L.F($"Published: {_plan.PublishedAt:yyyy-MM-dd HH:mm}"));
            }

            if (!string.IsNullOrWhiteSpace(_plan.ReleasePage))
            {
                lines.Add(L.F($"Release page: {_plan.ReleasePage}"));
            }

            return new SemanticDocumentBuilder(L.T("Update details")).List(lines)
                .Paragraph(L.T("Select “Update now” to start the updater or “Close” to update later.")).Build();
        }

        private void updateButton_Click(object sender, EventArgs e)
        {
            if (UpdateLauncher == null)
            {
                Close();
                return;
            }

            bool started = false;
            try
            {
                started = UpdateLauncher.Invoke(_plan);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, L.F($"Could not start the update. {ex.Message}"), L.T("Update failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (started)
            {
                Close();
            }
        }

        private void closeButton_Click(object sender, EventArgs e)
        {
            Close();
        }
    }
}


