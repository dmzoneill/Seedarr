using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace NzbDrone.Core.Hnr;

public abstract class TableHnrPluginBase : HnrPluginBase
{
    private static readonly HtmlParser HtmlParser = new();
    private static readonly Regex TorrentId = new(
        @"(?:/t/|/torrent/|/details/|/download/)(?<id>\d+)|[?&](?:id|torrentid)=(?<id>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));
    private static readonly Regex Ratio = new(
        @"(?<ratio>\d+(?:[.,]\d+)?)\s*(?::\s*1)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));
    private static readonly Regex DownloadLabel = new(
        @"\s*\[?DL\]?\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));
    private static readonly Regex ExtraWhitespace = new(
        @"\s+",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    protected abstract long DefaultRequiredHours { get; }

    protected abstract double DefaultRequiredRatio { get; }

    protected abstract string DefaultPageDescription { get; }

    protected abstract string DefaultHnrPath { get; }

    protected virtual string RequiredHoursDescription =>
        $"Fallback minimum seed time when the tracker page does not include a requirement. Default is {DefaultRequiredHours} hours.";

    protected virtual string RequiredRatioDescription =>
        $"Fallback ratio requirement. Set 0 to use time only. Default is {DefaultRequiredRatio.ToString("0.0", CultureInfo.InvariantCulture)}.";

    protected override List<HnrRow> ParseRows(string html, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return new List<HnrRow>();
        }

        var document = HtmlParser.ParseDocument(html);
        var table = FindHnrTable(document);
        if (table == null)
        {
            if (LooksLikeEmptyList(document))
            {
                return new List<HnrRow>();
            }

            throw new InvalidOperationException($"Could not find the {DisplayName} HnR table.");
        }

        var headers = ReadHeaders(table);
        var nameIndex = FindHeader(headers, "torrent", "name", "title", "release");
        var seedIndex = FindHeader(headers, "seed", "seeding", "time", "age");
        var ratioIndex = FindHeader(headers, "ratio", "share");
        var requiredHours = ReadRequiredHours(settings);
        var requiredRatio = ReadRequiredRatio(settings);
        var defaultRequiredSeconds = requiredHours * 3600;
        var rows = new List<HnrRow>();

        foreach (var tr in table.QuerySelectorAll("tr"))
        {
            var cells = tr.QuerySelectorAll("td").OfType<IElement>().ToList();
            if (cells.Count == 0)
            {
                continue;
            }

            var titleLink = FindTitleLink(tr);
            var nameCell = CellAt(cells, nameIndex) ?? titleLink?.ParentElement ?? cells[0];
            var name = NormalizeName(titleLink?.TextContent ?? VisibleText(nameCell));
            if (string.IsNullOrWhiteSpace(name) || IsHeaderName(name))
            {
                continue;
            }

            var seedText = VisibleText(CellAt(cells, seedIndex));
            var ratioText = VisibleText(CellAt(cells, ratioIndex));
            var current = ParseCurrentSeconds(seedText, trace);
            var required = ParseRequiredSeconds(seedText, defaultRequiredSeconds);
            var ratio = ParseRatio(ratioText);
            var detailsUrl = titleLink?.GetAttribute("href");
            var downloadLink = tr.QuerySelector("a[href*='download'], a[href$='.torrent'], a[href*='gettorrent']");
            var downloadUrl = downloadLink?.GetAttribute("href");
            var externalId = ExtractTorrentId(downloadUrl, detailsUrl);
            if (string.IsNullOrWhiteSpace(downloadUrl) && !string.IsNullOrWhiteSpace(externalId))
            {
                downloadUrl = BuildDownloadUrl(externalId);
            }

            var clearance = requiredRatio > 0
                ? HnrClearanceRule.TimeOrRatio(required, requiredRatio)
                : HnrClearanceRule.Time(required);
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
                ClearanceRule = clearance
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

    protected IReadOnlyList<HnrSettingsField> BuildSettingsSchema()
    {
        return new[]
        {
            HnrSettingsField.String(
                "hnrUrl",
                "H&R URL",
                DefaultPageDescription,
                DefaultHnrPath),
            HnrSettingsField.Number(
                "requiredHours",
                "Required seed hours",
                RequiredHoursDescription,
                DefaultRequiredHours.ToString(CultureInfo.InvariantCulture)),
            HnrSettingsField.Number(
                "requiredRatio",
                "Required ratio",
                RequiredRatioDescription,
                DefaultRequiredRatio.ToString("0.0", CultureInfo.InvariantCulture))
        };
    }

    protected virtual string BuildDownloadUrl(string externalId)
    {
        return string.IsNullOrWhiteSpace(externalId) ? null : $"download/{externalId}";
    }

    private static IElement FindHnrTable(IDocument document)
    {
        return document.QuerySelectorAll("table")
            .OfType<IElement>()
            .FirstOrDefault(table =>
            {
                var headers = ReadHeaders(table);
                return FindHeader(headers, "torrent", "name", "title", "release") >= 0 &&
                       (FindHeader(headers, "seed", "seeding", "time", "age") >= 0 ||
                        FindHeader(headers, "ratio", "share") >= 0);
            });
    }

    private static List<string> ReadHeaders(IElement table)
    {
        var headerRow = table.QuerySelectorAll("tr")
            .OfType<IElement>()
            .FirstOrDefault(row => row.QuerySelector("th") != null) ?? table.QuerySelector("tr");
        return headerRow?.QuerySelectorAll("th,td")
            .Select(VisibleText)
            .ToList() ?? new List<string>();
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

    private static IElement FindTitleLink(IElement row)
    {
        return row.QuerySelector("a[href*='/t/'], a[href*='/torrent'], a[href*='/details'], a[href*='details.php'], a[href*='viewtorrent']");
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

        return ExtraWhitespace.Replace(DownloadLabel.Replace(name, " ").Trim(), " ");
    }

    private static bool IsHeaderName(string name)
    {
        return name.Equals("torrent", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("name", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("title", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("release", StringComparison.OrdinalIgnoreCase);
    }

    private static long ParseCurrentSeconds(string text, HnrDebugTrace trace)
    {
        if (HnrDurationParser.TryParseCurrentRequired(text, out var current, out _))
        {
            trace?.Line($"parsed seed time \"{text}\" -> current={current}");
            return current;
        }

        if (HnrDurationParser.TryParseDuration(text, out current))
        {
            trace?.Line($"parsed seed duration \"{text}\" -> current={current}");
            return current;
        }

        return 0;
    }

    private static long ParseRequiredSeconds(string text, long defaultRequiredSeconds)
    {
        return HnrDurationParser.TryParseCurrentRequired(text, out _, out var required)
            ? required
            : defaultRequiredSeconds;
    }

    private static double? ParseRatio(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = Ratio.Match(text);
        return match.Success &&
               double.TryParse(match.Groups["ratio"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio)
            ? ratio
            : null;
    }

    private static string ExtractTorrentId(params string[] urls)
    {
        foreach (var url in urls)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            var match = TorrentId.Match(url);
            if (match.Success)
            {
                return match.Groups["id"].Value;
            }
        }

        return null;
    }

    private static long ParseRequiredHours(HnrPluginInstance settings, long fallback = 0)
    {
        var raw = HnrExtraSettings.Get(settings, "requiredHours");
        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) && hours > 0
            ? hours
            : fallback;
    }

    private long ReadRequiredHours(HnrPluginInstance settings)
    {
        return ParseRequiredHours(settings, DefaultRequiredHours);
    }

    private double ReadRequiredRatio(HnrPluginInstance settings)
    {
        var raw = HnrExtraSettings.Get(settings, "requiredRatio");
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) && ratio >= 0
            ? ratio
            : DefaultRequiredRatio;
    }

    private static bool LooksLikeEmptyList(IDocument document)
    {
        var text = VisibleText(document.DocumentElement);
        return text.Contains("no hit", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("no torrent", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("nothing to seed", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("no results", StringComparison.OrdinalIgnoreCase);
    }
}
