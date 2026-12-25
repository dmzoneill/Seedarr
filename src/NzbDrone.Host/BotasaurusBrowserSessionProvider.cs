using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Core.Hnr;

namespace NzbDrone.Host;

/// <summary>
/// Runs a narrow, loopback-free stdio bridge to a Botasaurus browser process.
/// The browser is intentionally manual-only. No cookies or storage are exported.
/// </summary>
public sealed class BotasaurusBrowserSessionProvider : IHnrBrowserSessionProvider
{
    private sealed class BridgeResponse<T>
    {
        public bool Ok { get; set; }
        public T Result { get; set; }
        public string Error { get; set; }
    }

    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private readonly SemaphoreSlim _processGate = new(1, 1);
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };
    private Process _process;
    private StreamWriter _input;
    private StreamReader _output;
    private bool _disposed;

    public async Task<BrowserSessionInfo> StartAsync(string pluginId, string url, CancellationToken cancellationToken)
    {
        var result = await SendAsync<BrowserSessionInfo>(new { op = "start", pluginId, url }, cancellationToken);
        return result ?? throw new InvalidOperationException("Botasaurus did not return a browser session.");
    }

    public async Task<BrowserSessionInfo> EnsureAsync(string pluginId, string url, CancellationToken cancellationToken)
    {
        try
        {
            var status = await SendAsync<BrowserSessionInfo>(new { op = "status" }, cancellationToken);
            if (status != null && !string.IsNullOrWhiteSpace(status.Status) && !string.Equals(status.Status, "stopped", StringComparison.OrdinalIgnoreCase))
            {
                return status;
            }
        }
        catch (InvalidOperationException)
        {
        }

        return await StartAsync(pluginId, url, cancellationToken);
    }

    public Task<BrowserSessionInfo> GetAsync(string sessionId, CancellationToken cancellationToken) =>
        SendAsync<BrowserSessionInfo>(new { op = "status", sessionId }, cancellationToken);

    public async Task SendInputAsync(string sessionId, BrowserInput input, CancellationToken cancellationToken)
    {
        _ = await SendAsync<JsonElement>(new { op = "input", sessionId, input }, cancellationToken);
    }

    public async Task<byte[]> ScreenshotAsync(string sessionId, CancellationToken cancellationToken)
    {
        var result = await SendAsync<BridgeData>(new { op = "screenshot", sessionId }, cancellationToken);
        return Decode(result?.Data, "screenshot");
    }

    public async Task<string> FetchHtmlAsync(string pluginId, string url, CancellationToken cancellationToken)
    {
        var result = await SendAsync<BridgeHtml>(new { op = "html", pluginId, url }, cancellationToken);
        return result?.Html ?? string.Empty;
    }

    public async Task<byte[]> DownloadAsync(string pluginId, string url, CancellationToken cancellationToken)
    {
        var result = await SendAsync<BridgeData>(new { op = "download", pluginId, url }, cancellationToken);
        return Decode(result?.Data, "torrent download");
    }

    private async Task<T> SendAsync<T>(object request, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await EnsureProcessAsync(cancellationToken);
        await _ioGate.WaitAsync(cancellationToken);
        try
        {
            var payload = JsonSerializer.Serialize(request, _jsonOptions);
            await _input.WriteLineAsync(payload);
            await _input.FlushAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var line = await _output.ReadLineAsync(timeout.Token);
            if (string.IsNullOrWhiteSpace(line))
            {
                throw new InvalidOperationException("Botasaurus bridge closed unexpectedly.");
            }

            var response = JsonSerializer.Deserialize<BridgeResponse<T>>(line, _jsonOptions);
            if (response == null || !response.Ok)
            {
                throw new InvalidOperationException(response?.Error ?? "Botasaurus bridge returned an invalid response.");
            }

            return response.Result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("Botasaurus browser operation timed out.");
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidOperationException("Botasaurus bridge closed unexpectedly.", ex);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private async Task EnsureProcessAsync(CancellationToken cancellationToken)
    {
        if (_process is { HasExited: false })
        {
            return;
        }

        if (!IsEnabled())
        {
            throw new InvalidOperationException("Botasaurus browser provider is disabled.");
        }

        await _processGate.WaitAsync(cancellationToken);
        try
        {
            if (_process is { HasExited: false })
            {
                return;
            }

            var script = Environment.GetEnvironmentVariable("SEEDARR__BOTASAURUS_BRIDGE") ??
                         Path.Combine(AppContext.BaseDirectory, "botasaurus_bridge.py");
            if (!File.Exists(script))
            {
                throw new InvalidOperationException("Botasaurus bridge script is not installed.");
            }

            var python = Environment.GetEnvironmentVariable("SEEDARR__BOTASAURUS_PYTHON") ?? "python3";
            var startInfo = new ProcessStartInfo
            {
                FileName = python,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(script);
            _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Botasaurus bridge did not start.");
            _input = _process.StandardInput;
            _output = _process.StandardOutput;
            _ = DrainErrorsAsync(_process);
            _logger.Info("Botasaurus browser bridge started.");
        }
        catch
        {
            _process?.Dispose();
            _process = null;
            _input = null;
            _output = null;
            throw;
        }
        finally
        {
            _processGate.Release();
        }
    }

    private async Task DrainErrorsAsync(Process process)
    {
        try
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    _logger.Debug("Botasaurus bridge: {0}", line.Length > 300 ? line[..300] : line);
                }
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (_process is { HasExited: false })
            {
                try
                {
                    await SendAsync<JsonElement>(new { op = "stop" }, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.Debug(ex, "Botasaurus bridge did not stop cleanly.");
                }

                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    await _process.WaitForExitAsync();
                }
            }
        }
        finally
        {
            _disposed = true;
            _input?.Dispose();
            _output?.Dispose();
            _process?.Dispose();
            _ioGate.Dispose();
            _processGate.Dispose();
        }
    }

    private static byte[] Decode(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Botasaurus returned no {name} data.");
        }

        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException($"Botasaurus returned invalid {name} data.", ex);
        }
    }

    private static bool IsEnabled() =>
        string.Equals(Environment.GetEnvironmentVariable("SEEDARR__BOTASAURUS_ENABLED"), "true", StringComparison.OrdinalIgnoreCase) ||
        Environment.GetEnvironmentVariable("SEEDARR__BOTASAURUS_ENABLED") == "1";

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(BotasaurusBrowserSessionProvider));
        }
    }

    private sealed class BridgeData
    {
        public string Data { get; set; }
    }

    private sealed class BridgeHtml
    {
        public string Html { get; set; }
    }
}
