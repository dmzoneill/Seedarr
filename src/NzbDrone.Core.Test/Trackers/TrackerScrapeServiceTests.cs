using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Jobs;
using NzbDrone.Core.Peers;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.Trackers;
using NzbDrone.Core.Trackers.Metrics;
using NzbDrone.Core.Trackers.MultiTracker;
using Seedarr.Api.V1.Torrents;

namespace NzbDrone.Core.Test.Trackers;

[TestFixture]
public class TrackerScrapeServiceTests
{
    private IMultiTrackerManager _multiTracker;
    private ITrackerEntryService _trackerEntryService;
    private ITorrentService _torrentService;
    private ITrackerMetricService _trackerMetricService;
    private TrackerScrapeService _service;

    [SetUp]
    public void SetUp()
    {
        _multiTracker = Substitute.For<IMultiTrackerManager>();
        _trackerEntryService = Substitute.For<ITrackerEntryService>();
        _torrentService = Substitute.For<ITorrentService>();
        _trackerMetricService = Substitute.For<ITrackerMetricService>();

        _service = new TrackerScrapeService(
            _multiTracker,
            _trackerEntryService,
            _torrentService,
            _trackerMetricService);
    }

    [Test]
    public async Task ScrapeTorrentAsync_updates_LastScrape_Seeders_Leechers_and_records_metric()
    {
        const int torrentId = 1;
        var torrent = new Torrent
        {
            Id = torrentId,
            Name = "Test Torrent",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            Seeders = 0,
            Leechers = 0,
            Availability = 0.0
        };

        var entry = new TrackerEntry
        {
            Id = 10,
            TorrentId = torrentId,
            Url = "http://tracker.example.com/announce",
            Enabled = true,
            Seeders = 0,
            Leechers = 0,
            LastScrape = null
        };

        _torrentService.Get(torrentId).Returns(torrent);
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry> { entry });

        var scrapeResponse = new TrackerScrapeResponse
        {
            Success = true,
            Complete = 42,
            Incomplete = 13,
            Downloaded = 100
        };
        _multiTracker.ScrapeAsync(entry, torrent.InfoHash, Arg.Any<CancellationToken>())
            .Returns(scrapeResponse);

        var result = await _service.ScrapeTorrentAsync(torrentId);

        _multiTracker.DidNotReceive().Scrape(Arg.Any<TrackerEntry>(), Arg.Any<string>());

        Assert.That(result.Success, Is.True);
        Assert.That(result.Seeders, Is.EqualTo(42));
        Assert.That(result.Leechers, Is.EqualTo(13));
        Assert.That(result.Status, Is.EqualTo("Working"));
        Assert.That(result.SuccessfulScrapes, Is.EqualTo(1));
        Assert.That(result.FailedScrapes, Is.EqualTo(0));

        Assert.That(entry.LastScrape, Is.Not.Null);
        Assert.That(entry.Seeders, Is.EqualTo(42));
        Assert.That(entry.Leechers, Is.EqualTo(13));
        Assert.That(entry.Downloaded, Is.EqualTo(100));
        Assert.That(entry.Status, Is.EqualTo(TrackerStatus.Working));

        _trackerEntryService.Received(1).Update(entry);
        _trackerMetricService.Received(1).RecordScrape(
            entry.Url,
            Arg.Any<long>(),
            true,
            42,
            13,
            100,
            null);

