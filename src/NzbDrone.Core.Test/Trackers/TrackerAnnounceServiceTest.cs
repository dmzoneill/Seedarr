using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BencodeNET.Objects;
using BencodeNET.Parsing;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Network.Vpn;
using NzbDrone.Core.Peers;
using NzbDrone.Core.Peers.Extensions;
using NzbDrone.Core.Seeding;
using NzbDrone.Core.Simulation.ClientBehavior;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.Trackers;
using NzbDrone.Core.Trackers.Metrics;
using NzbDrone.Core.Trackers.MultiTracker;

namespace NzbDrone.Core.Test.Trackers;

[TestFixture]
public class TrackerAnnounceServiceTest
{
    private ITrackerEntryService _trackerEntryService;
    private IMultiTrackerManager _multiTracker;
    private IPeerDiscoveryService _peerDiscovery;
    private ITorrentEventLogService _eventLogService;
    private IConfigService _configService;
    private ITrackerMetricService _trackerMetricService;
    private ITorrentService _torrentService;
    private IEventAggregator _eventAggregator;
    private IVpnKillSwitchService _vpnKillSwitchService;
    private TrackerAnnounceService _service;

    [SetUp]
    public void Setup()
    {
        _trackerEntryService = Substitute.For<ITrackerEntryService>();
        _multiTracker = Substitute.For<IMultiTrackerManager>();
        _peerDiscovery = Substitute.For<IPeerDiscoveryService>();
        _eventLogService = Substitute.For<ITorrentEventLogService>();
        _configService = Substitute.For<IConfigService>();
        _trackerMetricService = Substitute.For<ITrackerMetricService>();
        _torrentService = Substitute.For<ITorrentService>();
        _eventAggregator = Substitute.For<IEventAggregator>();
        _vpnKillSwitchService = Substitute.For<IVpnKillSwitchService>();

        _configService.ListeningPort.Returns(51413);
        _configService.AnnounceIntervalSeconds.Returns(1800);

        _service = new TrackerAnnounceService(
            _trackerEntryService,
            _multiTracker,
            _peerDiscovery,
            _eventLogService,
            _configService,
            _trackerMetricService,
            eventAggregator: _eventAggregator,
            torrentService: _torrentService,
            vpnKillSwitchService: _vpnKillSwitchService);

        _multiTracker.AnnounceAsync(
                Arg.Any<TrackerAnnounceRequest>(),
                Arg.Any<List<List<string>>>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult(_multiTracker.Announce(
                ci.ArgAt<TrackerAnnounceRequest>(0),
                ci.ArgAt<List<List<string>>>(1))));
    }

