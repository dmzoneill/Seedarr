using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Hnr;

public abstract class HnrPluginBase : IHnrPlugin, IHnrCleanupPlugin, IDisposable
{
    private readonly object _clientLock = new();
    private CookieContainer _cookies;
    private HttpClient _client;
    private string _appliedCookie;
    private bool _disposed;

    public abstract string Id { get; }

    public abstract string DisplayName { get; }

    public abstract IReadOnlyList<string> Hosts { get; }

    public abstract string DefaultHnrUrl { get; }

    public virtual string SiteUrl => HnrSiteUrl.FromHnrUrl(DefaultHnrUrl);

    public abstract HnrClearanceRule DefaultClearanceRule { get; }

    public virtual IReadOnlyList<HnrSettingsField> ExtraSettingsSchema => Array.Empty<HnrSettingsField>();

    public virtual IReadOnlyList<HnrListColumn> ListColumns => new[]
    {
        HnrListColumn.From("name", "Name"),
        HnrListColumn.From("remaining", "Remaining"),
        HnrListColumn.From("required", "Required"),
        HnrListColumn.From("ratio", "Ratio")
    };

    public virtual bool MatchesHost(string announceHostOrUrl)
    {
        return HnrHostMatcher.Matches(announceHostOrUrl, Hosts);
    }

    public virtual HnrSessionResult EnsureSession(HnrPluginInstance settings, HnrDebugTrace trace)
    {
        trace ??= new HnrDebugTrace();
        var cookiePresent = !string.IsNullOrWhiteSpace(settings?.Cookie);
        var hasLogin = !string.IsNullOrWhiteSpace(settings?.Username) && !string.IsNullOrWhiteSpace(settings?.Password);
        var hasAlternativeAuthentication = UsesAlternativeAuthentication(settings);
        trace.Session.CookiePresent = cookiePresent;
        trace.Session.Mode = cookiePresent ? "cookie" : (hasLogin ? "login" : (hasAlternativeAuthentication ? "alternative" : "none"));

        if (!cookiePresent && !hasLogin && !hasAlternativeAuthentication)
        {
            var error = "No cookie or login credentials saved";
            trace.Session.Error = error;
            trace.Line(error);
            return new HnrSessionResult { Success = false, Mode = "none", Error = error };
        }

        if (!TryGetHnrUri(settings, out var hnrUri, out var urlError))
        {
            trace.Session.Error = urlError;
            trace.Line(urlError);
            return new HnrSessionResult { Success = false, Mode = trace.Session.Mode, Error = urlError };
        }

        EnsureClient(settings, hnrUri);

        if (hasAlternativeAuthentication)
        {
            var alternative = AuthenticateAlternative(settings, trace);
            if (!alternative.Success)
            {
                return alternative;
            }
        }
        else if (hasLogin && !cookiePresent)
        {
            var login = LoginIfNeeded(settings, trace);
            if (!login.Success)
            {
                return login;
            }
        }

        trace.Line($"Session ready for {hnrUri.Host}");
        return new HnrSessionResult { Success = true, Mode = trace.Session.Mode };
    }

    public virtual HnrListResult FetchList(HnrPluginInstance settings, HnrDebugTrace trace)
    {
        trace ??= new HnrDebugTrace();
        var session = EnsureSession(settings, trace);
        if (!session.Success)
        {
            return new HnrListResult { Success = false, Error = session.Error, DefaultClearanceRule = DefaultClearanceRule };
        }

        if (!TryGetHnrUri(settings, out var hnrUri, out var urlError))
        {
            return new HnrListResult { Success = false, Error = urlError, DefaultClearanceRule = DefaultClearanceRule };
        }

        var pagesFetched = 0;
        var htmlParts = new List<string>();
        var currentUrl = hnrUri.ToString();
        while (!string.IsNullOrWhiteSpace(currentUrl) && pagesFetched < 10)
        {
            var html = GetHtml(currentUrl, trace, out var status);
            pagesFetched++;
            if (string.IsNullOrEmpty(html) || status >= 400)
            {
                var error = $"H&R page returned HTTP {status}";
                trace.Line(error);
                return new HnrListResult { Success = false, Error = error, PagesFetched = pagesFetched, DefaultClearanceRule = DefaultClearanceRule };
            }

            htmlParts.Add(html);
            currentUrl = GetNextPageUrl(html, currentUrl);
        }

        return BuildListResult(settings, trace, htmlParts, pagesFetched);
    }

    public virtual HnrListResult ParseHtml(string html, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        trace ??= new HnrDebugTrace();
        return BuildListResult(settings, trace, new[] { html ?? string.Empty }, 1);
    }

