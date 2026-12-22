using System;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.Peers;
using NzbDrone.Core.Torrents;

namespace Seedarr.Api.V1.Torrents;

public static class TorrentResourceMapper
{
    public static TorrentResource ToResource(Torrent model, IEnumerable<string> trackers = null, HnrObligation obligation = null)
    {
        var resource = new TorrentResource
        {
            Id = model.Id,
            Name = model.Name,
            InfoHash = model.InfoHash,
            InfoHashV2 = model.InfoHashV2,
            TotalSize = model.TotalSize,
            PieceCount = model.PieceCount,
            PieceLength = model.PieceLength,
            Comment = model.Comment,
            CreatedBy = model.CreatedBy,
            CreationDate = model.CreationDate,
            IsPrivate = model.IsPrivate,
            Status = model.Status.ToString(),
            Uploaded = model.Uploaded,
            Downloaded = model.Downloaded,
            Ratio = model.Ratio,
            Seeders = model.Seeders,
            Leechers = model.Leechers,
            TrackerUrl = model.TrackerUrl,
            DateAdded = model.DateAdded,
            LastActive = model.LastActive,
            Priority = model.Priority,
            UploadLimit = model.UploadLimit,
            DownloadLimit = model.DownloadLimit,
            SuperSeeding = model.SuperSeeding,
            ForceStart = model.ForceStart,
            Label = model.Label,
            Category = model.Category,
            SavePath = model.SavePath,
            Progress = model.Progress,
            SequentialDownload = model.SequentialDownload,
            FirstLastPiecePrio = model.FirstLastPiecePrio,
            AnnounceInterval = model.AnnounceInterval,
            NextUpdate = model.NextUpdate,
            SessionUploaded = model.SessionUploaded,
            SessionDownloaded = model.SessionDownloaded,
            SmallTorrentLimit = model.SmallTorrentLimit,
            Threshold = model.Threshold,
            UploadSpeed = model.UploadSpeed,
            DownloadSpeed = model.DownloadSpeed,
            Active = model.Active,
            Availability = model.Availability,
            Eta = model.Eta,
            SortOrder = model.SortOrder,
            ForceCompleted = model.ForceCompleted,
            SeedingTime = model.SeedingTime,
            RatioLimit = model.RatioLimit,
            SeedingTimeLimit = model.SeedingTimeLimit,
            PerpetualDownload = model.PerpetualDownload,
            SimulatedDownloadSpeed = model.SimulatedDownloadSpeed,
            SimulatedUploadSpeed = model.SimulatedUploadSpeed,
            IsVpnPaused = model.IsVpnPaused,
            TagIds = model.TagIds != null ? new List<int>(model.TagIds) : new List<int>(),
            HnrPluginId = obligation?.PluginId,
            HnrLocked = obligation?.IsLocked == true,
            HnrRemainingSeconds = obligation?.IsLocked == true ? obligation.RemainingSeedSeconds : null,
            HnrRemainingLabel = obligation?.IsLocked == true
                ? HnrDurationParser.FormatRemaining(obligation.RemainingSeedSeconds)
                : null
        };

        if (trackers != null)
        {
            resource.Trackers = trackers.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
        }
        else if (!string.IsNullOrWhiteSpace(model.TrackerUrl))
        {
            resource.Trackers = new List<string> { model.TrackerUrl };
        }

        var privacyUrls = new List<string>();
        if (resource.Trackers != null)
        {
            privacyUrls.AddRange(resource.Trackers);
        }

        if (!string.IsNullOrWhiteSpace(model.TrackerUrl))
        {
            privacyUrls.Add(model.TrackerUrl);
        }

        resource.IsPrivate = PrivateSwarmClassifier.IsPrivateSwarm(model.IsPrivate, privacyUrls);

        if (!string.IsNullOrWhiteSpace(model.InfoHash))
        {
            try
            {
                resource.MagnetLink = MagnetLinkParser.BuildMagnetLink(model.InfoHash, model.Name, resource.Trackers);
            }
            catch (ArgumentException)
            {
                // Invalid info hash format, leave MagnetLink null
            }
        }

        return resource;
    }

