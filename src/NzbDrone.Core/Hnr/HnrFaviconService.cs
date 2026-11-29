using System;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using NzbDrone.Common.EnvironmentInfo;

namespace NzbDrone.Core.Hnr;

public class HnrFaviconResult
{
    public byte[] Bytes { get; set; }

    public string ContentType { get; set; }
}

public interface IHnrFaviconDownloader
{
    bool TryDownload(Uri url, out byte[] bytes, out string contentType);
}

public class HnrHttpFaviconDownloader : IHnrFaviconDownloader, IDisposable
{
    private readonly HttpClient _client;
    private bool _disposed;

    public HnrHttpFaviconDownloader()
    {
        _client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
    }

    public bool TryDownload(Uri url, out byte[] bytes, out string contentType)
    {
        bytes = null;
        contentType = null;
        if (url == null)
        {
            return false;
        }

        try
        {
            using var response = _client.GetAsync(url).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            contentType = response.Content.Headers.ContentType?.MediaType;
            return bytes is { Length: > 0 };
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.Dispose();
    }
}

public interface IHnrFaviconService
{
    HnrFaviconResult GetOrFetch(string pluginId);
}

public class HnrFaviconService : IHnrFaviconService
{
    public const int MaxBytes = 512 * 1024;
    public static readonly TimeSpan CacheTtl = TimeSpan.FromDays(7);

    private static readonly Regex IconHrefRel = new(
        @"<link\b[^>]*rel\s*=\s*['""](?<rel>[^'""]*icon[^'""]*)['""][^>]*href\s*=\s*['""](?<href>[^'""]+)['""][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex IconRelHref = new(
        @"<link\b[^>]*href\s*=\s*['""](?<href>[^'""]+)['""][^>]*rel\s*=\s*['""](?<rel>[^'""]*icon[^'""]*)['""][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private readonly IHnrPluginRegistry _registry;
    private readonly IAppFolderInfo _appFolderInfo;
    private readonly IHnrFaviconDownloader _downloader;

    public HnrFaviconService(
        IHnrPluginRegistry registry,
        IAppFolderInfo appFolderInfo,
        IHnrFaviconDownloader downloader = null)
    {
        _registry = registry;
        _appFolderInfo = appFolderInfo;
        _downloader = downloader ?? new HnrHttpFaviconDownloader();
    }

    public HnrFaviconResult GetOrFetch(string pluginId)
    {
        var plugin = _registry?.Get(pluginId);
        if (plugin == null)
        {
            return null;
        }

        var cached = ReadCache(plugin.Id);
        if (cached != null)
        {
            return cached;
        }

        var fetched = Fetch(plugin);
        if (fetched?.Bytes == null || fetched.Bytes.Length == 0 || fetched.Bytes.Length > MaxBytes)
        {
            return ReadCache(plugin.Id, ignoreAge: true);
        }

        WriteCache(plugin.Id, fetched);
        return fetched;
    }

    private HnrFaviconResult Fetch(IHnrPlugin plugin)
    {
        var origin = HnrSiteUrl.Resolve(plugin);
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri))
        {
            return null;
        }

        foreach (var candidate in CandidateUrls(originUri))
        {
            if (!IsAllowedFaviconUrl(candidate, originUri))
            {
                continue;
            }

            if (LooksLikeHtmlPath(candidate) && TryParseHomepageIcon(candidate, originUri, out var fromPage))
            {
                return fromPage;
            }

            if (_downloader.TryDownload(candidate, out var bytes, out var contentType) &&
                TryAccept(bytes, contentType, out var accepted))
            {
                return accepted;
            }
        }

        return null;
    }

    private bool TryParseHomepageIcon(Uri pageUrl, Uri originUri, out HnrFaviconResult result)
    {
        result = null;
        if (!_downloader.TryDownload(pageUrl, out var htmlBytes, out var contentType) || htmlBytes == null)
        {
            return false;
        }

        if (contentType != null &&
            !contentType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
            TryAccept(htmlBytes, contentType, out result))
        {
            return true;
        }

        string html;
        try
        {
            html = System.Text.Encoding.UTF8.GetString(htmlBytes);
        }
        catch
        {
            return false;
        }

        var href = FirstIconHref(html);
        if (string.IsNullOrWhiteSpace(href))
        {
            return false;
        }

        if (!Uri.TryCreate(originUri, href, out var iconUri) || !IsAllowedFaviconUrl(iconUri, originUri))
        {
            return false;
        }

        if (!_downloader.TryDownload(iconUri, out var bytes, out var iconType))
        {
            return false;
        }

        return TryAccept(bytes, iconType, out result);
    }

