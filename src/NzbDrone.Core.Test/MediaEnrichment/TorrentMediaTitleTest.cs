using NUnit.Framework;
using NzbDrone.Core.MediaEnrichment;

namespace NzbDrone.Core.Test.MediaEnrichment;

[TestFixture]
public class TorrentMediaTitleTest
{
    [Test]
    public void Matches_release_name_to_cleaned_title()
    {
        Assert.That(
            TorrentMediaTitle.Matches(
                "The.Matrix.1999.1080p.BluRay.x264-GROUP",
                "The Matrix"),
            Is.True);
    }

    [Test]
    public void Rejects_near_miss_titles_like_copyface_for_clayface()
    {
        Assert.That(
            TorrentMediaTitle.Matches(
                "Clayface 2026 1080p REPACK WEB-DL AAC5 1 H 264-DUDU",
                "Copyface"),
            Is.False);
    }

    [Test]
    public void ContainsTitle_rejects_a_broader_search_result_for_a_short_query()
    {
        Assert.That(
            TorrentMediaTitle.ContainsTitle("Family", "Spy x Family"),
            Is.False);
    }

    [Test]
    public void Parses_display_title_when_stored_media_title_is_the_release_name()
    {
        Assert.That(
            TorrentMediaTitle.DisplayTitle(
                "House of Guinness S01E02 REPACK 1080p WEB h264-ETHEL",
                "House of Guinness S01E02 REPACK 1080p WEB h264-ETHEL"),
            Is.EqualTo("House of Guinness"));
    }
}
