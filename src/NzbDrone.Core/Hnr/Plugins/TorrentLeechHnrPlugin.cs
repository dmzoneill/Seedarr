using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace NzbDrone.Core.Hnr.Plugins;

public class TorrentLeechHnrPlugin : TableHnrPluginBase
{
    public const long DefaultRequiredHoursValue = 240;
    public const double DefaultRequiredRatioValue = 1.0;
    public const string DefaultActiveUrl = "https://www.torrentleech.org/profile/{username}/seeding";

    private static readonly HtmlParser HtmlParser = new();
    private static readonly Regex TorrentId = new(
        @"(?:/torrent/|/t/|/download/)(?<id>\d+)|[?&](?:id|torrentid)=(?<id>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));
    private static readonly Regex SizeToken = new(
        @"(?<value>[\d.,]+)\s*(?<unit>b|kb|kib|mb|mib|gb|gib|tb|tib)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));
    private static readonly Regex ExtraWhitespace = new(
        @"\s+",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    public override string Id => "torrentleech";

    public override string DisplayName => "TorrentLeech";

    public override IReadOnlyList<string> Hosts => new[]
    {
        "torrentleech.org",
        "www.torrentleech.org",
        "tracker.torrentleech.org"
    };

    public override string DefaultHnrUrl => "https://www.torrentleech.org/profile/{username}/hnr";

    public override HnrClearanceRule DefaultClearanceRule =>
        HnrClearanceRule.TimeOrRatio(DefaultRequiredHoursValue * 3600, DefaultRequiredRatioValue);

    public override IReadOnlyList<HnrSettingsField> ExtraSettingsSchema => new[]
    {
        HnrSettingsField.String(
            "profileUsername",
            "Profile username",
            "TorrentLeech profile username used to resolve {username} in the H&R and seeding URLs."),
        HnrSettingsField.String(
            "hnrUrl",
            "H&R URL",
            "TorrentLeech H&R page. The default route is /profile/{username}/hnr.",
            DefaultHnrUrl),
        HnrSettingsField.String(
            "activeUrl",
            "Active torrents URL",
            "TorrentLeech seeding page used to determine which tracked torrents are no longer in H&R.",
            DefaultActiveUrl),
        HnrSettingsField.Number(
            "requiredHours",
            "Required seed hours",
            "Fallback requirement used when the H&R page does not include a required time.",
            DefaultRequiredHoursValue.ToString(CultureInfo.InvariantCulture)),
        HnrSettingsField.Number(
            "requiredRatio",
            "Required ratio",
            "Fallback ratio requirement. Set 0 to use seed time only.",
            DefaultRequiredRatioValue.ToString("0.0", CultureInfo.InvariantCulture)),
        HnrSettingsField.Boolean(
            "deleteClearedTorrents",
            "Delete cleared torrents from Seedarr",
            "When enabled, matched torrents marked Requirement met are removed from Seedarr. This is off by default.",
            false),
        HnrSettingsField.Boolean(
            "matchByExternalId",
            "Match by TorrentLeech tracker ID",
            "Use the tracker torrent ID saved with an existing HnR obligation as a valid local match.",
            true),
        HnrSettingsField.Boolean(
            "matchByInfoHash",
            "Match by info hash",
            "Use a matching torrent info hash as a valid local match when the tracker provides one.",
            true),
        HnrSettingsField.Boolean(
            "matchByName",
            "Match by torrent name",
            "Treat one exact normalized torrent-name match as valid for cleanup. Enable only if name matching is acceptable for your library.",
            false)
    };

    public override IReadOnlyList<HnrListColumn> ListColumns => new[]
    {
        HnrListColumn.From("name", "Torrent"),
        HnrListColumn.From("current", "Seeded"),
        HnrListColumn.From("required", "Required"),
        HnrListColumn.From("remaining", "Remaining"),
        HnrListColumn.From("ratio", "Ratio")
    };

    protected override long DefaultRequiredHours => DefaultRequiredHoursValue;

    protected override double DefaultRequiredRatio => DefaultRequiredRatioValue;

    protected override string DefaultPageDescription =>
        "TorrentLeech H&R page. Username/password login or a saved cookie is supported.";

    protected override HnrLoginForm GetLoginForm(HnrPluginInstance settings)
    {
        return new HnrLoginForm
        {
            Url = "https://www.torrentleech.org/user/account/login/",
            UsernameField = "username",
            PasswordField = "password"
        };
    }

    protected override string DefaultHnrPath => DefaultHnrUrl;

    protected override string RequiredHoursDescription =>
        "TorrentLeech's H&R page currently describes a 240-hour requirement. Override this if your account class differs.";

    protected override string RequiredRatioDescription =>
        "TorrentLeech can clear H&R at a 1.0 ratio. Set 0 to use seed time only.";

    protected override string ResolveHnrUrl(HnrPluginInstance settings)
    {
        var configured = HnrExtraSettings.Get(settings, "hnrUrl");
        var url = string.IsNullOrWhiteSpace(configured) ? DefaultHnrUrl : configured;
        return ResolveProfileUrl(url, settings);
    }

    public override HnrCleanupResult FetchCleanupList(HnrPluginInstance settings, HnrDebugTrace trace)
    {
        trace ??= new HnrDebugTrace();
        var session = EnsureSession(settings, trace);
        if (!session.Success)
        {
            return new HnrCleanupResult { Success = false, Error = session.Error };
        }

        var configured = HnrExtraSettings.Get(settings, "activeUrl");
        var activeUrl = ResolveProfileUrl(
            string.IsNullOrWhiteSpace(configured) ? DefaultActiveUrl : configured,
            settings);
        if (!TryResolveUrl(activeUrl, settings, out var uri, out var error))
        {
            trace.Line(error);
            return new HnrCleanupResult { Success = false, Error = error };
        }

        var html = GetHtml(uri.ToString(), trace, out var status);
        if (string.IsNullOrWhiteSpace(html) || status >= 400)
        {
            var message = $"TorrentLeech seeding page returned HTTP {status}.";
            trace.Line(message);
            return new HnrCleanupResult { Success = false, Error = message };
        }

        try
        {
            var rows = ParseSeedingRows(html, settings, trace);
            trace.Line($"Parsed {rows.Count} TorrentLeech seeding row(s) for cleanup");
            return new HnrCleanupResult { Success = true, Rows = rows };
        }
        catch (Exception ex)
        {
            trace.Line("Could not parse TorrentLeech seeding page: " + ex.Message);
            return new HnrCleanupResult { Success = false, Error = ex.Message };
        }
    }

    public override byte[] DownloadTorrent(HnrPluginInstance settings, HnrRow row, HnrDebugTrace trace)
    {
        trace ??= new HnrDebugTrace();
        if (row == null)
        {
            trace.Line("No TorrentLeech HnR row to download");
            return null;
        }

        var session = EnsureSession(settings, trace);
        if (!session.Success)
        {
            return null;
        }

        var downloadUrl = ResolveDetailsDownloadUrl(settings, row, trace);
        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            trace.Line("TorrentLeech HnR row has no details-page download button");
            return null;
        }

        if (!TryResolveUrl(downloadUrl, settings, out var uri, out var error))
        {
            trace.Line(error);
            return null;
        }

        var bytes = GetBytes(uri.ToString(), trace, out var status);
        if (bytes == null || bytes.Length == 0)
        {
            trace.Line($"TorrentLeech download returned HTTP {status} with no body");
            return null;
        }

        if (!LooksLikeTorrentFile(bytes))
        {
            trace.Line("TorrentLeech download did not return a .torrent file");
            return null;
        }

        row.DownloadUrl = downloadUrl;
        trace.Line($"Downloaded TorrentLeech .torrent from {uri.AbsolutePath}");
        return bytes;
    }

    protected override List<HnrRow> ParseRows(string html, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        if (LooksLikeLoginPage(html))
        {
            throw new InvalidOperationException("TorrentLeech returned the login page. Check the username and password.");
        }

        var document = HtmlParser.ParseDocument(html ?? string.Empty);
        var table = document.QuerySelector("#harsTable") as IElement;
        if (table == null)
        {
            if (LooksLikeEmptyHnrPage(document))
            {
                return new List<HnrRow>();
            }

            return base.ParseRows(html, settings, trace);
        }

        var headers = ReadHeaders(table);
        var nameIndex = FindHeader(headers, "torrent", "name");
        var downloadedIndex = FindHeader(headers, "downloaded");
        var uploadedIndex = FindHeader(headers, "uploaded");
        var ratioIndex = FindHeader(headers, "ratio");
        var seedIndex = FindHeader(headers, "seeding time", "seed time");
        var requiredSeconds = ReadRequiredHours(settings) * 3600;
        var requiredRatio = ReadRequiredRatio(settings);
        var rows = new List<HnrRow>();

        foreach (var row in table.QuerySelectorAll("tbody tr, tr"))
        {
            var cells = row.QuerySelectorAll("td").OfType<IElement>().ToList();
            if (cells.Count == 0)
            {
                continue;
            }

            var nameCell = CellAt(cells, nameIndex) ?? cells[0];
            var titleLink = nameCell.QuerySelector("a.torrent_name, a[href*='/torrent/'], a[href*='/t/']");
            var name = NormalizeName(titleLink?.GetAttribute("data-sort") ?? nameCell.GetAttribute("data-sort") ?? titleLink?.TextContent ?? VisibleText(nameCell));
            if (string.IsNullOrWhiteSpace(name) || name.Equals("Torrent", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var detailsUrl = titleLink?.GetAttribute("href");
            var externalId = ExtractTorrentId(titleLink?.GetAttribute("id"), detailsUrl);
            if (string.IsNullOrWhiteSpace(externalId) && long.TryParse(name, out _))
            {
                externalId = name;
            }

            var downloadLink = row.QuerySelector("a#detailsDownloadButton[href], a[href*='/download/'], a[href$='.torrent']");
            var current = ParseSeconds(CellAt(cells, seedIndex), trace);
            var ratio = ParseRatio(VisibleText(CellAt(cells, ratioIndex)));
            var uploaded = ParseSize(VisibleText(CellAt(cells, uploadedIndex)));
            var downloaded = ParseSize(VisibleText(CellAt(cells, downloadedIndex)));
            rows.Add(new HnrRow
            {
                Name = name,
                ExternalId = externalId,
                DetailsUrl = detailsUrl,
                DownloadUrl = downloadLink?.GetAttribute("href"),
                CurrentSeedSeconds = current,
                RequiredSeedSeconds = requiredSeconds,
                RemainingSeedSeconds = Math.Max(0, requiredSeconds - current),
                Ratio = ratio,
                UploadedBytes = uploaded,
                DownloadedBytes = downloaded,
                ClearanceRule = requiredRatio > 0
                    ? HnrClearanceRule.TimeOrRatio(requiredSeconds, requiredRatio)
                    : HnrClearanceRule.Time(requiredSeconds)
            });
        }

        return rows;
    }

    protected override string GetNextPageUrl(string html, string currentUrl)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var document = HtmlParser.ParseDocument(html);
        foreach (var link in document.QuerySelectorAll("a[href]"))
        {
            var text = VisibleText(link);
            var rel = link.GetAttribute("rel") ?? string.Empty;
            if (!text.Contains("next", StringComparison.OrdinalIgnoreCase) &&
                !rel.Contains("next", StringComparison.OrdinalIgnoreCase) &&
                text != ">>" &&
                text != "›")
            {
                continue;
            }

            var href = link.GetAttribute("href");
            if (string.IsNullOrWhiteSpace(href) || href == "#")
            {
                return null;
            }

            if (Uri.TryCreate(currentUrl, UriKind.Absolute, out var current) &&
                Uri.TryCreate(current, href, out var next) &&
                !string.Equals(current.ToString(), next.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                return next.ToString();
            }

            return href;
        }

        return null;
    }

    protected static List<HnrCleanupRow> ParseSeedingRows(string html, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        if (LooksLikeLoginPage(html))
        {
            throw new InvalidOperationException("TorrentLeech returned the login page for the seeding page.");
        }

        var document = HtmlParser.ParseDocument(html ?? string.Empty);
        var table = document.QuerySelector("#profile-seedingTable") as IElement;
        if (table == null)
        {
            throw new InvalidOperationException("Could not find the TorrentLeech seeding table.");
        }

        var headers = ReadHeaders(table);
        var nameIndex = FindHeader(headers, "name", "torrent");
        var ratioIndex = FindHeader(headers, "rto", "ratio");
        var seedIndex = FindHeader(headers, "s.t.", "seeding time", "seed time");
        var hnrIndex = FindHeader(headers, "hnr", "hit and run");
        var requiredSeconds = ReadRequiredHours(settings) * 3600;
        var requiredRatio = ReadRequiredRatio(settings);
        var rows = new List<HnrCleanupRow>();

        foreach (var row in table.QuerySelectorAll("tbody tr, tr"))
        {
            var cells = row.QuerySelectorAll("td").OfType<IElement>().ToList();
            if (cells.Count == 0)
            {
                continue;
            }

            var nameCell = CellAt(cells, nameIndex) ?? cells[0];
            var titleLink = nameCell.QuerySelector("a.torrent_name, a[href*='/torrent/'], a[href*='/t/']");
            var name = NormalizeName(nameCell.GetAttribute("data-sort") ?? titleLink?.TextContent ?? VisibleText(nameCell));
            if (string.IsNullOrWhiteSpace(name) || name.Equals("Name", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var detailsUrl = titleLink?.GetAttribute("href");
            var externalId = ExtractTorrentId(titleLink?.GetAttribute("id"), detailsUrl);
            var current = ParseSeconds(CellAt(cells, seedIndex), trace);
            var ratio = ParseRatio(VisibleText(CellAt(cells, ratioIndex)));
            var hnrStatus = VisibleText(CellAt(cells, hnrIndex));
            var isHnr = hnrStatus.Equals("Yes", StringComparison.OrdinalIgnoreCase);
            var requirementMet = !isHnr ||
                                current >= requiredSeconds ||
                                ratio.GetValueOrDefault() >= requiredRatio;
            rows.Add(new HnrCleanupRow
            {
                ExternalId = externalId,
                Name = name,
                DetailsUrl = detailsUrl,
                Status = hnrStatus,
                RequirementLabel = isHnr ? "H&R" : "Not in H&R",
                RequirementMet = requirementMet,
                CurrentSeedSeconds = current,
                RequiredSeedSeconds = requiredSeconds,
                RemainingSeedSeconds = Math.Max(0, requiredSeconds - current),
                RatioTarget = requiredRatio,
                RatioCurrent = ratio
            });
        }

        return rows;
    }

    private static string ResolveProfileUrl(string url, HnrPluginInstance settings)
    {
        var username = HnrExtraSettings.Get(settings, "profileUsername");
        if (string.IsNullOrWhiteSpace(username))
        {
            username = settings?.Username;
        }

        return string.IsNullOrWhiteSpace(username)
            ? url
            : url.Replace("{username}", Uri.EscapeDataString(username), StringComparison.OrdinalIgnoreCase);
    }

    private string ResolveDetailsDownloadUrl(HnrPluginInstance settings, HnrRow row, HnrDebugTrace trace)
    {
        if (string.IsNullOrWhiteSpace(row.DetailsUrl))
        {
            return row.DownloadUrl;
        }

        if (!TryResolveUrl(row.DetailsUrl, settings, out var detailsUri, out var error))
        {
            trace.Line(error);
            return null;
        }

        var html = GetHtml(detailsUri.ToString(), trace, out var status);
        if (string.IsNullOrWhiteSpace(html) || status >= 400)
        {
            trace.Line($"TorrentLeech details page returned HTTP {status}");
            return null;
        }

        var document = HtmlParser.ParseDocument(html);
        var link = document.QuerySelector("#detailsDownloadButton[href], a[href*='/download/'][href$='.torrent']");
        return link?.GetAttribute("href") ?? row.DownloadUrl;
    }

    private static bool LooksLikeTorrentFile(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 3 || bytes[0] != (byte)'d')
        {
            return false;
        }

        var previewLength = Math.Min(bytes.Length, 4096);
        var preview = System.Text.Encoding.ASCII.GetString(bytes, 0, previewLength);
        return preview.Contains("4:info", StringComparison.Ordinal) ||
                preview.Contains("8:announce", StringComparison.Ordinal);
    }

    private static bool LooksLikeLoginPage(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return false;
        }

        var document = HtmlParser.ParseDocument(html);
        return document.QuerySelector("form[name='login-form'], form[action*='/user/account/login']") != null &&
                document.QuerySelector(".navbar.tl.loggedin") == null;
    }

    private static bool LooksLikeEmptyHnrPage(IDocument document)
    {
        var text = VisibleText(document.DocumentElement);
        return text.Contains("You currently have 0 HnR torrents", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("No H&R", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> ReadHeaders(IElement table)
    {
        var row = table.QuerySelector("thead tr") ?? table.QuerySelector("tr");
        return row?.QuerySelectorAll("th,td").OfType<IElement>().Select(VisibleText).ToList() ?? new List<string>();
    }

    private static int FindHeader(IReadOnlyList<string> headers, params string[] fragments)
    {
        for (var index = 0; index < headers.Count; index++)
        {
            if (fragments.Any(fragment => headers[index].Contains(fragment, StringComparison.OrdinalIgnoreCase)))
            {
                return index;
            }
        }

        return -1;
    }

    private static IElement CellAt(IReadOnlyList<IElement> cells, int index)
    {
        return index >= 0 && index < cells.Count ? cells[index] : null;
    }

    private static string VisibleText(IElement element)
    {
        return element == null ? string.Empty : ExtraWhitespace.Replace(element.TextContent ?? string.Empty, " ").Trim();
    }

    private static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        var normalized = ExtraWhitespace.Replace(name.Trim(), " ");
        return normalized.EndsWith(" FL", StringComparison.OrdinalIgnoreCase)
            ? normalized[..^3].TrimEnd()
            : normalized;
    }

    private static long ParseSeconds(IElement cell, HnrDebugTrace trace)
    {
        var raw = cell?.GetAttribute("data-sort");
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
        {
            trace?.Line($"parsed TorrentLeech seed time \"{VisibleText(cell)}\" -> current={seconds}");
            return seconds;
        }

        return HnrDurationParser.TryParseDuration(VisibleText(cell), out seconds) ? seconds : 0;
    }

    private static double? ParseRatio(string text)
    {
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) ? ratio : null;
    }

    private static long? ParseSize(string text)
    {
        var match = SizeToken.Match(text ?? string.Empty);
        if (!match.Success ||
            !double.TryParse(match.Groups["value"].Value.Replace(",", string.Empty, StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        var multiplier = match.Groups["unit"].Value.ToLowerInvariant() switch
        {
            "b" or "bytes" => 1d,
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

    private static string ExtractTorrentId(params string[] values)
    {
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (Regex.IsMatch(value, "^\\d+$"))
            {
                return value;
            }

            var match = TorrentId.Match(value);
            if (match.Success)
            {
                return match.Groups["id"].Value;
            }
        }

        return null;
    }

    private static long ReadRequiredHours(HnrPluginInstance settings)
    {
        var raw = HnrExtraSettings.Get(settings, "requiredHours");
        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) && hours > 0
            ? hours
            : DefaultRequiredHoursValue;
    }

    private static double ReadRequiredRatio(HnrPluginInstance settings)
    {
        var raw = HnrExtraSettings.Get(settings, "requiredRatio");
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) && ratio >= 0
            ? ratio
            : DefaultRequiredRatioValue;
    }
}
