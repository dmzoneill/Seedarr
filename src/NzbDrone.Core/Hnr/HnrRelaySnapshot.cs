using System;
using System.Collections.Generic;

namespace NzbDrone.Core.Hnr;

public class HnrRelaySnapshot<THnrRow, TActiveRow, TCleanupRow>
{
    public DateTime? CapturedAt { get; set; }
    public List<THnrRow> Rows { get; set; } = new();
    public List<TActiveRow> ActiveRows { get; set; } = new();
    public List<TCleanupRow> CleanupRows { get; set; } = new();
}

public sealed class HnrBrowserRelaySnapshot : HnrRelaySnapshot<HnrRow, HnrCleanupRow, HnrCleanupRow>
{
}

public interface IHnrRelaySnapshotPlugin
{
    HnrBrowserRelaySnapshot ParseRelayPage(string pageType, string html, HnrPluginInstance settings, HnrDebugTrace trace);
    HnrListResult ImportRelaySnapshot(HnrBrowserRelaySnapshot snapshot, HnrPluginInstance settings, HnrDebugTrace trace);
    HnrCleanupResult ImportRelayCleanup(HnrBrowserRelaySnapshot snapshot, HnrPluginInstance settings, HnrDebugTrace trace);
}
