using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Network.Vpn;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.Trackers.Http;
using NzbDrone.Core.Trackers.Udp;

namespace NzbDrone.Core.Trackers.MultiTracker;

public interface IMultiTrackerManager
{
    TrackerAnnounceResponse Announce(TrackerAnnounceRequest request, List<List<string>> announceList);
    TrackerAnnounceResponse Announce(TrackerAnnounceRequest request, List<List<string>> announceList, bool isPrivate);
    Task<TrackerAnnounceResponse> AnnounceAsync(TrackerAnnounceRequest request, List<List<string>> announceList, bool isPrivate = false, CancellationToken cancellationToken = default);
    TrackerScrapeResponse Scrape(string infoHash, List<List<string>> announceList);
    TrackerScrapeResponse Scrape(TrackerEntry entry, string infoHash);
    Task<TrackerScrapeResponse> ScrapeAsync(string infoHash, List<List<string>> announceList, CancellationToken cancellationToken = default);
    Task<TrackerScrapeResponse> ScrapeAsync(TrackerEntry entry, string infoHash, CancellationToken cancellationToken = default);
}

public class MultiTrackerManager : IMultiTrackerManager
{
    private readonly List<ITrackerProvider> _registeredTrackerProviders;
    private readonly ITrackerProviderFactory _trackerProviderFactory;
    private readonly IServiceFactory _serviceFactory;
    private readonly IConfigService _configService;
    private readonly IVpnKillSwitchService _vpnKillSwitchService;
    private readonly Logger _logger;
    private readonly ConcurrentDictionary<string, TrackerFailureState> _failureStates = new();
    private readonly ConcurrentDictionary<string, TrackerPerformanceState> _performanceStates = new();
    private ITrackerProvider _httpTracker;
    private ITrackerProvider _udpTracker;

    public MultiTrackerManager(
        IEnumerable<ITrackerProvider> trackerProviders,
        IConfigService configService,
        IServiceFactory serviceFactory,
        ITrackerProviderFactory trackerProviderFactory = null,
        IVpnKillSwitchService vpnKillSwitchService = null)
    {
        _registeredTrackerProviders = trackerProviders?.ToList() ?? new List<ITrackerProvider>();
        _httpTracker = _registeredTrackerProviders.FirstOrDefault(p => p.Name == "HTTP");
        _udpTracker = _registeredTrackerProviders.FirstOrDefault(p => p.Name == "UDP");
        _serviceFactory = serviceFactory;
        _trackerProviderFactory = trackerProviderFactory;

        _configService = configService;
        _vpnKillSwitchService = vpnKillSwitchService;
        _logger = LogManager.GetCurrentClassLogger();
    }

    private void EnsureTrackerProviders()
    {
        if (_httpTracker != null && _udpTracker != null)
        {
            return;
        }

        var providers = new List<ITrackerProvider>(_registeredTrackerProviders);

        if (_trackerProviderFactory != null)
        {
            providers.AddRange(_trackerProviderFactory.GetAvailableProviders());
        }

        if (_serviceFactory != null &&
            (!providers.Any(p => p.Name == "HTTP") || !providers.Any(p => p.Name == "UDP")))
        {
            providers.AddRange(_serviceFactory.BuildAll<ITrackerProvider>());
        }

        if (_serviceFactory != null)
        {
            if (!providers.Any(p => p.Name == "HTTP"))
            {
                var http = _serviceFactory.Build<HttpTrackerProvider>();
                if (http != null)
                {
                    providers.Add(http);
                }
            }

            if (!providers.Any(p => p.Name == "UDP"))
            {
                var udp = _serviceFactory.Build<UdpTrackerProvider>();
                if (udp != null)
                {
                    providers.Add(udp);
                }
            }
        }

        var distinctProviders = providers
            .Where(p => p != null)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        _httpTracker ??= distinctProviders.FirstOrDefault(p => p.Name == "HTTP");
        _udpTracker ??= distinctProviders.FirstOrDefault(p => p.Name == "UDP");
    }

