using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using YTPlayer.Core;
using YTPlayer.Core.ListenTogether;
using YTPlayer.Models;

namespace YTPlayer
{
    public partial class MainForm
    {
        private static readonly TimeSpan InsertionRequestTimeout = TimeSpan.FromSeconds(15);
        private readonly SemaphoreSlim _insertionRequests = new(1, 1);
        private long _insertionContext;
        private CancellationTokenSource? _insertionLoad;

        // Only a completed request may append to the queue for which it was started.
        private void CancelPendingInsertions()
        {
            _insertionContext++;
            _insertionLoad?.Cancel();
        }

        // A category can open a finite song list, or just another level of folders.
        // Resolve only the former. Opening the menu itself must never make a request.
        private sealed record SongCollection(string Source, Func<CancellationTokenSource, Task<List<SongInfo>>> Load);

        private sealed record SongAlbumRequest(SongInfo Song);

        private object? InsertionTarget(MenuContextSnapshot snapshot) => snapshot.PrimaryEntity switch
        {
            MenuEntityKind.Playlist when !string.IsNullOrWhiteSpace(snapshot.Playlist?.Id) => snapshot.Playlist,
            MenuEntityKind.Album when !string.IsNullOrWhiteSpace(snapshot.Album?.Id) => snapshot.Album,
            MenuEntityKind.Podcast when snapshot.Podcast?.Id > 0 => snapshot.Podcast,
            MenuEntityKind.PodcastEpisode when snapshot.PodcastEpisode is { ProgramId: > 0 } episode => episode,
            MenuEntityKind.Song when snapshot.Song is { IsPodcastEpisode: true, PodcastProgramId: > 0 } song
                && !HasEpisodeAudio(song) => ResolvePodcastEpisodeFromSong(song),
            MenuEntityKind.Song or MenuEntityKind.PodcastEpisode when !IsPlaceholderSong(snapshot.Song) => snapshot.Song,
            MenuEntityKind.Category => SongCollectionForInsertion(snapshot.ListItem?.CategoryId, snapshot.IsLoggedIn),
            _ => null
        };

        private static string InsertionCaption(object? target) => target switch
        {
            PlaylistInfo or SongCollection { Source: "user_liked_songs" } => L.T("Play playlist next (&I)"),
            AlbumInfo or SongAlbumRequest => L.T("Play album next (&I)"),
            PodcastRadioInfo => L.T("Play podcast next (&I)"),
            PodcastEpisodeInfo or SongInfo { IsPodcastEpisode: true } => L.T("Play episode next (&I)"),
            SongCollection => L.T("Play songs next (&I)"),
            _ => L.T("Play song next (&I)")
        };

        private void ConfigureInsertionMenu(MenuContextSnapshot snapshot)
        {
            var target = InsertionTarget(snapshot);
            insertPlayMenuItem.Tag = target;
            insertPlayMenuItem.Text = InsertionCaption(target);
            insertPlayMenuItem.Visible = target != null;
        }

        private bool TryHandleInsertPlayShortcut()
        {
            if (!TryBuildListShortcutSnapshot(out var snapshot, requireListFocus: true) ||
                InsertionTarget(snapshot) is not { } target) return false;
            _ = QueueInsertionAsync(target, snapshot.ViewSource);
            return true;
        }

        private async void insertPlayMenuItem_Click(object? sender, EventArgs e)
        {
            var target = sender is ToolStripItem item ? item.Tag : sender;
            if (target == null) return;
            await QueueInsertionAsync(target, _currentViewSource);
        }

