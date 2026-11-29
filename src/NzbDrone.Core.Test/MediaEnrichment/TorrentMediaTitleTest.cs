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
}
