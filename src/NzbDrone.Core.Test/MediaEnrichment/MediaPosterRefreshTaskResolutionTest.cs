using System.Linq;
using DryIoc;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Common.Composition;
using NzbDrone.Core.ArrIntegration;
using NzbDrone.Core.Jobs;
using NzbDrone.Core.MediaEnrichment;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Test.MediaEnrichment;

[TestFixture]
public class MediaPosterRefreshTaskResolutionTest
{
    [Test]
    public void resolves_when_multiple_arr_connections_are_registered()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());
        container.RegisterInstance(Substitute.For<IArrConnectionFactory>());
        container.RegisterInstance(Substitute.For<IDownloadHistoryRepository>());
        container.RegisterInstance(Substitute.For<ITorrentRepository>());
        container.RegisterInstance(Substitute.For<ITorrentMediaMetadataRepository>());
        container.RegisterInstance(Substitute.For<IMediaEnrichmentService>());
        container.AutoAddServices(new[]
        {
            typeof(ArrMetadataEnricherService),
            typeof(MediaPosterRefreshTask),
            typeof(SonarrConnection),
            typeof(RadarrConnection),
        });

        var tasks = container.ResolveMany<IScheduledTask>().ToList();

        Assert.That(tasks.Any(task => task is MediaPosterRefreshTask), Is.True);
    }
}
