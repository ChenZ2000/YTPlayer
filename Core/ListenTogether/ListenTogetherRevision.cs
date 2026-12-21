using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace YTPlayer.Core.ListenTogether
{
    // NetEase normalizes both ordered modes to ORDER_LOOP and removes duplicate
    // song IDs. The two client-assigned revision numbers round-trip unchanged.
    // Keep them positive, strictly increasing per writer and safe for JSON numbers.
    // Only recognize our own namespace. Other clients still see ordinary playlists
    // and transport commands, never synthetic song IDs or unsupported play modes.
    [Flags]
    internal enum ListenTogetherFlags
    {
        None = 0,
        NewSelection = 1,
        Insertion = 2,    // playlist = temporary list, command = playing an inserted track
        Sequential = 4,   // ORDER_LOOP with a stop at the end
        Follower = 8,     // submitting an insertion/transport edit for the other player's list
        // Playlist versions and play-command sequences are separate fields.
        // Keep the existing layout for peers that know just the first four bits.
        Completed = 16,       // owner command: PAUSE at zero following a sequential end
        TailSeek = Follower | Completed, // follower command: PLAY with a seek near EOF
        TransportAnchor = 16  // playlist only: final wire ID is for commands, not a queue item
    }

    internal sealed class ListenTogetherRevision
    {
        private const long Prefix = 0x0015_5954_0000_0000L;
        private const int FlagBits = 5;
        private const int FlagMask = (1 << FlagBits) - 1;
        private long _sequence;
        private readonly Dictionary<string, long> _seen = new(StringComparer.Ordinal);
        private string? _lastWriter;
        internal string? LastWriter => _lastWriter;

        internal readonly struct PlaylistVersion
        {
            internal PlaylistVersion(string? writer, long number, bool changed, bool stale) =>
                (Writer, Number, Changed, Stale) = (writer, number, changed, stale);
            internal string? Writer { get; }
            internal long Number { get; }
            internal bool Changed { get; }
            internal bool Stale { get; }
        }

        // The service keeps a version for EACH participant in stable order.
        // A write may first be followed by a cached snapshot from before it.
        // Compare by writer; the last array element is not the last writer.
        internal PlaylistVersion Inspect(JArray? vector)
        {
            if (vector == null || vector.Count == 0) return default;
            PlaylistVersion latest = default;
            bool currentPresent = _lastWriter == null;
            foreach (var entry in vector.OfType<JObject>())
            {
                if (entry.Value<string>("userId") is not string writer ||
                    !long.TryParse(entry.Value<string>("version"), out long number)) continue;
                if (TryRead(number, out _))
                    _sequence = Math.Max(_sequence, (number - Prefix) >> FlagBits);
                bool known = _seen.TryGetValue(writer, out var previous);
                if (known && number < previous) return new(null, 0, false, true);
                if (writer == _lastWriter) currentPresent = true;
                if (!known || number > previous)
                {
                    if (!latest.Changed || number > latest.Number) latest = new(writer, number, true, false);
                }
                else if (writer == _lastWriter && !latest.Changed) latest = new(writer, number, false, false);
            }
            return currentPresent || latest.Changed ? latest : new(null, 0, false, true);
        }

        // Commit only after the UI accepts the corresponding snapshot. A failed
        // load must be able to retry the exact same version on the next read.
        internal void Accept(JArray? vector, PlaylistVersion version)
        {
            if (version.Stale || !version.Changed || vector == null) return;
            foreach (var entry in vector.OfType<JObject>())
            {
                if (entry.Value<string>("userId") is string writer &&
                    long.TryParse(entry.Value<string>("version"), out long number)) _seen[writer] = number;
            }
            _lastWriter = version.Writer;
        }

        internal void Published(string writer, long number)
        {
            _seen[writer] = number;
            _lastWriter = writer;
        }

        internal long Next(ListenTogetherFlags flags) =>
            Prefix + (++_sequence << FlagBits) + (int)flags;

        internal static bool TryRead(long value, out ListenTogetherFlags flags)
        {
            flags = ListenTogetherFlags.None;
            if ((value & ~0xffffffffL) != Prefix || value - Prefix <= FlagMask) return false;
            flags = (ListenTogetherFlags)(value & FlagMask);
            return true;
        }
    }
}
