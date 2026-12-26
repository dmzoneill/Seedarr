using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Core.RemotePathMappings;

namespace NzbDrone.Core.DownloadClients.Transmission;

public class TransmissionClient : IDownloadClient, IDisposable
{
    private readonly Logger _logger;
    private readonly SemaphoreSlim _sessionLock = new(1, 1);
    private HttpClient _client;
    private string _sessionId;

    public string Name => "Transmission";
    public string ClientType => "Transmission";
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 9091;
    public bool UseSsl { get; set; }
    public string Username { get; set; } = "";
    public string Password { get; set; } = ""; /* not a credential: mask placeholder/header name/empty or vendor default */ // nosemgrep
    public string Category { get; set; } = "";
    public string UrlBase { get; set; } = "";
    public IRemotePathMappingService RemotePathMappingService { get; set; }
    public string LocalTorrentDirectory { get; set; }

    public TransmissionClient(HttpClient client = null, IRemotePathMappingService remotePathMappingService = null)
    {
        _logger = LogManager.GetCurrentClassLogger();
        RemotePathMappingService = remotePathMappingService;
        if (client != null)
        {
            _client = client;
        }
        else
        {
            var handler = new HttpClientHandler
            {
                CheckCertificateRevocationList = true,
            };

            _client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(10),
            };
        }
    }

    private string RpcUrl => $"{DownloadClientUrl.BuildRootUrl(UseSsl, Host, Port, UrlBase)}/transmission/rpc";

    private HttpRequestMessage CreateRequest(string method, object arguments)
    {
        var payload = new { method, arguments };
        var json = JsonSerializer.Serialize(payload);
        var request = new HttpRequestMessage(HttpMethod.Post, RpcUrl)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        if (!string.IsNullOrEmpty(Username))
        {
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Username}:{Password}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }

        if (!string.IsNullOrEmpty(_sessionId))
        {
            request.Headers.Add("X-Transmission-Session-Id", _sessionId);
        }

        return request;
    }

    private JsonDocument SendRequest(string method, object arguments)
    {
        var request = CreateRequest(method, arguments);
        HttpResponseMessage response;
        try
        {
            response = _client.Send(request);
        }
        catch (HttpRequestException ex)
        {
            throw new DownloadClientUnavailableException($"Unable to connect to Transmission at {RpcUrl}: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex)
        {
            throw new DownloadClientUnavailableException($"Connection to Transmission at {RpcUrl} timed out: {ex.Message}", ex);
        }

        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var initialSessionId = _sessionId;
            _sessionLock.Wait();
            try
            {
                if (_sessionId == initialSessionId &&
                    response.Headers.TryGetValues("X-Transmission-Session-Id", out var values))
                {
                    _sessionId = string.Join("", values);
                }
            }
            finally
            {
                _sessionLock.Release();
            }

            response.Dispose();
            request = CreateRequest(method, arguments);
            try
            {
                response = _client.Send(request);
            }
            catch (HttpRequestException ex)
            {
                throw new DownloadClientUnavailableException($"Unable to connect to Transmission at {RpcUrl}: {ex.Message}", ex);
            }
            catch (TaskCanceledException ex)
            {
                throw new DownloadClientUnavailableException($"Connection to Transmission at {RpcUrl} timed out: {ex.Message}", ex);
            }
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
            {
                throw new DownloadClientAuthenticationException($"Transmission authentication failed (HTTP {(int)response.StatusCode}). Check username and password.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new DownloadClientUnavailableException($"Transmission request failed: HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            using var stream = response.Content.ReadAsStream();
            return JsonDocument.Parse(stream);
        }
    }

    private async Task<JsonDocument> SendRequestAsync(string method, object arguments, CancellationToken cancellationToken = default)
    {
        var request = CreateRequest(method, arguments);
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new DownloadClientUnavailableException($"Unable to connect to Transmission at {RpcUrl}: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex)
        {
            throw new DownloadClientUnavailableException($"Connection to Transmission at {RpcUrl} timed out: {ex.Message}", ex);
        }

        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var initialSessionId = _sessionId;
            await _sessionLock.WaitAsync(cancellationToken);
            try
            {
                if (_sessionId == initialSessionId &&
                    response.Headers.TryGetValues("X-Transmission-Session-Id", out var values))
                {
                    _sessionId = string.Join("", values);
                }
            }
            finally
            {
                _sessionLock.Release();
            }

            response.Dispose();
            request = CreateRequest(method, arguments);
            try
            {
                response = await _client.SendAsync(request, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                throw new DownloadClientUnavailableException($"Unable to connect to Transmission at {RpcUrl}: {ex.Message}", ex);
            }
            catch (TaskCanceledException ex)
            {
                throw new DownloadClientUnavailableException($"Connection to Transmission at {RpcUrl} timed out: {ex.Message}", ex);
            }
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
            {
                throw new DownloadClientAuthenticationException($"Transmission authentication failed (HTTP {(int)response.StatusCode}). Check username and password.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new DownloadClientUnavailableException($"Transmission request failed: HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
    }

    public List<DownloadClientItem> GetItems()
    {
        var items = new List<DownloadClientItem>();

        var arguments = new
        {
            fields = new[] { "id", "hashString", "name", "totalSize", "leftUntilDone", "status", "downloadDir", "labels", "isPrivate", "rateDownload", "rateUpload" },
        };

        using var doc = SendRequest("torrent-get", arguments);
        var torrents = doc.RootElement
            .GetProperty("arguments")
            .GetProperty("torrents");

        foreach (var t in torrents.EnumerateArray())
        {
            var labels = new List<string>();
            if (t.TryGetProperty("labels", out var labelsEl))
            {
                foreach (var label in labelsEl.EnumerateArray())
                {
                    labels.Add(label.GetString());
                }
            }

            if (!string.IsNullOrEmpty(Category) &&
                !labels.Exists(l => string.Equals(l, Category, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var status = t.TryGetProperty("status", out var st) ? st.GetInt32() : 0;
            var isPrivate = t.TryGetProperty("isPrivate", out var ip) &&
                (ip.ValueKind == JsonValueKind.True ||
                    (ip.ValueKind == JsonValueKind.Number && ip.GetInt64() != 0) ||
                    (ip.ValueKind == JsonValueKind.String && bool.TryParse(ip.GetString(), out var pb) && pb));

            var downloadId = t.TryGetProperty("id", out var idEl) ? idEl.GetInt32().ToString() : "";

            items.Add(new DownloadClientItem
            {
                DownloadId = downloadId,
                InfoHash = t.TryGetProperty("hashString", out var h) ? h.GetString() ?? "" : "",
                Title = t.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                TotalSize = t.TryGetProperty("totalSize", out var ts) ? ts.GetInt64() : 0,
                RemainingSize = t.TryGetProperty("leftUntilDone", out var lu) ? lu.GetInt64() : 0,
                Status = MapStatus(status),
                OutputPath = t.TryGetProperty("downloadDir", out var dd) ? dd.GetString() : "",
                Category = labels.Count > 0 ? labels[0] : "",
                IsPrivate = isPrivate,
                DownloadSpeed = t.TryGetProperty("rateDownload", out var rd) ? rd.GetInt64() : null,
                UploadSpeed = t.TryGetProperty("rateUpload", out var ru) ? ru.GetInt64() : null,
            });
        }

        _logger.Debug("Fetched {0} items from Transmission", items.Count);
        return items;
    }

    public byte[] GetTorrentFile(string infoHash)
    {
        try
        {
            var arguments = new
            {
                ids = new[] { infoHash },
                fields = new[] { "torrentFile" },
            };

            using var doc = SendRequest("torrent-get", arguments);
            var torrents = doc.RootElement
                .GetProperty("arguments")
                .GetProperty("torrents");

            foreach (var t in torrents.EnumerateArray())
            {
                if (t.TryGetProperty("torrentFile", out var tf))
                {
                    var filePath = tf.GetString();
                    if (string.IsNullOrEmpty(filePath))
                    {
                        continue;
                    }

                    if (File.Exists(filePath))
                    {
                        return File.ReadAllBytes(filePath);
                    }

                    if (RemotePathMappingService != null)
                    {
                        var remapped = RemotePathMappingService.Remap(Host, filePath);
                        if (!string.IsNullOrEmpty(remapped) && File.Exists(remapped))
                        {
                            return File.ReadAllBytes(remapped);
                        }
                    }

                    if (!string.IsNullOrEmpty(LocalTorrentDirectory))
                    {
                        var fileName = Path.GetFileName(filePath);
                        var candidate = Path.Combine(LocalTorrentDirectory, fileName);
                        if (File.Exists(candidate))
                        {
                            return File.ReadAllBytes(candidate);
                        }
                    }

                    _logger.Warn("Transmission torrent file path not accessible locally: {0}", filePath);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to get .torrent from Transmission: {0}", infoHash);
        }

        return null;
    }

    public List<string> GetTrackers(string infoHash)
    {
        var trackers = new List<string>();
        if (string.IsNullOrWhiteSpace(infoHash))
        {
            return trackers;
        }

        try
        {
            var arguments = new
            {
                ids = new[] { infoHash },
                fields = new[] { "trackers" },
            };

            using var doc = SendRequest("torrent-get", arguments);
            var torrents = doc.RootElement
                .GetProperty("arguments")
                .GetProperty("torrents");

            foreach (var t in torrents.EnumerateArray())
            {
                if (t.TryGetProperty("trackers", out var trArray))
                {
                    foreach (var tr in trArray.EnumerateArray())
                    {
                        if (tr.TryGetProperty("announce", out var annProp))
                        {
                            var ann = annProp.GetString();
                            if (!string.IsNullOrWhiteSpace(ann))
                            {
                                trackers.Add(ann.Trim());
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Debug(ex, "Failed to get trackers from Transmission for {0}", infoHash);
        }

        return trackers;
    }

    public bool AddTrackers(string infoHash, IEnumerable<string> trackers)
    {
        if (string.IsNullOrWhiteSpace(infoHash) || trackers == null)
        {
            return false;
        }

        try
        {
            var trackerArray = new List<string>(trackers).ToArray();
            var args = new
            {
                ids = new[] { infoHash },
                trackerAdd = trackerArray
            };

            using var doc = SendRequest("torrent-set", args);
            return doc.RootElement.TryGetProperty("result", out var res) && res.GetString() == "success";
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to add trackers to Transmission for torrent {0}", infoHash);
            return false;
        }
    }

    public bool Reannounce(string infoHash)
    {
        if (string.IsNullOrWhiteSpace(infoHash))
        {
            return false;
        }

        try
        {
            var args = new { ids = new[] { infoHash } };
            using var doc = SendRequest("torrent-reannounce", args);
            return doc.RootElement.TryGetProperty("result", out var res) && res.GetString() == "success";
        }
        catch (Exception ex)
        {
            _logger.Debug(ex, "Failed to reannounce Transmission torrent {0}", infoHash);
            return false;
        }
    }

    public bool PauseTorrent(string infoHash)
    {
        if (string.IsNullOrWhiteSpace(infoHash))
        {
            return false;
        }

        try
        {
            var args = new { ids = new[] { infoHash } };
            using var doc = SendRequest("torrent-stop", args);
            return doc.RootElement.TryGetProperty("result", out var res) && res.GetString() == "success";
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to pause Transmission torrent {0}", infoHash);
            return false;
        }
    }

    public bool ResumeTorrent(string infoHash)
    {
        if (string.IsNullOrWhiteSpace(infoHash))
        {
            return false;
        }

        try
        {
            var args = new { ids = new[] { infoHash } };
            using var doc = SendRequest("torrent-start", args);
            return doc.RootElement.TryGetProperty("result", out var res) && res.GetString() == "success";
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to resume Transmission torrent {0}", infoHash);
            return false;
        }
    }

    public bool DeleteTorrent(string infoHash, bool deleteData = false)
    {
        if (string.IsNullOrWhiteSpace(infoHash))
        {
            return false;
        }

        try
        {
            var args = new Dictionary<string, object>
            {
                ["ids"] = new[] { infoHash },
                ["delete-local-data"] = deleteData
            };
            using var doc = SendRequest("torrent-remove", args);
            return doc.RootElement.TryGetProperty("result", out var res) && res.GetString() == "success";
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to remove Transmission torrent {0}", infoHash);
            return false;
        }
    }

    public bool TestConnection()
    {
        return TestConnectionDetailed().Success;
    }

    public string GetRemoteVersion()
    {
        try
        {
            using var doc = SendRequest("session-get", new { });
            if (doc.RootElement.TryGetProperty("result", out var result) && result.GetString() == "success" &&
                doc.RootElement.TryGetProperty("arguments", out var args) &&
                args.TryGetProperty("version", out var v))
            {
                var version = v.GetString();
                return string.IsNullOrWhiteSpace(version) ? null : version;
            }
        }
        catch
        {
            // ignored
        }

        return null;
    }

    public DownloadClientTestResult TestConnectionDetailed()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            return DownloadClientTestResult.Fail("Host cannot be empty");
        }

        try
        {
            using var doc = SendRequest("session-get", new { });
            if (!doc.RootElement.TryGetProperty("result", out var result) || result.GetString() != "success")
            {
                return DownloadClientTestResult.Fail("Transmission session-get returned unexpected result");
            }

            if (doc.RootElement.TryGetProperty("arguments", out var args) &&
                args.TryGetProperty("version", out var versionElement))
            {
                var version = versionElement.GetString();
                if (!string.IsNullOrWhiteSpace(version))
                {
                    return DownloadClientTestResult.Ok(
                        $"Successfully connected to Transmission v{version} at {RpcUrl}",
                        version);
                }
            }

            return DownloadClientTestResult.Ok($"Successfully connected to Transmission at {RpcUrl}");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            return DownloadClientTestResult.Fail("Authentication failed (HTTP 401 Unauthorized). Please check username and password.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return DownloadClientTestResult.Fail($"Endpoint not found (HTTP 404 Not Found) at {RpcUrl}. Please verify the host and port.");
        }
        catch (HttpRequestException ex)
        {
            return DownloadClientTestResult.Fail($"Network error connecting to {RpcUrl}: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            return DownloadClientTestResult.Fail($"Connection timed out connecting to {RpcUrl} (exceeded 10s)");
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Transmission connection test failed");
            return DownloadClientTestResult.Fail($"Connection failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _client?.Dispose();
        _sessionLock?.Dispose();
    }

    public async Task<DownloadClientSpeedLimits> GetSpeedLimitsAsync(CancellationToken cancellationToken = default)
    {
        var result = new DownloadClientSpeedLimits();
        try
        {
            using var sessionDoc = await SendRequestAsync("session-get", new { }, cancellationToken);
            if (sessionDoc.RootElement.TryGetProperty("arguments", out var sessionArgs))
            {
                if (sessionArgs.TryGetProperty("speed-limit-down-enabled", out var downEnabled) &&
                    downEnabled.GetBoolean() &&
                    sessionArgs.TryGetProperty("speed-limit-down", out var downLimit) &&
                    downLimit.TryGetInt64(out var downVal))
                {
                    result.DownloadLimitBps = downVal > 0 ? downVal * 1024 : null;
                }

                if (sessionArgs.TryGetProperty("speed-limit-up-enabled", out var upEnabled) &&
                    upEnabled.GetBoolean() &&
                    sessionArgs.TryGetProperty("speed-limit-up", out var upLimit) &&
                    upLimit.TryGetInt64(out var upVal))
                {
                    result.UploadLimitBps = upVal > 0 ? upVal * 1024 : null;
                }
            }

            using var statsDoc = await SendRequestAsync("session-stats", new { }, cancellationToken);
            if (statsDoc.RootElement.TryGetProperty("arguments", out var statsArgs))
            {
                if (statsArgs.TryGetProperty("downloadSpeed", out var dlSpeed) && dlSpeed.TryGetInt64(out var dlSpeedVal))
                {
                    result.CurrentDownloadRateBps = dlSpeedVal;
                }

                if (statsArgs.TryGetProperty("uploadSpeed", out var upSpeed) && upSpeed.TryGetInt64(out var upSpeedVal))
                {
                    result.CurrentUploadRateBps = upSpeedVal;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to get speed limits from Transmission");
        }

        return result;
    }

    public async Task SetSpeedLimitsAsync(long? uploadBps, long? downloadBps, CancellationToken cancellationToken = default)
    {
        try
        {
            var args = new Dictionary<string, object>();
            if (uploadBps.HasValue)
            {
                args["speed-limit-up"] = Math.Max(0, uploadBps.Value / 1024);
                args["speed-limit-up-enabled"] = uploadBps.Value > 0;
            }

            if (downloadBps.HasValue)
            {
                args["speed-limit-down"] = Math.Max(0, downloadBps.Value / 1024);
                args["speed-limit-down-enabled"] = downloadBps.Value > 0;
            }

            if (args.Count > 0)
            {
                using var doc = await SendRequestAsync("session-set", args, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to set speed limits in Transmission");
        }
    }

    public async Task SetTorrentLimitsAsync(string infoHash, long? uploadBps, long? downloadBps, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(infoHash))
        {
            return;
        }

        try
        {
            var args = new Dictionary<string, object>
            {
                ["ids"] = new[] { infoHash }
            };

            if (uploadBps.HasValue)
            {
                args["uploadLimit"] = Math.Max(0, uploadBps.Value / 1024);
                args["uploadLimited"] = uploadBps.Value > 0;
            }

            if (downloadBps.HasValue)
            {
                args["downloadLimit"] = Math.Max(0, downloadBps.Value / 1024);
                args["downloadLimited"] = downloadBps.Value > 0;
            }

            using var doc = await SendRequestAsync("torrent-set", args, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to set torrent limits in Transmission for {0}", infoHash);
        }
    }

    private static string MapStatus(int transmissionStatus)
    {
        return transmissionStatus switch
        {
            0 => "paused",
            1 or 2 => "checking",
            3 or 4 => "downloading",
            5 or 6 => "seeding",
            _ => "unknown",
        };
    }
}
