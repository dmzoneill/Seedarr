using System;
using System.Collections.Generic;
using Seedarr.Http.REST;

namespace Seedarr.Api.V1.Torrents;

public class TorrentResource : RestResource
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
    public string Status { get; set; }
    public long Uploaded { get; set; }
    public long Downloaded { get; set; }
    public double Ratio { get; set; }
    public int Seeders { get; set; }
    public int Leechers { get; set; }
    public string TrackerUrl { get; set; }
    public DateTime DateAdded { get; set; }
    public DateTime? LastActive { get; set; }
    public int? Priority { get; set; }
    public int? UploadLimit { get; set; }
    public int? DownloadLimit { get; set; }
    public bool? SuperSeeding { get; set; }
    public bool? ForceStart { get; set; }
    public string Label { get; set; }
    public string Category { get; set; }
    public string SavePath { get; set; }
    public string DownloadPath
    {
        get => SavePath;
        set => SavePath = value;
    }

    public double Progress { get; set; }
    public bool? SequentialDownload { get; set; }
    public bool FirstLastPiecePrio { get; set; }
    public int AnnounceInterval { get; set; }
    public int NextUpdate { get; set; }
    public long SessionUploaded { get; set; }
    public long SessionDownloaded { get; set; }
    public long? SmallTorrentLimit { get; set; }
    public int? Threshold { get; set; }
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
    public bool PerpetualDownload { get; set; }
    public long? SimulatedDownloadSpeed { get; set; }
    public long? SimulatedUploadSpeed { get; set; }
    public bool IsVpnPaused { get; set; }
    public string MagnetLink { get; set; }
    public string PosterUrl { get; set; }
    public string FanartUrl { get; set; }
    public string BannerUrl { get; set; }
    public string MediaTitle { get; set; }
    public int? Year { get; set; }
    public string Overview { get; set; }
    public double? Rating { get; set; }
    public List<string> Genres { get; set; } = new();
    public List<string> Trackers { get; set; } = new();
    public List<int> TagIds { get; set; } = new();
    public string Source { get; set; }
    public string HnrPluginId { get; set; }
    public string HnrPluginName { get; set; }
    public long? HnrRemainingSeconds { get; set; }
    public string HnrRemainingLabel { get; set; }
    public bool HnrLocked { get; set; }
}
