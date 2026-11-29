using System;

namespace NzbDrone.Core.Hnr;

public static class HnrSiteUrl
{
    public static string Resolve(IHnrPlugin plugin)
    {
        if (plugin == null)
        {
            return null;
        }

        if (TryOrigin(plugin.SiteUrl, out var site))
        {
            return site;
        }

        return FromHnrUrl(plugin.DefaultHnrUrl);
    }

    public static string FromHnrUrl(string url)
    {
        return TryOrigin(url, out var origin) ? origin : null;
    }

    public static string FaviconApiPath(string pluginId, string urlBase = null)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return null;
        }

        var cleanBase = string.IsNullOrWhiteSpace(urlBase) ? string.Empty : "/" + urlBase.Trim('/');
        return $"{cleanBase}/api/v1/hnr/plugins/{Uri.EscapeDataString(pluginId)}/favicon";
    }

    public static string SafePluginId(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return null;
        }

        var chars = pluginId.Trim().ToLowerInvariant().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '-' && chars[i] != '_')
            {
                chars[i] = '_';
            }
        }

        return new string(chars);
    }

    private static bool TryOrigin(string url, out string origin)
    {
        origin = null;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        origin = uri.GetLeftPart(UriPartial.Authority);
        return !string.IsNullOrWhiteSpace(origin);
    }
}
