using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;

namespace NzbDrone.Core.Hnr.Plugins;

public class BtnHnrPlugin : HnrPluginBase
{
    public const long DefaultRequiredHours = 120;

    private static readonly HtmlParser HtmlParser = new();
    private static readonly Regex TorrentIdQuery = new(
        @"[?&]torrentid=(?<id>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex IdQuery = new(
        @"[?&]id=(?<id>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex DownloadLabel = new(
        @"\s*\[DL\]\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex ExtraWhitespace = new(
        @"\s+",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    public override string Id => "btn";

    public override string DisplayName => "BTN";

    public override IReadOnlyList<string> Hosts => new[]
    {
        "broadcasthe.net",
        "landof.tv"
    };

    public override string DefaultHnrUrl => "https://broadcasthe.net/user.php?action=hnr";

    public override HnrClearanceRule DefaultClearanceRule => HnrClearanceRule.Time(DefaultRequiredHours * 3600);

    public override IReadOnlyList<HnrSettingsField> ExtraSettingsSchema => new[]
    {
        HnrSettingsField.String(
            "hnrUrl",
            "H&R URL",
            "BTN Hit and Runs page. Cookie auth is required.",
            DefaultHnrUrl),
        HnrSettingsField.Number(
            "requiredHours",
            "Required seed hours",
            "Used when the page does not include a required time. BTN is 120 hours.",
            DefaultRequiredHours.ToString(CultureInfo.InvariantCulture))
    };

    public override IReadOnlyList<HnrListColumn> ListColumns => new[]
    {
        HnrListColumn.From("name", "Name"),
        HnrListColumn.From("current", "Current"),
        HnrListColumn.From("required", "Required"),
        HnrListColumn.From("remaining", "Remaining"),
        HnrListColumn.From("ratio", "Ratio")
    };

    protected override List<HnrRow> ParseRows(string html, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        var requiredHours = ReadRequiredHours(settings);
        var mapper = new HtmlTableMapper
        {
            TableSelector = "table.torrent_table",
            RowSelector = "tr",
            Columns =
            {
                new HtmlTableColumnMap { Field = "name", HeaderContains = "Torrent" },
                new HtmlTableColumnMap { Field = "seedTime", HeaderContains = "Seed" },
                new HtmlTableColumnMap { Field = "downloaded", HeaderContains = "Downloaded" },
                new HtmlTableColumnMap { Field = "uploaded", HeaderContains = "Uploaded" },
                new HtmlTableColumnMap { Field = "ratio", HeaderContains = "Ratio" }
            }
        };

        var mapped = mapper.Map(html, trace);
        if (mapped.Count == 0)
        {
            mapper.TableSelector = "table";
            mapped = mapper.Map(html, trace);
        }

        var rows = new List<HnrRow>();
        foreach (var cells in mapped)
        {
            cells.TryGetValue("name", out var name);
            name = NormalizeName(name);
            if (string.IsNullOrWhiteSpace(name) ||
                name.Equals("Torrent", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            cells.TryGetValue("nameUrl", out var detailsUrl);
            cells.TryGetValue("nameDownloadUrl", out var downloadUrl);
            cells.TryGetValue("seedTime", out var seedTime);
            cells.TryGetValue("ratio", out var ratioText);

            var externalId = ExtractTorrentId(downloadUrl, detailsUrl);
            long? current = null;
            long? required = requiredHours * 3600;
            long? remaining = null;
            if (HnrDurationParser.TryParseCurrentRequired(seedTime, out var parsedCurrent, out var parsedRequired))
            {
                current = parsedCurrent;
                required = parsedRequired;
                remaining = Math.Max(0, parsedRequired - parsedCurrent);
                trace?.Line($"parsed seed time \"{seedTime}\" -> current={parsedCurrent} required={parsedRequired} remaining={remaining}");
            }
            else if (!string.IsNullOrWhiteSpace(seedTime))
            {
                trace?.Parse.Warnings.Add($"duration regex miss on cell '{seedTime}'");
            }

            double? ratio = null;
            if (double.TryParse(ratioText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedRatio))
            {
                ratio = parsedRatio;
            }

            if (string.IsNullOrWhiteSpace(downloadUrl) && !string.IsNullOrWhiteSpace(externalId))
            {
                downloadUrl = $"torrents.php?action=download&id={externalId}";
            }

            rows.Add(new HnrRow
            {
                Name = name.Trim(),
                ExternalId = externalId,
                DetailsUrl = detailsUrl,
                DownloadUrl = downloadUrl,
                CurrentSeedSeconds = current,
                RequiredSeedSeconds = required,
                RemainingSeedSeconds = remaining ?? Math.Max(0, (required ?? 0) - (current ?? 0)),
                Ratio = ratio,
                ClearanceRule = HnrClearanceRule.Time(required ?? requiredHours * 3600)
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
            if (!text.Contains("Next", StringComparison.OrdinalIgnoreCase) && text != ">>")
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

    private static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        try
        {
            var trimmed = DownloadLabel.Replace(name, " ").Trim();
            return ExtraWhitespace.Replace(trimmed, " ");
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
                var torrentId = TorrentIdQuery.Match(url);
                if (torrentId.Success)
                {
                    return torrentId.Groups["id"].Value;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Fall through to the generic id query.
            }
        }

        foreach (var url in urls)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            try
            {
                var id = IdQuery.Match(url);
                if (id.Success)
                {
                    return id.Groups["id"].Value;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }

        return null;
    }
}
