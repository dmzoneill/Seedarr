using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Hnr;

public enum HnrMatchKind
{
    None = 0,
    InfoHash = 1,
    ExternalId = 2,
    Name = 3
}

public class HnrMatchResult
{
    public HnrMatchKind Kind { get; set; }

    public Torrent Torrent { get; set; }

    public HnrObligation ExistingObligation { get; set; }

    public string Reason { get; set; }
}

public interface IHnrMatcher
{
    HnrMatchResult Match(HnrRow row, string pluginId, IReadOnlyList<Torrent> torrents, IReadOnlyList<HnrObligation> existing);
}

public class HnrMatcher : IHnrMatcher
{
    private static readonly Regex NonAlphanumeric = new(
        "[^a-z0-9]+",
        RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    public HnrMatchResult Match(HnrRow row, string pluginId, IReadOnlyList<Torrent> torrents, IReadOnlyList<HnrObligation> existing)
    {
        existing ??= Array.Empty<HnrObligation>();
        torrents ??= Array.Empty<Torrent>();

        if (!string.IsNullOrWhiteSpace(row?.InfoHash))
        {
            var byHash = torrents.FirstOrDefault(t =>
                string.Equals(t.InfoHash, row.InfoHash, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t.InfoHashV2, row.InfoHash, StringComparison.OrdinalIgnoreCase));
            if (byHash != null)
            {
                return new HnrMatchResult { Kind = HnrMatchKind.InfoHash, Torrent = byHash, Reason = "infohash" };
            }
        }

        if (!string.IsNullOrWhiteSpace(row?.ExternalId))
        {
            var byExternal = existing.FirstOrDefault(o =>
                string.Equals(o.PluginId, pluginId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(o.ExternalId, row.ExternalId, StringComparison.OrdinalIgnoreCase) &&
                o.TorrentId.HasValue);
            if (byExternal?.TorrentId != null)
            {
                var torrent = torrents.FirstOrDefault(t => t.Id == byExternal.TorrentId.Value);
                if (torrent != null)
                {
                    return new HnrMatchResult
                    {
                        Kind = HnrMatchKind.ExternalId,
                        Torrent = torrent,
                        ExistingObligation = byExternal,
                        Reason = "externalId"
                    };
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(row?.Name))
        {
            var needle = NormalizeName(row.Name);
            var nameMatches = torrents.Where(t =>
                    !string.IsNullOrWhiteSpace(t.Name) &&
                    (t.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase) ||
                     NormalizeName(t.Name) == needle))
                .ToList();
            if (nameMatches.Count == 1)
            {
                return new HnrMatchResult { Kind = HnrMatchKind.Name, Torrent = nameMatches[0], Reason = "name-only" };
            }

            if (nameMatches.Count > 1)
            {
                return new HnrMatchResult { Kind = HnrMatchKind.None, Reason = "name-ambiguous" };
            }
        }

        return new HnrMatchResult { Kind = HnrMatchKind.None, Reason = "no match" };
    }

    internal static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        return NonAlphanumeric.Replace(name.ToLowerInvariant(), " ").Trim();
    }
}
