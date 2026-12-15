using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using YTPlayer.Core.Lyrics;
using YTPlayer.Models;
using YTPlayer.Utils;

namespace YTPlayer
{
    public partial class MainForm
    {
        private LyricOutputMode CurrentLyricMode => _config?.LyricOutputMode ?? LyricOutputMode.InApp;
        private readonly ToolStripMenuItem _lyricOutputMenu = new() { Name = "lyricOutputMenu" };
        private readonly ToolStripMenuItem _desktopLyricsMenu = new() { Name = "desktopLyricsMenuItem", AccessibleRole = AccessibleRole.RadioButton };
        private readonly ToolStripMenuItem _inAppLyricsMenu = new() { Name = "inAppLyricsMenuItem", AccessibleRole = AccessibleRole.RadioButton };
        private readonly ToolStripMenuItem _lyricsOffMenu = new() { Name = "lyricsOffMenuItem", AccessibleRole = AccessibleRole.RadioButton };
        private readonly ToolStripMenuItem _desktopLyricsSettings = new ToolStripMenuItem() { Name = "desktopLyricsSettings" };
        private readonly ToolStripMenuItem _desktopLyricsPin = new ToolStripMenuItem() { Name = "desktopLyricsPin" };
        private readonly ToolStripMenuItem _desktopLyricsOriginal = new ToolStripMenuItem() { Name = "desktopLyricsOriginal" };
        private readonly ToolStripMenuItem _desktopLyricsTranslation = new ToolStripMenuItem() { Name = "desktopLyricsTranslation" };
        private readonly ToolStripMenuItem _desktopLyricsReset = new ToolStripMenuItem { Name = "desktopLyricsResetPosition" };
        private DesktopLyricsForm? _desktopLyrics;
        private EnhancedLyricLine? _displayedLyric;

        private void InitializeLyricOutputMenu()
        {
            _lyricOutputMenu.DropDownItems.AddRange(new ToolStripItem[]
            {
                _desktopLyricsMenu, _inAppLyricsMenu, _lyricsOffMenu, new ToolStripSeparator(), _desktopLyricsSettings
            });
            EnsureSortMenuCheckMargin(_lyricOutputMenu);
            _desktopLyricsMenu.Click += (_, _) => SetLyricOutputMode(LyricOutputMode.Desktop);
            _inAppLyricsMenu.Click += (_, _) => SetLyricOutputMode(LyricOutputMode.InApp);
            _lyricsOffMenu.Click += (_, _) => SetLyricOutputMode(LyricOutputMode.Off);
            _desktopLyricsPin.Click += (_, _) => RunDesktopLyricCommand(DesktopLyricCommand.Pin);
            _desktopLyricsOriginal.Click += (_, _) => RunDesktopLyricCommand(DesktopLyricCommand.Original);
            _desktopLyricsTranslation.Click += (_, _) => RunDesktopLyricCommand(DesktopLyricCommand.Translation);
            _desktopLyricsReset.Click += (_, _) =>
            {
                _desktopLyrics?.Place(null, null);
                SaveDesktopPlacement(null, null);
                AnnounceStatusBarMessage(L.T("Desktop lyrics window position and width reset"));
            };
            _desktopLyricsSettings.DropDownItems.AddRange(new ToolStripItem[]
            {
                _desktopLyricsPin, _desktopLyricsOriginal, _desktopLyricsTranslation, new ToolStripSeparator(), _desktopLyricsReset
            });
            EnsureSortMenuCheckMargin(_desktopLyricsSettings);
            RefreshDesktopLyricCommands();
        }

        private void RestoreLyricOutput()
        {
            RefreshDesktopLyricCommands();
            RefreshInAppLyrics();
            // Don't activate an overlay before the owning player has started.
            if (CurrentLyricMode == LyricOutputMode.Desktop && !Visible)
                Shown += (_, _) => ApplyLyricOutputMode();
            else
                ApplyLyricOutputMode();
        }

        private void CycleLyricOutputMode() => SetLyricOutputMode(CurrentLyricMode switch
        {
            LyricOutputMode.Desktop => LyricOutputMode.InApp,
            LyricOutputMode.InApp => LyricOutputMode.Off,
            _ => LyricOutputMode.Desktop
        });

        private void SetLyricOutputMode(LyricOutputMode mode)
        {
            if (IsDisposed || _isFormClosing || mode == CurrentLyricMode) return;
            var config = EnsureConfigInitialized();
            CancelPendingLyricSpeech();
            config.LyricOutputMode = mode;
            ApplyLyricOutputMode();
            SaveConfig();
            // The status is read on its own, without the parent menu's title.
            AnnounceStatusBarMessage(mode switch
            {
                LyricOutputMode.Desktop => L.T("Desktop lyrics (read anywhere)", "lyric mode announcement"),
                LyricOutputMode.InApp => L.T("In-app lyrics (read only in YTPlayer)", "lyric mode announcement"),
                _ => L.T("Lyrics off", "lyric mode announcement")
            });
        }

        private void ApplyLyricOutputMode()
        {
            if (_isFormClosing || IsDisposed) return;
            bool desktop = CurrentLyricMode == LyricOutputMode.Desktop;
            if (!desktop && _desktopLyrics != null)
            {
                var old = _desktopLyrics;
                _desktopLyrics = null;
                old.Dispose();
            }
            RefreshInAppLyrics();
            LayoutPlayerControls();
            if (desktop && _desktopLyrics == null)
            {
                var config = EnsureConfigInitialized();
                var panel = new DesktopLyricsForm { Pinned = config.DesktopLyricsTopMost };
                _desktopLyrics = panel;
                panel.Command += RunDesktopLyricCommand;
                panel.PlacementChanged += (point, width) => SaveDesktopPlacement(point, width);
                Point? location = config.DesktopLyricsBoundsX is int x && config.DesktopLyricsBoundsY is int y
                    ? new Point(x, y) : null;
                panel.Place(location, config.DesktopLyricsBoundsWidth);
                RefreshDesktopLyrics();
                panel.Show();
            }
            RefreshDesktopLyricCommands();
        }

