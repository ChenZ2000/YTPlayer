using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Forms;
using YTPlayer.Core;

namespace YTPlayer
{
    public partial class MainForm
    {
        private static string InstallToCurrentUserMenuText => L.T("Install for the current Windows user");
        private static string PackagePortableMenuText => L.T("Switch to portable mode");

        private ToolStripMenuItem? _userInstallationMenuItem;
        private bool _storageMigrationInProgress;

        private void InitializeUserInstallationFeature()
        {
            AddUserInstallationMenuEntry();
            UpdateUserInstallationMenuEntry();
        }

        private void AddUserInstallationMenuEntry()
        {
            if (fileMenuItem == null || _userInstallationMenuItem != null)
            {
                return;
            }

            _userInstallationMenuItem = new ToolStripMenuItem
            {
                Name = "userInstallationMenuItem"
            };
            _userInstallationMenuItem.Click += UserInstallationMenuItem_Click;

            int insertIndex = fileMenuItem.DropDownItems.IndexOf(refreshMenuItem);
            if (insertIndex < 0)
            {
                insertIndex = fileMenuItem.DropDownItems.IndexOf(downloadManagerMenuItem);
                if (insertIndex >= 0)
                {
                    insertIndex++;
                }
            }

            if (insertIndex < 0)
            {
                insertIndex = fileMenuItem.DropDownItems.Count;
            }

            fileMenuItem.DropDownItems.Insert(insertIndex, _userInstallationMenuItem);
        }

        private void UpdateUserInstallationMenuEntry()
        {
            if (_userInstallationMenuItem == null)
            {
                return;
            }

            UpdateUserInstallationMenuText(ApplicationStorage.CurrentMode);
            _userInstallationMenuItem.Enabled = !_storageMigrationInProgress;
        }

        private void UpdateUserInstallationMenuText(ApplicationStorageMode mode)
        {
            if (_userInstallationMenuItem == null)
            {
                return;
            }

            string text = mode == ApplicationStorageMode.CurrentUser
                ? PackagePortableMenuText
                : InstallToCurrentUserMenuText;

            if (!string.Equals(_userInstallationMenuItem.Text, text, StringComparison.Ordinal))
            {
                _userInstallationMenuItem.Text = text;
            }
        }

