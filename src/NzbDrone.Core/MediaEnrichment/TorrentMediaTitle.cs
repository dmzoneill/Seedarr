using System;
using System.Text;

namespace NzbDrone.Core.MediaEnrichment;

public static class TorrentMediaTitle
{
    public static string DisplayTitle(string torrentName, string mediaTitle)
    {
        var rawName = torrentName?.Trim();
        var candidate = mediaTitle?.Trim();

        if (!string.IsNullOrWhiteSpace(candidate) &&
            !string.Equals(candidate, rawName, StringComparison.OrdinalIgnoreCase) &&
            Matches(rawName, candidate))
        {
            return candidate;
        }

        var parsed = ReleaseTitleParser.Parse(rawName);
        if (!string.IsNullOrWhiteSpace(parsed.CleanTitle) &&
            !string.Equals(Normalize(rawName), Normalize(parsed.CleanTitle), StringComparison.Ordinal))
        {
            return parsed.CleanTitle;
        }

        return candidate ?? rawName ?? string.Empty;
    }

    public static bool Matches(string torrentName, string mediaTitle)
    {
        var name = Normalize(torrentName);
        var title = Normalize(mediaTitle);
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(title))
        {
            return false;
        }

        return name.Contains(title, StringComparison.Ordinal) ||
               title.Contains(name, StringComparison.Ordinal);
    }

    public static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        var lastWasSpace = false;
        foreach (var ch in value.Trim().ToLowerInvariant())
        {
            if (ch is '.' or '_' or '+' or '-')
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            builder.Append(ch);
            lastWasSpace = false;
        }

        return builder.ToString().Trim();
    }
}