    protected HnrListResult BuildListResult(
        HnrPluginInstance settings,
        HnrDebugTrace trace,
        IReadOnlyList<string> htmlParts,
        int pagesFetched)
    {
        trace ??= new HnrDebugTrace();
        var combined = string.Join("\n", htmlParts ?? Array.Empty<string>());
        if (settings?.IncludeHtmlInDebug == true)
        {
            var preview = combined.Length > 20000 ? combined.Substring(0, 20000) : combined;
            trace.HtmlPreview = HnrSecretMasker.Redact(preview);
        }

        List<HnrRow> rows;
        try
        {
            rows = ParseRows(combined, settings, trace) ?? new List<HnrRow>();
        }
        catch (Exception ex)
        {
            trace.Parse.Warnings.Add(ex.Message);
            trace.Line("ParseRows failed: " + ex.Message);
            return new HnrListResult { Success = false, Error = ex.Message, PagesFetched = pagesFetched, DefaultClearanceRule = DefaultClearanceRule };
        }

        foreach (var row in rows)
        {
            row.ClearanceRule ??= DefaultClearanceRule;
            if (!row.RemainingSeedSeconds.HasValue &&
                row.RequiredSeedSeconds.HasValue &&
                row.CurrentSeedSeconds.HasValue)
            {
                row.RemainingSeedSeconds = Math.Max(0, row.RequiredSeedSeconds.Value - row.CurrentSeedSeconds.Value);
            }
        }

        trace.Parse.RowsEmitted = rows.Count;
        trace.Line($"Parsed {rows.Count} HnR row(s) from {pagesFetched} page(s)");
        return new HnrListResult
        {
            Success = true,
            Rows = rows,
            PagesFetched = pagesFetched,
            DefaultClearanceRule = DefaultClearanceRule
        };
    }

    public virtual byte[] DownloadTorrent(HnrPluginInstance settings, HnrRow row, HnrDebugTrace trace)
    {
        trace ??= new HnrDebugTrace();
        if (row == null || string.IsNullOrWhiteSpace(row.DownloadUrl))
        {
            trace.Line("No download URL on HnR row");
            return null;
        }

        if (!TryResolveUrl(row.DownloadUrl, settings, out var uri, out var error))
        {
            trace.Line(error);
            return null;
        }

        EnsureSession(settings, trace);
        return GetBytes(uri.ToString(), trace, out _);
    }

    public virtual HnrCleanupResult FetchCleanupList(HnrPluginInstance settings, HnrDebugTrace trace)
    {
        return new HnrCleanupResult { Success = true };
    }

    protected virtual HnrSessionResult LoginIfNeeded(HnrPluginInstance settings, HnrDebugTrace trace)
    {
        var form = GetLoginForm(settings);
        if (form == null || string.IsNullOrWhiteSpace(form.Url))
        {
            return new HnrSessionResult { Success = true, Mode = "cookie" };
        }

        if (!TryResolveUrl(form.Url, settings, out var loginUri, out var error))
        {
            trace.Session.Error = error;
            return new HnrSessionResult { Success = false, Mode = "login", Error = error };
        }

        trace.Session.LoginUrl = loginUri.GetLeftPart(UriPartial.Path);
        var fields = new List<KeyValuePair<string, string>>
        {
            new(form.UsernameField ?? "username", settings.Username ?? string.Empty),
            new(form.PasswordField ?? "password", settings.Password ?? string.Empty)
        };
        if (form.ExtraFields != null)
        {
            fields.AddRange(form.ExtraFields);
        }

        var content = new FormUrlEncodedContent(fields);
        var response = Send(HttpMethod.Post, loginUri.ToString(), content, trace, out var status);
        trace.Session.HttpStatus = status;
        if (status is < 200 or >= 400)
        {
            var loginError = $"Login failed with HTTP {status}";
            trace.Session.Error = loginError;
            return new HnrSessionResult { Success = false, Mode = "login", Error = loginError, HttpStatus = status };
        }

        return new HnrSessionResult { Success = true, Mode = "login", HttpStatus = status };
    }

    protected abstract List<HnrRow> ParseRows(string html, HnrPluginInstance settings, HnrDebugTrace trace);

    protected virtual HnrLoginForm GetLoginForm(HnrPluginInstance settings) => null;

    protected virtual string GetNextPageUrl(string html, string currentUrl) => null;

    protected virtual string ResolveHnrUrl(HnrPluginInstance settings)
    {
        var extra = HnrExtraSettings.Get(settings, "hnrUrl");
        return string.IsNullOrWhiteSpace(extra) ? DefaultHnrUrl : extra;
    }

    protected string GetHtml(string url, HnrDebugTrace trace, out int status)
    {
        var bytes = GetBytes(url, trace, out status);
        return bytes == null ? null : Encoding.UTF8.GetString(bytes);
    }

    protected byte[] GetBytes(string url, HnrDebugTrace trace, out int status)
    {
        var response = Send(HttpMethod.Get, url, null, trace, out status);
        return response;
    }

    protected bool TryGetHnrUri(HnrPluginInstance settings, out Uri uri, out string error)
    {
        return TryResolveUrl(ResolveHnrUrl(settings), settings, out uri, out error);
    }

    protected bool TryResolveUrl(string url, HnrPluginInstance settings, out Uri uri, out string error)
    {
        uri = null;
        error = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            error = "H&R URL is empty";
            return false;
        }

