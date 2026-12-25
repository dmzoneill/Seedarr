using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace NzbDrone.Core.Hnr.Plugins;

public class PrivateHdHnrPlugin : TableHnrPluginBase, IHnrRelaySnapshotPlugin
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

    private string _apiToken;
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

    public HnrListResult ImportRelaySnapshot(HnrBrowserRelaySnapshot snapshot, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        var rows = snapshot?.Rows ?? new List<HnrRow>();
        return new HnrListResult
        {
            Success = true,
            Rows = rows,
            PagesFetched = 1,
            DefaultClearanceRule = DefaultClearanceRule
        };
    }

    public HnrCleanupResult ImportRelayCleanup(HnrBrowserRelaySnapshot snapshot, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        var rows = new List<HnrCleanupRow>();
        if (snapshot?.CleanupRows != null)
        {
            rows.AddRange(snapshot.CleanupRows);
        }

        if (snapshot?.ActiveRows != null)
        {
            rows.AddRange(snapshot.ActiveRows);
        }

        return new HnrCleanupResult { Success = true, Rows = rows };
    }

    public HnrBrowserRelaySnapshot ParseRelayPage(string pageType, string html, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        if (string.Equals(pageType, "hnr", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(pageType))
        {
            return new HnrBrowserRelaySnapshot
            {
                CapturedAt = DateTime.UtcNow,
                Rows = ParseRows(html, settings, trace)
            };
        }

        if (string.Equals(pageType, "active", StringComparison.OrdinalIgnoreCase))
        {
            return new HnrBrowserRelaySnapshot
            {
                CapturedAt = DateTime.UtcNow,
                ActiveRows = ParseActiveRows(html, settings, trace)
            };
        }

        throw new InvalidOperationException($"Unsupported PrivateHD relay page type: {pageType}");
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

    private static List<HnrCleanupRow> ParseActiveRows(string html, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return new List<HnrCleanupRow>();
        }

        var document = HtmlParser.ParseDocument(html);
        var result = new List<HnrCleanupRow>();
        var requiredRatio = ReadRequiredRatio(settings);

        foreach (var table in document.QuerySelectorAll("table").OfType<IElement>())
        {
            var headers = ReadHeaders(table);
            var nameIndex = FindHeader(headers, "torrent", "file", "name");
            var statusIndex = FindHeader(headers, "status", "state");
            var seedIndex = FindHeader(headers, "seed", "seeding", "time");
            var requiredIndex = FindHeader(headers, "required", "target", "remain");
            var ratioIndex = FindHeader(headers, "ratio");
            if (nameIndex < 0 && statusIndex < 0 && seedIndex < 0 && ratioIndex < 0)
            {
                continue;
            }

            foreach (var tr in table.QuerySelectorAll("tbody tr, tr").OfType<IElement>())
            {
                var cells = tr.QuerySelectorAll("td").OfType<IElement>().ToList();
                if (cells.Count == 0)
                {
                    continue;
                }

                var torrentLink = tr.QuerySelector("a[href*='/torrent/']") ?? tr.QuerySelector("a[href*='/t/']");
                var nameCell = CellAt(cells, nameIndex) ?? torrentLink?.ParentElement ?? cells[0];
                var name = torrentLink?.GetAttribute("title");
                name = string.IsNullOrWhiteSpace(name) ? VisibleText(nameCell) : name.Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var detailsUrl = torrentLink?.GetAttribute("href");
                var externalId = ExtractTorrentId(detailsUrl);
                var status = VisibleText(CellAt(cells, statusIndex));
                var current = ParseDuration(CellAt(cells, seedIndex), trace);
                var required = ParseDuration(CellAt(cells, requiredIndex), trace);
                var ratio = ParseRatio(CellAt(cells, ratioIndex));
                var remainingText = VisibleText(CellAt(cells, requiredIndex));
                var requirementMet = status.Contains("met", StringComparison.OrdinalIgnoreCase) ||
                    status.Contains("complete", StringComparison.OrdinalIgnoreCase) ||
                    status.Contains("cleared", StringComparison.OrdinalIgnoreCase) ||
                    (required > 0 && current >= required) ||
                    (ratio.HasValue && requiredRatio > 0 && ratio.Value >= requiredRatio);

                var infoHash = tr.GetAttribute("data-infohash") ??
                    tr.GetAttribute("data-info-hash") ??
                    tr.GetAttribute("data-hash");
                result.Add(new HnrCleanupRow
                {
                    ExternalId = externalId,
                    Name = name,
                    InfoHash = infoHash,
                    DetailsUrl = detailsUrl,
                    Status = string.IsNullOrWhiteSpace(status) ? remainingText : status,
                    RequirementLabel = remainingText,
                    RequirementMet = requirementMet,
                    CurrentSeedSeconds = current > 0 ? current : null,
                    RequiredSeedSeconds = required > 0 ? required : null,
                    RemainingSeedSeconds = required > current && required > 0 ? required - current : 0,
                    RatioCurrent = ratio,
                    RatioTarget = requiredRatio > 0 ? requiredRatio : null
                });
            }
        }

        trace?.Line($"Parsed {result.Count} PrivateHD active relay row(s)");
        return result;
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

    private static int FindHeader(IReadOnlyList<string> headers, params string[] values)
    {
        for (var index = 0; index < headers.Count; index++)
        {
            if (values.Any(value => headers[index].Equals(value, StringComparison.OrdinalIgnoreCase) ||
                headers[index].Contains(value, StringComparison.OrdinalIgnoreCase)))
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
