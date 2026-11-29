using System;
using System.Collections.Generic;
using System.Linq;
using AngleSharp.Html.Parser;

namespace NzbDrone.Core.Hnr;

public class HtmlTableColumnMap
{
    public string Field { get; set; }

    public string HeaderContains { get; set; }

    public int? Index { get; set; }
}

public class HtmlTableMapper
{
    private static readonly HtmlParser Parser = new();

    public string TableSelector { get; set; } = "table";

    public string RowSelector { get; set; } = "tbody tr";

    public string HeaderSelector { get; set; } = "thead th, thead td, tr.colhead th, tr.colhead td, tr th";

    public List<HtmlTableColumnMap> Columns { get; set; } = new();

    public List<Dictionary<string, string>> Map(string html, HnrDebugTrace trace = null)
    {
        var rows = new List<Dictionary<string, string>>();
        if (string.IsNullOrWhiteSpace(html))
        {
            return rows;
        }

        var document = Parser.ParseDocument(html);
        var table = document.QuerySelector(TableSelector);
        if (table == null)
        {
            trace?.Parse.Warnings.Add($"No table matched selector '{TableSelector}'");
            return rows;
        }

        var headerCells = table.QuerySelectorAll(HeaderSelector)
            .Select(c => c.TextContent?.Trim() ?? string.Empty)
            .ToList();

        var indexByField = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in Columns ?? new List<HtmlTableColumnMap>())
        {
            if (string.IsNullOrWhiteSpace(column.Field))
            {
                continue;
            }

            if (column.Index.HasValue)
            {
                indexByField[column.Field] = column.Index.Value;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(column.HeaderContains))
            {
                var idx = headerCells.FindIndex(h =>
                    h.Contains(column.HeaderContains, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    indexByField[column.Field] = idx;
                }
                else
                {
                    trace?.Parse.UnmappedColumns.Add(column.Field);
                }
            }
        }

        var trs = table.QuerySelectorAll(RowSelector);
        if (trs.Length == 0)
        {
            trs = table.QuerySelectorAll("tr");
        }

        trace?.Parse.RowSelector = RowSelector;
        trace?.Parse.RowsFound = trs.Length;

        foreach (var tr in trs)
        {
            if (tr.ClassList.Contains("colhead") || tr.ClassList.Contains("colhead_dark"))
            {
                continue;
            }

            var cells = tr.QuerySelectorAll("td, th").ToList();
            if (cells.Count == 0 || cells.All(c => string.IsNullOrWhiteSpace(c.TextContent)))
            {
                continue;
            }

            if (cells.Any(c => c.LocalName.Equals("th", StringComparison.OrdinalIgnoreCase)) &&
                !cells.Any(c => c.LocalName.Equals("td", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var mapped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in indexByField)
            {
                if (pair.Value < 0 || pair.Value >= cells.Count)
                {
                    continue;
                }

                var cell = cells[pair.Value];
                mapped[pair.Key] = cell.TextContent?.Trim() ?? string.Empty;
                foreach (var anchor in cell.QuerySelectorAll("a[href]"))
                {
                    var href = anchor.GetAttribute("href");
                    if (string.IsNullOrWhiteSpace(href))
                    {
                        continue;
                    }

                    if (!mapped.ContainsKey(pair.Key + "Url"))
                    {
                        mapped[pair.Key + "Url"] = href;
                    }

                    if (href.Contains("download", StringComparison.OrdinalIgnoreCase) ||
                        href.Contains(".torrent", StringComparison.OrdinalIgnoreCase))
                    {
                        mapped[pair.Key + "DownloadUrl"] = href;
                    }
                }
            }

            if (mapped.Count > 0)
            {
                rows.Add(mapped);
            }
        }

        if (trace != null)
        {
            trace.Parse.RowsEmitted = rows.Count;
        }

        return rows;
    }
}
