using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using YTPlayer.Utils;
using YTPlayer.Update;

namespace YTPlayer.Updater
{
    internal partial class UpdaterForm : Form
    {
        private readonly UpdatePlan _plan;
        private readonly UpdaterOptions _options;
        private readonly string _sessionDirectory;
        private readonly string _packageDirectory;
        private readonly string _extractionDirectory;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly UpdateServiceClient _updateClient;
        private UpdaterState _state = UpdaterState.Initializing;
        private bool _mainRestarted = false;
        private string? _downloadedPackagePath;

        private const int DownloadStart = 5;
        private const int DownloadEnd = 55;
        private const int ExtractEnd = 70;
        private const int WaitEnd = 80;
        private const int ApplyEnd = 92;
        private const int VerifyEnd = 97;
        private const int RelaunchEnd = 100;

        public UpdaterForm(UpdatePlan plan, UpdaterOptions options)
        {
            _plan = plan ?? throw new ArgumentNullException(nameof(plan));
            _options = options ?? throw new ArgumentNullException(nameof(options));

            _sessionDirectory = Path.GetDirectoryName(options.PlanFile) ?? Path.GetTempPath();
            _packageDirectory = Path.Combine(_sessionDirectory, "package");
            _extractionDirectory = Path.Combine(_sessionDirectory, "extracted");

            Directory.CreateDirectory(_packageDirectory);
            Directory.CreateDirectory(_extractionDirectory);

            InitializeComponent();
            IconAssetProvider.TryApplyFormIcon(this);
            ThemeManager.ApplyTheme(this);
            logPlaceholderLabel.ForeColor = ThemeManager.Current.TextSecondary;
            UpdateLogPlaceholder();

            string formattedVersion = GetFormattedVersion();
            headingLabel.Text = L.F($"Updating to {formattedVersion}");
            versionLabel.Text = L.F($"Target version: {formattedVersion}");

            string versionForAgent = string.IsNullOrWhiteSpace(_plan.DisplayVersion) ? "0.0.0" : _plan.DisplayVersion;
            _updateClient = new UpdateServiceClient(UpdateConstants.DefaultEndpoint, "YTPlayer.Updater", versionForAgent);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _ = RunUpdateWorkflowAsync();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_state == UpdaterState.Running && !_cts.IsCancellationRequested)
            {
                _cts.Cancel();
                cancelButton.Enabled = false;
                AppendLog(L.T("Canceling…"));
                e.Cancel = true;
                return;
            }

            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                components?.Dispose();
                _cts.Cancel();
                _cts.Dispose();
                _updateClient.Dispose();
            }

