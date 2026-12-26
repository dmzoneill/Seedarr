using System;
using System.Collections.Generic;
using NUnit.Framework;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class HnrMatcherEdgeTest
{
    private readonly HnrMatcher _subject = new();

    [Test]
    public void null_row_and_null_lists_do_not_match()
    {
        var result = _subject.Match(null, "iptorrents", null, null);
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.None));
        Assert.That(result.Reason, Is.EqualTo("no match"));
        Assert.That(result.Torrent, Is.Null);
    }

    [Test]
    public void infohash_matches_the_v2_hash_ignoring_case()
    {
        var torrents = new List<Torrent> { new() { Id = 4, InfoHash = "aaa", InfoHashV2 = "BBB" } };
        var result = _subject.Match(new HnrRow { InfoHash = "bbb" }, "iptorrents", torrents, null);
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.InfoHash));
        Assert.That(result.Reason, Is.EqualTo("infohash"));
        Assert.That(result.Torrent.Id, Is.EqualTo(4));
    }

    [Test]
    public void unknown_infohash_falls_through_to_the_external_id()
    {
        var torrents = new List<Torrent> { new() { Id = 9, InfoHash = "zzz" } };
        var existing = new List<HnrObligation> { new() { PluginId = "IPTorrents", ExternalId = "77", TorrentId = 9 } };
        var result = _subject.Match(new HnrRow { InfoHash = "nomatch", ExternalId = "77" }, "iptorrents", torrents, existing);
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.ExternalId));
        Assert.That(result.Reason, Is.EqualTo("externalId"));
        Assert.That(result.Torrent.Id, Is.EqualTo(9));
        Assert.That(result.ExistingObligation, Is.SameAs(existing[0]));
    }

    [Test]
    public void external_id_for_another_plugin_does_not_match()
    {
        var torrents = new List<Torrent> { new() { Id = 9 } };
        var existing = new List<HnrObligation> { new() { PluginId = "other", ExternalId = "77", TorrentId = 9 } };
        var result = _subject.Match(new HnrRow { ExternalId = "77" }, "iptorrents", torrents, existing);
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.None));
    }

    [Test]
    public void external_id_without_a_torrent_id_does_not_match()
    {
        var torrents = new List<Torrent> { new() { Id = 9 } };
        var existing = new List<HnrObligation> { new() { PluginId = "iptorrents", ExternalId = "77", TorrentId = null } };
        var result = _subject.Match(new HnrRow { ExternalId = "77" }, "iptorrents", torrents, existing);
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.None));
    }

    [Test]
    public void external_id_pointing_at_a_missing_torrent_falls_through_to_the_name()
    {
        var torrents = new List<Torrent> { new() { Id = 2, Name = "Show.S01E01" } };
        var existing = new List<HnrObligation> { new() { PluginId = "iptorrents", ExternalId = "77", TorrentId = 99 } };
        var result = _subject.Match(new HnrRow { ExternalId = "77", Name = "show s01e01" }, "iptorrents", torrents, existing);
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.Name));
        Assert.That(result.Torrent.Id, Is.EqualTo(2));
    }

    [Test]
    public void names_matching_several_torrents_are_ambiguous()
    {
        var torrents = new List<Torrent>
        {
            new() { Id = 1, Name = "Movie.2025.1080p" },
            new() { Id = 2, Name = "movie 2025 1080p" },
            new() { Id = 3, Name = "Unrelated" }
        };
        var result = _subject.Match(new HnrRow { Name = "Movie 2025 1080p" }, "iptorrents", torrents, null);
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.None));
        Assert.That(result.Reason, Is.EqualTo("name-ambiguous"));
    }

    [Test]
    public void torrents_without_a_name_are_ignored_by_the_name_match()
    {
        var torrents = new List<Torrent> { new() { Id = 1, Name = null }, new() { Id = 2, Name = "  " } };
        var result = _subject.Match(new HnrRow { Name = "Something" }, "iptorrents", torrents, null);
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.None));
        Assert.That(result.Reason, Is.EqualTo("no match"));
    }

    [Test]
    public void exact_name_matches_ignoring_case()
    {
        var torrents = new List<Torrent> { new() { Id = 5, Name = "EXACT-Name" } };
        var result = _subject.Match(new HnrRow { Name = "exact-name" }, "iptorrents", torrents, null);
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.Name));
        Assert.That(result.Reason, Is.EqualTo("name-only"));
    }
}
