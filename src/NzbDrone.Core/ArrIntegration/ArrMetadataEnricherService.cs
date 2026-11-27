using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Core.MediaEnrichment;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.ArrIntegration
{
    public class ArrMetadataEnricherService : IArrMetadataEnricherService
    {
        public static readonly TimeSpan PosterLookupRetryAfter = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan UnreachableProviderRetryAfter = TimeSpan.FromMinutes(5);

        private readonly IArrConnectionFactory _connectionFactory;
        private readonly IDownloadHistoryRepository _downloadHistoryRepository;
        private readonly ITorrentRepository _torrentRepository;
        private readonly Func<ArrConnectionDefinition, IArrConnection> _providerFactory;
        private readonly ConcurrentDictionary<string, MediaMetadata> _mediaDetailsCache = new();
        private readonly ConcurrentDictionary<int, DateTime> _posterLookupMisses = new();
        private readonly ConcurrentDictionary<int, DateTime> _unreachableUntil = new();
        private readonly Logger _logger;

        public ArrMetadataEnricherService(
            IArrConnectionFactory connectionFactory,
            IDownloadHistoryRepository downloadHistoryRepository,
            ITorrentRepository torrentRepository = null,
            Func<ArrConnectionDefinition, IArrConnection> providerFactory = null)
        {
            _connectionFactory = connectionFactory;
            _downloadHistoryRepository = downloadHistoryRepository;
            _torrentRepository = torrentRepository;
            _providerFactory = providerFactory;
            _logger = LogManager.GetCurrentClassLogger();
        }

        public Dictionary<string, ArrHistoryRecord> PreFetchDownloadHistories(
            CancellationToken cancellationToken = default)
        {
            var cache = new Dictionary<string, ArrHistoryRecord>(StringComparer.OrdinalIgnoreCase);
            var definitions = _connectionFactory?.All();
            if (definitions == null)
            {
                return cache;
            }

            foreach (var def in definitions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!def.Enable || IsProviderUnreachable(def))
                {
                    continue;
                }

                var provider = CreateProvider(def);
                if (provider == null)
                {
                    continue;
                }

                try
                {
                    var records = provider.GetDownloadHistoryAsync(cancellationToken).GetAwaiter().GetResult();
                    if (records != null)
                    {
                        foreach (var rec in records)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (!string.IsNullOrWhiteSpace(rec.InfoHash))
                            {
                                var normalized = rec.InfoHash.Trim().ToLowerInvariant();
                                cache.TryAdd(normalized, new ArrHistoryRecord(rec, def));
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    MarkProviderUnreachable(def, ex);
                    _logger.Warn(ex, "Failed to query download history from {0} during batch pre-fetch", def.Name);
                }
            }

            return cache;
        }

        public MediaMetadata EnrichHistoryEntry(int historyId) =>
            EnrichHistoryEntry(historyId, null);

        public MediaMetadata EnrichHistoryEntry(
            int historyId,
            IReadOnlyDictionary<string, ArrHistoryRecord> cachedHistories,
            CancellationToken cancellationToken = default)
        {
            var history = _downloadHistoryRepository.Get(historyId);
            if (history == null)
            {
                return null;
            }

            if (cachedHistories != null)
            {
                if (!string.IsNullOrWhiteSpace(history.InfoHash))
                {
                    var normalized = history.InfoHash.Trim().ToLowerInvariant();
                    if (cachedHistories.TryGetValue(normalized, out var match) && match != null)
                    {
                        var metadata = FetchMetadataForRecord(match.Record, match.Definition, cancellationToken);
                        if (metadata != null)
                        {
                            history.DataJson = SeriesPosterPropagator.MergeMetadata(history.DataJson, metadata);
                            if (string.IsNullOrEmpty(history.Source))
                            {
                                history.Source = match.Definition.ArrType;
                            }

                            _downloadHistoryRepository.Update(history);
                            return metadata;
                        }
                    }
                }

                return LookupAndEnrichByTitle(history, cancellationToken);
            }

            var definitions = _connectionFactory.All();

            // Step 1: Query connected Arr download history for matching info_hash
            foreach (var def in definitions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!def.Enable || IsProviderUnreachable(def))
                {
                    continue;
                }

                var provider = CreateProvider(def);
                if (provider == null)
                {
                    continue;
                }

                try
                {
                    var records = provider.GetDownloadHistoryAsync(cancellationToken).GetAwaiter().GetResult()
                        ?? new List<ArrDownloadRecord>();
                    foreach (var rec in records)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (string.Equals(rec.InfoHash, history.InfoHash, StringComparison.OrdinalIgnoreCase))
                        {
                            var metadata = FetchMetadataForRecord(rec, def, cancellationToken);
                            if (metadata != null)
                            {
                                history.DataJson = SeriesPosterPropagator.MergeMetadata(history.DataJson, metadata);
                                if (string.IsNullOrEmpty(history.Source))
                                {
                                    history.Source = def.ArrType;
                                }

                                _downloadHistoryRepository.Update(history);
                                return metadata;
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    MarkProviderUnreachable(def, ex);
                    _logger.Warn(ex, "Failed to query {0} during metadata enrichment for history {1}", def.Name, historyId);
                }
            }

            // Step 2: Fallback to smart title-based lookup on Sonarr, Radarr, or Lidarr
            return LookupAndEnrichByTitle(history, cancellationToken);
        }

        public MediaMetadata LookupAndEnrichByTitle(
            DownloadHistory history,
            CancellationToken cancellationToken = default)
        {
            if (history == null || string.IsNullOrWhiteSpace(history.Title))
            {
                return null;
            }

            var cleanTitle = CleanReleaseTitle(history.Title);
            if (string.IsNullOrWhiteSpace(cleanTitle))
            {
                return null;
            }

            var guessedArrType = MediaEnrichmentService.GuessArrType(history.Source, history.Title);
            var definitions = _connectionFactory.All()
                .Where(d => d.Enable && !IsProviderUnreachable(d))
                .OrderByDescending(d => string.Equals(d.ArrType, guessedArrType, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var def in definitions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var provider = CreateProvider(def);
                if (provider == null)
                {
                    continue;
                }

                try
                {
                    var metadata = provider.LookupMediaAsync(cleanTitle, cancellationToken).GetAwaiter().GetResult();
                    if (metadata != null)
                    {
                        history.DataJson = SeriesPosterPropagator.MergeMetadata(history.DataJson, metadata);
                        if (string.IsNullOrEmpty(history.Source))
                        {
                            history.Source = def.ArrType;
                        }

                        _downloadHistoryRepository.Update(history);
                        _logger.Info("Enriched metadata for '{0}' via {1} title lookup", history.Title, def.ArrType);
                        return metadata;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    MarkProviderUnreachable(def, ex);
                    _logger.Debug(ex, "Title lookup on {0} for '{1}' failed", def.Name, cleanTitle);
                }
            }

            return null;
        }

        public MediaMetadata FetchMetadataForRecord(
            ArrDownloadRecord record,
            ArrConnectionDefinition definition,
            CancellationToken cancellationToken = default)
        {
            if (record == null || definition == null)
            {
                return null;
            }

            if (!record.MediaId.HasValue)
            {
                return null;
            }

            var cacheKey = $"{definition.Id}:{record.MediaId.Value}";
            if (_mediaDetailsCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            var provider = CreateProvider(definition);
            if (provider == null)
            {
                return null;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var metadata = provider.GetMediaDetailsAsync(
                    record.MediaId.Value,
                    cancellationToken).GetAwaiter().GetResult();
                if (metadata != null)
                {
                    if (string.IsNullOrEmpty(metadata.Title))
                    {
                        metadata.Title = record.Title;
                    }

                    _mediaDetailsCache[cacheKey] = metadata;
                }

                return metadata;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Error fetching media details for record {0}", record.Title);
                return null;
            }
        }

        public void EnrichAll()
        {
            _mediaDetailsCache.Clear();
            var all = _downloadHistoryRepository.All();
            var toEnrich = all.Where(item => string.IsNullOrEmpty(item.DataJson)).ToList();
            if (toEnrich.Count > 0)
            {
                var cachedHistories = PreFetchDownloadHistories();
                foreach (var item in toEnrich)
                {
                    EnrichHistoryEntry(item.Id, cachedHistories);
                }
            }

            PropagateSeriesPosters();
        }

        public int PropagateSeriesPosters()
        {
            var all = _downloadHistoryRepository.All() ?? Enumerable.Empty<DownloadHistory>();
            var updated = SeriesPosterPropagator.Apply(all);
            foreach (var row in updated)
            {
                _downloadHistoryRepository.Update(row);
            }

            if (updated.Count > 0)
            {
                _logger.Info("Copied series posters onto {0} episode(s) that were still using the default artwork", updated.Count);
            }

            return updated.Count;
        }

        public int EnrichMissingPosters(int batchSize)
        {
            if (batchSize <= 0)
            {
                return 0;
            }

            var utcNow = DateTime.UtcNow;
            var missing = (_downloadHistoryRepository.All() ?? Enumerable.Empty<DownloadHistory>())
                .Where(item => item != null &&
                    !SeriesPosterPropagator.HasPoster(item.DataJson) &&
                    ShouldRetryPosterLookup(PosterMissAt(item.Id), utcNow))
                .OrderByDescending(item => item.DateAdded)
                .Take(batchSize)
                .ToList();
            if (missing.Count == 0)
            {
                return PropagateSeriesPosters();
            }

            _mediaDetailsCache.Clear();
            var cachedHistories = PreFetchDownloadHistories();
            var enriched = 0;
            foreach (var item in missing)
            {
                var metadata = EnrichHistoryEntry(item.Id, cachedHistories);
                if (metadata != null && !string.IsNullOrWhiteSpace(metadata.PosterUrl))
                {
                    enriched++;
                    _posterLookupMisses.TryRemove(item.Id, out _);
                }
                else
                {
                    _posterLookupMisses[item.Id] = DateTime.UtcNow;
                }
            }

            return enriched + PropagateSeriesPosters();
        }

        public int ReconcileAndEnrichAll()
        {
            _mediaDetailsCache.Clear();
            var allTorrents = _torrentRepository.All().ToList();
            var reconciledCount = 0;
            var enrichedCount = 0;

            var toEnrich = new List<DownloadHistory>();

            foreach (var torrent in allTorrents)
            {
                if (string.IsNullOrWhiteSpace(torrent.InfoHash))
                {
                    continue;
                }

                var existing = _downloadHistoryRepository.FindByInfoHash(torrent.InfoHash);
                if (existing == null)
                {
                    existing = new DownloadHistory
                    {
                        TorrentId = torrent.Id,
                        Title = torrent.Name ?? torrent.InfoHash,
                        InfoHash = torrent.InfoHash.ToLowerInvariant(),
                        TotalSize = torrent.TotalSize,
                        DateAdded = torrent.DateAdded != default ? torrent.DateAdded : DateTime.UtcNow,
                        Uploaded = torrent.Uploaded,
                        Downloaded = torrent.Downloaded,
                        Ratio = torrent.Ratio,
                        PrimaryTracker = torrent.TrackerUrl,
                        Status = "Active",
                        SeedingTime = torrent.SeedingTime,
                        Source = torrent.IsPrivate ? "Private Tracker" : "Public Tracker"
                    };

                    _downloadHistoryRepository.Insert(existing);
                    reconciledCount++;
                }

                if (string.IsNullOrEmpty(existing.DataJson))
                {
                    toEnrich.Add(existing);
                }
            }

            if (toEnrich.Count > 0)
            {
                var cachedHistories = PreFetchDownloadHistories();
                foreach (var history in toEnrich)
                {
                    var meta = EnrichHistoryEntry(history.Id, cachedHistories);
                    if (meta != null)
                    {
                        enrichedCount++;
                    }
                }
            }

            var propagated = PropagateSeriesPosters();
            _logger.Info("Reconciliation complete: {0} backfilled, {1} metadata enriched, {2} series posters copied", reconciledCount, enrichedCount, propagated);
            return reconciledCount + enrichedCount + propagated;
        }

        public static string CleanReleaseTitle(string rawTitle)
        {
            return ReleaseTitleParser.CleanTitle(rawTitle);
        }

        public static bool ShouldRetryPosterLookup(DateTime? lastMissUtc, DateTime utcNow)
        {
            return !lastMissUtc.HasValue || utcNow - lastMissUtc.Value >= PosterLookupRetryAfter;
        }

        private DateTime? PosterMissAt(int historyId)
        {
            return _posterLookupMisses.TryGetValue(historyId, out var missedAt) ? missedAt : null;
        }

        protected virtual IArrConnection CreateProvider(ArrConnectionDefinition definition)
        {
            if (definition == null)
            {
                return null;
            }

            if (_providerFactory != null)
            {
                var injected = _providerFactory(definition);
                if (ProviderMatchesDefinition(injected, definition))
                {
                    return ApplyDefinition(injected, definition);
                }

                if (injected != null)
                {
                    _logger.Debug(
                        "Ignoring injected {0} provider for '{1}' ({2}). DryIoc Func<IArrConnection> does not select by ArrType.",
                        injected.ArrType,
                        definition.Name,
                        definition.ArrType);
                }
            }

            IArrConnection provider;
            switch (definition.ArrType?.ToLowerInvariant())
            {
                case "sonarr":
                    provider = new SonarrConnection();
                    break;
                case "radarr":
                    provider = new RadarrConnection();
                    break;
                case "lidarr":
                    provider = new LidarrConnection();
                    break;
                case "readarr":
                    provider = new ReadarrConnection();
                    break;
                case "whisparr":
                    provider = new WhisparrConnection();
                    break;
                default:
                    return null;
            }

            return ApplyDefinition(provider, definition);
        }

        private static IArrConnection ApplyDefinition(IArrConnection provider, ArrConnectionDefinition definition)
        {
            if (provider == null || definition == null)
            {
                return provider;
            }

            if (!string.IsNullOrWhiteSpace(definition.Url))
            {
                provider.Url = ArrConnectionResources.NormalizeUrl(definition.Url);
            }

            provider.ApiKey = definition.ApiKey;
            provider.AcceptInvalidCertificates = definition.AcceptInvalidCertificates;
            provider.ConnectionId = definition.Id;
            return provider;
        }

        internal static bool ProviderMatchesDefinition(IArrConnection provider, ArrConnectionDefinition definition)
        {
            if (provider == null || definition == null)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(provider.ArrType))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(definition.ArrType) &&
                provider.ArrType.Equals(definition.ArrType, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(definition.Implementation) &&
                (provider.GetType().Name.Equals(definition.Implementation, StringComparison.OrdinalIgnoreCase) ||
                 provider.Name.Equals(definition.Implementation, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            return false;
        }

        private bool IsProviderUnreachable(ArrConnectionDefinition definition)
        {
            return definition != null &&
                _unreachableUntil.TryGetValue(definition.Id, out var until) &&
                until > DateTime.UtcNow;
        }

        private void MarkProviderUnreachable(ArrConnectionDefinition definition, Exception exception)
        {
            if (definition == null || exception == null || !IsConnectionFailure(exception))
            {
                return;
            }

            _unreachableUntil[definition.Id] = DateTime.UtcNow.Add(UnreachableProviderRetryAfter);
            _logger.Warn(
                "Skipping {0} for {1} minutes after connection failure: {2}",
                definition.Name,
                UnreachableProviderRetryAfter.TotalMinutes,
                exception.Message);
        }

        internal static bool IsConnectionFailure(Exception exception)
        {
            for (var current = exception; current != null; current = current.InnerException)
            {
                if (current is System.Net.Http.HttpRequestException ||
                    current is System.Net.Sockets.SocketException ||
                    (current.Message?.Contains("Connection refused", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
