using System;
using System.IO;
using NUnit.Framework;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Test.Torrents;

[TestFixture]
public class TorrentForceCompletedPersistenceTest
{
    private string _databasePath;

    [SetUp]
    public void SetUp()
    {
        _databasePath = Path.Combine(Path.GetTempPath(), $"seedarr_force_completed_{Guid.NewGuid():N}.db");
    }

    [TearDown]
    public void TearDown()
    {
        if (File.Exists(_databasePath))
        {
            File.Delete(_databasePath);
        }
    }

    [Test]
    public void Force_completed_perpetual_torrent_survives_repository_restart()
    {
        var database = new DbFactory().Create(DatabaseType.SQLite, $"Data Source={_databasePath}");
        var repository = new TorrentRepository(database);
        var torrent = new Torrent
        {
            Name = "Force-completed perpetual torrent",
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            TotalSize = 10_000_000,
            Status = TorrentStatus.Seeding,
            Progress = 1.0,
            Downloaded = 10_000_000,
            ForceCompleted = true,
            PerpetualDownload = true
        };

        var inserted = repository.Insert(torrent);
        inserted.ForceCompleted = true;
        inserted.PerpetualDownload = true;
        inserted.Progress = 1.0;
        inserted.Downloaded = 10_000_000;
        repository.UpdateUserColumns(inserted);

        var restartedRepository = new TorrentRepository(
            new DbFactory().Create(DatabaseType.SQLite, $"Data Source={_databasePath}"));
        var loaded = restartedRepository.Get(inserted.Id);

        Assert.That(loaded, Is.Not.Null);
        Assert.That(loaded.ForceCompleted, Is.True);
        Assert.That(loaded.PerpetualDownload, Is.True);
        Assert.That(loaded.Progress, Is.EqualTo(1.0));
        Assert.That(loaded.Downloaded, Is.EqualTo(10_000_000));
    }
}