        private async void UserInstallationMenuItem_Click(object? sender, EventArgs e)
        {
            if (_storageMigrationInProgress)
            {
                return;
            }

            bool installToCurrentUser = !ApplicationStorage.IsCurrentUserInstalled;
            string title = installToCurrentUser ? InstallToCurrentUserMenuText : PackagePortableMenuText;
            string prompt;
            try
            {
                prompt = installToCurrentUser
                    ? L.F($"Move your account and settings to {ApplicationStorage.CurrentUserDataDirectory}?")
                    : L.T("This moves your account and settings back to the launcher folder. Continue?");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            DialogResult confirm = MessageBox.ShowContinueCancel(
                this,
                prompt,
                title,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1);

            if (confirm != DialogResult.OK)
            {
                return;
            }

            ApplicationStorageMode targetMode = installToCurrentUser
                ? ApplicationStorageMode.CurrentUser
                : ApplicationStorageMode.Portable;

            await RunStorageMigrationAsync(targetMode).ConfigureAwait(true);
        }

        private async Task RunStorageMigrationAsync(ApplicationStorageMode targetMode)
        {
            bool installing = targetMode == ApplicationStorageMode.CurrentUser;
            string inProgressText = installing ? L.T("Installing…") : L.T("Preparing portable version…");
            string successText = installing ? L.T("Installation complete") : L.T("Portable version ready");
            string failureTitle = installing ? L.T("Installation failed") : L.T("Could not prepare the portable version");
            StorageMigrationActivitySnapshot? snapshot = null;
            string currentStep = L.T("Preparing");

            _storageMigrationInProgress = true;
            UpdateUserInstallationMenuEntry();
            AnnounceStatusBarMessage(inProgressText);

            try
            {
                currentStep = L.T("Pausing app activity");
                snapshot = PauseActivityForStorageMigration();
                currentStep = L.T("Refreshing current settings");
                FlushStorageFilesBeforeMigration();

                currentStep = L.T("Moving data");
                await Task.Run(() =>
                {
                    ApplicationStorageMigrator.MigrateTo(
                        targetMode,
                        stage => OnStorageMigrationProgress(targetMode, stage));
                }).ConfigureAwait(true);

                _configManager = ConfigManager.Instance;
                _config = _configManager.Load();
                UpdateUserInstallationMenuText(ApplicationStorage.CurrentMode);

                ResumeActivityAfterStorageMigration(snapshot);
                snapshot = null;
                AnnounceStatusBarMessage(successText);
                MessageBox.Show(this, successText, successText, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (ApplicationStorageMigrationException ex)
            {
                Debug.WriteLine("[StorageMigration] " + ex.Message);
                UpdateUserInstallationMenuText(ApplicationStorage.CurrentMode);
                ResumeActivityAfterStorageMigration(snapshot);
                snapshot = null;
                AnnounceStatusBarMessage(failureTitle);
                MessageBox.Show(
                    this,
                    BuildStorageMigrationErrorMessage(failureTitle, ex),
                    failureTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StorageMigration] 未预期异常: " + ex);
                UpdateUserInstallationMenuText(ApplicationStorage.CurrentMode);
                ResumeActivityAfterStorageMigration(snapshot);
                snapshot = null;
                AnnounceStatusBarMessage(failureTitle);
                MessageBox.Show(
                    this,
                    L.F($"{failureTitle}.\r\nFailed step: {currentStep}\r\nError: {ex.Message}"),
                    failureTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                ResumeActivityAfterStorageMigration(snapshot);
                _storageMigrationInProgress = false;
                UpdateUserInstallationMenuEntry();
            }
        }

        private void OnStorageMigrationProgress(ApplicationStorageMode targetMode, ApplicationStorageMigrationStage stage)
        {
            if (stage != ApplicationStorageMigrationStage.ReferencesUpdated || IsDisposed)
            {
                return;
            }

            try
            {
                BeginInvoke(new Action(() => UpdateUserInstallationMenuText(targetMode)));
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void FlushStorageFilesBeforeMigration()
        {
            try
            {
                PersistWindowLayoutConfig();
                PersistPlaybackState();

                if (_configManager != null && _config != null)
                {
                    _configManager.Save(_config);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StorageMigration] 刷新配置文件失败: " + ex.Message);
                throw new InvalidOperationException(L.F($"Could not refresh the current settings. {ex.Message}"), ex);
            }
        }

        private StorageMigrationActivitySnapshot PauseActivityForStorageMigration()
        {
            var snapshot = new StorageMigrationActivitySnapshot
            {
                UpdateTimerWasEnabled = _updateTimer?.Enabled == true,
                ScrubKeyTimerWasEnabled = _scrubKeyTimer?.Enabled == true,
                WindowLayoutPersistTimerWasEnabled = _windowLayoutPersistTimer?.Enabled == true,
                PlaylistOrderAutoSaveTimerWasEnabled = _playlistOrderAutoSaveTimer?.Enabled == true,
                SongOrderAutoSaveTimerWasEnabled = _songOrderAutoSaveTimer?.Enabled == true
            };

            _updateTimer?.Stop();
            _scrubKeyTimer?.Stop();
            _windowLayoutPersistTimer?.Stop();
            _playlistOrderAutoSaveTimer?.Stop();
            _songOrderAutoSaveTimer?.Stop();

            return snapshot;
        }

        private void ResumeActivityAfterStorageMigration(StorageMigrationActivitySnapshot? snapshot)
        {
            if (snapshot == null || IsDisposed)
            {
                return;
            }

            try
            {
                if (snapshot.UpdateTimerWasEnabled)
                {
                    _updateTimer?.Start();
                }

                if (snapshot.ScrubKeyTimerWasEnabled)
                {
                    _scrubKeyTimer?.Start();
                }

                if (snapshot.WindowLayoutPersistTimerWasEnabled)
                {
                    _windowLayoutPersistTimer?.Start();
                }

                if (snapshot.PlaylistOrderAutoSaveTimerWasEnabled)
                {
                    _playlistOrderAutoSaveTimer?.Start();
                }

                if (snapshot.SongOrderAutoSaveTimerWasEnabled)
                {
                    _songOrderAutoSaveTimer?.Start();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StorageMigration] 恢复活动失败: " + ex.Message);
            }
        }

        private static string BuildStorageMigrationErrorMessage(
            string failureTitle,
            ApplicationStorageMigrationException ex)
        {
            string detail = ex.InnerException?.Message ?? ex.Message;
            string message = L.F($"{failureTitle}.\r\nFailed step: {ex.StepName}\r\nError: {detail}");
            if (string.IsNullOrWhiteSpace(ex.RollbackError))
            {
                message += L.T("\r\nOriginal settings restored.");
            }
            else
            {
                message += L.F($"\r\nCould not restore original settings. {ex.RollbackError}");
            }

            return message;
        }

        private sealed class StorageMigrationActivitySnapshot
        {
            public bool UpdateTimerWasEnabled { get; set; }
            public bool ScrubKeyTimerWasEnabled { get; set; }
            public bool WindowLayoutPersistTimerWasEnabled { get; set; }
            public bool PlaylistOrderAutoSaveTimerWasEnabled { get; set; }
            public bool SongOrderAutoSaveTimerWasEnabled { get; set; }
        }
    }
}
