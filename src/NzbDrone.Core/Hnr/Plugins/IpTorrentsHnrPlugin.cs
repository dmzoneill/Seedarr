using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace NzbDrone.Core.Hnr.Plugins;

public class IpTorrentsHnrPlugin : HnrPluginBase
{
    public const long DefaultRequiredHours = 336;
    public const double DefaultRequiredRatio = 1.0;
    public const string DefaultActiveUrl = "https://www.iptorrents.com/peers";

    private static readonly HtmlParser HtmlParser = new();
    private static readonly Regex TorrentIdPath = new(
        @"(?:/t/|/download\.php/)(?<id>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex TorrentIdQuery = new(
        @"[?&]id=(?<id>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex LineId = new(
        @"^line(?<id>\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex ExtraWhitespace = new(
        @"\s+",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex Parenthetical = new(
        @"\s*\([^)]*\)",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex NamedDownloadPath = new(
        @"/download\.php/(?<id>\d+)/(?<file>[^/?#]+\.torrent)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex SizeToken = new(
        @"^(?<value>[\d.]+)\s*(?<unit>bytes?|b|kb|kib|mb|mib|gb|gib|tb|tib)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex PageCount = new(
        @"Page\s+\d+\s+of\s+(?<pages>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex PageQuery = new(
        @"(?:^|&)p=(?<page>\d+)(?:&|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private const int MaxActivePages = 100;

    public override string Id => "iptorrents";

    public override string DisplayName => "IPTorrents";

    public override IReadOnlyList<string> Hosts => new[]
    {
        "routing.bgp.technology",
        "ssl.empirehost.me",
        "localhost.stackoverflow.tec",
        "localhost.stackoverflow.tech",
        "iptorrents.com"
    };

    public override string DefaultHnrUrl => "https://www.iptorrents.com/seeding_required.php";

    public override HnrClearanceRule DefaultClearanceRule =>
        HnrClearanceRule.TimeOrRatio(DefaultRequiredHours * 3600, DefaultRequiredRatio);

    public override IReadOnlyList<HnrSettingsField> ExtraSettingsSchema => new[]
    {
        HnrSettingsField.String(
            "hnrUrl",
            "H&R URL",
            "IPTorrents seeding required page. Cookie auth is required.",
            DefaultHnrUrl),
        HnrSettingsField.Number(
            "requiredHours",
            "Required seed hours",
            "Used when the page does not include a required time. IPTorrents is 14 days (336 hours).",
            DefaultRequiredHours.ToString(CultureInfo.InvariantCulture)),
        HnrSettingsField.Number(
            "requiredRatio",
            "Required ratio",
            "IPTorrents also clears a row at 1.0 ratio. Set 0 to use time only.",
            DefaultRequiredRatio.ToString("0.0", CultureInfo.InvariantCulture)),
        HnrSettingsField.String(
            "activeUrl",
            "Active torrents URL",
            "IPTorrents peers page used to find torrents whose requirement is met.",
            DefaultActiveUrl),
        HnrSettingsField.Boolean(
            "deleteClearedTorrents",
            "Delete cleared torrents from Seedarr",
            "When enabled, matched torrents marked Requirement met are removed from Seedarr. This is off by default.",
            false),
        HnrSettingsField.Boolean(
            "matchByExternalId",
            "Match by IPTorrents tracker ID",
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
        HnrListColumn.From("current", "Seeding Time"),
        HnrListColumn.From("remaining", "Remaining"),
        HnrListColumn.From("ratio", "Ratio"),
        HnrListColumn.From("lastAction", "Last action")
    };

    public override byte[] DownloadTorrent(HnrPluginInstance settings, HnrRow row, HnrDebugTrace trace)
    {
        trace ??= new HnrDebugTrace();
        if (row == null)
        {
            trace.Line("No HnR row to download");
            return null;
        }

        var session = EnsureSession(settings, trace);
        if (!session.Success)
        {
            return null;
        }

        var downloadUrl = ResolveNamedDownloadUrl(settings, row, trace);
        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            trace.Line("Could not resolve an IPTorrents download.php/{id}/{name}.torrent URL");
            return null;
        }

        row.DownloadUrl = downloadUrl;
        if (!TryResolveUrl(downloadUrl, settings, out var uri, out var error))
        {
            trace.Line(error);
            return null;
        }

        var bytes = GetBytes(uri.ToString(), trace, out var status);
        if (bytes == null || bytes.Length == 0)
        {
            trace.Line($"IPTorrents download returned HTTP {status} with no body");
            return null;
        }

        if (!LooksLikeTorrentFile(bytes))
        {
            trace.Line("IPTorrents download did not return a .torrent file. The torrent page URL needs the filename, not only the id.");
            return null;
        }

        trace.Line($"Downloaded .torrent from {uri.AbsolutePath}");
        return bytes;
    }

    public override HnrCleanupResult FetchCleanupList(HnrPluginInstance settings, HnrDebugTrace trace)
    {
        trace ??= new HnrDebugTrace();
        var session = EnsureSession(settings, trace);
        if (!session.Success)
        {
            return new HnrCleanupResult { Success = false, Error = session.Error };
        }

        var configuredUrl = HnrExtraSettings.Get(settings, "activeUrl");
        var activeUrl = string.IsNullOrWhiteSpace(configuredUrl) ? DefaultActiveUrl : configuredUrl;
        if (!TryResolveUrl(activeUrl, settings, out var uri, out var error))
        {
            trace.Line(error);
            return new HnrCleanupResult { Success = false, Error = error };
        }

        try
        {
            var firstUrl = BuildActivePageUrl(uri, 1);
            var firstHtml = GetHtml(firstUrl, trace, out var firstStatus);
            if (string.IsNullOrWhiteSpace(firstHtml) || firstStatus >= 400)
            {
                var message = $"IPTorrents active torrents page returned HTTP {firstStatus} for page 1.";
                trace.Line(message);
                return new HnrCleanupResult { Success = false, Error = message };
            }

            if (LooksLikeLoginPage(firstHtml))
            {
                const string message = "IPTorrents returned the login page for the active torrents list. Paste a fresh site cookie.";
                trace.Line(message);
                return new HnrCleanupResult { Success = false, Error = message };
            }

            var lastPage = ParseLastActivePage(firstHtml, uri);
            if (lastPage > MaxActivePages)
            {
                var message = $"IPTorrents active torrents page reported too many pages ({lastPage}).";
                trace.Line(message);
                return new HnrCleanupResult { Success = false, Error = message };
            }

            var rowsById = new Dictionary<string, HnrCleanupRow>(StringComparer.OrdinalIgnoreCase);
            AddCleanupRows(rowsById, ParseCleanupRows(firstHtml, trace));
            trace.Line($"IPTorrents active list has {lastPage} page(s)");

            for (var page = 2; page <= lastPage; page++)
            {
                var pageUrl = BuildActivePageUrl(uri, page);
                var pageHtml = GetHtml(pageUrl, trace, out var pageStatus);
                if (string.IsNullOrWhiteSpace(pageHtml) || pageStatus >= 400)
                {
                    var message = $"IPTorrents active torrents page returned HTTP {pageStatus} for page {page}.";
                    trace.Line(message);
                    return new HnrCleanupResult { Success = false, Error = message };
                }

                if (LooksLikeLoginPage(pageHtml))
                {
                    var message = $"IPTorrents returned the login page for active torrents page {page}.";
                    trace.Line(message);
                    return new HnrCleanupResult { Success = false, Error = message };
                }

                AddCleanupRows(rowsById, ParseCleanupRows(pageHtml, trace));
                trace.Line($"Parsed active IPTorrents page {page}/{lastPage}");
            }

            var rows = rowsById.Values.ToList();
            trace.Line($"Parsed {rows.Count} active IPTorrents row(s) across {lastPage} page(s)");
            return new HnrCleanupResult { Success = true, Rows = rows };
        }
        catch (Exception ex)
        {
            trace.Line($"Could not parse IPTorrents active torrents pages: {ex.Message}");
            return new HnrCleanupResult { Success = false, Error = ex.Message };
        }
    }

    protected override List<HnrRow> ParseRows(string html, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        if (LooksLikeLoginPage(html))
        {
            throw new InvalidOperationException("IPTorrents returned the login page. Paste a fresh site cookie.");
        }

        if (string.IsNullOrWhiteSpace(html))
        {
            return new List<HnrRow>();
        }

        var requiredHours = ReadRequiredHours(settings);
        var requiredRatio = ReadRequiredRatio(settings);
        var defaultRequired = requiredHours * 3600;
        var document = HtmlParser.ParseDocument(html);
        var table = FindHnrTable(document);
        if (table == null)
        {
            if (LooksLikeEmptyList(html))
            {
                return new List<HnrRow>();
            }

            throw new InvalidOperationException("Could not find the IPTorrents seeding required table.");
        }

        var headers = ReadHeaderTexts(table);
        var nameIndex = IndexOfHeader(headers, "Torrent", "Name");
        var uploadedIndex = IndexOfHeader(headers, "Uploaded");
        var downloadedIndex = IndexOfHeader(headers, "Downloaded");
        var seedIndex = IndexOfHeader(headers, "Seeding Time", "Seed Time", "Seeded");
        var remainingIndex = IndexOfHeader(headers, "Remain", "Left", "To Go");
        var ratioIndex = IndexOfHeader(headers, "Ratio");
        var lastActionIndex = IndexOfHeader(headers, "Last");

        var rows = new List<HnrRow>();
        foreach (var tr in table.QuerySelectorAll("tr"))
        {
            var cells = tr.QuerySelectorAll("td").OfType<IElement>().ToList();
            if (cells.Count == 0)
            {
                continue;
            }

            if (LooksLikeDisclaimerRow(tr))
            {
                continue;
            }

            var nameCell = CellAt(cells, nameIndex) ?? cells[0];
            var titleLink = nameCell.QuerySelector("a.hv") ??
                            nameCell.QuerySelector("a[href^='/t/']") ??
                            nameCell.QuerySelector("a[href*='/t/']") ??
                            tr.QuerySelector("a[href^='/t/']");
            var name = NormalizeName(titleLink?.TextContent ?? VisibleText(nameCell));
            if (string.IsNullOrWhiteSpace(name) ||
                name.Equals("Torrent", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Name", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var detailsUrl = titleLink?.GetAttribute("href");
            var downloadLink = tr.QuerySelector("a[href*='download.php']");
            var downloadUrl = downloadLink?.GetAttribute("href");
            var seedCell = CellAt(cells, seedIndex);
            var remainingCell = CellAt(cells, remainingIndex);
            var uploadedText = VisibleText(CellAt(cells, uploadedIndex));
            var downloadedText = VisibleText(CellAt(cells, downloadedIndex));
            var ratioText = VisibleText(CellAt(cells, ratioIndex));
            var lastActionText = TipText(seedCell) ??
                TipText(CellAt(cells, lastActionIndex)) ??
                VisibleText(CellAt(cells, lastActionIndex));
            var seedText = VisibleText(seedCell);
            var remainingText = VisibleText(remainingCell);
            var seed = ParseSeedValues(seedText, remainingText, defaultRequired, trace);

            long? uploadedBytes = null;
            long? downloadedBytes = null;
            if (TryParseSize(uploadedText, out var parsedUploaded))
            {
                uploadedBytes = parsedUploaded;
            }

            if (TryParseSize(downloadedText, out var parsedDownloaded))
            {
                downloadedBytes = parsedDownloaded;
            }

            double? ratio = null;
            if (double.TryParse(ratioText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedRatio))
            {
                ratio = parsedRatio;
            }
            else if (uploadedBytes.HasValue && downloadedBytes.HasValue && downloadedBytes.Value > 0)
            {
                ratio = uploadedBytes.Value / (double)downloadedBytes.Value;
            }

            DateTime? lastAction = null;
            if (HnrDurationParser.TryParseLastAction(lastActionText, out var parsedLastAction))
            {
                lastAction = parsedLastAction;
            }

            var formId = tr.QuerySelector("input[name='t']")?.GetAttribute("value") ??
                tr.QuerySelector("form.zap")?.GetAttribute("id");
            var externalId = ExtractTorrentId(downloadUrl, detailsUrl) ??
                ExtractLineId(tr.Id) ??
                NullIfBlank(formId);
            if (string.IsNullOrWhiteSpace(downloadUrl) && !string.IsNullOrWhiteSpace(externalId))
            {
                downloadUrl = BuildDownloadUrl(externalId, name);
            }
            else
            {
                downloadUrl = ToRelativeDownloadUrl(downloadUrl) ?? downloadUrl;
            }

            rows.Add(new HnrRow
            {
                Name = name.Trim(),
                ExternalId = externalId,
                DetailsUrl = detailsUrl,
                DownloadUrl = downloadUrl,
                CurrentSeedSeconds = seed.Current,
                RequiredSeedSeconds = seed.Required,
                RemainingSeedSeconds = seed.Remaining ?? Math.Max(0, (seed.Required ?? 0) - (seed.Current ?? 0)),
                Ratio = ratio,
                UploadedBytes = uploadedBytes,
                DownloadedBytes = downloadedBytes,
                LastActionAt = lastAction,
                ClearanceRule = requiredRatio > 0 && seed.Required.HasValue
                    ? HnrClearanceRule.TimeOrRatio(seed.Required.Value, requiredRatio)
                    : HnrClearanceRule.Time(seed.Required ?? defaultRequired)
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
            var text = (link.TextContent ?? string.Empty).Trim();
            if (!text.Contains("Next", StringComparison.OrdinalIgnoreCase) && text != ">>" && text != ">")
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
                !string.Equals(next.ToString(), current.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                return next.ToString();
            }

            return href;
        }

        return null;
    }

    private readonly record struct ParsedSeedValues(long? Current, long? Required, long? Remaining);

    private static ParsedSeedValues ParseSeedValues(
        string seedText,
        string remainingText,
        long defaultRequired,
        HnrDebugTrace trace)
    {
        if (HnrDurationParser.TryParseCurrentRequired(seedText, out var parsedCurrent, out var parsedRequired))
        {
            var remaining = Math.Max(0, parsedRequired - parsedCurrent);
            trace?.Line(
                $"parsed seed time \"{seedText}\" -> current={parsedCurrent} " +
                $"required={parsedRequired} remaining={remaining}");
            return new ParsedSeedValues(parsedCurrent, parsedRequired, remaining);
        }

        if (HnrDurationParser.TryParseCurrentRequired(remainingText, out parsedCurrent, out parsedRequired))
        {
            var remaining = Math.Max(0, parsedRequired - parsedCurrent);
            trace?.Line(
                $"parsed remaining \"{remainingText}\" -> current={parsedCurrent} " +
                $"required={parsedRequired} remaining={remaining}");
            return new ParsedSeedValues(parsedCurrent, parsedRequired, remaining);
        }

        if (HnrDurationParser.TryParseDuration(remainingText, out var parsedRemaining))
        {
            trace?.Line($"parsed remaining \"{remainingText}\" -> remaining={parsedRemaining}");
            var current = Math.Max(0, defaultRequired - parsedRemaining);
            return new ParsedSeedValues(current, defaultRequired, parsedRemaining);
        }

        if (HnrDurationParser.TryParseDuration(seedText, out var parsedSeeded))
        {
            var remaining = Math.Max(0, defaultRequired - parsedSeeded);
            trace?.Line(
                $"parsed seeding time \"{seedText}\" -> current={parsedSeeded} remaining={remaining}");
            return new ParsedSeedValues(parsedSeeded, defaultRequired, remaining);
        }

        if (!string.IsNullOrWhiteSpace(seedText))
        {
            trace?.Parse.Warnings.Add($"duration regex miss on cell '{seedText}'");
        }
        else if (!string.IsNullOrWhiteSpace(remainingText))
        {
            trace?.Parse.Warnings.Add($"duration regex miss on cell '{remainingText}'");
        }

        return new ParsedSeedValues(null, defaultRequired, null);
    }

    private static IElement FindHnrTable(IDocument document)
    {
        IElement fallback = null;
        foreach (var table in document.QuerySelectorAll("table.t1, table#torrents, table.torrents, table"))
        {
            if (LooksLikeDisclaimerRow(table))
            {
                continue;
            }

            var headers = ReadHeaderTexts(table);
            if (headers.Count == 0)
            {
                continue;
            }

            var hasTorrent = headers.Any(h =>
                h.Contains("Torrent", StringComparison.OrdinalIgnoreCase) ||
                h.Equals("Name", StringComparison.OrdinalIgnoreCase));
            var hasSeedingTime = headers.Any(h =>
                h.Contains("Seeding Time", StringComparison.OrdinalIgnoreCase) ||
                h.Contains("Seed Time", StringComparison.OrdinalIgnoreCase));
            if (hasTorrent && hasSeedingTime)
            {
                return table;
            }

            if (fallback == null && hasTorrent && table.ClassList.Contains("t1"))
            {
                fallback = table;
            }
        }

        return fallback;
    }

    private static List<string> ReadHeaderTexts(IElement table)
    {
        var headerRow = table.QuerySelector("thead tr") ??
                        table.QuerySelector("tr.colhead") ??
                        table.QuerySelector("tr.colhead_dark");
        if (headerRow == null)
        {
            foreach (var tr in table.QuerySelectorAll("tr"))
            {
                if (tr.QuerySelector("th") != null && tr.QuerySelector("td") == null)
                {
                    headerRow = tr;
                    break;
                }
            }
        }

        if (headerRow == null)
        {
            return new List<string>();
        }

        return headerRow.QuerySelectorAll("th, td")
            .Select(c => NormalizeName(c.TextContent) ?? string.Empty)
            .ToList();
    }

    private static int IndexOfHeader(IReadOnlyList<string> headers, params string[] needles)
    {
        for (var i = 0; i < headers.Count; i++)
        {
            var header = headers[i] ?? string.Empty;
            foreach (var needle in needles)
            {
                if (header.Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static IElement CellAt(IReadOnlyList<IElement> cells, int index)
    {
        if (index < 0 || index >= cells.Count)
        {
            return null;
        }

        return cells[index];
    }

    private static string VisibleText(IElement cell)
    {
        if (cell == null)
        {
            return null;
        }

        var clone = cell.Clone() as IElement;
        if (clone == null)
        {
            return NormalizeName(cell.TextContent);
        }

        foreach (var tip in clone.QuerySelectorAll(".tTip"))
        {
            tip.Remove();
        }

        return NormalizeName(clone.TextContent);
    }

    private static string TipText(IElement cell)
    {
        var tip = cell?.QuerySelector(".tTip");
        return tip == null ? null : NormalizeName(tip.TextContent);
    }

    private static bool LooksLikeDisclaimerRow(IElement element)
    {
        var text = element?.TextContent ?? string.Empty;
        return text.Contains("just a record we keep", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Zap it using your bonus points", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        try
        {
            return ExtraWhitespace.Replace(name, " ").Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            return name.Trim();
        }
    }

    private static long ReadRequiredHours(HnrPluginInstance settings)
    {
        var raw = HnrExtraSettings.Get(settings, "requiredHours");
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) && hours > 0)
        {
            return hours;
        }

        return DefaultRequiredHours;
    }

    private static double ReadRequiredRatio(HnrPluginInstance settings)
    {
        var raw = HnrExtraSettings.Get(settings, "requiredRatio");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultRequiredRatio;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) && ratio >= 0)
        {
            return ratio;
        }

        return DefaultRequiredRatio;
    }

    private static string ExtractTorrentId(params string[] urls)
    {
        foreach (var url in urls)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            try
            {
                var pathId = TorrentIdPath.Match(url);
                if (pathId.Success)
                {
                    return pathId.Groups["id"].Value;
                }

                var queryId = TorrentIdQuery.Match(url);
                if (queryId.Success)
                {
                    return queryId.Groups["id"].Value;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }

        return null;
    }

    protected static List<HnrCleanupRow> ParseCleanupRows(string html, HnrDebugTrace trace)
    {
        var document = HtmlParser.ParseDocument(html);
        var rows = new List<HnrCleanupRow>();
        var torrentCells = document.QuerySelectorAll("td[data-label='Torrent'], td.pr-c-torrent")
            .OfType<IElement>()
            .ToList();
        if (torrentCells.Count == 0)
        {
            if (LooksLikeEmptyActiveList(html))
            {
                return rows;
            }

            throw new InvalidOperationException("Could not find the IPTorrents active torrents table.");
        }

        foreach (var torrentCell in torrentCells)
        {
            var row = torrentCell.Closest("tr");
            var titleLink = torrentCell.QuerySelector("a.pr-name") ??
                            torrentCell.QuerySelector("a[href*='/t/']");
            var name = NormalizeName(titleLink?.GetAttribute("title") ?? titleLink?.TextContent);
            var detailsUrl = titleLink?.GetAttribute("href");
            var externalId = ExtractTorrentId(detailsUrl);
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(externalId))
            {
                trace.Line("Skipped an IPTorrents active row without a torrent name or id");
                continue;
            }

            var status = NormalizeName(row?.QuerySelector("td[data-label='Status']")?.TextContent);
            var requirementCell = row?.QuerySelector("td[data-label='Seeding']");
            var requirementLabel = NormalizeRequirementLabel(requirementCell?.TextContent);
            var requirementMet = requirementLabel?.Contains("Requirement met", StringComparison.OrdinalIgnoreCase) == true;

            rows.Add(new HnrCleanupRow
            {
                ExternalId = externalId,
                Name = name,
                DetailsUrl = detailsUrl,
                Status = status,
                RequirementLabel = requirementLabel,
                RequirementMet = requirementMet
            });
        }

        return rows;
    }

    private static string NormalizeRequirementLabel(string label)
    {
        var normalized = NormalizeName(label);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return normalized;
        }

        const string marker = "Requirement met";
        var markerIndex = normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex > 0 && !char.IsWhiteSpace(normalized[markerIndex - 1]))
        {
            normalized = normalized.Insert(markerIndex, " ");
        }

        return normalized;
    }

    protected static int ParseLastActivePage(string html, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return 1;
        }

        var document = HtmlParser.ParseDocument(html);
        var lastPage = 1;
        var pageText = NormalizeName(document.DocumentElement?.TextContent) ?? string.Empty;
        try
        {
            var pageMatch = PageCount.Match(pageText);
            if (pageMatch.Success &&
                int.TryParse(pageMatch.Groups["pages"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pageCount) &&
                pageCount > 0)
            {
                lastPage = pageCount;
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        foreach (var link in document.QuerySelectorAll("nav.pr-pager a[href], a[href*='p=']"))
        {
            if (!Uri.TryCreate(baseUri, link.GetAttribute("href"), out var resolved))
            {
                continue;
            }

            var page = ExtractPageNumber(resolved.Query);
            if (page.HasValue)
            {
                lastPage = Math.Max(lastPage, page.Value);
            }
        }

        return lastPage;
    }

    protected static string BuildActivePageUrl(Uri baseUri, int page)
    {
        if (baseUri == null)
        {
            throw new ArgumentNullException(nameof(baseUri));
        }

        var queryParts = (baseUri.Query ?? string.Empty)
            .TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !part.StartsWith("p=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        queryParts.Add("p=" + page.ToString(CultureInfo.InvariantCulture));

        var builder = new UriBuilder(baseUri)
        {
            Query = string.Join("&", queryParts)
        };
        return builder.Uri.ToString();
    }

    private static int? ExtractPageNumber(string query)
    {
        try
        {
            var match = PageQuery.Match((query ?? string.Empty).TrimStart('?'));
            return match.Success &&
                   int.TryParse(match.Groups["page"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var page) &&
                   page > 0
                ? page
                : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static void AddCleanupRows(Dictionary<string, HnrCleanupRow> rowsById, IEnumerable<HnrCleanupRow> rows)
    {
        foreach (var row in rows ?? Enumerable.Empty<HnrCleanupRow>())
        {
            if (row != null && !string.IsNullOrWhiteSpace(row.ExternalId))
            {
                rowsById[row.ExternalId] = row;
            }
        }
    }

    private static bool LooksLikeEmptyActiveList(string html)
    {
        return html.Contains("0 active torrents", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("No active torrents", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("no torrents are seeding", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractLineId(string rowId)
    {
        if (string.IsNullOrWhiteSpace(rowId))
        {
            return null;
        }

        try
        {
            var match = LineId.Match(rowId);
            return match.Success ? match.Groups["id"].Value : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    protected string ResolveNamedDownloadUrl(HnrPluginInstance settings, HnrRow row, HnrDebugTrace trace)
    {
        var detailsUrl = row.DetailsUrl;
        if (string.IsNullOrWhiteSpace(detailsUrl) && !string.IsNullOrWhiteSpace(row.ExternalId))
        {
            detailsUrl = "/t/" + row.ExternalId;
        }

        if (!string.IsNullOrWhiteSpace(detailsUrl) &&
            TryResolveUrl(detailsUrl, settings, out var detailsUri, out _))
        {
            var html = GetHtml(detailsUri.ToString(), trace, out var status);
            if (!string.IsNullOrEmpty(html) && status < 400)
            {
                var fromPage = ExtractDownloadUrlFromTorrentPage(html, row.ExternalId);
                if (!string.IsNullOrWhiteSpace(fromPage))
                {
                    trace?.Line($"Resolved download URL from torrent page {row.ExternalId}");
                    return fromPage;
                }

                var fileName = ExtractTorrentFileName(html) ?? row.Name;
                if (!string.IsNullOrWhiteSpace(row.ExternalId))
                {
                    var crafted = BuildDownloadUrl(row.ExternalId, fileName);
                    trace?.Line($"Crafted download URL from torrent page name for {row.ExternalId}");
                    return crafted;
                }
            }
            else
            {
                trace?.Line($"Torrent page HTTP {status} for {row.ExternalId}");
            }
        }

        if (HasNamedDownloadPath(row.DownloadUrl))
        {
            return ToRelativeDownloadUrl(row.DownloadUrl) ?? row.DownloadUrl;
        }

        if (!string.IsNullOrWhiteSpace(row.ExternalId))
        {
            return BuildDownloadUrl(row.ExternalId, row.Name);
        }

        return ToRelativeDownloadUrl(row.DownloadUrl) ?? row.DownloadUrl;
    }

    protected static string ExtractDownloadUrlFromTorrentPage(string html, string torrentId)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var document = HtmlParser.ParseDocument(html);
        string fallback = null;
        foreach (var link in document.QuerySelectorAll("a[href*='download.php']"))
        {
            var relative = ToRelativeDownloadUrl(link.GetAttribute("href"));
            if (string.IsNullOrWhiteSpace(relative))
            {
                continue;
            }

            var matchesId = string.IsNullOrWhiteSpace(torrentId) ||
                            relative.Contains("/download.php/" + torrentId, StringComparison.OrdinalIgnoreCase);
            if (matchesId && HasNamedDownloadPath(relative))
            {
                return relative;
            }

            fallback ??= relative;
        }

        try
        {
            foreach (Match match in NamedDownloadPath.Matches(html))
            {
                if (!string.IsNullOrWhiteSpace(torrentId) &&
                    !string.Equals(match.Groups["id"].Value, torrentId, StringComparison.Ordinal))
                {
                    continue;
                }

                return "/download.php/" + match.Groups["id"].Value + "/" + match.Groups["file"].Value;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return fallback;
        }

        return fallback;
    }

    protected static string BuildDownloadUrl(string externalId, string name)
    {
        var file = SanitizeTorrentFileName(name) ?? externalId;
        return $"/download.php/{externalId}/{Uri.EscapeDataString(file)}.torrent";
    }

    protected static string SanitizeTorrentFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var file = name.Trim();
        if (file.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        {
            file = file.Substring(0, file.Length - ".torrent".Length);
        }

        try
        {
            file = Parenthetical.Replace(file, string.Empty);
        }
        catch (RegexMatchTimeoutException)
        {
            // Keep the original name if stripping tags times out.
        }

        file = file.Replace('/', '-').Replace('\\', '-');
        try
        {
            file = ExtraWhitespace.Replace(file, " ").Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            file = file.Trim();
        }

        return string.IsNullOrWhiteSpace(file) ? null : file;
    }

    private static string ExtractTorrentFileName(string html)
    {
        var download = ExtractDownloadUrlFromTorrentPage(html, null);
        if (HasNamedDownloadPath(download))
        {
            try
            {
                var match = NamedDownloadPath.Match(download);
                if (match.Success)
                {
                    return Uri.UnescapeDataString(match.Groups["file"].Value);
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }

        return null;
    }

    private static string ToRelativeDownloadUrl(string href)
    {
        if (string.IsNullOrWhiteSpace(href))
        {
            return null;
        }

        var value = href.Trim();
        if (value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) &&
            absolute.AbsolutePath.Contains("/download.php", StringComparison.OrdinalIgnoreCase))
        {
            return absolute.PathAndQuery;
        }

        var index = value.IndexOf("/download.php", StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            return value.Substring(index);
        }

        if (value.StartsWith("download.php", StringComparison.OrdinalIgnoreCase))
        {
            return "/" + value;
        }

        return value.StartsWith('/') ? value : null;
    }

    private static bool HasNamedDownloadPath(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        try
        {
            return NamedDownloadPath.IsMatch(url);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool LooksLikeTorrentFile(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 11)
        {
            return false;
        }

        var offset = 0;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            offset = 3;
        }

        return offset < bytes.Length && bytes[offset] == (byte)'d';
    }

    private static bool TryParseSize(string text, out long bytes)
    {
        bytes = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            var match = SizeToken.Match(text.Trim());
            if (!match.Success ||
                !double.TryParse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return false;
            }

            var unit = match.Groups["unit"].Value.Trim().ToLowerInvariant();
            var multiplier = unit switch
            {
                "tb" or "tib" => 1024L * 1024 * 1024 * 1024,
                "gb" or "gib" => 1024L * 1024 * 1024,
                "mb" or "mib" => 1024L * 1024,
                "kb" or "kib" => 1024L,
                _ => 1L
            };
            bytes = (long)(value * multiplier);
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool LooksLikeLoginPage(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return false;
        }

        if (HasHnrMarkers(html))
        {
            return false;
        }

        return html.Contains("Sign in to access", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("/signup.php", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("Welcome Back", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeEmptyList(string html)
    {
        return html.Contains("0 torrents require seeding", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("no torrents require seeding", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasHnrMarkers(string html)
    {
        return html.Contains("seeding_required.php", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("Seeding Time", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("id=\"torrents\"", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("id='torrents'", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("torrents require seeding", StringComparison.OrdinalIgnoreCase);
    }

    private static string NullIfBlank(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