    [Test]
    public void AnnounceTorrent_should_log_announcing_and_success_for_each_enabled_tracker()
    {
        var torrent = new Torrent
        {
            Id = 42,
            Name = "Test.Movie.2024",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Uploaded = 1000,
            Downloaded = 500,
            TotalSize = 2000,
            Status = TorrentStatus.Seeding
        };

        var tracker1 = new TrackerEntry { Id = 1, TorrentId = 42, Url = "http://tracker1.org/announce", Enabled = true };
        var tracker2 = new TrackerEntry { Id = 2, TorrentId = 42, Url = "udp://tracker2.org:1337/announce", Enabled = true };

        _trackerEntryService.GetByTorrentId(42).Returns(new List<TrackerEntry> { tracker1, tracker2 });

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                Complete = 10,
                Incomplete = 2,
                Interval = 1800,
                Peers = new List<TrackerPeer> { new() { Ip = "1.2.3.4", Port = 6881 } }
            });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(2));
        Assert.That(results[0].Success, Is.True);
        Assert.That(results[1].Success, Is.True);

        // Verify that per-tracker announce started logs were emitted
        _eventLogService.Received(1).Info(
            42,
            "Tracker",
            Arg.Is<string>(s => s.Contains("Announcing to tracker: http://tracker1.org/announce")));

        _eventLogService.Received(1).Info(
            42,
            "Tracker",
            Arg.Is<string>(s => s.Contains("Announcing to tracker: udp://tracker2.org:1337/announce")));

        // Verify success logs
        _eventLogService.Received(1).Info(
            42,
            "Tracker",
            Arg.Is<string>(s => s.Contains("Tracker announce succeeded: http://tracker1.org/announce") && s.Contains("Seeders: 10")));

        _eventLogService.Received(1).Info(
            42,
            "Tracker",
            Arg.Is<string>(s => s.Contains("Tracker announce succeeded: udp://tracker2.org:1337/announce") && s.Contains("Seeders: 10")));

        // Verify peers discovered logged and added
        _peerDiscovery.Received(2).AddPeers(torrent.InfoHash, Arg.Any<List<TrackerPeer>>(), "tracker");

        // Verify tracker metrics telemetry recorded
        _trackerMetricService.Received(1).RecordAnnounce(
            "http://tracker1.org/announce", 42, 1000, 500, 1500, Arg.Any<long>(), true, 10, 2, 1, null);
    }

    [Test]
    public void AnnounceTracker_should_log_failure_when_tracker_fails()
    {
        var torrent = new Torrent
        {
            Id = 10,
            Name = "Test.Show",
            InfoHash = "abcdefabcdefabcdefabcdefabcdefabcdefabcd",
            Uploaded = 0,
            Downloaded = 0,
            TotalSize = 1000,
            Status = TorrentStatus.Downloading
        };

        var tracker = new TrackerEntry { Id = 5, TorrentId = 10, Url = "http://badtracker.com/announce", Enabled = true };

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = false,
                FailureReason = "Connection timed out"
            });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.False);
        Assert.That(result.FailureReason, Is.EqualTo("Connection timed out"));

        _eventLogService.Received(1).Warn(
            10,
            "Tracker",
            Arg.Is<string>(s => s.Contains("Tracker announce failed: http://badtracker.com/announce") && s.Contains("Connection timed out")));
    }

    [Test]
    public void AnnounceTracker_should_update_tracker_entry_state_on_success()
    {
        var torrent = new Torrent
        {
            Id = 1,
            Name = "Test.Movie",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 1,
            Url = "http://goodtracker.com/announce",
            Enabled = true,
            Status = TrackerStatus.Unknown,
            ConsecutiveFailures = 2,
            SuccessfulAnnounces = 0,
            TotalAnnounces = 0
        };

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                Complete = 15,
                Incomplete = 3,
                Interval = 1800,
                MinInterval = 900
            });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.True);
        Assert.That(tracker.Status, Is.EqualTo(TrackerStatus.Working));
        Assert.That(tracker.Seeders, Is.EqualTo(15));
        Assert.That(tracker.Leechers, Is.EqualTo(3));
        Assert.That(tracker.SuccessfulAnnounces, Is.EqualTo(1));
        Assert.That(tracker.TotalAnnounces, Is.EqualTo(1));
        Assert.That(tracker.ConsecutiveFailures, Is.EqualTo(0));
        Assert.That(tracker.ErrorMessage, Is.Null);
        Assert.That(tracker.LastAnnounce, Is.Not.Null);

        _trackerEntryService.Received(2).Update(tracker);
    }

    [Test]
    public void AnnounceTracker_should_update_tracker_entry_state_on_failure()
    {
        var torrent = new Torrent
        {
            Id = 1,
            Name = "Test.Movie",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Status = TorrentStatus.Downloading
        };

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 1,
            Url = "http://unreachable.com/announce",
            Enabled = true,
            Status = TrackerStatus.Working,
            ConsecutiveFailures = 1,
            SuccessfulAnnounces = 5,
            TotalAnnounces = 6
        };

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = false,
                FailureReason = "Connection refused"
            });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.False);
        Assert.That(tracker.Status, Is.EqualTo(TrackerStatus.Failed));
        Assert.That(tracker.ConsecutiveFailures, Is.EqualTo(2));
        Assert.That(tracker.ErrorMessage, Is.EqualTo("Connection refused"));
        Assert.That(tracker.LastErrorTime, Is.Not.Null);
        Assert.That(tracker.TotalAnnounces, Is.EqualTo(7));
        Assert.That(tracker.SuccessfulAnnounces, Is.EqualTo(5));

        _trackerEntryService.Received(2).Update(tracker);
    }

    [Test]
    public void AnnounceTorrent_should_send_stopped_event_when_torrent_is_stopped()
    {
        var torrent = new Torrent
        {
            Id = 50,
            Name = "Stopped.Movie",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Status = TorrentStatus.Stopped
        };

        var tracker = new TrackerEntry { Id = 1, TorrentId = 50, Url = "http://tracker.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(50).Returns(new List<TrackerEntry> { tracker });

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Event == AnnounceEvent.Stopped && r.NumWant == 0),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_stopped_event_does_not_overlay_stale_status_onto_vpn_paused_torrent()
    {
        var torrent = new Torrent
        {
            Id = 51,
            Name = "VpnPaused.Movie",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Status = TorrentStatus.Paused,
            IsVpnPaused = true,
            Active = false
        };
        _torrentService.Get(51).Returns(new Torrent
        {
            Id = 51,
            Name = "VpnPaused.Movie",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Status = TorrentStatus.Downloading,
            IsVpnPaused = false,
            Active = true
        });
        _vpnKillSwitchService.IsFailClosedActive.Returns(true);

        _service.AnnounceTorrent(torrent, force: true, AnnounceEvent.Stopped);

        Assert.That(torrent.Status, Is.EqualTo(TorrentStatus.Paused));
        Assert.That(torrent.IsVpnPaused, Is.True);
        Assert.That(torrent.Active, Is.False);
    }

    [Test]
    public async Task HandleStoppedEventAsync_should_announce_stopped_event_to_trackers()
    {
        var torrent = new Torrent
        {
            Id = 60,
            Name = "Stopped.Show",
            InfoHash = "fedcba9876543210fedcba9876543210fedcba98",
            Status = TorrentStatus.Stopped
        };

        var tracker = new TrackerEntry { Id = 2, TorrentId = 60, Url = "http://tracker2.org/announce", Enabled = true };
        _torrentService.Get(60).Returns(torrent);
        _trackerEntryService.GetByTorrentId(60).Returns(new List<TrackerEntry> { tracker });

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        await _service.HandleStoppedEventAsync(new SeedingStoppedEvent(60));

        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Event == AnnounceEvent.Stopped && r.NumWant == 0),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_populate_user_agent_from_client_profile()
    {
        var torrent = new Torrent
        {
            Id = 42,
            Name = "Test.Movie.2024",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Uploaded = 1000,
            Downloaded = 500,
            TotalSize = 2000,
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 1, TorrentId = 42, Url = "http://tracker1.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(42).Returns(new List<TrackerEntry> { tracker });
        _configService.ClientBehaviorEngineEnabled.Returns(true);
        _configService.AnonymousMode.Returns(false);

        var clientProfile = Substitute.For<IClientProfile>();
        clientProfile.UserAgent.Returns("Transmission/3.00");
        clientProfile.Name.Returns("Transmission 3.00");
        clientProfile.GeneratePeerId().Returns("-TR3000-123456789012");

        var session = new TorrentClientSession
        {
            Profile = clientProfile,
            PeerId = "-TR3000-123456789012",
            AnnounceKey = "ABCD1234",
            ProfileName = "Transmission 3.00",
            CreatedAt = DateTime.UtcNow
        };

        var simulator = Substitute.For<IClientBehaviorSimulator>();
        simulator.GetOrCreateSession(torrent.InfoHash, torrent.IsPrivate).Returns(session);
        simulator.GetProfileForTorrent(torrent.InfoHash, torrent.IsPrivate).Returns(clientProfile);

        var service = new TrackerAnnounceService(
            _trackerEntryService,
            _multiTracker,
            _peerDiscovery,
            _eventLogService,
            _configService,
            _trackerMetricService,
            eventAggregator: null,
            torrentService: _torrentService,
            clientBehaviorSimulator: simulator);

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        var results = service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.UserAgent == "Transmission/3.00" && r.PeerId == "-TR3000-123456789012"),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_fallback_to_config_user_agent_when_client_behavior_is_disabled()
    {
        var torrent = new Torrent
        {
            Id = 42,
            Name = "Test.Movie.2024",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Uploaded = 1000,
            Downloaded = 500,
            TotalSize = 2000,
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 1, TorrentId = 42, Url = "http://tracker1.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(42).Returns(new List<TrackerEntry> { tracker });
        _configService.ClientBehaviorEngineEnabled.Returns(false);
        _configService.BitTorrentUserAgent.Returns("qBittorrent/4.4.2");

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.UserAgent == "qBittorrent/4.4.2"),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_generate_dynamic_peer_id_and_key_without_hardcoded_default()
    {
        var torrent = new Torrent
        {
            Id = 42,
            Name = "Test.Movie.2024",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Uploaded = 1000,
            Downloaded = 500,
            TotalSize = 2000,
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 1, TorrentId = 42, Url = "http://tracker1.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(42).Returns(new List<TrackerEntry> { tracker });
        _configService.ClientBehaviorEngineEnabled.Returns(false);
        _configService.PrimaryClient.Returns("qBittorrent");

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r =>
                r.PeerId != "-SD1000-000000000000" &&
                r.PeerId.Length == 20 &&
                r.PeerId.StartsWith("-qB4420-") &&
                r.Key != null &&
                r.Key.Length == 8),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void BEP10_extension_handshake_dictionary_should_include_client_version_v()
    {
        var configService = Substitute.For<IConfigService>();
        var manager = new ExtensionManager(configService);
        var profile = Substitute.For<IClientProfile>();
        profile.UserAgent.Returns("qBittorrent/4.4.2");
        profile.Name.Returns("qBittorrent 4.4.2");

        var bytes = manager.BuildExtensionHandshake(false, profile);
        var parser = new BencodeParser();
        using var stream = new MemoryStream(bytes);
        var dict = parser.Parse<BDictionary>(stream);

        Assert.That(dict.ContainsKey("v"), Is.True);
        Assert.That(((BString)dict["v"]).ToString(), Is.EqualTo("qBittorrent/4.4.2"));
    }

    [Test]
    public void Handle_TorrentFinishedEvent_should_send_completed_event_with_left_zero()
    {
        var torrent = new Torrent
        {
            Id = 55,
            Name = "Finished.Torrent",
            InfoHash = "1111222233334444555566667777888899990000",
            Uploaded = 500,
            Downloaded = 1000,
            TotalSize = 1000,
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 1, TorrentId = 55, Url = "http://tracker.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(55).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        _service.Handle(new TorrentFinishedEvent(torrent));

        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Event == AnnounceEvent.Completed && r.Left == 0),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void Handle_TorrentFinishedEvent_should_not_send_completed_if_already_complete_at_startup()
    {
        var startupTorrent = new Torrent
        {
            Id = 56,
            Name = "Already.Complete",
            InfoHash = "2222333344445555666677778888999900001111",
            Status = TorrentStatus.Seeding,
            Progress = 1.0,
            TotalSize = 1000,
            Downloaded = 1000
        };

        var torrentService = Substitute.For<ITorrentService>();
        torrentService.GetAll().Returns(new List<Torrent> { startupTorrent });

        var tracker = new TrackerEntry { Id = 1, TorrentId = 56, Url = "http://tracker.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(56).Returns(new List<TrackerEntry> { tracker });

        var service = new TrackerAnnounceService(
            _trackerEntryService,
            _multiTracker,
            _peerDiscovery,
            _eventLogService,
            _configService,
            _trackerMetricService,
            eventAggregator: null,
            torrentService: torrentService);

        service.Handle(new TorrentFinishedEvent(startupTorrent));

        _multiTracker.DidNotReceive().Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Event == AnnounceEvent.Completed),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void Handle_TorrentFinishedEvent_should_not_send_completed_if_already_complete_on_hash_check()
    {
        var torrent = new Torrent
        {
            Id = 57,
            Name = "HashCheck.Torrent",
            InfoHash = "3333444455556666777788889999000011112222",
            Status = TorrentStatus.Seeding,
            Progress = 1.0,
            TotalSize = 1000,
            Downloaded = 1000
        };

        var tracker = new TrackerEntry { Id = 1, TorrentId = 57, Url = "http://tracker.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(57).Returns(new List<TrackerEntry> { tracker });

        _service.Handle(new TorrentHashCheckCompletedEvent(torrent, true));
        _service.Handle(new TorrentFinishedEvent(torrent));

        _multiTracker.DidNotReceive().Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Event == AnnounceEvent.Completed),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public async Task Handle_TorrentPausedEvent_should_send_stopped_event()
    {
        var torrent = new Torrent
        {
            Id = 58,
            Name = "Paused.Movie",
            InfoHash = "4444555566667777888899990000111122223333",
            Status = TorrentStatus.Paused
        };

        var tracker = new TrackerEntry { Id = 1, TorrentId = 58, Url = "http://tracker.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(58).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        await _service.HandlePausedEventAsync(new TorrentPausedEvent(torrent));

        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Event == AnnounceEvent.Stopped && r.NumWant == 0),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public async Task Handle_TorrentDeletedEvent_should_send_stopped_event()
    {
        var torrent = new Torrent
        {
            Id = 59,
            Name = "Deleted.Movie",
            InfoHash = "5555666677778888999900001111222233334444",
            Status = TorrentStatus.Stopped
        };

        var tracker = new TrackerEntry { Id = 1, TorrentId = 59, Url = "http://tracker.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(59).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        await _service.HandleDeletedEventAsync(new TorrentDeletedEvent(59, torrent));

        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Event == AnnounceEvent.Stopped && r.NumWant == 0),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void Handle_TorrentStatusChangedEvent_should_not_announce_when_already_paused()
    {
        var torrent = new Torrent
        {
            Id = 72,
            Name = "Already.Paused",
            InfoHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            Status = TorrentStatus.Paused
        };

        _service.Handle(new TorrentStatusChangedEvent(
            torrent,
            TorrentStatus.Paused,
            TorrentStatus.Paused,
            "Circuit breaker tripped: info hash is not authorized with this tracker"));

        _multiTracker.DidNotReceive().Announce(
            Arg.Any<TrackerAnnounceRequest>(),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_stopped_event_should_not_publish_status_changed_when_circuit_breaker_trips()
    {
        var torrent = new Torrent
        {
            Id = 73,
            Name = "Deleting.Movie",
            InfoHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 73,
            Url = "http://nyaa.tracker.wf:7777/announce",
            Enabled = true
        };
        _trackerEntryService.GetByTorrentId(73).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = false,
                WarningMessage = "info hash is not authorized with this tracker"
            });

        _service.AnnounceTorrent(torrent, force: true, eventType: AnnounceEvent.Stopped);

        _eventAggregator.DidNotReceive().PublishEvent(Arg.Any<TorrentStatusChangedEvent>());
        _eventAggregator.Received().PublishEvent(Arg.Any<TrackerWarningEvent>());
    }

    [Test]
    public async Task AnnounceStoppedInBackground_should_drop_overlapping_stopped_announces_for_same_torrent()
    {
        var torrent = new Torrent
        {
            Id = 74,
            Name = "Overlap.Movie",
            InfoHash = "cccccccccccccccccccccccccccccccccccccccc",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 1, TorrentId = 74, Url = "http://tracker.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(74).Returns(new List<TrackerEntry> { tracker });
        var announceStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAnnounce = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(_ =>
            {
                announceStarted.TrySetResult(true);
                releaseAnnounce.Task.GetAwaiter().GetResult();
                return new TrackerAnnounceResponse { Success = true };
            });

        var first = _service.AnnounceStoppedInBackground(torrent, "first");
        await announceStarted.Task;
        var second = _service.AnnounceStoppedInBackground(torrent, "second");
        await second;
        releaseAnnounce.TrySetResult(true);
        await first;

        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Event == AnnounceEvent.Stopped && r.NumWant == 0),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_defer_announce_when_torrent_is_vpn_paused()
    {
        var torrent = new Torrent
        {
            Id = 60,
            Name = "VpnPaused.Torrent",
            InfoHash = "6666777788889999000011112222333344445555",
            Status = TorrentStatus.Downloading,
            IsVpnPaused = true
        };

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results, Is.Empty);
        _multiTracker.DidNotReceive().Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_defer_announce_when_vpn_kill_switch_triggered()
    {
        var torrent = new Torrent
        {
            Id = 61,
            Name = "Active.Torrent",
            InfoHash = "7777888899990000111122223333444455556666",
            Status = TorrentStatus.Downloading,
            IsVpnPaused = false
        };

        _service.Handle(new VpnKillSwitchTriggeredEvent("tun0"));

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results, Is.Empty);
        _multiTracker.DidNotReceive().Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>());
    }

    [Test]
    public void ScrapeTorrent_should_defer_scrape_when_torrent_is_vpn_paused()
    {
        var torrent = new Torrent
        {
            Id = 62,
            Name = "Scrape.Torrent",
            InfoHash = "8888999900001111222233334444555566667777",
            Status = TorrentStatus.Downloading,
            IsVpnPaused = true
        };

        var result = _service.ScrapeTorrent(torrent);

        Assert.That(result.Success, Is.False);
        Assert.That(result.FailureReason, Does.Contain("deferred"));
        _multiTracker.DidNotReceive().Scrape(Arg.Any<string>(), Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_halt_announce_when_vpn_kill_switch_fail_closed_active()
    {
        _vpnKillSwitchService.IsFailClosedActive.Returns(true);

        var torrent = new Torrent
        {
            Id = 63,
            Name = "FailClosed.Torrent",
            InfoHash = "1234567890123456789012345678901234567890",
            Status = TorrentStatus.Downloading,
            IsVpnPaused = false
        };

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results, Is.Empty);
        _multiTracker.DidNotReceive().Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTracker_should_halt_announce_when_vpn_kill_switch_fail_closed_active()
    {
        _vpnKillSwitchService.IsFailClosedActive.Returns(true);

        var torrent = new Torrent
        {
            Id = 64,
            Name = "FailClosed.TrackerTorrent",
            InfoHash = "2345678901234567890123456789012345678901",
            Status = TorrentStatus.Downloading,
            IsVpnPaused = false
        };
        var entry = new TrackerEntry
        {
            Id = 1,
            TorrentId = torrent.Id,
            Url = "http://tracker.example.com/announce",
            Enabled = true
        };

        var result = _service.AnnounceTracker(torrent, entry, force: true);

        Assert.That(result.Success, Is.False);
        Assert.That(result.FailureReason, Does.Contain("VPN outage"));
        _multiTracker.DidNotReceive().Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>());
    }

    [Test]
    public void ScrapeTorrent_should_halt_scrape_when_vpn_kill_switch_fail_closed_active()
    {
        _vpnKillSwitchService.IsFailClosedActive.Returns(true);

        var torrent = new Torrent
        {
            Id = 65,
            Name = "FailClosed.ScrapeTorrent",
            InfoHash = "3456789012345678901234567890123456789012",
            Status = TorrentStatus.Downloading,
            IsVpnPaused = false
        };

        var result = _service.ScrapeTorrent(torrent);

        Assert.That(result.Success, Is.False);
        Assert.That(result.FailureReason, Does.Contain("VPN outage"));
        _multiTracker.DidNotReceive().Scrape(Arg.Any<string>(), Arg.Any<List<List<string>>>());
    }

    [Test]
    public void Handle_VpnInterfaceRestoredEvent_should_suppress_announces_when_fail_closed_active()
    {
        _vpnKillSwitchService.IsFailClosedActive.Returns(true);

        var torrent = new Torrent
        {
            Id = 66,
            Name = "Restored.FailClosed",
            InfoHash = "4567890123456789012345678901234567890123",
            Status = TorrentStatus.Downloading,
            IsVpnPaused = false
        };
        _torrentService.GetAll().Returns(new List<Torrent> { torrent });

        _service.Handle(new VpnInterfaceRestoredEvent("tun0"));

        Assert.That(_service.IsStaggeredAnnounceScheduled, Is.False);
        Assert.That(_service.PendingStaggeredAnnounces, Is.EqualTo(0));
    }

    [Test]
    public async Task Handle_VpnInterfaceRestoredEvent_schedules_staggered_announces()
    {
        var torrent1 = new Torrent
        {
            Id = 70,
            Name = "Restored1",
            InfoHash = "1111111122222222333333334444444455555555",
            Status = TorrentStatus.Downloading,
            IsVpnPaused = false
        };
        var torrent2 = new Torrent
        {
            Id = 71,
            Name = "Restored2",
            InfoHash = "2222222233333333444444445555555566666666",
            Status = TorrentStatus.Seeding,
            IsVpnPaused = false
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent1, torrent2 });

        var tracker1 = new TrackerEntry { Id = 1, TorrentId = 70, Url = "http://tracker1.org/announce", Enabled = true };
        var tracker2 = new TrackerEntry { Id = 2, TorrentId = 71, Url = "http://tracker2.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(70).Returns(new List<TrackerEntry> { tracker1 });
        _trackerEntryService.GetByTorrentId(71).Returns(new List<TrackerEntry> { tracker2 });

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        _service.DelayAsync = (delay, ct) =>
        {
            return Task.CompletedTask;
        };

        _service.Handle(new VpnInterfaceRestoredEvent("tun0"));

        Assert.That(_service.IsStaggeredAnnounceScheduled, Is.True);

        // Wait briefly for async queue drain with 0 delay
        for (var i = 0; i < 50; i++)
        {
            if (_service.PendingStaggeredAnnounces == 0)
            {
                break;
            }

            await Task.Delay(20);
        }

        Assert.That(_service.PendingStaggeredAnnounces, Is.EqualTo(0));
    }

    [Test]
    public void AnnounceTracker_should_trip_circuit_breaker_when_warning_message_is_present()
    {
        var torrent = new Torrent
        {
            Id = 80,
            Name = "Warning.Movie",
            InfoHash = "1234567890123456789012345678901234567890",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 80,
            Url = "http://tracker.safety.org/announce",
            Enabled = true,
            Status = TrackerStatus.Working
        };

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                Interval = 1800,
                WarningMessage = "Unrealistic upload rate detected - account flagged"
            });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.False);
        Assert.That(result.WarningMessage, Is.EqualTo("Unrealistic upload rate detected - account flagged"));
        Assert.That(torrent.Status, Is.EqualTo(TorrentStatus.Paused));
        _torrentService.Received(1).UpdateExecutionStates(Arg.Is<IEnumerable<TorrentExecutionWrite>>(writes =>
            writes.Any(w => w.Status == (int)TorrentStatus.Paused && !w.Active)));

        Assert.That(tracker.Enabled, Is.False);
        Assert.That(tracker.NextAnnounce, Is.Null);
        Assert.That(tracker.Status, Is.EqualTo(TrackerStatus.Disabled));
        Assert.That(tracker.WarningMessage, Is.EqualTo("Unrealistic upload rate detected - account flagged"));
        _trackerEntryService.Received(2).Update(tracker);

        _eventLogService.Received(1).Error(
            80,
            "Tracker",
            Arg.Is<string>(s => s.Contains("CRITICAL") && s.Contains("circuit breaker")));

        _eventAggregator.Received(1).PublishEvent(Arg.Is<TorrentStatusChangedEvent>(e =>
            e.Torrent.Id == 80 && e.NewStatus == TorrentStatus.Paused));
        _eventAggregator.Received(1).PublishEvent(Arg.Is<HealthIssueEvent>(e =>
            e.Source == "TrackerSafety" && e.Message.Contains("Unrealistic upload rate detected")));
        _eventAggregator.Received(1).PublishEvent(Arg.Is<TrackerWarningEvent>(e =>
            e.TrackerUrl == "http://tracker.safety.org/announce" && e.WarningMessage == "Unrealistic upload rate detected - account flagged"));
    }

    [Test]
    public void AnnounceTracker_should_trip_circuit_breaker_when_anti_cheat_failure_reason_is_present()
    {
        var torrent = new Torrent
        {
            Id = 81,
            Name = "AntiCheat.Movie",
            InfoHash = "2345678901234567890123456789012345678901",
            Status = TorrentStatus.Downloading
        };

        var tracker = new TrackerEntry
        {
            Id = 2,
            TorrentId = 81,
            Url = "http://tracker.anticheat.org/announce",
            Enabled = true,
            Status = TrackerStatus.Working
        };

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = false,
                FailureReason = "Account flagged: seed speed throttled (anti-cheat)"
            });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.False);
        Assert.That(result.WarningMessage, Is.EqualTo("Account flagged: seed speed throttled (anti-cheat)"));
        Assert.That(torrent.Status, Is.EqualTo(TorrentStatus.Paused));
        _torrentService.Received(1).UpdateExecutionStates(Arg.Is<IEnumerable<TorrentExecutionWrite>>(writes =>
            writes.Any(w => w.Status == (int)TorrentStatus.Paused && !w.Active)));

        Assert.That(tracker.Enabled, Is.False);
        Assert.That(tracker.NextAnnounce, Is.Null);
        _trackerEntryService.Received(2).Update(tracker);
    }

    [Test]
    public void AnnounceTorrent_should_halt_further_announces_when_circuit_breaker_trips()
    {
        var torrent = new Torrent
        {
            Id = 82,
            Name = "MultiTracker.Movie",
            InfoHash = "3456789012345678901234567890123456789012",
            Status = TorrentStatus.Seeding
        };

        var tracker1 = new TrackerEntry { Id = 1, TorrentId = 82, Url = "http://badtracker.org/announce", Enabled = true };
        var tracker2 = new TrackerEntry { Id = 2, TorrentId = 82, Url = "http://goodtracker.org/announce", Enabled = true };

        _trackerEntryService.GetByTorrentId(82).Returns(new List<TrackerEntry> { tracker1, tracker2 });

        _multiTracker.Announce(
                Arg.Is<TrackerAnnounceRequest>(r => r.TrackerUrl == tracker1.Url),
                Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                WarningMessage = "Account flagged for ratio review"
            });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(torrent.Status, Is.EqualTo(TorrentStatus.Paused));

        // tracker2 was never announced to because tracker1 tripped the circuit breaker
        _multiTracker.DidNotReceive().Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.TrackerUrl == tracker2.Url),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTracker_should_maintain_monotonic_uploaded_bytes_when_torrent_uploaded_is_less()
    {
        var torrent = new Torrent
        {
            Id = 83,
            Name = "Monotonic.Movie",
            InfoHash = "4567890123456789012345678901234567890123",
            Uploaded = 30000000,
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 83,
            Url = "http://tracker.org/announce",
            Enabled = true,
            LastAnnouncedUploaded = 50000000
        };

        TrackerAnnounceRequest capturedRequest = null;
        _multiTracker.Announce(
                Arg.Do<TrackerAnnounceRequest>(r => capturedRequest = r),
                Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true, Interval = 1800 });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.True);
        Assert.That(capturedRequest, Is.Not.Null);
        Assert.That(capturedRequest.Uploaded, Is.EqualTo(50000000));
        Assert.That(tracker.LastAnnouncedUploaded, Is.EqualTo(50000000));
        Assert.That(result.LastAnnouncedUploaded, Is.EqualTo(50000000));
    }

    [Test]
    public void AnnounceTracker_should_update_last_announced_uploaded_when_torrent_uploaded_is_greater()
    {
        var torrent = new Torrent
        {
            Id = 84,
            Name = "MonotonicGrowth.Movie",
            InfoHash = "5678901234567890123456789012345678901234",
            Uploaded = 80000000,
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 84,
            Url = "http://tracker.org/announce",
            Enabled = true,
            LastAnnouncedUploaded = 50000000
        };

        TrackerAnnounceRequest capturedRequest = null;
        _multiTracker.Announce(
                Arg.Do<TrackerAnnounceRequest>(r => capturedRequest = r),
                Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true, Interval = 1800 });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.True);
        Assert.That(capturedRequest, Is.Not.Null);
        Assert.That(capturedRequest.Uploaded, Is.EqualTo(80000000));
        Assert.That(tracker.LastAnnouncedUploaded, Is.EqualTo(80000000));
        Assert.That(result.LastAnnouncedUploaded, Is.EqualTo(80000000));
    }

    [Test]
    public void CalculateJitteredInterval_should_apply_jitter_within_expected_range()
    {
        const double baseInterval = 1800.0;
        const double minExpected = baseInterval * 0.95; // 1710
        const double maxExpected = baseInterval * 1.05; // 1890

        var results = new List<double>();
        for (var i = 0; i < 200; i++)
        {
            var jittered = TrackerAnnounceService.CalculateJitteredInterval(baseInterval, 0);
            Assert.That(jittered, Is.GreaterThanOrEqualTo(minExpected), "Interval dropped below -5% range");
            Assert.That(jittered, Is.LessThanOrEqualTo(maxExpected), "Interval exceeded +5% range");
            results.Add(jittered);
        }

        var distinctCount = results.Distinct().Count();
        Assert.That(distinctCount, Is.GreaterThan(1), "Jitter did not produce variation");
    }

    [Test]
    public void CalculateJitteredInterval_should_clamp_to_min_interval_when_jittered_drops_below()
    {
        const double baseInterval = 1800.0;
        const int minInterval = 1750;

        // Even with max negative jitter (-0.05 => 1710), it should clamp to 1750
        var jittered = TrackerAnnounceService.CalculateJitteredInterval(baseInterval, minInterval, jitterFraction: -0.05);
        Assert.That(jittered, Is.EqualTo(1750.0));

        // With positive jitter (+0.05 => 1890), 1890 is above minInterval, so stays 1890
        var jitteredPositive = TrackerAnnounceService.CalculateJitteredInterval(baseInterval, minInterval, jitterFraction: 0.05);
        Assert.That(jitteredPositive, Is.EqualTo(1890.0));
    }

    [Test]
    public void AnnounceTracker_should_schedule_next_announce_with_jitter_in_the_future()
    {
        var torrent = new Torrent
        {
            Id = 85,
            Name = "Jitter.Movie",
            InfoHash = "6789012345678901234567890123456789012345",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 85,
            Url = "http://tracker.org/announce",
            Enabled = true
        };

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                Interval = 1800,
                MinInterval = 0
            });

        var beforeAnnounce = DateTime.UtcNow;
        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.True);
        Assert.That(tracker.NextAnnounce.HasValue, Is.True);
        Assert.That(tracker.NextAnnounce.Value, Is.GreaterThan(beforeAnnounce));
        // 1800 * 0.95 = 1710s, with small buffer
        Assert.That(tracker.NextAnnounce.Value, Is.GreaterThanOrEqualTo(beforeAnnounce.AddSeconds(1705)));
        // 1800 * 1.05 = 1890s, with small buffer
        Assert.That(tracker.NextAnnounce.Value, Is.LessThanOrEqualTo(DateTime.UtcNow.AddSeconds(1895)));
    }

    [Test]
    public void AnnounceTracker_should_set_status_to_Announcing_and_publish_status_changed_event_before_io()
    {
        var torrent = new Torrent
        {
            Id = 90,
            Name = "Status.Test.Movie",
            InfoHash = "1111222233334444555566667777888899990000",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 42,
            TorrentId = 90,
            Url = "http://tracker.example.com/announce",
            Enabled = true,
            Status = TrackerStatus.Unknown
        };

        TrackerStatus? statusDuringIo = null;
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(x =>
            {
                statusDuringIo = tracker.Status;
                return new TrackerAnnounceResponse
                {
                    Success = true,
                    Complete = 20,
                    Incomplete = 5,
                    Interval = 1800
                };
            });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.True);
        Assert.That(statusDuringIo, Is.EqualTo(TrackerStatus.Announcing));
        Assert.That(tracker.Status, Is.EqualTo(TrackerStatus.Working));

        _trackerEntryService.Received(2).Update(tracker);

        _eventAggregator.Received(1).PublishEvent(Arg.Is<TrackerStatusChangedEvent>(e =>
            e.Torrent.Id == 90 &&
            e.Tracker.Id == 42 &&
            e.PreviousStatus == TrackerStatus.Unknown &&
            e.NewStatus == TrackerStatus.Announcing));

        _eventAggregator.Received(1).PublishEvent(Arg.Is<TrackerStatusChangedEvent>(e =>
            e.Torrent.Id == 90 &&
            e.Tracker.Id == 42 &&
            e.PreviousStatus == TrackerStatus.Announcing &&
            e.NewStatus == TrackerStatus.Working));

        _eventAggregator.Received(1).PublishEvent(Arg.Is<TrackerAnnounceEvent>(e =>
            e.Torrent.Id == 90 &&
            e.TrackerId == 42 &&
            e.Status == TrackerStatus.Working &&
            e.IsSuccess));
    }

    [Test]
    public void AnnounceTracker_should_transition_from_Announcing_to_Failed_on_failure_and_publish_events()
    {
        var torrent = new Torrent
        {
            Id = 91,
            Name = "Failed.Status.Test",
            InfoHash = "2222333344445555666677778888999900001111",
            Status = TorrentStatus.Downloading
        };

        var tracker = new TrackerEntry
        {
            Id = 43,
            TorrentId = 91,
            Url = "http://badtracker.example.com/announce",
            Enabled = true,
            Status = TrackerStatus.Working
        };

        TrackerStatus? statusDuringIo = null;
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(x =>
            {
                statusDuringIo = tracker.Status;
                return new TrackerAnnounceResponse
                {
                    Success = false,
                    FailureReason = "Connection timed out"
                };
            });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.False);
        Assert.That(statusDuringIo, Is.EqualTo(TrackerStatus.Announcing));
        Assert.That(tracker.Status, Is.EqualTo(TrackerStatus.Failed));

        _trackerEntryService.Received(2).Update(tracker);

        _eventAggregator.Received(1).PublishEvent(Arg.Is<TrackerStatusChangedEvent>(e =>
            e.Torrent.Id == 91 &&
            e.Tracker.Id == 43 &&
            e.PreviousStatus == TrackerStatus.Working &&
            e.NewStatus == TrackerStatus.Announcing));

        _eventAggregator.Received(1).PublishEvent(Arg.Is<TrackerStatusChangedEvent>(e =>
            e.Torrent.Id == 91 &&
            e.Tracker.Id == 43 &&
            e.PreviousStatus == TrackerStatus.Announcing &&
            e.NewStatus == TrackerStatus.Failed));

        _eventAggregator.Received(1).PublishEvent(Arg.Is<TrackerAnnounceEvent>(e =>
            e.Torrent.Id == 91 &&
            e.TrackerId == 43 &&
            e.Status == TrackerStatus.Failed &&
            !e.IsSuccess &&
            e.ErrorMessage == "Connection timed out"));
    }

    [Test]
    public void AnnounceTracker_should_return_rate_limited_failure_when_manual_announce_within_min_announce_interval()
    {
        var torrent = new Torrent
        {
            Id = 101,
            Name = "RateLimit.Torrent",
            InfoHash = "1111222233334444555566667777888899990000",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 101,
            Url = "http://tracker.example.com/announce",
            Enabled = true,
            TotalAnnounces = 1,
            LastAnnounce = DateTime.UtcNow.AddSeconds(-30),
            MinAnnounceInterval = 120
        };

        var result = _service.AnnounceTracker(torrent, tracker, force: false);

        Assert.That(result.Success, Is.False);
        Assert.That(result.RetryAfterSeconds, Is.GreaterThan(0));
        Assert.That(result.FailureReason, Does.Contain("Rate limited: minimum announce interval of 120s not elapsed"));
        _multiTracker.DidNotReceive().Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTracker_should_succeed_when_manual_announce_after_min_announce_interval()
    {
        var torrent = new Torrent
        {
            Id = 102,
            Name = "Allowed.Torrent",
            InfoHash = "2222333344445555666677778888999900001111",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 2,
            TorrentId = 102,
            Url = "http://tracker.example.com/announce",
            Enabled = true,
            TotalAnnounces = 1,
            LastAnnounce = DateTime.UtcNow.AddSeconds(-130),
            MinAnnounceInterval = 120
        };

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true, Interval = 1800 });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.True);
        _multiTracker.Received(1).Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTracker_should_not_block_first_announce()
    {
        var torrent = new Torrent
        {
            Id = 103,
            Name = "FirstAnnounce.Torrent",
            InfoHash = "3333444455556666777788889999000011112222",
            Status = TorrentStatus.Downloading
        };

        var tracker = new TrackerEntry
        {
            Id = 3,
            TorrentId = 103,
            Url = "http://tracker.example.com/announce",
            Enabled = true,
            TotalAnnounces = 0,
            LastAnnounce = null,
            MinAnnounceInterval = 120
        };

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true, Interval = 1800 });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(result.Success, Is.True);
        _multiTracker.Received(1).Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_rate_limit_trackers_within_min_announce_interval()
    {
        var torrent = new Torrent
        {
            Id = 104,
            Name = "MultiTracker.RateLimit",
            InfoHash = "4444555566667777888899990000111122223333",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 4,
            TorrentId = 104,
            Url = "http://tracker.example.com/announce",
            Enabled = true,
            TotalAnnounces = 1,
            LastAnnounce = DateTime.UtcNow.AddSeconds(-20),
            MinAnnounceInterval = 60
        };

        _trackerEntryService.GetByTorrentId(104).Returns(new List<TrackerEntry> { tracker });

        var results = _service.AnnounceTorrent(torrent, force: false);

        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(results[0].Success, Is.False);
        Assert.That(results[0].RetryAfterSeconds, Is.GreaterThan(0));
        Assert.That(results[0].FailureReason, Does.Contain("Rate limited: minimum announce interval of 60s not elapsed"));
        _multiTracker.DidNotReceive().Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_fallback_to_half_interval_or_60_when_min_interval_omitted()
    {
        var torrent = new Torrent
        {
            Id = 105,
            Name = "FallbackInterval.Torrent",
            InfoHash = "5555666677778888999900001111222233334444",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 5,
            TorrentId = 105,
            Url = "http://tracker.example.com/announce",
            Enabled = true,
            TotalAnnounces = 1,
            LastAnnounce = DateTime.UtcNow.AddSeconds(-15),
            MinAnnounceInterval = 0,
            AnnounceInterval = 1800
        };

        _trackerEntryService.GetByTorrentId(105).Returns(new List<TrackerEntry> { tracker });

        var results = _service.AnnounceTorrent(torrent, force: false);

        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(results[0].Success, Is.False);
        Assert.That(results[0].FailureReason, Does.Contain("Rate limited: minimum announce interval of 60s not elapsed"));
    }

    [Test]
    public void AnnounceTorrent_should_not_leak_simulated_upload_bytes_to_external_tracker_when_torrent_is_simulated()
    {
        var torrent = new Torrent
        {
            Id = 201,
            Name = "Simulated.Ratio.Torrent",
            InfoHash = "1111222233334444555566667777888899990000",
            Uploaded = 100_000_000,
            RealUploaded = 0,
            SimulatedUploaded = 100_000_000,
            IsSimulated = true,
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 1, TorrentId = 201, Url = "http://external-tracker.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(201).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Uploaded == 0),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_report_real_wire_bytes_to_external_tracker_when_simulation_mode_enabled()
    {
        _configService.SimulationModeEnabled.Returns(true);

        var torrent = new Torrent
        {
            Id = 202,
            Name = "Simulated.Mode.Torrent",
            InfoHash = "2222333344445555666677778888999900001111",
            Uploaded = 75_000_000,
            RealUploaded = 12_345,
            SimulatedUploaded = 74_987_655,
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 2, TorrentId = 202, Url = "http://external-tracker.org/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(202).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Uploaded == 12_345),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_allow_simulated_upload_bytes_to_loopback_or_mock_tracker()
    {
        var torrent = new Torrent
        {
            Id = 203,
            Name = "Local.Simulated.Torrent",
            InfoHash = "3333444455556666777788889999000011112222",
            Uploaded = 50_000_000,
            RealUploaded = 0,
            SimulatedUploaded = 50_000_000,
            IsSimulated = true,
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 3, TorrentId = 203, Url = "http://127.0.0.1:8989/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(203).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Uploaded == 50_000_000),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_align_peer_id_with_client_profile_from_torrent_ClientProfile()
    {
        var torrent = new Torrent
        {
            Id = 204,
            Name = "Transmission.Torrent",
            InfoHash = "4444555566667777888899990000111122223333",
            ClientProfile = "Transmission",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 4, TorrentId = 204, Url = "http://tracker.example.com/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(204).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r =>
                r.PeerId.StartsWith("-TR3000-") &&
                r.UserAgent.Contains("Transmission") &&
                r.ClientProfile != null &&
                r.ClientProfile.Name.Contains("Transmission")),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_align_peer_id_with_BitTorrentUserAgent_when_client_behavior_is_disabled()
    {
        var torrent = new Torrent
        {
            Id = 205,
            Name = "CustomAgent.Torrent",
            InfoHash = "5555666677778888999900001111222233334444",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 5, TorrentId = 205, Url = "http://tracker.example.com/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(205).Returns(new List<TrackerEntry> { tracker });
        _configService.ClientBehaviorEngineEnabled.Returns(false);
        _configService.BitTorrentUserAgent.Returns("Transmission/3.00");

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r =>
                r.PeerId.StartsWith("-TR3000-") &&
                r.UserAgent == "Transmission/3.00" &&
                r.ClientProfile != null &&
                r.ClientProfile.Name.Contains("Transmission")),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_should_use_IClientProfileFactory_when_available()
    {
        var mockProfileFactory = Substitute.For<IClientProfileFactory>();
        var transmissionProfile = new NzbDrone.Core.Simulation.ClientBehavior.Profiles.TransmissionProfile();
        mockProfileFactory.GetAvailableProviders().Returns(new List<IClientProfile> { transmissionProfile });

        var service = new TrackerAnnounceService(
            _trackerEntryService,
            _multiTracker,
            _peerDiscovery,
            _eventLogService,
            _configService,
            _trackerMetricService,
            eventAggregator: null,
            torrentService: _torrentService,
            clientBehaviorSimulator: null,
            vpnKillSwitchService: null,
            clientProfileFactory: mockProfileFactory);

        var torrent = new Torrent
        {
            Id = 206,
            Name = "Factory.Torrent",
            InfoHash = "6666777788889999000011112222333344445555",
            ClientProfile = "Transmission 3.00",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry { Id = 6, TorrentId = 206, Url = "http://tracker.example.com/announce", Enabled = true };
        _trackerEntryService.GetByTorrentId(206).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });

        var results = service.AnnounceTorrent(torrent, force: true);

        Assert.That(results.Count, Is.EqualTo(1));
        mockProfileFactory.Received().GetAvailableProviders();
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.PeerId.StartsWith("-TR3000-")),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_keeps_peer_id_and_key_stable_for_per_torrent_client_profile()
    {
        var simulator = CreateIdentitySimulator();
        var service = CreateIdentityService(simulator);
        var torrent = IdentityTorrent(clientProfile: "Transmission");
        var captured = CaptureAnnounces(torrent);

        service.AnnounceTorrent(torrent, force: true);
        service.AnnounceTorrent(torrent, force: true);

        AssertStableIdentity(captured, "-TR3000-", "Transmission");
    }

    [Test]
    public void AnnounceTorrent_keeps_peer_id_and_key_stable_in_anonymous_mode()
    {
        _configService.AnonymousMode.Returns(true);
        _configService.ClientBehaviorEngineEnabled.Returns(true);
        _configService.PrimaryClient.Returns("Transmission");

        var simulator = CreateIdentitySimulator();
        var service = CreateIdentityService(simulator);
        var torrent = IdentityTorrent();
        var captured = CaptureAnnounces(torrent);

        service.AnnounceTorrent(torrent, force: true);
        service.AnnounceTorrent(torrent, force: true);

        AssertStableIdentity(captured, "-TR3000-", "Transmission");
        Assert.That(captured[0].PeerId, Is.Not.EqualTo("-SD1000-000000000000"));
    }

    [Test]
    public void AnnounceTorrent_keeps_peer_id_and_key_stable_when_only_user_agent_selects_the_profile()
    {
        _configService.ClientBehaviorEngineEnabled.Returns(false);
        _configService.AnonymousMode.Returns(false);
        _configService.BitTorrentUserAgent.Returns("Transmission/3.00");

        var simulator = CreateIdentitySimulator();
        var service = CreateIdentityService(simulator);
        var torrent = IdentityTorrent();
        var captured = CaptureAnnounces(torrent);

        service.AnnounceTorrent(torrent, force: true);
        service.AnnounceTorrent(torrent, force: true);

        AssertStableIdentity(captured, "-TR3000-", "Transmission");
        Assert.That(captured[0].UserAgent, Is.EqualTo("Transmission/3.00"));
    }

    [Test]
    public void AnnounceTorrent_peer_ids_differ_between_torrents_and_are_not_the_hardcoded_seedarr_id()
    {
        var simulator = CreateIdentitySimulator();
        var service = CreateIdentityService(simulator);
        var first = IdentityTorrent(id: 301, infoHash: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var second = IdentityTorrent(id: 302, infoHash: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        var captured = CaptureAnnounces(first, second);

        service.AnnounceTorrent(first, force: true);
        service.AnnounceTorrent(second, force: true);

        Assert.That(captured[0].PeerId, Is.Not.EqualTo(captured[1].PeerId));
        Assert.That(captured[0].PeerId, Does.Not.StartWith("-SD1000-"));
        Assert.That(captured[1].PeerId, Does.Not.StartWith("-SD1000-"));
        Assert.That(captured[0].PeerId, Has.Length.EqualTo(20));
        Assert.That(captured[1].PeerId, Has.Length.EqualTo(20));
    }

    private ClientBehaviorSimulator CreateIdentitySimulator()
    {
        var factory = Substitute.For<IClientProfileFactory>();
        factory.GetAvailableProviders().Returns(new List<IClientProfile>());
        return new ClientBehaviorSimulator(_configService, factory);
    }

    private TrackerAnnounceService CreateIdentityService(IClientBehaviorSimulator simulator)
    {
        return new TrackerAnnounceService(
            _trackerEntryService,
            _multiTracker,
            _peerDiscovery,
            _eventLogService,
            _configService,
            _trackerMetricService,
            eventAggregator: _eventAggregator,
            torrentService: _torrentService,
            clientBehaviorSimulator: simulator,
            vpnKillSwitchService: _vpnKillSwitchService);
    }

    private static Torrent IdentityTorrent(int id = 300, string infoHash = "abcdeabcdeabcdeabcdeabcdeabcdeabcdeabcde", string clientProfile = null)
    {
        return new Torrent
        {
            Id = id,
            Name = "Identity.Torrent",
            InfoHash = infoHash,
            ClientProfile = clientProfile,
            Status = TorrentStatus.Seeding,
            TotalSize = 1000,
            Uploaded = 10,
            Downloaded = 1000
        };
    }

    private List<TrackerAnnounceRequest> CaptureAnnounces(params Torrent[] torrents)
    {
        foreach (var torrent in torrents)
        {
            _trackerEntryService.GetByTorrentId(torrent.Id).Returns(new List<TrackerEntry>
            {
                new() { Id = torrent.Id, TorrentId = torrent.Id, Url = "http://127.0.0.1:6969/announce", Enabled = true }
            });
        }

        var captured = new List<TrackerAnnounceRequest>();
        _multiTracker.Announce(Arg.Do<TrackerAnnounceRequest>(captured.Add), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true });
        return captured;
    }

    private static void AssertStableIdentity(List<TrackerAnnounceRequest> captured, string peerPrefix, string profileNamePart)
    {
        Assert.That(captured, Has.Count.EqualTo(2));
        Assert.That(captured[0].PeerId, Is.EqualTo(captured[1].PeerId));
        Assert.That(captured[0].Key, Is.EqualTo(captured[1].Key));
        Assert.That(captured[0].PeerId, Does.StartWith(peerPrefix));
        Assert.That(captured[0].PeerId, Has.Length.EqualTo(20));
        Assert.That(captured[0].Key, Has.Length.EqualTo(8));
        Assert.That(captured[0].UserAgent, Does.Contain(profileNamePart));
        Assert.That(captured[0].ClientProfile.Name, Does.Contain(profileNamePart));
        Assert.That(captured[1].ClientProfile.Name, Does.Contain(profileNamePart));
    }

    [Test]
    public void IsLoopbackOrMockTracker_should_correctly_identify_loopback_and_external_urls()
    {
        Assert.That(TrackerAnnounceService.IsLoopbackOrMockTracker("http://127.0.0.1:1337/announce"), Is.True);
        Assert.That(TrackerAnnounceService.IsLoopbackOrMockTracker("http://localhost:8080/announce"), Is.True);
        Assert.That(TrackerAnnounceService.IsLoopbackOrMockTracker("http://[::1]:8080/announce"), Is.True);
        Assert.That(TrackerAnnounceService.IsLoopbackOrMockTracker("mock://tracker.local/announce"), Is.True);
        Assert.That(TrackerAnnounceService.IsLoopbackOrMockTracker("http://tracker.example.com/announce"), Is.False);
        Assert.That(TrackerAnnounceService.IsLoopbackOrMockTracker("udp://tracker.openbittorrent.com:6969/announce"), Is.False);
    }

    [Test]
    public void AnnounceTorrent_should_group_enabled_trackers_by_tier_and_pass_tiered_structure_to_multi_tracker_manager()
    {
        var torrent = new Torrent
        {
            Id = 55,
            Name = "TierTest",
            InfoHash = "1234567890123456789012345678901234567890",
            Uploaded = 0,
            Downloaded = 0,
            TotalSize = 1000,
            Status = TorrentStatus.Downloading
        };

        var tracker1 = new TrackerEntry { Id = 1, TorrentId = 55, Url = "http://tier0-t1.org/announce", Tier = 0, Enabled = true };
        var tracker2 = new TrackerEntry { Id = 2, TorrentId = 55, Url = "http://tier0-t2.org/announce", Tier = 0, Enabled = true };
        var tracker3 = new TrackerEntry { Id = 3, TorrentId = 55, Url = "http://tier1-t1.org/announce", Tier = 1, Enabled = true };

        _trackerEntryService.GetByTorrentId(55).Returns(new List<TrackerEntry> { tracker1, tracker2, tracker3 });

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                TrackerUrl = tracker1.Url,
                TrackerResponses = new List<TrackerAnnounceResponse>
                {
                    new() { TrackerUrl = tracker1.Url, Success = true, Complete = 5, Incomplete = 1, Interval = 1800 }
                }
            });

        var results = _service.AnnounceTorrent(torrent, force: true);

        _multiTracker.Received(1).Announce(
            Arg.Any<TrackerAnnounceRequest>(),
            Arg.Is<List<List<string>>>(tiers =>
                tiers.Count == 2 &&
                tiers[0].Contains("http://tier0-t1.org/announce") &&
                tiers[0].Contains("http://tier0-t2.org/announce") &&
                tiers[1].Contains("http://tier1-t1.org/announce")));
    }

    [Test]
    public void AnnounceTorrent_should_auto_disable_tracker_after_five_consecutive_failures()
    {
        var torrent = new Torrent
        {
            Id = 56,
            Name = "AutoDisableTest",
            InfoHash = "1234567890123456789012345678901234567891",
            Uploaded = 0,
            Downloaded = 0,
            TotalSize = 1000,
            Status = TorrentStatus.Downloading
        };

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 56,
            Url = "http://failtracker.org/announce",
            Tier = 0,
            Enabled = true,
            ConsecutiveFailures = 4
        };

        _trackerEntryService.GetByTorrentId(56).Returns(new List<TrackerEntry> { tracker });
        _configService.FailoverMaxConsecutiveFailures.Returns(5);

        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = false,
                FailureReason = "Connection refused",
                TrackerResponses = new List<TrackerAnnounceResponse>
                {
                    new() { TrackerUrl = tracker.Url, Success = false, FailureReason = "Connection refused" }
                }
            });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(tracker.ConsecutiveFailures, Is.EqualTo(5));
        Assert.That(tracker.Enabled, Is.False);
        Assert.That(tracker.Status, Is.EqualTo(TrackerStatus.Disabled));
    }

    [Test]
    public void AnnounceTorrent_should_promote_successful_tracker_in_tier_order()
    {
        var torrent = new Torrent
        {
            Id = 57,
            Name = "PromotionTest",
            InfoHash = "1234567890123456789012345678901234567892",
            Uploaded = 0,
            Downloaded = 0,
            TotalSize = 1000,
            Status = TorrentStatus.Downloading
        };

        var tracker1 = new TrackerEntry { Id = 1, TorrentId = 57, Url = "mock://tier0-t1.org/announce", Tier = 0, Enabled = true, TotalAnnounces = 1 };
        var tracker2 = new TrackerEntry { Id = 2, TorrentId = 57, Url = "mock://tier0-t2.org/announce", Tier = 0, Enabled = true, TotalAnnounces = 1 };

        _trackerEntryService.GetByTorrentId(57).Returns(new List<TrackerEntry> { tracker1, tracker2 });

        // First announce: t2 succeeds
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                TrackerUrl = tracker2.Url,
                TrackerResponses = new List<TrackerAnnounceResponse>
                {
                    new() { TrackerUrl = tracker2.Url, Success = true, Complete = 5, Incomplete = 1, Interval = 1800 }
                }
            });

        _service.AnnounceTorrent(torrent, force: true);

        // Second announce: verify that t2 was promoted to head of tier
        _service.AnnounceTorrent(torrent, force: true);

        _multiTracker.Received().Announce(
            Arg.Any<TrackerAnnounceRequest>(),
            Arg.Is<List<List<string>>>(tiers =>
                tiers.Count == 1 &&
                tiers[0][0] == "mock://tier0-t2.org/announce" &&
                tiers[0][1] == "mock://tier0-t1.org/announce"));
    }

    [Test]
    public void Announce_sends_started_again_after_stopped_even_when_the_entry_has_history()
    {
        var torrent = new Torrent
        {
            Id = 7,
            Name = "Resume",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Uploaded = 100,
            Downloaded = 100,
            TotalSize = 100,
            Status = TorrentStatus.Seeding
        };
        var entry = new TrackerEntry
        {
            Id = 3,
            TorrentId = 7,
            Url = "http://127.0.0.1:6969/announce",
            Enabled = true,
            TotalAnnounces = 4,
            SuccessfulAnnounces = 4,
            LastAnnounce = DateTime.UtcNow.AddHours(-2),
            NextAnnounce = DateTime.UtcNow.AddMinutes(-1),
            AnnounceInterval = 1800,
            MinAnnounceInterval = 60
        };
        _trackerEntryService.GetByTorrentId(7).Returns(new List<TrackerEntry> { entry });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true, Complete = 1, Incomplete = 0, Interval = 1800, MinInterval = 60 });

        _service.AnnounceTorrent(torrent, force: true);
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(request => request.Event == AnnounceEvent.Started),
            Arg.Any<List<List<string>>>());

        _multiTracker.ClearReceivedCalls();
        _service.AnnounceTorrent(torrent, force: true);
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(request => request.Event == AnnounceEvent.None),
            Arg.Any<List<List<string>>>());

        _service.AnnounceTorrent(torrent, force: true, eventType: AnnounceEvent.Stopped);
        _multiTracker.ClearReceivedCalls();
        _service.AnnounceTorrent(torrent, force: true);
        _multiTracker.Received(1).Announce(
            Arg.Is<TrackerAnnounceRequest>(request => request.Event == AnnounceEvent.Started),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void Session_start_helpers_ignore_missing_entries_and_blank_urls()
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var needs = typeof(TrackerAnnounceService).GetMethod("NeedsSessionStart", flags);
        var remember = typeof(TrackerAnnounceService).GetMethod("RememberSessionStart", flags);
        var forget = typeof(TrackerAnnounceService).GetMethod("ForgetSessionStart", flags);

        Assert.That((bool)needs.Invoke(_service, new object[] { null }), Is.False);
        Assert.DoesNotThrow(() => remember.Invoke(_service, new object[] { null }));
        Assert.DoesNotThrow(() => remember.Invoke(_service, new object[] { new TrackerEntry { TorrentId = 1, Url = "   " } }));
        Assert.DoesNotThrow(() => forget.Invoke(_service, new object[] { null }));
        Assert.DoesNotThrow(() => forget.Invoke(_service, new object[] { new TrackerEntry { TorrentId = 1, Url = string.Empty } }));
    }

    [Test]
    public void AnnounceTracker_stopped_clears_the_session_start_flag()
    {
        var torrent = new Torrent
        {
            Id = 11,
            Name = "Single",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Uploaded = 10,
            Downloaded = 10,
            TotalSize = 10,
            Status = TorrentStatus.Seeding
        };
        var entry = new TrackerEntry
        {
            Id = 11,
            TorrentId = 11,
            Url = "http://127.0.0.1:6970/announce",
            Enabled = true,
            TotalAnnounces = 3,
            LastAnnounce = DateTime.UtcNow.AddHours(-3)
        };
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true, Complete = 1, Incomplete = 0, Interval = 1800, MinInterval = 60 });

        var stopped = _service.AnnounceTracker(torrent, entry, force: true, eventType: AnnounceEvent.Stopped);
        Assert.That(stopped.Success, Is.True);
        _multiTracker.Received().Announce(
            Arg.Is<TrackerAnnounceRequest>(request => request.Event == AnnounceEvent.Stopped),
            Arg.Any<List<List<string>>>());

        _multiTracker.ClearReceivedCalls();
        var restarted = _service.AnnounceTracker(torrent, entry, force: true);
        Assert.That(restarted.Success, Is.True);
        _multiTracker.Received().Announce(
            Arg.Is<TrackerAnnounceRequest>(request => request.Event == AnnounceEvent.Started),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public async Task Concurrent_announces_for_the_same_torrent_hit_the_tracker_once()
    {
        var torrent = new Torrent
        {
            Id = 9,
            Name = "Race",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Uploaded = 1,
            Downloaded = 10,
            TotalSize = 10,
            Status = TorrentStatus.Seeding
        };
        var stored = new TrackerEntry
        {
            Id = 1,
            TorrentId = 9,
            Url = "http://tracker.example/announce",
            Enabled = true
        };
        _trackerEntryService.GetByTorrentId(9).Returns(_ => new List<TrackerEntry>
        {
            new()
            {
                Id = stored.Id,
                TorrentId = stored.TorrentId,
                Url = stored.Url,
                Enabled = stored.Enabled,
                TotalAnnounces = stored.TotalAnnounces,
                SuccessfulAnnounces = stored.SuccessfulAnnounces,
                LastAnnounce = stored.LastAnnounce
            }
        });
        _trackerEntryService.Update(Arg.Any<TrackerEntry>()).Returns(call =>
        {
            var updated = call.Arg<TrackerEntry>();
            lock (stored)
            {
                stored.TotalAnnounces = updated.TotalAnnounces;
                stored.SuccessfulAnnounces = updated.SuccessfulAnnounces;
                stored.LastAnnounce = updated.LastAnnounce;
            }

            return updated;
        });

        var calls = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _multiTracker.AnnounceAsync(
                Arg.Any<TrackerAnnounceRequest>(),
                Arg.Any<List<List<string>>>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                Interlocked.Increment(ref calls);
                started.TrySetResult();
                return release.Task.ContinueWith(
                    _ => new TrackerAnnounceResponse
                    {
                        Success = true,
                        Complete = 1,
                        Incomplete = 0,
                        Interval = 1800,
                        MinInterval = 60
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            });

        var first = _service.AnnounceTorrentAsync(torrent, force: true);
        var entered = await Task.WhenAny(started.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.That(entered, Is.SameAs(started.Task));

        var second = _service.AnnounceTorrentAsync(torrent);
        var third = _service.AnnounceTorrentAsync(torrent, force: true);
        await Task.Delay(150);

        Assert.That(Volatile.Read(ref calls), Is.EqualTo(1));
        release.TrySetResult();
        await Task.WhenAll(first, second, third);

        Assert.That(Volatile.Read(ref calls), Is.EqualTo(1));
        Assert.That(stored.SuccessfulAnnounces, Is.EqualTo(1));
        Assert.That(stored.TotalAnnounces, Is.EqualTo(1));
    }

    [Test]
    public void PromoteTracker_replaces_the_tier_list_instead_of_mutating_it()
    {
        var torrent = new Torrent
        {
            Id = 4,
            Name = "Tiers",
            InfoHash = "abcdefabcdefabcdefabcdefabcdefabcdefabcd",
            Status = TorrentStatus.Seeding,
            TotalSize = 100,
            Downloaded = 100
        };
        var first = new TrackerEntry { Id = 1, TorrentId = 4, Url = "http://127.0.0.1/a", Tier = 0, Enabled = true };
        var second = new TrackerEntry { Id = 2, TorrentId = 4, Url = "http://127.0.0.1/b", Tier = 0, Enabled = true };
        _trackerEntryService.GetByTorrentId(4).Returns(new List<TrackerEntry> { first, second });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                Complete = 1,
                Incomplete = 0,
                Interval = 1800,
                MinInterval = 60
            });

        _service.AnnounceTorrent(torrent, force: true);

        var map = (ConcurrentDictionary<int, List<List<string>>>)typeof(TrackerAnnounceService)
            .GetField("_torrentTierOrder", BindingFlags.NonPublic | BindingFlags.Instance)
            .GetValue(_service);
        var shared = map[4][0];
        var before = shared.ToList();
        var trailing = before[1];

        typeof(TrackerAnnounceService)
            .GetMethod("PromoteTrackerInTorrentTierOrder", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(_service, new object[] { 4, 0, trailing });

        Assert.That(shared, Is.EqualTo(before), "Tier promotion must not mutate a list other announces are reading");
        Assert.That(map[4][0][0], Is.EqualTo(trailing));
    }

    [TestCase(AnnounceEvent.Stopped)]
    [TestCase(AnnounceEvent.Completed)]
    public async Task Final_announce_waits_for_the_in_flight_announce_instead_of_being_dropped(AnnounceEvent finalEvent)
    {
        var torrent = new Torrent
        {
            Id = 12,
            Name = "Final",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Uploaded = 1,
            Downloaded = 10,
            TotalSize = 10,
            Status = TorrentStatus.Seeding
        };
        _trackerEntryService.GetByTorrentId(12).Returns(_ => new List<TrackerEntry>
        {
            new() { Id = 5, TorrentId = 12, Url = "http://tracker.example/final", Enabled = true }
        });

        var events = new ConcurrentQueue<AnnounceEvent>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _multiTracker.AnnounceAsync(
                Arg.Any<TrackerAnnounceRequest>(),
                Arg.Any<List<List<string>>>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                events.Enqueue(call.Arg<TrackerAnnounceRequest>().Event);
                started.TrySetResult();
                var response = new TrackerAnnounceResponse
                {
                    Success = true,
                    Complete = 1,
                    Incomplete = 0,
                    Interval = 1800,
                    MinInterval = 60
                };
                return events.Count == 1
                    ? release.Task.ContinueWith(
                        _ => response,
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default)
                    : Task.FromResult(response);
            });

        var regular = _service.AnnounceTorrentAsync(torrent, force: true);
        var entered = await Task.WhenAny(started.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.That(entered, Is.SameAs(started.Task));

        var final = _service.AnnounceTorrentAsync(torrent, force: true, eventType: finalEvent);
        await Task.Delay(150);
        Assert.That(final.IsCompleted, Is.False, "The final announce must wait for the in-flight one");
        Assert.That(events.Count, Is.EqualTo(1));

        release.TrySetResult();
        await Task.WhenAll(regular, final);

        Assert.That(events.ToArray(), Is.EqualTo(new[] { AnnounceEvent.Started, finalEvent }));
        Assert.That(final.Result.Any(result => result.FailureReason == "Already announcing"), Is.False);
    }

    [Test]
    public async Task Single_tracker_stopped_announce_waits_for_the_in_flight_announce()
    {
        var torrent = new Torrent
        {
            Id = 13,
            Name = "SingleFinal",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Uploaded = 1,
            Downloaded = 10,
            TotalSize = 10,
            Status = TorrentStatus.Seeding
        };
        var entry = new TrackerEntry { Id = 6, TorrentId = 13, Url = "http://tracker.example/single", Enabled = true };

        var events = new ConcurrentQueue<AnnounceEvent>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _multiTracker.AnnounceAsync(
                Arg.Any<TrackerAnnounceRequest>(),
                Arg.Any<List<List<string>>>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                events.Enqueue(call.Arg<TrackerAnnounceRequest>().Event);
                started.TrySetResult();
                var response = new TrackerAnnounceResponse { Success = true, Interval = 1800, MinInterval = 60 };
                return events.Count == 1
                    ? release.Task.ContinueWith(
                        _ => response,
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default)
                    : Task.FromResult(response);
            });

        var regular = _service.AnnounceTrackerAsync(torrent, entry, force: true);
        var entered = await Task.WhenAny(started.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.That(entered, Is.SameAs(started.Task));

        var stopped = _service.AnnounceTrackerAsync(torrent, entry, force: true, eventType: AnnounceEvent.Stopped);
        var busy = await _service.AnnounceTrackerAsync(torrent, entry, force: true);
        Assert.That(busy.FailureReason, Is.EqualTo("Already announcing"), "Regular announces are still deduplicated");

        release.TrySetResult();
        await Task.WhenAll(regular, stopped);

        Assert.That(stopped.Result.FailureReason, Is.Not.EqualTo("Already announcing"));
        Assert.That(events.ToArray(), Is.EqualTo(new[] { AnnounceEvent.Started, AnnounceEvent.Stopped }));
    }

    [Test]
    public void AnnounceTorrent_force_re_enables_failure_disabled_trackers()
    {
        var torrent = new Torrent
        {
            Id = 573,
            Name = "Fullmetal Alchemist",
            InfoHash = "4ebef3dcd8e69e22f10dcaf7dc1caaa59762b3e7",
            Status = TorrentStatus.Seeding,
            Progress = 1,
            IsPrivate = true
        };

        var tracker = new TrackerEntry
        {
            Id = 6191,
            TorrentId = 573,
            Url = "https://ssl.empirehost.me/passkey/announce",
            Tier = 1,
            Enabled = false,
            Status = TrackerStatus.Disabled,
            ConsecutiveFailures = 5,
            TotalAnnounces = 5,
            SuccessfulAnnounces = 0,
            LastErrorTime = DateTime.UtcNow.AddDays(-3),
            ErrorMessage = "The circuit is now open and is not allowing calls."
        };

        _trackerEntryService.GetByTorrentId(573).Returns(new List<TrackerEntry> { tracker });
        _configService.FailoverMaxConsecutiveFailures.Returns(5);
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                Complete = 8,
                Incomplete = 1,
                Interval = 1800,
                TrackerResponses = new List<TrackerAnnounceResponse>
                {
                    new() { TrackerUrl = tracker.Url, Success = true, Complete = 8, Incomplete = 1, Interval = 1800 }
                }
            });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(tracker.Enabled, Is.True);
        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(results[0].Success, Is.True);
        Assert.That(tracker.Status, Is.EqualTo(TrackerStatus.Working));
    }

    [Test]
    public void AnnounceTorrent_does_not_count_http_circuit_open_toward_disable()
    {
        var torrent = new Torrent
        {
            Id = 80,
            Name = "CircuitOpen",
            InfoHash = "1234567890123456789012345678901234567890",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 80,
            Url = "https://ssl.empirehost.me/passkey/announce",
            Enabled = true,
            ConsecutiveFailures = 4
        };

        _trackerEntryService.GetByTorrentId(80).Returns(new List<TrackerEntry> { tracker });
        _configService.FailoverMaxConsecutiveFailures.Returns(5);
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = false,
                FailureReason = "The circuit is now open and is not allowing calls.",
                TrackerResponses = new List<TrackerAnnounceResponse>
                {
                    new()
                    {
                        TrackerUrl = tracker.Url,
                        Success = false,
                        FailureReason = "The circuit is now open and is not allowing calls."
                    }
                }
            });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(results[0].Success, Is.False);
        Assert.That(tracker.Enabled, Is.True);
        Assert.That(tracker.Status, Is.EqualTo(TrackerStatus.Failed));
        Assert.That(tracker.ConsecutiveFailures, Is.EqualTo(4));
    }

    [Test]
    public void AnnounceTorrent_without_force_skips_recently_disabled_trackers()
    {
        var torrent = new Torrent
        {
            Id = 81,
            Name = "StillCoolingDown",
            InfoHash = "1234567890123456789012345678901234567891",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 2,
            TorrentId = 81,
            Url = "https://routing.bgp.technology/passkey/announce",
            Enabled = false,
            Status = TrackerStatus.Disabled,
            ConsecutiveFailures = 5,
            LastErrorTime = DateTime.UtcNow.AddMinutes(-5)
        };

        _trackerEntryService.GetByTorrentId(81).Returns(new List<TrackerEntry> { tracker });
        _configService.FailoverMaxConsecutiveFailures.Returns(5);
        _configService.FailoverMaxBackoffSeconds.Returns(3600);

        var results = _service.AnnounceTorrent(torrent, force: false);

        Assert.That(results, Is.Empty);
        Assert.That(tracker.Enabled, Is.False);
    }

    [Test]
    public void AnnounceTorrent_force_resets_http_circuit_and_skips_min_interval()
    {
        var torrent = new Torrent
        {
            Id = 82,
            Name = "Fullmetal Alchemist Brotherhood",
            InfoHash = "abcdef0123456789abcdef0123456789abcdef01",
            Status = TorrentStatus.Seeding,
            Progress = 1,
            IsPrivate = true
        };

        var tracker = new TrackerEntry
        {
            Id = 9,
            TorrentId = 82,
            Url = "https://ssl.empirehost.me/passkey/announce",
            Enabled = true,
            TotalAnnounces = 3,
            LastAnnounce = DateTime.UtcNow.AddSeconds(-10),
            MinAnnounceInterval = 1800,
            NextAnnounce = DateTime.UtcNow.AddMinutes(29)
        };

        var resetCount = 0;
        _service.ResetHttpCircuit = () => resetCount++;
        _trackerEntryService.GetByTorrentId(82).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                Complete = 4,
                Incomplete = 1,
                Interval = 1800,
                TrackerResponses = new List<TrackerAnnounceResponse>
                {
                    new() { TrackerUrl = tracker.Url, Success = true, Complete = 4, Incomplete = 1, Interval = 1800 }
                }
            });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(resetCount, Is.EqualTo(1));
        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(results[0].Success, Is.True);
        _multiTracker.Received().Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Event != AnnounceEvent.Stopped),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTorrent_force_re_enables_safety_circuit_tripped_trackers()
    {
        var torrent = new Torrent
        {
            Id = 83,
            Name = "Clayface",
            InfoHash = "bbbbccccddddeeeeffff00001111222233334444",
            Status = TorrentStatus.Paused,
            Progress = 1,
            ErrorMessage = "Circuit breaker tripped: info hash is not authorized with this tracker"
        };

        var tracker = new TrackerEntry
        {
            Id = 10,
            TorrentId = 83,
            Url = "https://routing.bgp.technology/passkey/announce",
            Enabled = false,
            Status = TrackerStatus.Disabled,
            ConsecutiveFailures = 0,
            WarningMessage = "info hash is not authorized with this tracker",
            ErrorMessage = "Circuit breaker tripped: info hash is not authorized with this tracker"
        };

        var resetCount = 0;
        _service.ResetHttpCircuit = () => resetCount++;
        _trackerEntryService.GetByTorrentId(83).Returns(new List<TrackerEntry> { tracker });
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse
            {
                Success = true,
                Complete = 2,
                Incomplete = 0,
                Interval = 1800,
                TrackerResponses = new List<TrackerAnnounceResponse>
                {
                    new() { TrackerUrl = tracker.Url, Success = true, Complete = 2, Incomplete = 0, Interval = 1800 }
                }
            });

        var results = _service.AnnounceTorrent(torrent, force: true);

        Assert.That(resetCount, Is.EqualTo(1));
        Assert.That(tracker.Enabled, Is.True);
        Assert.That(tracker.WarningMessage, Is.Null);
        Assert.That(torrent.Status, Is.EqualTo(TorrentStatus.Seeding));
        Assert.That(torrent.ErrorMessage, Is.Null);
        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(results[0].Success, Is.True);
        _multiTracker.Received().Announce(
            Arg.Is<TrackerAnnounceRequest>(r => r.Event != AnnounceEvent.Stopped),
            Arg.Any<List<List<string>>>());
    }

    [Test]
    public void AnnounceTracker_force_resets_http_circuit_and_announces()
    {
        var torrent = new Torrent
        {
            Id = 84,
            Name = "Force.Single.Tracker",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Status = TorrentStatus.Seeding
        };

        var tracker = new TrackerEntry
        {
            Id = 11,
            TorrentId = 84,
            Url = "https://localhost.stackoverflow.tec/passkey/announce",
            Enabled = true,
            TotalAnnounces = 2,
            LastAnnounce = DateTime.UtcNow.AddSeconds(-5),
            MinAnnounceInterval = 900
        };

        var resetCount = 0;
        _service.ResetHttpCircuit = () => resetCount++;
        _multiTracker.Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>())
            .Returns(new TrackerAnnounceResponse { Success = true, Interval = 1800 });

        var result = _service.AnnounceTracker(torrent, tracker, force: true);

        Assert.That(resetCount, Is.EqualTo(1));
        Assert.That(result.Success, Is.True);
        _multiTracker.Received(1).Announce(Arg.Any<TrackerAnnounceRequest>(), Arg.Any<List<List<string>>>());
    }
}