        private void SaveDesktopPlacement(Point? position, int? width)
        {
            var config = EnsureConfigInitialized();
            config.DesktopLyricsBoundsX = position?.X;
            config.DesktopLyricsBoundsY = position?.Y;
            config.DesktopLyricsBoundsWidth = width;
            SaveConfig();
        }

        private bool HasDesktopLanguage(string key) => _currentLyricsContext?.HasLyrics == true &&
            _currentLyricsContext.LanguageProfile.TryGetTrack(key, out var track) && !string.IsNullOrWhiteSpace(track?.Content);

        private bool DesktopLanguageSelected(string key) =>
            _currentLyricsContext?.SelectedLanguageKeys.Contains(key, StringComparer.OrdinalIgnoreCase) == true;

        private void RefreshDesktopLyricCommands()
        {
            bool enabled = CurrentLyricMode == LyricOutputMode.Desktop;
            SetMenuItemCheckedState(_desktopLyricsMenu, enabled);
            SetMenuItemCheckedState(_inAppLyricsMenu, CurrentLyricMode == LyricOutputMode.InApp);
            SetMenuItemCheckedState(_lyricsOffMenu, CurrentLyricMode == LyricOutputMode.Off);
            SetMenuItemCheckedState(_desktopLyricsPin, _config?.DesktopLyricsTopMost ?? true);
            _desktopLyricsOriginal.Enabled = enabled && HasDesktopLanguage("orig");
            _desktopLyricsTranslation.Enabled = enabled && HasDesktopLanguage("trans");
            SetMenuItemCheckedState(_desktopLyricsOriginal, _desktopLyricsOriginal.Enabled && DesktopLanguageSelected("orig"));
            SetMenuItemCheckedState(_desktopLyricsTranslation, _desktopLyricsTranslation.Enabled && DesktopLanguageSelected("trans"));
        }

        private async void RunDesktopLyricCommand(DesktopLyricCommand command)
        {
            if (_isFormClosing || IsDisposed) return;
            if (command == DesktopLyricCommand.Close) { SetLyricOutputMode(LyricOutputMode.Off); return; }
            if (command == DesktopLyricCommand.Pin)
            {
                var config = EnsureConfigInitialized();
                config.DesktopLyricsTopMost = !config.DesktopLyricsTopMost;
                if (_desktopLyrics != null)
                {
                    _desktopLyrics.Pinned = config.DesktopLyricsTopMost;
                    config.DesktopLyricsTopMost = _desktopLyrics.Pinned;
                }
                RefreshDesktopLyricCommands();
                SaveConfig();
                AnnounceStatusBarMessage(config.DesktopLyricsTopMost ? L.T("Desktop lyrics pinned") : L.T("Desktop lyrics unpinned"));
                return;
            }
            var context = _currentLyricsContext;
            if (_desktopLyrics == null || context == null || context.SongId != _audioEngine?.CurrentSong?.Id) return;
            string key = command == DesktopLyricCommand.Original ? "orig" : "trans";
            if (!HasDesktopLanguage(key)) return;
            var selection = context.SelectedLanguageKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!selection.Add(key)) selection.Remove(key);
            if (selection.Count == 0)
            {
                AnnounceStatusBarMessage(L.T("Keep at least one set of lyrics selected."));
                return;
            }
            try
            {
                // Share the per-song preference with the context menu, speech and LRC export.
                var keys = context.LanguageProfile.Tracks.Select(track => track.Key).Where(selection.Contains).ToList();
                await ApplyLyricLanguageSelectionAsync(context.SongId, keys);
                if (!IsDisposed && lyricsLanguageMenuItem?.Tag is SongInfo selected && selected.Id == context.SongId)
                    RefreshLyricsLanguageMenuChecks(context.SongId);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[DesktopLyrics] " + ex.Message);
                if (!IsDisposed) AnnounceStatusBarMessage(L.T("Could not change the lyric language."));
            }
        }

        private void RefreshDesktopLyrics(double? position = null)
        {
            if (_desktopLyrics == null) return;
            var song = _audioEngine?.CurrentSong;
            string title = song == null ? L.T("YTPlayer") : string.IsNullOrWhiteSpace(song.Artist) ? song.Name : $"{song.Name}  ·  {song.Artist}";
            var lines = LyricLanguagePipeline.GetOrderedLineTexts(_displayedLyric, _currentLyricsContext?.SelectedLanguageKeys);
            string primary = lines.Count > 0 ? lines[0] : song == null ? L.T("Nothing playing") :
                _currentLyricsContext?.HasLyrics == true ? L.T("Intro") : L.T("No lyrics available");
            _desktopLyrics.SetFrame(title, primary, string.Join("  ·  ", lines.Skip(1)),
                HasDesktopLanguage("orig"), HasDesktopLanguage("trans"),
                DesktopLanguageSelected("orig"), DesktopLanguageSelected("trans"));
            _desktopLyrics.SetProgress(position ?? _lyricSeekTarget ?? _keyboardScrubTarget ?? GetCachedPosition(), GetCachedDuration());
        }

        private bool NotifyLyric(string text)
        {
            Control? source = (Control?)_desktopLyrics ?? _accessibilityAnnouncementLabel;
            return source != null && AccessibilityAnnouncement.TryNotify(source, text, AutomationNotificationProcessing.All);
        }
    }
}
