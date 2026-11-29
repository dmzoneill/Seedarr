using System;
using NzbDrone.Core.Datastore;

namespace NzbDrone.Core.Hnr;

public class HnrObligation : ModelBase
{
    public int? TorrentId { get; set; }

    public string PluginId { get; set; }

    public string TrackerHost { get; set; }

    public string ExternalId { get; set; }

    public string Name { get; set; }

    public string InfoHash { get; set; }

    public string DownloadUrl { get; set; }

    public long RequiredSeedSeconds { get; set; }

    public long RemainingSeedSeconds { get; set; }

    public long CurrentSeedSeconds { get; set; }

    public double? RequiredRatio { get; set; }

    public double? Ratio { get; set; }

    public long? SizeBytes { get; set; }

    public int ClearanceMode { get; set; }

    public DateTime? LastActionAt { get; set; }

    public DateTime LastSyncedAt { get; set; }

    public int State { get; set; }

    public bool Ignored { get; set; }

    [Ignore]
    public HnrClearanceMode ClearanceModeEnum
    {
        get => (HnrClearanceMode)ClearanceMode;
        set => ClearanceMode = (int)value;
    }

    [Ignore]
    public HnrObligationState StateEnum
    {
        get => (HnrObligationState)State;
        set => State = (int)value;
    }

    [Ignore]
    public bool IsLocked => !Ignored && StateEnum is HnrObligationState.Obligated or HnrObligationState.FilesMissing;
}
