using System;
using System.Collections.Generic;
using NzbDrone.Core.Hnr;

namespace Seedarr.Api.V1.Hnr;

public class HnrPluginCatalogResource
{
    public string Id { get; set; }

    public string DisplayName { get; set; }

    public IReadOnlyList<string> Hosts { get; set; }

    public string DefaultHnrUrl { get; set; }

    public bool Enabled { get; set; }

    public string LastHealth { get; set; }

    public DateTime? LastScrapedAt { get; set; }

    public int LastRowCount { get; set; }

    public string LastError { get; set; }

    public bool CookiePresent { get; set; }

    public bool HasPassword { get; set; }

    public string SiteUrl { get; set; }

    public string FaviconUrl { get; set; }

    public int PollIntervalMinutes { get; set; }

    public HnrPluginStatsResource Stats { get; set; }
}

public class HnrPluginStatsResource
{
    public int LastRowCount { get; set; }

    public int ObligatedCount { get; set; }

    public int MissingCount { get; set; }

    public int FilesMissingCount { get; set; }

    public int NeedsReviewCount { get; set; }

    public int CleanupPendingCount { get; set; }

    public int QueueCount { get; set; }

    public DateTime? LastScrapedAt { get; set; }

    public string LastHealth { get; set; }

    public string LastError { get; set; }

    public int? LastHttpStatus { get; set; }

    public long? LastDurationMs { get; set; }

    public int PollIntervalMinutes { get; set; }

    public bool AutoAddTorrent { get; set; }

    public bool AutoDownloadPayload { get; set; }

    public bool CookiePresent { get; set; }

    public string ClearanceMode { get; set; }

    public long? RequiredSeedSeconds { get; set; }

    public double? RequiredRatio { get; set; }
}

public class HnrPluginDetailResource : HnrPluginCatalogResource
{
    public IReadOnlyList<HnrSettingsField> ExtraSettingsSchema { get; set; }

    public IReadOnlyList<HnrListColumn> ListColumns { get; set; }

    public HnrPluginSettingsResource Settings { get; set; }

    public string ClearanceMode { get; set; }

    public long? RequiredSeedSeconds { get; set; }

    public double? RequiredRatio { get; set; }

    public HnrPollResponse LastPoll { get; set; }
}

public class HnrPluginSettingsResource
{
    public bool Enabled { get; set; }

    public string Cookie { get; set; }

    public string Username { get; set; }

    public string Password { get; set; }

    public int? LinkedIndexerId { get; set; }

    public int PollIntervalMinutes { get; set; } = 45;

    public bool AutoAddTorrent { get; set; } = true;

    public bool AutoDownloadPayload { get; set; }

    public long SizeCapBytes { get; set; } = 20L * 1024 * 1024 * 1024;

    public bool IncludeHtmlInDebug { get; set; }

    public Dictionary<string, string> Extra { get; set; } = new();
}

public class HnrBrowserSessionResource
{
    public string SessionId { get; set; }
    public string PluginId { get; set; }
    public string Status { get; set; }
    public string LoginUrl { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public bool CookieCaptured { get; set; }
    public string Error { get; set; }
}

public class HnrBrowserInputResource
{
    public string Type { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public string Key { get; set; }
    public string Text { get; set; }
    public double DeltaX { get; set; }
    public double DeltaY { get; set; }
}

public class HnrPollResponse
{
    public string PluginId { get; set; }

    public bool Applied { get; set; }

    public bool Success { get; set; }

    public string Error { get; set; }

    public List<HnrParsedRowDto> Rows { get; set; } = new();

    public HnrCleanupResponse Cleanup { get; set; }

    public List<HnrCleanupCandidateDto> CleanupCandidates { get; set; } = new();

    public HnrDebugTrace Trace { get; set; }
}

public class HnrCleanupResponse
{
    public bool Success { get; set; }

    public string Error { get; set; }

    public int RowCount { get; set; }
}

public class HnrCompletedRemovalResource
{
    public string PluginId { get; set; }

    public List<string> ExternalIds { get; set; } = new();
}

public class HnrCompletedRemovalResponse
{
    public int SuccessCount { get; set; }

    public int FailedCount { get; set; }

    public List<string> Errors { get; set; } = new();

    public Dictionary<string, string> FailedItems { get; set; } = new();
}

public class HnrCleanupCandidateDto
{
    public string ExternalId { get; set; }

    public string Name { get; set; }

    public string InfoHash { get; set; }

    public string DetailsUrl { get; set; }

    public string Status { get; set; }

    public string RequirementLabel { get; set; }

    public bool RequirementMet { get; set; }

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

public class HnrParsedRowDto
{
    public string ExternalId { get; set; }

    public string Name { get; set; }

    public string InfoHash { get; set; }

    public string DownloadUrl { get; set; }

    public long? CurrentSeedSeconds { get; set; }

    public long? RequiredSeedSeconds { get; set; }

    public long? RemainingSeedSeconds { get; set; }

    public string RemainingLabel { get; set; }

    public double? Ratio { get; set; }

    public double? RatioTarget { get; set; }

    public double? RatioCurrent { get; set; }

    public DateTime? LastActionAt { get; set; }

    public string SeedarrState { get; set; }

    public int? TorrentId { get; set; }

    public string MatchReason { get; set; }
}

public class HnrQueueItemResource
{
    public int Id { get; set; }

    public string PluginId { get; set; }

    public string Name { get; set; }

    public int? TorrentId { get; set; }

    public string State { get; set; }

    public long RemainingSeedSeconds { get; set; }

    public string RemainingLabel { get; set; }

    public long RequiredSeedSeconds { get; set; }

    public long? CurrentSeedSeconds { get; set; }

    public double? RatioTarget { get; set; }

    public double? RatioCurrent { get; set; }

    public double? Ratio { get; set; }

    public DateTime? LastActionAt { get; set; }

    public DateTime LastSyncedAt { get; set; }

    public string PluginDisplayName { get; set; }

    public string PluginFaviconUrl { get; set; }

    public string TrackerHost { get; set; }

    public string ExternalId { get; set; }

    public string InfoHash { get; set; }

    public string TorrentStatus { get; set; }

    public string Category { get; set; }

    public long? SizeBytes { get; set; }

    public long? Uploaded { get; set; }

    public long? Downloaded { get; set; }

    public double? TorrentRatio { get; set; }

    public long? SeedingTime { get; set; }

    public double? Progress { get; set; }

    public string PosterUrl { get; set; }

    public string FanartUrl { get; set; }

    public string MediaTitle { get; set; }

    public int? Year { get; set; }

    public string Overview { get; set; }

    public double? Rating { get; set; }

    public List<string> Genres { get; set; }

    public string Source { get; set; }
}

public class HnrActiveQueueItemResource : HnrQueueItemResource
{
    public string QueueKey { get; set; }

    public bool IsActive { get; set; } = true;

    public string TrackerStatus { get; set; }

    public string RequirementLabel { get; set; }

    public bool RequirementMet { get; set; }

    public string LocalState { get; set; }

    public string MatchReason { get; set; }

    public DateTime? SnapshotAt { get; set; }

    public bool SnapshotComplete { get; set; }

    public List<string> ParserWarnings { get; set; } = new();

    public bool SafetyEligible { get; set; }

    public bool CleanupEligible { get; set; }

    public string BlockedReason { get; set; }
}