        _torrentService.Received(1).UpdateSwarmStats(torrentId, 42, 13, Arg.Is<double?>(a => a.HasValue && a.Value >= 42.0));
    }

    [Test]
    public async Task ScrapeAllTorrentsAsync_handles_failed_trackers_gracefully_without_aborting_remaining_scrapes()
    {
        var torrent1 = new Torrent { Id = 1, Name = "Torrent 1", InfoHash = "1111111111111111111111111111111111111111" };
        var torrent2 = new Torrent { Id = 2, Name = "Torrent 2", InfoHash = "2222222222222222222222222222222222222222" };
        var torrent3 = new Torrent { Id = 3, Name = "Torrent 3", InfoHash = "3333333333333333333333333333333333333333" };

        var entry1 = new TrackerEntry { Id = 10, TorrentId = 1, Url = "http://tracker1.example.com/announce", Enabled = true };
        var entry2 = new TrackerEntry { Id = 20, TorrentId = 2, Url = "http://tracker2.example.com/announce", Enabled = true };
        var entry3 = new TrackerEntry { Id = 30, TorrentId = 3, Url = "http://tracker3.example.com/announce", Enabled = true };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent1, torrent2, torrent3 });
        _torrentService.Get(1).Returns(torrent1);
        _torrentService.Get(2).Returns(torrent2);
        _torrentService.Get(3).Returns(torrent3);

        _trackerEntryService.GetByTorrentId(1).Returns(new List<TrackerEntry> { entry1 });
        _trackerEntryService.GetByTorrentId(2).Returns(new List<TrackerEntry> { entry2 });
        _trackerEntryService.GetByTorrentId(3).Returns(new List<TrackerEntry> { entry3 });

        // Tracker 1 returns failure response
        _multiTracker.ScrapeAsync(entry1, torrent1.InfoHash, Arg.Any<CancellationToken>())
            .Returns(new TrackerScrapeResponse
            {
                Success = false,
                FailureReason = "Connection timeout"
            });

        // Tracker 2 throws an exception
        _multiTracker.ScrapeAsync(entry2, torrent2.InfoHash, Arg.Any<CancellationToken>())
            .Throws(new InvalidOperationException("Socket error"));

        // Tracker 3 succeeds
        _multiTracker.ScrapeAsync(entry3, torrent3.InfoHash, Arg.Any<CancellationToken>())
            .Returns(new TrackerScrapeResponse
            {
                Success = true,
                Complete = 25,
                Incomplete = 5,
                Downloaded = 50
            });

        var count = await _service.ScrapeAllTorrentsAsync();

        Assert.That(count, Is.EqualTo(3));

        // Metric records for all 3
        _trackerMetricService.Received(1).RecordScrape(
            entry1.Url,
            Arg.Any<long>(),
            false,
            0,
            0,
            0,
            "Connection timeout");

        _trackerMetricService.Received(1).RecordScrape(
            entry2.Url,
            Arg.Any<long>(),
            false,
            0,
            0,
            0,
            "Socket error");

        _trackerMetricService.Received(1).RecordScrape(
            entry3.Url,
            Arg.Any<long>(),
            true,
            25,
            5,
            50,
            null);

        // Torrent 3 updated successfully
        _torrentService.Received(1).UpdateSwarmStats(3, 25, 5, Arg.Any<double?>());
    }

    [Test]
    public async Task ScrapeTorrentAsync_returns_NotFound_when_torrent_does_not_exist()
    {
        _torrentService.Get(999).Returns((Torrent)null);

        var result = await _service.ScrapeTorrentAsync(999);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Status, Is.EqualTo("NotFound"));
    }

    [Test]
    public async Task ScrapeTorrentAsync_returns_NoTrackers_when_no_active_trackers()
    {
        var torrent = new Torrent
        {
            Id = 5,
            InfoHash = "5555555555555555555555555555555555555555",
            TrackerUrl = null
        };
        _torrentService.Get(5).Returns(torrent);
        _trackerEntryService.GetByTorrentId(5).Returns(new List<TrackerEntry>());

        var result = await _service.ScrapeTorrentAsync(5);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Status, Is.EqualTo("NoTrackers"));
    }

    [Test]
    public void TrackerScrapeJob_executes_ScrapeAllTorrentsAsync()
    {
        var scrapeService = Substitute.For<ITrackerScrapeService>();
        scrapeService.ScrapeAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(5));

        var job = new TrackerScrapeJob(scrapeService);
        Assert.That(job.DefaultInterval, Is.EqualTo(60));

        job.Execute(CancellationToken.None);

        scrapeService.Received(1).ScrapeAllTorrentsAsync(Arg.Any<CancellationToken>());
    }

    [Test]
    public void TrackerScrapeJob_propagates_scrape_failures()
    {
        var scrapeService = Substitute.For<ITrackerScrapeService>();
        scrapeService.ScrapeAllTorrentsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<int>(new InvalidOperationException("scrape failed")));

        var job = new TrackerScrapeJob(scrapeService);

        Assert.Throws<InvalidOperationException>(() => job.Execute(CancellationToken.None));
    }

    [Test]
    public async Task Controller_Scrape_endpoint_returns_Ok_with_result_when_torrent_exists()
    {
        const int torrentId = 12;
        var torrent = new Torrent
        {
            Id = torrentId,
            Name = "Active Torrent"
        };
        _torrentService.Get(torrentId).Returns(torrent);

        var scrapeService = Substitute.For<ITrackerScrapeService>();
        var expectedResult = new TrackerScrapeResult
        {
            TorrentId = torrentId,
            Success = true,
            Seeders = 15,
            Leechers = 3,
            Status = "Working"
        };
        scrapeService.ScrapeTorrentAsync(torrentId, Arg.Any<CancellationToken>()).Returns(Task.FromResult(expectedResult));

        var controller = new TorrentController(
            _torrentService,
            Substitute.For<ITorrentFileService>(),
            _trackerEntryService,
            Substitute.For<ITorrentImportService>(),
            Substitute.For<IConnectionManager>(),
            Substitute.For<ITorrentEventLogService>(),
            Substitute.For<IConfigService>(),
            Substitute.For<NzbDrone.SignalR.IBroadcastSignalRMessage>(),
            new TorrentResourceValidator(),
            trackerScrapeService: scrapeService);

        var actionResult = await controller.Scrape(torrentId);

        Assert.That(actionResult, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)actionResult;
        Assert.That(okResult.Value, Is.SameAs(expectedResult));
    }

    [Test]
    public async Task Controller_Scrape_endpoint_returns_NotFound_when_torrent_does_not_exist()
    {
        const int torrentId = 99;
        _torrentService.Get(torrentId).Returns((Torrent)null);

        var scrapeService = Substitute.For<ITrackerScrapeService>();
        var controller = new TorrentController(
            _torrentService,
            Substitute.For<ITorrentFileService>(),
            _trackerEntryService,
            Substitute.For<ITorrentImportService>(),
            Substitute.For<IConnectionManager>(),
            Substitute.For<ITorrentEventLogService>(),
            Substitute.For<IConfigService>(),
            Substitute.For<NzbDrone.SignalR.IBroadcastSignalRMessage>(),
            new TorrentResourceValidator(),
            trackerScrapeService: scrapeService);

        var actionResult = await controller.Scrape(torrentId);

        Assert.That(actionResult, Is.InstanceOf<NotFoundResult>());
        await scrapeService.DidNotReceive().ScrapeTorrentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task TrackerScrapeJob_ExecuteAsync_awaits_ScrapeAllTorrentsAsync()
    {
        var scrapeService = Substitute.For<ITrackerScrapeService>();
        var tcs = new TaskCompletionSource<int>();
        scrapeService.ScrapeAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(tcs.Task);

        var job = new TrackerScrapeJob(scrapeService);
        using var cts = new CancellationTokenSource();

        var executeTask = job.ExecuteAsync(cts.Token);
        Assert.That(executeTask.IsCompleted, Is.False);

        tcs.SetResult(7);
        await executeTask;

        await scrapeService.Received(1).ScrapeAllTorrentsAsync(cts.Token);
    }

    [Test]
    public async Task ScrapeTorrentAsync_forwards_cancellation_token_to_MultiTrackerManager()
    {
        const int torrentId = 42;
        var torrent = new Torrent
        {
            Id = torrentId,
            Name = "Token Torrent",
            InfoHash = "0123456789abcdef0123456789abcdef01234567"
        };
        var entry = new TrackerEntry
        {
            Id = 11,
            TorrentId = torrentId,
            Url = "udp://tracker.example.com:1337/announce",
            Enabled = true
        };
        _torrentService.Get(torrentId).Returns(torrent);
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry> { entry });

        using var cts = new CancellationTokenSource();
        _multiTracker.ScrapeAsync(entry, torrent.InfoHash, cts.Token)
            .Returns(new TrackerScrapeResponse { Success = true, Complete = 3, Incomplete = 1 });

        var result = await _service.ScrapeTorrentAsync(torrentId, cts.Token);

        Assert.That(result.Success, Is.True);
        await _multiTracker.Received(1).ScrapeAsync(entry, torrent.InfoHash, cts.Token);
        _multiTracker.DidNotReceive().Scrape(Arg.Any<TrackerEntry>(), Arg.Any<string>());
    }

    [Test]
    public async Task ScrapeAllTorrentsAsync_stops_cleanly_when_cycle_timeout_expires()
    {
        var torrents = Enumerable.Range(1, 20)
            .Select(i => new Torrent
            {
                Id = i,
                Name = $"Torrent {i}",
                InfoHash = $"{i:x40}"
            })
            .ToList();
        _torrentService.GetAll().Returns(torrents);

        foreach (var torrent in torrents)
        {
            _torrentService.Get(torrent.Id).Returns(torrent);
            _trackerEntryService.GetByTorrentId(torrent.Id).Returns(new List<TrackerEntry>
            {
                new()
                {
                    Id = torrent.Id * 10,
                    TorrentId = torrent.Id,
                    Url = "http://slow.tracker.invalid/announce",
                    Enabled = true
                }
            });
        }

        _multiTracker.ScrapeAsync(
                Arg.Any<TrackerEntry>(),
                Arg.Any<string>(),
                Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                var token = callInfo.ArgAt<CancellationToken>(2);
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                return new TrackerScrapeResponse { Success = true };
            });

        _service.CycleTimeout = TimeSpan.FromMilliseconds(80);
        var count = await _service.ScrapeAllTorrentsAsync(CancellationToken.None);

        Assert.That(count, Is.LessThan(torrents.Count));
    }
    [Test]
    public async Task ScrapeAllTorrentsAsync_continues_when_one_torrent_throws_and_stops_on_caller_cancel()
    {
        var torrents = new List<Torrent>
        {
            new() { Id = 1, Name = "Failing Torrent", InfoHash = $"{1:x40}" },
            new() { Id = 2, Name = "Good Torrent", InfoHash = $"{2:x40}" },
            new() { Id = 3, Name = "Cancelled Torrent", InfoHash = $"{3:x40}" }
        };
        _torrentService.GetAll().Returns(torrents);
        _torrentService.Get(1).Returns(_ => throw new InvalidOperationException("DB read error"));
        _torrentService.Get(2).Returns(torrents[1]);
        _torrentService.Get(3).Returns(torrents[2]);

        _trackerEntryService.GetByTorrentId(2).Returns(new List<TrackerEntry>
        {
            new() { Id = 21, TorrentId = 2, Url = "udp://good.invalid:1337/announce", Enabled = true }
        });
        _trackerEntryService.GetByTorrentId(3).Returns(new List<TrackerEntry>
        {
            new() { Id = 31, TorrentId = 3, Url = "udp://cancel.invalid:1337/announce", Enabled = true }
        });

        _multiTracker.ScrapeAsync(
                Arg.Is<TrackerEntry>(e => e.Id == 21),
                torrents[1].InfoHash,
                Arg.Any<CancellationToken>())
            .Returns(new TrackerScrapeResponse { Success = true, Complete = 2, Incomplete = 1 });

        var errCount = await _service.ScrapeAllTorrentsAsync(CancellationToken.None);
        Assert.That(errCount, Is.EqualTo(2));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceledCount = await _service.ScrapeAllTorrentsAsync(cts.Token);
        Assert.That(canceledCount, Is.EqualTo(0));
    }

    [Test]
    public async Task ScrapeAllTorrentsAsync_prioritizes_torrents_that_have_never_been_scraped()
    {
        var torrents = Enumerable.Range(1, 4)
            .Select(i => new Torrent { Id = i, Name = $"Torrent {i}", InfoHash = $"{i:x40}" })
            .ToList();
        var entries = torrents.Select(t => new TrackerEntry
        {
            Id = t.Id * 10,
            TorrentId = t.Id,
            Url = $"http://tracker.example.com/{t.Id}",
            Enabled = true,
            LastScrape = t.Id <= 2 ? DateTime.UtcNow : null
        }).ToList();

        _torrentService.GetAll().Returns(torrents);
        _trackerEntryService.All().Returns(entries);
        foreach (var torrent in torrents)
        {
            _torrentService.Get(torrent.Id).Returns(torrent);
            _trackerEntryService.GetByTorrentId(torrent.Id).Returns(entries.Where(e => e.TorrentId == torrent.Id).ToList());
        }

        var scrapedIds = new List<int>();
        _multiTracker.ScrapeAsync(Arg.Any<TrackerEntry>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                lock (scrapedIds)
                {
                    scrapedIds.Add(callInfo.ArgAt<TrackerEntry>(0).TorrentId);
                }

                return new TrackerScrapeResponse { Success = true, Complete = 1 };
            });

        _service.MaxConcurrentTorrents = 1;
        await _service.ScrapeAllTorrentsAsync();

        Assert.That(scrapedIds.Take(2), Is.EqualTo(new[] { 3, 4 }));
    }

    [Test]
    public async Task ScrapeAllTorrentsAsync_skips_tracker_urls_that_already_failed_in_the_same_cycle()
    {
        const string deadUrl = "udp://127.0.0.1:19484/announce";
        var torrents = Enumerable.Range(1, 3)
            .Select(i => new Torrent { Id = i, Name = $"Torrent {i}", InfoHash = $"{i:x40}" })
            .ToList();
        var entries = torrents.Select(t => new TrackerEntry
        {
            Id = t.Id * 10,
            TorrentId = t.Id,
            Url = deadUrl,
            Enabled = true,
            ConsecutiveFailures = 0,
            Status = TrackerStatus.Working
        }).ToList();

        _torrentService.GetAll().Returns(torrents);
        _trackerEntryService.All().Returns(entries);
        foreach (var torrent in torrents)
        {
            _torrentService.Get(torrent.Id).Returns(torrent);
            _trackerEntryService.GetByTorrentId(torrent.Id).Returns(entries.Where(e => e.TorrentId == torrent.Id).ToList());
        }

        var scrapeCalls = 0;
        _multiTracker.ScrapeAsync(Arg.Any<TrackerEntry>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                Interlocked.Increment(ref scrapeCalls);
                return new TrackerScrapeResponse { Success = false, FailureReason = "Connection timed out" };
            });

        _service.MaxConcurrentTorrents = 1;
        await _service.ScrapeAllTorrentsAsync();

        Assert.That(scrapeCalls, Is.EqualTo(1));
        Assert.That(entries[0].ConsecutiveFailures, Is.EqualTo(1));
        Assert.That(entries[1].ConsecutiveFailures, Is.EqualTo(0));
        Assert.That(entries[2].ConsecutiveFailures, Is.EqualTo(0));
        _trackerEntryService.Received(1).Update(entries[0]);
        _trackerEntryService.DidNotReceive().Update(entries[1]);
        _trackerEntryService.DidNotReceive().Update(entries[2]);
    }

    [Test]
    public async Task ScrapeTorrentAsync_does_not_record_vpn_deferral_as_tracker_failure()
    {
        var torrent = new Torrent { Id = 7, Name = "VPN Torrent", InfoHash = $"{7:x40}" };
        var entry = new TrackerEntry
        {
            Id = 70,
            TorrentId = 7,
            Url = "http://tracker.example.com/announce",
            Enabled = true,
            ConsecutiveFailures = 0,
            Status = TrackerStatus.Working,
            LastScrape = null
        };
        _torrentService.Get(7).Returns(torrent);
        _trackerEntryService.GetByTorrentId(7).Returns(new List<TrackerEntry> { entry });
        _multiTracker.ScrapeAsync(entry, torrent.InfoHash, Arg.Any<CancellationToken>())
            .Returns(new TrackerScrapeResponse { Success = false, FailureReason = "VPN outage: scrape deferred" });

        var result = await _service.ScrapeTorrentAsync(7);

        Assert.That(result.Success, Is.False);
        Assert.That(entry.ConsecutiveFailures, Is.EqualTo(0));
        Assert.That(entry.Status, Is.EqualTo(TrackerStatus.Working));
        Assert.That(entry.LastScrape, Is.Null);
        _trackerEntryService.DidNotReceive().Update(entry);
        _trackerMetricService.DidNotReceive().RecordScrape(
            Arg.Any<string>(),
            Arg.Any<long>(),
            Arg.Any<bool>(),
            Arg.Any<int>(),
            Arg.Any<int>(),
            Arg.Any<int>(),
            Arg.Any<string>());
    }

    [Test]
    public async Task ScrapeTorrentAsync_does_not_record_cancellation_as_tracker_failure()
    {
        var torrent = new Torrent { Id = 8, Name = "Cancel Torrent", InfoHash = $"{8:x40}" };
        var entry = new TrackerEntry
        {
            Id = 80,
            TorrentId = 8,
            Url = "udp://tracker.example.com:1337/announce",
            Enabled = true,
            ConsecutiveFailures = 2,
            Status = TrackerStatus.Working,
            LastScrape = null
        };
        _torrentService.Get(8).Returns(torrent);
        _trackerEntryService.GetByTorrentId(8).Returns(new List<TrackerEntry> { entry });

        using var cts = new CancellationTokenSource();
        _multiTracker.ScrapeAsync(entry, torrent.InfoHash, cts.Token)
            .Returns(_ =>
            {
                cts.Cancel();
                return new TrackerScrapeResponse { Success = false, FailureReason = "The operation was canceled." };
            });

        await Assert.ThrowsAsync<OperationCanceledException>(() => _service.ScrapeTorrentAsync(8, cts.Token));
        Assert.That(entry.ConsecutiveFailures, Is.EqualTo(2));
        Assert.That(entry.Status, Is.EqualTo(TrackerStatus.Working));
        Assert.That(entry.LastScrape, Is.Null);
        _trackerEntryService.DidNotReceive().Update(entry);
    }
}
