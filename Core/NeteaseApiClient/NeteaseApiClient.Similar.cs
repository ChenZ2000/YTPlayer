using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using YTPlayer.Models;

namespace YTPlayer.Core
{
    public partial class NeteaseApiClient
    {
        private const string SimilarPlaylistsPath = "/api/discovery/simiPlaylist";
        private const string SimilarSongsPath = "/api/v1/discovery/simiSong";
        private const string SimilarUsersPath = "/api/discovery/simiUser";

        // Android 8.6.76 sends a single batch. The three values are strings with
        // an unquoted numeric songid. In particular, this is not a paged search.
        internal async Task<SimilarRecommendations> GetSimilarRecommendationsAsync(
            string songId, CancellationToken cancellationToken = default)
        {
            if (!long.TryParse(songId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
                throw new ArgumentException(L.T("Invalid song ID."), nameof(songId));

            cancellationToken.ThrowIfCancellationRequested();
            string query = "{'songid':" + id.ToString(CultureInfo.InvariantCulture) + "}";
            var payload = new Dictionary<string, object>
            {
                [SimilarPlaylistsPath] = query,
                [SimilarSongsPath] = query,
                [SimilarUsersPath] = query,
                ["e_r"] = "true"
            };
            JObject response;
            try
            {
                response = await PostEApiAsync<JObject>("/api/batch", payload, useIosHeaders: false,
                    retryCount: MAX_RETRY_COUNT, skipErrorHandling: true, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(L.T("The request for recommendations timed out. Try again."), ex);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (response?.Value<int?>("code") != 200)
                throw new InvalidOperationException(L.T("Could not get related recommendations. Try again later."));

            JArray? ReadPart(string path, string property) =>
                response[path] is JObject part && part.Value<int?>("code") == 200 ? part[property] as JArray : null;

            // Guests routinely get 301 on simiUser alone. Never treat that as
            // an expired login or discard the other successful parts.
            JArray? songs = ReadPart(SimilarSongsPath, "songs");
            JArray? playlists = ReadPart(SimilarPlaylistsPath, "playlists");
            JArray? users = ReadPart(SimilarUsersPath, "userprofiles");
            var result = new SimilarRecommendations();
            if (songs != null)
            {
                result.Songs.AddRange(ParseSongList(songs)
                    .Where(s => s.Id != songId && long.TryParse(s.Id, out long song) && song > 0)
                    .DistinctBy(s => s.Id));
            }
            if (playlists != null)
            {
                result.Playlists.AddRange(ParsePlaylistList(playlists)
                    .Where(p => !string.IsNullOrWhiteSpace(p.Name) && long.TryParse(p.Id, out long list) && list > 0)
                    .DistinctBy(p => p.Id));
            }
            if (users != null)
            {
                var seen = new HashSet<long>();
                foreach (JObject profile in users.OfType<JObject>())
                {
                    if (long.TryParse(profile["userId"]?.ToString(), out long userId) && userId > 0 &&
                        profile["nickname"]?.Type == JTokenType.String && profile.Value<string>("nickname") is string name &&
                        !string.IsNullOrWhiteSpace(name) && seen.Add(userId))
                        result.Listeners.Add((userId, name));
                }
            }
            result.IsPartial = songs == null || playlists == null ||
                (songs.Count > 0 && result.Songs.Count == 0) || (playlists.Count > 0 && result.Playlists.Count == 0);
            if (result.IsPartial && result.Songs.Count + result.Playlists.Count + result.Listeners.Count == 0)
                throw new InvalidOperationException(L.T("Incomplete recommendation data. Try again."));
            return result;
        }
    }

    internal sealed class SimilarRecommendations
    {
        internal List<SongInfo> Songs { get; } = new List<SongInfo>();
        internal List<PlaylistInfo> Playlists { get; } = new List<PlaylistInfo>();
        internal List<(long Id, string Name)> Listeners { get; } = new List<(long, string)>();
        internal bool IsPartial { get; set; }
    }
}
