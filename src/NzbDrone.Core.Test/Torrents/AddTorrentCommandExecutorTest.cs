using System;
using System.Collections.Generic;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Test.Torrents;

[TestFixture]
public class AddTorrentCommandExecutorTest
{
    private ITorrentFileParser _parser;
    private ITorrentService _torrentService;
    private ITrackerEntryService _trackerEntryService;
    private ITorrentFileService _torrentFileService;
    private IConfigService _configService;
    private AddTorrentCommandExecutor _subject;

    [SetUp]
    public void SetUp()
    {
        _parser = Substitute.For<ITorrentFileParser>();
        _torrentService = Substitute.For<ITorrentService>();
        _trackerEntryService = Substitute.For<ITrackerEntryService>();
        _torrentFileService = Substitute.For<ITorrentFileService>();
        _configService = Substitute.For<IConfigService>();

        _configService.AnnounceIntervalSeconds.Returns(1800);
        _configService.MinAnnounceIntervalSeconds.Returns(300);
        _configService.AutoStart.Returns(true);

        _subject = new AddTorrentCommandExecutor(
            _parser,
            _torrentService,
            _trackerEntryService,
            _torrentFileService,
            _configService);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Execute_should_throw_when_filepath_is_null_or_whitespace(string filePath)
    {
        var command = new AddTorrentCommand { FilePath = filePath };

        Assert.Throws<ArgumentException>(() => _subject.Execute(command));
    }

    [Test]
    public void Execute_should_use_info_hash_v2_when_v1_hash_is_null()
    {
        const string v2Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var command = new AddTorrentCommand { FilePath = "/path/to/v2only.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "V2OnlyTorrent",
            InfoHash = null,
            InfoHashV2 = v2Hash,
            TotalSize = 1000
        };

        _parser.Parse("/path/to/v2only.torrent").Returns(parsed);
        _torrentService.GetByInfoHash(v2Hash).Returns((Torrent)null);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 200, Name = "V2OnlyTorrent" });

        _subject.Execute(command);

