using System;
using System.Collections.Generic;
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

    public static bool ContainsTitle(string text, string title)
    {
        var textTokens = Tokenize(text);
        var titleTokens = Tokenize(title);
        if (textTokens.Count == 0 || titleTokens.Count == 0 || titleTokens.Count > textTokens.Count)
        {
            return false;
        }

        for (var start = 0; start <= textTokens.Count - titleTokens.Count; start++)
        {
            var matches = true;
            for (var index = 0; index < titleTokens.Count; index++)
            {
                if (!string.Equals(textTokens[start + index], titleTokens[index], StringComparison.Ordinal))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                return true;
            }
        }

        return false;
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

    private static List<string> Tokenize(string value)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(value))
        {
            return tokens;
        }

        var token = new StringBuilder();
        foreach (var ch in value.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                token.Append(ch);
            }
            else if (token.Length > 0)
            {
                tokens.Add(token.ToString());
                token.Clear();
            }
        }

        if (token.Length > 0)
        {
            tokens.Add(token.ToString());
        }

        return tokens;
    }
}
