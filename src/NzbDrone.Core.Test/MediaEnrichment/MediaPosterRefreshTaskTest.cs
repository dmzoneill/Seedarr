using System.Collections.Generic;
using System.Threading;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.ArrIntegration;
using NzbDrone.Core.MediaEnrichment;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Test.MediaEnrichment;

[TestFixture]
public class MediaPosterRefreshTaskTest
{
    [Test]
    public void Execute_should_not_upsert_posters_for_deleted_torrents()
    {
        var enricher = Substitute.For<IArrMetadataEnricherService>();
        var historyRepository = Substitute.For<IDownloadHistoryRepository>();
        var metadataRepository = Substitute.For<ITorrentMediaMetadataRepository>();
        var enrichmentService = Substitute.For<IMediaEnrichmentService>();
        var torrentRepository = Substitute.For<ITorrentRepository>();

        torrentRepository.All().Returns(new List<Torrent> { new() { Id = 12, Name = "Live" } });
        historyRepository.All().Returns(new List<DownloadHistory>
        {
            new()
            {
                TorrentId = 4,
                Title = "Deleted Show S01E01",
                DataJson = "{\"PosterUrl\":\"https://artworks.thetvdb.com/poster.jpg\"}"
            },
            new()
            {
                TorrentId = 12,
                Title = "Live Show S01E01",
                DataJson = "{\"PosterUrl\":\"https://artworks.thetvdb.com/live.jpg\"}"
            }
        });
        metadataRepository.GetByTorrentId(Arg.Any<int>()).Returns((TorrentMediaMetadata)null);
        enrichmentService.CacheArtworkAsync("https://artworks.thetvdb.com/live.jpg", 12, "poster", Arg.Any<CancellationToken>())
            .Returns("/config/MediaCover/12/poster.jpg");

        var subject = new MediaPosterRefreshTask(
            enricher,
            historyRepository,
            metadataRepository,
            enrichmentService,
            torrentRepository);

        subject.Execute(CancellationToken.None);

        enrichmentService.DidNotReceive().CacheArtworkAsync(
            "https://artworks.thetvdb.com/poster.jpg",
            4,
            "poster",
            Arg.Any<CancellationToken>());
        metadataRepository.DidNotReceive().Upsert(Arg.Is<TorrentMediaMetadata>(row => row.TorrentId == 4));
        metadataRepository.Received(1).Upsert(Arg.Is<TorrentMediaMetadata>(row => row.TorrentId == 12));
    }
}