        _torrentService.Received(1).GetByInfoHash(v2Hash);
        _torrentService.Received(1).Add(Arg.Is<Torrent>(t =>
            t.InfoHash == v2Hash && t.InfoHashV2 == v2Hash));
    }

    [Test]
    public void Execute_should_merge_trackers_for_v2_only_hash_when_torrent_already_exists()
    {
        const string v2Hash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var command = new AddTorrentCommand { FilePath = "/path/to/v2existing.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "V2Existing",
            InfoHash = null,
            InfoHashV2 = v2Hash,
            TotalSize = 1000,
            AnnounceUrl = "http://new-tracker.example.com/announce"
        };

        var existing = new Torrent { Id = 11, InfoHash = v2Hash, InfoHashV2 = v2Hash };

        _parser.Parse("/path/to/v2existing.torrent").Returns(parsed);
        _torrentService.GetByInfoHash(v2Hash).Returns(existing);
        _trackerEntryService.GetByTorrentId(11).Returns(new List<TrackerEntry>());

        _subject.Execute(command);

        _torrentService.DidNotReceive().Add(Arg.Any<Torrent>());
        _torrentService.Received(1).GetByInfoHash(v2Hash);
        _trackerEntryService.Received(1).Add(Arg.Is<TrackerEntry>(t =>
            t.TorrentId == 11 && t.Url == "http://new-tracker.example.com/announce"));
    }

    [Test]
    public void Execute_should_merge_trackers_when_torrent_already_exists()
    {
        var command = new AddTorrentCommand { FilePath = "/path/to/existing.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "Existing",
            InfoHash = "abc123hash",
            TotalSize = 1000,
            AnnounceList = new List<List<string>>
            {
                new() { "http://tracker1.example.com/announce", "http://tracker2.example.com/announce" }
            },
            Files = new List<ParsedTorrentFile> { new() { Path = "file.iso", Size = 1000 } }
        };

        var existing = new Torrent { Id = 10, InfoHash = "abc123hash" };

        _parser.Parse("/path/to/existing.torrent").Returns(parsed);
        _torrentService.GetByInfoHash("abc123hash").Returns(existing);
        _trackerEntryService.GetByTorrentId(10).Returns(new List<TrackerEntry>
        {
            new() { Id = 1, TorrentId = 10, Url = "http://tracker1.example.com/announce", Tier = 0 }
        });

        _subject.Execute(command);

        _torrentService.DidNotReceive().Add(Arg.Any<Torrent>());
        _torrentFileService.DidNotReceive().Add(Arg.Any<TorrentFile>());
        _trackerEntryService.Received(1).Add(Arg.Is<TrackerEntry>(t => t.TorrentId == 10 && t.Url == "http://tracker2.example.com/announce" && t.Tier == 0));
        _trackerEntryService.DidNotReceive().Add(Arg.Is<TrackerEntry>(t => t.Url == "http://tracker1.example.com/announce"));
    }

    [Test]
    public void Execute_should_persist_torrent_files_when_parsed_files_present()
    {
        var command = new AddTorrentCommand { FilePath = "/path/to/multi.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "MultiFileTorrent",
            InfoHash = "multifilehash",
            TotalSize = 5000,
            PieceCount = 5,
            PieceLength = 1000,
            Comment = "Test Comment",
            CreatedBy = "Tester",
            Files = new List<ParsedTorrentFile>
            {
                new() { Path = "folder/video.mkv", Size = 4000 },
                new() { Path = "folder/subs.srt", Size = 1000 }
            }
        };

        _parser.Parse("/path/to/multi.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("multifilehash").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 100, Name = "MultiFileTorrent" });

        _subject.Execute(command);

        _torrentFileService.Received(1).Add(Arg.Is<TorrentFile>(f =>
            f.TorrentId == 100 && f.Path == "folder/video.mkv" && f.Size == 4000));
        _torrentFileService.Received(1).Add(Arg.Is<TorrentFile>(f =>
            f.TorrentId == 100 && f.Path == "folder/subs.srt" && f.Size == 1000));
    }

    [Test]
    public void Execute_should_not_persist_files_when_files_list_is_empty()
    {
        var command = new AddTorrentCommand { FilePath = "/path/to/emptyfiles.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "EmptyFiles",
            InfoHash = "emptyfileshash",
            TotalSize = 1000,
            Files = new List<ParsedTorrentFile>()
        };

        _parser.Parse("/path/to/emptyfiles.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("emptyfileshash").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 101 });

        _subject.Execute(command);

        _torrentFileService.DidNotReceive().Add(Arg.Any<TorrentFile>());
    }

    [Test]
    public void Execute_should_not_persist_files_when_files_list_is_null()
    {
        var command = new AddTorrentCommand { FilePath = "/path/to/nullfiles.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "NullFiles",
            InfoHash = "nullfileshash",
            TotalSize = 1000,
            Files = null
        };

        _parser.Parse("/path/to/nullfiles.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("nullfileshash").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 102 });

        _subject.Execute(command);

        _torrentFileService.DidNotReceive().Add(Arg.Any<TorrentFile>());
    }

    [Test]
    public void Execute_should_set_status_to_downloading_when_autostart_is_true_and_progress_zero()
    {
        _configService.AutoStart.Returns(true);
        var command = new AddTorrentCommand { FilePath = "/path/to/test.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "AutoStartTorrent",
            InfoHash = "autostarthash",
            TotalSize = 1000
        };

        _parser.Parse("/path/to/test.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("autostarthash").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 103 });

        _subject.Execute(command);

        _torrentService.Received(1).Add(Arg.Is<Torrent>(t => t.Status == TorrentStatus.Downloading));
    }

    [Test]
    public void Execute_should_set_status_to_seeding_when_autostart_is_true_and_progress_is_complete()
    {
        _configService.AutoStart.Returns(true);
        var command = new AddTorrentCommand { FilePath = "/path/to/test.torrent", Progress = 1.0 };
        var parsed = new ParsedTorrent
        {
            Name = "CompleteTorrent",
            InfoHash = "completehash",
            TotalSize = 1000
        };

        _parser.Parse("/path/to/test.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("completehash").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 104 });

        _subject.Execute(command);

        _torrentService.Received(1).Add(Arg.Is<Torrent>(t => t.Status == TorrentStatus.Seeding));
    }

    [Test]
    public void Execute_should_set_status_to_seeding_when_autostart_is_true_and_force_completed()
    {
        _configService.AutoStart.Returns(true);
        var command = new AddTorrentCommand { FilePath = "/path/to/test.torrent", ForceCompleted = true };
        var parsed = new ParsedTorrent
        {
            Name = "ForceCompletedTorrent",
            InfoHash = "forcecompletedhash",
            TotalSize = 1000
        };

        _parser.Parse("/path/to/test.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("forcecompletedhash").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 105 });

        _subject.Execute(command);

        _torrentService.Received(1).Add(Arg.Is<Torrent>(t => t.Status == TorrentStatus.Seeding));
    }

    [Test]
    public void Execute_should_set_status_to_stopped_when_autostart_is_false()
    {
        _configService.AutoStart.Returns(false);
        var command = new AddTorrentCommand { FilePath = "/path/to/test.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "StoppedTorrent",
            InfoHash = "stoppedhash",
            TotalSize = 1000
        };

        _parser.Parse("/path/to/test.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("stoppedhash").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 104 });

        _subject.Execute(command);

        _torrentService.Received(1).Add(Arg.Is<Torrent>(t => t.Status == TorrentStatus.Stopped));
    }

    [Test]
    public void Execute_should_create_tracker_entries_from_announce_list()
    {
        var command = new AddTorrentCommand { FilePath = "/path/to/test.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "TrackerListTorrent",
            InfoHash = "trackerhash",
            TotalSize = 1000,
            AnnounceList = new List<List<string>>
            {
                new() { "http://t1.example.com/announce", "http://t2.example.com/announce" },
                new() { "http://t3.example.com/announce" }
            }
        };

        _parser.Parse("/path/to/test.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("trackerhash").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 105 });

        _subject.Execute(command);

        _trackerEntryService.Received(1).Add(Arg.Is<TrackerEntry>(t =>
            t.TorrentId == 105 && t.Url == "http://t1.example.com/announce" && t.Tier == 0));
        _trackerEntryService.Received(1).Add(Arg.Is<TrackerEntry>(t =>
            t.TorrentId == 105 && t.Url == "http://t2.example.com/announce" && t.Tier == 0));
        _trackerEntryService.Received(1).Add(Arg.Is<TrackerEntry>(t =>
            t.TorrentId == 105 && t.Url == "http://t3.example.com/announce" && t.Tier == 1));
    }

    [Test]
    public void Execute_should_create_single_tracker_entry_from_announce_url()
    {
        var command = new AddTorrentCommand { FilePath = "/path/to/test.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "SingleTrackerTorrent",
            InfoHash = "singletrackerhash",
            TotalSize = 1000,
            AnnounceUrl = "http://single.example.com/announce"
        };

        _parser.Parse("/path/to/test.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("singletrackerhash").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 106 });

        _subject.Execute(command);

        _trackerEntryService.Received(1).Add(Arg.Is<TrackerEntry>(t =>
            t.TorrentId == 106 && t.Url == "http://single.example.com/announce" && t.Tier == 0));
    }

    [Test]
    public void Execute_should_calculate_piece_offset_and_count_for_single_file_torrent()
    {
        var command = new AddTorrentCommand { FilePath = "/path/to/single.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "SingleFileTorrent",
            InfoHash = "singlehash123",
            TotalSize = 3500,
            PieceLength = 1000,
            PieceCount = 4,
            Files = new List<ParsedTorrentFile>
            {
                new() { Path = "single.mkv", Size = 3500 }
            }
        };

        _parser.Parse("/path/to/single.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("singlehash123").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 107, Name = "SingleFileTorrent" });

        _subject.Execute(command);

        _torrentFileService.Received(1).Add(Arg.Is<TorrentFile>(f =>
            f.TorrentId == 107 && f.Path == "single.mkv" && f.Size == 3500 &&
            f.PieceOffset == 0 && f.PieceCount == 4));
    }

    [Test]
    public void Execute_should_calculate_piece_offset_and_count_for_multi_file_torrent()
    {
        var command = new AddTorrentCommand { FilePath = "/path/to/multi.torrent" };
        var parsed = new ParsedTorrent
        {
            Name = "MultiFileTorrent",
            InfoHash = "multihash123",
            TotalSize = 5000,
            PieceLength = 1000,
            PieceCount = 5,
            Files = new List<ParsedTorrentFile>
            {
                new() { Path = "folder/file1.iso", Size = 1500 },
                new() { Path = "folder/file2.iso", Size = 2500 },
                new() { Path = "folder/file3.txt", Size = 1000 }
            }
        };

        _parser.Parse("/path/to/multi.torrent").Returns(parsed);
        _torrentService.ExistsByInfoHash("multihash123").Returns(false);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 108, Name = "MultiFileTorrent" });

        _subject.Execute(command);

        // File 1: bytes 0..1500 -> pieces [0, 1] => offset 0, count 2
        _torrentFileService.Received(1).Add(Arg.Is<TorrentFile>(f =>
            f.TorrentId == 108 && f.Path == "folder/file1.iso" &&
            f.PieceOffset == 0 && f.PieceCount == 2));

        // File 2: bytes 1500..4000 -> pieces [1, 2, 3] => offset 1, count 3
        _torrentFileService.Received(1).Add(Arg.Is<TorrentFile>(f =>
            f.TorrentId == 108 && f.Path == "folder/file2.iso" &&
            f.PieceOffset == 1 && f.PieceCount == 3));

        // File 3: bytes 4000..5000 -> piece [4] => offset 4, count 1
        _torrentFileService.Received(1).Add(Arg.Is<TorrentFile>(f =>
            f.TorrentId == 108 && f.Path == "folder/file3.txt" &&
            f.PieceOffset == 4 && f.PieceCount == 1));
    }

    [Test]
    public void Execute_should_set_save_path_from_config_and_honor_autostart_override()
    {
        _configService.DefaultSavePath.Returns("/downloads");
        _configService.AutoStart.Returns(true);

        var command = new AddTorrentCommand { FilePath = "/path/to/hnr.torrent", AutoStart = false };
        var parsed = new ParsedTorrent
        {
            Name = "Clayface",
            InfoHash = "hnrhash",
            TotalSize = 1000
        };

        _parser.Parse("/path/to/hnr.torrent").Returns(parsed);
        _torrentService.GetByInfoHash("hnrhash").Returns((Torrent)null);
        _torrentService.Add(Arg.Any<Torrent>()).Returns(new Torrent { Id = 300, Name = "Clayface" });

        _subject.Execute(command);

        _torrentService.Received(1).Add(Arg.Is<Torrent>(t =>
            t.SavePath == "/downloads" && t.Status == TorrentStatus.Stopped));
    }
}
