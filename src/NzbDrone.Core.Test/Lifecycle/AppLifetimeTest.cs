using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Common.Instrumentation;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.DiskSpace;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Network;
using NzbDrone.Core.Peers;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.Trackers;
using NzbDrone.Host;
namespace NzbDrone.Core.Test.Lifecycle;

[TestFixture]
public class AppLifetimeTest
{
    private IEventAggregator _eventAggregator;
    private ITorrentService _torrentService;
    private IConfigService _configService;
    private IDiskSpaceService _diskSpaceService;
    private IUpnpService _upnpService;
    private IFastResumeService _fastResumeService;
    private ITrackerAnnounceService _trackerAnnounceService;
    private IConnectionManager _connectionManager;
    private IPieceStorage _pieceStorage;
    private IMainDatabase _mainDatabase;
    private IPeerServer _peerServer;
    private AppLifetime _subject;

    [SetUp]
    public void SetUp()
    {
        _eventAggregator = Substitute.For<IEventAggregator>();
        _torrentService = Substitute.For<ITorrentService>();
        _configService = Substitute.For<IConfigService>();
        _diskSpaceService = Substitute.For<IDiskSpaceService>();
        _upnpService = Substitute.For<IUpnpService>();
        _fastResumeService = Substitute.For<IFastResumeService>();
        _trackerAnnounceService = Substitute.For<ITrackerAnnounceService>();
        _connectionManager = Substitute.For<IConnectionManager>();
        _pieceStorage = Substitute.For<IPieceStorage>();
        _mainDatabase = Substitute.For<IMainDatabase>();
        _peerServer = Substitute.For<IPeerServer>();

        _subject = new AppLifetime(
            _eventAggregator,
            _torrentService,
            _configService,
            _diskSpaceService,
            _upnpService,
            _fastResumeService,
            _trackerAnnounceService,
            _connectionManager,
            _pieceStorage,
            _mainDatabase,
            _peerServer);
    }

    [TearDown]
    public void TearDown()
    {
        _subject.Dispose();
    }

    [Test]
    public void EvaluateWatchdogMetrics_should_noop_when_shutting_down()
    {
        _configService.MaxDownloadSpeedKbps.Returns(100);
        var torrent = new Torrent
        {
            Id = 1,
            Status = TorrentStatus.Downloading,
            DownloadSpeed = 200 * 1024
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent });

        typeof(AppLifetime).GetField("_shuttingDown", BindingFlags.NonPublic | BindingFlags.Instance)
            ?.SetValue(_subject, true);

        _subject.EvaluateWatchdogMetrics();

