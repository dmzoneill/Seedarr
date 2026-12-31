using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BencodeNET.Objects;
using Microsoft.Extensions.Hosting;
using NLog;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.TrackerServer.Users;

namespace NzbDrone.Core.TrackerServer;

public class TrackerServer : BackgroundService, IHandle<ConfigSavedEvent>, IDisposable
{
    internal const int MaxHttpScrapeHashes = 74;
    internal const int PeerTrafficTtlMinutes = 45;
    internal const int MaxPeerTrafficEntries = 50000;

    private static readonly byte[] MissingParametersResponse = Encoding.ASCII.GetBytes("d14:failure reason25:Missing required parameterse");
    private static readonly byte[] InvalidParametersResponse = Encoding.ASCII.GetBytes("d14:failure reason18:Invalid parameterse");
    private static readonly byte[] MissingPasskeyResponse = Encoding.ASCII.GetBytes("d14:failure reason25:Missing announce passkeye");
    private static readonly byte[] InvalidPasskeyResponse = Encoding.ASCII.GetBytes("d14:failure reason27:Invalid or revoked passkeye");
    private static readonly byte[] UnregisteredTorrentResponse = Encoding.ASCII.GetBytes("d14:failure reason35:torrent not registered with trackere");

    private readonly IPeerDatabase _peerDatabase;
    private readonly IConfigService _configService;
    private readonly IScrapeCache _scrapeCache;
    private readonly ITrackerUserService _trackerUserService;
    private readonly ITorrentService _torrentService;
    private readonly Logger _logger;
    private readonly ConcurrentDictionary<string, RateLimitEntry> _rateLimits = new();
    private readonly ConcurrentDictionary<string, (long Uploaded, long Downloaded, DateTime LastSeenUtc)> _peerTraffic =
        new();
    private readonly object _listenerLock = new();

    private TcpListener _listener;
    private CancellationTokenSource _listenerCts;
    private bool _wasEnabled;

    public TrackerServer(IPeerDatabase peerDatabase, IConfigService configService)
        : this(peerDatabase, configService, new ScrapeCache(), null, null)
    {
    }

    public TrackerServer(IPeerDatabase peerDatabase, IConfigService configService, IScrapeCache scrapeCache)
        : this(peerDatabase, configService, scrapeCache, null, null)
    {
    }

    public TrackerServer(IPeerDatabase peerDatabase, IConfigService configService, ITrackerUserService trackerUserService)
        : this(peerDatabase, configService, new ScrapeCache(), trackerUserService, null)
    {
    }

    public TrackerServer(
        IPeerDatabase peerDatabase,
        IConfigService configService,
        IScrapeCache scrapeCache,
        ITrackerUserService trackerUserService)
        : this(peerDatabase, configService, scrapeCache, trackerUserService, null)
    {
    }

    public TrackerServer(
        IPeerDatabase peerDatabase,
        IConfigService configService,
        ITorrentService torrentService)
        : this(peerDatabase, configService, new ScrapeCache(), null, torrentService)
    {
    }

    public TrackerServer(
        IPeerDatabase peerDatabase,
        IConfigService configService,
        IScrapeCache scrapeCache,
        ITrackerUserService trackerUserService,
        ITorrentService torrentService)
    {
        _peerDatabase = peerDatabase;
        _configService = configService;
        _scrapeCache = scrapeCache ?? new ScrapeCache();
        _trackerUserService = trackerUserService;
        _torrentService = torrentService;
        _logger = LogManager.GetCurrentClassLogger();
    }

    public void Handle(ConfigSavedEvent message)
    {
        var isEnabled = _configService.TrackerServerEnabled && _configService.TrackerHttpEnabled;

        lock (_listenerLock)
        {
            if (isEnabled)
            {
                var currentPort = (_listener?.LocalEndpoint as IPEndPoint)?.Port;
                if (_listener != null && currentPort != _configService.TrackerHttpPort)
                {
                    StopListener();
                }

                if (_listener == null)
                {
                    _logger.Info("Tracker server starting listener");
                    StartListener();
                }
            }
            else if (_wasEnabled)
            {
                _logger.Info("Tracker server disabled via config change, stopping listener");
                StopListener();
            }
        }
    }

