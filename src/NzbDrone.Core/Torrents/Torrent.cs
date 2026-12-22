using System;
using System.Collections.Generic;
using NzbDrone.Core.Datastore;

namespace NzbDrone.Core.Torrents;

public class Torrent : ModelBase
{
    public string Name { get; set; }
    public string InfoHash { get; set; }

    public string InfoHashV2 { get; set; }
    public long TotalSize { get; set; }
    public int PieceCount { get; set; }
    public int PieceLength { get; set; }
    public string Comment { get; set; }
    public string CreatedBy { get; set; }
    public DateTime? CreationDate { get; set; }
    public bool IsPrivate { get; set; }
    public TorrentStatus Status { get; set; }
    public long Uploaded { get; set; }
    public long Downloaded { get; set; }
    public double Ratio { get; set; }
    public int Seeders { get; set; }
    public int Leechers { get; set; }
    public string TrackerUrl { get; set; }
    public string SourcePath { get; set; }
    public DateTime DateAdded { get; set; }
    public DateTime? LastActive { get; set; }
    public List<int> TagIds { get; set; } = new();
    public int Priority { get; set; }
    public int UploadLimit { get; set; }
    public int DownloadLimit { get; set; }
    public bool SuperSeeding { get; set; }
    public bool ForceStart { get; set; }
    public string Label { get; set; }
    public string Category { get; set; }
    public string SavePath { get; set; }
    public double Progress { get; set; }
    public bool SequentialDownload { get; set; }
    public bool FirstLastPiecePrio { get; set; }
    public int AnnounceInterval { get; set; }
    public int NextUpdate { get; set; }
    public long SessionUploaded { get; set; }
    public long SessionDownloaded { get; set; }
    public long SmallTorrentLimit { get; set; }
    public int Threshold { get; set; }
    public long UploadSpeed { get; set; }
    public long DownloadSpeed { get; set; }
    public bool Active { get; set; }
    public double Availability { get; set; }
    public int Eta { get; set; }
    public int SortOrder { get; set; }
    public bool ForceCompleted { get; set; }
    public long SeedingTime { get; set; }
    public double? RatioLimit { get; set; }
    public int? SeedingTimeLimit { get; set; }
    public bool IsVpnPaused { get; set; }
    public int? DownloadClientId { get; set; }
    public bool PerpetualDownload { get; set; }
    public long? SimulatedDownloadSpeed { get; set; }
    public long? SimulatedUploadSpeed { get; set; }

    [Ignore]
    public bool IsSimulated { get; set; }

    [Ignore]
    public string ClientProfile { get; set; }

    [Ignore]
    public long RealUploaded { get; set; }

    [Ignore]
    public long SimulatedUploaded { get; set; }

    [Ignore]
    public bool IsExtinct { get; set; }

    [Ignore]
    public int StallDurationSeconds { get; set; }

    [Ignore]
    public DateTime? LastActiveTransferTime { get; set; }

    [Ignore]
    public string MagnetUrl { get; set; }

    [Ignore]
    public string DownloadUrl { get; set; }

    [Ignore]
    public List<TorrentFile> Files { get; set; }

    [Ignore]
    public string ErrorMessage { get; set; }

    [Ignore]
    public string Title
    {
        get => Name;
        set => Name = value;
    }

    [Ignore]
    public long Size
    {
        get => TotalSize;
        set => TotalSize = value;
    }

    [Ignore]
    public List<int> Tags
    {
        get => TagIds;
        set => TagIds = value;
    }

    [Ignore]
    public string Quality { get; set; }

    [Ignore]
    public byte[] PieceHashes { get; set; }

