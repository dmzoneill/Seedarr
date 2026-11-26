using System;
using System.Collections.Generic;
using System.Text.Json;
using NUnit.Framework;
using NzbDrone.Core.ArrIntegration;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Test.ArrIntegration;

[TestFixture]
public class SeriesPosterPropagatorTest
{
    [TestCase("Grey's Anatomy", "Greys.Anatomy.S21E05.1080p.WEB.h264-GROUP")]
    [TestCase("Tracker (2024)", "Tracker.2024.S01E03.1080p.WEB.h264-GROUP")]
    [TestCase("Star Trek: Starfleet Academy", "Star.Trek.Starfleet.Academy.S01E02.1080p.WEB.h264-GROUP")]
    [TestCase("The Great Indian Kapil Show", "The.Great.Indian.Kapil.Show.S05E08.1080p.WEB.h264-EDITH")]
    public void Apply_copies_series_poster_onto_sibling_episodes(string seriesTitle, string releaseTitle)
    {
        var poster = "https://artworks.thetvdb.com/series.jpg";
        var rows = new List<DownloadHistory>
        {
            History(1, seriesTitle, SeriesMetadata(seriesTitle, poster)),
            History(2, releaseTitle, null),
        };

        var updated = SeriesPosterPropagator.Apply(rows);

        Assert.That(updated, Has.Count.EqualTo(1));
        Assert.That(updated[0].Id, Is.EqualTo(2));
        Assert.That(SeriesPosterPropagator.HasPoster(updated[0].DataJson), Is.True);
        Assert.That(SeriesPosterPropagator.TryGetPosterUrl(updated[0].DataJson, out var copied), Is.True);
        Assert.That(copied, Is.EqualTo(poster));
    }

    [Test]
    public void Apply_does_not_copy_a_series_poster_onto_a_movie()
    {
        var rows = new List<DownloadHistory>
        {
            History(1, "Dune", SeriesMetadata("Dune", "https://example.com/dune-series.jpg")),
            History(2, "Dune.Part.Two.2024.2160p.UHD.Remux.mkv", null),
        };

        var updated = SeriesPosterPropagator.Apply(rows);

        Assert.That(updated, Is.Empty);
        Assert.That(SeriesPosterPropagator.HasPoster(rows[1].DataJson), Is.False);
    }

    [Test]
    public void Apply_copies_by_tvdb_id_when_release_titles_differ()
    {
        var poster = "https://artworks.thetvdb.com/renamed.jpg";
        var donor = SeriesMetadata("Old Series Name", poster);
        donor.TvdbId = 424242;
        var sibling = new MediaMetadata
        {
            MediaType = "series",
            Title = "Completely Different Title",
            TvdbId = 424242,
        };
        var rows = new List<DownloadHistory>
        {
            History(1, "Old.Series.Name.S01E01.1080p.WEB.h264-GROUP", donor),
            History(2, "Completely.Different.Title.S01E02.1080p.WEB.h264-GROUP", sibling),
        };

        var updated = SeriesPosterPropagator.Apply(rows);

        Assert.That(updated, Has.Count.EqualTo(1));
        Assert.That(SeriesPosterPropagator.TryGetPosterUrl(updated[0].DataJson, out var copied), Is.True);
        Assert.That(copied, Is.EqualTo(poster));
    }

    [Test]
    public void ShouldRetryPosterLookup_retries_after_the_cooldown()
    {
        var missedAt = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);

        Assert.That(ArrMetadataEnricherService.ShouldRetryPosterLookup(null, missedAt), Is.True);
        Assert.That(
            ArrMetadataEnricherService.ShouldRetryPosterLookup(missedAt, missedAt.AddMinutes(19)),
            Is.False);
        Assert.That(
            ArrMetadataEnricherService.ShouldRetryPosterLookup(
                missedAt,
                missedAt.Add(ArrMetadataEnricherService.PosterLookupRetryAfter)),
            Is.True);
    }

    private static DownloadHistory History(int id, string title, MediaMetadata metadata)
    {
        return new DownloadHistory
        {
            Id = id,
            Title = title,
            DataJson = metadata == null ? null : JsonSerializer.Serialize(metadata),
        };
    }

    private static MediaMetadata SeriesMetadata(string title, string posterUrl)
    {
        return new MediaMetadata
        {
            MediaType = "series",
            Title = title,
            PosterUrl = posterUrl,
        };
    }
}
