using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Security;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Core.Http;
using Polly;

namespace NzbDrone.Core.ArrIntegration;

public static class ArrConnectionResources
{
    public const int MaxHistoryPages = 20;

    // Declared before the clients so the static initializers below see it.
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    public static readonly HttpClient SharedClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    {
        Timeout = DefaultTimeout
    };

    [global::System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S4830:Server certificates should be verified", Justification = "Explicitly provided for user-configured self-signed internal Arr certificates when requested")]
    public static readonly HttpClient SharedInsecureClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, _, _, _) => true
        }
    })
    {
        Timeout = DefaultTimeout
    };

    public static readonly ResiliencePipeline SharedPolicy = ResiliencePolicies.GetArrApiPolicy();

    public static HttpClient GetClient(bool acceptInvalidCertificates)
    {
        return acceptInvalidCertificates ? SharedInsecureClient : SharedClient;
    }

    public static string NormalizeUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return url;
        }

        var candidate = url.Trim();
        if (!candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            candidate = "http://" + candidate;
        }

        return candidate.TrimEnd('/');
    }

    public static bool TryNormalizeUrl(string url, out string normalizedUrl, out string errorMessage)
    {
        normalizedUrl = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(url))
        {
            errorMessage = "URL cannot be empty";
            return false;
        }

        var candidate = url.Trim();
        if (candidate.Contains("://") &&
            !candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = $"Invalid URL format: '{url}'";
            return false;
        }

        if (!candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            candidate = "http://" + candidate;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(parsedUri.Host))
        {
            errorMessage = $"Invalid URL format: '{url}'";
            return false;
        }

        normalizedUrl = candidate.TrimEnd('/');
        return true;
    }

    public static bool TryValidateImageProxyPath(string path, out string normalizedPath, out string errorMessage)
    {
        normalizedPath = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            errorMessage = "Invalid path";
            return false;
        }

        var decoded = path.Trim();
        for (var i = 0; i < 3; i++)
        {
            var next = Uri.UnescapeDataString(decoded);
            if (next == decoded)
            {
                break;
            }

            decoded = next;
        }

        if (!decoded.StartsWith('/'))
        {
            decoded = "/" + decoded;
        }

        if (decoded.Contains('\\', StringComparison.Ordinal))
        {
            errorMessage = "Invalid path";
            return false;
        }

        foreach (var segment in decoded.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".." || segment == ".")
            {
                errorMessage = "Invalid path";
                return false;
            }
        }

        if (decoded.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Invalid path";
            return false;
        }

        if (!decoded.StartsWith("/MediaCover/", StringComparison.OrdinalIgnoreCase) &&
            !decoded.StartsWith("/Content/Images/", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Invalid path";
            return false;
        }

        normalizedPath = decoded;
        return true;
    }

    public static string NormalizeCoverUrl(string url, int connectionId = 0)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var trimmed = url.Trim();
        if (trimmed.StartsWith("/MediaCover/", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("MediaCover/", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("/Content/Images/", StringComparison.OrdinalIgnoreCase) ||
            (trimmed.StartsWith('/') && !trimmed.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)))
        {
            var path = trimmed.StartsWith('/') ? trimmed : "/" + trimmed;
            return $"/api/v1/arr/image-proxy?connectionId={connectionId}&path={Uri.EscapeDataString(path)}";
        }

        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return string.Concat("https://", trimmed.AsSpan("http://".Length));
        }

        return trimmed;
    }

    public static bool TryParseImageProxyUrl(string url, out int connectionId, out string path)
    {
        connectionId = 0;
        path = null;
        if (string.IsNullOrWhiteSpace(url) ||
            !url.StartsWith("/api/v1/arr/image-proxy", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var queryIndex = url.IndexOf('?');
        if (queryIndex < 0 || queryIndex >= url.Length - 1)
        {
            return false;
        }

        foreach (var part in url[(queryIndex + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(part[..separator]);
            var value = Uri.UnescapeDataString(part[(separator + 1)..]);
            if (key.Equals("connectionId", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(value, out var parsedId))
                {
                    connectionId = parsedId;
                }
            }
            else if (key.Equals("path", StringComparison.OrdinalIgnoreCase))
            {
                path = value;
            }
        }

        return connectionId > 0 && !string.IsNullOrWhiteSpace(path);
    }

    public static async Task<List<string>> FetchHistoryPagesAsync(
        HttpClient client,
        ResiliencePipeline policy,
        string baseUrl,
        string historyPath,
        string apiKey,
        int pageSize,
        Logger logger,
        string appName,
        CancellationToken cancellationToken)
    {
        var pages = new List<string>();
        if (client == null || policy == null || string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(historyPath))
        {
            return pages;
        }

        var effectivePageSize = Math.Max(1, pageSize);
        for (var page = 1; page <= MaxHistoryPages; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageNumber = page;
            var json = await policy.ExecuteAsync<string>(
                async ct =>
                {
                    var requestUrl = $"{baseUrl.TrimEnd('/')}{historyPath}?page={pageNumber}&pageSize={effectivePageSize}&sortKey=date&sortDirection=descending";
                    using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
                    request.Headers.Add("X-Api-Key", apiKey ?? "");
                    using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        logger?.Warn("{0} API returned {1}", appName, response.StatusCode);
                        return null;
                    }

                    return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(json))
            {
                break;
            }

            pages.Add(json);
            if (!HistoryPageHasMore(json, page, effectivePageSize))
            {
                break;
            }
        }

        return pages;
    }

    public static List<ArrDownloadRecord> CollectHistoryRecords(
        IEnumerable<string> pages,
        Func<string, List<ArrDownloadRecord>> parse)
    {
        var records = new List<ArrDownloadRecord>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (pages == null || parse == null)
        {
            return records;
        }

        foreach (var page in pages)
        {
            var parsed = parse(page);
            if (parsed == null)
            {
                continue;
            }

            foreach (var record in parsed)
            {
                if (record != null && !string.IsNullOrEmpty(record.InfoHash) && seen.Add(record.InfoHash))
                {
                    records.Add(record);
                }
            }
        }

        return records;
    }

    public static bool HistoryPageHasMore(string json, int page, int pageSize)
    {
        if (string.IsNullOrWhiteSpace(json) || pageSize <= 0)
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var recordCount = 0;
            if (root.TryGetProperty("records", out var records) && records.ValueKind == JsonValueKind.Array)
            {
                recordCount = records.GetArrayLength();
            }

            if (recordCount == 0 || recordCount < pageSize)
            {
                return false;
            }

            if (root.TryGetProperty("totalRecords", out var total) && total.TryGetInt32(out var totalRecords))
            {
                return page * pageSize < totalRecords;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
