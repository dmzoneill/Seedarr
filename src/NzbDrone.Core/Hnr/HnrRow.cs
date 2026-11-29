using System;

namespace NzbDrone.Core.Hnr;

public class HnrRow
{
    public string ExternalId { get; set; }

    public string Name { get; set; }

    public string InfoHash { get; set; }

    public string DownloadUrl { get; set; }

    public string DetailsUrl { get; set; }

    public long? CurrentSeedSeconds { get; set; }

    public long? RequiredSeedSeconds { get; set; }

    public long? RemainingSeedSeconds { get; set; }

    public double? Ratio { get; set; }

    public long? UploadedBytes { get; set; }

    public long? DownloadedBytes { get; set; }

    public long? SizeBytes { get; set; }

    public DateTime? LastActionAt { get; set; }

    public DateTime? SnatchedAt { get; set; }

    public HnrClearanceRule ClearanceRule { get; set; }

    public string ParseWarning { get; set; }
}
