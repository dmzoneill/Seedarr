using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Core.ArrIntegration;
using NzbDrone.Core.Jobs;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.MediaEnrichment;

public class MediaPosterRefreshTask : IScheduledTask, IHandle<ApplicationStartedEvent>
{
    private const int EnrichBatchSize = 100;
    private const int CacheBatchSize = 80;

    private readonly IArrMetadataEnricherService _enricherService;
    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly ITorrentMediaMetadataRepository _metadataRepository;
    private readonly IMediaEnrichmentService _enrichmentService;
    private readonly ITorrentRepository _torrentRepository;
    private readonly Logger _logger;
    private int _running;

    public int DefaultInterval => 2;

    public MediaPosterRefreshTask(
        IArrMetadataEnricherService enricherService,
        IDownloadHistoryRepository historyRepository,
        ITorrentMediaMetadataRepository metadataRepository,
        IMediaEnrichmentService enrichmentService,
        ITorrentRepository torrentRepository = null)
    {
        _enricherService = enricherService;
        _historyRepository = historyRepository;
        _metadataRepository = metadataRepository;
        _enrichmentService = enrichmentService;
        _torrentRepository = torrentRepository;
        _logger = LogManager.GetCurrentClassLogger();
    }

    public void Handle(ApplicationStartedEvent message)
    {
        Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20));
            while (true)
            {
                Execute(CancellationToken.None);
                await Task.Delay(TimeSpan.FromMinutes(DefaultInterval));
            }
        });
    }

    public void Execute(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_enricherService == null)
            {
                return;
            }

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
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private int CacheMissingPosters(CancellationToken cancellationToken)
    {
        if (_historyRepository == null || _metadataRepository == null || _enrichmentService == null)
        {
            return 0;
        }

        var cached = 0;
        var liveTorrentIds = _torrentRepository?.All()
            .Where(torrent => torrent != null && torrent.Id > 0)
            .Select(torrent => torrent.Id)
            .ToHashSet();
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
            if (liveTorrentIds != null && !liveTorrentIds.Contains(torrentId))
            {
                continue;
            }

            var existing = _metadataRepository.GetByTorrentId(torrentId);
            if (existing != null &&
                !string.IsNullOrWhiteSpace(existing.PosterLocalPath) &&
                File.Exists(existing.PosterLocalPath))
            {
                continue;
            }

            string localPath;
            try
            {
                localPath = _enrichmentService.CacheArtworkAsync(posterUrl, torrentId, "poster", cancellationToken)
                    .GetAwaiter()
                    .GetResult();
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Failed to cache poster for torrent {0}", torrentId);
                continue;
            }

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

            try
            {
                _metadataRepository.Upsert(row);
                cached++;
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Skipping poster metadata upsert for missing torrent {0}", torrentId);
            }
        }

        return cached;
    }
}
