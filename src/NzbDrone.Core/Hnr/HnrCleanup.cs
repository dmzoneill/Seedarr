using System;
using System.Collections.Generic;

namespace NzbDrone.Core.Hnr;

public class HnrCleanupRow
{
    public string ExternalId { get; set; }

    public string Name { get; set; }

    public string InfoHash { get; set; }

    public string DetailsUrl { get; set; }

    public string Status { get; set; }

    public string RequirementLabel { get; set; }

    public bool RequirementMet { get; set; }

    public long? CurrentSeedSeconds { get; set; }

    public long? RequiredSeedSeconds { get; set; }

    public long? RemainingSeedSeconds { get; set; }

    public double? RatioTarget { get; set; }

    public double? RatioCurrent { get; set; }
}

public class HnrCleanupResult
{
    public bool Success { get; set; }

    public string Error { get; set; }

    public List<HnrCleanupRow> Rows { get; set; } = new();
}

public class HnrCleanupCandidateResource
{
    public HnrCleanupRow Row { get; set; }

    public int? TorrentId { get; set; }

    public string SeedarrState { get; set; }

    public string MatchReason { get; set; }

    public DateTime? SnapshotAt { get; set; }

    public bool SnapshotComplete { get; set; }

    public List<string> ParserWarnings { get; set; } = new();

    public bool SafetyEligible { get; set; }

    public bool Eligible { get; set; }

    public bool Deleted { get; set; }

    public string BlockedReason { get; set; }
}

public interface IHnrCleanupPlugin
{
    HnrCleanupResult FetchCleanupList(HnrPluginInstance settings, HnrDebugTrace trace);
}