            base.Dispose(disposing);
        }

        private async Task RunUpdateWorkflowAsync()
        {
            _state = UpdaterState.Running;
            HideResumeOption();
            cancelButton.Text = L.T("Cancel");
            cancelButton.Enabled = true;
            var token = _cts.Token;

            try
            {
                AppendLog(L.T("Starting update"));

                _downloadedPackagePath = await DownloadPackageAsync(token).ConfigureAwait(true);
                string payloadRoot = await ExtractPackageAsync(token).ConfigureAwait(true);
                await EnsureMainProcessExitedAsync(token).ConfigureAwait(true);
                await ApplyUpdateAsync(payloadRoot, token).ConfigureAwait(true);
                await VerifyVersionAsync(token).ConfigureAwait(true);
                await RelaunchMainAsync().ConfigureAwait(true);

                CompleteSuccessfully();
            }
            catch (OperationCanceledException)
            {
                AppendLog(L.T("Update canceled"));
                ShowCancelledState();
            }
            catch (Exception ex)
            {
                AppendLog(L.F($"Update failed. {ex.Message}"));
                ShowFailedState(ex.Message);
            }
            finally
            {
                CleanupWorkingDirectories();
            }
        }

        private async Task<string> DownloadPackageAsync(CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(_plan.AssetDownloadUrl))
            {
                throw new InvalidOperationException(L.T("The update plan is missing the download address."));
            }

            UpdateStage(L.T("Connecting to the update server…"));
            AppendLog(L.T("Preparing to download the latest version"));

            string fileName = string.IsNullOrWhiteSpace(_plan.AssetName) ? "YTPlayer-update.zip" : _plan.AssetName;
            string destinationPath = Path.Combine(_packageDirectory, fileName);

            var progress = new DownloadProgressReporter(new Progress<UpdateDownloadProgress>(ReportDownloadProgress));
            await _updateClient.DownloadAssetAsync(_plan.AssetDownloadUrl, destinationPath, progress, token).ConfigureAwait(true);

            AppendLog(L.T("Download complete"));
            UpdateProgress(DownloadEnd);
            return destinationPath;
        }

        private async Task<string> ExtractPackageAsync(CancellationToken token)
        {
            UpdateStage(L.T("Extracting update package…"));
            AppendLog(L.T("Extracting files"));
            UpdateProgress(DownloadEnd + 2);

            if (Directory.Exists(_extractionDirectory))
            {
                Directory.Delete(_extractionDirectory, true);
            }
            Directory.CreateDirectory(_extractionDirectory);

            if (string.IsNullOrEmpty(_downloadedPackagePath) || !File.Exists(_downloadedPackagePath))
            {
                throw new FileNotFoundException(L.T("Downloaded update package not found"), _downloadedPackagePath);
            }

            await Task.Run(() => ZipFile.ExtractToDirectory(_downloadedPackagePath, _extractionDirectory), token).ConfigureAwait(true);
            UpdateProgress(ExtractEnd);

            string payloadRoot = ResolvePayloadRoot(_extractionDirectory);
            AppendLog(L.F($"Extraction complete. Files: {Directory.GetFiles(payloadRoot, "*", SearchOption.AllDirectories).Length}"));
            return payloadRoot;
        }

        private async Task EnsureMainProcessExitedAsync(CancellationToken token)
        {
            if (_options.MainProcessId <= 0)
            {
                UpdateStage(L.T("Waiting for YTPlayer to close…"));
                UpdateProgress(WaitEnd);
                return;
            }

            try
            {
                var process = Process.GetProcessById(_options.MainProcessId);
                if (!process.HasExited)
                {
                    UpdateStage(L.T("Requesting YTPlayer to close…"));
                    AppendLog(L.T("Requesting application exit"));
                    process.CloseMainWindow();
                    process.Refresh();

                    var waitTask = Task.Run(() => process.WaitForExit(30000), token);
                    bool completed = await waitTask.ConfigureAwait(true);

                    if (!completed || !process.HasExited)
                    {
                        AppendLog(L.T("YTPlayer did not exit in time. Trying to force it to close."));
                        process.Kill();
                        process.WaitForExit();
                    }
                }
            }
            catch (ArgumentException)
            {
                AppendLog(L.T("YTPlayer has closed"));
            }

            UpdateProgress(WaitEnd);
        }

        private async Task ApplyUpdateAsync(string sourceRoot, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(sourceRoot) || !Directory.Exists(sourceRoot))
            {
                throw new InvalidOperationException(L.T("Extraction folder not found"));
            }

            if (string.IsNullOrWhiteSpace(_options.TargetDirectory) || !Directory.Exists(_options.TargetDirectory))
            {
                throw new DirectoryNotFoundException(L.T("Installation folder not found"));
            }

            UpdateStage(L.T("Installing new version…"));
            AppendLog(L.T("Copying files"));

            // A package assembled from a previously used installation must never
            // change this installation's storage mode, settings or account.
            var files = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
                .Where(file => !ProfilePaths.IsProfileFile(file)).ToArray();
            int total = Math.Max(files.Length, 1);

            for (int i = 0; i < files.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                string sourceFile = files[i];
                string relativePath = sourceFile.Substring(sourceRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string destinationFile = Path.Combine(_options.TargetDirectory, relativePath);

                Directory.CreateDirectory(Path.GetDirectoryName(destinationFile)!);
                if (File.Exists(destinationFile))
                {
                    File.SetAttributes(destinationFile, FileAttributes.Normal);
                }

                File.Copy(sourceFile, destinationFile, true);

                int value = ApplyStartProgress(i + 1, total);
                UpdateProgress(value);
            }

            AppendLog(L.T("File copy complete"));
            UpdateProgress(ApplyEnd);

            await Task.CompletedTask.ConfigureAwait(true);
        }

        private async Task VerifyVersionAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            UpdateStage(L.T("Verifying version…"));

            string? expectedRaw = GetExpectedVersionString();
            if (string.IsNullOrWhiteSpace(expectedRaw))
            {
                AppendLog(L.T("No target version in update plan. Skipping verification."));
                UpdateProgress(VerifyEnd);
                return;
            }

            string expected = NormalizeVersionString(expectedRaw);
            string? actual = await GetInstalledVersionAsync(token).ConfigureAwait(true);

            if (string.IsNullOrWhiteSpace(actual))
            {
                AppendLog(L.T("Cannot determine installed version. Skipping verification."));
                UpdateProgress(VerifyEnd);
                return;
            }

            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(L.F($"Version check failed. Expected {expected}, found {actual}."));
            }

            AppendLog(L.T("Version verified"));
            UpdateProgress(VerifyEnd);
        }

        private async Task RelaunchMainAsync()
        {
            await RelaunchMainIfNeededAsync("update").ConfigureAwait(true);
            UpdateProgress(RelaunchEnd);
        }

        private async Task RelaunchMainIfNeededAsync(string reason = "update")
        {
            if (_mainRestarted)
            {
                return;
            }

            try
            {
                string? launchTarget = null;
                string launcherCandidate = Path.Combine(_options.TargetDirectory, "YTPlayer.exe");
                if (File.Exists(launcherCandidate))
                {
                    launchTarget = launcherCandidate;
                }
                else if (!string.IsNullOrWhiteSpace(_options.MainExecutablePath) && File.Exists(_options.MainExecutablePath))
                {
                    launchTarget = _options.MainExecutablePath;
                }

                if (string.IsNullOrWhiteSpace(launchTarget))
                {
                    return;
                }

                bool launchingLauncher = string.Equals(launchTarget, launcherCandidate, StringComparison.OrdinalIgnoreCase);
                var startInfo = new ProcessStartInfo
                {
                    FileName = launchTarget,
                    WorkingDirectory = _options.TargetDirectory,
                    UseShellExecute = false,
                    Arguments = BuildArgumentString(launchingLauncher ? Array.Empty<string>() : _options.MainArguments)
                };
                startInfo.EnvironmentVariables["YTPLAYER_ROOT"] = _options.TargetDirectory;
                startInfo.EnvironmentVariables["YTPLAYER_TARGET"] = _options.TargetDirectory;
                if (launchingLauncher)
                {
                    startInfo.EnvironmentVariables["YTPLAYER_LAUNCH_ARGS"] = BuildArgumentString(_options.MainArguments);
                }

                ForegroundWindowHelper.MarkForegroundRequest(startInfo);
                Process? launched = Process.Start(startInfo);
                if (launched == null)
                {
                    throw new InvalidOperationException(L.T("YTPlayer returned no process on startup."));
                }

                if (launchingLauncher)
                {
                    ForegroundWindowHelper.TryGrantForegroundPermission(launched, AppendLog);
                    AppendLog(L.T("Foreground activation granted. The launcher will activate the YTPlayer window."));
                }
                else
                {
                    bool activated = ForegroundWindowHelper.TryBringProcessToForeground(
                        launched,
                        AppendLog,
                        timeoutMs: 6000);
                    AppendLog(activated ? L.T("YTPlayer window activated.") : L.T("Could not bring YTPlayer to the foreground. Finishing the update."));
                }

                _mainRestarted = true;
                if (reason == "legacy")
                {
                    AppendLog(L.T("Started the previous version of YTPlayer"));
                }
                else
                {
                    AppendLog(L.T("Started the new version of YTPlayer"));
                }
            }
            catch (Exception ex)
            {
                AppendLog(L.F($"Could not restart YTPlayer. {ex.Message}"));
            }

            await Task.CompletedTask.ConfigureAwait(true);
        }

        private void CompleteSuccessfully()
        {
            _state = UpdaterState.Completed;
            UpdateStage(L.T("Update complete. Closing…"));
            AppendLog(L.T("Update complete"));
            cancelButton.Text = L.T("Close");
            cancelButton.Enabled = true;
            HideResumeOption();

            Task.Run(async () =>
            {
                await Task.Delay(1200);
                SafeClose();
            });
        }

        private void ShowFailedState(string message)
        {
            _state = UpdaterState.Failed;
            UpdateStage(L.F($"Update failed. {message}"));
            cancelButton.Text = L.T("Close");
            cancelButton.Enabled = true;
            EnableResumeOption();
        }

        private void ShowCancelledState()
        {
            _state = UpdaterState.Cancelled;
            UpdateStage(L.T("Update canceled"));
            cancelButton.Text = L.T("Close");
            cancelButton.Enabled = true;
            EnableResumeOption();
        }

        private void ReportDownloadProgress(UpdateDownloadProgress progress)
        {
            if (progress == null)
            {
                return;
            }

            if (progress.Percentage.HasValue)
            {
                int range = DownloadEnd - DownloadStart;
                double percentValue = Math.Max(0, Math.Min(100, progress.Percentage.Value));
                int value = DownloadStart + (int)(range * (percentValue / 100d));
                UpdateProgress(value);
                UpdateStage(L.F($"Downloading update package ({progress.ToHumanReadable()})"));
            }
            else
            {
                UpdateStage(L.T("Downloading update package…"));
            }
        }

        // DownloadAssetAsync reports once per buffer. Bound UI work before Progress<T>
        // posts to the UI thread, especially now that long status text can reflow the layout.
        private sealed class DownloadProgressReporter : IProgress<UpdateDownloadProgress>
        {
            private readonly IProgress<UpdateDownloadProgress> _target;
            private long _lastReport;

            public DownloadProgressReporter(IProgress<UpdateDownloadProgress> target)
            {
                _target = target;
            }

            public void Report(UpdateDownloadProgress value)
            {
                long now = Stopwatch.GetTimestamp();
                bool complete = value.TotalBytes.HasValue && value.BytesReceived >= value.TotalBytes.Value;
                if (_lastReport == 0 || complete || now - _lastReport >= Stopwatch.Frequency / 10)
                {
                    _lastReport = now;
                    _target.Report(value);
                }
            }
        }

        private void UpdateStage(string message)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(UpdateStage), message);
                return;
            }

            statusLabel.Text = message;
        }

        private void UpdateProgress(int value)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<int>(UpdateProgress), value);
                return;
            }

            value = Math.Max(0, Math.Min(100, value));
            progressBar.Style = ProgressBarStyle.Continuous;
            progressBar.Value = value;
        }

        private void AppendLog(string message)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(AppendLog), message);
                return;
            }

            string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
            logListBox.Items.Add(line);
            logListBox.TopIndex = logListBox.Items.Count - 1;
            UpdateLogPlaceholder();
        }

        private void UpdateLogPlaceholder()
        {
            if (logPlaceholderLabel == null || logListBox == null)
            {
                return;
            }

            logPlaceholderLabel.Visible = logListBox.Items.Count == 0;
        }

        private void EnableResumeOption()
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(EnableResumeOption));
                return;
            }

            resumeButton.Visible = true;
            resumeButton.Enabled = true;
        }

        private void HideResumeOption()
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(HideResumeOption));
                return;
            }

            resumeButton.Visible = false;
            resumeButton.Enabled = true;
        }

        private void cancelButton_Click(object sender, EventArgs e)
        {
            if (_state == UpdaterState.Running && !_cts.IsCancellationRequested)
            {
                cancelButton.Enabled = false;
                _cts.Cancel();
                return;
            }

            Close();
        }

        private async void resumeButton_Click(object sender, EventArgs e)
        {
            if (_mainRestarted)
            {
                SafeClose();
                return;
            }

            resumeButton.Enabled = false;
            AppendLog(L.T("Restarting YTPlayer…"));
            await RelaunchMainIfNeededAsync("legacy").ConfigureAwait(true);

            if (_mainRestarted)
            {
                AppendLog(L.T("YTPlayer has restarted. You can close this window."));
                SafeClose();
            }
            else
            {
                AppendLog(L.T("Could not restart. Check the log and try again."));
                resumeButton.Enabled = true;
            }
        }

        private void SafeClose()
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(SafeClose));
                return;
            }

            Close();
        }

        private void CleanupWorkingDirectories()
        {
            TryDeleteDirectory(_packageDirectory);
            TryDeleteDirectory(_extractionDirectory);
        }

        private static string ResolvePayloadRoot(string extractionDirectory)
        {
            var directories = Directory.GetDirectories(extractionDirectory, "*", SearchOption.TopDirectoryOnly);
            var files = Directory.GetFiles(extractionDirectory, "*", SearchOption.TopDirectoryOnly);

            if (directories.Length == 1 && files.Length == 0)
            {
                return directories[0];
            }

            return extractionDirectory;
        }

        private static void TryDeleteDirectory(string directory)
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
            }
            catch
            {
                // 忽略清理错误
            }
        }

        private static string NormalizeVersionString(string? value)
        {
            string normalized = value ?? string.Empty;
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return string.Empty;
            }

            return normalized.Trim().TrimStart('v', 'V');
        }

        private string? GetExpectedVersionString()
        {
            if (!string.IsNullOrWhiteSpace(_plan.DisplayVersion))
            {
                return _plan.DisplayVersion;
            }

            if (!string.IsNullOrWhiteSpace(_plan.TargetVersion))
            {
                return _plan.TargetVersion;
            }

            if (!string.IsNullOrWhiteSpace(_plan.TargetTag))
            {
                return _plan.TargetTag;
            }

            return null;
        }

        private async Task<string?> GetInstalledVersionAsync(CancellationToken token)
        {
            string launcherExe = Path.Combine(_options.TargetDirectory, "YTPlayer.exe");
            if (File.Exists(launcherExe))
            {
                AppendLog(L.T("Verifying launcher metadata"));
                string? launcherVersion = await ReadVersionFromFileAsync(launcherExe, token).ConfigureAwait(true);
                if (!string.IsNullOrWhiteSpace(launcherVersion))
                {
                    return launcherVersion;
                }
            }

            AppendLog(L.T("Reading application metadata"));

            if (string.IsNullOrWhiteSpace(_options.MainExecutablePath))
            {
                AppendLog(L.T("Unknown application path. Cannot verify the version."));
                return null;
            }

            string exePath = _options.MainExecutablePath;
            if (!File.Exists(exePath))
            {
                AppendLog(L.T("Application file missing. Cannot verify the version."));
                return null;
            }

            return await Task.Run(() =>
            {
                try
                {
                    string versionTarget = exePath;
                    if (_options.MainIsLauncher)
                    {
                        string appDll = Path.Combine(_options.TargetDirectory, "libs", "YTPlayer.App.dll");
                        if (File.Exists(appDll))
                        {
                            versionTarget = appDll;
                        }
                    }

                    var info = FileVersionInfo.GetVersionInfo(versionTarget);
                    string? candidate = info.ProductVersion;
                    if (string.IsNullOrWhiteSpace(candidate))
                    {
                        candidate = info.FileVersion;
                    }

                    return NormalizeVersionString(candidate);
                }
                catch (Exception ex)
                {
                    AppendLog(L.F($"Could not read the application version. {ex.Message}"));
                    return null;
                }
            }, token).ConfigureAwait(true);
        }

        private async Task<string?> ReadVersionFromFileAsync(string filePath, CancellationToken token)
        {
            return await Task.Run(() =>
            {
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(filePath);
                    string? candidate = info.ProductVersion;
                    if (string.IsNullOrWhiteSpace(candidate))
                    {
                        candidate = info.FileVersion;
                    }

                    return NormalizeVersionString(candidate);
                }
                catch (Exception ex)
                {
                    AppendLog(L.F($"Could not read version information. {ex.Message}"));
                    return null;
                }
            }, token).ConfigureAwait(true);
        }

        private static string BuildArgumentString(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return string.Empty;
            }

            return string.Join(" ", args.Select(QuoteArgument));
        }

        private static string QuoteArgument(string arg)
        {
            if (string.IsNullOrEmpty(arg))
            {
                return "\"\"";
            }

            if (arg.IndexOfAny(new[] { ' ', '"' }) < 0)
            {
                return arg;
            }

            return $"\"{arg.Replace("\"", "\\\"")}\"";
        }

        private static int ApplyStartProgress(int currentIndex, int total)
        {
            double fraction = (double)currentIndex / total;
            fraction = Math.Max(0, Math.Min(1, fraction));
            return ExtractEnd + (int)((ApplyEnd - ExtractEnd) * fraction);
        }

        private string GetFormattedVersion()
        {
            string label = _plan.DisplayVersion;
            if (string.IsNullOrWhiteSpace(label))
            {
                label = _plan.TargetTag;
            }

            if (string.IsNullOrWhiteSpace(label))
            {
                return L.T("Latest version");
            }

            return label.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? label : $"v{label}";
        }

        private enum UpdaterState
        {
            Initializing,
            Running,
            Completed,
            Failed,
            Cancelled
        }
    }
}
