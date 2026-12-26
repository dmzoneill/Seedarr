using System.Collections.Generic;

namespace NzbDrone.Core.Hnr.Plugins;

public class TorrentLeechHnrPlugin : TableHnrPluginBase
{
    public const long DefaultRequiredHoursValue = 240;
    public const double DefaultRequiredRatioValue = 1.0;

    public override string Id => "torrentleech";

    public override string DisplayName => "TorrentLeech";

    public override IReadOnlyList<string> Hosts => new[]
    {
        "torrentleech.org",
        "www.torrentleech.org",
        "tracker.torrentleech.org"
    };

    public override string DefaultHnrUrl => "https://www.torrentleech.org/profile";

    public override HnrClearanceRule DefaultClearanceRule =>
        HnrClearanceRule.TimeOrRatio(DefaultRequiredHoursValue * 3600, DefaultRequiredRatioValue);

    public override IReadOnlyList<HnrSettingsField> ExtraSettingsSchema => BuildSettingsSchema();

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
        "TorrentLeech profile or H&R page. Username/password login or a saved cookie is supported.";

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
        "TorrentLeech's default registered-user requirement is configurable by account class. Set the value shown by your tracker account.";

    protected override string RequiredRatioDescription =>
        "TorrentLeech commonly clears H&R at a 1.0 ratio. Set 0 to use seed time only.";

    protected override string BuildDownloadUrl(string externalId)
    {
        return string.IsNullOrWhiteSpace(externalId) ? null : $"download/{externalId}/torrent.torrent";
    }
}