    public static Torrent ToModel(TorrentResource resource, Torrent existing = null)
    {
        if (resource == null)
        {
            return null;
        }

        var status = TorrentStatus.Stopped;
        if (!string.IsNullOrWhiteSpace(resource.Status))
        {
            status = Enum.TryParse<TorrentStatus>(resource.Status, true, out var parsedStatus)
                ? parsedStatus
                : (existing != null ? existing.Status : TorrentStatus.Stopped);
        }
        else if (existing != null)
        {
            status = existing.Status;
        }

        var priority = resource.Priority ?? existing?.Priority ?? 0;
        var uploadLimit = resource.UploadLimit ?? existing?.UploadLimit ?? 0;
        var downloadLimit = resource.DownloadLimit ?? existing?.DownloadLimit ?? 0;
        var superSeeding = resource.SuperSeeding ?? existing?.SuperSeeding ?? false;
        var forceStart = resource.ForceStart ?? existing?.ForceStart ?? false;
        var sequentialDownload = resource.SequentialDownload ?? existing?.SequentialDownload ?? false;
        var smallTorrentLimit = resource.SmallTorrentLimit ?? existing?.SmallTorrentLimit ?? 0;
        var threshold = resource.Threshold ?? existing?.Threshold ?? 0;

        return new Torrent
        {
            Id = resource.Id,
            Name = resource.Name,
            InfoHash = resource.InfoHash,
            TotalSize = resource.TotalSize,
            PieceCount = resource.PieceCount,
            PieceLength = resource.PieceLength,
            Comment = resource.Comment,
            CreatedBy = resource.CreatedBy,
            CreationDate = resource.CreationDate,
            IsPrivate = resource.IsPrivate,
            Status = status,
            Uploaded = resource.Uploaded,
            Downloaded = resource.Downloaded,
            Ratio = resource.Ratio,
            Seeders = resource.Seeders,
            Leechers = resource.Leechers,
            TrackerUrl = resource.TrackerUrl,
            DateAdded = resource.DateAdded,
            LastActive = resource.LastActive,
            Priority = priority,
            UploadLimit = uploadLimit,
            DownloadLimit = downloadLimit,
            SuperSeeding = superSeeding,
            ForceStart = forceStart,
            Label = resource.Label,
            Category = resource.Category,
            SavePath = resource.SavePath,
            Progress = resource.Progress,
            SequentialDownload = sequentialDownload,
            FirstLastPiecePrio = resource.FirstLastPiecePrio,
            AnnounceInterval = resource.AnnounceInterval,
            NextUpdate = resource.NextUpdate,
            SessionUploaded = resource.SessionUploaded,
            SessionDownloaded = resource.SessionDownloaded,
            SmallTorrentLimit = smallTorrentLimit,
            Threshold = threshold,
            UploadSpeed = resource.UploadSpeed,
            DownloadSpeed = resource.DownloadSpeed,
            Active = resource.Active,
            Availability = resource.Availability,
            Eta = resource.Eta,
            SortOrder = resource.SortOrder,
            ForceCompleted = resource.ForceCompleted,
            SeedingTime = resource.SeedingTime,
            RatioLimit = resource.RatioLimit,
            SeedingTimeLimit = resource.SeedingTimeLimit,
            PerpetualDownload = resource.PerpetualDownload,
            SimulatedDownloadSpeed = resource.SimulatedDownloadSpeed,
            SimulatedUploadSpeed = resource.SimulatedUploadSpeed,
            IsVpnPaused = resource.IsVpnPaused,
            TagIds = resource.TagIds != null ? new List<int>(resource.TagIds) : new List<int>()
        };
    }

    public static TorrentFileResource ToFileResource(TorrentFile model)
    {
        return new TorrentFileResource
        {
            Id = model.Id,
            TorrentId = model.TorrentId,
            Path = model.Path,
            Size = model.Size,
            PieceOffset = model.PieceOffset,
            PieceCount = model.PieceCount,
            IsPaddingFile = model.IsPaddingFile,
            Wanted = model.Wanted,
            Priority = model.Priority,
            BytesCompleted = model.BytesCompleted
        };
    }

    public static TrackerEntryResource ToTrackerResource(TrackerEntry model)
    {
        return new TrackerEntryResource
        {
            Id = model.Id,
            TorrentId = model.TorrentId,
            Url = model.Url,
            Tier = model.Tier,
            Status = model.Status.ToString(),
            Enabled = model.Enabled,
            Seeders = model.Seeders,
            Leechers = model.Leechers,
            Downloaded = model.Downloaded,
            TotalAnnounces = model.TotalAnnounces,
            SuccessfulAnnounces = model.SuccessfulAnnounces,
            ConsecutiveFailures = model.ConsecutiveFailures,
            LastResponseTime = model.LastResponseTime,
            AverageResponseTime = model.AverageResponseTime,
            AnnounceInterval = model.AnnounceInterval,
            MinAnnounceInterval = model.MinAnnounceInterval,
            LastAnnounce = model.LastAnnounce,
            LastScrape = model.LastScrape,
            NextAnnounce = model.NextAnnounce,
            ErrorMessage = model.ErrorMessage,
            LastErrorTime = model.LastErrorTime,
            WarningMessage = model.WarningMessage,
            LastAnnouncedUploaded = model.LastAnnouncedUploaded
        };
    }

    public static PeerResource ToPeerResource(PeerConnection connection, int id, NzbDrone.Core.Network.GeoIp.GeoLocationInfo geo = null)
    {
        var flags = string.Empty;

        if (connection.AmInterested)
        {
            flags += connection.PeerChoking ? "d" : "D";
        }

        if (connection.PeerInterested)
        {
            flags += connection.AmChoking ? "u" : "U";
        }
        else if (!connection.AmChoking)
        {
            flags += "U";
        }

        if (connection.IsOptimisticUnchoked)
        {
            flags += "O";
        }

        if (connection.IsSnubbed)
        {
            flags += "S";
        }

        if (connection.IsInbound)
        {
            flags += "I";
        }

        if (connection.IsEncrypted)
        {
            flags += "E";
        }

        if (connection.SupportsFastExtension)
        {
            flags += "H";
        }

        if (string.Equals(connection.DiscoverySource, "pex", StringComparison.OrdinalIgnoreCase))
        {
            flags += "X";
        }

        if (connection.IsLocalPeer || string.Equals(connection.DiscoverySource, "lpd", StringComparison.OrdinalIgnoreCase))
        {
            flags += "L";
        }

        return new PeerResource
        {
            Id = id,
            Ip = connection.RemoteIp,
            Port = connection.RemotePort,
            Client = connection.PeerId ?? string.Empty,
            UploadSpeed = connection.UploadRate,
            DownloadSpeed = connection.DownloadRate,
            Uploaded = connection.BytesUploaded,
            Downloaded = connection.BytesDownloaded,
            Progress = connection.Progress,
            Flags = flags,
            CountryCode = geo?.CountryCode ?? string.Empty,
            CountryName = geo?.CountryName ?? string.Empty
        };
    }
}