        _diskSpaceService.DidNotReceive().CheckDiskSpaceThresholds();
        _eventAggregator.DidNotReceive().PublishEvent(Arg.Any<SpeedThresholdExceededEvent>());
    }

    [Test]
    public void EvaluateWatchdogMetrics_should_skip_disk_space_in_simulation_storage_mode()
    {
        _configService.SimulationStorageMode.Returns(true);

        _subject.EvaluateWatchdogMetrics();

        _diskSpaceService.DidNotReceive().CheckDiskSpaceThresholds();
    }

    [Test]
    public async Task StopAsync_should_drain_watchdog_before_flush_when_host_stop_token_cancelled()
    {
        using var watchdogStarted = new ManualResetEventSlim(false);
        using var releaseWatchdog = new ManualResetEventSlim(false);
        var flushCalled = false;

        _diskSpaceService.When(x => x.CheckDiskSpaceThresholds()).Do(_ =>
        {
            watchdogStarted.Set();
            releaseWatchdog.Wait(TimeSpan.FromSeconds(30));
        });

        await _subject.StartAsync(CancellationToken.None);

        var inFlightWatchdog = Task.Run(() => _subject.EvaluateWatchdogMetrics());
        typeof(AppLifetime).GetField("_watchdogLoopTask", BindingFlags.NonPublic | BindingFlags.Instance)
            ?.SetValue(_subject, inFlightWatchdog);

        Assert.True(watchdogStarted.Wait(TimeSpan.FromSeconds(10)), "Watchdog evaluation should be in flight");

        _torrentService.GetAll().Returns(new List<Torrent>());
        _pieceStorage.When(x => x.Flush()).Do(_ => flushCalled = true);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var stopTask = _subject.StopAsync(cts.Token);
        await Task.Delay(200);
        Assert.False(flushCalled, "Phase 2 flush must not run until watchdog work completes");

        releaseWatchdog.Set();
        await stopTask;

        Assert.True(flushCalled);
    }

    [Test]
    public void Watchdog_should_not_publish_stall_events_for_zero_speed_downloads()
    {
        var torrent = new Torrent
        {
            Id = 1,
            Status = TorrentStatus.Downloading,
            DownloadSpeed = 0,
            Progress = 0.5,
            DateAdded = DateTime.UtcNow.AddMinutes(-10)
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent });

        _subject.EvaluateWatchdogMetrics();
        _subject.EvaluateWatchdogMetrics();

        _eventAggregator.DidNotReceive().PublishEvent(Arg.Any<TorrentStalledEvent>());
        _eventAggregator.DidNotReceive().PublishEvent(Arg.Any<TorrentStallResolvedEvent>());
    }

    [Test]
    public void Watchdog_should_not_publish_stall_events_when_torrent_is_VpnPaused()
    {
        var torrent = new Torrent
        {
            Id = 1,
            Status = TorrentStatus.Downloading,
            DownloadSpeed = 0,
            Progress = 0.5,
            IsVpnPaused = true,
            DateAdded = DateTime.UtcNow.AddMinutes(-10)
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent });

        _subject.EvaluateWatchdogMetrics();

        _eventAggregator.DidNotReceive().PublishEvent(Arg.Any<TorrentStalledEvent>());
        _eventAggregator.DidNotReceive().PublishEvent(Arg.Any<TorrentStallResolvedEvent>());
    }

    [Test]
    public void Watchdog_should_not_publish_speed_threshold_events()
    {
        _configService.MaxDownloadSpeedKbps.Returns(100);
        var torrent = new Torrent
        {
            Id = 1,
            Status = TorrentStatus.Downloading,
            DownloadSpeed = 200 * 1024,
            Progress = 0.2
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent });

        _subject.EvaluateWatchdogMetrics();
        _subject.EvaluateWatchdogMetrics();

        _eventAggregator.DidNotReceive().PublishEvent(Arg.Any<SpeedThresholdExceededEvent>());
        _eventAggregator.DidNotReceive().PublishEvent(Arg.Any<SpeedThresholdDroppedEvent>());
    }

    [Test]
    public void PortForwarding_should_publish_PortForwardingFailedEvent_once_when_upnp_is_unavailable()
    {
        _configService.UpnpEnabled.Returns(true);
        _configService.ListeningPort.Returns(6881);
        _upnpService.IsAvailable.Returns(false);

        _subject.EvaluateWatchdogMetrics();
        _subject.EvaluateWatchdogMetrics();

        _eventAggregator.Received(1).PublishEvent(Arg.Is<PortForwardingFailedEvent>(e => e.Port == 6881));
    }

    [Test]
    public void PortForwarding_should_rearm_when_upnp_becomes_available_again()
    {
        _configService.UpnpEnabled.Returns(true);
        _configService.ListeningPort.Returns(6881);

        // Unavailable
        _upnpService.IsAvailable.Returns(false);
        _subject.EvaluateWatchdogMetrics();

        // Recovers with active peer TCP mapping
        _upnpService.IsAvailable.Returns(true);
        _upnpService.GetMappings().Returns(new List<PortMapping>
        {
            new PortMapping { InternalPort = 6881, Protocol = "TCP", IsActive = true }
        });
        _subject.EvaluateWatchdogMetrics();

        // Fails again
        _upnpService.IsAvailable.Returns(false);
        _subject.EvaluateWatchdogMetrics();

        _eventAggregator.Received(2).PublishEvent(Arg.Is<PortForwardingFailedEvent>(e => e.Port == 6881));
    }

    [Test]
    public void PortForwarding_should_rearm_when_upnp_disabled_and_reenabled()
    {
        _configService.ListeningPort.Returns(6881);

        _configService.UpnpEnabled.Returns(true);
        _upnpService.IsAvailable.Returns(false);
        _subject.EvaluateWatchdogMetrics();

        _configService.UpnpEnabled.Returns(false);
        _subject.EvaluateWatchdogMetrics();

        _configService.UpnpEnabled.Returns(true);
        _upnpService.IsAvailable.Returns(false);
        _subject.EvaluateWatchdogMetrics();

        _eventAggregator.Received(2).PublishEvent(Arg.Is<PortForwardingFailedEvent>(e => e.Port == 6881));
    }

    [Test]
    public void PortForwarding_should_publish_PortForwardingFailedEvent_when_gateway_available_but_mapping_inactive()
    {
        _configService.UpnpEnabled.Returns(true);
        _configService.ListeningPort.Returns(6881);
        _upnpService.IsAvailable.Returns(true);
        _upnpService.GetMappings().Returns(new List<PortMapping>
        {
            new PortMapping
            {
                InternalPort = 6881,
                Protocol = "TCP",
                IsActive = false,
                ErrorMessage = "Router rejected TCP mapping"
            }
        });

        _subject.EvaluateWatchdogMetrics();
        _subject.EvaluateWatchdogMetrics();

        _eventAggregator.Received(1).PublishEvent(Arg.Is<PortForwardingFailedEvent>(e =>
            e.Port == 6881 && e.ErrorMessage == "Router rejected TCP mapping"));
    }

    [Test]
    public async Task StopAsync_should_orchestrate_complete_phased_shutdown_sequence()
    {
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Status = TorrentStatus.Downloading,
            Active = true,
            Uploaded = 5000,
            Downloaded = 10000
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent });

        await _subject.StopAsync(CancellationToken.None);

        // Inbound listener stops, then event=stopped is announced after durability.
        _peerServer.Received(1).StopListening();
        await _trackerAnnounceService.Received(1).AnnounceTorrentAsync(
            Arg.Is<Torrent>(t => t.Id == 1),
            force: true,
            eventType: AnnounceEvent.Stopped,
            cancellationToken: Arg.Any<CancellationToken>());

        // Phase 2: State and buffer serialization
        _pieceStorage.Received(1).Flush();
        _fastResumeService.Received(1).SaveAll();

        // Phase 3: Disconnect peers before persisting stats, then database checkpoint
        Received.InOrder(() =>
        {
            _connectionManager.Received(1).DisconnectAllAsync();
            _torrentService.Received(1).UpdateMany(Arg.Is<List<Torrent>>(list => list.Contains(torrent)));
        });
        _mainDatabase.Received(1).Optimize();
        _mainDatabase.Received(1).Checkpoint(WalCheckpointMode.Truncate);
    }

    [Test]
    public async Task StopAsync_should_invoke_FastResumeService_SaveAll()
    {
        _torrentService.GetAll().Returns(new List<Torrent>());

        await _subject.StopAsync(CancellationToken.None);

        _fastResumeService.Received(1).SaveAll();
    }

    [Test]
    public async Task StopAsync_should_announce_stopped_only_for_active_torrents()
    {
        var activeTorrent = new Torrent
        {
            Id = 1,
            InfoHash = "1111111111111111111111111111111111111111",
            Status = TorrentStatus.Seeding,
            Active = true
        };
        var stoppedTorrent = new Torrent
        {
            Id = 2,
            InfoHash = "2222222222222222222222222222222222222222",
            Status = TorrentStatus.Stopped,
            Active = false
        };

        _torrentService.GetAll().Returns(new List<Torrent> { activeTorrent, stoppedTorrent });

        await _subject.StopAsync(CancellationToken.None);

        await _trackerAnnounceService.Received(1).AnnounceTorrentAsync(
            Arg.Is<Torrent>(t => t.Id == 1),
            force: true,
            eventType: AnnounceEvent.Stopped,
            cancellationToken: Arg.Any<CancellationToken>());
        await _trackerAnnounceService.DidNotReceive().AnnounceTorrentAsync(
            Arg.Is<Torrent>(t => t.Id == 2),
            Arg.Any<bool>(),
            Arg.Any<AnnounceEvent>(),
            Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task StopAsync_should_send_stopped_announces_when_host_stop_token_already_cancelled()
    {
        var activeTorrent = new Torrent
        {
            Id = 1,
            InfoHash = "1111111111111111111111111111111111111111",
            Status = TorrentStatus.Downloading,
            Active = true
        };

        _torrentService.GetAll().Returns(new List<Torrent> { activeTorrent });

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await _subject.StopAsync(cts.Token);

        await _trackerAnnounceService.Received(1).AnnounceTorrentAsync(
            Arg.Is<Torrent>(t => t.Id == 1),
            force: true,
            eventType: AnnounceEvent.Stopped,
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task StopAsync_should_disconnect_peers_before_persisting_torrent_stats()
    {
        var torrent = new Torrent
        {
            Id = 1,
            Uploaded = 100,
            Downloaded = 200
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent });

        var disconnectCompleted = false;
        _connectionManager.DisconnectAllAsync().Returns(_ =>
        {
            disconnectCompleted = true;
            return Task.CompletedTask;
        });

        _torrentService
            .When(x => x.UpdateMany(Arg.Any<List<Torrent>>()))
            .Do(_ => Assert.True(disconnectCompleted, "Torrent stats must be persisted only after peer disconnect"));

        await _subject.StopAsync(CancellationToken.None);

        await _connectionManager.Received(1).DisconnectAllAsync();
        _torrentService.Received(1).UpdateMany(Arg.Is<List<Torrent>>(list => list.Contains(torrent)));
    }

    [Test]
    public async Task StopAsync_should_disconnect_peer_connections_gracefully()
    {
        _torrentService.GetAll().Returns(new List<Torrent>());

        await _subject.StopAsync(CancellationToken.None);

        await _connectionManager.Received(1).DisconnectAllAsync();
    }

    [Test]
    public async Task StopAsync_persists_fastresume_and_checkpoint_without_waiting_out_stopped_announces()
    {
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Status = TorrentStatus.Seeding,
            Active = true
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent });

        var order = new List<string>();
        _fastResumeService.When(x => x.SaveAll()).Do(_ => order.Add("save"));
        _mainDatabase.When(x => x.Checkpoint(Arg.Any<WalCheckpointMode>())).Do(_ => order.Add("checkpoint"));

        // The old sync wrapper blocked a pool thread for the whole tracker timeout.
        _trackerAnnounceService
            .When(x => x.AnnounceTorrent(Arg.Any<Torrent>(), Arg.Any<bool>(), Arg.Any<AnnounceEvent>()))
            .Do(_ => Thread.Sleep(TimeSpan.FromSeconds(15)));

        _trackerAnnounceService
            .AnnounceTorrentAsync(Arg.Any<Torrent>(), Arg.Any<bool>(), Arg.Any<AnnounceEvent>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                order.Add("announce");
                var token = call.ArgAt<CancellationToken>(3);
                return Task.Delay(TimeSpan.FromSeconds(30), token).ContinueWith(
                    _ => new List<TrackerAnnounceResult>(),
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default);
            });

        var started = DateTime.UtcNow;
        await _subject.StopAsync(CancellationToken.None);
        var elapsed = DateTime.UtcNow - started;

        Assert.That(order, Does.Contain("save"));
        Assert.That(order, Does.Contain("checkpoint"));
        Assert.That(order.IndexOf("save"), Is.LessThan(order.IndexOf("announce")));
        Assert.That(order.IndexOf("checkpoint"), Is.LessThan(order.IndexOf("announce")));
        Assert.That(elapsed, Is.LessThan(TimeSpan.FromSeconds(10)), "FastResume/WAL checkpoint would be SIGKILLed by docker stop (10s default)");
    }

    [Test]
    public async Task StopAsync_should_continue_shutdown_when_tracker_announces_fail()
    {
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Status = TorrentStatus.Downloading,
            Active = true
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent });
        _trackerAnnounceService
            .AnnounceTorrentAsync(Arg.Any<Torrent>(), Arg.Any<bool>(), Arg.Any<AnnounceEvent>(), Arg.Any<CancellationToken>())
            .Returns<Task<List<TrackerAnnounceResult>>>(_ => throw new InvalidOperationException("Tracker unreachable"));

        await Assert.DoesNotThrowAsync(async () => await _subject.StopAsync(CancellationToken.None));

        _fastResumeService.Received(1).SaveAll();
        _pieceStorage.Received(1).Flush();
        await _connectionManager.Received(1).DisconnectAllAsync();
        _mainDatabase.Received(1).Checkpoint(WalCheckpointMode.Truncate);
    }

    [Test]
    public async Task StartAsync_should_invoke_FastResumeService_LoadAll()
    {
        await _subject.StartAsync(CancellationToken.None);

        _fastResumeService.Received(1).LoadAll();
    }

    [Test]
    public async Task StartAsync_should_publish_ApplicationStartedEvent_after_FastResumeService_LoadAll()
    {
        await _subject.StartAsync(CancellationToken.None);

        Received.InOrder(() =>
        {
            _fastResumeService.Received(1).LoadAll();
            _eventAggregator.Received(1).PublishEvent(Arg.Any<ApplicationStartedEvent>());
        });
    }

    [Test]
    public async Task StartAsync_should_honor_cancelled_startup_token_before_side_effects()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await _subject.StartAsync(cts.Token));

        _eventAggregator.DidNotReceive().PublishEvent(Arg.Any<ApplicationStartedEvent>());
        _fastResumeService.DidNotReceive().LoadAll();
    }

    [Test]
    public async Task StartAsync_should_ignore_duplicate_instance()
    {
        var duplicate = new AppLifetime(
            _eventAggregator,
            _torrentService,
            _configService,
            _diskSpaceService,
            _upnpService,
            _fastResumeService,
            _trackerAnnounceService,
            _connectionManager,
            _pieceStorage,
            _mainDatabase,
            _peerServer);

        try
        {
            await _subject.StartAsync(CancellationToken.None);
            await duplicate.StartAsync(CancellationToken.None);

            _fastResumeService.Received(1).LoadAll();
            _eventAggregator.Received(1).PublishEvent(Arg.Any<ApplicationStartedEvent>());

            await _subject.StopAsync(CancellationToken.None);
            await duplicate.StopAsync(CancellationToken.None);

            _peerServer.Received(1).StopListening();
            _eventAggregator.Received(1).PublishEvent(Arg.Any<ApplicationShutdownRequested>());
        }
        finally
        {
            duplicate.Dispose();
        }
    }

    [Test]
    public async Task StopAsync_should_continue_checkpoint_when_optimize_fails()
    {
        _torrentService.GetAll().Returns(new List<Torrent>());
        _mainDatabase.When(x => x.Optimize()).Do(_ => throw new InvalidOperationException("Optimize failed"));

        await Assert.DoesNotThrowAsync(async () => await _subject.StopAsync(CancellationToken.None));

        _mainDatabase.Received(1).Checkpoint(WalCheckpointMode.Truncate);
    }

    [Test]
    public async Task StopAsync_should_publish_ApplicationShutdownRequested()
    {
        _torrentService.GetAll().Returns(new List<Torrent>());

        await _subject.StopAsync(CancellationToken.None);

        _eventAggregator.Received(1).PublishEvent(Arg.Any<ApplicationShutdownRequested>());
    }

    [Test]
    public async Task StopAsync_should_stop_listening_before_publishing_ApplicationShutdownRequested()
    {
        _torrentService.GetAll().Returns(new List<Torrent>());

        await _subject.StartAsync(CancellationToken.None);
        await _subject.StopAsync(CancellationToken.None);

        Received.InOrder(() =>
        {
            _peerServer.Received(1).StopListening();
            _eventAggregator.Received(1).PublishEvent(Arg.Any<ApplicationShutdownRequested>());
        });

        _peerServer.Received(1).StopListening();
    }

    [Test]
    public async Task StopAsync_should_checkpoint_wal_via_maintenance_service_when_main_database_is_null()
    {
        var maintenanceService = Substitute.For<IDatabaseMaintenanceService>();
        var subject = new AppLifetime(
            _eventAggregator,
            _torrentService,
            _configService,
            _diskSpaceService,
            _upnpService,
            _fastResumeService,
            _trackerAnnounceService,
            _connectionManager,
            _pieceStorage,
            null,
            _peerServer,
            maintenanceService);

        _torrentService.GetAll().Returns(new List<Torrent>());

        await subject.StopAsync(CancellationToken.None);

        maintenanceService.Received(1).CheckpointWal(WalCheckpointMode.Truncate);
    }

    [Test]
    public async Task StopAsync_should_flush_log_targets_so_shutdown_messages_reach_disk()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "seedarr-applifetime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var savedConfig = LogManager.Configuration;
        var savedRingBufferInstance = RingBufferTarget.Instance;
        try
        {
            NzbDroneLogger.Register(new StartupContext("--data=" + tempDir));
            _torrentService.GetAll().Returns(new List<Torrent>());

            await _subject.StopAsync(CancellationToken.None);

            Assert.That(RingBufferTarget.Instance, Is.Not.Null);
            var entries = RingBufferTarget.Instance.GetEntries(200, LogLevel.Info);
            Assert.That(
                entries.Select(e => e.Message),
                Does.Contain("Executing phased shutdown phase 3: disconnecting peer connections, persisting torrent stats, and executing database checkpoint"));
        }
        finally
        {
            LogManager.Configuration = savedConfig;
            RingBufferTarget.Instance = savedRingBufferInstance;
            if (Directory.Exists(tempDir))
            {
                try
                {
                    Directory.Delete(tempDir, true);
                }
                catch
                {
                    // Best-effort test cleanup
                }
            }
        }
    }
}
