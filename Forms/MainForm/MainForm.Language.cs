using System;
using System.Windows.Forms;
using YTPlayer.Core.Playback;
using YTPlayer.Forms;
using YTPlayer.Models;

namespace YTPlayer
{
    public partial class MainForm
    {
        private readonly ToolStripMenuItem _languageMenu = new ToolStripMenuItem { Name = "languageMenuItem" };
        private ToolStripMenuItem _downloadNameMenuItem = null!;

        private void InitializeLanguageMenu()
        {
            if (_languageMenu.HasDropDownItems) return;
            EnsureSortMenuCheckMargin(_languageMenu);
            foreach (var pair in L.AvailableLanguages())
            {
                var item = new ToolStripMenuItem(pair.Value.Replace("&", "&&")) { Tag = pair.Key, Name = "language_" + pair.Key };
                SetMenuItemCheckedState(item, string.Equals(pair.Key, L.Language, StringComparison.OrdinalIgnoreCase));
                item.Click += (_, _) => SelectInterfaceLanguage(item);
                _languageMenu.DropDownItems.Add(item);
            }
        }

        private void SelectInterfaceLanguage(ToolStripMenuItem selected)
        {
            if (selected.Tag is not string language) return;
            var config = EnsureConfigInitialized();
            string previous = config.UiLanguage;
            try
            {
                config.UiLanguage = language;
                _configManager.Save(config);
            }
            catch (Exception ex)
            {
                config.UiLanguage = previous;
                AnnounceStatusBarMessage(L.F($"Could not save the language setting. {ex.Message}"));
                return;
            }

            if (language != L.Language) ChangeInterfaceLanguage(language);
            foreach (ToolStripMenuItem item in _languageMenu.DropDownItems)
                SetMenuItemCheckedState(item, item.Tag is string code && code == L.Language);
            AnnounceStatusBarMessage(L.F($"Language: {selected.Text}"));
        }

        private void ChangeInterfaceLanguage(string language)
        {
            SuspendLayout();
            menuStrip1.SuspendLayout();
            try
            {
                var loadingRow = !resultListView.VirtualMode && resultListView.Items.Count == 1 &&
                    resultListView.Items[0].Tag == null && IsListViewLoadingPlaceholderItem(resultListView.Items[0])
                    ? resultListView.Items[0] : null;
                L.Initialize(language);
                ApplyMainWindowLanguage();
                UpdateSearchTypeCombo(() => ((SearchTypeComboBox)searchTypeComboBox).RefreshLanguage());
                if (_listenRecognitionMenuItem != null) _listenRecognitionMenuItem.Text = L.T("Identify a song (&L)");
                if (_listenTogetherMenuItem != null) _listenTogetherMenuItem.Text = L.T("Listen &Together");
                if (_apiClient != null) UpdateLoginMenuItemText();
                UpdateUserInstallationMenuEntry();
                RefreshPlaybackMenuChecks();
                RefreshPersonalFmLanguage();
                RefreshPlaybackLanguage();
                RefreshResultLanguage(loadingRow);
                if (_downloadManagerForm?.IsDisposed == false) _downloadManagerForm.RefreshLanguage();
                _listenTogetherStatus = _listenTogetherSession?.StatusText ?? L.T("Not in a Listen Together room");
                if (_listenTogetherDialog?.IsDisposed == false)
                {
                    _listenTogetherDialog.RefreshLanguage();
                    RefreshListenTogetherDialog();
                }
            }
            finally
            {
                menuStrip1.ResumeLayout(true);
                ResumeLayout(true);
                LayoutPlayerControls();
            }
        }

