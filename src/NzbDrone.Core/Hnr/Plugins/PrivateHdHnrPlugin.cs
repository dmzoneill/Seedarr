using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace NzbDrone.Core.Hnr.Plugins;

public class PrivateHdHnrPlugin : TableHnrPluginBase
{
    public const long DefaultRequiredHoursValue = 336;
    public const double DefaultRequiredRatioValue = 0.9;

    private static readonly Regex TorrentSlug = new(
        @"/torrent/(?<id>\d+)-(?<slug>[^/?#]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    public override string Id => "privatehd";

    public override string DisplayName => "PrivateHD";

    public override IReadOnlyList<string> Hosts => new[]
    {
        "privatehd.to",
        "www.privatehd.to",
        "tracker.privatehd.to"
    };

    public override string DefaultHnrUrl => "https://privatehd.to/profile/{username}/reseed";

    public override HnrClearanceRule DefaultClearanceRule =>
        HnrClearanceRule.TimeOrRatio(DefaultRequiredHoursValue * 3600, DefaultRequiredRatioValue);

    public override IReadOnlyList<HnrSettingsField> ExtraSettingsSchema => new[]
    {
        HnrSettingsField.String(
            "profileUsername",
            "Profile username",
            "PrivateHD profile username used to resolve {username} in the default reseed URL."),
        HnrSettingsField.String(
            "hnrUrl",
            "H&R URL",
            "PrivateHD reseed page. Use {username} in the URL or set Profile username above.",
            DefaultHnrUrl),
        HnrSettingsField.Number(
            "requiredHours",
            "Required seed hours",
            "Fallback only when the reseed page does not expose a requirement. Verify this value against your PrivateHD account.",
            DefaultRequiredHoursValue.ToString(CultureInfo.InvariantCulture)),
        HnrSettingsField.Number(
            "requiredRatio",
            "Required ratio",
            "Fallback ratio requirement. PrivateHD clears a row at 0.90 ratio. Set 0 to use seed time only.",
            DefaultRequiredRatioValue.ToString("0.0", CultureInfo.InvariantCulture))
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
        "PrivateHD profile reseed page. Cookie authentication is recommended.";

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

    protected override List<HnrRow> ParseRows(string html, HnrPluginInstance settings, HnrDebugTrace trace)
    {
        var rows = base.ParseRows(html, settings, trace);
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row?.DetailsUrl) || string.IsNullOrWhiteSpace(row.ExternalId))
            {
                continue;
            }

            var match = TorrentSlug.Match(row.DetailsUrl);
            if (row.DownloadUrl?.Contains("/download/torrent/", StringComparison.OrdinalIgnoreCase) == true)
            {
                continue;
            }

            if (!match.Success || !string.Equals(match.Groups["id"].Value, row.ExternalId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var slug = match.Groups["slug"].Value;
            row.DownloadUrl = $"download/torrent/{row.ExternalId}.{slug}.torrent";
        }

        return rows;
    }
}
