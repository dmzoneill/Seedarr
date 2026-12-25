using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace NzbDrone.Core.Hnr.Plugins;

public class PrivateHdHnrPlugin : TableHnrPluginBase
{
    public const long DefaultRequiredHoursValue = 336;
    public const double DefaultRequiredRatioValue = 0.9;

    private static readonly HtmlParser HtmlParser = new();
    private static readonly Regex TorrentId = new(
        @"/torrent/(?<id>\d+)(?:-|/)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));
    private static readonly Regex ByteValue = new(
        @"(?<value>[\d.,]+)\s*(?<unit>b|kb|kib|mb|mib|gb|gib|tb|tib)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));
    private static readonly Regex Ratio = new(
        @"(?<ratio>\d+(?:[.,]\d+)?)",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private readonly IHnrBrowserSessionProvider _browser;
    private string _apiToken;

    public PrivateHdHnrPlugin(IHnrBrowserSessionProvider browser = null)
    {
        _browser = browser;
    }

    public override string Id => "privatehd";

    public override string DisplayName => "PrivateHD";

    public override IReadOnlyList<string> Hosts => new[]
    {
        "privatehd.to",
        "www.privatehd.to",
        "tracker.privatehd.to"
    };

    public override string DefaultHnrUrl => "https://privatehd.to/profile/{username}/history?hnr=1";

    public override HnrClearanceRule DefaultClearanceRule =>
        HnrClearanceRule.TimeOrRatio(DefaultRequiredHoursValue * 3600, DefaultRequiredRatioValue);

    public override IReadOnlyList<HnrSettingsField> ExtraSettingsSchema => new[]
    {
        HnrSettingsField.String(
            "profileUsername",
            "Profile username",
            "PrivateHD profile username used to resolve {username} in the default H&R history URL."),
        HnrSettingsField.String(
            "hnrUrl",
            "H&R URL",
            "PrivateHD H&R history page. The supplied HTML uses history?hnr=1. Override this if your account uses a different route.",
            DefaultHnrUrl),
        HnrSettingsField.String(
            "pid",
            "PrivateHD API PID",
            "Optional API PID used only with the fallback Username and Password fields for the documented /api/v1/jackett/auth bearer-token flow. This is not the linked indexer ID.",
            null,
            true),
        HnrSettingsField.Boolean(
            "browserMode",
            "Use embedded browser session",
            "Use the persistent in-container Botasaurus browser session for PrivateHD pages and torrent downloads. Complete login and any security challenge manually with the browser button first.",
            false),
        HnrSettingsField.Number(
            "requiredHours",
            "Fallback required seed hours",
            "Used only when a row does not include the required time in its H&R tooltip. Verify this value against your PrivateHD account.",
            DefaultRequiredHoursValue.ToString(CultureInfo.InvariantCulture)),
        HnrSettingsField.Number(
            "requiredRatio",
            "Required ratio",
            "PrivateHD clears a row at 0.90 ratio or when the required seed time is met. Set 0 to use seed time only.",
            DefaultRequiredRatioValue.ToString("0.0", CultureInfo.InvariantCulture))
    };

    public override IReadOnlyList<HnrListColumn> ListColumns => new[]
    {
        HnrListColumn.From("name", "Torrent"),
        HnrListColumn.From("current", "Seeded"),
        HnrListColumn.From("required", "Required"),
        HnrListColumn.From("remaining", "Remaining"),
        HnrListColumn.From("ratio", "Ratio"),
        HnrListColumn.From("lastAction", "Updated")
    };

    protected override long DefaultRequiredHours => DefaultRequiredHoursValue;

    protected override double DefaultRequiredRatio => DefaultRequiredRatioValue;

    protected override string DefaultPageDescription =>
        "PrivateHD H&R history page. PID authentication uses the documented API bearer-token flow; cookie authentication remains available as a fallback.";

    protected override string DefaultHnrPath => DefaultHnrUrl;

    protected override string ResolveHnrUrl(HnrPluginInstance settings)
    {
        var configured = HnrExtraSettings.Get(settings, "hnrUrl");
        var url = string.IsNullOrWhiteSpace(configured) ? DefaultHnrUrl : configured;
        var profileUsername = HnrExtraSettings.Get(settings, "profileUsername");
        if (string.IsNullOrWhiteSpace(profileUsername))
        {
            profileUsername = settings?.Username;
        }

        return string.IsNullOrWhiteSpace(profileUsername)
            ? url
            : url.Replace("{username}", Uri.EscapeDataString(profileUsername), StringComparison.OrdinalIgnoreCase);
    }

    public override HnrSessionResult EnsureSession(HnrPluginInstance settings, HnrDebugTrace trace)
    {
        if (!BrowserMode(settings))
        {
            return base.EnsureSession(settings, trace);
        }

        trace ??= new HnrDebugTrace();
        trace.Session.Mode = "browser";
        if (!TryGetHnrUri(settings, out var hnrUri, out var urlError))
        {
            trace.Session.Error = urlError;
            trace.Line(urlError);
            return new HnrSessionResult { Success = false, Mode = "browser", Error = urlError };
        }

        try
        {
            var session = _browser.EnsureAsync(Id, hnrUri.ToString(), CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            if (session?.Authenticated == true)
            {
                trace.Line("PrivateHD browser session is authenticated");
                return new HnrSessionResult { Success = true, Mode = "browser" };
            }

            var error = "PrivateHD browser login is required";
            trace.Session.Error = error;
            trace.Line(error);
            return new HnrSessionResult { Success = false, Mode = "browser", Error = error };
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException || ex is OperationCanceledException)
        {
            var error = "PrivateHD browser session is unavailable";
            trace.Session.Error = error;
            trace.Line(error);
            return new HnrSessionResult { Success = false, Mode = "browser", Error = error };
        }
    }

    public override HnrListResult FetchList(HnrPluginInstance settings, HnrDebugTrace trace)
    {
        if (!BrowserMode(settings))
        {
            return base.FetchList(settings, trace);
        }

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

        var htmlParts = new List<string>();
        var currentUrl = hnrUri.ToString();
        var pagesFetched = 0;
        while (!string.IsNullOrWhiteSpace(currentUrl) && pagesFetched < 10)
        {
            try
            {
                var html = _browser.FetchHtmlAsync(Id, currentUrl, CancellationToken.None)
                    .GetAwaiter()
                    .GetResult();
                pagesFetched++;
                if (string.IsNullOrWhiteSpace(html))
                {
                    var error = "PrivateHD browser returned an empty H&R page";
                    trace.Line(error);
                    return new HnrListResult { Success = false, Error = error, PagesFetched = pagesFetched, DefaultClearanceRule = DefaultClearanceRule };
                }

                htmlParts.Add(html);
                currentUrl = GetNextPageUrl(html, currentUrl);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException || ex is OperationCanceledException)
            {
                var error = "PrivateHD browser could not fetch the H&R page";
                trace.Line(error);
                return new HnrListResult { Success = false, Error = error, PagesFetched = pagesFetched, DefaultClearanceRule = DefaultClearanceRule };
            }
        }

        return BuildListResult(settings, trace, htmlParts, pagesFetched);
    }

    public override byte[] DownloadTorrent(HnrPluginInstance settings, HnrRow row, HnrDebugTrace trace)
    {
        if (!BrowserMode(settings))
        {
            return base.DownloadTorrent(settings, row, trace);
        }

        trace ??= new HnrDebugTrace();
        if (row == null || string.IsNullOrWhiteSpace(row.DownloadUrl))
        {
            trace.Line("No download URL on PrivateHD H&R row");
            return null;
        }

        if (!TryResolveUrl(row.DownloadUrl, settings, out var uri, out var error))
        {
            trace.Line(error);
            return null;
        }

        var session = EnsureSession(settings, trace);
        if (!session.Success)
        {
            return null;
        }

        try
        {
            return _browser.DownloadAsync(Id, uri.ToString(), CancellationToken.None)
                .GetAwaiter()
                .GetResult();
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException || ex is OperationCanceledException)
        {
            trace.Line("PrivateHD browser could not download the torrent payload");
            return null;
        }
    }

    private bool BrowserMode(HnrPluginInstance settings)
    {
        return _browser != null &&
               string.Equals(HnrExtraSettings.Get(settings, "browserMode"), "true", StringComparison.OrdinalIgnoreCase);
    }

    protected override string BuildDownloadUrl(string externalId)
    {
        return string.IsNullOrWhiteSpace(externalId) ? null : $"download/torrent/{externalId}.torrent";
    }

    protected override bool UsesAlternativeAuthentication(HnrPluginInstance settings)
    {
        return !string.IsNullOrWhiteSpace(HnrExtraSettings.Get(settings, "pid")) &&
               !string.IsNullOrWhiteSpace(settings?.Username) &&
               !string.IsNullOrWhiteSpace(settings?.Password);
    }

    protected override HnrSessionResult AuthenticateAlternative(HnrPluginInstance settings, HnrDebugTrace trace)
    {
        var authUrl = "https://privatehd.to/api/v1/jackett/auth";
        var body = JsonSerializer.Serialize(new
        {
            username = settings.Username.Trim(),
            password = settings.Password.Trim(),
            pid = HnrExtraSettings.Get(settings, "pid")?.Trim()
        });
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var response = Send(HttpMethod.Post, authUrl, content, trace, out var status);
        trace.Session.HttpStatus = status;

        if (response == null || status < 200 || status >= 300)
        {
            var error = $"PrivateHD PID authentication failed with HTTP {status}";
            trace.Session.Error = error;
            trace.Line(error);
            return new HnrSessionResult { Success = false, Mode = "pid", Error = error, HttpStatus = status };
        }

        try
        {
            using var document = JsonDocument.Parse(response);
            if (!document.RootElement.TryGetProperty("token", out var tokenElement) ||
                tokenElement.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(tokenElement.GetString()))
            {
                var error = "PrivateHD PID authentication returned no bearer token";
                trace.Session.Error = error;
                trace.Line(error);
                return new HnrSessionResult { Success = false, Mode = "pid", Error = error, HttpStatus = status };
            }

            _apiToken = tokenElement.GetString();
            trace.Session.Mode = "pid";
            trace.Line("PrivateHD PID authentication succeeded");
            return new HnrSessionResult { Success = true, Mode = "pid", HttpStatus = status };
        }
        catch (JsonException)
        {
            var error = "PrivateHD PID authentication returned invalid JSON";
            trace.Session.Error = error;
            trace.Line(error);
            return new HnrSessionResult { Success = false, Mode = "pid", Error = error, HttpStatus = status };
        }
    }

    protected override void ConfigureRequest(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(_apiToken) &&
            !string.Equals(request.RequestUri?.AbsolutePath, "/api/v1/jackett/auth", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiToken);
        }
    }

    protected override List<HnrRow> ParseRows(string html, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return new List<HnrRow>();
        }

        var document = HtmlParser.ParseDocument(html);
        var table = FindHistoryTable(document);
        if (table == null)
        {
            throw new InvalidOperationException("Could not find the PrivateHD H&R history table.");
        }

        var headers = ReadHeaders(table);
        var uploadedIndex = FindHeader(headers, "up");
        var downloadedIndex = FindHeader(headers, "down");
        var ratioIndex = FindHeader(headers, "ratio");
        var updatedIndex = FindHeader(headers, "updated");
        var fallbackRequiredSeconds = ReadRequiredHours(settings) * 3600;
        var requiredRatio = ReadRequiredRatio(settings);
        var rows = new List<HnrRow>();

        foreach (var tr in table.QuerySelectorAll("tbody tr"))
        {
            var hnrElement = tr.QuerySelector("[data-hnr]");
            if (hnrElement == null)
            {
                continue;
            }

            var torrentLink = tr.QuerySelector("a.torrent-filename") ?? tr.QuerySelector("a[href*='/torrent/']");
            if (torrentLink == null)
            {
                trace?.Parse.Warnings.Add("PrivateHD H&R row has no torrent details link");
                continue;
            }

            var detailsUrl = torrentLink.GetAttribute("href");
            var externalId = ExtractTorrentId(detailsUrl);
            var name = torrentLink.GetAttribute("title");
            name = string.IsNullOrWhiteSpace(name) ? VisibleText(torrentLink) : name.Trim();
            var downloadUrl = tr.QuerySelector("a.torrent-download-icon[href]")?.GetAttribute("href");
            downloadUrl ??= tr.QuerySelector("a[href*='/download/torrent/']")?.GetAttribute("href");
            downloadUrl ??= BuildDownloadUrl(externalId);

            var cells = tr.QuerySelectorAll("td").OfType<IElement>().ToList();
            var hnrCell = hnrElement.ParentElement;
            var seedCell = FindSeedCell(cells, hnrCell);
            var current = ParseDuration(seedCell, trace);
            var required = ParseRequiredDuration(hnrElement, fallbackRequiredSeconds);
            var ratio = ParseRatio(CellAt(cells, ratioIndex));
            var uploaded = ParseBytes(CellAt(cells, uploadedIndex));
            var downloaded = ParseBytes(CellAt(cells, downloadedIndex));
            var updated = ParseDate(CellAt(cells, updatedIndex));

            rows.Add(new HnrRow
            {
                Name = name,
                ExternalId = externalId,
                DetailsUrl = detailsUrl,
                DownloadUrl = downloadUrl,
                CurrentSeedSeconds = current,
                RequiredSeedSeconds = required,
                RemainingSeedSeconds = Math.Max(0, required - current),
                Ratio = ratio,
                UploadedBytes = uploaded,
                DownloadedBytes = downloaded,
                LastActionAt = updated,
                ClearanceRule = requiredRatio > 0
                    ? HnrClearanceRule.TimeOrRatio(required, requiredRatio)
                    : HnrClearanceRule.Time(required)
            });
        }

        trace?.Line($"Parsed {rows.Count} PrivateHD H&R row(s)");
        return rows;
    }

    private static IElement FindHistoryTable(IDocument document)
    {
        return document.QuerySelectorAll("table")
            .OfType<IElement>()
            .FirstOrDefault(table => table.QuerySelector("tbody [data-hnr]") != null || IsHistoryTable(table));
    }

    private static bool IsHistoryTable(IElement table)
    {
        var headers = ReadHeaders(table);
        return FindHeader(headers, "file") >= 0 &&
               headers.Any(header => header.Contains("h&r", StringComparison.OrdinalIgnoreCase) ||
                                     header.Contains("h & r", StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> ReadHeaders(IElement table)
    {
        var row = table.QuerySelector("thead tr") ?? table.QuerySelector("tr");
        return row?.QuerySelectorAll("th,td")
            .Select(VisibleText)
            .ToList() ?? new List<string>();
    }

    private static int FindHeader(IReadOnlyList<string> headers, string value)
    {
        for (var index = 0; index < headers.Count; index++)
        {
            if (headers[index].Equals(value, StringComparison.OrdinalIgnoreCase) ||
                headers[index].Contains(value, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private static IElement FindSeedCell(IReadOnlyList<IElement> cells, IElement hnrCell)
    {
        if (hnrCell == null)
        {
            return null;
        }

        for (var index = 0; index < cells.Count; index++)
        {
            if (ReferenceEquals(cells[index], hnrCell))
            {
                return index > 0 ? cells[index - 1] : null;
            }
        }

        return null;
    }

    private static IElement CellAt(IReadOnlyList<IElement> cells, int index)
    {
        return index >= 0 && index < cells.Count ? cells[index] : null;
    }

    private static string VisibleText(IElement element)
    {
        return element == null ? string.Empty : Regex.Replace(element.TextContent ?? string.Empty, @"\s+", " ").Trim();
    }

    private static string ExtractTorrentId(string url)
    {
        var match = string.IsNullOrWhiteSpace(url) ? null : TorrentId.Match(url);
        return match?.Success == true ? match.Groups["id"].Value : null;
    }

    private static long ParseDuration(IElement element, HnrDebugTrace trace)
    {
        var text = element?.QuerySelector("[title]")?.GetAttribute("title") ?? VisibleText(element);
        if (HnrDurationParser.TryParseDuration(text, out var duration))
        {
            trace?.Line($"parsed PrivateHD seed duration \"{text}\" -> current={duration}");
            return duration;
        }

        return 0;
    }

    private static long ParseRequiredDuration(IElement element, long fallback)
    {
        var text = element?.GetAttribute("title") ?? VisibleText(element);
        return HnrDurationParser.TryParseDuration(text, out var duration) ? duration : fallback;
    }

    private static double? ParseRatio(IElement element)
    {
        var match = Ratio.Match(VisibleText(element));
        return match.Success &&
               double.TryParse(match.Groups["ratio"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio)
            ? ratio
            : null;
    }

    private static long? ParseBytes(IElement element)
    {
        var match = ByteValue.Match(VisibleText(element));
        if (!match.Success ||
            !double.TryParse(match.Groups["value"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        var multiplier = match.Groups["unit"].Value.ToLowerInvariant() switch
        {
            "b" => 1d,
            "kb" => 1000d,
            "kib" => 1024d,
            "mb" => 1000d * 1000,
            "mib" => 1024d * 1024,
            "gb" => 1000d * 1000 * 1000,
            "gib" => 1024d * 1024 * 1024,
            "tb" => 1000d * 1000 * 1000 * 1000,
            "tib" => 1024d * 1024 * 1024 * 1024,
            _ => 1d
        };

        return (long)(value * multiplier);
    }

    private static DateTime? ParseDate(IElement element)
    {
        var value = element?.QuerySelector("[title]")?.GetAttribute("title");
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date.ToUniversalTime()
            : null;
    }

    private static long ReadRequiredHours(HnrPluginInstance settings)
    {
        var value = HnrExtraSettings.Get(settings, "requiredHours");
        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) && hours > 0
            ? hours
            : DefaultRequiredHoursValue;
    }

    private static double ReadRequiredRatio(HnrPluginInstance settings)
    {
        var value = HnrExtraSettings.Get(settings, "requiredRatio");
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) && ratio >= 0
            ? ratio
            : DefaultRequiredRatioValue;
    }
}
