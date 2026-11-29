using System;
using System.Collections.Generic;

namespace NzbDrone.Core.Hnr;

public static class HnrHostMatcher
{
    public static bool Matches(string announceHostOrUrl, IEnumerable<string> hosts)
    {
        if (string.IsNullOrWhiteSpace(announceHostOrUrl) || hosts == null)
        {
            return false;
        }

        var candidate = ExtractHost(announceHostOrUrl);
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        foreach (var host in hosts)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                continue;
            }

            var expected = ExtractHost(host.Trim());
            if (string.IsNullOrWhiteSpace(expected))
            {
                continue;
            }

            if (candidate.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (candidate.EndsWith("." + expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string ExtractHost(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return uri.Host;
        }

        if (Uri.TryCreate("https://" + trimmed.TrimStart('/'), UriKind.Absolute, out var prefixed))
        {
            return prefixed.Host;
        }

        var slash = trimmed.IndexOf('/');
        return slash > 0 ? trimmed.Substring(0, slash) : trimmed;
    }
}
