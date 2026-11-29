using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NzbDrone.Core.Hnr;

namespace NzbDrone.Core.Torrents;

public static class PrivateSwarmClassifier
{
    public static readonly string[] KnownPrivateHosts =
    {
        "ssl.empirehost.me",
        "routing.bgp.technology",
        "localhost.stackoverflow.tec",
        "localhost.stackoverflow.tech",
        "iptorrents.com",
        "broadcasthe.net",
        "landof.tv",
        "tracker.privatehd.to",
        "privatehd.to"
    };

    private static readonly Regex PasskeyPath = new(
        @"/(?:[a-fA-F0-9]{16,64})(?:/|$)",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex PasskeyQuery = new(
        @"(?:^|[?&])(?:passkey|authkey|torrent_pass|uk)=",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    public static bool IsPrivateSwarm(bool bep27Private, IEnumerable<string> trackerUrls)
    {
        return bep27Private || HasPrivateTracker(trackerUrls);
    }

    public static bool HasPrivateTracker(IEnumerable<string> trackerUrls)
    {
        if (trackerUrls == null)
        {
            return false;
        }

        foreach (var url in trackerUrls)
        {
            if (IsPrivateTrackerUrl(url))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsPrivateTrackerUrl(string trackerUrl)
    {
        if (string.IsNullOrWhiteSpace(trackerUrl))
        {
            return false;
        }

        if (HnrHostMatcher.Matches(trackerUrl, KnownPrivateHosts))
        {
            return true;
        }

        if (!TryGetUri(trackerUrl, out var uri))
        {
            return false;
        }

        if (uri.Scheme.Equals("udp", StringComparison.OrdinalIgnoreCase) ||
            uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase) ||
            uri.Scheme.Equals("ws", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (PasskeyQuery.IsMatch(uri.Query))
        {
            return true;
        }

        return PasskeyPath.IsMatch(uri.AbsolutePath);
    }

    public static bool Promote(Torrent torrent, IEnumerable<string> trackerUrls = null)
    {
        if (torrent == null || torrent.IsPrivate)
        {
            return false;
        }

        var urls = new List<string>();
        if (!string.IsNullOrWhiteSpace(torrent.TrackerUrl))
        {
            urls.Add(torrent.TrackerUrl);
        }

        if (trackerUrls != null)
        {
            urls.AddRange(trackerUrls);
        }

        if (!HasPrivateTracker(urls))
        {
            return false;
        }

        torrent.IsPrivate = true;
        return true;
    }

    private static bool TryGetUri(string trackerUrl, out Uri uri)
    {
        var trimmed = trackerUrl.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out uri))
        {
            return true;
        }

        return Uri.TryCreate("https://" + trimmed.TrimStart('/'), UriKind.Absolute, out uri);
    }
}
