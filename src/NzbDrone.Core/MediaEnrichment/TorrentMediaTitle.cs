using System;
using System.Text;

namespace NzbDrone.Core.MediaEnrichment;

public static class TorrentMediaTitle
{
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
