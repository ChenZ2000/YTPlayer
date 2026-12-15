using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using YTPlayer.Utils;
using MessageBox = YTPlayer.MessageBox;
using System.ComponentModel;
using System.Windows.Forms;
using YTPlayer.Update;

namespace YTPlayer.Forms
{
    public partial class UpdateCheckDialog : Form
    {
        private readonly UpdateServiceClient _updateClient;
        private CancellationTokenSource? _cts;
        private UpdateDialogState _state = UpdateDialogState.Checking;
        private UpdatePlan? _pendingPlan;
        private UpdateCheckResult? _lastResult;

        public UpdateCheckDialog()
        {
            InitializeComponent();
            ThemeManager.ApplyTheme(this);
            currentVersionLabel.Text = L.F($"Current version: v{VersionInfo.Version}");
            _updateClient = new UpdateServiceClient(UpdateConstants.DefaultEndpoint, "YTPlayer", VersionInfo.Version);
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Func<UpdatePlan, bool>? UpdateLauncher { get; set; }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            BeginCheck();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_state == UpdateDialogState.Checking && _cts != null && !_cts.IsCancellationRequested)
            {
                _cts.Cancel();
                cancelButton.Enabled = false;
                statusLabel.Text = L.T("Canceling…");
                e.Cancel = true;
                return;
            }

            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                components?.Dispose();
                _cts?.Cancel();
                _cts?.Dispose();
                _updateClient?.Dispose();
            }

