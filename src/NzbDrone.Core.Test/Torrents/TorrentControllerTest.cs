using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.Categories;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Datastore.Events;
using NzbDrone.Core.MediaEnrichment;
using NzbDrone.Core.Peers;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.Trackers;
using NzbDrone.SignalR;
using Seedarr.Api.V1.Torrents;

namespace NzbDrone.Core.Test.Torrents;

[TestFixture]
public class TorrentControllerTest
{
    private ITorrentService _torrentService;
    private ITorrentFileService _torrentFileService;
    private ITrackerEntryService _trackerEntryService;
    private ITorrentImportService _torrentImportService;
    private IConnectionManager _connectionManager;
    private ITorrentEventLogService _eventLogService;
    private IConfigService _configService;
    private IBroadcastSignalRMessage _signalRBroadcaster;
    private ICategoryService _categoryService;
    private TorrentResourceValidator _validator;
    private ITrackerAnnounceService _trackerAnnounceService;
    private TorrentController _controller;

    [SetUp]
    public void SetUp()
    {
        _torrentService = Substitute.For<ITorrentService>();
        _torrentFileService = Substitute.For<ITorrentFileService>();
        _trackerEntryService = Substitute.For<ITrackerEntryService>();
        _torrentImportService = Substitute.For<ITorrentImportService>();
        _connectionManager = Substitute.For<IConnectionManager>();
        _eventLogService = Substitute.For<ITorrentEventLogService>();
        _configService = Substitute.For<IConfigService>();
        _signalRBroadcaster = Substitute.For<IBroadcastSignalRMessage>();
        _categoryService = Substitute.For<ICategoryService>();
        _validator = new TorrentResourceValidator();
        _trackerAnnounceService = Substitute.For<ITrackerAnnounceService>();

        _controller = new TorrentController(
            _torrentService,
            _torrentFileService,
            _trackerEntryService,
            _torrentImportService,
            _connectionManager,
            _eventLogService,
            _configService,
            _signalRBroadcaster,
            _validator,
            trackerAnnounceService: _trackerAnnounceService,
            categoryService: _categoryService);
    }

    [TearDown]
    public void TearDown()
    {
        _controller?.Dispose();
    }

