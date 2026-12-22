using System.Collections.Generic;

namespace NzbDrone.Core.Hnr.Plugins;

public class FileListHnrPlugin : TableHnrPluginBase
{
    public const long DefaultRequiredHoursValue = 168;
    public const double DefaultRequiredRatioValue = 1.0;

    public override string Id => "filelist";

    public override string DisplayName => "FileList";

    public override IReadOnlyList<string> Hosts => new[]
    {
        "filelist.io",
        "www.filelist.io",
        "tracker.filelist.io"
    };

    public override string DefaultHnrUrl => "https://filelist.io/my.php";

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
        "FileList account or H&R page. Cookie authentication is recommended.";

    protected override string DefaultHnrPath => DefaultHnrUrl;

    protected override string RequiredHoursDescription =>
        "FileList requirements can vary by account and torrent state. Set the value shown by your tracker account.";

    protected override string RequiredRatioDescription =>
        "FileList commonly uses a 1.0 ratio threshold. Set 0 to use seed time only.";

    protected override string BuildDownloadUrl(string externalId)
    {
        return string.IsNullOrWhiteSpace(externalId) ? null : $"download.php?id={externalId}";
    }
}
