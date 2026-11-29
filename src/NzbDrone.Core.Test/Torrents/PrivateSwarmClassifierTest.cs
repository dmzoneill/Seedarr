using NUnit.Framework;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Test.Torrents;

[TestFixture]
public class PrivateSwarmClassifierTest
{
    [Test]
    public void empirehost_announce_is_private_without_bep27()
    {
        var url = "https://ssl.empirehost.me/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/announce";
        Assert.That(PrivateSwarmClassifier.IsPrivateTrackerUrl(url), Is.True);
        Assert.That(PrivateSwarmClassifier.IsPrivateSwarm(false, new[] { url }), Is.True);
    }

    [Test]
    public void iptorrents_announce_hosts_are_private()
    {
        Assert.That(PrivateSwarmClassifier.IsPrivateTrackerUrl("https://routing.bgp.technology/announce"), Is.True);
        Assert.That(PrivateSwarmClassifier.IsPrivateTrackerUrl("https://localhost.stackoverflow.tech/announce"), Is.True);
        Assert.That(PrivateSwarmClassifier.IsPrivateTrackerUrl("https://localhost.stackoverflow.tec/announce"), Is.True);
    }

    [Test]
    public void public_opentrackr_is_not_private()
    {
        Assert.That(
            PrivateSwarmClassifier.IsPrivateTrackerUrl("udp://tracker.opentrackr.org:1337/announce"),
            Is.False);
        Assert.That(
            PrivateSwarmClassifier.IsPrivateSwarm(false, new[] { "udp://tracker.opentrackr.org:1337/announce" }),
            Is.False);
    }

    [Test]
    public void mixed_private_and_public_trackers_count_as_private()
    {
        var urls = new[]
        {
            "https://ssl.empirehost.me/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/announce",
            "udp://tracker.opentrackr.org:1337/announce"
        };

        Assert.That(PrivateSwarmClassifier.IsPrivateSwarm(false, urls), Is.True);
    }

    [Test]
    public void bep27_flag_counts_as_private_without_trackers()
    {
        Assert.That(PrivateSwarmClassifier.IsPrivateSwarm(true, null), Is.True);
    }

    [Test]
    public void passkey_path_on_unknown_https_host_is_private()
    {
        Assert.That(
            PrivateSwarmClassifier.IsPrivateTrackerUrl("https://tracker.example-tracker.test/deadbeefdeadbeefdeadbeefdeadbeef/announce"),
            Is.True);
    }

    [Test]
    public void promote_sets_is_private_for_ipt_tracker_url()
    {
        var torrent = new Torrent
        {
            Name = "Show.S01E01",
            IsPrivate = false,
            TrackerUrl = "https://ssl.empirehost.me/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/announce"
        };

        Assert.That(PrivateSwarmClassifier.Promote(torrent), Is.True);
        Assert.That(torrent.IsPrivate, Is.True);
    }

    [Test]
    public void promote_leaves_public_torrents_alone()
    {
        var torrent = new Torrent
        {
            Name = "Ubuntu",
            IsPrivate = false,
            TrackerUrl = "udp://tracker.opentrackr.org:1337/announce"
        };

        Assert.That(PrivateSwarmClassifier.Promote(torrent), Is.False);
        Assert.That(torrent.IsPrivate, Is.False);
    }
}