    [Test]
    public void AddTracker_returns_BadRequest_when_torrent_is_private()
    {
        const int torrentId = 10;
        var torrent = new Torrent
        {
            Id = torrentId,
            IsPrivate = true,
            Name = "Private Torrent",
        };

        _torrentService.Get(torrentId).Returns(torrent);

        var resource = new AddTorrentTrackerResource
        {
            Url = "udp://tracker.openbittorrent.com:6969/announce",
            Tier = 1,
        };

        var result = _controller.AddTracker(torrentId, resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        _trackerEntryService.DidNotReceive().Add(Arg.Any<TrackerEntry>());
    }

    [Test]
    public void AddTracker_succeeds_when_torrent_is_not_private()
    {
        const int torrentId = 11;
        var torrent = new Torrent
        {
            Id = torrentId,
            IsPrivate = false,
            Name = "Public Torrent",
        };

        _torrentService.Get(torrentId).Returns(torrent);
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry>());
        _trackerEntryService.Add(Arg.Any<TrackerEntry>()).Returns(callInfo =>
        {
            var entry = callInfo.Arg<TrackerEntry>();
            entry.Id = 99;
            return entry;
        });

        var resource = new AddTorrentTrackerResource
        {
            Url = "udp://tracker.openbittorrent.com:6969/announce",
            Tier = 1,
        };

        var result = _controller.AddTracker(torrentId, resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _trackerEntryService.Received(1).Add(Arg.Is<TrackerEntry>(t => t.TorrentId == torrentId && t.Url == resource.Url));
    }

    [Test]
    public void UpdateTracker_returns_BadRequest_when_resource_is_null()
    {
        var result = _controller.UpdateTracker(1, 1, null);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public void UpdateTracker_returns_NotFound_when_torrent_does_not_exist()
    {
        _torrentService.Get(999).Returns((Torrent)null);

        var result = _controller.UpdateTracker(999, 1, new UpdateTorrentTrackerResource { Tier = 2 });

        Assert.That(result.Result, Is.InstanceOf<NotFoundResult>());
    }

    [Test]
    public void UpdateTracker_returns_NotFound_when_tracker_does_not_exist()
    {
        const int torrentId = 10;
        _torrentService.Get(torrentId).Returns(new Torrent { Id = torrentId });
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry>());

        var result = _controller.UpdateTracker(torrentId, 999, new UpdateTorrentTrackerResource { Tier = 2 });

        Assert.That(result.Result, Is.InstanceOf<NotFoundResult>());
    }

    [Test]
    public void UpdateTracker_updates_tier_and_enabled_and_updates_torrent_tracker_url()
    {
        const int torrentId = 10;
        var torrent = new Torrent
        {
            Id = torrentId,
            TrackerUrl = "http://tracker1.com/announce",
        };

        var tracker1 = new TrackerEntry
        {
            Id = 1,
            TorrentId = torrentId,
            Url = "http://tracker1.com/announce",
            Tier = 0,
            Enabled = true,
        };
        var tracker2 = new TrackerEntry
        {
            Id = 2,
            TorrentId = torrentId,
            Url = "http://tracker2.com/announce",
            Tier = 1,
            Enabled = true,
        };

        _torrentService.Get(torrentId).Returns(torrent);
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry> { tracker1, tracker2 });

        var updateResource = new UpdateTorrentTrackerResource
        {
            Tier = 5,
            Enabled = false,
        };

        var result = _controller.UpdateTracker(torrentId, 1, updateResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _trackerEntryService.Received(1).Update(Arg.Is<TrackerEntry>(t => t.Id == 1 && t.Tier == 5 && !t.Enabled));

        // Since tracker1 is now disabled, tracker2 (enabled, tier 1) becomes the primary tracker.
        Assert.That(torrent.TrackerUrl, Is.EqualTo("http://tracker2.com/announce"));
        _torrentService.Received(1).Update(torrent);
    }

    [Test]
    public void Create_with_existing_torrent_merges_trackers_and_returns_Ok()
    {
        const string infoHash = "0123456789abcdef0123456789abcdef01234567";
        var existing = new Torrent
        {
            Id = 50,
            Name = "Existing",
            InfoHash = infoHash,
            IsPrivate = false,
        };

        _torrentService.GetByInfoHash(infoHash).Returns(existing);
        _trackerEntryService.GetByTorrentId(50).Returns(new List<TrackerEntry>
        {
            new() { Id = 1, TorrentId = 50, Url = "http://existing-tracker.com/announce", Tier = 0 }
        });

        var resource = new TorrentResource
        {
            Name = "Existing",
            InfoHash = infoHash,
            Trackers = new List<string> { "http://existing-tracker.com/announce", "http://new-tracker.com/announce" }
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _torrentService.DidNotReceive().Add(Arg.Any<Torrent>());
        _trackerEntryService.Received(1).Add(Arg.Is<TrackerEntry>(t => t.TorrentId == 50 && t.Url == "http://new-tracker.com/announce"));
    }

    [Test]
    public void Create_with_existing_private_torrent_rejects_new_trackers()
    {
        const string infoHash = "abcdef0123456789abcdef0123456789abcdef01";
        var existing = new Torrent
        {
            Id = 51,
            Name = "Private Existing",
            InfoHash = infoHash,
            IsPrivate = true,
        };

        _torrentService.GetByInfoHash(infoHash).Returns(existing);
        _trackerEntryService.GetByTorrentId(51).Returns(new List<TrackerEntry>
        {
            new() { Id = 1, TorrentId = 51, Url = "http://private-tracker.com/announce", Tier = 0 }
        });

        var resource = new TorrentResource
        {
            Name = "Private Existing",
            InfoHash = infoHash,
            Trackers = new List<string> { "http://evil.example/announce" }
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        _trackerEntryService.DidNotReceive().Add(Arg.Any<TrackerEntry>());
    }

    [Test]
    public void Create_with_existing_private_torrent_allows_duplicate_infohash_without_new_trackers()
    {
        const string infoHash = "fedcba0987654321fedcba0987654321fedcba09";
        var existing = new Torrent
        {
            Id = 52,
            Name = "Private Existing",
            InfoHash = infoHash,
            IsPrivate = true,
        };

        _torrentService.GetByInfoHash(infoHash).Returns(existing);
        _trackerEntryService.GetByTorrentId(52).Returns(new List<TrackerEntry>
        {
            new() { Id = 1, TorrentId = 52, Url = "http://private-tracker.com/announce", Tier = 0 }
        });

        var resource = new TorrentResource
        {
            Name = "Private Existing",
            InfoHash = infoHash,
            Trackers = new List<string> { "http://private-tracker.com/announce" }
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _trackerEntryService.DidNotReceive().Add(Arg.Any<TrackerEntry>());
    }

    [TestCase("ftp://tracker.example.com/announce")]
    [TestCase("invalid-scheme")]
    [TestCase("javascript:alert(1)")]
    [TestCase("file:///etc/passwd")]
    public void AddTracker_returns_BadRequest_when_url_scheme_is_invalid(string url)
    {
        var resource = new AddTorrentTrackerResource
        {
            Url = url,
            Tier = 1,
        };

        var result = _controller.AddTracker(1, resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result;
        Assert.That(badRequest.Value, Is.EqualTo("Invalid tracker URL. Must be an HTTP, HTTPS, or UDP URL."));
        _trackerEntryService.DidNotReceive().Add(Arg.Any<TrackerEntry>());
    }

    [TestCase("http://tracker.example.com/announce")]
    [TestCase("https://tracker.example.com/announce")]
    [TestCase("udp://tracker.example.com:6969/announce")]
    public void AddTracker_accepts_valid_url_schemes(string url)
    {
        const int torrentId = 15;
        var torrent = new Torrent
        {
            Id = torrentId,
            IsPrivate = false,
            Name = "Public Torrent",
        };

        _torrentService.Get(torrentId).Returns(torrent);
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry>());
        _trackerEntryService.Add(Arg.Any<TrackerEntry>()).Returns(callInfo => callInfo.Arg<TrackerEntry>());

        var resource = new AddTorrentTrackerResource
        {
            Url = url,
            Tier = 1,
        };

        var result = _controller.AddTracker(torrentId, resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _trackerEntryService.Received(1).Add(Arg.Is<TrackerEntry>(t => t.TorrentId == torrentId && t.Url == url));
    }

    [Test]
    public void BulkAction_populates_SucceededIds_and_FailedIds()
    {
        var torrent1 = new Torrent { Id = 1, Name = "Torrent 1" };
        _torrentService.Get(1).Returns(torrent1);
        _torrentService.Get(2).Returns((Torrent)null);

        var resource = new BulkTorrentActionResource
        {
            Action = "start",
            TorrentIds = new List<int> { 1, 2 },
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var bulkResult = (BulkActionResult)okResult.Value;

        Assert.That(bulkResult.SuccessCount, Is.EqualTo(1));
        Assert.That(bulkResult.FailedCount, Is.EqualTo(1));
        Assert.That(bulkResult.SucceededIds, Does.Contain(1));
        Assert.That(bulkResult.FailedIds, Does.ContainKey(2));
    }

    [Test]
    public void Delete_returns_NotFound_when_torrent_does_not_exist()
    {
        _torrentService.Get(999).Returns((Torrent)null);

        var result = _controller.Delete(999);

        Assert.That(result, Is.InstanceOf<NotFoundResult>());
        _torrentService.DidNotReceive().Delete(Arg.Any<int>(), Arg.Any<bool>());
    }

    [Test]
    public void Delete_calls_Delete_on_TorrentService_when_torrent_exists()
    {
        const int torrentId = 5;
        _torrentService.Get(torrentId).Returns(new Torrent { Id = torrentId, InfoHash = "abc" });

        var result = _controller.Delete(torrentId, deleteFiles: true);

        Assert.That(result, Is.InstanceOf<OkResult>());
        _torrentService.Received(1).Delete(torrentId, true);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("not-a-valid-position")]
    public void MoveQueue_returns_BadRequest_when_position_is_invalid(string position)
    {
        const int torrentId = 7;
        _torrentService.Get(torrentId).Returns(new Torrent { Id = torrentId, Name = "Queued Torrent" });

        var resource = position == null ? null : new QueuePositionResource { Position = position };
        var result = _controller.MoveQueue(torrentId, resource);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result;
        Assert.That(badRequest.Value, Is.EqualTo("Invalid queue position. Allowed values: top, up, down, bottom."));
        _torrentService.DidNotReceive().MoveQueue(Arg.Any<int>(), Arg.Any<string>());
        _eventLogService.DidNotReceive().Info(torrentId, "Queue", Arg.Any<string>());
    }

    [TestCase("top")]
    [TestCase("TOP")]
    [TestCase("up")]
    [TestCase("down")]
    [TestCase("bottom")]
    public void MoveQueue_returns_Ok_for_valid_position(string position)
    {
        const int torrentId = 8;
        _torrentService.Get(torrentId).Returns(new Torrent { Id = torrentId, Name = "Queued Torrent" });

        var result = _controller.MoveQueue(torrentId, new QueuePositionResource { Position = position });

        Assert.That(result, Is.InstanceOf<OkResult>());
        _torrentService.Received(1).MoveQueue(torrentId, position);
        _eventLogService.Received(1).Info(torrentId, "Queue", $"Queue position moved: {position}");
    }

    [Test]
    public void MoveQueue_returns_NotFound_when_torrent_does_not_exist()
    {
        _torrentService.Get(999).Returns((Torrent)null);

        var result = _controller.MoveQueue(999, new QueuePositionResource { Position = "top" });

        Assert.That(result, Is.InstanceOf<NotFoundResult>());
        _torrentService.DidNotReceive().MoveQueue(Arg.Any<int>(), Arg.Any<string>());
    }

    [Test]
    public void BulkAction_delete_calls_DeleteMany_on_TorrentService_and_returns_success()
    {
        _torrentService.GetByIds(Arg.Any<IReadOnlyCollection<int>>()).Returns(new List<Torrent>
        {
            new Torrent { Id = 1 },
            new Torrent { Id = 2 }
        });

        var resource = new BulkTorrentActionResource
        {
            Action = "delete",
            TorrentIds = new List<int> { 1, 2 },
            DeleteFiles = true,
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var bulkResult = (BulkActionResult)okResult.Value;

        Assert.That(bulkResult.SuccessCount, Is.EqualTo(2));
        Assert.That(bulkResult.FailedCount, Is.EqualTo(0));
        Assert.That(bulkResult.SucceededIds, Does.Contain(1));
        Assert.That(bulkResult.SucceededIds, Does.Contain(2));
        _torrentService.Received(1).DeleteMany(Arg.Is<List<int>>(l => l.Contains(1) && l.Contains(2)), true);
    }

    [Test]
    public void BulkAction_delete_marks_missing_torrent_ids_as_failed()
    {
        _torrentService.GetByIds(Arg.Any<IReadOnlyCollection<int>>()).Returns(new List<Torrent>
        {
            new Torrent { Id = 1 }
        });

        var resource = new BulkTorrentActionResource
        {
            Action = "delete",
            TorrentIds = new List<int> { 1, 2 },
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var bulkResult = (BulkActionResult)((OkObjectResult)result.Result).Value;

        Assert.That(bulkResult.SuccessCount, Is.EqualTo(1));
        Assert.That(bulkResult.FailedCount, Is.EqualTo(1));
        Assert.That(bulkResult.SucceededIds, Does.Contain(1));
        Assert.That(bulkResult.FailedIds, Does.ContainKey(2));
        _torrentService.Received(1).DeleteMany(Arg.Is<List<int>>(l => l.Count == 1 && l.Contains(1)), false);
        _torrentService.DidNotReceive().Get(Arg.Any<int>());
        _eventLogService.DidNotReceive().Info(Arg.Any<int>(), "Bulk", Arg.Any<string>());
    }

    [Test]
    public void BulkAction_delete_looks_up_ids_in_one_call_before_DeleteMany()
    {
        _torrentService.GetByIds(Arg.Any<IReadOnlyCollection<int>>()).Returns(new List<Torrent>
        {
            new Torrent { Id = 1 }
        });

        var resource = new BulkTorrentActionResource
        {
            Action = "delete",
            TorrentIds = new List<int> { 1 },
        };

        _controller.BulkAction(resource);

        Received.InOrder(() =>
        {
            _torrentService.GetByIds(Arg.Any<IReadOnlyCollection<int>>());
            _torrentService.DeleteMany(Arg.Is<List<int>>(l => l.Contains(1)), false);
        });
        _eventLogService.DidNotReceive().Info(Arg.Any<int>(), "Bulk", Arg.Any<string>());
    }

    [Test]
    public void BulkAction_delete_handles_exception_and_populates_failed_ids()
    {
        _torrentService.GetByIds(Arg.Any<IReadOnlyCollection<int>>()).Returns(new List<Torrent>
        {
            new Torrent { Id = 1 },
            new Torrent { Id = 2 }
        });
        _torrentService.When(x => x.DeleteMany(Arg.Any<List<int>>(), Arg.Any<bool>()))
            .Do(x => throw new InvalidOperationException("DB error"));

        var resource = new BulkTorrentActionResource
        {
            Action = "delete",
            TorrentIds = new List<int> { 1, 2 },
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var bulkResult = (BulkActionResult)okResult.Value;

        Assert.That(bulkResult.SuccessCount, Is.EqualTo(0));
        Assert.That(bulkResult.FailedCount, Is.EqualTo(2));
        Assert.That(bulkResult.FailedIds, Does.ContainKey(1));
        Assert.That(bulkResult.FailedIds, Does.ContainKey(2));
        Assert.That(bulkResult.Errors, Does.Contain("DB error"));
    }

    [Test]
    public void DeleteBulk_endpoint_executes_bulk_deletion()
    {
        _torrentService.GetByIds(Arg.Any<IReadOnlyCollection<int>>()).Returns(new List<Torrent>
        {
            new Torrent { Id = 5, Name = "Five" },
            new Torrent { Id = 6, Name = "Six" }
        });

        var resource = new BulkTorrentActionResource
        {
            TorrentIds = new List<int> { 5, 6 },
            DeleteFiles = false,
        };

        var result = _controller.DeleteBulk(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var bulkResult = (BulkActionResult)okResult.Value;

        Assert.That(bulkResult.SuccessCount, Is.EqualTo(2));
        _torrentService.Received(1).DeleteMany(Arg.Is<List<int>>(l => l.Contains(5) && l.Contains(6)), false);
    }

    [Test]
    public void BulkAction_setCategory_returns_BadRequest_when_categoryId_is_invalid()
    {
        _categoryService.Get(999).Returns((Category)null);

        var resource = new BulkTorrentActionResource
        {
            Action = "setCategory",
            CategoryId = 999,
            TorrentIds = new List<int> { 1, 2 },
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result;
        Assert.That(badRequest.Value, Is.EqualTo("Category with ID 999 not found."));
    }

    [Test]
    public void BulkAction_setCategory_propagates_category_bandwidth_limits_when_torrent_has_no_limits()
    {
        var category = new Category
        {
            Id = 5,
            Name = "LimitedCategory",
            DefaultDownloadLimit = 5000,
            DefaultUploadLimit = 2000,
        };
        var torrent = new Torrent
        {
            Id = 1,
            Name = "Torrent 1",
            DownloadLimit = 0,
            UploadLimit = -1,
        };

        _categoryService.Get(5).Returns(category);
        _torrentService.Get(1).Returns(torrent);

        var resource = new BulkTorrentActionResource
        {
            Action = "setCategory",
            CategoryId = 5,
            TorrentIds = new List<int> { 1 },
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(torrent.Category, Is.EqualTo("LimitedCategory"));
        Assert.That(torrent.DownloadLimit, Is.EqualTo(5000));
        Assert.That(torrent.UploadLimit, Is.EqualTo(2000));
        _torrentService.Received(1).Update(torrent);
    }

    [Test]
    public void BulkAction_setCategory_preserves_custom_limits_when_torrent_already_has_limits()
    {
        var category = new Category
        {
            Id = 5,
            Name = "LimitedCategory",
            DefaultDownloadLimit = 5000,
            DefaultUploadLimit = 2000,
        };
        var torrent = new Torrent
        {
            Id = 1,
            Name = "Torrent 1",
            DownloadLimit = 8000,
            UploadLimit = 4000,
        };

        _categoryService.Get(5).Returns(category);
        _torrentService.Get(1).Returns(torrent);

        var resource = new BulkTorrentActionResource
        {
            Action = "setCategory",
            CategoryId = 5,
            TorrentIds = new List<int> { 1 },
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(torrent.Category, Is.EqualTo("LimitedCategory"));
        Assert.That(torrent.DownloadLimit, Is.EqualTo(8000));
        Assert.That(torrent.UploadLimit, Is.EqualTo(4000));
        _torrentService.Received(1).Update(torrent);
    }

    [Test]
    public void BulkAction_setCategory_with_string_category_updates_category_and_propagates_limits()
    {
        var category = new Category
        {
            Id = 5,
            Name = "Movies",
            DefaultDownloadLimit = 5000,
            DefaultUploadLimit = 2000,
        };
        var torrent = new Torrent
        {
            Id = 1,
            Name = "Torrent 1",
            DownloadLimit = 0,
            UploadLimit = -1,
        };

        _categoryService.GetByName("Movies").Returns(category);
        _torrentService.Get(1).Returns(torrent);

        var resource = new BulkTorrentActionResource
        {
            Action = "setCategory",
            Category = "Movies",
            TorrentIds = new List<int> { 1 },
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(torrent.Category, Is.EqualTo("Movies"));
        Assert.That(torrent.DownloadLimit, Is.EqualTo(5000));
        Assert.That(torrent.UploadLimit, Is.EqualTo(2000));
        _torrentService.Received(1).Update(torrent);
    }

    [Test]
    public void BulkAction_setCategory_with_string_category_and_no_matching_category_still_sets_category()
    {
        var torrent = new Torrent
        {
            Id = 1,
            Name = "Torrent 1",
        };

        _categoryService.GetByName("CustomCategory").Returns((Category)null);
        _torrentService.Get(1).Returns(torrent);

        var resource = new BulkTorrentActionResource
        {
            Action = "setCategory",
            Category = "CustomCategory",
            TorrentIds = new List<int> { 1 },
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(torrent.Category, Is.EqualTo("CustomCategory"));
        _torrentService.Received(1).Update(torrent);
    }

    [Test]
    public void BulkAction_addtags_adds_tags_to_selected_torrents()
    {
        var torrent1 = new Torrent { Id = 1, Name = "Torrent 1", TagIds = new List<int> { 1 } };
        var torrent2 = new Torrent { Id = 2, Name = "Torrent 2", TagIds = new List<int> { 2 } };

        _torrentService.Get(1).Returns(torrent1);
        _torrentService.Get(2).Returns(torrent2);

        var resource = new BulkTorrentActionResource
        {
            Action = "addtags",
            TagIds = new List<int> { 2, 3 },
            TorrentIds = new List<int> { 1, 2 },
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var bulkResult = (BulkActionResult)((OkObjectResult)result.Result).Value;
        Assert.That(bulkResult.SuccessCount, Is.EqualTo(2));
        Assert.That(bulkResult.FailedCount, Is.EqualTo(0));

        Assert.That(torrent1.TagIds, Is.EquivalentTo(new[] { 1, 2, 3 }));
        Assert.That(torrent2.TagIds, Is.EquivalentTo(new[] { 2, 3 }));
        _torrentService.Received(1).Update(torrent1);
        _torrentService.Received(1).Update(torrent2);
    }

    [Test]
    public void BulkAction_removetags_removes_tags_from_selected_torrents()
    {
        var torrent1 = new Torrent { Id = 1, Name = "Torrent 1", TagIds = new List<int> { 1, 2, 3 } };
        var torrent2 = new Torrent { Id = 2, Name = "Torrent 2", TagIds = new List<int> { 2, 4 } };

        _torrentService.Get(1).Returns(torrent1);
        _torrentService.Get(2).Returns(torrent2);

        var resource = new BulkTorrentActionResource
        {
            Action = "removetags",
            TagIds = new List<int> { 2, 3 },
            TorrentIds = new List<int> { 1, 2 },
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var bulkResult = (BulkActionResult)((OkObjectResult)result.Result).Value;
        Assert.That(bulkResult.SuccessCount, Is.EqualTo(2));
        Assert.That(bulkResult.FailedCount, Is.EqualTo(0));

        Assert.That(torrent1.TagIds, Is.EquivalentTo(new[] { 1 }));
        Assert.That(torrent2.TagIds, Is.EquivalentTo(new[] { 4 }));
        _torrentService.Received(1).Update(torrent1);
        _torrentService.Received(1).Update(torrent2);
    }

    [Test]
    public void Create_with_category_and_no_save_path_resolves_category_save_path()
    {
        _configService.TorrentSaveDirectory.Returns("/downloads/default");
        _categoryService.GetSavePathForCategory("Movies", "/downloads/default").Returns("/downloads/movies");
        _torrentService.GetByInfoHash(Arg.Any<string>()).Returns((Torrent)null);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(callInfo => callInfo.Arg<Torrent>());

        var resource = new TorrentResource
        {
            Name = "Movie Torrent",
            InfoHash = "1234567890abcdef1234567890abcdef12345678",
            Category = "Movies",
            SavePath = null,
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<CreatedResult>());
        _torrentService.Received(1).Add(Arg.Is<Torrent>(t =>
            t.Category == "Movies" &&
            t.SavePath == "/downloads/movies" &&
            t.SourcePath == "/downloads/movies"));
    }

    [Test]
    public void Create_with_custom_save_path_overrides_category_save_path()
    {
        _configService.TorrentSaveDirectory.Returns("/downloads/default");
        _categoryService.GetSavePathForCategory("Movies", "/downloads/default").Returns("/downloads/movies");
        _torrentService.GetByInfoHash(Arg.Any<string>()).Returns((Torrent)null);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(callInfo => callInfo.Arg<Torrent>());

        var resource = new TorrentResource
        {
            Name = "Movie Torrent",
            InfoHash = "1234567890abcdef1234567890abcdef12345678",
            Category = "Movies",
            SavePath = "/custom/movies/dir",
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<CreatedResult>());
        _torrentService.Received(1).Add(Arg.Is<Torrent>(t =>
            t.Category == "Movies" &&
            t.SavePath == "/custom/movies/dir"));
    }

    [Test]
    public void Create_magnet_with_category_and_no_save_path_resolves_category_save_path()
    {
        var imported = new Torrent { Id = 1, Name = "Imported Magnet" };
        _torrentImportService.ImportFromMagnet(Arg.Any<string>()).Returns(imported);
        _configService.TorrentSaveDirectory.Returns("/downloads/default");
        _categoryService.GetSavePathForCategory("TV", "/downloads/default").Returns("/downloads/tv");

        var resource = new TorrentResource
        {
            MagnetLink = "magnet:?xt=urn:btih:1234567890abcdef1234567890abcdef12345678&dn=Test",
            Category = "TV",
            SavePath = null,
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<CreatedResult>());
        Assert.That(imported.Category, Is.EqualTo("TV"));
        Assert.That(imported.SavePath, Is.EqualTo("/downloads/tv"));
        Assert.That(imported.SourcePath, Is.EqualTo("/downloads/tv"));
        _torrentService.Received(1).Update(imported);
    }

    [Test]
    public void Handle_rapid_consecutive_torrent_updates_coalesce_into_throttled_broadcasts()
    {
        _signalRBroadcaster.IsConnected.Returns(true);
        _trackerEntryService.GetByTorrentId(1).Returns(new List<TrackerEntry>());

        for (var i = 0; i < 10; i++)
        {
            var torrent = new Torrent
            {
                Id = 1,
                Name = "Rapid Torrent",
                Downloaded = i * 1024,
                Progress = i * 10.0,
            };

            _controller.Handle(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
        }

        // Only 1 broadcast immediately (leading edge); subsequent 9 are throttled
        Assert.That(_controller.PendingUpdatesCount, Is.EqualTo(1));
        _signalRBroadcaster.Received(1).BroadcastMessage(Arg.Any<SignalRMessage>());

        _controller.Flush();

        Assert.That(_controller.PendingUpdatesCount, Is.EqualTo(0));
        _signalRBroadcaster.Received(2).BroadcastMessage(Arg.Any<SignalRMessage>());
        _signalRBroadcaster.Received(1).BroadcastMessage(Arg.Is<SignalRMessage>(m =>
            m.Action == ModelAction.Updated &&
            ((TorrentResource)m.Body).Progress == 90.0));
    }

    [Test]
    public void Handle_distinct_torrent_ids_are_all_broadcasted()
    {
        _signalRBroadcaster.IsConnected.Returns(true);
        _trackerEntryService.GetByTorrentId(Arg.Any<int>()).Returns(new List<TrackerEntry>());

        var t1 = new Torrent { Id = 1, Name = "Torrent 1" };
        var t2 = new Torrent { Id = 2, Name = "Torrent 2" };
        var t3 = new Torrent { Id = 3, Name = "Torrent 3" };

        _controller.Handle(new ModelEvent<Torrent>(t1, ModelAction.Updated));
        _controller.Handle(new ModelEvent<Torrent>(t2, ModelAction.Updated));
        _controller.Handle(new ModelEvent<Torrent>(t3, ModelAction.Updated));

        _signalRBroadcaster.Received(1).BroadcastMessage(Arg.Is<SignalRMessage>(m => ((TorrentResource)m.Body).Id == 1));
        _signalRBroadcaster.Received(1).BroadcastMessage(Arg.Is<SignalRMessage>(m => ((TorrentResource)m.Body).Id == 2));
        _signalRBroadcaster.Received(1).BroadcastMessage(Arg.Is<SignalRMessage>(m => ((TorrentResource)m.Body).Id == 3));
        _signalRBroadcaster.Received(3).BroadcastMessage(Arg.Any<SignalRMessage>());
    }

    [Test]
    public void Handle_create_and_delete_events_are_processed_cleanly()
    {
        _signalRBroadcaster.IsConnected.Returns(true);
        _trackerEntryService.GetByTorrentId(Arg.Any<int>()).Returns(new List<TrackerEntry>());

        var torrent = new Torrent { Id = 42, Name = "Lifecycle Torrent" };

        _controller.Handle(new ModelEvent<Torrent>(torrent, ModelAction.Created));
        _signalRBroadcaster.Received(1).BroadcastMessage(Arg.Is<SignalRMessage>(m =>
            m.Action == ModelAction.Created &&
            ((TorrentResource)m.Body).Id == 42));

        // First update after create broadcasts immediately (Created does not start coalesce window)
        _controller.Handle(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
        Assert.That(_controller.PendingUpdatesCount, Is.EqualTo(0));
        _signalRBroadcaster.Received(1).BroadcastMessage(Arg.Is<SignalRMessage>(m =>
            m.Action == ModelAction.Updated &&
            ((TorrentResource)m.Body).Id == 42));

        // Rapid second update within coalesce window is queued
        var secondUpdate = new Torrent { Id = 42, Name = "Lifecycle Torrent", Downloaded = 1024 };
        _controller.Handle(new ModelEvent<Torrent>(secondUpdate, ModelAction.Updated));
        Assert.That(_controller.PendingUpdatesCount, Is.EqualTo(1));

        _controller.Handle(new ModelEvent<Torrent>(torrent, ModelAction.Deleted));
        _signalRBroadcaster.Received(1).BroadcastMessage(Arg.Is<SignalRMessage>(m =>
            m.Action == ModelAction.Deleted &&
            ((TorrentResource)m.Body).Id == 42));
        Assert.That(_controller.PendingUpdatesCount, Is.EqualTo(0));

        _controller.Flush();
        _signalRBroadcaster.Received(1).BroadcastMessage(Arg.Is<SignalRMessage>(m =>
            m.Action == ModelAction.Updated &&
            ((TorrentResource)m.Body).Id == 42));
    }

    [Test]
    public void GetResourceById_caches_metadata_and_trackers_without_hammering_external_tables()
    {
        var mediaService = Substitute.For<IMediaEnrichmentService>();
        mediaService.GetMetadata(100).Returns(new TorrentMediaMetadata { TorrentId = 100, Title = "Cached Movie" });

        using var controller = new TorrentController(
            _torrentService,
            _torrentFileService,
            _trackerEntryService,
            _torrentImportService,
            _connectionManager,
            _eventLogService,
            _configService,
            _signalRBroadcaster,
            _validator,
            mediaEnrichmentService: mediaService,
            coalesceWindow: TimeSpan.Zero);

        _signalRBroadcaster.IsConnected.Returns(true);
        _trackerEntryService.GetByTorrentId(100).Returns(new List<TrackerEntry>());

        var torrent = new Torrent { Id = 100, Name = "Movie Torrent" };

        controller.Handle(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
        controller.Handle(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
        controller.Handle(new ModelEvent<Torrent>(torrent, ModelAction.Updated));

        mediaService.Received(1).GetMetadata(100);
        _trackerEntryService.Received(1).GetByTorrentId(100);
    }

    [Test]
    public void InvalidateBroadcastCache_on_http_controller_clears_cache_used_by_singleton_event_handler()
    {
        var sharedCache = new TorrentBroadcastEnrichmentCache();
        var staleTrackers = new List<TrackerEntry>
        {
            new() { TorrentId = 5, Url = "http://stale/announce", Tier = 0, AnnounceInterval = 60 },
        };
        var freshTrackers = new List<TrackerEntry>
        {
            new() { TorrentId = 5, Url = "http://fresh/announce", Tier = 0, AnnounceInterval = 120 },
        };

        _trackerEntryService.GetByTorrentId(5).Returns(staleTrackers, freshTrackers);
        _signalRBroadcaster.IsConnected.Returns(true);

        using var eventHandlerInstance = CreateControllerWithBroadcastCache(sharedCache);
        using var httpRequestInstance = CreateControllerWithBroadcastCache(sharedCache);

        var torrent = new Torrent { Id = 5, Name = "Shared broadcast cache torrent" };

        eventHandlerInstance.Handle(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
        _trackerEntryService.Received(1).GetByTorrentId(5);

        httpRequestInstance.InvalidateBroadcastCache(5);

        eventHandlerInstance.Handle(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
        _trackerEntryService.Received(2).GetByTorrentId(5);

        _signalRBroadcaster.Received(1).BroadcastMessage(Arg.Is<SignalRMessage>(m =>
            ((TorrentResource)m.Body).TrackerUrl == "http://fresh/announce"));
    }

    private TorrentController CreateControllerWithBroadcastCache(ITorrentBroadcastEnrichmentCache cache)
    {
        return new TorrentController(
            _torrentService,
            _torrentFileService,
            _trackerEntryService,
            _torrentImportService,
            _connectionManager,
            _eventLogService,
            _configService,
            _signalRBroadcaster,
            _validator,
            trackerAnnounceService: _trackerAnnounceService,
            categoryService: _categoryService,
            coalesceWindow: TimeSpan.Zero,
            broadcastEnrichmentCache: cache);
    }

    [Test]
    public void GetPieceMap_returns_compressed_RLE_bitmask_and_rarity()
    {
        const int torrentId = 42;
        const string infoHash = "1234567890abcdef1234567890abcdef12345678";
        var torrent = new Torrent
        {
            Id = torrentId,
            InfoHash = infoHash,
            PieceCount = 6,
            PieceLength = 16384
        };

        _torrentService.Get(torrentId).Returns(torrent);

        var pieceStorage = Substitute.For<IPieceStorage>();
        var piecePicker = Substitute.For<NzbDrone.Core.Torrents.IPiecePicker>();

        pieceStorage.GetVerifiedPieces(infoHash).Returns(new[] { true, true, false, false, false, false });
        pieceStorage.GetCorruptedPieces(infoHash).Returns(new HashSet<int> { 3 });
        piecePicker.GetActivePieces(infoHash).Returns(new HashSet<int> { 2 });

        var peerSeed = Substitute.For<PeerConnection>((System.Net.Sockets.TcpClient)null, (NzbDrone.Core.Peers.Encryption.IDhKeyPool)null);
        peerSeed.IsSeed.Returns(true);

        var peerLeech = Substitute.For<PeerConnection>((System.Net.Sockets.TcpClient)null, (NzbDrone.Core.Peers.Encryption.IDhKeyPool)null);
        peerLeech.IsSeed.Returns(false);
        peerLeech.PeerPieces.Returns(new[] { true, true, false, false, false, false });

        _connectionManager.GetConnections(infoHash).Returns(new List<PeerConnection> { peerSeed, peerLeech });

        using var controller = new TorrentController(
            _torrentService,
            _torrentFileService,
            _trackerEntryService,
            _torrentImportService,
            _connectionManager,
            _eventLogService,
            _configService,
            _signalRBroadcaster,
            _validator,
            categoryService: _categoryService,
            pieceStorage: pieceStorage,
            piecePicker: piecePicker);

        var result = controller.GetPieceMap(torrentId.ToString());

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var pieceMap = okResult.Value as PieceMapResource;

        Assert.That(pieceMap, Is.Not.Null);
        Assert.That(pieceMap.TorrentId, Is.EqualTo(torrentId));
        Assert.That(pieceMap.InfoHash, Is.EqualTo(infoHash));
        Assert.That(pieceMap.TotalPieces, Is.EqualTo(6));
        Assert.That(pieceMap.PieceLength, Is.EqualTo(16384));

        // Spans: 2x verified (2), 1x in-flight (1), 1x corrupted (3), 2x missing (0)
        Assert.That(pieceMap.Spans.Count, Is.EqualTo(4));
        Assert.That(pieceMap.Spans[0].Count, Is.EqualTo(2));
        Assert.That(pieceMap.Spans[0].State, Is.EqualTo(2));
        Assert.That(pieceMap.Spans[1].Count, Is.EqualTo(1));
        Assert.That(pieceMap.Spans[1].State, Is.EqualTo(1));
        Assert.That(pieceMap.Spans[2].Count, Is.EqualTo(1));
        Assert.That(pieceMap.Spans[2].State, Is.EqualTo(3));
        Assert.That(pieceMap.Spans[3].Count, Is.EqualTo(2));
        Assert.That(pieceMap.Spans[3].State, Is.EqualTo(0));

        // RleSpans [[count, state], ...]
        Assert.That(pieceMap.RleSpans.Count, Is.EqualTo(4));
        Assert.That(pieceMap.RleSpans[0], Is.EqualTo(new[] { 2, 2 }));
        Assert.That(pieceMap.RleSpans[1], Is.EqualTo(new[] { 1, 1 }));
        Assert.That(pieceMap.RleSpans[2], Is.EqualTo(new[] { 1, 3 }));
        Assert.That(pieceMap.RleSpans[3], Is.EqualTo(new[] { 2, 0 }));

        // Rarity: [2, 2, 1, 1, 1, 1]
        Assert.That(pieceMap.Rarity, Is.EqualTo(new[] { 2, 2, 1, 1, 1, 1 }));
        // RaritySpans: [[2, 2], [4, 1]]
        Assert.That(pieceMap.RaritySpans.Count, Is.EqualTo(2));
        Assert.That(pieceMap.RaritySpans[0], Is.EqualTo(new[] { 2, 2 }));
        Assert.That(pieceMap.RaritySpans[1], Is.EqualTo(new[] { 4, 1 }));
    }

    [Test]
    public void GetPieceMap_returns_empty_map_when_piece_metadata_is_missing()
    {
        const int torrentId = 99;
        const string infoHash = "deadbeefdeadbeefdeadbeefdeadbeefdeadbeef";
        var torrent = new Torrent
        {
            Id = torrentId,
            InfoHash = infoHash,
            PieceCount = 0,
            PieceLength = 0,
            TotalSize = 0,
            Progress = 0.5
        };

        _torrentService.Get(torrentId).Returns(torrent);
        _connectionManager.GetConnections(infoHash).Returns(new List<PeerConnection>());

        var result = _controller.GetPieceMap(torrentId.ToString());

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var pieceMap = ((OkObjectResult)result.Result).Value as PieceMapResource;

        Assert.That(pieceMap, Is.Not.Null);
        Assert.That(pieceMap.TotalPieces, Is.EqualTo(0));
        Assert.That(pieceMap.PieceLength, Is.EqualTo(0));
        Assert.That(pieceMap.Spans, Is.Empty);
        Assert.That(pieceMap.RleSpans, Is.Empty);
        Assert.That(pieceMap.Rarity, Is.Empty);
        Assert.That(pieceMap.RaritySpans, Is.Empty);
    }

    [Test]
    public void GetPieceMap_returns_NotFound_when_torrent_does_not_exist()
    {
        _torrentService.Get(999).Returns((Torrent)null);

        var result = _controller.GetPieceMap("999");
        Assert.That(result.Result, Is.InstanceOf<NotFoundResult>());
        _torrentService.DidNotReceive().GetAll();
    }

    [Test]
    public void GetPieceMap_looks_up_infohash_via_GetByInfoHash_without_scanning_all_torrents()
    {
        const string infoHash = "abcdef1234567890abcdef1234567890abcdef12";
        var torrent = new Torrent
        {
            Id = 7,
            InfoHash = infoHash,
            PieceCount = 2,
            PieceLength = 16384
        };

        _torrentService.GetByInfoHash(infoHash).Returns(torrent);
        _connectionManager.GetConnections(infoHash).Returns(new List<PeerConnection>());

        var result = _controller.GetPieceMap(infoHash);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _torrentService.Received(1).GetByInfoHash(infoHash);
        _torrentService.DidNotReceive().GetAll();
    }

    [Test]
    public void Announce_returns_429_with_RetryAfter_header_when_all_trackers_are_rate_limited()
    {
        const int torrentId = 15;
        var torrent = new Torrent
        {
            Id = torrentId,
            Name = "RateLimited.Movie",
            InfoHash = "1234567890123456789012345678901234567890"
        };
        _torrentService.Get(torrentId).Returns(torrent);

        var httpContext = new DefaultHttpContext();
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = httpContext
        };

        var rateLimitedResults = new List<TrackerAnnounceResult>
        {
            new()
            {
                TrackerId = 1,
                Url = "http://tracker.example.com/announce",
                Success = false,
                FailureReason = "Rate limited: minimum announce interval of 60s not elapsed (retry in 45s)",
                RetryAfterSeconds = 45
            }
        };

        _trackerAnnounceService.AnnounceTorrent(torrent, force: true).Returns(rateLimitedResults);

        var result = _controller.Announce(torrentId);

        Assert.That(result, Is.InstanceOf<ObjectResult>());
        var objResult = (ObjectResult)result;
        Assert.That(objResult.StatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests));
        Assert.That(httpContext.Response.Headers.ContainsKey("Retry-After"), Is.True);
        Assert.That(httpContext.Response.Headers["Retry-After"].ToString(), Is.EqualTo("45"));
    }

    [Test]
    public void AnnounceTracker_returns_429_with_RetryAfter_header_when_rate_limited()
    {
        const int torrentId = 16;
        const int trackerId = 2;
        var torrent = new Torrent
        {
            Id = torrentId,
            Name = "SingleTracker.RateLimit",
            InfoHash = "abcdefabcdefabcdefabcdefabcdefabcdefabcd"
        };
        var tracker = new TrackerEntry
        {
            Id = trackerId,
            TorrentId = torrentId,
            Url = "http://tracker.example.com/announce",
            Enabled = true
        };

        _torrentService.Get(torrentId).Returns(torrent);
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry> { tracker });

        var httpContext = new DefaultHttpContext();
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = httpContext
        };

        var rateLimitedResult = new TrackerAnnounceResult
        {
            TrackerId = trackerId,
            Url = tracker.Url,
            Success = false,
            FailureReason = "Rate limited: minimum announce interval of 120s not elapsed (retry in 60s)",
            RetryAfterSeconds = 60
        };

        _trackerAnnounceService.AnnounceTracker(torrent, tracker, force: true).Returns(rateLimitedResult);

        var result = _controller.AnnounceTracker(torrentId, trackerId);

        Assert.That(result, Is.InstanceOf<ObjectResult>());
        var objResult = (ObjectResult)result;
        Assert.That(objResult.StatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests));
        Assert.That(httpContext.Response.Headers.ContainsKey("Retry-After"), Is.True);
        Assert.That(httpContext.Response.Headers["Retry-After"].ToString(), Is.EqualTo("60"));
    }

    [Test]
    public void Announce_returns_503_when_tracker_announce_service_unavailable()
    {
        using var controllerWithoutAnnounce = new TorrentController(
            _torrentService,
            _torrentFileService,
            _trackerEntryService,
            _torrentImportService,
            _connectionManager,
            _eventLogService,
            _configService,
            _signalRBroadcaster,
            _validator,
            trackerAnnounceService: null,
            categoryService: _categoryService);

        const int torrentId = 17;
        _torrentService.Get(torrentId).Returns(new Torrent { Id = torrentId, Name = "NoAnnounceService" });

        var result = controllerWithoutAnnounce.Announce(torrentId);

        Assert.That(result, Is.InstanceOf<ObjectResult>());
        var objResult = (ObjectResult)result;
        Assert.That(objResult.StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
        Assert.That(objResult.Value, Is.EqualTo("Tracker announce service is not available"));
    }

    [Test]
    public void Announce_returns_success_false_when_no_results_for_enabled_trackers()
    {
        const int torrentId = 18;
        var torrent = new Torrent
        {
            Id = torrentId,
            Name = "EmptyAnnounceResults",
            InfoHash = "abcdefabcdefabcdefabcdefabcdefabcdefabcd"
        };
        _torrentService.Get(torrentId).Returns(torrent);
        _trackerAnnounceService.AnnounceTorrent(torrent, force: true).Returns(new List<TrackerAnnounceResult>());
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry>
        {
            new()
            {
                Id = 1,
                TorrentId = torrentId,
                Url = "http://tracker.example.com/announce",
                Enabled = true
            }
        });

        var result = _controller.Announce(torrentId);

        Assert.That(result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result;
        var success = okResult.Value.GetType().GetProperty("success")?.GetValue(okResult.Value);
        Assert.That(success, Is.EqualTo(false));
    }

    [Test]
    public void AnnounceTracker_returns_503_when_tracker_announce_service_unavailable()
    {
        using var controllerWithoutAnnounce = new TorrentController(
            _torrentService,
            _torrentFileService,
            _trackerEntryService,
            _torrentImportService,
            _connectionManager,
            _eventLogService,
            _configService,
            _signalRBroadcaster,
            _validator,
            trackerAnnounceService: null,
            categoryService: _categoryService);

        const int torrentId = 19;
        const int trackerId = 3;
        _torrentService.Get(torrentId).Returns(new Torrent { Id = torrentId, Name = "NoAnnounceService" });
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry>
        {
            new() { Id = trackerId, TorrentId = torrentId, Url = "http://tracker.example.com/announce", Enabled = true }
        });

        var result = controllerWithoutAnnounce.AnnounceTracker(torrentId, trackerId);

        Assert.That(result, Is.InstanceOf<ObjectResult>());
        var objResult = (ObjectResult)result;
        Assert.That(objResult.StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
    }

    [Test]
    public void Recheck_queues_recheck_and_returns_Ok_with_status()
    {
        const int torrentId = 15;
        var torrent = new Torrent
        {
            Id = torrentId,
            Name = "Rechecking Torrent",
            Status = TorrentStatus.QueuedForChecking,
            Progress = 0.5
        };

        _torrentService.Recheck(torrentId).Returns(torrent);

        var result = _controller.Recheck(torrentId);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var resource = (TorrentResource)okResult.Value;
        Assert.That(resource.Id, Is.EqualTo(torrentId));
        Assert.That(resource.Status, Is.EqualTo("QueuedForChecking"));
        _torrentService.Received(1).Recheck(torrentId);
    }

    [Test]
    public void BulkAction_recheck_queues_recheck_for_selected_torrents()
    {
        var torrent1 = new Torrent { Id = 1, Name = "Torrent 1", Status = TorrentStatus.QueuedForChecking };
        var torrent2 = new Torrent { Id = 2, Name = "Torrent 2", Status = TorrentStatus.QueuedForChecking };

        _torrentService.Recheck(1).Returns(torrent1);
        _torrentService.Recheck(2).Returns(torrent2);

        var resource = new BulkTorrentActionResource
        {
            Action = "recheck",
            TorrentIds = new List<int> { 1, 2 }
        };

        var result = _controller.BulkAction(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var bulkResult = (BulkActionResult)((OkObjectResult)result.Result).Value;
        Assert.That(bulkResult.SuccessCount, Is.EqualTo(2));
        Assert.That(bulkResult.FailedCount, Is.EqualTo(0));
        _torrentService.Received(1).Recheck(1);
        _torrentService.Received(1).Recheck(2);
    }

    [Test]
    public void ExportTorrent_returns_200_with_bittorrent_content_type()
    {
        var torrent = new Torrent
        {
            Id = 42,
            Name = "MyTestTorrent",
            InfoHash = "1122334455667788990011223344556677889900",
            TotalSize = 12345,
            PieceHashes = new byte[20]
        };
        Array.Fill(torrent.PieceHashes, (byte)0x11);

        _torrentService.Get(42).Returns(torrent);

        var result = _controller.ExportTorrent(42);

        Assert.That(result, Is.InstanceOf<FileContentResult>());
        var fileResult = (FileContentResult)result;
        Assert.That(fileResult.ContentType, Is.EqualTo("application/x-bittorrent"));
        Assert.That(fileResult.FileDownloadName, Is.EqualTo("MyTestTorrent.torrent"));
        Assert.That(fileResult.FileContents, Is.Not.Null);
        Assert.That(fileResult.FileContents.Length, Is.GreaterThan(0));
    }

    [Test]
    public void ExportTorrent_returns_not_found_when_torrent_does_not_exist()
    {
        _torrentService.Get(999).Returns((Torrent)null);

        var result = _controller.ExportTorrent(999);

        Assert.That(result, Is.InstanceOf<NotFoundResult>());
    }

    [Test]
    public void Get_maps_trackers_and_history_metadata_case_insensitively()
    {
        var historyRepo = Substitute.For<IDownloadHistoryRepository>();
        var torrent = new Torrent
        {
            Id = 55,
            Name = "MetadataMovie",
            InfoHash = "abcdef1234567890abcdef1234567890abcdef12",
        };
        _torrentService.Get(55).Returns(torrent);
        _trackerEntryService.GetByTorrentId(55).Returns(new List<TrackerEntry>());

        var history = new DownloadHistory
        {
            InfoHash = torrent.InfoHash,
            Source = "Radarr",
            DataJson = "{\"title\":\"Movie Title\",\"year\":2024,\"overview\":\"A great film\"}",
        };
        historyRepo.FindByInfoHash(torrent.InfoHash).Returns(history);

        using var customController = new TorrentController(
            _torrentService,
            _torrentFileService,
            _trackerEntryService,
            _torrentImportService,
            _connectionManager,
            _eventLogService,
            _configService,
            _signalRBroadcaster,
            _validator,
            downloadHistoryRepository: historyRepo,
            categoryService: _categoryService);

        var result = customController.GetById(55);

        Assert.That(result.Value, Is.Not.Null);
        Assert.That(result.Value.Source, Is.EqualTo("Radarr"));
    }

    [Test]
    public void GetAll_maps_trackers_and_history_metadata_case_insensitively()
    {
        var historyRepo = Substitute.For<IDownloadHistoryRepository>();
        var torrent = new Torrent
        {
            Id = 77,
            Name = "TrackedMovie",
            InfoHash = "9988776655443322110099887766554433221100",
        };
        _torrentService.GetAll().Returns(new List<Torrent> { torrent });

        var tracker = new TrackerEntry
        {
            Id = 1,
            TorrentId = 77,
            Url = "udp://tracker.opentrackr.org:1337/announce",
            Tier = 0,
            AnnounceInterval = 1800,
            NextAnnounce = DateTime.UtcNow.AddMinutes(15),
        };
        _trackerEntryService.All().Returns(new List<TrackerEntry> { tracker });

        var history = new DownloadHistory
        {
            InfoHash = torrent.InfoHash,
            Source = "Radarr",
            DataJson = "{\"title\":\"Tracked Movie Title\",\"year\":2025}",
        };
        var historyByHash = new Dictionary<string, DownloadHistory>(StringComparer.OrdinalIgnoreCase)
        {
            { torrent.InfoHash, history },
        };
        historyRepo.GetLatestByInfoHashes(Arg.Any<IEnumerable<string>>()).Returns(historyByHash);

        using var customController = new TorrentController(
            _torrentService,
            _torrentFileService,
            _trackerEntryService,
            _torrentImportService,
            _connectionManager,
            _eventLogService,
            _configService,
            _signalRBroadcaster,
            _validator,
            downloadHistoryRepository: historyRepo,
            categoryService: _categoryService);

        var result = customController.GetAll();

        Assert.That(result, Is.Not.Null);
        var list = result.ToList();
        Assert.That(list, Has.Count.EqualTo(1));
        var res = list[0];
        Assert.That(res.TrackerUrl, Is.EqualTo("udp://tracker.opentrackr.org:1337/announce"));
        Assert.That(res.AnnounceInterval, Is.EqualTo(1800));
        Assert.That(res.NextUpdate, Is.GreaterThan(0));
        Assert.That(res.Source, Is.EqualTo("Radarr"));
        historyRepo.DidNotReceive().All();
        historyRepo.Received(1).GetLatestByInfoHashes(Arg.Is<IEnumerable<string>>(h => h.Single() == torrent.InfoHash));
    }

    [Test]
    public void Create_returns_BadRequest_when_resource_is_null()
    {
        var result = _controller.Create(null);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public void Create_magnet_returns_BadRequest_when_magnet_link_is_not_magnet_scheme()
    {
        _torrentImportService.ImportFromMagnet("http://example.com/?xt=urn:btih:1234567890abcdef1234567890abcdef12345678")
            .Returns(x => throw new ArgumentException("Invalid magnet link: URI must start with 'magnet:?'"));

        var resource = new TorrentResource
        {
            MagnetLink = "http://example.com/?xt=urn:btih:1234567890abcdef1234567890abcdef12345678"
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [TestCase("/downloads/../../etc")]
    [TestCase("../../etc")]
    [TestCase("/downloads/\0bad")]
    public void Create_magnet_returns_BadRequest_when_save_path_is_invalid(string invalidPath)
    {
        var resource = new TorrentResource
        {
            MagnetLink = "magnet:?xt=urn:btih:1234567890abcdef1234567890abcdef12345678&dn=Test",
            SavePath = invalidPath
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        _torrentImportService.DidNotReceive().ImportFromMagnet(Arg.Any<string>());
    }

    [TestCase("/downloads/../../etc")]
    [TestCase("../../etc")]
    [TestCase("/downloads/\0bad")]
    public void Create_returns_BadRequest_when_save_path_is_invalid(string invalidPath)
    {
        var resource = new TorrentResource
        {
            Name = "Valid Name",
            InfoHash = "1234567890abcdef1234567890abcdef12345678",
            SavePath = invalidPath
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        _torrentService.DidNotReceive().Add(Arg.Any<Torrent>());
    }

    [Test]
    public void Update_returns_BadRequest_when_resource_is_null()
    {
        var result = _controller.Update(1, null);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [TestCase("/downloads/../../etc")]
    [TestCase("../../etc")]
    public void Update_returns_BadRequest_when_save_path_is_invalid(string invalidPath)
    {
        var resource = new TorrentResource
        {
            Name = "Valid Name",
            SavePath = invalidPath
        };

        var result = _controller.Update(1, resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        _torrentService.DidNotReceive().UpdateUserFields(Arg.Any<int>(), Arg.Any<Torrent>());
    }

    [Test]
    public void Update_does_not_stop_active_torrent_when_status_is_omitted()
    {
        const int torrentId = 42;
        var existing = new Torrent
        {
            Id = torrentId,
            Name = "Active Torrent",
            Status = TorrentStatus.Downloading,
            Label = "old-label"
        };

        _torrentService.Get(torrentId).Returns(existing);
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry>());
        _torrentService.UpdateUserFields(torrentId, Arg.Any<Torrent>()).Returns(callInfo =>
        {
            var updates = callInfo.Arg<Torrent>();
            existing.ApplyUserFields(updates);
            return existing;
        });

        var resource = new TorrentResource
        {
            Name = "Active Torrent",
            Label = "new-label",
            Status = null
        };

        var result = _controller.Update(torrentId, resource);

        var returned = result.Value;
        Assert.That(returned, Is.Not.Null);
        Assert.That(returned.Status, Is.EqualTo("Downloading"));
        Assert.That(existing.Status, Is.EqualTo(TorrentStatus.Downloading));
        _torrentService.Received(1).UpdateUserFields(torrentId, Arg.Is<Torrent>(t => t.Status == TorrentStatus.Downloading));
    }

    [Test]
    public void Update_transitions_status_when_status_is_explicitly_provided()
    {
        const int torrentId = 42;
        var existing = new Torrent
        {
            Id = torrentId,
            Name = "Active Torrent",
            Status = TorrentStatus.Downloading
        };

        _torrentService.Get(torrentId).Returns(existing);
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry>());
        _torrentService.UpdateUserFields(torrentId, Arg.Any<Torrent>()).Returns(callInfo =>
        {
            var updates = callInfo.Arg<Torrent>();
            existing.ApplyUserFields(updates);
            return existing;
        });

        var resource = new TorrentResource
        {
            Name = "Active Torrent",
            Status = "Stopped"
        };

        var result = _controller.Update(torrentId, resource);

        Assert.That(existing.Status, Is.EqualTo(TorrentStatus.Stopped));
        _torrentService.Received(1).UpdateUserFields(torrentId, Arg.Is<Torrent>(t => t.Status == TorrentStatus.Stopped));
    }

    [Test]
    public void ToModel_preserves_existing_status_when_resource_status_is_null_or_empty()
    {
        var existing = new Torrent
        {
            Id = 1,
            Status = TorrentStatus.Seeding
        };

        var resource = new TorrentResource
        {
            Id = 1,
            Name = "Test",
            Status = null
        };

        var model = TorrentResourceMapper.ToModel(resource, existing);

        Assert.That(model.Status, Is.EqualTo(TorrentStatus.Seeding));
    }

    [Test]
    public void Update_preserves_priority_and_limits_when_omitted_from_body()
    {
        const int torrentId = 42;
        var existing = new Torrent
        {
            Id = torrentId,
            Name = "Active Torrent",
            Status = TorrentStatus.Downloading,
            Priority = 5,
            UploadLimit = 100,
            DownloadLimit = 200,
            SuperSeeding = true,
            ForceStart = true,
            SequentialDownload = true
        };

        _torrentService.Get(torrentId).Returns(existing);
        _trackerEntryService.GetByTorrentId(torrentId).Returns(new List<TrackerEntry>());
        _torrentService.UpdateUserFields(torrentId, Arg.Any<Torrent>()).Returns(callInfo =>
        {
            var updates = callInfo.Arg<Torrent>();
            existing.ApplyUserFields(updates);
            return existing;
        });

        var resource = new TorrentResource
        {
            Name = "Active Torrent",
            Label = "new-label"
        };

        var result = _controller.Update(torrentId, resource);

        Assert.That(result.Value, Is.Not.Null);
        Assert.That(existing.Priority, Is.EqualTo(5));
        Assert.That(existing.UploadLimit, Is.EqualTo(100));
        Assert.That(existing.DownloadLimit, Is.EqualTo(200));
        Assert.That(existing.SuperSeeding, Is.True);
        Assert.That(existing.ForceStart, Is.True);
        Assert.That(existing.SequentialDownload, Is.True);
        _torrentService.Received(1).UpdateUserFields(
            torrentId,
            Arg.Is<Torrent>(t =>
                t.Priority == 5 &&
                t.UploadLimit == 100 &&
                t.DownloadLimit == 200 &&
                t.SuperSeeding &&
                t.ForceStart &&
                t.SequentialDownload));
    }

    [Test]
    public void ToModel_preserves_existing_priority_and_limits_when_resource_fields_are_null()
    {
        var existing = new Torrent
        {
            Id = 1,
            Priority = 5,
            UploadLimit = 100,
            DownloadLimit = 200,
            SuperSeeding = true,
            ForceStart = true,
            SequentialDownload = true,
            SmallTorrentLimit = 1024,
            Threshold = 75
        };

        var resource = new TorrentResource
        {
            Id = 1,
            Name = "Test"
        };

        var model = TorrentResourceMapper.ToModel(resource, existing);

        Assert.That(model.Priority, Is.EqualTo(5));
        Assert.That(model.UploadLimit, Is.EqualTo(100));
        Assert.That(model.DownloadLimit, Is.EqualTo(200));
        Assert.That(model.SuperSeeding, Is.True);
        Assert.That(model.ForceStart, Is.True);
        Assert.That(model.SequentialDownload, Is.True);
        Assert.That(model.SmallTorrentLimit, Is.EqualTo(1024));
        Assert.That(model.Threshold, Is.EqualTo(75));
    }

    [TestCase("/downloads/../../etc")]
    [TestCase("../../etc")]
    [TestCase("/downloads/\0bad")]
    public void Upload_returns_BadRequest_when_save_path_is_invalid(string invalidPath)
    {
        using var ms = new MemoryStream(new byte[] { 1, 2, 3 });
        var formFile = new FormFile(ms, 0, ms.Length, "file", "test.torrent");

        var result = _controller.Upload([formFile], savePath: invalidPath);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
        _torrentImportService.DidNotReceive().ImportFromFile(Arg.Any<Stream>(), Arg.Any<string>());
    }

    [Test]
    public void Upload_returns_BadRequest_when_all_files_are_zero_length()
    {
        using var ms = new MemoryStream();
        var formFile = new FormFile(ms, 0, 0, "file", "empty.torrent");

        var result = _controller.Upload([formFile]);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result;
        Assert.That(badRequest.Value, Is.EqualTo("No torrent file provided"));
        _torrentImportService.DidNotReceive().ImportFromFile(Arg.Any<Stream>(), Arg.Any<string>());
    }

    [Test]
    public void Upload_returns_BadRequest_when_every_file_entry_is_null()
    {
        var result = _controller.Upload([null, null]);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result;
        Assert.That(badRequest.Value, Is.EqualTo("No torrent file provided"));
        _torrentImportService.DidNotReceive().ImportFromFile(Arg.Any<Stream>(), Arg.Any<string>());
    }

    [Test]
    public void GetLogs_returns_BadRequest_when_level_is_invalid()
    {
        const int torrentId = 42;
        _torrentService.Get(torrentId).Returns(new Torrent { Id = torrentId, Name = "Test" });

        var result = _controller.GetLogs(torrentId, level: "notalevel");

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        _eventLogService.DidNotReceive().GetByTorrentId(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Test]
    public void GetLogs_defaults_to_Debug_minimum_when_level_omitted()
    {
        const int torrentId = 43;
        _torrentService.Get(torrentId).Returns(new Torrent { Id = torrentId, Name = "Test" });
        _eventLogService.GetByTorrentId(torrentId, 100, LevelRank.Debug).Returns(new List<TorrentEventLog>());

        var result = _controller.GetLogs(torrentId);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _eventLogService.Received(1).GetByTorrentId(torrentId, 100, LevelRank.Debug);
    }

    [Test]
    public void GetLogs_passes_parsed_level_to_event_log_service()
    {
        const int torrentId = 44;
        _torrentService.Get(torrentId).Returns(new Torrent { Id = torrentId, Name = "Test" });
        _eventLogService.GetByTorrentId(torrentId, 50, LevelRank.Warn).Returns(new List<TorrentEventLog>());

        var result = _controller.GetLogs(torrentId, level: "warning", count: 50);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _eventLogService.Received(1).GetByTorrentId(torrentId, 50, LevelRank.Warn);
    }
}