    private static string FirstIconHref(string html)
    {
        var match = IconHrefRel.Match(html);
        if (match.Success)
        {
            return match.Groups["href"].Value;
        }

        match = IconRelHref.Match(html);
        return match.Success ? match.Groups["href"].Value : null;
    }

    private static Uri[] CandidateUrls(Uri origin)
    {
        var host = origin.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            ? origin.Host[4..]
            : origin.Host;
        return new[]
        {
            new Uri(origin, "/favicon.ico"),
            new Uri(origin, "/favicon.png"),
            new Uri(origin, "/apple-touch-icon.png"),
            origin,
            new Uri($"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(host)}&sz=64")
        };
    }

    private static bool LooksLikeHtmlPath(Uri url)
    {
        var path = url.AbsolutePath;
        return string.IsNullOrEmpty(path) || path == "/";
    }

    internal static bool IsAllowedFaviconUrl(Uri url, Uri origin)
    {
        if (url == null || origin == null)
        {
            return false;
        }

        if (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (IsBlockedFaviconHost(url.Host))
        {
            return false;
        }

        if (string.Equals(url.Host, origin.Host, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(StripWww(url.Host), StripWww(origin.Host), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(url.Host, "www.google.com", StringComparison.OrdinalIgnoreCase) &&
               url.AbsolutePath.Equals("/s2/favicons", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripWww(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return host;
        }

        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }

    private static bool IsBlockedFaviconHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        var trimmed = host.Trim().Trim('[', ']');
        if (string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "metadata.google.internal", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "instance-data", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return System.Net.IPAddress.TryParse(trimmed, out _);
    }

    internal static bool TryAccept(byte[] bytes, string contentType, out HnrFaviconResult result)
    {
        result = null;
        if (bytes == null || bytes.Length == 0 || bytes.Length > MaxBytes)
        {
            return false;
        }

        var sniffed = SniffContentType(bytes, contentType);
        if (sniffed == null || sniffed.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        result = new HnrFaviconResult { Bytes = bytes, ContentType = sniffed };
        return true;
    }

    internal static string SniffContentType(byte[] bytes, string headerType)
    {
        if (bytes == null || bytes.Length < 4)
        {
            return null;
        }

        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            return "image/png";
        }

        if (bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            return "image/jpeg";
        }

        if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0x01 && bytes[3] == 0x00)
        {
            return "image/x-icon";
        }

        if (bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
        {
            return "image/gif";
        }

        if (bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F')
        {
            return "image/webp";
        }

        if (headerType != null &&
            headerType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
            !headerType.Contains("svg", StringComparison.OrdinalIgnoreCase))
        {
            return headerType;
        }

        if (headerType != null && headerType.Contains("icon", StringComparison.OrdinalIgnoreCase))
        {
            return "image/x-icon";
        }

        return null;
    }

    private HnrFaviconResult ReadCache(string pluginId, bool ignoreAge = false)
    {
        var (binPath, typePath) = CachePaths(pluginId);
        if (binPath == null || !File.Exists(binPath))
        {
            return null;
        }

        if (!ignoreAge && DateTime.UtcNow - File.GetLastWriteTimeUtc(binPath) > CacheTtl)
        {
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(binPath);
            var contentType = File.Exists(typePath) ? File.ReadAllText(typePath).Trim() : "image/x-icon";
            if (TryAccept(bytes, contentType, out var result))
            {
                return result;
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private void WriteCache(string pluginId, HnrFaviconResult result)
    {
        var (binPath, typePath) = CachePaths(pluginId);
        if (binPath == null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(binPath));
            File.WriteAllBytes(binPath, result.Bytes);
            File.WriteAllText(typePath, result.ContentType ?? "image/x-icon");
        }
        catch
        {
            // Cache write is best-effort.
        }
    }

    private (string BinPath, string TypePath) CachePaths(string pluginId)
    {
        var safe = HnrSiteUrl.SafePluginId(pluginId);
        if (string.IsNullOrWhiteSpace(safe) || _appFolderInfo == null)
        {
            return (null, null);
        }

        var dir = Path.Combine(_appFolderInfo.AppDataFolder, "hnr", "favicons");
        return (Path.Combine(dir, safe + ".bin"), Path.Combine(dir, safe + ".type"));
    }
}
