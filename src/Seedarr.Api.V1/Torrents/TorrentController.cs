using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NLog;
using NzbDrone.Core.ArrIntegration;
using NzbDrone.Core.Authentication;
using NzbDrone.Core.Categories;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.MediaEnrichment;
using NzbDrone.Core.Peers;
using NzbDrone.Core.Subtitles;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.TrackerBoost;
using NzbDrone.Core.Trackers;
using NzbDrone.SignalR;
using Seedarr.Api.V1.MediaCover;
using Seedarr.Api.V1.Subtitles;
using Seedarr.Http;
using Seedarr.Http.REST;

namespace Seedarr.Api.V1.Torrents;

[V1ApiController("torrent")]
[Route("api/v1/torrents")]
[Authorize(Policy = Policies.Reader)]
public class TorrentController : RestControllerWithSignalR<TorrentResource, Torrent>
{
    private static readonly JsonSerializerOptions CaseInsensitiveJsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly Logger _logger;
    private readonly ITorrentService _torrentService;
    private readonly ITorrentFileService _torrentFileService;
    private readonly ITrackerEntryService _trackerEntryService;
    private readonly ITorrentImportService _torrentImportService;
    private readonly IConnectionManager _connectionManager;
    private readonly ITorrentEventLogService _eventLogService;
    private readonly IConfigService _configService;
    private readonly IConfigFileProvider _configFileProvider;
    private readonly IDownloadHistoryRepository _downloadHistoryRepository;
    private readonly ITrackerBoostService _trackerBoostService;
    private readonly ITrackerAnnounceService _trackerAnnounceService;
    private readonly ITrackerScrapeService _trackerScrapeService;
    private readonly IMediaEnrichmentService _mediaEnrichmentService;
    private readonly ICategoryService _categoryService;
    private readonly NzbDrone.Core.Network.GeoIp.IGeoIpService _geoIpService;
    private readonly IPieceStorage _pieceStorage;
    private readonly NzbDrone.Core.Torrents.IPiecePicker _piecePicker;
    private readonly ITorrentStreamService _torrentStreamService;
    private readonly ISubtitleDiscoveryService _subtitleDiscoveryService;
    private readonly ISubtitleConversionService _subtitleConversionService;
    private readonly ISubtitleEncodingDetector _subtitleEncodingDetector;
    private readonly ITorrentRecheckService _torrentRecheckService;
    private readonly ITorrentExporter _torrentExporter;
    private readonly ITorrentBroadcastEnrichmentCache _broadcastEnrichmentCache;
    private readonly IHnrCoordinator _hnrCoordinator;
    private readonly IHnrPolicyGate _hnrPolicyGate;

    public TorrentController(
        ITorrentService torrentService,
        ITorrentFileService torrentFileService,
        ITrackerEntryService trackerEntryService,
        ITorrentImportService torrentImportService,
        IConnectionManager connectionManager,
        ITorrentEventLogService eventLogService,
        IConfigService configService,
        IBroadcastSignalRMessage signalRBroadcaster,
        TorrentResourceValidator torrentResourceValidator,
        IDownloadHistoryRepository downloadHistoryRepository = null,
        ITrackerBoostService trackerBoostService = null,
        ITrackerAnnounceService trackerAnnounceService = null,
        IMediaEnrichmentService mediaEnrichmentService = null,
        ICategoryService categoryService = null,
        NzbDrone.Core.Network.GeoIp.IGeoIpService geoIpService = null,
        TimeSpan? coalesceWindow = null,
        IPieceStorage pieceStorage = null,
        NzbDrone.Core.Torrents.IPiecePicker piecePicker = null,
        ITorrentStreamService torrentStreamService = null,
        ISubtitleDiscoveryService subtitleDiscoveryService = null,
        ISubtitleConversionService subtitleConversionService = null,
        ISubtitleEncodingDetector subtitleEncodingDetector = null,
        ITrackerScrapeService trackerScrapeService = null,
        IMainDatabase mainDatabase = null,
        ITorrentRecheckService torrentRecheckService = null,
        ITorrentExporter torrentExporter = null,
        IConfigFileProvider configFileProvider = null,
        ITorrentBroadcastEnrichmentCache broadcastEnrichmentCache = null,
        IHnrCoordinator hnrCoordinator = null,
        IHnrPolicyGate hnrPolicyGate = null)
        : base(signalRBroadcaster, null, coalesceWindow)
    {
        _torrentService = torrentService;
        _torrentFileService = torrentFileService;
        _trackerEntryService = trackerEntryService;
        _torrentImportService = torrentImportService;
        _connectionManager = connectionManager;
        _eventLogService = eventLogService;
        _configService = configService;
        _configFileProvider = configFileProvider;
        _downloadHistoryRepository = downloadHistoryRepository;
        _trackerBoostService = trackerBoostService;
        _trackerAnnounceService = trackerAnnounceService;
        _mediaEnrichmentService = mediaEnrichmentService;
        _categoryService = categoryService;
        _geoIpService = geoIpService;
        _pieceStorage = pieceStorage;
        _piecePicker = piecePicker;
        _torrentStreamService = torrentStreamService;
        _subtitleDiscoveryService = subtitleDiscoveryService ?? new SubtitleDiscoveryService();
        _subtitleConversionService = subtitleConversionService ?? new SubtitleConversionService();
        _subtitleEncodingDetector = subtitleEncodingDetector ?? new SubtitleEncodingDetector();
        _trackerScrapeService = trackerScrapeService;
        _torrentRecheckService = torrentRecheckService;
        _torrentExporter = torrentExporter ?? new TorrentExporter(_torrentFileService, _trackerEntryService);
        _broadcastEnrichmentCache = broadcastEnrichmentCache ?? new TorrentBroadcastEnrichmentCache();
        _hnrCoordinator = hnrCoordinator;
        _hnrPolicyGate = hnrPolicyGate;
        _logger = LogManager.GetCurrentClassLogger();

        SharedValidator = torrentResourceValidator;
    }

    private TorrentResource MapTorrentToResource(Torrent torrent)
    {
        var trackers = _trackerEntryService.GetByTorrentId(torrent.Id);
        return MapTorrentToResource(torrent, trackers);
    }

    private void ApplyHnrPluginName(TorrentResource resource)
    {
        if (resource == null || string.IsNullOrWhiteSpace(resource.HnrPluginId))
        {
            return;
        }

        resource.HnrPluginName = _hnrCoordinator?.GetPluginDisplayName(resource.HnrPluginId);
    }

