using System;
using System.Collections.Generic;
using System.Net;

namespace NzbDrone.Core.Hnr;

public static class HnrCookieParser
{
    private static readonly char[] PairSeparators = { ';', '\n', '\r' };

    public static List<Cookie> Parse(string cookieText, string host)
    {
        var cookies = new List<Cookie>();
        if (string.IsNullOrWhiteSpace(cookieText) || string.IsNullOrWhiteSpace(host))
        {
            return cookies;
        }

        var domain = host.StartsWith('.') ? host : host;
        foreach (var rawPart in cookieText.Split(PairSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var part = rawPart.Trim();
            if (part.Length == 0 || part.StartsWith('#') || !part.Contains('='))
            {
                continue;
            }

            if (part.Contains('\t'))
            {
                var netscape = part.Split('\t');
                if (netscape.Length >= 7)
                {
                    Add(cookies, netscape[5], netscape[6], netscape[0]);
                    continue;
                }
            }

            var eq = part.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var name = part.Substring(0, eq).Trim();
            var value = part.Substring(eq + 1).Trim();
            if (IsMetaCookieName(name))
            {
                continue;
            }

            Add(cookies, name, value, domain);
        }

        return cookies;
    }

    public static void Apply(CookieContainer container, string cookieText, Uri uri)
    {
        if (container == null || uri == null)
        {
            return;
        }

        foreach (var cookie in Parse(cookieText, uri.Host))
        {
            try
            {
                container.Add(uri, cookie);
            }
            catch (CookieException)
            {
                // Skip cookies the container rejects for this host.
            }
        }
    }

    private static void Add(List<Cookie> cookies, string name, string value, string domain)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        cookies.Add(new Cookie(name.Trim(), value ?? string.Empty, "/", domain.Trim().TrimStart('.')));
    }

    private static bool IsMetaCookieName(string name)
    {
        return name.Equals("path", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("domain", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("expires", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("max-age", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("secure", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("httponly", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("samesite", StringComparison.OrdinalIgnoreCase);
    }
}