            base.Dispose(disposing);
        }

        private void BeginCheck()
        {
            _state = UpdateDialogState.Checking;
            _pendingPlan = null;
            _lastResult = null;
            retryButton.Visible = false;
            retryButton.Enabled = false;
            updateButton.Visible = false;
            cancelButton.Text = L.T("Cancel");
            cancelButton.Enabled = true;
            statusLabel.Text = L.T("Checking for updates…");
            progressBar.Value = 0;
            progressBar.Style = ProgressBarStyle.Marquee;
            SetResultText(L.T("Checking for a new version…"));
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _ = RunCheckAsync(_cts.Token);
        }

        private async Task RunCheckAsync(CancellationToken token)
        {
            try
            {
                var result = await PollUpdateStatusAsync(token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                _lastResult = result;

                var asset = UpdateFormatting.SelectPreferredAsset(result.Response.Data?.Assets);
                bool updateAvailable = result.Response.Data?.UpdateAvailable == true && asset != null;

                progressBar.Style = ProgressBarStyle.Continuous;
                progressBar.Value = 100;

                if (updateAvailable)
                {
                    var plan = UpdatePlan.FromResponse(result.Response, asset!, VersionInfo.Version);
                    _pendingPlan = plan;
                    ShowUpdateAvailable(plan, result);
                }
                else
                {
                    ShowUpToDate(result);
                }
            }
            catch (OperationCanceledException)
            {
                if (_state == UpdateDialogState.Checking)
                {
                    _state = UpdateDialogState.Cancelled;
                    statusLabel.Text = L.T("Check canceled");
                    cancelButton.Text = L.T("Close");
                    cancelButton.Enabled = true;
                    retryButton.Visible = true;
                    retryButton.Enabled = true;
                }
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        private async Task<UpdateCheckResult> PollUpdateStatusAsync(CancellationToken token)
        {
            UpdateCheckResult result;
            while (true)
            {
                result = await _updateClient.CheckForUpdatesAsync(VersionInfo.Version, token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();

                if (!result.ShouldPollForCompletion)
                {
                    return result;
                }

                int delaySeconds = NormalizePollDelay(result.GetRecommendedPollDelaySeconds(4));
                ShowPendingStatus(result, delaySeconds);
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), token).ConfigureAwait(true);
            }
        }

        private void ShowPendingStatus(UpdateCheckResult result, int nextDelaySeconds)
        {
            _state = UpdateDialogState.Checking;
            cancelButton.Text = L.T("Cancel");
            cancelButton.Enabled = true;
            retryButton.Visible = false;
            retryButton.Enabled = false;
            updateButton.Visible = false;

            string status = string.IsNullOrWhiteSpace(result.Status) ? "pending" : result.Status;
            string message = result.Response.Message ?? L.T("Preparing update…");
            statusLabel.Text = message;

            var combined = result.CombinedProgress;
            if (combined != null && combined.Count > 0)
            {
                progressBar.Style = ProgressBarStyle.Continuous;
                int lastProgress = combined[combined.Count - 1].Progress;
                progressBar.Value = Math.Max(progressBar.Minimum, Math.Min(progressBar.Maximum, lastProgress));
            }
            else
            {
                progressBar.Style = ProgressBarStyle.Marquee;
            }

            var lines = new List<string>
            {
                L.F($"Status: {status}"),
                message
            };

            if (combined != null)
            {
                foreach (var stage in combined)
                {
                    string line = $"{stage.Progress,3}% [{stage.State}] {stage.Message}";
                    lines.Add(line);
                }
            }

            if (result.Response.Data?.Cache?.Ready == false && result.Response.Data.Cache.Asset?.Name != null)
            {
                lines.Add(L.F($"Preparing: {result.Response.Data.Cache.Asset.Name}"));
            }

            lines.Add(L.F($"Next attempt in about {nextDelaySeconds} seconds"));

            SetResultText(lines);
        }

        private static int NormalizePollDelay(int seconds)
        {
            if (seconds < 1)
            {
                return 4;
            }

            if (seconds < 2)
            {
                return 2;
            }

            if (seconds > 30)
            {
                return 30;
            }

            return seconds;
        }

        private void ShowUpdateAvailable(UpdatePlan plan, UpdateCheckResult result)
        {
            _state = UpdateDialogState.ReadyToInstall;
            string versionLabel = UpdateFormatting.FormatVersionLabel(plan, result?.Response?.Data?.Latest?.SemanticVersion);
            statusLabel.Text = L.F($"Version {versionLabel} is available");

            updateButton.Visible = true;
            updateButton.Enabled = true;
            cancelButton.Text = L.T("Cancel");
            cancelButton.Enabled = true;
            retryButton.Visible = false;

            var summaryLines = new List<string>
            {
                L.F($"Current version: v{VersionInfo.Version}"),
                L.F($"Latest version: {versionLabel}"),
                L.F($"Update package: {plan.AssetName} ({UpdateFormatting.FormatSize(plan.AssetSize)})")
            };

            if (!string.IsNullOrWhiteSpace(plan.ReleaseTitle))
            {
                summaryLines.Add(L.F($"Title: {plan.ReleaseTitle}"));
            }

            if (plan.PublishedAt.HasValue)
            {
                summaryLines.Add(L.F($"Published: {plan.PublishedAt.Value:yyyy-MM-dd HH:mm}"));
            }

            if (!string.IsNullOrWhiteSpace(plan.ReleasePage))
            {
                summaryLines.Add(L.F($"Release page: {plan.ReleasePage}"));
            }

            summaryLines.Add(L.T("Select “Update now” to install or close this window to update later."));
            SetResultText(summaryLines);
        }

        private void ShowUpToDate(UpdateCheckResult? result)
        {
            _state = UpdateDialogState.UpToDate;
            statusLabel.Text = L.T("YTPlayer is up to date.");
            cancelButton.Text = L.T("Close");
            cancelButton.Enabled = true;
            retryButton.Visible = false;
            updateButton.Visible = false;

            string latestText = result?.Response?.Data?.Latest != null
                ? L.F($"Latest version: {UpdateFormatting.FormatVersionLabel(null, result.Response.Data.Latest.SemanticVersion)}")
                : L.T("Could not retrieve the latest version information.");

            SetResultText(
                L.F($"Current version: v{VersionInfo.Version}"),
                latestText,
                L.T("You have the latest version."));
        }

        private void ShowError(string message)
        {
            _state = UpdateDialogState.Error;
            statusLabel.Text = L.F($"Could not check for updates. {message}");
            cancelButton.Text = L.T("Close");
            cancelButton.Enabled = true;
            retryButton.Visible = true;
            retryButton.Enabled = true;
            updateButton.Visible = false;
            progressBar.Style = ProgressBarStyle.Continuous;
            progressBar.Value = 0;
            SetResultText(L.F($"Could not check for updates. {message}"), L.T("Check your internet connection or try again later."));
        }

        private void retryButton_Click(object sender, EventArgs e)
        {
            BeginCheck();
        }

        private void cancelButton_Click(object sender, EventArgs e)
        {
            if (_state == UpdateDialogState.Checking && _cts != null && !_cts.IsCancellationRequested)
            {
                cancelButton.Enabled = false;
                statusLabel.Text = L.T("Canceling…");
                _cts.Cancel();
                return;
            }

            DialogResult = DialogResult.Cancel;
            Close();
        }

        private void updateButton_Click(object sender, EventArgs e)
        {
            if (_pendingPlan == null)
            {
                return;
            }

            if (UpdateLauncher == null)
            {
                MessageBox.Show(this, L.T("No update installer is configured."), L.T("Cannot start update"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            updateButton.Enabled = false;
            cancelButton.Enabled = false;
            bool started = false;

            try
            {
                started = UpdateLauncher.Invoke(_pendingPlan);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, L.F($"Could not start the updater. {ex.Message}"), L.T("Update failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            if (started)
            {
                statusLabel.Text = L.T("The updater has started. YTPlayer is closing…");
                DialogResult = DialogResult.OK;
                Close();
            }
            else
            {
                updateButton.Enabled = true;
                cancelButton.Enabled = true;
            }
        }

        private void SetResultText(params string[] lines)
        {
            resultView.SetDocument(new SemanticDocumentBuilder(L.T("Update check results"))
                .List((lines ?? Array.Empty<string>()).Where(line => !string.IsNullOrWhiteSpace(line))).Build());
        }

        private void SetResultText(IEnumerable<string> lines)
        {
            if (lines == null)
            {
                SetResultText(Array.Empty<string>());
                return;
            }

            SetResultText(lines.Where(line => !string.IsNullOrWhiteSpace(line)).ToArray());
        }

        private enum UpdateDialogState
        {
            Checking,
            ReadyToInstall,
            UpToDate,
            Error,
            Cancelled
        }
    }
}


