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

public class HnrPollResponse
{
    public string PluginId { get; set; }

    public bool Applied { get; set; }

    public bool Success { get; set; }

    public string Error { get; set; }

    public List<HnrParsedRowDto> Rows { get; set; } = new();

    public HnrDebugTrace Trace { get; set; }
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

    public double? Ratio { get; set; }

    public DateTime? LastActionAt { get; set; }
}