        private async Task QueueInsertionAsync(object target, string source)
        {
            var queue = _playbackQueue;
            long context = _insertionContext;
            var session = _listenTogetherSession;
            long account = GetCurrentUserId();
            bool Current() => !IsDisposed && !_isFormClosing && context == _insertionContext &&
                queue == _playbackQueue && session == _listenTogetherSession && GetCurrentUserId() == account &&
                _listenTogetherCancellation?.IsCancellationRequested != true;

            // Serialize an entire selection (including all its pages) with later requests.
            await _insertionRequests.WaitAsync();
            try
            {
                if (!Current()) return;
                var batch = await LoadInsertionAsync(target, source);
                if (!Current()) return;
                target = batch.Target;
                var songs = batch.Songs.Where(s => !IsPlaceholderSong(s)).ToList();
                if (songs.Count == 0)
                {
                    AnnounceStatusBarMessage(target switch
                    {
                        SongCollection { Source: "user_liked_songs" } => L.T("Your Liked Songs playlist is empty or unavailable."),
                        PlaylistInfo => L.T("The playlist is empty or its tracks could not be retrieved."),
                        SongAlbumRequest => L.T("No album details for this song."),
                        AlbumInfo => L.T("The album is empty or its tracks could not be retrieved."),
                        PodcastRadioInfo radio => L.F($"{radio.Name}. No episodes"),
                        PodcastEpisodeInfo or SongInfo { IsPodcastEpisode: true } => L.T("No playable audio is available for this episode."),
                        _ => L.T("No playable songs found")
                    });
                    return;
                }
                if (_queueBeforeListenTogether != null)
                {
                    songs.RemoveAll(song => !ListenTogetherInvitation.IsSongId(song.Id));
                    if (songs.Count == 0)
                    {
                        AnnounceStatusBarMessage(L.T("Only online NetEase Cloud Music tracks can be queued in this room."));
                        return;
                    }
                }
                int added = queue.EnqueueInjections(songs, batch.Source);
                if (added == 0)
                {
                    AnnounceStatusBarMessage(L.T("Already queued to play next."));
                    return;
                }
                NotifyListenTogetherLocalControl();
                RefreshNextSongPreload();
                if (_listenTogetherSession?.IsReady == true) LogListenTogetherQueue("queued");
                RefreshListenTogetherPlaybackDisplay();
                if (target is SongInfo or PodcastEpisodeInfo)
                {
                    var song = songs[0];
                    UpdateStatusBar(L.F($"Up next: {song.Name} - {song.Artist}"));
                    string name = string.IsNullOrWhiteSpace(song.Name) ? L.T("Unknown song") : song.Name.Trim();
                    AnnounceUiMessage(L.F($"Up next: {name}"), interrupt: true);
                    return;
                }
                AnnounceStatusBarMessage(target switch
                {
                    PlaylistInfo playlist => L.F($"Queued {added} songs from {playlist.Name} to play next."),
                    AlbumInfo album => L.F($"Queued {added} songs from the album {album.Name} to play next."),
                    PodcastRadioInfo podcast => L.F($"Queued {added} episodes from {podcast.Name} to play next."),
                    SongCollection { Source: "user_liked_songs" } => L.F($"Queued {added} songs from {L.T("Liked songs")} to play next."),
                    _ => L.F($"Queued {added} songs to play next.")
                });
            }
            catch (OperationCanceledException)
            {
                if (Current()) AnnounceStatusBarMessage(L.T("Loading tracks for playback timed out. Try again."));
            }
            catch (Exception ex)
            {
                if (Current()) AnnounceStatusBarMessage(L.F($"Could not queue this selection. {ex.Message}"));
            }
            finally
            {
                _insertionRequests.Release();
            }
        }

        private async Task<(object Target, string Source, List<SongInfo> Songs)> LoadInsertionAsync(object target, string source)
        {
            using var load = CancellationTokenSource.CreateLinkedTokenSource(
                _listenTogetherCancellation?.Token ?? CancellationToken.None);
            _insertionLoad = load;
            try
            {
                load.CancelAfter(InsertionRequestTimeout);
                if (target is SongAlbumRequest request)
                {
                    // Keep the lookup in the same queue slot, with the same cancellation as the album.
                    var song = request.Song;
                    var id = await ResolveSongAlbumIdAsync(song, load.Token).WaitAsync(load.Token);
                    if (string.IsNullOrWhiteSpace(id)) return (target, source, new());
                    target = new AlbumInfo { Id = id, Name = string.IsNullOrWhiteSpace(song.Album) ? L.F($"Album {id}") : song.Album };
                    load.CancelAfter(InsertionRequestTimeout);
                }
                var batch = await ResolveInsertionAsync(target, source, load).WaitAsync(load.Token);
                load.Token.ThrowIfCancellationRequested();
                return (target, batch.Source, batch.Songs);
            }
            finally { _insertionLoad = null; }
        }