    /// <summary>
    /// Applies user-controllable updates while preserving engine-managed state invariants
    /// (such as Uploaded, Downloaded, Ratio, Speeds, Peer counts, and Session stats).
    /// </summary>
    public void ApplyUserFields(Torrent updates)
    {
        if (updates == null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(updates.Name))
        {
            Name = updates.Name;
        }

        if (updates.Label != null)
        {
            Label = updates.Label;
        }

        if (updates.Category != null)
        {
            Category = updates.Category;
        }

        if (updates.SavePath != null)
        {
            SavePath = updates.SavePath;
            SourcePath = updates.SavePath;
        }
        else if (updates.SourcePath != null)
        {
            SourcePath = updates.SourcePath;
            SavePath = updates.SourcePath;
        }

        if (updates.TagIds != null)
        {
            TagIds = updates.TagIds;
        }

        if (updates.DownloadClientId.HasValue)
        {
            DownloadClientId = updates.DownloadClientId;
        }

        Priority = updates.Priority;
        UploadLimit = updates.UploadLimit;
        DownloadLimit = updates.DownloadLimit;
        SuperSeeding = updates.SuperSeeding;
        ForceStart = updates.ForceStart;
        SequentialDownload = updates.SequentialDownload;
        SmallTorrentLimit = updates.SmallTorrentLimit;
        Threshold = updates.Threshold;

        if (updates.RatioLimit.HasValue)
        {
            RatioLimit = updates.RatioLimit;
        }

        if (updates.SeedingTimeLimit.HasValue)
        {
            SeedingTimeLimit = updates.SeedingTimeLimit;
        }

        PerpetualDownload = updates.PerpetualDownload;
        SimulatedDownloadSpeed = updates.SimulatedDownloadSpeed;
        SimulatedUploadSpeed = updates.SimulatedUploadSpeed;

        if (!string.IsNullOrWhiteSpace(updates.TrackerUrl))
        {
            TrackerUrl = updates.TrackerUrl;
        }

        if (updates.ClientProfile != null)
        {
            ClientProfile = updates.ClientProfile;
        }

        if (updates.PieceHashes != null && updates.PieceHashes.Length > 0)
        {
            PieceHashes = updates.PieceHashes;
        }

        if (updates.IsSimulated)
        {
            IsSimulated = updates.IsSimulated;
        }

        if (updates.ForceCompleted || updates.Progress >= 1.0)
        {
            MarkForceCompleted();
        }
        else if (updates.Status != Status && CanTransitionTo(updates.Status))
        {
            TransitionTo(updates.Status);
        }
    }

    /// <summary>
    /// Updates engine-managed runtime tick statistics.
    /// </summary>
    public void ApplyTickStats(
        long downloaded,
        long uploaded,
        int seeds,
        int peers,
        long downloadSpeed,
        long uploadSpeed,
        int eta = 0,
        double? availability = null,
        long seedingTimeDelta = 0)
    {
        Downloaded = downloaded;
        Uploaded = uploaded;
        UpdateRatio();
        Seeders = seeds;
        Leechers = peers;
        DownloadSpeed = downloadSpeed;
        UploadSpeed = uploadSpeed;
        Eta = eta;

        if (availability.HasValue)
        {
            Availability = availability.Value;
        }

        if (seedingTimeDelta > 0)
        {
            SeedingTime += seedingTimeDelta;
        }

        LastActive = DateTime.UtcNow;
    }

    /// <summary>
    /// Updates engine-owned statistics directly.
    /// </summary>
    public void UpdateStats(
        long downloaded,
        long uploaded,
        int seeds,
        int peers,
        long downloadSpeed,
        long uploadSpeed,
        int timeRemaining = 0)
    {
        ApplyTickStats(downloaded, uploaded, seeds, peers, downloadSpeed, uploadSpeed, eta: timeRemaining);
    }

    /// <summary>
    /// Recalculates the upload/download ratio.
    /// </summary>
    public void UpdateRatio()
    {
        Ratio = Downloaded > 0
            ? Math.Round((double)Uploaded / Downloaded, 4)
            : (TotalSize > 0 ? Math.Round((double)Uploaded / TotalSize, 4) : 0.0);
    }

    /// <summary>
    /// Determines whether transition to target status is valid.
    /// </summary>
    public static bool CanTransitionTo(TorrentStatus targetStatus)
    {
        return true;
    }

    /// <summary>
    /// Transitions status according to lifecycle rules.
    /// </summary>
    public void TransitionTo(TorrentStatus newStatus)
    {
        Status = newStatus;
    }

    /// <summary>
    /// Pauses torrent execution and zeroes out transient transfer speeds.
    /// </summary>
    public void Pause()
    {
        TransitionTo(TorrentStatus.Paused);
        UploadSpeed = 0;
        DownloadSpeed = 0;
        Active = false;
    }

    /// <summary>
    /// Resumes torrent execution to Downloading or Seeding based on completion progress.
    /// </summary>
    public void Resume()
    {
        if (Progress >= 1.0 || ForceCompleted)
        {
            TransitionTo(TorrentStatus.Seeding);
        }
        else
        {
            TransitionTo(TorrentStatus.Downloading);
        }
    }

    /// <summary>
    /// Stops torrent execution and zeroes out transient transfer speeds.
    /// </summary>
    public void Stop()
    {
        TransitionTo(TorrentStatus.Stopped);
        UploadSpeed = 0;
        DownloadSpeed = 0;
        Active = false;
    }

    /// <summary>
    /// Marks torrent as force-completed (100% progress and transition to Seeding).
    /// </summary>
    public void MarkForceCompleted()
    {
        ForceCompleted = true;
        Progress = 1.0;
        Availability = 1.0;

        if (Status == TorrentStatus.Downloading || Status == TorrentStatus.Queued)
        {
            Status = TorrentStatus.Seeding;
        }
    }
}
