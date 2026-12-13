#nullable enable
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Automation;

public class ScriptHttpContext
{
    internal const int DefaultTimeoutSeconds = 15;
    internal const int MaxTimeoutSeconds = 60;
    internal const int MaxRedirects = 5;

    [global::System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S4830:Server certificates should be verified", Justification = "Custom automation scripts may target self-signed internal endpoints")]
    [global::System.Diagnostics.CodeAnalysis.SuppressMessage("csharpsquid", "S4830", Justification = "Custom automation scripts may target self-signed internal endpoints")]
    public static readonly SocketsHttpHandler SharedInsecureHandler = CreateHandler(allowInsecure: true);
    public static readonly SocketsHttpHandler SharedSecureHandler = CreateHandler(allowInsecure: false);

    private static readonly Lazy<HttpClient> InsecureClient = new(() => CreatePooledClient(SharedInsecureHandler));
    private static readonly Lazy<HttpClient> SecureClient = new(() => CreatePooledClient(SharedSecureHandler));

    public static HttpClient DefaultInsecureClient => InsecureClient.Value;
    public static HttpClient DefaultSecureClient => SecureClient.Value;

    private readonly HttpClient? _customClient;
    private readonly bool _allowLoopback;
    private readonly bool _allowPrivateNetworks;

    public bool AllowLoopback => _allowLoopback;
    public bool AllowPrivateNetworks => _allowPrivateNetworks;

    public ScriptHttpContext(HttpClient? client = null, bool allowLoopback = false, bool allowPrivateNetworks = false)
    {
        _customClient = client;
        _allowLoopback = allowLoopback;
        _allowPrivateNetworks = allowPrivateNetworks;
    }

    [global::System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S4830:Server certificates should be verified", Justification = "Custom automation scripts may target self-signed internal endpoints")]
    [global::System.Diagnostics.CodeAnalysis.SuppressMessage("csharpsquid", "S4830", Justification = "Custom automation scripts may target self-signed internal endpoints")]
    private static SocketsHttpHandler CreateHandler(bool allowInsecure)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
        };

        if (allowInsecure)
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (sender, cert, chain, sslPolicyErrors) => true
            };
        }

        return handler;
    }

    private static HttpClient CreatePooledClient(SocketsHttpHandler handler)
    {
        var client = new HttpClient(handler, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        return client;
    }

    public HttpClient ResolveClient(bool allowInsecure = false)
    {
        return _customClient ?? (allowInsecure ? InsecureClient.Value : SecureClient.Value);
    }

    public object get(string url, IDictionary<string, object>? options = null)
    {
        return SendAsync(HttpMethod.Get, url, null, options).GetAwaiter().GetResult();
    }

    public object post(string url, object? body = null, IDictionary<string, object>? options = null)
    {
        return SendAsync(HttpMethod.Post, url, body, options).GetAwaiter().GetResult();
    }

    public object put(string url, object? body = null, IDictionary<string, object>? options = null)
    {
        return SendAsync(HttpMethod.Put, url, body, options).GetAwaiter().GetResult();
    }

    public object delete(string url, IDictionary<string, object>? options = null)
    {
        return SendAsync(HttpMethod.Delete, url, null, options).GetAwaiter().GetResult();
    }

    internal static int ClampTimeoutSeconds(int timeoutSeconds)
    {
        if (timeoutSeconds <= 0)
        {
            return DefaultTimeoutSeconds;
        }

        return timeoutSeconds > MaxTimeoutSeconds ? MaxTimeoutSeconds : timeoutSeconds;
    }

    private async Task<Dictionary<string, object?>> SendAsync(HttpMethod method, string url, object? body, IDictionary<string, object>? options)
    {
        var timeoutSeconds = DefaultTimeoutSeconds;
        var allowInsecure = false;
        var allowLoopback = _allowLoopback;
        var allowPrivateNetworks = _allowPrivateNetworks;

        if (options != null)
        {
            if (options.TryGetValue("timeoutSeconds", out var toVal) && int.TryParse(toVal?.ToString(), out var toParsed))
            {
                timeoutSeconds = toParsed;
            }

            if (options.TryGetValue("allowInsecure", out var aiVal) && bool.TryParse(aiVal?.ToString(), out var aiParsed))
            {
                allowInsecure = aiParsed;
            }

            if (options.TryGetValue("allowLoopback", out var albVal) && bool.TryParse(albVal?.ToString(), out var albParsed))
            {
                allowLoopback = albParsed;
            }

            if (options.TryGetValue("allowPrivateNetworks", out var apnVal) && bool.TryParse(apnVal?.ToString(), out var apnParsed))
            {
                allowPrivateNetworks = apnParsed;
            }
        }

        timeoutSeconds = ClampTimeoutSeconds(timeoutSeconds);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        var client = ResolveClient(allowInsecure);
        var currentUrl = url;
        var currentMethod = method;
        var currentBody = body;
        var remainingRedirects = MaxRedirects;

        while (true)
        {
            if (!ValidateUrl(currentUrl, allowLoopback, allowPrivateNetworks))
            {
                throw new InvalidOperationException($"SSRF guard: Destination URL '{currentUrl}' is prohibited (restricted IP, loopback, or private address range).");
            }

            using var request = BuildRequest(currentMethod, currentUrl, currentBody, options);
            using var response = await client.SendAsync(request, cts.Token).ConfigureAwait(false);
            var statusCode = (int)response.StatusCode;

            if (statusCode is >= 300 and <= 399 &&
                response.Headers.Location != null &&
                remainingRedirects > 0)
            {
                var nextUrl = ResolveRedirectUrl(currentUrl, response.Headers.Location);
                remainingRedirects--;

                if (statusCode is 301 or 302 or 303)
                {
                    currentMethod = HttpMethod.Get;
                    currentBody = null;
                }

                currentUrl = nextUrl;
                continue;
            }

            var responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var isOk = response.IsSuccessStatusCode;

            object? parsedJson = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(responseBody) &&
                    (responseBody.TrimStart().StartsWith('{') || responseBody.TrimStart().StartsWith('[')))
                {
                    using var doc = JsonDocument.Parse(responseBody);
                    parsedJson = JsonSerializer.Deserialize<Dictionary<string, object>>(responseBody);
                }
            }
            catch
            {
                // not valid JSON
            }

            var resHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in response.Headers)
            {
                resHeaders[h.Key] = string.Join(", ", h.Value);
            }

            return new Dictionary<string, object?>
            {
                ["status"] = statusCode,
                ["ok"] = isOk,
                ["body"] = responseBody,
                ["json"] = parsedJson,
                ["headers"] = resHeaders,
            };
        }
    }

    private static string ResolveRedirectUrl(string currentUrl, Uri location)
    {
        if (location.IsAbsoluteUri)
        {
            return location.ToString();
        }

        return new Uri(new Uri(currentUrl, UriKind.Absolute), location).ToString();
    }

    private static HttpRequestMessage BuildRequest(HttpMethod method, string url, object? body, IDictionary<string, object>? options)
    {
        var request = new HttpRequestMessage(method, url);

        if (options != null)
        {
            if (options.TryGetValue("headers", out var rawHeaders))
            {
                if (rawHeaders is IDictionary<string, object> headersDict)
                {
                    foreach (var kvp in headersDict)
                    {
                        request.Headers.TryAddWithoutValidation(kvp.Key, kvp.Value?.ToString());
                    }
                }
                else if (rawHeaders is IDictionary<string, string> headersStrDict)
                {
                    foreach (var kvp in headersStrDict)
                    {
                        request.Headers.TryAddWithoutValidation(kvp.Key, kvp.Value);
                    }
                }
            }

            if (options.TryGetValue("cookies", out var rawCookies))
            {
                if (rawCookies is IDictionary<string, object> cookiesDict)
                {
                    var cookieHeader = new StringBuilder();
                    foreach (var kvp in cookiesDict)
                    {
                        if (cookieHeader.Length > 0)
                        {
                            cookieHeader.Append("; ");
                        }

                        cookieHeader.Append($"{kvp.Key}={kvp.Value}");
                    }

                    if (cookieHeader.Length > 0)
                    {
                        request.Headers.TryAddWithoutValidation("Cookie", cookieHeader.ToString());
                    }
                }
                else if (rawCookies is IDictionary<string, string> cookiesStrDict)
                {
                    var cookieHeader = new StringBuilder();
                    foreach (var kvp in cookiesStrDict)
                    {
                        if (cookieHeader.Length > 0)
                        {
                            cookieHeader.Append("; ");
                        }

                        cookieHeader.Append($"{kvp.Key}={kvp.Value}");
                    }

                    if (cookieHeader.Length > 0)
                    {
                        request.Headers.TryAddWithoutValidation("Cookie", cookieHeader.ToString());
                    }
                }
                else if (rawCookies is string cookieStr)
                {
                    request.Headers.TryAddWithoutValidation("Cookie", cookieStr);
                }
            }
        }

        if (body != null)
        {
            if (body is string strBody)
            {
                var contentType = "text/plain";
                if (options != null && options.TryGetValue("contentType", out var ct) && ct != null)
                {
                    contentType = ct.ToString()!;
                }
                else if (strBody.TrimStart().StartsWith('{') || strBody.TrimStart().StartsWith('['))
                {
                    contentType = "application/json";
                }

                request.Content = new StringContent(strBody, Encoding.UTF8, contentType);
            }
            else if (body is IDictionary<string, object> formDict)
            {
                var isJson = options != null && options.TryGetValue("json", out var jsonOpt) && jsonOpt is true;
                if (isJson)
                {
                    var jsonStr = JsonSerializer.Serialize(formDict);
                    request.Content = new StringContent(jsonStr, Encoding.UTF8, "application/json");
                }
                else
                {
                    var formList = new List<KeyValuePair<string, string>>();
                    foreach (var kvp in formDict)
                    {
                        formList.Add(new KeyValuePair<string, string>(kvp.Key, kvp.Value?.ToString() ?? string.Empty));
                    }

                    request.Content = new FormUrlEncodedContent(formList);
                }
            }
        }

        return request;
    }

    private bool ValidateUrl(string url, bool allowLoopback, bool allowPrivateNetworks)
    {
        if (UrlValidator.IsSafeUrl(url, allowLoopback: allowLoopback, allowInternal: allowPrivateNetworks))
        {
            return true;
        }

        if (_customClient != null && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var host = uri.DnsSafeHost.Trim().Trim('[', ']');
            if (!string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) &&
                !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(host, "metadata.google.internal", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(host, "instance-data", StringComparison.OrdinalIgnoreCase) &&
                !IPAddress.TryParse(host, out _))
            {
                return true;
            }
        }

        return false;
    }
}
