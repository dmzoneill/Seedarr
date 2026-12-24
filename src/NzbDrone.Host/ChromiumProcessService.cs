using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using NLog;

namespace NzbDrone.Host;

/// <summary>
/// Optionally owns a local Chromium process for container workloads that use CDP.
/// Disabled by default so normal Seedarr containers pay no process or memory cost.
/// </summary>
public sealed class ChromiumProcessService : BackgroundService
{
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private Process _process;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!IsEnabled())
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
            return;
        }

        var configuredExecutable = Environment.GetEnvironmentVariable("SEEDARR__CHROMIUM_EXECUTABLE");
        var executable = string.IsNullOrWhiteSpace(configuredExecutable)
            ? (File.Exists("/usr/bin/google-chrome-stable")
                ? "google-chrome-stable"
                : File.Exists("/usr/bin/chromium") ? "chromium" : "chromium-browser")
            : configuredExecutable;
        var port = Environment.GetEnvironmentVariable("SEEDARR__CHROMIUM_CDP_PORT") ?? "9222";
        var userData = Environment.GetEnvironmentVariable("SEEDARR__CHROMIUM_USER_DATA") ?? "/config/hnr/browser/privatehd";
        Directory.CreateDirectory(userData);

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardError = false,
            RedirectStandardOutput = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("--headless=new");
        startInfo.ArgumentList.Add("--no-sandbox");
        startInfo.ArgumentList.Add("--disable-dev-shm-usage");
        startInfo.ArgumentList.Add("--disable-gpu");
        startInfo.ArgumentList.Add("--window-size=1280,900");
        startInfo.ArgumentList.Add("--remote-debugging-address=127.0.0.1");
        startInfo.ArgumentList.Add($"--remote-debugging-port={port}");
        startInfo.ArgumentList.Add($"--user-data-dir={userData}");
        startInfo.ArgumentList.Add("about:blank");

        try
        {
            _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Chromium did not start.");
            _logger.Info("Chromium CDP process started on 127.0.0.1:{0}.", port);
            await _process.WaitForExitAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Chromium CDP process failed to start or exited unexpectedly.");
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_process is { HasExited: false })
        {
            try
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                _logger.Warn(ex, "Unable to stop Chromium cleanly.");
            }
        }

        _process?.Dispose();
        await base.StopAsync(cancellationToken);
    }

    private static bool IsEnabled() =>
        string.Equals(Environment.GetEnvironmentVariable("SEEDARR__CHROMIUM_ENABLED"), "true", StringComparison.OrdinalIgnoreCase) ||
        Environment.GetEnvironmentVariable("SEEDARR__CHROMIUM_ENABLED") == "1";
}
