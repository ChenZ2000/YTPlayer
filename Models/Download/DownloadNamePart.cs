using System;
using System.Collections.Generic;
using System.Linq;

namespace YTPlayer.Models.Download
{
    public sealed class DownloadNamePart
    {
        // Persist language-independent keys, including unchecked items so their
        // order survives changing languages, closing the dialog and upgrading.
        public string Key { get; set; } = string.Empty;
        public bool Enabled { get; set; }

        public override string ToString() => Key switch
        {
            "track" => L.T("Track number (batch downloads)"),
            "title" => L.T("Song title"),
            "artist" => L.T("Artist"),
            "album" => L.T("Album"),
            "year" => L.T("Release year"),
            "id" => L.T("Song ID"),
            _ => Key
        };

        public static List<DownloadNamePart> Defaults() => new List<DownloadNamePart>
        {
            new DownloadNamePart { Key = "track", Enabled = true },
            new DownloadNamePart { Key = "title", Enabled = true },
            new DownloadNamePart { Key = "artist", Enabled = true },
            new DownloadNamePart { Key = "album" },
            new DownloadNamePart { Key = "year" },
            new DownloadNamePart { Key = "id" }
        };

        internal static List<DownloadNamePart> Normalize(IEnumerable<DownloadNamePart>? parts)
        {
            var defaults = Defaults();
            if (parts == null) return defaults;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var normalized = new List<DownloadNamePart>();
            foreach (var part in parts)
            {
                if (part == null || !defaults.Any(d => d.Key == part.Key) || !seen.Add(part.Key)) continue;
                normalized.Add(new DownloadNamePart { Key = part.Key, Enabled = part.Enabled });
            }
            if (normalized.Count == 0) return defaults;
            normalized.AddRange(defaults.Where(d => !seen.Contains(d.Key))
                .Select(d => new DownloadNamePart { Key = d.Key }));
            if (!normalized.Any(p => p.Enabled && p.Key != "track"))
                normalized.First(p => p.Key == "title").Enabled = true;
            return normalized;
        }
    }
}