        var looksRelative = url.StartsWith('/') ||
                            url.StartsWith("./") ||
                            url.StartsWith("../") ||
                            !url.Contains("://", StringComparison.Ordinal);
        if (looksRelative || !Uri.TryCreate(url, UriKind.Absolute, out uri))
        {
            if (!TryGetBaseUri(settings, out var baseUri))
            {
                error = "H&R URL is not absolute";
                return false;
            }

            uri = new Uri(baseUri, url);
        }

        if (uri == null || !uri.IsAbsoluteUri || string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "H&R URL is not absolute";
            uri = null;
            return false;
        }

        if (IsAllowedRequestUri(uri))
        {
            return true;
        }

        error = $"H&R URL host is not permitted: {uri.Host}";
        uri = null;
        return false;
    }

    protected bool IsAllowedRequestUri(Uri uri)
    {
        return uri != null &&
               uri.IsAbsoluteUri &&
               (HnrHostMatcher.Matches(uri.Host, Hosts) ||
                UrlValidator.IsSafeUrl(uri.ToString(), allowLoopback: false, allowInternal: false));
    }

    private bool TryGetBaseUri(HnrPluginInstance settings, out Uri baseUri)
    {
        baseUri = null;
        var hnr = ResolveHnrUrl(settings);
        if (Uri.TryCreate(hnr, UriKind.Absolute, out var absolute))
        {
            baseUri = new Uri(absolute.GetLeftPart(UriPartial.Authority));
            return true;
        }

        if (Hosts != null)
        {
            foreach (var host in Hosts)
            {
                if (Uri.TryCreate("https://" + host.Trim().Trim('/'), UriKind.Absolute, out var fromHost))
                {
                    baseUri = fromHost;
                    return true;
                }
            }
        }

        return false;
    }

    protected virtual bool UsesAlternativeAuthentication(HnrPluginInstance settings)
    {
        return false;
    }

    protected virtual HnrSessionResult AuthenticateAlternative(HnrPluginInstance settings, HnrDebugTrace trace)
    {
        return new HnrSessionResult
        {
            Success = false,
            Mode = "alternative",
            Error = "Alternative authentication is not implemented"
        };
    }

    protected virtual void ConfigureRequest(HttpRequestMessage request)
    {
    }

    protected void EnsureClient(HnrPluginInstance settings, Uri uri)
    {
        lock (_clientLock)
        {
            var cookie = settings?.Cookie;
            if (_client != null && string.Equals(_appliedCookie, cookie, StringComparison.Ordinal))
            {
                return;
            }

            _client?.Dispose();
            _cookies = new CookieContainer();
            if (!string.IsNullOrWhiteSpace(cookie))
            {
                HnrCookieParser.Apply(_cookies, cookie, uri);
            }

            var handler = new HttpClientHandler
            {
                CookieContainer = _cookies,
                UseCookies = true,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.All
            };
            _client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            _client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
            _appliedCookie = cookie;
        }
    }

    protected byte[] Send(HttpMethod method, string url, HttpContent content, HnrDebugTrace trace, out int status)
    {
        status = 0;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !IsAllowedRequestUri(uri))
        {
            trace?.Line("Blocked unsafe URL");
            return null;
        }

        lock (_clientLock)
        {
            if (_client == null)
            {
                EnsureClient(new HnrPluginInstance(), uri);
            }
        }

        var current = uri;
        for (var hop = 0; hop < 5; hop++)
        {
            try
            {
                using var request = new HttpRequestMessage(method, current) { Content = hop == 0 ? content : null };
                ConfigureRequest(request);
                var sw = Stopwatch.StartNew();
                using var response = _client.Send(request);
                sw.Stop();
                status = (int)response.StatusCode;
                var bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                trace?.Http.Add(new HnrHttpDebug
                {
                    Method = request.Method.Method,
                    Url = current.GetLeftPart(UriPartial.Path),
                    Status = status,
                    Bytes = bytes?.Length ?? 0,
                    ElapsedMs = sw.ElapsedMilliseconds
                });

                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    var location = response.Headers.Location;
                    if (location == null)
                    {
                        return bytes;
                    }

                    var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                    if (!IsAllowedRequestUri(next))
                    {
                        trace?.Line("Blocked unsafe redirect host");
                        return null;
                    }

                    trace.Session.RedirectedTo = next.Host;
                    current = next;
                    method = HttpMethod.Get;
                    continue;
                }

                return bytes;
            }
            catch (HttpRequestException ex)
            {
                trace?.Line("HTTP request failed: " + ex.Message);
                return null;
            }
            catch (OperationCanceledException ex)
            {
                trace?.Line("HTTP request timed out: " + ex.Message);
                return null;
            }
        }

        trace?.Line("Too many redirects");
        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client?.Dispose();
    }
}

public class HnrLoginForm
{
    public string Url { get; set; }

    public string UsernameField { get; set; } = "username";

    public string PasswordField { get; set; } = "password";

    public List<KeyValuePair<string, string>> ExtraFields { get; set; }
}