        private void RefreshPlaybackLanguage()
        {
            var song = _audioEngine?.CurrentSong;
            var state = _audioEngine?.GetPlaybackState() ?? PlaybackState.Stopped;
            InvalidateCurrentPlayingMenuCaptionRequests();
            InvalidateViewSourceMenuCaptionRequests();
            CancelViewSourceMenuCaptionPrefetchRequest();
            _currentPlayingMenuCaptionCache.Clear();
            _viewSourceMenuCaptionCache.Clear();
            currentSongLabel.Text = song == null ? L.T("Nothing playing")
                : (song.IsTrial ? L.F($"{song.Name} (preview)") : song.Name) + " - " + song.Artist;
            playPauseButton.Text = BuildPlayPauseButtonText(state, song);
            ApplyPlayButtonDescription(song);
            currentPlayingMenuItem.Text = BuildCurrentPlayingMenuCaption(TryBuildCurrentPlayingPayloadFromSong(song));
            UpdateTrayPlayPauseMenuTextForState(state);
            UpdateTrayIconTooltip(song, state == PlaybackState.Paused);
            // Repaint the current frame only. A language switch is not a seek
            // and must not replay a lyric, including when both switches are on.
            RefreshInAppLyrics();
            _desktopLyrics?.RefreshLanguage();
            RefreshDesktopLyrics();
        }

        private void RefreshPersonalFmLanguage()
        {
            if (_personalFmModeMenuItem == null) return;
            foreach (var item in _personalFmModeItems.Values)
            {
                if (item.Tag is not PersonalFmMode mode) continue;
                item.Text = mode.Name.Replace("&", "&&");
                item.AccessibleName = mode.Name;
                if (mode.Group != null && item.OwnerItem != null) item.OwnerItem.Text = mode.Group;
            }
            UpdatePersonalFmModeMenu(_personalFmModeMenuItem.Available);
        }