        private async Task<(string Source, List<SongInfo> Songs)> ResolveInsertionAsync(
            object target, string source, CancellationTokenSource load)
        {
            var token = load.Token;
            switch (target)
            {
                case PlaylistInfo playlist:
                    return ("playlist:" + playlist.Id, await PlaylistInsertionAsync(playlist, token));
                case AlbumInfo album:
                    return ("album:" + album.Id, HasAllTracks(album.Songs, album.TrackCount)
                        ? album.Songs : await _apiClient.GetAlbumSongsAsync(album.Id!, token));
                case PodcastRadioInfo radio:
                    bool ascending = _currentPodcast?.Id == radio.Id && _podcastSortState.CurrentOption;
                    string podcastSource = BuildPodcastPlaybackSource(radio.Id, ascending);
                    var episodes = await ReadInsertionPagesAsync(async (offset, ct) =>
                    {
                        var page = await _apiClient.GetPodcastEpisodesAsync(radio.Id, 100, offset, ascending, ct);
                        return (ConvertPodcastEpisodesToSongs(page.Episodes, podcastSource), page.HasMore);
                    }, load);
                    // Page offsets count every episode. Resolve missing audio only
                    // after paging, so a missing track cannot shift the next page.
                    for (int i = 0; i < episodes.Count; i++)
                    {
                        var track = episodes[i];
                        if (HasEpisodeAudio(track) || track.PodcastProgramId <= 0) continue;
                        token.ThrowIfCancellationRequested();
                        load.CancelAfter(InsertionRequestTimeout);
                        var detail = await _apiClient.GetPodcastEpisodeDetailAsync(track.PodcastProgramId, token);
                        if (detail?.Song is { } audio && HasEpisodeAudio(audio))
                        {
                            audio.ViewSource = podcastSource;
                            episodes[i] = audio;
                        }
                    }
                    episodes.RemoveAll(s => !HasEpisodeAudio(s));
                    return (podcastSource, episodes);
                case SongCollection group:
                    return (group.Source, await group.Load(load));
                case PodcastEpisodeInfo episode:
                    return (source, await EpisodeInsertionAsync(episode, token));
                case SongInfo song:
                    return (source, new() { song });
                default:
                    throw new ArgumentException(nameof(target));
            }
        }

        private static bool HasEpisodeAudio(SongInfo? song) =>
            song != null && ListenTogetherInvitation.IsSongId(song.Id) && song.Id != song.PodcastProgramId.ToString();

        private async Task<List<SongInfo>> EpisodeInsertionAsync(PodcastEpisodeInfo episode, CancellationToken token)
        {
            // Some search results contain only the program ID. Use the associated
            // audio track for playback and room sync, never the program ID itself.
            var song = episode.Song;
            if (!HasEpisodeAudio(song) || song.Id == episode.ProgramId.ToString())
                song = (await _apiClient.GetPodcastEpisodeDetailAsync(episode.ProgramId, token))?.Song;
            token.ThrowIfCancellationRequested();
            if (song == null || !HasEpisodeAudio(song)) return new();
            song.IsPodcastEpisode = true;
            song.PodcastProgramId = episode.ProgramId;
            if (song.PodcastRadioId <= 0) song.PodcastRadioId = episode.RadioId;
            return new() { song };
        }

        private static bool HasAllTracks(List<SongInfo> songs, int count) =>
            songs.Count > 0 && songs.Count >= count && !songs.Any(IsPlaceholderSong);

        private async Task<List<SongInfo>> PlaylistInsertionAsync(PlaylistInfo playlist, CancellationToken token)
        {
            if (HasAllTracks(playlist.Songs, playlist.TrackCount)) return playlist.Songs;
            var ids = await FetchPlaylistTrackIdsAsync(playlist.Id, token);
            return OrderedInsertionSongs(ids, playlist.Songs, "playlist:" + playlist.Id);
        }

        // A paged view may contain only a preview. Preserve the server's full order
        // and reuse known metadata while leaving the remaining details to preload.
        private static List<SongInfo> OrderedInsertionSongs(IEnumerable<string> ids, IEnumerable<SongInfo> known, string source)
        {
            var byId = known.Where(s => !IsPlaceholderSong(s)).GroupBy(s => s.Id)
                .ToDictionary(g => g.Key, g => g.First());
            return ids.Select(id => byId.TryGetValue(id, out var song) ? song :
                new SongInfo { Id = id, Name = L.T("Unknown song"), ViewSource = source }).ToList();
        }

