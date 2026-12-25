using System.Collections.Generic;

namespace NzbDrone.Core.Hnr;

public interface IHnrPlugin
{
    string Id { get; }

    string DisplayName { get; }

    IReadOnlyList<string> Hosts { get; }

    string DefaultHnrUrl { get; }

    string SiteUrl { get; }

    HnrClearanceRule DefaultClearanceRule { get; }

    IReadOnlyList<HnrSettingsField> ExtraSettingsSchema { get; }

    IReadOnlyList<HnrListColumn> ListColumns { get; }

    bool MatchesHost(string announceHostOrUrl);

    HnrSessionResult EnsureSession(HnrPluginInstance settings, HnrDebugTrace trace);

    HnrListResult FetchList(HnrPluginInstance settings, HnrDebugTrace trace);

    HnrListResult ParseHtml(string html, HnrPluginInstance settings, HnrDebugTrace trace);

    byte[] DownloadTorrent(HnrPluginInstance settings, HnrRow row, HnrDebugTrace trace);
}