        // The same caption assignments run on initial construction and each
        // language change. Never translate controls by matching rendered text.
        private void ApplyMainWindowLanguage()
        {
            hideMenuItem.Text = L.T("Hide");
            fileMenuItem.Text = L.T("&File and actions");
            homeMenuItem.Text = L.T("&Home");
            loginMenuItem.Text = L.T("Sign in");
            currentPlayingMenuItem.Text = L.T("Current track");
            refreshMenuItem.Text = L.T("Re&fresh (F5)");
            openDownloadDirMenuItem.Text = L.T("&Open download folder");
            changeDownloadDirMenuItem.Text = L.T("&Change download folder");
            downloadManagerMenuItem.Text = L.T("Transfer manager (&D)");
            exitMenuItem.Text = L.T("Exit");
            playControlMenuItem.Text = L.T("Playback and controls (&M)");
            playPauseMenuItem.Text = L.T("Play or pause\tSpace");
            playbackMenuItem.Text = L.T("Playback order");
            sequentialMenuItem.Text = L.T("Play in order");
            loopMenuItem.Text = L.T("Repeat all");
            loopOneMenuItem.Text = L.T("Repeat one");
            randomMenuItem.Text = L.T("Shuffle");
            qualityMenuItem.Text = L.T("Audio quality");
            outputDeviceMenuItem.Text = L.T("Output device…\tF9");
            standardQualityMenuItem.Text = L.T("Standard");
            highQualityMenuItem.Text = L.T("Very high");
            losslessQualityMenuItem.Text = L.T("Lossless");
            hiresQualityMenuItem.Text = L.T("Hi-Res");
            surroundHDQualityMenuItem.Text = L.T("HD surround");
            dolbyQualityMenuItem.Text = L.T("Immersive surround");
            masterQualityMenuItem.Text = L.T("Master quality");
            prevMenuItem.Text = L.T("Previous track");
            nextMenuItem.Text = L.T("Next track");
            jumpToPositionMenuItem.Text = L.T("&Jump to time…");
            _lyricOutputMenu.Text = L.T("Lyrics") + "\tF11";
            _inAppLyricsMenu.Text = LyricModeCaption(LyricOutputMode.InApp);
            _lyricsOffMenu.Text = LyricModeCaption(LyricOutputMode.Off);
            focusFollowPlaybackMenuItem.Text = L.T("Follow the current track");
            preventSleepDuringPlaybackMenuItem.Text = L.T("Keep the PC and screen awake during playback");
            hideSequenceMenuItem.Text = L.T("Row numbers");
            hideControlBarMenuItem.Text = L.T("Control bar");
            themeMenuItem.Text = L.T("Color scheme");
            themeGrassFreshMenuItem.Text = L.T("Fresh green");
            themeGrassSoftMenuItem.Text = L.T("Soft green");
            themeGrassWarmMenuItem.Text = L.T("Warm green");
            themeGrassMutedMenuItem.Text = L.T("Muted green");
            helpMenuItem.Text = L.T("&Help");
            checkUpdateMenuItem.Text = L.T("Check for &updates…");
            donateMenuItem.Text = L.T("&Donate…");
            shortcutsMenuItem.Text = L.T("&Keyboard shortcuts…");
            aboutMenuItem.Text = L.T("&About…");
            _downloadNameMenuItem.Text = L.T("Customize download file&names");
            _languageMenu.Text = L.T("Language");
            _desktopLyricsMenu.Text = LyricModeCaption(LyricOutputMode.Desktop);
            _desktopLyricsSettings.Text = L.T("Desktop lyrics settings");
            _desktopLyricsPin.Text = L.T("Always on top");
            _desktopLyricsOriginal.Text = L.T("Original");
            _desktopLyricsTranslation.Text = L.T("Translation");
            _desktopLyricsReset.Text = L.T("Reset window position and width");

            searchTypeComboBox.AccessibleName = L.T("Search type");
            searchTypeComboBox.AccessibleDescription = L.T("Search type");
            searchTypeLabel.Text = L.T("Type:");
            searchButton.Text = L.T("Search");
            searchCopyMenuItem.Text = L.T("Copy");
            searchCutMenuItem.Text = L.T("Cut");
            searchPasteMenuItem.Text = L.T("Paste");
            searchClearHistoryMenuItem.Text = L.T("Clear history");
            searchTextBox.AccessibleDescription = L.T("Search or paste NetEase Cloud Music links. Use semicolons between links.");
            searchLabel.Text = L.T("Search");
            volumeTrackBar.AccessibleName = L.T("Volume");
            statusStrip1.AccessibleName = L.T("Status bar");
            backButton.AccessibleName = L.T("Back");
            backButton.AccessibleDescription = L.T("Go back one level");

            similarMenuItem.Text = L.T("&More like this");
            viewSourceMenuItem.Text = L.T("Go to source");
            insertPlayMenuItem.Text = InsertionCaption(insertPlayMenuItem.Tag);
            likeSongMenuItem.Text = L.T("&Like song");
            unlikeSongMenuItem.Text = L.T("&Unlike song");
            dislikeSongMenuItem.Text = L.T("Not intereste&d");
            deleteRecentPlayMenuItem.Text = L.T("&Remove from Recently played");
            addToPlaylistMenuItem.Text = L.T("&Add to playlist…");
            removeFromPlaylistMenuItem.Text = L.T("&Remove from playlist");
            uploadToCloudMenuItem.Text = L.T("&Upload to cloud drive…");
            deleteFromCloudMenuItem.Text = L.T("&Remove from cloud drive");
            subscribePlaylistMenuItem.Text = L.T("&Save playlist");
            unsubscribePlaylistMenuItem.Text = L.T("Remove from saved playlists (&U)");
            deletePlaylistMenuItem.Text = L.T("Delete playlist (&R)");
            createPlaylistMenuItem.Text = L.T("&New playlist…");
            subscribeSongAlbumMenuItem.Text = L.T("Save album (&J)");
            subscribeAlbumMenuItem.Text = L.T("Save &album");
            unsubscribeAlbumMenuItem.Text = L.T("&Remove from saved albums");
            subscribePodcastMenuItem.Text = L.T("Save p&odcast");
            unsubscribePodcastMenuItem.Text = L.T("Remove from saved pod&casts");
            viewSongArtistMenuItem.Text = L.T("&Artist");
            viewSongAlbumMenuItem.Text = L.T("Al&bum");
            subscribeSongArtistMenuItem.Text = L.T("&Follow artist");
            viewPodcastMenuItem.Text = L.T("View &podcast");
            shareSongMenuItem.Text = L.T("&Share song");
            shareSongWebMenuItem.Text = L.T("Copy song &web link");
            shareSongDirectMenuItem.Text = L.T("Copy &direct song link");
            shareSongOpenWebMenuItem.Text = L.T("&Open in default browser");
            sharePlaylistMenuItem.Text = L.T("&Share playlist");
            sharePlaylistCopyWebMenuItem.Text = L.T("Copy playlist &web link");
            sharePlaylistOpenWebMenuItem.Text = L.T("&Open in default browser");
            shareAlbumMenuItem.Text = L.T("&Share album");
            shareAlbumCopyWebMenuItem.Text = L.T("Copy album &web link");
            shareAlbumOpenWebMenuItem.Text = L.T("&Open in default browser");
            sharePodcastMenuItem.Text = L.T("&Share podcast");
            sharePodcastCopyWebMenuItem.Text = L.T("Copy podcast &web link");
            sharePodcastOpenWebMenuItem.Text = L.T("&Open in default browser");
            sharePodcastEpisodeMenuItem.Text = L.T("&Share episode");
            sharePodcastEpisodeWebMenuItem.Text = L.T("Copy episode &web link");
            sharePodcastEpisodeDirectMenuItem.Text = L.T("Copy &direct episode link");
            sharePodcastEpisodeOpenWebMenuItem.Text = L.T("&Open in default browser");
            artistSongsSortMenuItem.Text = L.T("&Sort");
            artistSongsSortHotMenuItem.Text = L.T("By popularity (&H)");
            artistSongsSortTimeMenuItem.Text = L.T("By release da&te");
            artistAlbumsSortMenuItem.Text = L.T("Sort &by");
            artistAlbumsSortLatestMenuItem.Text = L.T("&Newest releases first");
            artistAlbumsSortOldestMenuItem.Text = L.T("&Oldest releases first");
            podcastSortMenuItem.Text = L.T("Sor&t");
            podcastSortLatestMenuItem.Text = L.T("&Newest first");
            podcastSortSerialMenuItem.Text = L.T("In epi&sode order");
            commentMenuItem.Text = L.T("&Comments");
            shareArtistMenuItem.Text = L.T("&Share artist");
            shareArtistCopyWebMenuItem.Text = L.T("Copy artist &web link");
            shareArtistOpenWebMenuItem.Text = L.T("&Open in default browser");
            subscribeArtistMenuItem.Text = L.T("Follow artist (&C)");
            unsubscribeArtistMenuItem.Text = L.T("Unfollow artist (&Z)");
            downloadSongMenuItem.Text = L.T("&Download song");
            downloadLyricsMenuItem.Text = L.T("&Download lyrics");
            lyricsLanguageMenuItem.Text = L.T("Lyric translation");
            downloadPlaylistMenuItem.Text = L.T("&Download playlist");
            downloadAlbumMenuItem.Text = L.T("&Download album");
            downloadPodcastMenuItem.Text = L.T("&Download all podcast episodes…");
            batchDownloadMenuItem.Text = L.T("&Batch download…");
            downloadCategoryMenuItem.Text = L.T("&Download category…");
            batchDownloadPlaylistsMenuItem.Text = L.T("&Batch download…");

            trayShowMenuItem.Text = L.T("&Show YTPlayer");
            trayPlayPauseMenuItem.Text = L.T("&Play or pause");
            trayPrevMenuItem.Text = L.T("P&revious");
            trayNextMenuItem.Text = L.T("&Next");
            trayExitMenuItem.Text = L.T("E&xit");
        }
    }
}