    public static void ShuffleTier<T>(IList<T> list, Random random = null)
    {
        if (list == null || list.Count <= 1)
        {
            return;
        }

        var rng = random ?? Random.Shared;
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    public static void ShuffleTiers(List<List<string>> announceList, Random random = null)
    {
        if (announceList == null)
        {
            return;
        }

        foreach (var tier in announceList)
        {
            ShuffleTier(tier, random);
        }
    }

    public TrackerAnnounceResponse Announce(TrackerAnnounceRequest request, List<List<string>> announceList)
    {
        return AnnounceAsync(request, announceList, request?.IsPrivate ?? false).GetAwaiter().GetResult();
    }

    public TrackerAnnounceResponse Announce(TrackerAnnounceRequest request, List<List<string>> announceList, bool isPrivate)
    {
        return AnnounceAsync(request, announceList, isPrivate).GetAwaiter().GetResult();
    }

    public async Task<TrackerAnnounceResponse> AnnounceAsync(TrackerAnnounceRequest request, List<List<string>> announceList, bool isPrivate = false, CancellationToken cancellationToken = default)
    {
        if (_vpnKillSwitchService?.IsFailClosedActive == true)
        {
            _logger.Debug("VPN kill switch active; deferring tracker announce for {0}", request?.InfoHash);
            return new TrackerAnnounceResponse { Success = false, FailureReason = "VPN outage: announce deferred" };
        }

        if (request != null)
        {
            request.IsPrivate = isPrivate;
        }

        if (announceList == null || announceList.Count == 0 || announceList.All(t => t == null || t.Count == 0))
        {
            return new TrackerAnnounceResponse { Success = false, FailureReason = "No trackers available" };
        }

        // BEP 12: The order of trackers within each tier should be randomized when the torrent is started.
        if (request?.Event == AnnounceEvent.Started)
        {
            ShuffleTiers(announceList);
        }

        if (!_configService.MultiTrackerEnabled)
        {
            var firstTracker = announceList.FirstOrDefault(t => t != null && t.Count > 0)?.FirstOrDefault();
            if (firstTracker == null)
            {
                return new TrackerAnnounceResponse { Success = false, FailureReason = "No trackers available" };
            }

            return (await AnnounceToTrackerAsync(request, firstTracker, cancellationToken)).Response;
        }

        return await ExecuteTrackerOperationAsync(
            request.InfoHash,
            announceList,
            trackerUrl => AnnounceToTrackerAsync(request, trackerUrl, cancellationToken),
            () => new TrackerAnnounceResponse { Success = false, FailureReason = "All trackers failed" },
            true,
            isPrivate);
    }

    public TrackerScrapeResponse Scrape(TrackerEntry entry, string infoHash)
    {
        return ScrapeAsync(entry, infoHash).GetAwaiter().GetResult();
    }

    public async Task<TrackerScrapeResponse> ScrapeAsync(TrackerEntry entry, string infoHash, CancellationToken cancellationToken = default)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.Url))
        {
            return new TrackerScrapeResponse { Success = false, FailureReason = "Invalid tracker entry" };
        }

        if (_vpnKillSwitchService?.IsFailClosedActive == true)
        {
            _logger.Debug("VPN kill switch active; deferring tracker scrape for {0}", infoHash);
            return new TrackerScrapeResponse { Success = false, FailureReason = "VPN outage: scrape deferred" };
        }

        return (await ScrapeTrackerAsync(infoHash, entry.Url, cancellationToken)).Response;
    }

    public TrackerScrapeResponse Scrape(string infoHash, List<List<string>> announceList)
    {
        return ScrapeAsync(infoHash, announceList).GetAwaiter().GetResult();
    }

    public async Task<TrackerScrapeResponse> ScrapeAsync(string infoHash, List<List<string>> announceList, CancellationToken cancellationToken = default)
    {
        if (_vpnKillSwitchService?.IsFailClosedActive == true)
        {
            _logger.Debug("VPN kill switch active; deferring tracker scrape for {0}", infoHash);
            return new TrackerScrapeResponse { Success = false, FailureReason = "VPN outage: scrape deferred" };
        }

        if (announceList == null || announceList.Count == 0 || announceList.All(t => t == null || t.Count == 0))
        {
            return new TrackerScrapeResponse { Success = false, FailureReason = "No trackers available" };
        }

        if (!_configService.MultiTrackerEnabled)
        {
            var firstTracker = announceList.FirstOrDefault(t => t != null && t.Count > 0)?.FirstOrDefault();
            if (firstTracker == null)
            {
                return new TrackerScrapeResponse { Success = false, FailureReason = "No trackers available" };
            }

            return (await ScrapeTrackerAsync(infoHash, firstTracker, cancellationToken)).Response;
        }

        return await ExecuteTrackerOperationAsync(
            infoHash,
            announceList,
            trackerUrl => ScrapeTrackerAsync(infoHash, trackerUrl, cancellationToken),
            () => new TrackerScrapeResponse { Success = false, FailureReason = "All trackers failed" },
            false);
    }

    private async Task<TResponse> ExecuteTrackerOperationAsync<TResponse>(
        string infoHash,
        List<List<string>> announceList,
        Func<string, Task<(TResponse Response, bool IsNetworkError)>> operation,
        Func<TResponse> fallbackResponse,
        bool logBackoffSkip,
        bool isPrivate = false)
        where TResponse : class, ITrackerResponse
    {
        var announceToAllTiers = !isPrivate && _configService.AnnounceToAllTiers;
        var announceToAllInTier = !isPrivate && _configService.AnnounceToAllInTier;
        TResponse bestResponse = null;
        var failedResponses = new List<TResponse>();

        string primaryUrl = null;
        if (isPrivate)
        {
            primaryUrl = announceList.SelectMany(tier => tier).FirstOrDefault(url => !string.IsNullOrWhiteSpace(url));
        }

        foreach (var tier in announceList)
        {
            var tierCopy = tier.ToList();
            var tierHasSuccess = false;

            foreach (var trackerUrl in tierCopy)
            {
                if (isPrivate && !IsAuthorizedPrivateTrackerDomain(primaryUrl, trackerUrl))
                {
                    _logger.Warn("Private torrent {0} skipping unauthorized tracker: {1}", infoHash ?? "unknown", trackerUrl);
                    continue;
                }

                if (IsTrackerBackedOff(infoHash, trackerUrl))
                {
                    if (logBackoffSkip)
                    {
                        _logger.Debug("Tracker {0} is in backoff, skipping", trackerUrl);
                    }

                    continue;
                }

                var (response, isNetworkError) = await operation(trackerUrl);

                if (response != null && response.Success)
                {
                    tierHasSuccess = true;
                    ResetFailureState(infoHash, trackerUrl);

                    // BEP 12: In-Tier Promotion on Success
                    // "If a tracker in a tier succeeds, it is moved to the head of that tier for subsequent announces."
                    var currentIdx = tier.IndexOf(trackerUrl);
                    if (currentIdx > 0)
                    {
                        tier.RemoveAt(currentIdx);
                        tier.Insert(0, trackerUrl);
                    }

                    if (bestResponse == null)
                    {
                        bestResponse = response;
                        if (bestResponse is TrackerAnnounceResponse bestAnnounce)
                        {
                            foreach (var fr in failedResponses)
                            {
                                if (fr is TrackerAnnounceResponse fa && !bestAnnounce.TrackerResponses.Contains(fa))
                                {
                                    bestAnnounce.TrackerResponses.Add(fa);
                                }
                            }

                            if (!bestAnnounce.TrackerResponses.Contains(bestAnnounce))
                            {
                                bestAnnounce.TrackerResponses.Add(bestAnnounce);
                            }
                        }
                    }
                    else
                    {
                        // Deduplicate peers received across multiple tracker responses
                        if (bestResponse is TrackerAnnounceResponse targetAnnounce && response is TrackerAnnounceResponse srcAnnounce)
                        {
                            MergeAnnounceResponses(targetAnnounce, srcAnnounce);
                        }
                        else if (bestResponse is TrackerScrapeResponse targetScrape && response is TrackerScrapeResponse srcScrape)
                        {
                            targetScrape.Complete = Math.Max(targetScrape.Complete, srcScrape.Complete);
                            targetScrape.Incomplete = Math.Max(targetScrape.Incomplete, srcScrape.Incomplete);
                            targetScrape.Downloaded = Math.Max(targetScrape.Downloaded, srcScrape.Downloaded);
                        }
                    }

                    if (!announceToAllInTier)
                    {
                        break;
                    }
                }
                else
                {
                    RecordFailure(infoHash, trackerUrl, isNetworkError);
                    if (response != null)
                    {
                        if (bestResponse is TrackerAnnounceResponse bestAnnounce && response is TrackerAnnounceResponse srcAnnounce)
                        {
                            if (!bestAnnounce.TrackerResponses.Contains(srcAnnounce))
                            {
                                bestAnnounce.TrackerResponses.Add(srcAnnounce);
                            }
                        }
                        else
                        {
                            failedResponses.Add(response);
                        }
                    }
                }
            }

            if (tierHasSuccess && !announceToAllTiers)
            {
                return bestResponse;
            }
        }

        if (bestResponse != null)
        {
            return bestResponse;
        }

        var fallback = fallbackResponse();
        if (fallback is TrackerAnnounceResponse fbAnnounce)
        {
            foreach (var fr in failedResponses)
            {
                if (fr is TrackerAnnounceResponse fa && !fbAnnounce.TrackerResponses.Contains(fa))
                {
                    fbAnnounce.TrackerResponses.Add(fa);
                }
            }
        }

        return fallback;
    }

    private static void MergeAnnounceResponses(TrackerAnnounceResponse target, TrackerAnnounceResponse source)
    {
        if (target == null || source == null)
        {
            return;
        }

        if (!target.TrackerResponses.Contains(source))
        {
            target.TrackerResponses.Add(source);
        }

        target.Complete = Math.Max(target.Complete, source.Complete);
        target.Incomplete = Math.Max(target.Incomplete, source.Incomplete);

        if (source.Interval > 0 && (target.Interval <= 0 || source.Interval < target.Interval))
        {
            target.Interval = source.Interval;
        }

        if (source.MinInterval > 0 && (target.MinInterval <= 0 || source.MinInterval < target.MinInterval))
        {
            target.MinInterval = source.MinInterval;
        }

        if (source.Peers != null && source.Peers.Count > 0)
        {
            target.Peers ??= new List<TrackerPeer>();
            var existingKeys = new HashSet<string>(
                target.Peers.Select(p => $"{p.Ip}:{p.Port}"),
                StringComparer.OrdinalIgnoreCase);

            foreach (var peer in source.Peers)
            {
                if (peer != null && existingKeys.Add($"{peer.Ip}:{peer.Port}"))
                {
                    target.Peers.Add(peer);
                }
            }
        }
    }

    private async Task<(TrackerAnnounceResponse Response, bool IsNetworkError)> AnnounceToTrackerAsync(TrackerAnnounceRequest request, string trackerUrl, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var trackerRequest = request.Clone(trackerUrl);
            var provider = GetProvider(trackerUrl);
            if (provider == null)
            {
                return (new TrackerAnnounceResponse { Success = false, FailureReason = "Unknown tracker protocol", TrackerUrl = trackerUrl }, true);
            }

            var response = await provider.AnnounceAsync(trackerRequest, cancellationToken);
            sw.Stop();
            var responseTimeMs = sw.ElapsedMilliseconds;

            if (response != null)
            {
                response.TrackerUrl ??= trackerUrl;
                response.ResponseTimeMs = responseTimeMs;
                RecordResponseTime(request.InfoHash, trackerUrl, responseTimeMs);
            }

            if (response != null && !response.Success)
            {
                _logger.Warn("Tracker {0} failed: {1}", trackerUrl, response.FailureReason);
            }

            var isNetwork = IsNetworkError(response?.FailureReason);
            return (response, isNetwork);
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.Warn(ex, "Tracker {0} error", trackerUrl);
            return (new TrackerAnnounceResponse { Success = false, FailureReason = ex.Message, TrackerUrl = trackerUrl, ResponseTimeMs = sw.ElapsedMilliseconds }, true);
        }
    }

    private async Task<(TrackerScrapeResponse Response, bool IsNetworkError)> ScrapeTrackerAsync(string infoHash, string trackerUrl, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var provider = GetProvider(trackerUrl);
            if (provider == null)
            {
                return (new TrackerScrapeResponse { Success = false, FailureReason = "Unknown tracker protocol" }, true);
            }

            var response = await provider.ScrapeAsync(infoHash, trackerUrl, cancellationToken);
            sw.Stop();

            if (response != null)
            {
                RecordResponseTime(infoHash, trackerUrl, sw.ElapsedMilliseconds);
            }

            var isNetwork = IsNetworkError(response?.FailureReason);
            return (response, isNetwork);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.Warn(ex, "Scrape {0} error", trackerUrl);
            return (new TrackerScrapeResponse { Success = false, FailureReason = ex.Message }, true);
        }
    }

    private bool IsTrackerBackedOff(string trackerUrl)
    {
        return IsTrackerBackedOff(null, trackerUrl);
    }

    private bool IsTrackerBackedOff(string infoHash, string trackerUrl)
    {
        if (!_configService.MultiTrackerFailoverEnabled)
        {
            return false;
        }

        if (IsKeyBackedOff(trackerUrl))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(infoHash))
        {
            var torrentKey = GetTorrentKey(infoHash, trackerUrl);
            return IsKeyBackedOff(torrentKey);
        }

        return false;
    }

    private bool IsKeyBackedOff(string key)
    {
        if (!_failureStates.TryGetValue(key, out var state))
        {
            return false;
        }

        var maxFailures = _configService.FailoverMaxConsecutiveFailures > 0
            ? _configService.FailoverMaxConsecutiveFailures
            : 5;

        if (state.IsDisabled)
        {
            return true;
        }

        if (state.ConsecutiveFailures < maxFailures)
        {
            return false;
        }

        return DateTime.UtcNow < state.BackoffUntil;
    }

    public bool IsTrackerDisabled(string trackerUrl)
    {
        return IsTrackerDisabled(null, trackerUrl);
    }

    public bool IsTrackerDisabled(string infoHash, string trackerUrl)
    {
        if (IsKeyDisabled(trackerUrl))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(infoHash))
        {
            return IsKeyDisabled(GetTorrentKey(infoHash, trackerUrl));
        }

        return false;
    }

    private bool IsKeyDisabled(string key)
    {
        if (!_failureStates.TryGetValue(key, out var state))
        {
            return false;
        }

        var maxFailures = _configService.FailoverMaxConsecutiveFailures > 0
            ? _configService.FailoverMaxConsecutiveFailures
            : 5;

        return state.IsDisabled || state.ConsecutiveFailures >= maxFailures;
    }

    public double GetAverageResponseTime(string trackerUrl)
    {
        return _performanceStates.TryGetValue(trackerUrl, out var state) ? state.AverageResponseTimeMs : 0.0;
    }

    public double GetLastResponseTime(string trackerUrl)
    {
        return _performanceStates.TryGetValue(trackerUrl, out var state) ? state.LastResponseTimeMs : 0.0;
    }

    public static double CalculateResponseTimeEma(double responseTimeMs, double currentEma, double alpha = 0.2)
    {
        if (currentEma <= 0)
        {
            return responseTimeMs;
        }

        return (alpha * responseTimeMs) + ((1.0 - alpha) * currentEma);
    }

    private void RecordResponseTime(string infoHash, string trackerUrl, double responseTimeMs)
    {
        var state = _performanceStates.GetOrAdd(trackerUrl, _ => new TrackerPerformanceState());
        state.RecordResponseTime(responseTimeMs);

        if (!string.IsNullOrWhiteSpace(infoHash))
        {
            var torrentKey = GetTorrentKey(infoHash, trackerUrl);
            var torrentState = _performanceStates.GetOrAdd(torrentKey, _ => new TrackerPerformanceState());
            torrentState.RecordResponseTime(responseTimeMs);
        }
    }

    private void RecordFailure(string trackerUrl)
    {
        RecordFailure(null, trackerUrl, isNetworkError: true);
    }

    private void RecordFailure(string infoHash, string trackerUrl, bool isNetworkError = false)
    {
        if (!_configService.MultiTrackerFailoverEnabled)
        {
            return;
        }

        var key = (isNetworkError || string.IsNullOrWhiteSpace(infoHash))
            ? trackerUrl
            : GetTorrentKey(infoHash, trackerUrl);

        var state = _failureStates.GetOrAdd(key, _ => new TrackerFailureState());
        var failures = state.IncrementFailures();

        var baseSeconds = _configService.FailoverBackoffBaseSeconds > 0
            ? _configService.FailoverBackoffBaseSeconds
            : 60;
        var maxBackoffSeconds = _configService.FailoverMaxBackoffSeconds > 0
            ? _configService.FailoverMaxBackoffSeconds
            : 3600;
        var maxFailures = _configService.FailoverMaxConsecutiveFailures > 0
            ? _configService.FailoverMaxConsecutiveFailures
            : 5;

        // Exponential backoff per tracker on failure (base 60s, max 3600s)
        var exponent = Math.Min(Math.Max(0, failures - 1), 10);
        var backoffSeconds = Math.Min(baseSeconds * Math.Pow(2, exponent), maxBackoffSeconds);
        state.BackoffUntil = DateTime.UtcNow.AddSeconds(backoffSeconds);

        // Auto-disable after 5 consecutive failures
        if (failures >= maxFailures)
        {
            state.IsDisabled = true;
            _logger.Warn(
                "Tracker {0} auto-disabled after {1} consecutive failures (key: {2})",
                trackerUrl,
                failures,
                key);
        }
        else
        {
            _logger.Warn(
                "Tracker {0} backed off for {1:F0}s after failure #{2} (key: {3})",
                trackerUrl,
                backoffSeconds,
                failures,
                key);
        }

        if (_failureStates.Count > 1000)
        {
            PurgeExpiredFailureStates();
        }
    }

    private void PurgeExpiredFailureStates()
    {
        var now = DateTime.UtcNow;
        var staleKeys = _failureStates
            .Where(kvp => !kvp.Value.IsDisabled && kvp.Value.BackoffUntil != DateTime.MinValue && kvp.Value.BackoffUntil < now)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in staleKeys)
        {
            _failureStates.TryRemove(key, out _);
        }
    }

    private void ResetFailureState(string trackerUrl)
    {
        ResetFailureState(null, trackerUrl);
    }

    private void ResetFailureState(string infoHash, string trackerUrl)
    {
        _failureStates.TryRemove(trackerUrl, out _);

        if (!string.IsNullOrWhiteSpace(infoHash))
        {
            _failureStates.TryRemove(GetTorrentKey(infoHash, trackerUrl), out _);
        }
    }

    private static string GetTorrentKey(string infoHash, string trackerUrl)
    {
        return $"{infoHash.ToLowerInvariant()}@{trackerUrl}";
    }

    private static bool IsNetworkError(string failureReason)
    {
        if (string.IsNullOrWhiteSpace(failureReason))
        {
            return true;
        }

        var lower = failureReason.ToLowerInvariant();

        if (lower.Contains("torrent") ||
            lower.Contains("hash") ||
            lower.Contains("passkey") ||
            lower.Contains("unregistered") ||
            lower.Contains("not registered"))
        {
            return false;
        }

        if (lower.Contains("timeout") ||
            lower.Contains("timed out") ||
            lower.Contains("connection") ||
            lower.Contains("socket") ||
            lower.Contains("unreachable") ||
            lower.Contains("refused") ||
            lower.Contains("reset") ||
            lower.Contains("dns") ||
            lower.Contains("host") ||
            lower.Contains("network") ||
            lower.Contains("gateway") ||
            lower.Contains("unavailable") ||
            lower.Contains("protocol") ||
            lower == "error")
        {
            return true;
        }

        return false;
    }

    public static bool IsAuthorizedPrivateTrackerDomain(string primaryUrl, string trackerUrl)
    {
        if (string.IsNullOrWhiteSpace(primaryUrl) || string.IsNullOrWhiteSpace(trackerUrl))
        {
            return false;
        }

        if (string.Equals(primaryUrl, trackerUrl, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!Uri.TryCreate(primaryUrl, UriKind.Absolute, out var primaryUri) ||
            !Uri.TryCreate(trackerUrl, UriKind.Absolute, out var trackerUri))
        {
            return false;
        }

        var primaryHost = primaryUri.Host.ToLowerInvariant();
        var trackerHost = trackerUri.Host.ToLowerInvariant();

        if (primaryHost == trackerHost)
        {
            return true;
        }

        var primaryDomain = GetRootDomain(primaryHost);
        var trackerDomain = GetRootDomain(trackerHost);

        return !string.IsNullOrEmpty(primaryDomain) &&
            string.Equals(primaryDomain, trackerDomain, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetRootDomain(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return string.Empty;
        }

        var parts = host.Split('.');
        if (parts.Length >= 2)
        {
            return $"{parts[^2]}.{parts[^1]}";
        }

        return host;
    }

    private ITrackerProvider GetProvider(string url)
    {
        EnsureTrackerProviders();

        if (url.StartsWith("udp://", StringComparison.OrdinalIgnoreCase))
        {
            return _udpTracker;
        }

        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return _httpTracker;
        }

        _logger.Warn("Unknown tracker protocol: {0}", url);
        return null;
    }

    private class TrackerFailureState
    {
        private int _consecutiveFailures;
        public int ConsecutiveFailures => Volatile.Read(ref _consecutiveFailures);
        public bool IsDisabled { get; set; }
        private long _backoffUntilTicks;

        public DateTime BackoffUntil
        {
            get => new DateTime(Interlocked.Read(ref _backoffUntilTicks));
            set => Interlocked.Exchange(ref _backoffUntilTicks, value.Ticks);
        }

        public int IncrementFailures() => Interlocked.Increment(ref _consecutiveFailures);
    }

    private class TrackerPerformanceState
    {
        public double AverageResponseTimeMs { get; set; }
        public double LastResponseTimeMs { get; set; }

        public void RecordResponseTime(double responseTimeMs, double alpha = 0.2)
        {
            LastResponseTimeMs = responseTimeMs;
            if (AverageResponseTimeMs <= 0)
            {
                AverageResponseTimeMs = responseTimeMs;
            }
            else
            {
                AverageResponseTimeMs = (alpha * responseTimeMs) + ((1.0 - alpha) * AverageResponseTimeMs);
            }
        }
    }
}