    public override void Dispose()
    {
        StopListener();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var isEnabled = _configService.TrackerServerEnabled && _configService.TrackerHttpEnabled;

        lock (_listenerLock)
        {
            _wasEnabled = isEnabled;
        }

        if (isEnabled)
        {
            StartListener();
        }
        else
        {
            _logger.Debug("Built-in tracker is disabled, waiting for config change");
        }

        // Keep the BackgroundService alive until application shutdown
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            _logger.Debug("HTTP tracker background service stopping due to cancellation");
        }
        finally
        {
            StopListener();
        }
    }

    private void StartListener()
    {
        lock (_listenerLock)
        {
            if (_listener != null)
            {
                return;
            }

            var port = _configService.TrackerHttpPort;
            var bindAddress = IPAddress.Parse(_configService.TrackerBindAddress);
            var listener = new TcpListener(bindAddress, port);
            if (bindAddress.Equals(IPAddress.IPv6Any))
            {
                listener.Server.DualMode = true;
            }

            try
            {
                listener.Start();
            }
            catch (SocketException ex)
            {
                _logger.Warn(ex, "Built-in HTTP tracker failed to bind {0}:{1}, skipping", bindAddress, port);
                return;
            }

            _listener = listener;
            _wasEnabled = true;
            _listenerCts = new CancellationTokenSource();
            _logger.Info("Built-in HTTP tracker listening on {0}:{1}", bindAddress, port);

            _ = Task.Run(() => AcceptLoop(_listener, _listenerCts.Token));
        }
    }

    private void StopListener()
    {
        lock (_listenerLock)
        {
            _wasEnabled = false;

            if (_listenerCts != null)
            {
                _listenerCts.Cancel();
            }

            if (_listener != null)
            {
                _listener.Stop();
                _listener = null;
                _logger.Info("Built-in HTTP tracker stopped");
            }

            Dispose(true);
        }
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        _listenerCts?.Dispose();
        _listenerCts = null;
    }

    private async Task AcceptLoop(TcpListener listener, CancellationToken ct)
    {
        var cleanupTimer = new Timer(
            _ =>
            {
                PurgeExpiredRateLimits();
                PruneStalePeerTraffic();
                _scrapeCache.PurgeExpired();
            },
            null,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(1));

        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync(ct);
                    _ = Task.Run(() => HandleRequest(client), ct);
                }
                catch (OperationCanceledException)
                {
                    _logger.Debug("HTTP tracker accept loop canceled");
                    break;
                }
                catch (ObjectDisposedException ex)
                {
                    _logger.Debug(ex, "HTTP tracker listener disposed during accept loop");
                    break;
                }
                catch (SocketException ex)
                {
                    if (ct.IsCancellationRequested)
                    {
                        _logger.Debug(ex, "HTTP tracker listener socket closed during cancellation");
                        break;
                    }

                    _logger.Debug(ex, "Transient HTTP tracker socket exception (error code: {0}); continuing accept loop", ex.SocketErrorCode);
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    _logger.Debug(ex, "HTTP tracker accept error");
                }
            }
        }
        finally
        {
            await cleanupTimer.DisposeAsync();
        }
    }

    private void HandleRequest(TcpClient client)
    {
        try
        {
            client.Client.ReceiveTimeout = 10000;
            var remoteEndpoint = (IPEndPoint)client.Client.RemoteEndPoint;
            var clientIp = remoteEndpoint.Address.ToString();

            using var networkStream = client.GetStream();
            using var stream = new BufferedStream(networkStream, 4096);

            var requestLine = ReadBoundedLine(stream, 2048);
            if (string.IsNullOrEmpty(requestLine))
            {
                return;
            }

            var parts = requestLine.Split(' ');
            if (parts.Length < 2 || parts[0] != "GET")
            {
                return;
            }

            var path = parts[1];
            var infoHash = ExtractInfoHash(path);

            // Drain remaining headers to prevent connection reset
            string line;
            while (!string.IsNullOrEmpty(line = ReadBoundedLine(stream, 1024)))
            {
                // Discard header lines
            }

            if (IsRateLimited(clientIp, infoHash))
            {
                var rateLimitHeaders = "HTTP/1.1 429 Too Many Requests\r\nContent-Type: text/plain\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                var rateLimitHeaderBytes = Encoding.ASCII.GetBytes(rateLimitHeaders);
                stream.Write(rateLimitHeaderBytes, 0, rateLimitHeaderBytes.Length);
                stream.Flush();
                return;
            }

            byte[] bodyBytes;

            if (path.StartsWith("/announce", StringComparison.OrdinalIgnoreCase))
            {
                bodyBytes = HandleAnnounce(path, remoteEndpoint);
            }
            else if (path.StartsWith("/scrape", StringComparison.OrdinalIgnoreCase))
            {
                if (!_configService.TrackerEnableScrape)
                {
                    bodyBytes = Encoding.ASCII.GetBytes("d14:failure reason15:Scrape disablede");
                }
                else
                {
                    bodyBytes = HandleScrape(path);
                }
            }
            else
            {
                bodyBytes = Encoding.ASCII.GetBytes("d14:failure reason13:Invalid requeste");
            }

            var httpHeaders = $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(httpHeaders);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }
        catch (Exception ex)
        {
            _logger.Debug(ex, "Tracker request error");
        }
        finally
        {
            client.Dispose();
        }
    }

    internal static string ReadBoundedLine(Stream stream, int maxLength)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(maxLength);
        try
        {
            var position = 0;

            while (position < maxLength)
            {
                var b = stream.ReadByte();

                if (b == -1)
                {
                    return position > 0 ? Encoding.Latin1.GetString(buffer, 0, position) : null;
                }

                if (b == '\n')
                {
                    return Encoding.Latin1.GetString(buffer, 0, position).TrimEnd('\r');
                }

                buffer[position++] = (byte)b;
            }

            return null; // Line too long, reject
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string ExtractInfoHash(string path)
    {
        var hashes = ExtractInfoHashes(path);
        return hashes.Count > 0 ? hashes[0] : null;
    }

    internal static List<string> ExtractInfoHashes(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return new List<string>();
        }

        var queryIndex = path.IndexOf('?');
        if (queryIndex < 0 || queryIndex >= path.Length - 1)
        {
            return new List<string>();
        }

        return ParseInfoHashes(path[(queryIndex + 1)..]);
    }

    internal static string ExtractPasskey(string path, Dictionary<string, string> parameters = null)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var queryIndex = path.IndexOf('?');
        var pathPart = queryIndex >= 0 ? path[..queryIndex] : path;

        if (pathPart.StartsWith("/announce/", StringComparison.OrdinalIgnoreCase))
        {
            var subPath = pathPart["/announce/".Length..];
            var segments = subPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length > 0 && !string.IsNullOrWhiteSpace(segments[0]))
            {
                try
                {
                    return Uri.UnescapeDataString(segments[0].Trim());
                }
                catch (UriFormatException)
                {
                    return segments[0].Trim();
                }
            }
        }

        if (parameters != null)
        {
            if (parameters.TryGetValue("passkey", out var queryPasskey) && !string.IsNullOrWhiteSpace(queryPasskey))
            {
                return queryPasskey.Trim();
            }
        }
        else if (queryIndex >= 0 && queryIndex < path.Length - 1)
        {
            var query = path[(queryIndex + 1)..];
            var parsed = ParseQueryString(query);
            if (parsed.TryGetValue("passkey", out var queryPasskey) && !string.IsNullOrWhiteSpace(queryPasskey))
            {
                return queryPasskey.Trim();
            }
        }

        return null;
    }

    private static (Dictionary<string, string> Parameters, string Error) ParseRequest(string path)
    {
        var queryIndex = path.IndexOf('?');
        if (queryIndex < 0)
        {
            return (null, "d14:failure reason20:Missing query stringe");
        }

        var query = path[(queryIndex + 1)..];
        return (ParseQueryString(query), null);
    }

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        foreach (var pair in query.Split('&'))
        {
            var eqIndex = pair.IndexOf('=');
            if (eqIndex > 0)
            {
                string key;
                try
                {
                    key = Uri.UnescapeDataString(pair[..eqIndex]);
                }
                catch (UriFormatException)
                {
                    key = pair[..eqIndex];
                }

                var rawValue = pair[(eqIndex + 1)..];

                if (string.Equals(key, "info_hash", StringComparison.OrdinalIgnoreCase))
                {
                    var rawBytes = DecodeUrlBytes(rawValue);
                    result[key] = NormalizeInfoHashToHex(rawBytes) ?? string.Empty;
                }
                else if (string.Equals(key, "peer_id", StringComparison.OrdinalIgnoreCase))
                {
                    var rawBytes = DecodeUrlBytes(rawValue);
                    result[key] = Encoding.Latin1.GetString(rawBytes);
                }
                else
                {
                    try
                    {
                        result[key] = Uri.UnescapeDataString(rawValue);
                    }
                    catch (UriFormatException)
                    {
                        result[key] = rawValue;
                    }
                }
            }
        }

        return result;
    }

    internal static List<string> ParseInfoHashes(string query)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        foreach (var pair in query.Split('&'))
        {
            var eqIndex = pair.IndexOf('=');
            if (eqIndex > 0)
            {
                string key;
                try
                {
                    key = Uri.UnescapeDataString(pair[..eqIndex]);
                }
                catch (UriFormatException)
                {
                    key = pair[..eqIndex];
                }

                if (string.Equals(key, "info_hash", StringComparison.OrdinalIgnoreCase))
                {
                    var rawValue = pair[(eqIndex + 1)..];
                    var rawBytes = DecodeUrlBytes(rawValue);
                    var normalized = NormalizeInfoHashToHex(rawBytes);
                    if (!string.IsNullOrEmpty(normalized))
                    {
                        result.Add(normalized);
                    }
                }
            }
        }

        return result;
    }

    private static byte[] DecodeUrlBytes(string encoded)
    {
        if (string.IsNullOrEmpty(encoded))
        {
            return Array.Empty<byte>();
        }

        var result = new List<byte>(encoded.Length);
        var i = 0;
        while (i < encoded.Length)
        {
            if (encoded[i] == '%' && i + 2 < encoded.Length)
            {
                var h1 = GetHexValue(encoded[i + 1]);
                var h2 = GetHexValue(encoded[i + 2]);
                if (h1 >= 0 && h2 >= 0)
                {
                    result.Add((byte)((h1 << 4) | h2));
                    i += 3;
                    continue;
                }
            }

            result.Add((byte)encoded[i]);
            i++;
        }

        return result.ToArray();
    }

    private static int GetHexValue(char c)
    {
        return c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1
        };
    }

    private static string NormalizeInfoHashToHex(byte[] rawBytes)
    {
        if (rawBytes == null)
        {
            return null;
        }

        if (rawBytes.Length == 20)
        {
            return Convert.ToHexString(rawBytes).ToLowerInvariant();
        }

        if (rawBytes.Length == 40 && IsHexBytes(rawBytes))
        {
            return Encoding.ASCII.GetString(rawBytes).ToLowerInvariant();
        }

        return null;
    }

    private static bool IsHexBytes(byte[] bytes)
    {
        foreach (var b in bytes)
        {
            if (!((b >= '0' && b <= '9') || (b >= 'a' && b <= 'f') || (b >= 'A' && b <= 'F')))
            {
                return false;
            }
        }

        return true;
    }

    private byte[] HandleAnnounce(string path, IPEndPoint remoteEndpoint)
    {
        var (parameters, error) = ParseRequest(path);
        var passkey = ExtractPasskey(path, parameters);

        if (_configService.TrackerPasskeyAuthEnabled)
        {
            if (string.IsNullOrWhiteSpace(passkey))
            {
                return MissingPasskeyResponse;
            }

            var user = _trackerUserService?.GetByPasskey(passkey);
            if (user == null || !user.IsEnabled || user.IsBanned)
            {
                return InvalidPasskeyResponse;
            }
        }

        if (error != null)
        {
            return Encoding.ASCII.GetBytes(error);
        }

        if (!parameters.TryGetValue("info_hash", out var infoHash) ||
            !parameters.TryGetValue("peer_id", out var peerId) ||
            !parameters.TryGetValue("port", out var portStr) ||
            !parameters.TryGetValue("uploaded", out var uploadedStr) ||
            !parameters.TryGetValue("downloaded", out var downloadedStr) ||
            !parameters.TryGetValue("left", out var leftStr))
        {
            return MissingParametersResponse;
        }

        if (string.IsNullOrEmpty(infoHash) ||
            infoHash.Length != 40 ||
            string.IsNullOrEmpty(peerId) ||
            peerId.Length != 20 ||
            !int.TryParse(portStr, out var port) || port < 1 || port > 65535 ||
            !long.TryParse(uploadedStr, out var uploaded) || uploaded < 0 ||
            !long.TryParse(downloadedStr, out var downloaded) || downloaded < 0 ||
            !long.TryParse(leftStr, out var left) || left < 0)
        {
            return InvalidParametersResponse;
        }

        if (_configService.TrackerPrivateMode)
        {
            var isRegistered = _torrentService != null && _torrentService.ExistsByInfoHash(infoHash);
            if (!isRegistered)
            {
                return UnregisteredTorrentResponse;
            }
        }

        var clientAddress = remoteEndpoint.Address.IsIPv4MappedToIPv6 ? remoteEndpoint.Address.MapToIPv4() : remoteEndpoint.Address;
        var peerIp = clientAddress.ToString();
        var eventType = parameters.GetValueOrDefault("event", "");

        if (string.Equals(eventType, "completed", StringComparison.OrdinalIgnoreCase))
        {
            _peerDatabase.RecordCompleted(infoHash);
        }

        if (string.Equals(eventType, "stopped", StringComparison.OrdinalIgnoreCase))
        {
            _peerDatabase.RemovePeer(infoHash, peerIp, port);
        }
        else
        {
            var isSeeder = left == 0;
            _peerDatabase.AddPeer(infoHash, peerIp, port, peerId, isSeeder);
        }

        _peerDatabase.IncrementAnnounces();

        if (!string.IsNullOrWhiteSpace(passkey) && _trackerUserService != null)
        {
            var trafficKey = $"{passkey}:{infoHash}:{peerId}";
            long uploadedDelta;
            long downloadedDelta;

            if (_peerTraffic.TryGetValue(trafficKey, out var prevTraffic))
            {
                uploadedDelta = uploaded >= prevTraffic.Uploaded ? uploaded - prevTraffic.Uploaded : uploaded;
                downloadedDelta = downloaded >= prevTraffic.Downloaded ? downloaded - prevTraffic.Downloaded : downloaded;
            }
            else
            {
                uploadedDelta = uploaded;
                downloadedDelta = downloaded;
            }

            _peerTraffic[trafficKey] = (uploaded, downloaded, DateTime.UtcNow);

            if (string.Equals(eventType, "stopped", StringComparison.OrdinalIgnoreCase))
            {
                _peerTraffic.TryRemove(trafficKey, out _);
            }

            _trackerUserService.RecordAnnounce(passkey, uploadedDelta, downloadedDelta);
        }

        var peers = TrackerPeerVisibility.ExcludeHiddenLoopback(_peerDatabase.GetPeers(infoHash), peerIp);
        var interval = _configService.TrackerAnnounceInterval;
        var maxPeers = _configService.TrackerMaxPeersPerAnnounce;

        IBObject peersObject;
        var compact = parameters.GetValueOrDefault("compact");
        if (compact == "0")
        {
            peersObject = BuildDictionaryPeers(peers, peerIp, port, maxPeers);
        }
        else
        {
            var compactPeers = BuildCompactPeers(peers, peerIp, port, maxPeers);
            peersObject = new BString(compactPeers);
        }

        var compactPeers6 = BuildCompactPeers6(peers, peerIp, port, maxPeers);

        if (_configService.TrackerLogAnnounces)
        {
            var returningPeersCount = peersObject is BList bList ? bList.Count : ((BString)peersObject).Value.Length / 6;
            _logger.Info(
                "HTTP announce for {0} from {1}:{2}, event={3}, returning {4} peers",
                infoHash,
                peerIp,
                port,
                eventType,
                returningPeersCount);
        }

        var minInterval = _configService.MinAnnounceIntervalSeconds;
        var stats = _peerDatabase.GetStats(infoHash) ?? new ScrapeStats();
        var dict = new BDictionary
        {
            ["interval"] = new BNumber(interval),
            ["min interval"] = new BNumber(minInterval),
            ["complete"] = new BNumber(stats.Complete),
            ["incomplete"] = new BNumber(stats.Incomplete),
            ["peers"] = peersObject,
            ["peers6"] = new BString(compactPeers6),
        };

        if (_configService.TrackerPrivateMode)
        {
            dict["private"] = new BNumber(1);
        }

        return dict.EncodeAsBytes();
    }

    private byte[] HandleScrape(string path)
    {
        if (!_configService.TrackerEnableScrape)
        {
            return Encoding.ASCII.GetBytes("d14:failure reason15:Scrape disablede");
        }

        var requestedInfoHash = path.Contains("info_hash=", StringComparison.OrdinalIgnoreCase);
        var infoHashes = ExtractInfoHashes(path);
        if (infoHashes.Count > MaxHttpScrapeHashes)
        {
            infoHashes = infoHashes.Take(MaxHttpScrapeHashes).ToList();
        }

        _peerDatabase.IncrementScrapes();

        if (requestedInfoHash && infoHashes.Count == 0)
        {
            return InvalidParametersResponse;
        }

        if (infoHashes.Count == 0)
        {
            return _scrapeCache.GetOrCreateFullScrape(() =>
            {
                var allStats = _peerDatabase.GetAllStats();
                return BuildFullScrapeResponse(allStats);
            });
        }

        if (infoHashes.Count == 1)
        {
            var infoHash = infoHashes[0];
            return _scrapeCache.GetOrCreate(infoHash, () =>
            {
                var stats = _peerDatabase.GetStats(infoHash) ?? new ScrapeStats();
                return BuildSingleScrapeResponse(infoHash, stats);
            });
        }

        var sortedHashes = string.Join('\n', infoHashes.OrderBy(hash => hash, StringComparer.OrdinalIgnoreCase));
        var cacheKey = "multi:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sortedHashes)));
        return _scrapeCache.GetOrCreate(cacheKey, () => BuildMultiScrapeResponse(infoHashes));
    }

    private byte[] BuildSingleScrapeResponse(string infoHash, ScrapeStats stats)
    {
        var files = BuildFilesDictionary(new[] { new KeyValuePair<string, ScrapeStats>(infoHash, stats) });
        return BuildScrapeResponse(files);
    }

    private byte[] BuildFullScrapeResponse(Dictionary<string, ScrapeStats> allStats)
    {
        var files = BuildFilesDictionary(allStats ?? Enumerable.Empty<KeyValuePair<string, ScrapeStats>>());
        return BuildScrapeResponse(files);
    }

    private byte[] BuildMultiScrapeResponse(IEnumerable<string> infoHashes)
    {
        var entries = infoHashes
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(hash => new KeyValuePair<string, ScrapeStats>(hash, _peerDatabase.GetStats(hash) ?? new ScrapeStats()));
        var files = BuildFilesDictionary(entries);
        return BuildScrapeResponse(files);
    }

    private static BDictionary BuildFilesDictionary(IEnumerable<KeyValuePair<string, ScrapeStats>> statsEntries)
    {
        var files = new BDictionary();
        foreach (var (infoHash, stats) in statsEntries)
        {
            var fileDict = new BDictionary
            {
                ["complete"] = new BNumber(stats?.Complete ?? 0),
                ["downloaded"] = new BNumber(stats?.Downloaded ?? 0),
                ["incomplete"] = new BNumber(stats?.Incomplete ?? 0),
            };

            byte[] hashKeyBytes;
            try
            {
                hashKeyBytes = Convert.FromHexString(infoHash);
            }
            catch (FormatException)
            {
                hashKeyBytes = Encoding.Latin1.GetBytes(infoHash);
            }

            files[new BString(hashKeyBytes)] = fileDict;
        }

        return files;
    }

    private byte[] BuildScrapeResponse(BDictionary files)
    {
        var scrapeInterval = _configService.ScrapeIntervalSeconds;
        var response = new BDictionary
        {
            ["files"] = files,
            ["min_request_interval"] = new BNumber(scrapeInterval),
        };

        return response.EncodeAsBytes();
    }

    private static byte[] BuildCompactPeers(List<TrackerPeerEntry> peers, string excludeIp, int excludePort, int maxPeers)
    {
        if (peers == null || peers.Count == 0 || maxPeers <= 0)
        {
            return Array.Empty<byte>();
        }

        IPAddress excludeAddr = null;
        if (!string.IsNullOrEmpty(excludeIp) && IPAddress.TryParse(excludeIp, out var parsedExcludeAddr))
        {
            excludeAddr = parsedExcludeAddr.IsIPv4MappedToIPv6 ? parsedExcludeAddr.MapToIPv4() : parsedExcludeAddr;
        }

        var chunks = new List<byte>();
        foreach (var peer in peers)
        {
            if (!IPAddress.TryParse(peer.Ip, out var addr))
            {
                continue;
            }

            if (addr.IsIPv4MappedToIPv6)
            {
                addr = addr.MapToIPv4();
            }

            if (addr.AddressFamily != AddressFamily.InterNetwork)
            {
                continue;
            }

            if (peer.Port == excludePort && (peer.Ip == excludeIp || (excludeAddr != null && addr.Equals(excludeAddr))))
            {
                continue;
            }

            var ipBytes = addr.GetAddressBytes();
            chunks.AddRange(ipBytes);
            chunks.Add((byte)(peer.Port >> 8));
            chunks.Add((byte)peer.Port);

            if (chunks.Count / 6 >= maxPeers)
            {
                break;
            }
        }

        return chunks.ToArray();
    }

    private static byte[] BuildCompactPeers6(List<TrackerPeerEntry> peers, string excludeIp, int excludePort, int maxPeers)
    {
        if (peers == null || peers.Count == 0 || maxPeers <= 0)
        {
            return Array.Empty<byte>();
        }

        IPAddress excludeAddr = null;
        if (!string.IsNullOrEmpty(excludeIp) && IPAddress.TryParse(excludeIp, out var parsedExcludeAddr))
        {
            excludeAddr = parsedExcludeAddr;
        }

        var chunks = new List<byte>();
        foreach (var peer in peers)
        {
            if (!IPAddress.TryParse(peer.Ip, out var addr))
            {
                continue;
            }

            if (addr.IsIPv4MappedToIPv6 || addr.AddressFamily != AddressFamily.InterNetworkV6)
            {
                continue;
            }

            if (peer.Port == excludePort && (peer.Ip == excludeIp || (excludeAddr != null && addr.Equals(excludeAddr))))
            {
                continue;
            }

            var ipBytes = addr.GetAddressBytes();
            chunks.AddRange(ipBytes);
            chunks.Add((byte)(peer.Port >> 8));
            chunks.Add((byte)peer.Port);

            if (chunks.Count / 18 >= maxPeers)
            {
                break;
            }
        }

        return chunks.ToArray();
    }

    private static BList BuildDictionaryPeers(List<TrackerPeerEntry> peers, string excludeIp, int excludePort, int maxPeers)
    {
        if (peers == null || peers.Count == 0 || maxPeers <= 0)
        {
            return new BList();
        }

        IPAddress excludeAddr = null;
        if (!string.IsNullOrEmpty(excludeIp) && IPAddress.TryParse(excludeIp, out var parsedExcludeAddr))
        {
            excludeAddr = parsedExcludeAddr.IsIPv4MappedToIPv6 ? parsedExcludeAddr.MapToIPv4() : parsedExcludeAddr;
        }

        var filtered = peers.Where(p =>
        {
            if (p.Port == excludePort)
            {
                if (p.Ip == excludeIp)
                {
                    return false;
                }

                if (excludeAddr != null && IPAddress.TryParse(p.Ip, out var pAddr))
                {
                    if (pAddr.IsIPv4MappedToIPv6)
                    {
                        pAddr = pAddr.MapToIPv4();
                    }

                    if (pAddr.Equals(excludeAddr))
                    {
                        return false;
                    }
                }
            }

            return true;
        }).Take(maxPeers).ToList();

        var list = new BList();
        foreach (var peer in filtered)
        {
            var peerDict = new BDictionary
            {
                ["ip"] = new BString(peer.Ip),
                ["port"] = new BNumber(peer.Port),
                ["peer id"] = new BString(Encoding.Latin1.GetBytes(peer.PeerId ?? string.Empty))
            };
            list.Add(peerDict);
        }

        return list;
    }

    private bool IsRateLimited(string ip) => IsRateLimited(ip, null);

    private bool IsRateLimited(string ip, string infoHash)
    {
        var rateLimit = _configService.TrackerRateLimitPerMinute;

        if (rateLimit <= 0)
        {
            return false;
        }

        var key = string.IsNullOrEmpty(infoHash) ? ip : $"{ip}:{infoHash.ToLowerInvariant()}";
        var now = DateTime.UtcNow;
        var entry = _rateLimits.AddOrUpdate(
            key,
            _ => new RateLimitEntry { Count = 1, WindowStart = now },
            (_, existing) =>
            {
                if ((now - existing.WindowStart).TotalMinutes >= 1)
                {
                    return new RateLimitEntry { Count = 1, WindowStart = now };
                }

                return new RateLimitEntry { Count = existing.Count + 1, WindowStart = existing.WindowStart };
            });

        return entry.Count > rateLimit;
    }

    private void PurgeExpiredRateLimits()
    {
        var now = DateTime.UtcNow;
        var expired = _rateLimits
            .Where(kvp => (now - kvp.Value.WindowStart).TotalMinutes >= 2)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in expired)
        {
            _rateLimits.TryRemove(key, out _);
        }
    }

    internal int PruneStalePeerTraffic(DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var cutoff = now.AddMinutes(-PeerTrafficTtlMinutes);
        var removed = 0;
        foreach (var entry in _peerTraffic)
        {
            if (entry.Value.LastSeenUtc < cutoff && _peerTraffic.TryRemove(entry.Key, out _))
            {
                removed++;
            }
        }

        if (_peerTraffic.Count <= MaxPeerTrafficEntries)
        {
            return removed;
        }

        foreach (var key in _peerTraffic.OrderBy(entry => entry.Value.LastSeenUtc).Select(entry => entry.Key).ToList())
        {
            if (_peerTraffic.Count <= MaxPeerTrafficEntries)
            {
                break;
            }

            if (_peerTraffic.TryRemove(key, out _))
            {
                removed++;
            }
        }

        return removed;
    }

    private sealed class RateLimitEntry
    {
        public int Count { get; init; }
        public DateTime WindowStart { get; init; }
    }
}