        private async Task<List<SongInfo>> LikedInsertionAsync(long userId, CancellationTokenSource load)
        {
            var token = load.Token;
            if (userId <= 0) throw new InvalidOperationException(L.T("Sign in with a valid account."));
            if (GetCurrentUserId() != userId) return new();
            // The likes endpoint lists membership in a different order. Follow
            // the actual playlist, including when the home page is still loading.
            var playlist = _userLikedPlaylist;
            if (playlist == null || string.IsNullOrWhiteSpace(playlist.Id) ||
                playlist.OwnerUserId > 0 && playlist.OwnerUserId != userId ||
                playlist.CreatorId > 0 && playlist.CreatorId != userId)
            {
                (playlist, _) = await FetchUserPlaylistSummaryAsync(userId, token);
                token.ThrowIfCancellationRequested();
                if (GetCurrentUserId() != userId || string.IsNullOrWhiteSpace(playlist?.Id)) return new();
                _userLikedPlaylist = playlist;
            }
            return await PlaylistInsertionAsync(playlist, token);
        }

        private SongCollection? SongCollectionForInsertion(string? categoryId, bool loggedIn)
        {
            if (string.IsNullOrEmpty(categoryId)) return null;
            string id = categoryId.ToLowerInvariant();
            switch (id)
            {
                case "user_liked_songs" when loggedIn:
                    long userId = GetCurrentUserId();
                    return new(id, load => LikedInsertionAsync(userId, load));
                case "daily_recommend_songs" when loggedIn:
                    return new(id, load => _dailyRecommendSongsCache is { Count: > 0 } cached &&
                        IsRecommendationCacheFresh(_dailyRecommendSongsFetchedUtc)
                        ? Task.FromResult(cached) : _apiClient.GetDailyRecommendSongsAsync(load.Token));
                case "personalized_newsongs":
                case "personalized_newsong":
                    return new(id, _ => _personalizedNewSongsCache is { Count: > 0 } cached &&
                        IsRecommendationCacheFresh(_personalizedCacheFetchedUtc)
                        ? Task.FromResult(cached) : _apiClient.GetPersonalizedNewSongsAsync(id == "personalized_newsongs" ? 20 : 10));
                case "recent_play" when loggedIn:
                    return new(id, load => FetchRecentSongsAsync(300, load.Token));
                case "user_cloud" when loggedIn:
                    return new(id, load => ReadInsertionPagesAsync(async (offset, ct) =>
                    {
                        var page = await _apiClient.GetCloudSongsAsync(CloudPageSize, offset, ct);
                        return (page.Songs, page.HasMore);
                    }, load));
            }

            if (NewSongsAreaMap.TryGetValue(id, out var area))
                return new(id, _ => _apiClient.GetNewSongsAsync(area.AreaType));
            if (id.StartsWith("artist_top_", StringComparison.Ordinal) &&
                long.TryParse(id.AsSpan("artist_top_".Length), out long topId) && topId > 0)
                return new($"artist_songs_top:{topId}", _ => _apiClient.GetArtistTopSongsAsync(topId));
            if (id.StartsWith("artist_songs_", StringComparison.Ordinal) &&
                long.TryParse(id.AsSpan("artist_songs_".Length), out long artistId) && artistId > 0)
                return new($"artist_songs:{artistId}:orderhot:offset0", load => ReadInsertionPagesAsync(async (offset, ct) =>
                {
                    var page = await _apiClient.GetArtistSongsAsync(artistId, ArtistSongsPageSize, offset, "hot", ct);
                    return (page.Songs, page.HasMore);
                }, load));
            return null;
        }

        private static async Task<List<SongInfo>> ReadInsertionPagesAsync(
            Func<int, CancellationToken, Task<(List<SongInfo> Songs, bool HasMore)>> read,
            CancellationTokenSource load)
        {
            var token = load.Token;
            var all = new List<SongInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                // Bound each page, not the total time for a large podcast.
                token.ThrowIfCancellationRequested();
                load.CancelAfter(InsertionRequestTimeout);
                var (songs, more) = await read(all.Count, token);
                token.ThrowIfCancellationRequested();
                int before = seen.Count;
                foreach (var song in songs)
                    if (!IsPlaceholderSong(song)) seen.Add(song.Id);
                if (before == seen.Count && (more || songs.Count == 0 && before > 0))
                    throw new InvalidOperationException(L.T("The list could not be loaded completely. Try again."));
                all.AddRange(songs);
                if (!more) return all;
            }
        }
    }
}