    private TorrentResource MapTorrentToResource(
        Torrent torrent,
        List<TrackerEntry> trackers,
        Dictionary<string, DownloadHistory> histories = null,
        Dictionary<int, TorrentMediaMetadata> mediaMetas = null)
    {
        var torrentTrackers = trackers.Where(t => t.TorrentId == torrent.Id).ToList();
        var obligation = _hnrCoordinator?.GetObligationForTorrent(torrent.Id);
        var resource = TorrentResourceMapper.ToResource(torrent, torrentTrackers.Select(t => t.Url), obligation);
        ApplyHnrPluginName(resource);

        if (torrentTrackers.Count > 0)
        {
            var mainTracker = torrentTrackers.OrderBy(tr => tr.Tier).First();
            resource.AnnounceInterval = mainTracker.AnnounceInterval;

            if (string.IsNullOrWhiteSpace(resource.TrackerUrl))
            {
                resource.TrackerUrl = mainTracker.Url;
            }

            if (mainTracker.NextAnnounce.HasValue && mainTracker.NextAnnounce.Value > DateTime.UtcNow)
            {
                resource.NextUpdate = (int)(mainTracker.NextAnnounce.Value - DateTime.UtcNow).TotalSeconds;
            }
            else
            {
                resource.NextUpdate = 0;
            }
        }
        else
        {
            resource.AnnounceInterval = _configService.AnnounceIntervalSeconds;
            resource.NextUpdate = 0;
        }

        // 1. Direct Media Enrichment metadata
        TorrentMediaMetadata mediaMetadata = null;
        if (mediaMetas != null)
        {
            mediaMetas.TryGetValue(torrent.Id, out mediaMetadata);
        }
        else if (_mediaEnrichmentService != null && torrent.Id > 0)
        {
            mediaMetadata = _mediaEnrichmentService.GetMetadata(torrent.Id);
        }

        if (mediaMetadata != null)
        {
            ApplyMediaMetadataToResource(resource, mediaMetadata);
        }

        // 2. DownloadHistory metadata fallback
        if (!string.IsNullOrEmpty(torrent.InfoHash))
        {
            try
            {
                DownloadHistory history = null;
                if (histories != null)
                {
                    histories.TryGetValue(torrent.InfoHash, out history);
                }
                else if (_downloadHistoryRepository != null)
                {
                    history = _downloadHistoryRepository.FindByInfoHash(torrent.InfoHash);
                }

                if (history != null)
                {
                    if (string.IsNullOrEmpty(resource.Source))
                    {
                        resource.Source = history.Source;
                    }

                    if (!string.IsNullOrEmpty(history.DataJson))
                    {
                        var metadata = JsonSerializer.Deserialize<MediaMetadata>(
                            history.DataJson,
                            CaseInsensitiveJsonOptions);

                        if (metadata != null)
                        {
                            ApplyHistoryMetadataToResource(resource, metadata);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Failed to deserialize media metadata for torrent {0}", torrent.InfoHash);
            }
        }

        resource.MediaTitle = TorrentMediaTitle.DisplayTitle(resource.Name, resource.MediaTitle);
        return resource;
    }

    [NonAction]
    public void InvalidateBroadcastCache(int torrentId, string infoHash = null)
    {
        _broadcastEnrichmentCache.Invalidate(torrentId, infoHash);
    }

    protected override TorrentResource GetResourceById(Torrent model)
    {
        return MapTorrentToResourceForBroadcast(model);
    }

    private TorrentResource MapTorrentToResourceForBroadcast(Torrent torrent)
    {
        var trackers = GetBroadcastTrackers(torrent.Id);
        var mediaMeta = GetBroadcastMediaMetadata(torrent.Id);
        var (history, historyParsedMeta) = GetBroadcastHistoryMetadata(torrent.InfoHash);

        var torrentTrackers = trackers.Where(t => t.TorrentId == torrent.Id).ToList();
        var obligation = _hnrCoordinator?.GetObligationForTorrent(torrent.Id);
        var resource = TorrentResourceMapper.ToResource(torrent, torrentTrackers.Select(t => t.Url), obligation);
        ApplyHnrPluginName(resource);

        if (torrentTrackers.Count > 0)
        {
            var mainTracker = torrentTrackers.OrderBy(tr => tr.Tier).First();
            resource.AnnounceInterval = mainTracker.AnnounceInterval;

            if (string.IsNullOrWhiteSpace(resource.TrackerUrl))
            {
                resource.TrackerUrl = mainTracker.Url;
            }

            if (mainTracker.NextAnnounce.HasValue && mainTracker.NextAnnounce.Value > DateTime.UtcNow)
            {
                resource.NextUpdate = (int)(mainTracker.NextAnnounce.Value - DateTime.UtcNow).TotalSeconds;
            }
            else
            {
                resource.NextUpdate = 0;
            }
        }
        else
        {
            resource.AnnounceInterval = _configService?.AnnounceIntervalSeconds ?? 0;
            resource.NextUpdate = 0;
        }

        if (mediaMeta != null)
        {
            ApplyMediaMetadataToResource(resource, mediaMeta);
        }

        if (history != null)
        {
            if (string.IsNullOrEmpty(resource.Source))
            {
                resource.Source = history.Source;
            }

            if (historyParsedMeta != null)
            {
                ApplyHistoryMetadataToResource(resource, historyParsedMeta);
            }
        }

        resource.MediaTitle = TorrentMediaTitle.DisplayTitle(resource.Name, resource.MediaTitle);
        return resource;
    }

    private List<TrackerEntry> GetBroadcastTrackers(int torrentId)
    {
        return _broadcastEnrichmentCache.GetOrAddTrackers(
            torrentId,
            () => _trackerEntryService?.GetByTorrentId(torrentId) ?? new List<TrackerEntry>());
    }

    private TorrentMediaMetadata GetBroadcastMediaMetadata(int torrentId)
    {
        if (_mediaEnrichmentService == null || torrentId <= 0)
        {
            return null;
        }

        return _broadcastEnrichmentCache.GetOrAddMediaMetadata(
            torrentId,
            () => _mediaEnrichmentService.GetMetadata(torrentId));
    }

    private (DownloadHistory History, MediaMetadata ParsedMetadata) GetBroadcastHistoryMetadata(string infoHash)
    {
        if (string.IsNullOrEmpty(infoHash) || _downloadHistoryRepository == null)
        {
            return (null, null);
        }

        return _broadcastEnrichmentCache.GetOrAddHistory(infoHash, () =>
        {
            var history = _downloadHistoryRepository.FindByInfoHash(infoHash);
            MediaMetadata parsed = null;
            if (history != null && !string.IsNullOrEmpty(history.DataJson))
            {
                try
                {
                    parsed = JsonSerializer.Deserialize<MediaMetadata>(
                        history.DataJson,
                        CaseInsensitiveJsonOptions);
                }
                catch (Exception ex)
                {
                    _logger.Debug(ex, "Failed to deserialize media metadata for torrent {0}", infoHash);
                }
            }

            return (history, parsed);
        });
    }

    private void ApplyMediaMetadataToResource(TorrentResource resource, TorrentMediaMetadata mediaMetadata)
    {
        if (mediaMetadata == null)
        {
            return;
        }

        if (!string.IsNullOrEmpty(mediaMetadata.Title) &&
            !TorrentMediaTitle.Matches(resource.Name, mediaMetadata.Title))
        {
            return;
        }

        if (!string.IsNullOrEmpty(mediaMetadata.Title))
        {
            resource.MediaTitle = mediaMetadata.Title;
        }

        if (mediaMetadata.Year > 0)
        {
            resource.Year = mediaMetadata.Year;
        }

        if (!string.IsNullOrEmpty(mediaMetadata.Overview))
        {
            resource.Overview = mediaMetadata.Overview;
        }

        if (mediaMetadata.Rating > 0)
        {
            resource.Rating = mediaMetadata.Rating;
        }

        if (!string.IsNullOrEmpty(mediaMetadata.ArrType))
        {
            resource.Source = mediaMetadata.ArrType;
        }

        var cleanBase = string.IsNullOrWhiteSpace(_configService?.UrlBase) ? string.Empty : "/" + _configService.UrlBase.Trim('/');

        if (!string.IsNullOrEmpty(mediaMetadata.PosterLocalPath))
        {
            resource.PosterUrl = $"{cleanBase}/api/v1/mediacover/{mediaMetadata.TorrentId}/poster.jpg";
        }
        else if (!string.IsNullOrEmpty(mediaMetadata.PosterUrl))
        {
            resource.PosterUrl = mediaMetadata.PosterUrl;
        }

        if (!string.IsNullOrEmpty(mediaMetadata.BackdropLocalPath))
        {
            resource.FanartUrl = $"{cleanBase}/api/v1/mediacover/{mediaMetadata.TorrentId}/backdrop.jpg";
        }
        else if (!string.IsNullOrEmpty(mediaMetadata.BackdropUrl))
        {
            resource.FanartUrl = mediaMetadata.BackdropUrl;
        }

        if (!string.IsNullOrEmpty(mediaMetadata.BannerUrl))
        {
            resource.BannerUrl = mediaMetadata.BannerUrl;
        }

        if (!string.IsNullOrEmpty(mediaMetadata.Genres))
        {
            resource.Genres = mediaMetadata.Genres.Split(',').Select(g => g.Trim()).Where(g => g.Length > 0).ToList();
        }
    }

    private static void ApplyHistoryMetadataToResource(TorrentResource resource, MediaMetadata metadata)
    {
        if (metadata == null)
        {
            return;
        }

        if (string.IsNullOrEmpty(resource.PosterUrl))
        {
            resource.PosterUrl = metadata.PosterUrl;
        }

        if (string.IsNullOrEmpty(resource.FanartUrl))
        {
            resource.FanartUrl = metadata.FanartUrl;
        }

        if (string.IsNullOrEmpty(resource.BannerUrl))
        {
            resource.BannerUrl = metadata.BannerUrl;
        }

        if (string.IsNullOrEmpty(resource.MediaTitle) &&
            TorrentMediaTitle.Matches(resource.Name, metadata.Title))
        {
            resource.MediaTitle = metadata.Title;
        }

        if (!resource.Year.HasValue)
        {
            resource.Year = metadata.Year;
        }

        if (string.IsNullOrEmpty(resource.Overview))
        {
            resource.Overview = metadata.Overview;
        }

        if (!resource.Rating.HasValue)
        {
            resource.Rating = metadata.Rating;
        }

        if (resource.Genres == null || resource.Genres.Count == 0)
        {
            resource.Genres = metadata.Genres ?? new();
        }
    }

    [HttpGet]
    public List<TorrentResource> GetAll()
    {
        var torrents = _torrentService.GetAll();
        var trackers = _trackerEntryService.All();
        var histories = _downloadHistoryRepository?.GetLatestByInfoHashes(torrents.Select(t => t.InfoHash));
        var mediaMetas = _mediaEnrichmentService?.GetAllMetadata();

        return torrents.Select(t => MapTorrentToResource(t, trackers, histories, mediaMetas)).ToList();
    }

    [HttpGet("{id:int}")]
    public ActionResult<TorrentResource> GetById(int id)
    {
        var torrent = _torrentService.Get(id);
        if (torrent == null)
        {
            return NotFound();
        }

        return MapTorrentToResource(torrent);
    }

    [HttpGet("{id:int}/torrent")]
    [HttpGet("{id:int}/export")]
    [HttpGet("/api/v1/torrents/{id:int}/torrent")]
    [HttpGet("/api/v1/torrents/{id:int}/export")]
    public ActionResult ExportTorrent(int id)
    {
        var torrent = _torrentService.Get(id);

        if (torrent == null)
        {
            return NotFound();
        }

        var bytes = _torrentExporter.ExportTorrent(torrent);
        var fileName = !string.IsNullOrWhiteSpace(torrent.Name) ? $"{torrent.Name}.torrent" : "torrent.torrent";
        return File(bytes, "application/x-bittorrent", fileName);
    }

    [HttpGet("{torrentId:int}/media")]
    public ActionResult<MediaMetadataResource> GetMedia(int torrentId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        var meta = _mediaEnrichmentService?.GetMetadata(torrentId);
        if (meta == null)
        {
            return NotFound();
        }

        return Ok(MediaMetadataResourceMapper.ToResource(meta, _configService?.UrlBase));
    }

    [HttpGet("{torrentId:int}/files")]
    public ActionResult<List<TorrentFileResource>> GetFiles(int torrentId, [FromQuery] bool? includePadding = null)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        var files = _torrentFileService.GetByTorrentId(torrentId);
        if (includePadding == false)
        {
            files = files.Where(f => !f.IsPaddingFile).ToList();
        }

        return files.Select(TorrentResourceMapper.ToFileResource).ToList();
    }

    [HttpPost("{torrentId:int}/files/{fileId:int}/priority")]
    [HttpPut("{torrentId:int}/files/{fileId:int}/priority")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult SetFilePriority(int torrentId, int fileId, [FromBody] SetFilePriorityRequest request = null, [FromQuery] int? priority = null)
    {
        var prio = request?.Priority ?? priority;
        if (!prio.HasValue)
        {
            return BadRequest("Priority must be provided.");
        }

        var success = _torrentFileService.SetPriority(torrentId, fileId, prio.Value);
        if (!success)
        {
            return NotFound("File not found or does not belong to torrent.");
        }

        return Ok(new { success = true });
    }

    [HttpPost("{torrentId:int}/files/priorities")]
    [HttpPut("{torrentId:int}/files/priorities")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult SetFilePriorities(int torrentId, [FromBody] SetFilePrioritiesRequest request)
    {
        if (request?.Files == null || request.Files.Count == 0)
        {
            return BadRequest("At least one file priority must be specified.");
        }

        var pairs = request.Files.Select(f => (f.FileId, f.Priority));
        var success = _torrentFileService.SetPriorities(torrentId, pairs);
        if (!success)
        {
            return NotFound("One or more files were not found or do not belong to the torrent.");
        }

        return Ok(new { success = true });
    }

    [HttpGet("{torrentId:int}/stream")]
    [SuppressMessage("Security", "CA3003:Review code for file path injection vulnerabilities", Justification = "File path is validated against torrent save directory")]
    public ActionResult StreamTorrent(int torrentId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        var rangeStart = ParseRangeStart();
        _torrentStreamService?.NotifyStreamPosition(torrentId, rangeStart);

        var files = (torrent.Files?.Count > 0 ? torrent.Files : _torrentFileService?.GetByTorrentId(torrentId))?
            .Where(f => !f.IsPaddingFile)
            .ToList();

        if (files == null || files.Count == 0)
        {
            return NotFound("No streamable files found in torrent.");
        }

        var targetFile = files.OrderByDescending(f => f.Size).First();
        return ServeTorrentFile(torrent, targetFile, false);
    }

    [HttpGet("{torrentId:int}/files/{fileId:int}/stream")]
    [SuppressMessage("Security", "CA3003:Review code for file path injection vulnerabilities", Justification = "File path is validated against torrent save directory")]
    public ActionResult StreamFile(int torrentId, int fileId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        var files = torrent.Files?.Count > 0 ? torrent.Files : _torrentFileService?.GetByTorrentId(torrentId);
        var file = files?.FirstOrDefault(f => f.Id == fileId);
        if (file == null)
        {
            return NotFound();
        }

        var rangeStart = ParseRangeStart();
        var effectiveOffset = file.ByteOffset > 0 ? file.ByteOffset + rangeStart : rangeStart;
        _torrentStreamService?.NotifyStreamPosition(torrentId, effectiveOffset);

        return ServeTorrentFile(torrent, file, false);
    }

    [HttpGet("{torrentId:int}/files/{fileId:int}/download")]
    [SuppressMessage("Security", "CA3003:Review code for file path injection vulnerabilities", Justification = "File path is validated against torrent save directory")]
    public ActionResult DownloadFile(int torrentId, int fileId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        var files = torrent.Files?.Count > 0 ? torrent.Files : _torrentFileService?.GetByTorrentId(torrentId);
        var file = files?.FirstOrDefault(f => f.Id == fileId);
        if (file == null)
        {
            return NotFound();
        }

        var rangeStart = ParseRangeStart();
        var effectiveOffset = file.ByteOffset > 0 ? file.ByteOffset + rangeStart : rangeStart;
        _torrentStreamService?.NotifyStreamPosition(torrentId, effectiveOffset);

        return ServeTorrentFile(torrent, file, true);
    }

    [SuppressMessage("Security", "CA3003:Review code for file path injection vulnerabilities", Justification = "File path is validated against torrent save directory")]
    private ActionResult ServeTorrentFile(Torrent torrent, TorrentFile file, bool download)
    {
        var baseDir = !string.IsNullOrWhiteSpace(torrent.SavePath)
            ? torrent.SavePath
            : torrent.SourcePath;

        if (string.IsNullOrWhiteSpace(baseDir))
        {
            return NotFound("Torrent save path not available");
        }

        if (string.IsNullOrWhiteSpace(file?.Path))
        {
            return BadRequest("Invalid file path");
        }

        var fullPath = Path.GetFullPath(Path.Combine(baseDir, file.Path));
        var canonicalBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(canonicalBase, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(fullPath, Path.GetFullPath(baseDir), StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Invalid file path");
        }

        if (!global::System.IO.File.Exists(fullPath))
        {
            return NotFound("File not found on disk");
        }

        var contentType = GetContentType(file.Path);
        if (download)
        {
            var downloadName = Path.GetFileName(file.Path);
            return PhysicalFile(fullPath, contentType, downloadName, enableRangeProcessing: true);
        }

        return PhysicalFile(fullPath, contentType, enableRangeProcessing: true);
    }

    [HttpGet("{torrentId:int}/files/{fileId:int}/subtitles")]
    public ActionResult<List<SubtitleTrackResource>> GetFileSubtitles(int torrentId, int fileId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound("Torrent not found.");
        }

        var files = _torrentFileService.GetByTorrentId(torrentId);
        var targetFile = files.FirstOrDefault(f => f.Id == fileId);
        if (targetFile == null)
        {
            return NotFound("File not found in torrent.");
        }

        var rawUrlBase = !string.IsNullOrWhiteSpace(_configFileProvider?.UrlBase)
            ? _configFileProvider.UrlBase
            : _configService?.UrlBase;
        var trimmedBase = rawUrlBase?.Trim().Trim('/');
        var cleanBase = string.IsNullOrWhiteSpace(trimmedBase)
            ? string.Empty
            : "/" + trimmedBase;

        var subtitles = _subtitleDiscoveryService.DiscoverSubtitles(targetFile, files);
        var resources = subtitles.Select(s => new SubtitleTrackResource
        {
            TrackId = s.TrackId,
            FileId = s.FileId,
            Title = s.Title,
            Language = s.Language,
            TwoLetterCode = s.TwoLetterCode,
            Format = s.Format,
            Path = s.Path,
            IsExternal = s.IsExternal,
            IsForced = s.IsForced,
            IsHearingImpaired = s.IsHearingImpaired,
            IsDefault = s.IsDefault,
            Url = $"{cleanBase}/api/v1/torrent/{torrentId}/files/{fileId}/subtitles/{s.TrackId}.vtt"
        }).ToList();

        return Ok(resources);
    }

    [HttpGet("{torrentId:int}/files/{fileId:int}/subtitles/{trackId}.vtt")]
    [HttpGet("{torrentId:int}/files/{fileId:int}/subtitles/{trackId}")]
    [HttpGet("/api/v1/torrents/{torrentId:int}/files/{fileId:int}/subtitles/{trackId}.vtt")]
    [HttpGet("/api/v1/torrents/{torrentId:int}/files/{fileId:int}/subtitles/{trackId}")]
    [SuppressMessage("Security", "CA3003:Review code for file path injection vulnerabilities", Justification = "File path is validated against torrent save directory")]
    public ActionResult GetSubtitleTrack(int torrentId, int fileId, string trackId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound("Torrent not found.");
        }

        var files = _torrentFileService.GetByTorrentId(torrentId);
        var targetFile = files.FirstOrDefault(f => f.Id == fileId);
        if (targetFile == null)
        {
            return NotFound("File not found in torrent.");
        }

        var subtitles = _subtitleDiscoveryService.DiscoverSubtitles(targetFile, files);
        SubtitleTrackInfo matchedTrack = null;

        var cleanTrackId = trackId?.Trim() ?? string.Empty;
        if (cleanTrackId.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase))
        {
            cleanTrackId = cleanTrackId.Substring(0, cleanTrackId.Length - 4);
        }

        if (int.TryParse(cleanTrackId, out var parsedTrackId))
        {
            matchedTrack = subtitles.FirstOrDefault(s => s.TrackId == parsedTrackId);
        }

        matchedTrack ??= subtitles.FirstOrDefault(s =>
            string.Equals(s.Language, cleanTrackId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s.TwoLetterCode, cleanTrackId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s.Title, cleanTrackId, StringComparison.OrdinalIgnoreCase));

        if (matchedTrack == null)
        {
            return NotFound("Subtitle track not found.");
        }

        TorrentFile subFile = null;
        if (matchedTrack.FileId.HasValue)
        {
            subFile = files.FirstOrDefault(f => f.Id == matchedTrack.FileId.Value);
        }

        subFile ??= files.FirstOrDefault(f => string.Equals(f.Path, matchedTrack.Path, StringComparison.OrdinalIgnoreCase));

        var relativePath = subFile?.Path ?? matchedTrack.Path;
        var basePath = !string.IsNullOrWhiteSpace(torrent.SavePath)
            ? torrent.SavePath
            : torrent.SourcePath;

        if (string.IsNullOrWhiteSpace(basePath))
        {
            basePath = _configService?.DefaultSavePath ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(basePath) || string.IsNullOrWhiteSpace(relativePath))
        {
            return NotFound("Subtitle path not configured.");
        }

        var fullBasePath = Path.GetFullPath(basePath);
        var baseDirWithSep = fullBasePath.EndsWith(Path.DirectorySeparatorChar)
            ? fullBasePath
            : fullBasePath + Path.DirectorySeparatorChar;

        var fullPath = Path.GetFullPath(Path.Combine(fullBasePath, relativePath));
        if (!fullPath.StartsWith(baseDirWithSep, StringComparison.OrdinalIgnoreCase) && !string.Equals(fullPath, fullBasePath, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Invalid subtitle file path.");
        }

        if (!global::System.IO.File.Exists(fullPath))
        {
            return NotFound("Subtitle file not found on disk.");
        }

        string resolvedFullPath;
        try
        {
            var fileInfo = new FileInfo(fullPath);
            var resolvedPath = fileInfo.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? fullPath;
            resolvedFullPath = Path.GetFullPath(resolvedPath);
        }
        catch (IOException)
        {
            return BadRequest("Invalid subtitle file path: symlink target escapes base directory.");
        }

        var baseInfo = new DirectoryInfo(fullBasePath);
        var resolvedBaseFullPath = Path.GetFullPath(baseInfo.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? fullBasePath);
        var resolvedBaseDirWithSep = resolvedBaseFullPath.EndsWith(Path.DirectorySeparatorChar)
            ? resolvedBaseFullPath
            : resolvedBaseFullPath + Path.DirectorySeparatorChar;

        var isContained = resolvedFullPath.StartsWith(baseDirWithSep, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(resolvedFullPath, fullBasePath, StringComparison.OrdinalIgnoreCase) ||
                            resolvedFullPath.StartsWith(resolvedBaseDirWithSep, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(resolvedFullPath, resolvedBaseFullPath, StringComparison.OrdinalIgnoreCase);

        if (!isContained)
        {
            return BadRequest("Invalid subtitle file path: symlink target escapes base directory.");
        }

        const long maxSubtitleFileSizeBytes = 10 * 1024 * 1024; // 10 MB
        var resolvedFileInfo = new FileInfo(resolvedFullPath);
        if (resolvedFileInfo.Length > maxSubtitleFileSizeBytes)
        {
            return BadRequest("Subtitle file exceeds maximum permitted size.");
        }

        try
        {
            var rawBytes = global::System.IO.File.ReadAllBytes(resolvedFullPath);
            var vtt = _subtitleConversionService.ConvertToWebVtt(rawBytes, matchedTrack.Format);
            return Content(vtt, "text/vtt; charset=utf-8");
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Error converting subtitle track {0} to WebVTT for torrent {1}", trackId, torrentId);
            return StatusCode(500, "Error converting subtitle to WebVTT.");
        }
    }

    [HttpGet("{torrentId:int}/subtitles")]
    [HttpGet("/api/v1/torrents/{torrentId:int}/subtitles")]
    public ActionResult<List<SubtitleTrackResource>> GetTorrentSubtitles(int torrentId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound("Torrent not found.");
        }

        var files = _torrentFileService.GetByTorrentId(torrentId)
            .Where(f => !f.IsPaddingFile)
            .ToList();

        var mediaFiles = files.Where(f => _subtitleDiscoveryService.IsMediaFile(f.Path)).ToList();
        var primaryFile = mediaFiles.OrderByDescending(f => f.Size).FirstOrDefault() ?? files.FirstOrDefault();
        if (primaryFile == null)
        {
            return NotFound("No media files found in torrent.");
        }

        return GetFileSubtitles(torrentId, primaryFile.Id);
    }

    [HttpGet("{torrentId:int}/subtitles/{trackId}.vtt")]
    [HttpGet("{torrentId:int}/subtitles/{trackId}")]
    [HttpGet("/api/v1/torrents/{torrentId:int}/subtitles/{trackId}.vtt")]
    [HttpGet("/api/v1/torrents/{torrentId:int}/subtitles/{trackId}")]
    public ActionResult GetTorrentSubtitleTrack(int torrentId, string trackId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound("Torrent not found.");
        }

        var files = _torrentFileService.GetByTorrentId(torrentId)
            .Where(f => !f.IsPaddingFile)
            .ToList();

        var mediaFiles = files.Where(f => _subtitleDiscoveryService.IsMediaFile(f.Path)).ToList();
        var primaryFile = mediaFiles.OrderByDescending(f => f.Size).FirstOrDefault() ?? files.FirstOrDefault();
        if (primaryFile == null)
        {
            return NotFound("No media files found in torrent.");
        }

        return GetSubtitleTrack(torrentId, primaryFile.Id, trackId);
    }

    private long ParseRangeStart()
    {
        var rangeHeader = Request?.Headers["Range"].ToString();
        if (!string.IsNullOrEmpty(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var dashIndex = rangeHeader.IndexOf('-');
            var startStr = dashIndex > 6 ? rangeHeader.Substring(6, dashIndex - 6) : rangeHeader.Substring(6);
            if (long.TryParse(startStr, out var start) && start >= 0)
            {
                return start;
            }
        }

        return 0;
    }

    private static string GetContentType(string path)
    {
        var ext = Path.GetExtension(path)?.ToLowerInvariant();
        return ext switch
        {
            ".mp4" => "video/mp4",
            ".mkv" => "video/x-matroska",
            ".webm" => "video/webm",
            ".avi" => "video/x-msvideo",
            ".m4v" => "video/x-m4v",
            ".ts" or ".m2ts" => "video/mp2t",
            ".mov" => "video/quicktime",
            ".mp3" => "audio/mpeg",
            ".flac" => "audio/flac",
            ".aac" => "audio/aac",
            ".ogg" or ".oga" => "audio/ogg",
            ".opus" => "audio/opus",
            ".wav" => "audio/wav",
            ".m4a" => "audio/mp4",
            ".vtt" => "text/vtt; charset=utf-8",
            ".srt" => "text/plain; charset=utf-8",
            ".sub" => "text/plain; charset=utf-8",
            _ => "application/octet-stream"
        };
    }

    [HttpGet("{torrentId:int}/trackers")]
    public ActionResult<List<TrackerEntryResource>> GetTrackers(int torrentId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        var trackers = _trackerEntryService.GetByTorrentId(torrentId);
        return trackers.Select(TorrentResourceMapper.ToTrackerResource).ToList();
    }

    [HttpPost("{torrentId:int}/trackers")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult<TrackerEntryResource> AddTracker(int torrentId, [FromBody] AddTorrentTrackerResource resource)
    {
        if (resource == null || string.IsNullOrWhiteSpace(resource.Url))
        {
            return BadRequest(new { message = "Tracker URL is required." });
        }

        if (!Uri.TryCreate(resource.Url.Trim(), UriKind.Absolute, out var uri) ||
            (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("udp", StringComparison.OrdinalIgnoreCase)))
        {
            return BadRequest("Invalid tracker URL. Must be an HTTP, HTTPS, or UDP URL.");
        }

        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        if (torrent.IsPrivate)
        {
            return BadRequest(new { message = "Cannot add external trackers to a private torrent (BEP 27)." });
        }

        var clean = resource.Url.Trim();
        var existing = _trackerEntryService.GetByTorrentId(torrentId)
            .FirstOrDefault(t => string.Equals((t.Url ?? string.Empty).Trim(), clean, StringComparison.OrdinalIgnoreCase));

        TrackerEntry entry;
        if (existing != null)
        {
            entry = existing;
        }
        else
        {
            entry = new TrackerEntry
            {
                TorrentId = torrentId,
                Url = clean,
                Tier = resource.Tier > 0 ? resource.Tier : 1,
                Status = TrackerStatus.Unknown,
                Enabled = true,
                Seeders = 0,
                Leechers = 0,
                AnnounceInterval = 1800,
                MinAnnounceInterval = 900
            };
            entry = _trackerEntryService.Add(entry);
        }

        if (string.IsNullOrWhiteSpace(torrent.TrackerUrl))
        {
            torrent.TrackerUrl = clean;
            _torrentService.Update(torrent);
        }

        // Also inject into download clients
        if (!string.IsNullOrWhiteSpace(torrent.InfoHash))
        {
            _trackerBoostService?.InjectIntoDownloadClients(torrent.InfoHash, new[] { clean });
        }

        TriggerAnnounceInternal(torrent);
        _eventLogService.Info(torrentId, "Tracker", $"Added tracker {clean} and triggered announce");

        InvalidateBroadcastCache(torrentId);

        var updatedEntry = _trackerEntryService.GetByTorrentId(torrentId).FirstOrDefault(t => t.Id == entry.Id) ?? entry;

        return Ok(TorrentResourceMapper.ToTrackerResource(updatedEntry));
    }

    [HttpPut("{torrentId:int}/trackers/{trackerId:int}")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult<TrackerEntryResource> UpdateTracker(int torrentId, int trackerId, [FromBody] UpdateTorrentTrackerResource resource)
    {
        if (resource == null)
        {
            return BadRequest(new { message = "Update resource is required." });
        }

        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        var trackers = _trackerEntryService.GetByTorrentId(torrentId);
        var target = trackers.FirstOrDefault(t => t.Id == trackerId);
        if (target == null)
        {
            return NotFound();
        }

        if (resource.Tier.HasValue)
        {
            target.Tier = Math.Max(0, resource.Tier.Value);
        }

        if (resource.Enabled.HasValue)
        {
            target.Enabled = resource.Enabled.Value;
        }

        _trackerEntryService.Update(target);
        InvalidateBroadcastCache(torrentId);
        _eventLogService.Info(torrentId, "Tracker", $"Updated tracker {target.Url}: Tier={target.Tier}, Enabled={target.Enabled}");

        var remaining = _trackerEntryService.GetByTorrentId(torrentId);
        var primaryTracker = remaining.Where(t => t.Enabled).OrderBy(t => t.Tier).FirstOrDefault()?.Url
            ?? remaining.OrderBy(t => t.Tier).FirstOrDefault()?.Url;

        if (torrent.TrackerUrl != primaryTracker)
        {
            torrent.TrackerUrl = primaryTracker;
            _torrentService.Update(torrent);
        }

        return Ok(TorrentResourceMapper.ToTrackerResource(target));
    }

    [HttpDelete("{torrentId:int}/trackers/{trackerId:int}")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult DeleteTracker(int torrentId, int trackerId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        var trackers = _trackerEntryService.GetByTorrentId(torrentId);
        var target = trackers.FirstOrDefault(t => t.Id == trackerId);
        if (target == null)
        {
            return NotFound();
        }

        _trackerEntryService.Delete(trackerId);
        InvalidateBroadcastCache(torrentId);
        _eventLogService.Info(torrentId, "Tracker", $"Removed tracker {target.Url}");

        var remaining = _trackerEntryService.GetByTorrentId(torrentId);
        torrent.TrackerUrl = remaining.OrderBy(t => t.Tier).FirstOrDefault()?.Url;
        _torrentService.Update(torrent);

        TriggerAnnounceInternal(torrent);

        return NoContent();
    }

    [HttpGet("{torrentId:int}/peers")]
    public ActionResult<List<PeerResource>> GetPeers(int torrentId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        if (string.IsNullOrEmpty(torrent.InfoHash))
        {
            return new List<PeerResource>();
        }

        var connections = _connectionManager.GetConnections(torrent.InfoHash);
        var id = 1;
        return connections.Select(c =>
        {
            var geo = _geoIpService?.Lookup(c.RemoteIp);
            return TorrentResourceMapper.ToPeerResource(c, id++, geo);
        }).ToList();
    }

    [HttpGet("{id}/piecemap")]
    [HttpGet("/api/v1/torrents/{id}/piecemap")]
    public ActionResult<PieceMapResource> GetPieceMap(string id)
    {
        Torrent torrent = null;
        if (int.TryParse(id, out var torrentId))
        {
            torrent = _torrentService.Get(torrentId);
        }
        else
        {
            torrent = _torrentService.GetByInfoHash(id);
        }

        if (torrent == null)
        {
            return NotFound();
        }

        return Ok(BuildPieceMapResource(torrent));
    }

    private PieceMapResource BuildPieceMapResource(Torrent torrent)
    {
        var totalPieces = torrent.PieceCount;
        if (totalPieces <= 0 && torrent.TotalSize > 0 && torrent.PieceLength > 0)
        {
            totalPieces = (int)Math.Ceiling((double)torrent.TotalSize / torrent.PieceLength);
        }

        if (totalPieces <= 0)
        {
            return new PieceMapResource
            {
                TorrentId = torrent.Id,
                InfoHash = torrent.InfoHash,
                TotalPieces = 0,
                PieceLength = 0,
                Rarity = Array.Empty<int>()
            };
        }

        var pieceLength = (long)torrent.PieceLength;
        if (pieceLength <= 0)
        {
            pieceLength = torrent.TotalSize > 0 && totalPieces > 0
                ? (torrent.TotalSize + totalPieces - 1) / totalPieces
                : 262144;
        }

        var pieceStates = new int[totalPieces];
        var verifiedPieces = _pieceStorage?.GetVerifiedPieces(torrent.InfoHash);
        var corruptedPieces = _pieceStorage?.GetCorruptedPieces(torrent.InfoHash);
        var activePieces = _piecePicker?.GetActivePieces(torrent.InfoHash);

        if (verifiedPieces != null && verifiedPieces.Length > 0)
        {
            for (var i = 0; i < totalPieces; i++)
            {
                if (corruptedPieces != null && corruptedPieces.Contains(i))
                {
                    pieceStates[i] = 3;
                }
                else if (i < verifiedPieces.Length && verifiedPieces[i])
                {
                    pieceStates[i] = 2;
                }
                else if (activePieces != null && activePieces.Contains(i))
                {
                    pieceStates[i] = 1;
                }
                else
                {
                    pieceStates[i] = 0;
                }
            }
        }
        else if (torrent.Progress >= 1.0 || torrent.ForceCompleted)
        {
            for (var i = 0; i < totalPieces; i++)
            {
                if (corruptedPieces != null && corruptedPieces.Contains(i))
                {
                    pieceStates[i] = 3;
                }
                else
                {
                    pieceStates[i] = 2;
                }
            }
        }
        else
        {
            var completedCount = (int)(totalPieces * torrent.Progress);
            for (var i = 0; i < totalPieces; i++)
            {
                if (corruptedPieces != null && corruptedPieces.Contains(i))
                {
                    pieceStates[i] = 3;
                }
                else if (activePieces != null && activePieces.Contains(i))
                {
                    pieceStates[i] = 1;
                }
                else
                {
                    pieceStates[i] = i < completedCount ? 2 : 0;
                }
            }
        }

        var rarity = new int[totalPieces];
        if (_connectionManager != null && !string.IsNullOrEmpty(torrent.InfoHash))
        {
            var connections = _connectionManager.GetConnections(torrent.InfoHash);
            if (connections != null)
            {
                foreach (var conn in connections)
                {
                    if (conn.IsSeed)
                    {
                        for (var i = 0; i < totalPieces; i++)
                        {
                            rarity[i]++;
                        }
                    }
                    else if (conn.PeerPieces != null)
                    {
                        var limit = Math.Min(totalPieces, conn.PeerPieces.Length);
                        for (var i = 0; i < limit; i++)
                        {
                            if (conn.PeerPieces[i])
                            {
                                rarity[i]++;
                            }
                        }
                    }
                }
            }
        }

        return new PieceMapResource
        {
            TorrentId = torrent.Id,
            InfoHash = torrent.InfoHash,
            TotalPieces = totalPieces,
            PieceLength = pieceLength,
            Spans = PieceMapResource.CompressToSpans(pieceStates),
            RleSpans = PieceMapResource.CompressToRleTuples(pieceStates),
            Rarity = rarity,
            RaritySpans = PieceMapResource.CompressToRleTuples(rarity)
        };
    }

    [HttpPost] /* csrf-safe: SameSite=Lax auth cookie, JSON/API-key endpoints */ // nosemgrep
    [Authorize(Policy = Policies.Operator)]
    public ActionResult<TorrentResource> Create([FromBody] TorrentResource resource)
    {
        if (resource == null)
        {
            return BadRequest(new { message = "Request body is required." });
        }

        var defaultPath = _configService?.TorrentSaveDirectory ?? string.Empty;

        if (!string.IsNullOrEmpty(resource.MagnetLink))
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(resource.SavePath))
                {
                    CategoryService.ValidateSavePath(resource.SavePath);
                }

                var imported = _torrentImportService.ImportFromMagnet(resource.MagnetLink);
                var shouldUpdate = false;

                if (!string.IsNullOrWhiteSpace(resource.Category))
                {
                    imported.Category = resource.Category;
                    if (_categoryService != null)
                    {
                        var cat = _categoryService.GetByName(resource.Category);
                        ApplyCategoryLimits(imported, cat);
                    }

                    shouldUpdate = true;
                }

                var resolvedSavePath = !string.IsNullOrWhiteSpace(resource.SavePath)
                    ? resource.SavePath
                    : (_categoryService != null ? _categoryService.GetSavePathForCategory(imported.Category, defaultPath) : defaultPath);

                if (!string.IsNullOrWhiteSpace(resolvedSavePath))
                {
                    imported.SavePath = resolvedSavePath;
                    if (string.IsNullOrWhiteSpace(imported.SourcePath))
                    {
                        imported.SourcePath = resolvedSavePath;
                    }

                    shouldUpdate = true;
                }

                if (resource.SequentialDownload == true)
                {
                    imported.SequentialDownload = true;
                    shouldUpdate = true;
                }

                if (resource.FirstLastPiecePrio == true)
                {
                    imported.FirstLastPiecePrio = true;
                    shouldUpdate = true;
                }

                if (_configService?.ForceCompleteOnAdd == true || resource.ForceCompleted)
                {
                    imported.MarkForceCompleted();
                    shouldUpdate = true;
                }

                if (string.Equals(resource.Status, "Paused", StringComparison.OrdinalIgnoreCase))
                {
                    imported.Status = TorrentStatus.Paused;
                    shouldUpdate = true;
                }

                if (shouldUpdate)
                {
                    _torrentService.Update(imported);
                }

                return Created($"/api/v1/torrent/{imported.Id}", TorrentResourceMapper.ToResource(imported));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { message = ex.Message });
            }
            catch (DuplicateTorrentException ex)
            {
                return Conflict(new { message = ex.Message });
            }
        }

        var validationResult = SharedValidator.Validate(resource);
        if (!validationResult.IsValid)
        {
            return BadRequest(validationResult.Errors);
        }

        if (!string.IsNullOrWhiteSpace(resource.SavePath))
        {
            try
            {
                CategoryService.ValidateSavePath(resource.SavePath);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        if (string.IsNullOrWhiteSpace(resource.InfoHash) || !global::System.Text.RegularExpressions.Regex.IsMatch(resource.InfoHash, "^[a-fA-F0-9]{40}$"))
        {
            return BadRequest(new { message = "'InfoHash' must be a 40-character hexadecimal string." });
        }

        var existing = _torrentService.GetByInfoHash(resource.InfoHash);
        if (existing != null)
        {
            if (existing.IsPrivate)
            {
                var existingTrackerUrls = _trackerEntryService.GetByTorrentId(existing.Id)
                    .Select(t => t.Url)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var wouldAddTracker = (resource.Trackers != null && resource.Trackers.Count > 0
                    && resource.Trackers.Any(url => !string.IsNullOrWhiteSpace(url) && existingTrackerUrls.Add(url.Trim())))
                    || (!string.IsNullOrWhiteSpace(resource.TrackerUrl)
                        && existingTrackerUrls.Add(resource.TrackerUrl.Trim()));

                if (wouldAddTracker)
                {
                    return BadRequest(new { message = "Cannot add external trackers to a private torrent (BEP 27)." });
                }
            }

            if (resource.Trackers != null && resource.Trackers.Count > 0)
            {
                var existingTrackers = _trackerEntryService.GetByTorrentId(existing.Id);
                var existingUrls = new HashSet<string>(existingTrackers.Select(t => t.Url), StringComparer.OrdinalIgnoreCase);

                var tier = 0;
                foreach (var url in resource.Trackers)
                {
                    if (!string.IsNullOrWhiteSpace(url) && existingUrls.Add(url))
                    {
                        _trackerEntryService.Add(new TrackerEntry
                        {
                            TorrentId = existing.Id,
                            Url = url,
                            Tier = tier,
                            Enabled = true
                        });
                    }

                    tier++;
                }
            }
            else if (!string.IsNullOrWhiteSpace(resource.TrackerUrl))
            {
                var existingTrackers = _trackerEntryService.GetByTorrentId(existing.Id);
                var existingUrls = new HashSet<string>(existingTrackers.Select(t => t.Url), StringComparer.OrdinalIgnoreCase);

                if (existingUrls.Add(resource.TrackerUrl))
                {
                    _trackerEntryService.Add(new TrackerEntry
                    {
                        TorrentId = existing.Id,
                        Url = resource.TrackerUrl,
                        Tier = 0,
                        Enabled = true
                    });
                }
            }

            return Ok(TorrentResourceMapper.ToResource(existing));
        }

        var torrent = TorrentResourceMapper.ToModel(resource);
        torrent.DateAdded = DateTime.UtcNow;

        if (string.IsNullOrWhiteSpace(torrent.SavePath))
        {
            var resolvedSavePath = _categoryService != null
                ? _categoryService.GetSavePathForCategory(torrent.Category, defaultPath)
                : defaultPath;

            if (!string.IsNullOrWhiteSpace(resolvedSavePath))
            {
                torrent.SavePath = resolvedSavePath;
                if (string.IsNullOrWhiteSpace(torrent.SourcePath))
                {
                    torrent.SourcePath = resolvedSavePath;
                }
            }
        }

        try
        {
            var added = _torrentService.Add(torrent);
            return Created($"/api/v1/torrent/{added.Id}", TorrentResourceMapper.ToResource(added));
        }
        catch (DuplicateTorrentException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPost("upload")]
    [Authorize(Policy = Policies.Operator)]
    [RequestSizeLimit(RequestBodyLimits.TorrentUploadRequest)]
    [RequestFormLimits(MultipartBodyLengthLimit = RequestBodyLimits.TorrentUploadPerFile)]
    [Consumes("multipart/form-data")]
    public IActionResult Upload(
        [FromForm(Name = "file")] List<IFormFile> files,
        [FromForm] string category = null,
        [FromForm] string savePath = null,
        [FromForm] bool? sequentialDownload = null,
        [FromForm] bool? firstLastPiecePrio = null,
        [FromForm] bool? forceComplete = null,
        [FromForm] bool? paused = null)
    {
        if (files == null || files.Count == 0)
        {
            return BadRequest("No torrent file provided");
        }

        if (!string.IsNullOrWhiteSpace(savePath))
        {
            try
            {
                CategoryService.ValidateSavePath(savePath);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        var added = new List<TorrentResource>();
        var failed = new List<TorrentUploadFailure>();

        foreach (var file in files)
        {
            if (file == null || file.Length == 0)
            {
                continue;
            }

            try
            {
                using var stream = file.OpenReadStream();
                var torrent = _torrentImportService.ImportFromFile(stream, file.FileName);
                var shouldUpdate = false;

                if (!string.IsNullOrWhiteSpace(category))
                {
                    torrent.Category = category;
                    if (_categoryService != null)
                    {
                        var cat = _categoryService.GetByName(category);
                        ApplyCategoryLimits(torrent, cat);
                    }

                    shouldUpdate = true;
                }

                var defaultPath = _configService?.TorrentSaveDirectory ?? string.Empty;
                var resolvedSavePath = !string.IsNullOrWhiteSpace(savePath)
                    ? savePath
                    : (_categoryService != null ? _categoryService.GetSavePathForCategory(torrent.Category, defaultPath) : defaultPath);

                if (!string.IsNullOrWhiteSpace(resolvedSavePath))
                {
                    torrent.SavePath = resolvedSavePath;
                    if (string.IsNullOrWhiteSpace(torrent.SourcePath))
                    {
                        torrent.SourcePath = resolvedSavePath;
                    }

                    shouldUpdate = true;
                }

                if (sequentialDownload == true)
                {
                    torrent.SequentialDownload = true;
                    shouldUpdate = true;
                }

                if (firstLastPiecePrio == true)
                {
                    torrent.FirstLastPiecePrio = true;
                    shouldUpdate = true;
                }

                if (forceComplete == true || _configService?.ForceCompleteOnAdd == true)
                {
                    torrent.MarkForceCompleted();
                    shouldUpdate = true;
                }

                if (paused == true)
                {
                    torrent.Status = TorrentStatus.Paused;
                    shouldUpdate = true;
                }

                if (shouldUpdate)
                {
                    _torrentService.Update(torrent);
                }

                added.Add(TorrentResourceMapper.ToResource(torrent));
            }
            catch (Exception ex)
            {
                failed.Add(new TorrentUploadFailure(file.FileName, ex.Message));
            }
        }

        if (added.Count == 0 && failed.Count == 0)
        {
            return BadRequest("No torrent file provided");
        }

        return Ok(new TorrentUploadResult(added, failed));
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult<TorrentResource> Update(int id, [FromBody] TorrentResource resource)
    {
        if (resource == null)
        {
            return BadRequest(new { message = "Request body is required." });
        }

        var validationResult = SharedValidator.Validate(resource);
        if (!validationResult.IsValid)
        {
            return BadRequest(validationResult.Errors);
        }

        if (!string.IsNullOrWhiteSpace(resource.SavePath))
        {
            try
            {
                CategoryService.ValidateSavePath(resource.SavePath);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        // Detect Force Complete: when progress is set to 1.0 via PUT, mark ForceCompleted
        if (resource.Progress >= 1.0)
        {
            resource.ForceCompleted = true;
        }

        var existing = _torrentService.Get(id);
        if (existing == null)
        {
            return NotFound();
        }

        LogUpdateTransitions(existing, resource);

        var updates = TorrentResourceMapper.ToModel(resource, existing);
        var updated = _torrentService.UpdateUserFields(id, updates);
        return MapTorrentToResource(updated);
    }

    private List<TrackerAnnounceResult> TriggerAnnounceInternal(Torrent torrent, TrackerEntry specificTracker = null)
    {
        if (torrent == null)
        {
            return new List<TrackerAnnounceResult>();
        }

        List<TrackerAnnounceResult> results = null;

        if (_trackerAnnounceService != null)
        {
            if (specificTracker != null)
            {
                var result = _trackerAnnounceService.AnnounceTracker(torrent, specificTracker, force: true);
                results = new List<TrackerAnnounceResult> { result };
            }
            else
            {
                results = _trackerAnnounceService.AnnounceTorrent(torrent, force: true);
            }
        }
        else
        {
            _logger.Warn("TrackerAnnounceService is not available; skipping announce for torrent {0}", torrent.Id);
            results = new List<TrackerAnnounceResult>();
        }

        torrent.LastActive = DateTime.UtcNow;
        _torrentService.Update(torrent);

        if (!string.IsNullOrWhiteSpace(torrent.InfoHash))
        {
            _trackerBoostService?.ReannounceDownloadClients(torrent.InfoHash);
        }

        return results ?? new List<TrackerAnnounceResult>();
    }

    [HttpPost("{id}/scrape")]
    [Authorize(Policy = Policies.Operator)]
    public async Task<ActionResult> Scrape(int id, CancellationToken cancellationToken = default)
    {
        var torrent = _torrentService.Get(id);
        if (torrent == null)
        {
            return NotFound();
        }

        if (_trackerScrapeService == null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Tracker scrape service is not available");
        }

        var result = await _trackerScrapeService.ScrapeTorrentAsync(id, cancellationToken);
        return Ok(result);
    }

    [HttpPost("{id:int}/announce")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult Announce(int id)
    {
        var torrent = _torrentService.Get(id);
        if (torrent == null)
        {
            return NotFound();
        }

        if (_trackerAnnounceService == null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Tracker announce service is not available");
        }

        var results = TriggerAnnounceInternal(torrent);

        if (results.Count > 0 && results.All(r => !r.Success && r.RetryAfterSeconds > 0))
        {
            var retryAfter = results.Max(r => r.RetryAfterSeconds);
            if (HttpContext?.Response != null)
            {
                Response.Headers["Retry-After"] = retryAfter.ToString();
            }

            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                success = false,
                message = $"Rate limited: retry in {retryAfter}s",
                retryAfter,
                results
            });
        }

        var trackers = _trackerEntryService.GetByTorrentId(id);
        var enabledTrackers = trackers.Count(t => t.Enabled);
        var successfulCount = results.Count(r => r.Success);
        var failedCount = results.Count(r => !r.Success);
        var success = successfulCount > 0 || (results.Count == 0 && enabledTrackers == 0);
        return Ok(new
        {
            success,
            torrentId = id,
            torrentName = torrent.Name,
            trackersCount = trackers.Count(t => t.Enabled),
            successfulAnnounces = successfulCount,
            failedAnnounces = failedCount,
            results,
            message = $"Announce completed for {results.Count} tracker(s): {successfulCount} succeeded, {failedCount} failed"
        });
    }

    [HttpPost("{id:int}/recheck")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult<TorrentResource> Recheck(int id)
    {
        var torrent = _torrentRecheckService != null
            ? _torrentRecheckService.QueueRecheck(id)
            : _torrentService.Recheck(id);

        if (torrent == null)
        {
            return NotFound();
        }

        _eventLogService?.Info(id, "Recheck", $"Recheck queued for {torrent.Name}");
        return Ok(TorrentResourceMapper.ToResource(torrent));
    }

    [HttpPut("{id:int}/queue")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult MoveQueue(int id, [FromBody] QueuePositionResource resource)
    {
        var torrent = _torrentService.Get(id);
        if (torrent == null)
        {
            return NotFound();
        }

        if (resource == null || string.IsNullOrWhiteSpace(resource.Position) || !IsValidQueuePosition(resource.Position))
        {
            return BadRequest("Invalid queue position. Allowed values: top, up, down, bottom.");
        }

        _eventLogService.Info(id, "Queue", $"Queue position moved: {resource.Position}");
        _torrentService.MoveQueue(id, resource.Position);
        return Ok();
    }

    private static bool IsValidQueuePosition(string position)
    {
        switch (position.Trim().ToLowerInvariant())
        {
            case "top":
            case "up":
            case "down":
            case "bottom":
                return true;
            default:
                return false;
        }
    }

    [HttpDelete("{id:int}")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult Delete(int id, [FromQuery] bool deleteFiles = false, [FromQuery] bool overrideHnr = false)
    {
        var torrent = _torrentService.Get(id);
        if (torrent == null)
        {
            return NotFound();
        }

        try
        {
            _torrentService.Delete(id, deleteFiles, overrideHnr);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }

        InvalidateBroadcastCache(id, torrent.InfoHash);
        return Ok();
    }

    [HttpDelete("bulk")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult<BulkActionResult> DeleteBulk([FromBody] BulkTorrentActionResource resource)
    {
        if (resource == null)
        {
            return BadRequest(new { message = "Request body is required." });
        }

        resource.Action = "delete";
        return BulkAction(resource);
    }

    [HttpPost("bulk")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult<BulkActionResult> BulkAction([FromBody] BulkTorrentActionResource resource)
    {
        if (resource == null || string.IsNullOrWhiteSpace(resource.Action))
        {
            return BadRequest(new { message = "Action is required." });
        }

        var result = new BulkActionResult();
        if (resource.TorrentIds == null || resource.TorrentIds.Count == 0)
        {
            return Ok(result);
        }

        var action = resource.Action.Trim().ToLowerInvariant();
        if (action is "delete" or "remove")
        {
            var distinctIds = resource.TorrentIds.Distinct().ToList();
            var existing = _torrentService.GetByIds(distinctIds) ?? new List<Torrent>();
            var existingById = existing.ToDictionary(t => t.Id);
            var existingIds = new List<int>();
            foreach (var id in distinctIds)
            {
                if (!existingById.ContainsKey(id))
                {
                    result.FailedIds[id] = $"Torrent {id} not found";
                    result.FailedCount++;
                    result.Errors.Add($"Torrent {id}: not found");
                    continue;
                }

                existingIds.Add(id);
            }

            if (_hnrPolicyGate != null && !resource.OverrideHnr)
            {
                var unlocked = new List<int>();
                foreach (var id in existingIds)
                {
                    if (_hnrPolicyGate.CanDelete(id))
                    {
                        unlocked.Add(id);
                        continue;
                    }

                    const string locked = "Torrent is locked by an HnR plugin until the tracker H&R list is cleared.";
                    result.FailedIds[id] = locked;
                    result.FailedCount++;
                    result.Errors.Add($"Torrent {id}: {locked}");
                }

                existingIds = unlocked;
            }

            if (existingIds.Count == 0)
            {
                return Ok(result);
            }

            try
            {
                _torrentService.DeleteMany(existingIds, resource.DeleteFiles, resource.OverrideHnr);
                foreach (var id in existingIds)
                {
                    result.SucceededIds.Add(id);
                    result.SuccessCount++;
                    InvalidateBroadcastCache(id);
                }
            }
            catch (Exception ex)
            {
                result.FailedCount += existingIds.Count;
                result.Errors.Add(ex.Message);
                foreach (var id in existingIds)
                {
                    result.FailedIds[id] = ex.Message;
                }
                _logger.Error(ex, "Failed to execute bulk delete for {0} torrents", existingIds.Count);
            }

            return Ok(result);
        }

        string resolvedCategoryName = null;
        Category resolvedCategory = null;
        if (action == "setcategory")
        {
            if (!string.IsNullOrWhiteSpace(resource.Category))
            {
                resolvedCategoryName = resource.Category.Trim();
                resolvedCategory = _categoryService?.GetByName(resolvedCategoryName);
            }
            else if (resource.CategoryId.HasValue && resource.CategoryId.Value > 0)
            {
                var cat = _categoryService?.Get(resource.CategoryId.Value);
                if (cat == null)
                {
                    return BadRequest($"Category with ID {resource.CategoryId.Value} not found.");
                }

                resolvedCategoryName = cat.Name;
                resolvedCategory = cat;
            }
        }

        foreach (var id in resource.TorrentIds)
        {
            try
            {
                ExecuteActionForTorrent(id, resource, resolvedCategoryName, resolvedCategory);
                result.SucceededIds.Add(id);
                result.SuccessCount++;
            }
            catch (Exception ex)
            {
                result.FailedIds[id] = ex.Message;
                result.FailedCount++;
                result.Errors.Add($"Torrent {id}: {ex.Message}");
                _logger.Error(ex, "Failed to execute bulk action '{0}' for torrent {1}", resource.Action, id);
            }
        }

        foreach (var id in result.SucceededIds)
        {
            InvalidateBroadcastCache(id);
        }

        return Ok(result);
    }

    private void ExecuteActionForTorrent(int id, BulkTorrentActionResource resource, string resolvedCategoryName = null, Category resolvedCategory = null)
    {
        var action = resource.Action.Trim().ToLowerInvariant();
        switch (action)
        {
            case "start":
            case "resume":
                {
                    var torrent = _torrentService.Get(id);
                    if (torrent == null)
                    {
                        throw new KeyNotFoundException($"Torrent {id} not found");
                    }

                    _torrentService.Start(id);
                    _eventLogService?.Info(id, "Bulk", "Started torrent");
                    break;
                }

            case "stop":
            case "pause":
                {
                    var torrent = _torrentService.Get(id);
                    if (torrent == null)
                    {
                        throw new KeyNotFoundException($"Torrent {id} not found");
                    }

                    _torrentService.Pause(id, overrideHnr: resource.OverrideHnr);
                    _eventLogService?.Info(id, "Bulk", "Stopped torrent");
                    break;
                }

            case "delete":
            case "remove":
                {
                    var torrent = _torrentService.Get(id);
                    if (torrent == null)
                    {
                        throw new KeyNotFoundException($"Torrent {id} not found");
                    }

                    _eventLogService?.Info(id, "Bulk", $"Deleted torrent (deleteFiles={resource.DeleteFiles})");
                    _torrentService.Delete(id, resource.DeleteFiles, resource.OverrideHnr);
                    break;
                }

            case "recheck":
            case "forcerecheck":
                {
                    var torrent = _torrentRecheckService != null
                        ? _torrentRecheckService.QueueRecheck(id)
                        : _torrentService.Recheck(id);

                    if (torrent == null)
                    {
                        throw new KeyNotFoundException($"Torrent {id} not found");
                    }

                    _eventLogService?.Info(id, "Recheck", $"Recheck queued for {torrent.Name}");
                    break;
                }

            case "announce":
            case "forceannounce":
                {
                    var torrent = _torrentService.Get(id);
                    if (torrent == null)
                    {
                        throw new KeyNotFoundException($"Torrent {id} not found");
                    }

                    TriggerAnnounceInternal(torrent);
                    _eventLogService?.Info(id, "Announce", "Force announced and cleared tracker circuit breaker");
                    break;
                }

            case "setcategory":
                {
                    var torrent = _torrentService.Get(id);
                    if (torrent == null)
                    {
                        throw new KeyNotFoundException($"Torrent {id} not found");
                    }

                    var categoryName = !string.IsNullOrWhiteSpace(resource.Category)
                        ? resource.Category.Trim()
                        : (resource.CategoryId.HasValue && resource.CategoryId.Value > 0 && _categoryService != null
                            ? _categoryService.Get(resource.CategoryId.Value)?.Name
                            : resolvedCategoryName);

                    var category = resolvedCategory;
                    if (category == null && !string.IsNullOrWhiteSpace(categoryName) && _categoryService != null)
                    {
                        category = _categoryService.GetByName(categoryName);
                    }

                    torrent.Category = category?.Name ?? categoryName;

                    if (category != null)
                    {
                        ApplyCategoryLimits(torrent, category);
                    }

                    _torrentService.Update(torrent);
                    _eventLogService?.Info(id, "Category", $"Category set to '{torrent.Category ?? "None"}'");
                    break;
                }

            case "addtags":
                {
                    var torrent = _torrentService.Get(id);
                    if (torrent == null)
                    {
                        throw new KeyNotFoundException($"Torrent {id} not found");
                    }

                    if (resource.TagIds != null && resource.TagIds.Count > 0)
                    {
                        torrent.TagIds ??= new List<int>();
                        torrent.TagIds = torrent.TagIds.Union(resource.TagIds).Distinct().ToList();
                        _torrentService.Update(torrent);
                        _eventLogService?.Info(id, "Tags", $"Added tags: {string.Join(", ", resource.TagIds)}");
                    }

                    break;
                }

            case "removetags":
                {
                    var torrent = _torrentService.Get(id);
                    if (torrent == null)
                    {
                        throw new KeyNotFoundException($"Torrent {id} not found");
                    }

                    if (resource.TagIds != null && resource.TagIds.Count > 0 && torrent.TagIds != null)
                    {
                        torrent.TagIds = torrent.TagIds.Except(resource.TagIds).ToList();
                        _torrentService.Update(torrent);
                        _eventLogService?.Info(id, "Tags", $"Removed tags: {string.Join(", ", resource.TagIds)}");
                    }

                    break;
                }

            case "setpriority":
                {
                    var torrent = _torrentService.Get(id);
                    if (torrent == null)
                    {
                        throw new KeyNotFoundException($"Torrent {id} not found");
                    }

                    if (resource.Priority.HasValue)
                    {
                        torrent.Priority = resource.Priority.Value;
                        _torrentService.Update(torrent);
                        _eventLogService?.Info(id, "Priority", $"Priority set to {resource.Priority.Value}");
                    }

                    break;
                }

            case "setspeedlimits":
                {
                    var torrent = _torrentService.Get(id);
                    if (torrent == null)
                    {
                        throw new KeyNotFoundException($"Torrent {id} not found");
                    }

                    if (resource.UploadLimit.HasValue)
                    {
                        torrent.UploadLimit = resource.UploadLimit.Value;
                    }

                    if (resource.DownloadLimit.HasValue)
                    {
                        torrent.DownloadLimit = resource.DownloadLimit.Value;
                    }

                    _torrentService.Update(torrent);
                    _eventLogService?.Info(id, "Limits", $"Limits updated: Upload={torrent.UploadLimit} KB/s, Download={torrent.DownloadLimit} KB/s");
                    break;
                }

            default:
                throw new ArgumentException($"Unknown action: {resource.Action}");
        }
    }

    private void LogUpdateTransitions(Torrent existing, TorrentResource resource)
    {
        if (resource.ForceCompleted && !existing.ForceCompleted)
        {
            _eventLogService.Info(existing.Id, "Edit", "Marked as force-completed (100%)");
        }

        if (resource.ForceStart.HasValue && resource.ForceStart.Value != existing.ForceStart)
        {
            _eventLogService.Info(existing.Id, "Edit", resource.ForceStart.Value ? "Force start enabled" : "Force start disabled");
        }

        if (resource.SuperSeeding.HasValue && resource.SuperSeeding.Value != existing.SuperSeeding)
        {
            _eventLogService.Info(existing.Id, "Edit", resource.SuperSeeding.Value ? "Super seeding enabled" : "Super seeding disabled");
        }

        if (!string.IsNullOrEmpty(resource.Status) &&
            !string.Equals(resource.Status, existing.Status.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            _eventLogService.Info(existing.Id, "Status", $"Status changed: {existing.Status} -> {resource.Status}");
        }
    }

    [HttpPost("{torrentId:int}/trackers/{trackerId:int}/announce")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult AnnounceTracker(int torrentId, int trackerId)
    {
        var torrent = _torrentService.Get(torrentId);
        if (torrent == null)
        {
            return NotFound();
        }

        var trackers = _trackerEntryService.GetByTorrentId(torrentId);
        var target = trackers.FirstOrDefault(t => t.Id == trackerId);
        if (target == null)
        {
            return NotFound();
        }

        if (_trackerAnnounceService == null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Tracker announce service is not available");
        }

        var results = TriggerAnnounceInternal(torrent, target);
        var res = results.FirstOrDefault();

        if (results.Count > 0 && results.All(r => !r.Success && r.RetryAfterSeconds > 0))
        {
            var retryAfter = results.Max(r => r.RetryAfterSeconds);
            if (HttpContext?.Response != null)
            {
                Response.Headers["Retry-After"] = retryAfter.ToString();
            }

            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                success = false,
                message = $"Rate limited: retry in {retryAfter}s",
                retryAfter,
                results,
                result = res
            });
        }

        return Ok(new
        {
            success = res?.Success ?? false,
            message = res != null
                ? (res.Success ? $"Announced to {target.Url} successfully ({res.Seeders} seeders, {res.Leechers} leechers, {res.PeersDiscovered} peers)" : $"Announce failed for {target.Url}: {res.FailureReason}")
                : $"Announce skipped for {target.Url}",
            result = res
        });
    }

    [HttpGet("{id:int}/logs")]
    public ActionResult<List<TorrentEventLogResource>> GetLogs(
        int id,
        [FromQuery] string level = null,
        [FromQuery] int count = 100)
    {
        var torrent = _torrentService.Get(id);
        if (torrent == null)
        {
            return NotFound();
        }

        if (count < 1)
        {
            count = 1;
        }

        if (count > 1000)
        {
            count = 1000;
        }

        int minimumRank;
        if (string.IsNullOrWhiteSpace(level))
        {
            minimumRank = LevelRank.Debug;
        }
        else
        {
            var parsedLevel = ParseLevelRank(level);
            if (!parsedLevel.HasValue)
            {
                return BadRequest(new { message = "Invalid log level." });
            }

            minimumRank = parsedLevel.Value;
        }

        var entries = _eventLogService.GetByTorrentId(id, count, minimumRank);

        var resources = entries.Select(ToResource).ToList();

        return Ok(resources);
    }

    private static int? ParseLevelRank(string level)
    {
        if (string.IsNullOrWhiteSpace(level))
        {
            return null;
        }

        return level.Trim().ToLowerInvariant() switch
        {
            "trace" => LevelRank.Trace,
            "debug" => LevelRank.Debug,
            "info" => LevelRank.Info,
            "warn" or "warning" => LevelRank.Warn,
            "error" => LevelRank.Error,
            "fatal" => LevelRank.Fatal,
            _ => null
        };
    }

    private static TorrentEventLogResource ToResource(TorrentEventLog log)
    {
        return new TorrentEventLogResource
        {
            Id = log.Id,
            TorrentId = log.TorrentId,
            TimeStamp = log.TimeStamp,
            Level = log.Level,
            Source = log.Source,
            Message = log.Message,
        };
    }

    private static void ApplyCategoryLimits(Torrent torrent, Category category)
    {
        if (torrent == null || category == null)
        {
            return;
        }

        if (category.DefaultDownloadLimit > 0 && torrent.DownloadLimit <= 0)
        {
            torrent.DownloadLimit = category.DefaultDownloadLimit;
        }

        if (category.DefaultUploadLimit > 0 && torrent.UploadLimit <= 0)
        {
            torrent.UploadLimit = category.DefaultUploadLimit;
        }
    }
}

public record TorrentUploadFailure(string FileName, string Reason);

public record TorrentUploadResult(List<TorrentResource> Added, List<TorrentUploadFailure> Failed);

public class AddTorrentTrackerResource
{
    public string Url { get; set; } = string.Empty;
    public int Tier { get; set; } = 1;
}

public class UpdateTorrentTrackerResource
{
    public int? Tier { get; set; }
    public bool? Enabled { get; set; }
}
