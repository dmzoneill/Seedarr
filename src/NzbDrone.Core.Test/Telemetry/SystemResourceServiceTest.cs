using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Telemetry;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Test.Telemetry;

[TestFixture]
public class SystemResourceServiceTest
{
    private ITorrentService _torrentService;
    private IConfigService _configService;
    private IAppFolderInfo _appFolderInfo;
    private SystemResourceService _subject;

    [SetUp]
    public void SetUp()
    {
        _torrentService = Substitute.For<ITorrentService>();
        _configService = Substitute.For<IConfigService>();
        _appFolderInfo = Substitute.For<IAppFolderInfo>();
        _appFolderInfo.AppDataFolder.Returns("/tmp/seedarr_test_config");

        _subject = new SystemResourceService(_torrentService, _configService, _appFolderInfo);
    }

    [Test]
    [NonParallelizable]
    public void GetHostMetrics_samples_cpu_after_interval_and_reuses_recent_sample()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var type = typeof(SystemResourceService);
        var gate = type.GetField("CpuLock", flags).GetValue(null);
        var timestampField = type.GetField("lastSampleTimestamp", flags);
        var processorField = type.GetField("lastTotalProcessorTime", flags);
        var cpuField = type.GetField("cachedCpuPercent", flags);
        var previousTimestamp = timestampField.GetValue(null);
        var previousProcessor = processorField.GetValue(null);
        var previousCpu = cpuField.GetValue(null);

        try
        {
            var oldTimestamp = Stopwatch.GetTimestamp() - (Stopwatch.Frequency * 2);
            timestampField.SetValue(null, oldTimestamp);
            cpuField.SetValue(null, 99.0);
            var sampled = _subject.GetHostMetrics();
            Assert.That(sampled.CpuProcessPercent, Is.GreaterThanOrEqualTo(0.0).And.LessThanOrEqualTo(100.0));
            Assert.That(timestampField.GetValue(null), Is.GreaterThan(oldTimestamp));

            var recent = Stopwatch.GetTimestamp();
            timestampField.SetValue(null, recent);
            cpuField.SetValue(null, 12.3);
            var cached = _subject.GetHostMetrics();
            Assert.That(cached.CpuProcessPercent, Is.EqualTo(12.3));
            Assert.That(timestampField.GetValue(null), Is.EqualTo(recent));
        }
        finally
        {
            lock (gate)
            {
                timestampField.SetValue(null, previousTimestamp);
                processorField.SetValue(null, previousProcessor);
                cpuField.SetValue(null, previousCpu);
            }
        }
    }

    [Test]
    public void GetHostMetrics_returns_valid_process_metrics()
    {
        var metrics = _subject.GetHostMetrics();

        Assert.That(metrics, Is.Not.Null);
        Assert.That(metrics.WorkingSetBytes, Is.GreaterThan(0));
        Assert.That(metrics.ThreadCount, Is.GreaterThan(0));
        Assert.That(metrics.CpuProcessPercent, Is.GreaterThanOrEqualTo(0.0).And.LessThanOrEqualTo(100.0));
        Assert.That(metrics.UptimeSeconds, Is.GreaterThanOrEqualTo(0));
    }

    [Test]
    public void GetTorrentEngineMetrics_returns_metrics_from_torrent_service()
    {
        var torrents = new List<Torrent>
        {
            new() { Id = 1, Status = TorrentStatus.Seeding, UploadSpeed = 1000000, DownloadSpeed = 0 },
            new() { Id = 2, Status = TorrentStatus.Paused, UploadSpeed = 0, DownloadSpeed = 0 },
        };
        _torrentService.GetAll().Returns(torrents);

        var metrics = _subject.GetTorrentEngineMetrics();

        Assert.That(metrics, Is.Not.Null);
        Assert.That(metrics.EngineId, Is.EqualTo("SeedarrSimulationEngine"));
        Assert.That(metrics.IsRunning, Is.True);
        Assert.That(metrics.ActiveTorrents, Is.EqualTo(1));
    }

    [Test]
    public void GetSubsystemTelemetry_returns_populated_subsystem_summary()
    {
        var summary = _subject.GetSubsystemTelemetry();

        Assert.That(summary, Is.Not.Null);
        Assert.That(summary, Is.Not.Empty);
    }

    [Test]
    public async Task GetFullTelemetrySnapshotAsync_returns_complete_snapshot()
    {
        _torrentService.GetAll().Returns(new List<Torrent>());

        var snapshot = await _subject.GetFullTelemetrySnapshotAsync(CancellationToken.None);

        Assert.That(snapshot, Is.Not.Null);
        Assert.That(snapshot.Host, Is.Not.Null);
        Assert.That(snapshot.TorrentEngine, Is.Not.Null);
        Assert.That(snapshot.Subsystems, Is.Not.Null);
    }
}
