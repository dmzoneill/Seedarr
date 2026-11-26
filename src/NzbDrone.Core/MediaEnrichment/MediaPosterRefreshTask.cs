using System;
using System.IO;
using System.Linq;
using System.Threading;
using NLog;
using NzbDrone.Core.ArrIntegration;
using NzbDrone.Core.Jobs;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.MediaEnrichment;

public class MediaPosterRefreshTask : IScheduledTask
{
    private const int EnrichBatchSize = 100;
    private const int CacheBatchSize = 50;

    private readonly IArrMetadataEnricherService _enricherService;
    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly ITorrentMediaMetadataRepository _metadataRepository;
    private readonly IMediaEnrichmentService _enrichmentService;
    private readonly Logger _logger;

    public int DefaultInterval => 5;

    public MediaPosterRefreshTask(
        IArrMetadataEnricherService enricherService,
        IDownloadHistoryRepository historyRepository = null,
        ITorrentMediaMetadataRepository metadataRepository = null,
        IMediaEnrichmentService enrichmentService = null)
    {
        _enricherService = enricherService;
        _historyRepository = historyRepository;
        _metadataRepository = metadataRepository;
        _enrichmentService = enrichmentService;
        _logger = LogManager.GetCurrentClassLogger();
    }

    public void Execute(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_enricherService == null)
        {
            return;
        }

        try
        {
            var copied = _enricherService.PropagateSeriesPosters();
            cancellationToken.ThrowIfCancellationRequested();
            var enriched = _enricherService.EnrichMissingPosters(EnrichBatchSize);
            cancellationToken.ThrowIfCancellationRequested();
            var cached = CacheMissingPosters(cancellationToken);
            _logger.Info(
                "Poster refresh finished: {0} sibling episode(s) updated, {1} newly enriched, {2} cached",
                copied,
                enriched,
                cached);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Poster refresh failed");
        }
    }

    private int CacheMissingPosters(CancellationToken cancellationToken)
    {
        if (_historyRepository == null || _metadataRepository == null || _enrichmentService == null)
        {
            return 0;
        }

        var cached = 0;
        var histories = _historyRepository.All()
            .Where(history => history != null && history.TorrentId.HasValue && history.TorrentId.Value > 0)
            .OrderByDescending(history => history.DateAdded);

        foreach (var history in histories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cached >= CacheBatchSize)
            {
                break;
            }

            if (!SeriesPosterPropagator.TryGetPosterUrl(history.DataJson, out var posterUrl))
            {
                continue;
            }

            var torrentId = history.TorrentId.Value;
            var existing = _metadataRepository.GetByTorrentId(torrentId);
            if (existing != null &&
                !string.IsNullOrWhiteSpace(existing.PosterLocalPath) &&
                File.Exists(existing.PosterLocalPath))
            {
                continue;
            }

            var localPath = _enrichmentService.CacheArtworkAsync(posterUrl, torrentId, "poster", cancellationToken)
                .GetAwaiter()
                .GetResult();
            if (string.IsNullOrWhiteSpace(localPath))
            {
                continue;
            }

            var row = existing ?? new TorrentMediaMetadata { TorrentId = torrentId };
            row.PosterUrl = posterUrl;
            row.PosterLocalPath = localPath;
            if (string.IsNullOrWhiteSpace(row.Title))
            {
                row.Title = history.Title;
            }

            _metadataRepository.Upsert(row);
            cached++;
        }

        return cached;
    }
}
