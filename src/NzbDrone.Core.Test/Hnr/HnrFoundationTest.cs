using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.Hnr.Plugins;
using NzbDrone.Core.MediaEnrichment;
using NzbDrone.Core.Seeding;
using NzbDrone.Core.Tags;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.Trackers;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Core.Configuration;
using Seedarr.Api.V1.Hnr;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class HnrDurationParserTest
{
    [Test]
    public void parses_current_required_hours()
    {
        Assert.That(HnrDurationParser.TryParseCurrentRequired("119 / 120 hours", out var current, out var required), Is.True);
        Assert.That(current, Is.EqualTo(119 * 3600));
        Assert.That(required, Is.EqualTo(120 * 3600));
    }

    [Test]
    public void parses_remaining_weeks_and_days()
    {
        Assert.That(HnrDurationParser.TryParseDuration("8 weeks, 5 days, 4 hours", out var seconds), Is.True);
        Assert.That(seconds, Is.EqualTo((8 * 7 * 24 * 3600) + (5 * 24 * 3600) + (4 * 3600)));
    }

    [Test]
    public void parses_mixed_unit_current_required()
    {
        Assert.That(HnrDurationParser.TryParseCurrentRequired("2d 3h / 14d", out var current, out var required), Is.True);
        Assert.That(current, Is.EqualTo((2 * 24 * 3600) + (3 * 3600)));
        Assert.That(required, Is.EqualTo(14 * 24 * 3600));
    }

    [Test]
    public void parses_decimal_hours()
    {
        Assert.That(HnrDurationParser.TryParseDuration("0.3 hours", out var seconds), Is.True);
        Assert.That(seconds, Is.EqualTo((long)(0.3 * 3600)));
        Assert.That(HnrDurationParser.TryParseLastAction("10.3 hours ago", out var at), Is.True);
        Assert.That((DateTime.UtcNow - at).TotalHours, Is.GreaterThan(10).And.LessThan(11));
    }

    [Test]
    public void parses_last_action_ago()
    {
        Assert.That(HnrDurationParser.TryParseLastAction("1 day 16 hours ago", out var at), Is.True);
        Assert.That((DateTime.UtcNow - at).TotalHours, Is.GreaterThan(39).And.LessThan(42));
    }
}

[TestFixture]
public class HnrHostMatcherTest
{
    [Test]
    public void matches_announce_url_host()
    {
        Assert.That(HnrHostMatcher.Matches("https://tracker.iptorrents.com/announce", new[] { "iptorrents.com" }), Is.True);
    }

    [Test]
    public void rejects_unrelated_host()
    {
        Assert.That(HnrHostMatcher.Matches("https://example.com/announce", new[] { "iptorrents.com" }), Is.False);
    }
}

[TestFixture]
public class HnrRequestSafetyTest
{
    [Test]
    public void allows_a_plugin_allowlisted_host_when_generic_url_validation_rejects_it()
    {
        var plugin = new TrustedHostFixturePlugin();

        Assert.That(plugin.IsRequestAllowed("http://127.0.0.1/peers"), Is.True);
        Assert.That(plugin.IsRequestAllowed("http://192.168.1.1/peers"), Is.False);
    }

    private sealed class TrustedHostFixturePlugin : HnrPluginBase
    {
        public override string Id => "fixture";
        public override string DisplayName => "Fixture";
        public override IReadOnlyList<string> Hosts => new[] { "127.0.0.1" };
        public override string DefaultHnrUrl => "http://127.0.0.1/hnr";
        public override HnrClearanceRule DefaultClearanceRule => HnrClearanceRule.Time(1);

        public bool IsRequestAllowed(string url)
        {
            return IsAllowedRequestUri(new Uri(url));
        }

        protected override List<HnrRow> ParseRows(string html, HnrPluginInstance settings, HnrDebugTrace trace)
        {
            return new List<HnrRow>();
        }
    }
}

[TestFixture]
public class HnrClearanceRuleTest
{
    [Test]
    public void time_rule_is_not_satisfied_while_remaining()
    {
        var rule = HnrClearanceRule.Time(120 * 3600);
        Assert.That(rule.IsSatisfied(3600, 2.0), Is.False);
        Assert.That(rule.IsSatisfied(0, 0), Is.True);
    }

    [Test]
    public void until_absent_never_clears_from_numbers()
    {
        Assert.That(HnrClearanceRule.UntilAbsent().IsSatisfied(0, 10), Is.False);
    }

    [Test]
    public void time_or_ratio_clears_on_either_condition()
    {
        var rule = new HnrClearanceRule { Mode = HnrClearanceMode.TimeOrRatio, RequiredRatio = 1.0 };
        Assert.That(rule.IsSatisfied(3600, 1.0), Is.True);
        Assert.That(rule.IsSatisfied(0, 0), Is.True);
        Assert.That(rule.IsSatisfied(3600, 0.2), Is.False);
    }
}

[TestFixture]
public class HnrMatcherTest
{
    private readonly HnrMatcher _subject = new();

    [Test]
    public void matches_infohash_first()
    {
        var torrents = new List<Torrent> { new() { Id = 7, InfoHash = "ABC", Name = "Other" } };
        var result = _subject.Match(new HnrRow { InfoHash = "abc", Name = "Other" }, "iptorrents", torrents, Array.Empty<HnrObligation>());
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.InfoHash));
        Assert.That(result.Torrent.Id, Is.EqualTo(7));
    }

    [Test]
    public void name_only_is_review_not_auto_add()
    {
        var torrents = new List<Torrent> { new() { Id = 3, Name = "Weapons.2025" } };
        var result = _subject.Match(new HnrRow { Name = "Weapons.2025" }, "movie", torrents, Array.Empty<HnrObligation>());
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.Name));
        Assert.That(result.Reason, Is.EqualTo("name-only"));
    }

    [Test]
    public void missing_row_does_not_match()
    {
        var result = _subject.Match(new HnrRow { Name = "Missing", ExternalId = "99" }, "iptorrents", new List<Torrent>(), Array.Empty<HnrObligation>());
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.None));
    }

    [Test]
    public void matches_names_ignoring_dots_and_punctuation()
    {
        var torrents = new List<Torrent> { new() { Id = 8, Name = "Clayface.2026.1080p.REPACK.WEB-DL.AAC5.1.H.264-DUDU" } };
        var result = _subject.Match(
            new HnrRow { Name = "Clayface 2026 1080p REPACK WEB-DL AAC5 1 H 264-DUDU" },
            "iptorrents",
            torrents,
            Array.Empty<HnrObligation>());
        Assert.That(result.Kind, Is.EqualTo(HnrMatchKind.Name));
        Assert.That(result.Torrent.Id, Is.EqualTo(8));
    }
}

[TestFixture]
public class HnrPolicyGateTest
{
    [Test]
    public void obligated_torrent_cannot_stop_or_delete()
    {
        var repo = Substitute.For<IHnrObligationRepository>();
        repo.GetLockedTorrentIds().Returns(new List<int> { 42 });
        var gate = new HnrPolicyGate(repo);

        Assert.That(gate.IsObligated(42), Is.True);
        Assert.That(gate.CanStop(new Torrent { Id = 42 }), Is.False);
        Assert.That(gate.CanDelete(42), Is.False);
        Assert.That(gate.CanDelete(42, overrideHnr: true), Is.True);
        Assert.That(gate.CanStop(new Torrent { Id = 1 }), Is.True);
    }
}

[TestFixture]
public class HnrStopPolicyIntegrationTest
{
    [Test]
    public void should_stop_skips_obligated_torrent_even_when_ratio_met()
    {
        var config = Substitute.For<IConfigService>();
        var gate = Substitute.For<IHnrPolicyGate>();
        gate.CanStop(Arg.Any<Torrent>()).Returns(false);
        var policy = new StopPolicy(config, new RandomNumberGenerator(1), Substitute.For<ITagService>(), gate);

        var torrent = new Torrent { Id = 9, Ratio = 5, RatioLimit = 1.0 };
        Assert.That(policy.ShouldStop(torrent), Is.False);
    }

    [Test]
    public void select_stopped_skips_obligated_like_force_start()
    {
        var config = Substitute.For<IConfigService>();
        config.UploadStoppedMinPercentage.Returns(100);
        config.UploadStoppedMaxPercentage.Returns(100);
        var gate = Substitute.For<IHnrPolicyGate>();
        gate.CanStop(Arg.Is<Torrent>(t => t.Id == 1)).Returns(false);
        gate.CanStop(Arg.Is<Torrent>(t => t.Id != 1)).Returns(true);

        var policy = new StopPolicy(config, new RandomNumberGenerator(1), null, gate);
        var stopped = policy.SelectStoppedTorrents(new List<Torrent>
        {
            new() { Id = 1 },
            new() { Id = 2 },
            new() { Id = 3 }
        });

        Assert.That(stopped.Contains(0), Is.False);
    }
}

[TestFixture]
public class HtmlTableMapperTest
{
    [Test]
    public void maps_named_columns_from_html_table()
    {
        const string html = """
            <table>
                <thead><tr><th>Name</th><th>Seed Time</th><th>Ratio</th></tr></thead>
                <tbody>
                <tr><td><a href="/torrents.php?id=11">The Paper S01E01</a></td><td>119 / 120 hours</td><td>0.00</td></tr>
                </tbody>
            </table>
            """;

        var mapper = new HtmlTableMapper
        {
            Columns =
            {
                new HtmlTableColumnMap { Field = "name", HeaderContains = "Name" },
                new HtmlTableColumnMap { Field = "seedTime", HeaderContains = "Seed" },
                new HtmlTableColumnMap { Field = "ratio", HeaderContains = "Ratio" }
            }
        };

        var rows = mapper.Map(html);
        Assert.That(rows.Count, Is.EqualTo(1));
        Assert.That(rows[0]["name"], Does.Contain("The Paper"));
        Assert.That(rows[0]["seedTime"], Does.Contain("119"));
        Assert.That(rows[0]["nameUrl"], Does.Contain("id=11"));
    }

    [Test]
    public void maps_gazelle_colhead_and_download_link()
    {
        const string html = """
            <table class="torrent_table">
                <tr class="colhead"><td>Torrent</td><td>Seed Time</td></tr>
                <tr>
                <td>
                    <a href="torrents.php?id=11&amp;torrentid=22">The Paper S01E01</a>
                    <a href="torrents.php?action=download&amp;id=22">DL</a>
                </td>
                <td>119 / 120 hours</td>
                </tr>
            </table>
            """;

        var mapper = new HtmlTableMapper
        {
            Columns =
            {
                new HtmlTableColumnMap { Field = "name", HeaderContains = "Torrent" },
                new HtmlTableColumnMap { Field = "seedTime", HeaderContains = "Seed" }
            }
        };

        var rows = mapper.Map(html);
        Assert.That(rows.Count, Is.EqualTo(1));
        Assert.That(rows[0]["name"], Does.Contain("The Paper"));
        Assert.That(rows[0]["nameUrl"], Does.Contain("torrentid=22"));
        Assert.That(rows[0]["nameDownloadUrl"], Does.Contain("action=download"));
        Assert.That(rows[0]["seedTime"], Does.Contain("119"));
    }
}

[TestFixture]
public class HnrCookieParserTest
{
    [Test]
    public void parses_document_cookie_pairs()
    {
        var cookies = HnrCookieParser.Parse("uid=123; pass=secret; path=/", "iptorrents.com");
        Assert.That(cookies.Count, Is.EqualTo(2));
        Assert.That(cookies[0].Name, Is.EqualTo("uid"));
        Assert.That(cookies[1].Name, Is.EqualTo("pass"));
    }
}

[TestFixture]
public class HnrPluginControllerTest
{
    [Test]
    public void GetAll_returns_empty_catalog_when_no_plugins()
    {
        var registry = Substitute.For<IHnrPluginRegistry>();
        registry.GetAll().Returns(Array.Empty<IHnrPlugin>());
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.All().Returns(Array.Empty<HnrPluginInstance>());
        var coordinator = Substitute.For<IHnrCoordinator>();
        var controller = new HnrPluginController(registry, instances, coordinator);

        var result = controller.GetAll();
        var ok = result.Result as OkObjectResult;
        Assert.That(ok, Is.Not.Null);
        var list = ok.Value as List<HnrPluginCatalogResource>;
        Assert.That(list, Is.Empty);
    }

    [Test]
    public void GetAll_reports_tracker_torrent_total_separately_from_locked_local_count()
    {
        var plugin = Substitute.For<IHnrPlugin>();
        plugin.Id.Returns("iptorrents");
        plugin.DisplayName.Returns("IPTorrents");
        plugin.Hosts.Returns(new[] { "iptorrents.com" });
        plugin.DefaultClearanceRule.Returns(HnrClearanceRule.Time(14 * 24 * 3600));
        plugin.MatchesHost(Arg.Is<string>(url => url != null && url.Contains("iptorrents", StringComparison.OrdinalIgnoreCase)))
            .Returns(true);

        var registry = Substitute.For<IHnrPluginRegistry>();
        registry.GetAll().Returns(new[] { plugin });
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.All().Returns(new[] { new HnrPluginInstance { PluginId = "iptorrents", Enabled = true } });

        var coordinator = Substitute.For<IHnrCoordinator>();
        coordinator.GetQueue().Returns(new List<HnrObligation>
        {
            new()
            {
                PluginId = "iptorrents",
                TorrentId = 1,
                StateEnum = HnrObligationState.Obligated
            }
        });

        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent>
        {
            new() { Id = 1, TrackerUrl = "https://iptorrents.com/announce" },
            new() { Id = 2, TrackerUrl = "https://iptorrents.com/announce" },
            new() { Id = 3, TrackerUrl = "https://other.example/announce" }
        });

        var trackerEntries = Substitute.For<ITrackerEntryService>();
        trackerEntries.All().Returns(new List<TrackerEntry>());

        var controller = new HnrPluginController(
            registry,
            instances,
            coordinator,
            torrents: torrents,
            trackerEntries: trackerEntries);

        var result = controller.GetAll();
        var ok = result.Result as OkObjectResult;
        var catalog = (ok?.Value as List<HnrPluginCatalogResource>)?.Single();

        Assert.That(catalog.Stats.QueueCount, Is.EqualTo(2));
        Assert.That(catalog.Stats.TrackerTorrentCount, Is.EqualTo(2));
        Assert.That(catalog.Stats.ObligatedCount, Is.EqualTo(1));
    }

    [Test]
    public void ActiveQueue_reconciles_unique_name_matches_with_local_torrents()
    {
        var plugin = Substitute.For<IHnrPlugin>();
        plugin.Id.Returns("iptorrents");
        plugin.DisplayName.Returns("IPTorrents");
        plugin.Hosts.Returns(new[] { "iptorrents.com" });
        plugin.DefaultClearanceRule.Returns(HnrClearanceRule.TimeOrRatio(14 * 24 * 3600, 1.5));
        var registry = Substitute.For<IHnrPluginRegistry>();
        registry.GetAll().Returns(new[] { plugin });

        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("iptorrents").Returns(new HnrPluginInstance { PluginId = "iptorrents" });

        var coordinator = Substitute.For<IHnrCoordinator>();
        coordinator.GetQueue().Returns(new List<HnrObligation>());
        coordinator.GetLastPoll("iptorrents").Returns(new HnrPollResult
        {
            PluginId = "iptorrents",
            Cleanup = new HnrCleanupResult
            {
                Success = true,
                Rows = new List<HnrCleanupRow>
                {
                    new()
                    {
                        ExternalId = "6474589",
                        Name = "X-Men Days of Future Past 2014 1080p DSNP WEB-DL DDP 5 1 H 264-PiRaTeS",
                        RequirementLabel = "8 days to go",
                        CurrentSeedSeconds = 6 * 24 * 3600,
                        RequiredSeedSeconds = 14 * 24 * 3600,
                        RemainingSeedSeconds = 8 * 24 * 3600,
                        RatioCurrent = 1.2,
                        RatioTarget = 1.5
                    }
                }
            }
        });

        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent>
        {
            new()
            {
                Id = 8849,
                Name = "X-Men Days of Future Past 2014 1080p DSNP WEB-DL DDP 5 1 H 264-PiRaTeS",
                TrackerUrl = "https://routing.bgp.technology/announce",
                Status = TorrentStatus.Seeding
            }
        });

        var controller = new HnrPluginController(registry, instances, coordinator, torrents: torrents);
        var result = controller.ActiveQueue();
        var ok = result.Result as OkObjectResult;
        var items = ok?.Value as List<HnrActiveQueueItemResource>;

        Assert.That(items, Has.Count.EqualTo(1));
        Assert.That(items[0].TorrentId, Is.EqualTo(8849));
        Assert.That(items[0].LocalState, Is.EqualTo("needs review"));
        Assert.That(items[0].MatchReason, Is.EqualTo("name-only"));
        Assert.That(items[0].CurrentSeedSeconds, Is.EqualTo(6 * 24 * 3600));
        Assert.That(items[0].RequiredSeedSeconds, Is.EqualTo(14 * 24 * 3600));
        Assert.That(items[0].RemainingSeedSeconds, Is.EqualTo(8 * 24 * 3600));
        Assert.That(items[0].RatioCurrent, Is.EqualTo(1.2));
        Assert.That(items[0].RatioTarget, Is.EqualTo(1.5));
    }

    [Test]
    public void ActiveQueue_does_not_expose_stale_local_torrent_as_cleanup_target()
    {
        var plugin = Substitute.For<IHnrPlugin>();
        plugin.Id.Returns("iptorrents");
        plugin.DisplayName.Returns("IPTorrents");
        plugin.Hosts.Returns(new[] { "iptorrents.com" });
        plugin.DefaultClearanceRule.Returns(HnrClearanceRule.Time(14 * 24 * 3600));
        var registry = Substitute.For<IHnrPluginRegistry>();
        registry.GetAll().Returns(new[] { plugin });

        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("iptorrents").Returns(new HnrPluginInstance { PluginId = "iptorrents" });

        var coordinator = Substitute.For<IHnrCoordinator>();
        coordinator.GetQueue().Returns(new List<HnrObligation>
        {
            new()
            {
                Id = 22,
                PluginId = "iptorrents",
                ExternalId = "stale-22",
                TorrentId = 8262,
                StateEnum = HnrObligationState.CleanupPending
            }
        });
        coordinator.GetLastPoll("iptorrents").Returns(new HnrPollResult
        {
            PluginId = "iptorrents",
            Trace = new HnrDebugTrace { FinishedAt = DateTime.UtcNow },
            Cleanup = new HnrCleanupResult
            {
                Success = true,
                Rows = new List<HnrCleanupRow>
                {
                    new() { ExternalId = "stale-22", Name = "Removed release", RequirementMet = true }
                }
            },
            CleanupCandidates = new List<HnrCleanupCandidateResource>
            {
                new()
                {
                    Row = new HnrCleanupRow { ExternalId = "stale-22", Name = "Removed release", RequirementMet = true },
                    TorrentId = 8262,
                    Eligible = true,
                    SafetyEligible = true,
                    SnapshotComplete = true,
                    SnapshotAt = DateTime.UtcNow
                }
            }
        });

        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent>());
        var controller = new HnrPluginController(registry, instances, coordinator, torrents: torrents);

        var result = controller.ActiveQueue();
        var ok = result.Result as OkObjectResult;
        var items = ok?.Value as List<HnrActiveQueueItemResource>;

        Assert.That(items, Has.Count.EqualTo(1));
        Assert.That(items[0].TorrentId, Is.Null);
        Assert.That(items[0].LocalState, Is.EqualTo("missing"));
        Assert.That(items[0].CleanupEligible, Is.False);
        Assert.That(items[0].SafetyEligible, Is.False);
        Assert.That(items[0].BlockedReason, Does.Contain("no longer present"));
    }

    [Test]
    public void ActiveQueue_does_not_expose_hnr_locked_torrent_as_cleanup_target()
    {
        var plugin = Substitute.For<IHnrPlugin>();
        plugin.Id.Returns("iptorrents");
        plugin.DisplayName.Returns("IPTorrents");
        plugin.Hosts.Returns(new[] { "iptorrents.com" });
        plugin.DefaultClearanceRule.Returns(HnrClearanceRule.Time(14 * 24 * 3600));
        var registry = Substitute.For<IHnrPluginRegistry>();
        registry.GetAll().Returns(new[] { plugin });

        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("iptorrents").Returns(new HnrPluginInstance { PluginId = "iptorrents" });

        var coordinator = Substitute.For<IHnrCoordinator>();
        coordinator.GetQueue().Returns(new List<HnrObligation>());
        coordinator.GetLastPoll("iptorrents").Returns(new HnrPollResult
        {
            PluginId = "iptorrents",
            Trace = new HnrDebugTrace { FinishedAt = DateTime.UtcNow },
            Cleanup = new HnrCleanupResult
            {
                Success = true,
                Rows = new List<HnrCleanupRow>
                {
                    new() { ExternalId = "locked-22", Name = "Locked release", RequirementMet = true }
                }
            },
            CleanupCandidates = new List<HnrCleanupCandidateResource>
            {
                new()
                {
                    Row = new HnrCleanupRow { ExternalId = "locked-22", Name = "Locked release", RequirementMet = true },
                    TorrentId = 22,
                    Eligible = true,
                    SafetyEligible = true,
                    SnapshotComplete = true,
                    SnapshotAt = DateTime.UtcNow
                }
            }
        });

        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent> { new() { Id = 22, Name = "Locked release" } });
        var policyGate = Substitute.For<IHnrPolicyGate>();
        policyGate.CanDelete(22).Returns(false);
        var controller = new HnrPluginController(
            registry,
            instances,
            coordinator,
            torrents: torrents,
            hnrPolicyGate: policyGate);

        var result = controller.ActiveQueue();
        var ok = result.Result as OkObjectResult;
        var items = ok?.Value as List<HnrActiveQueueItemResource>;

        Assert.That(items, Has.Count.EqualTo(1));
        Assert.That(items[0].TorrentId, Is.EqualTo(22));
        Assert.That(items[0].CleanupEligible, Is.False);
        Assert.That(items[0].SafetyEligible, Is.False);
        Assert.That(items[0].BlockedReason, Does.Contain("locked"));
    }

    [Test]
    public void Save_refreshes_when_plugin_is_enabled_with_cookie()
    {
        var plugin = Substitute.For<IHnrPlugin>();
        plugin.Id.Returns("iptorrents");
        plugin.DisplayName.Returns("IPTorrents");
        plugin.Hosts.Returns(new[] { "ssl.empirehost.me" });
        plugin.DefaultHnrUrl.Returns("https://www.iptorrents.com/seeding_required.php");
        plugin.ExtraSettingsSchema.Returns(Array.Empty<HnrSettingsField>());
        plugin.ListColumns.Returns(Array.Empty<HnrListColumn>());
        var registry = Substitute.For<IHnrPluginRegistry>();
        registry.Get("iptorrents").Returns(plugin);
        var stored = new HnrPluginInstance { Id = 1, PluginId = "iptorrents" };
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("iptorrents").Returns(stored, stored);
        instances.Update(Arg.Any<HnrPluginInstance>()).Returns(ci => ci.Arg<HnrPluginInstance>());
        var coordinator = Substitute.For<IHnrCoordinator>();
        coordinator.Refresh("iptorrents").Returns(new HnrPollResult { PluginId = "iptorrents", Applied = true });
        var controller = new HnrPluginController(registry, instances, coordinator);

        var result = controller.Save("iptorrents", new HnrPluginSettingsResource
        {
            Enabled = true,
            Cookie = "uid=1; pass=secret",
            PollIntervalMinutes = 45,
            AutoAddTorrent = true
        });

        coordinator.Received().Refresh("iptorrents");
        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
    }
}

[TestFixture]
public class HnrCoordinatorTest
{
    private class FakePlugin : IHnrPlugin
    {
        public string Id => "fake";
        public string DisplayName => "Fake";
        public IReadOnlyList<string> Hosts => new[] { "fake.example" };
        public string DefaultHnrUrl => "https://example.com/hnr";
        public string SiteUrl => "https://example.com";
        public HnrClearanceRule DefaultClearanceRule => HnrClearanceRule.Time(3600);
        public IReadOnlyList<HnrSettingsField> ExtraSettingsSchema => Array.Empty<HnrSettingsField>();
        public IReadOnlyList<HnrListColumn> ListColumns => new[] { HnrListColumn.From("name", "Name") };
        public bool MatchesHost(string announceHostOrUrl) => true;
        public HnrSessionResult EnsureSession(HnrPluginInstance settings, HnrDebugTrace trace) => new() { Success = true };
        public List<HnrRow> Rows { get; } =
        [
            new() { ExternalId = "1", Name = "One", InfoHash = "AAA", RemainingSeedSeconds = 60 }
        ];

        public HnrListResult FetchList(HnrPluginInstance settings, HnrDebugTrace trace)
        {
            return new HnrListResult
            {
                Success = true,
                Rows = Rows,
                DefaultClearanceRule = DefaultClearanceRule
            };
        }

        public HnrListResult ParseHtml(string html, HnrPluginInstance settings, HnrDebugTrace trace)
        {
            return FetchList(settings, trace);
        }

        public byte[] DownloadTorrent(HnrPluginInstance settings, HnrRow row, HnrDebugTrace trace) => null;
    }

    [Test]
    public void test_does_not_write_obligations()
    {
        var plugin = new FakePlugin();
        var registry = new HnrPluginRegistry(new[] { plugin });
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("fake").Returns(new HnrPluginInstance { Id = 1, PluginId = "fake", Enabled = true });
        var obligations = Substitute.For<IHnrObligationRepository>();
        obligations.GetByPluginId("fake").Returns(new List<HnrObligation>());
        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent> { new() { Id = 5, InfoHash = "AAA", Name = "One" } });

        var coordinator = new HnrCoordinator(registry, instances, obligations, new HnrMatcher(), torrents);
        var result = coordinator.Test("fake");

        Assert.That(result.Applied, Is.False);
        Assert.That(result.Rows.Count, Is.EqualTo(1));
        obligations.DidNotReceive().Insert(Arg.Any<HnrObligation>());
    }

    [Test]
    public void refresh_locks_matched_torrent()
    {
        var plugin = new FakePlugin();
        var registry = new HnrPluginRegistry(new[] { plugin });
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("fake").Returns(new HnrPluginInstance { Id = 1, PluginId = "fake", Enabled = true });
        var obligations = Substitute.For<IHnrObligationRepository>();
        obligations.GetByPluginId("fake").Returns(new List<HnrObligation>());
        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent> { new() { Id = 5, InfoHash = "AAA", Name = "One", Status = TorrentStatus.Seeding } });

        var coordinator = new HnrCoordinator(registry, instances, obligations, new HnrMatcher(), torrents);
        var result = coordinator.Refresh("fake");

        Assert.That(result.Applied, Is.True);
        obligations.Received().Insert(Arg.Is<HnrObligation>(o => o.TorrentId == 5 && o.StateEnum == HnrObligationState.Obligated));
    }

    [Test]
    public void refresh_queues_missing_rows_when_torrent_is_not_in_library()
    {
        var plugin = new FakePlugin();
        plugin.Rows[0].InfoHash = null;
        var registry = new HnrPluginRegistry(new[] { plugin });
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("fake").Returns(new HnrPluginInstance { Id = 1, PluginId = "fake", Enabled = true, AutoAddTorrent = false });
        var obligations = Substitute.For<IHnrObligationRepository>();
        obligations.GetByPluginId("fake").Returns(new List<HnrObligation>());
        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent>());

        var coordinator = new HnrCoordinator(registry, instances, obligations, new HnrMatcher(), torrents);
        var result = coordinator.Refresh("fake");

        Assert.That(result.Applied, Is.True);
        Assert.That(result.Rows[0].SeedarrState, Is.EqualTo("missing"));
        obligations.Received().Insert(Arg.Is<HnrObligation>(o => o.StateEnum == HnrObligationState.Missing && o.Name == "One"));
    }

    [Test]
    public void refresh_releases_rows_absent_from_successful_scrape()
    {
        var plugin = new FakePlugin();
        var registry = new HnrPluginRegistry(new[] { plugin });
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("fake").Returns(new HnrPluginInstance { Id = 1, PluginId = "fake", Enabled = true });
        var obligations = Substitute.For<IHnrObligationRepository>();
        HnrObligation stored = null;
        obligations.Insert(Arg.Do<HnrObligation>(o => stored = o));
        obligations.GetByPluginAndExternalId("fake", "1").Returns(_ => stored);
        obligations.GetByPluginId("fake").Returns(_ => stored == null ? new List<HnrObligation>() : new List<HnrObligation> { stored });
        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent> { new() { Id = 5, InfoHash = "AAA", Name = "One", Status = TorrentStatus.Seeding } });

        var coordinator = new HnrCoordinator(registry, instances, obligations, new HnrMatcher(), torrents);
        coordinator.Refresh("fake");
        plugin.Rows.Clear();
        coordinator.Refresh("fake");

        obligations.Received().Update(Arg.Is<HnrObligation>(o => o.StateEnum == HnrObligationState.Released));
    }

    [Test]
    public void refresh_releases_idless_rows_absent_from_successful_scrape()
    {
        var plugin = new FakePlugin();
        plugin.Rows[0].ExternalId = null;
        var registry = new HnrPluginRegistry(new[] { plugin });
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("fake").Returns(new HnrPluginInstance { Id = 1, PluginId = "fake", Enabled = true });
        var obligations = Substitute.For<IHnrObligationRepository>();
        HnrObligation stored = null;
        obligations.Insert(Arg.Do<HnrObligation>(o => stored = o));
        obligations.GetByPluginId("fake").Returns(_ => stored == null ? new List<HnrObligation>() : new List<HnrObligation> { stored });
        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent> { new() { Id = 5, InfoHash = "AAA", Name = "One", Status = TorrentStatus.Seeding } });

        var coordinator = new HnrCoordinator(registry, instances, obligations, new HnrMatcher(), torrents);
        coordinator.Refresh("fake");
        plugin.Rows.Clear();
        coordinator.Refresh("fake");

        obligations.Received().Update(Arg.Is<HnrObligation>(o => o.StateEnum == HnrObligationState.Released));
    }

    [Test]
    public void refresh_does_not_reuse_another_plugins_obligation()
    {
        var plugin = new FakePlugin();
        var registry = new HnrPluginRegistry(new[] { plugin });
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("fake").Returns(new HnrPluginInstance { Id = 1, PluginId = "fake", Enabled = true });
        var obligations = Substitute.For<IHnrObligationRepository>();
        obligations.GetByPluginId("fake").Returns(new List<HnrObligation>());
        obligations.GetByPluginAndTorrentId("fake", 5).Returns((HnrObligation)null);
        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent> { new() { Id = 5, InfoHash = "AAA", Name = "One", Status = TorrentStatus.Seeding } });

        var coordinator = new HnrCoordinator(registry, instances, obligations, new HnrMatcher(), torrents);
        coordinator.Refresh("fake");

        obligations.Received().Insert(Arg.Is<HnrObligation>(o => o.PluginId == "fake" && o.TorrentId == 5));
        obligations.DidNotReceive().Update(Arg.Any<HnrObligation>());
    }

    [Test]
    public void refresh_force_announces_seeding_obligated_torrent()
    {
        var plugin = new FakePlugin();
        var registry = new HnrPluginRegistry(new[] { plugin });
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("fake").Returns(new HnrPluginInstance { Id = 1, PluginId = "fake", Enabled = true });
        var obligations = Substitute.For<IHnrObligationRepository>();
        obligations.GetByPluginId("fake").Returns(new List<HnrObligation>());
        var torrents = Substitute.For<ITorrentService>();
        torrents.GetAll().Returns(new List<Torrent>
        {
            new() { Id = 5, InfoHash = "AAA", Name = "One", Status = TorrentStatus.Seeding, Progress = 1 }
        });
        var announce = Substitute.For<ITrackerAnnounceService>();
        announce.AnnounceTorrent(Arg.Any<Torrent>(), Arg.Any<bool>(), Arg.Any<AnnounceEvent>())
            .Returns(new List<TrackerAnnounceResult>
            {
                new() { Success = true, Url = "https://ssl.empirehost.me/announce" }
            });

        var coordinator = new HnrCoordinator(
            registry,
            instances,
            obligations,
            new HnrMatcher(),
            torrents,
            trackerAnnounceService: announce);
        coordinator.Refresh("fake");

        announce.Received().AnnounceTorrent(
            Arg.Is<Torrent>(t => t.Id == 5),
            true,
            Arg.Any<AnnounceEvent>());
        Assert.That(coordinator.GetLastTrace("fake").Log.Any(l => l.Message.Contains("Forced tracker announce")), Is.True);
    }
}

[TestFixture]
public class HnrSecretMaskerTest
{
    [Test]
    public void redacts_assignment_values_without_leaving_the_secret()
    {
        var redacted = HnrSecretMasker.Redact("uid=123; pass=secret");
        Assert.That(redacted, Does.Contain("pass=********"));
        Assert.That(redacted, Does.Not.Contain("secret"));
        Assert.That(redacted, Does.Not.Contain("123"));
    }

    [Test]
    public void redacts_torrent_pass_and_authkey()
    {
        var redacted = HnrSecretMasker.Redact("torrents.php?action=download&id=222&authkey=secretkey&torrent_pass=pass123");
        Assert.That(redacted, Does.Contain("authkey=********"));
        Assert.That(redacted, Does.Contain("torrent_pass=********"));
        Assert.That(redacted, Does.Not.Contain("secretkey"));
        Assert.That(redacted, Does.Not.Contain("pass123"));
    }
}

[TestFixture]
public class HnrSiteUrlTest
{
    [Test]
    public void iptorrents_exposes_site_origin()
    {
        Assert.That(new IpTorrentsHnrPlugin().SiteUrl, Is.EqualTo("https://www.iptorrents.com"));
        Assert.That(HnrSiteUrl.FaviconApiPath("iptorrents"), Is.EqualTo("/api/v1/hnr/plugins/iptorrents/favicon"));
    }
}

[TestFixture]
public class HnrFaviconServiceTest
{
    private sealed class StubDownloader : IHnrFaviconDownloader
    {
        public Dictionary<string, (byte[] Bytes, string Type)> Responses { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool TryDownload(Uri url, out byte[] bytes, out string contentType)
        {
            if (Responses.TryGetValue(url.ToString(), out var found))
            {
                bytes = found.Bytes;
                contentType = found.Type;
                return true;
            }

            bytes = null;
            contentType = null;
            return false;
        }
    }

    [Test]
    public void sniffs_png_and_rejects_html()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Assert.That(HnrFaviconService.TryAccept(png, "application/octet-stream", out var accepted), Is.True);
        Assert.That(accepted.ContentType, Is.EqualTo("image/png"));
        Assert.That(HnrFaviconService.TryAccept(System.Text.Encoding.UTF8.GetBytes("<html></html>"), "text/html", out _), Is.False);
    }

    [Test]
    public void allows_same_site_and_google_favicon_hosts_only()
    {
        var origin = new Uri("https://www.iptorrents.com");
        Assert.That(HnrFaviconService.IsAllowedFaviconUrl(new Uri("https://www.iptorrents.com/favicon.ico"), origin), Is.True);
        Assert.That(HnrFaviconService.IsAllowedFaviconUrl(new Uri("https://www.google.com/s2/favicons?domain=iptorrents.com&sz=64"), origin), Is.True);
        Assert.That(HnrFaviconService.IsAllowedFaviconUrl(new Uri("https://evil.example/favicon.ico"), origin), Is.False);
    }

    [Test]
    public void caches_downloaded_favicon_bytes()
    {
        var temp = Path.Combine(Path.GetTempPath(), "seedarr-hnr-favicon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var plugin = new IpTorrentsHnrPlugin();
            var registry = new HnrPluginRegistry(new IHnrPlugin[] { plugin });
            var folders = Substitute.For<IAppFolderInfo>();
            folders.AppDataFolder.Returns(temp);
            var downloader = new StubDownloader();
            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00 };
            downloader.Responses["https://www.iptorrents.com/favicon.ico"] = (png, "image/png");
            var service = new HnrFaviconService(registry, folders, downloader);

            var first = service.GetOrFetch("iptorrents");
            Assert.That(first?.ContentType, Is.EqualTo("image/png"));
            downloader.Responses.Clear();
            var cached = service.GetOrFetch("iptorrents");
            Assert.That(cached?.Bytes, Is.EqualTo(png));
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }
}

[TestFixture]
public class HnrQueueResourceTest
{
    [Test]
    public void catalog_includes_stats_and_queue_includes_metadata()
    {
        var plugin = Substitute.For<IHnrPlugin>();
        plugin.Id.Returns("iptorrents");
        plugin.DisplayName.Returns("IPTorrents");
        plugin.Hosts.Returns(new[] { "ssl.empirehost.me" });
        plugin.DefaultHnrUrl.Returns("https://www.iptorrents.com/seeding_required.php");
        plugin.SiteUrl.Returns("https://www.iptorrents.com");
        plugin.DefaultClearanceRule.Returns(HnrClearanceRule.TimeOrRatio(336 * 3600, 1.0));
        plugin.ExtraSettingsSchema.Returns(Array.Empty<HnrSettingsField>());
        plugin.ListColumns.Returns(Array.Empty<HnrListColumn>());
        plugin.MatchesHost(Arg.Is<string>(url => url != null && url.Contains("empirehost", StringComparison.OrdinalIgnoreCase)))
            .Returns(true);
        var registry = Substitute.For<IHnrPluginRegistry>();
        registry.GetAll().Returns(new[] { plugin });
        registry.Get("iptorrents").Returns(plugin);
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.All().Returns(new[]
        {
            new HnrPluginInstance { PluginId = "iptorrents", Enabled = true, LastRowCount = 1, LastHealth = "ok", Cookie = "uid=1" }
        });
        var coordinator = Substitute.For<IHnrCoordinator>();
        coordinator.GetPluginDisplayName("iptorrents").Returns("IPTorrents");
        coordinator.GetQueue().Returns(new List<HnrObligation>
        {
            new()
            {
                Id = 9,
                PluginId = "iptorrents",
                Name = "Clayface 2026",
                TorrentId = 4,
                RemainingSeedSeconds = 3600,
                RequiredSeedSeconds = 336 * 3600,
                StateEnum = HnrObligationState.Obligated
            }
        });
        var torrents = Substitute.For<ITorrentService>();
        var clayface = new Torrent
        {
            Id = 4,
            Name = "Clayface 2026",
            Category = "Movies",
            TotalSize = 1234,
            Ratio = 0.2,
            Status = TorrentStatus.Seeding,
            TrackerUrl = "https://ssl.empirehost.me/announce"
        };
        torrents.Get(4).Returns(clayface);
        torrents.GetAll().Returns(new List<Torrent> { clayface });
        var media = Substitute.For<IMediaEnrichmentService>();
        media.GetMetadata(4).Returns(new TorrentMediaMetadata { TorrentId = 4, Title = "Clayface", Year = 2026, PosterUrl = "https://example.com/poster.jpg", Overview = "A movie." });
        var controller = new HnrPluginController(registry, instances, coordinator, torrents: torrents, media: media);

        var catalog = (controller.GetAll().Result as OkObjectResult)?.Value as List<HnrPluginCatalogResource>;
        Assert.That(catalog, Is.Not.Null);
        Assert.That(catalog[0].FaviconUrl, Does.Contain("/hnr/plugins/iptorrents/favicon"));
        Assert.That(catalog[0].Stats.ObligatedCount, Is.EqualTo(1));
        Assert.That(catalog[0].Stats.QueueCount, Is.EqualTo(1));
        Assert.That(catalog[0].Stats.TrackerTorrentCount, Is.EqualTo(1));

        var queue = (controller.Queue().Result as OkObjectResult)?.Value as List<HnrQueueItemResource>;
        Assert.That(queue, Is.Not.Null);
        Assert.That(queue[0].MediaTitle, Is.EqualTo("Clayface"));
        Assert.That(queue[0].Year, Is.EqualTo(2026));
        Assert.That(queue[0].PosterUrl, Is.EqualTo("https://example.com/poster.jpg"));
        Assert.That(queue[0].Category, Is.EqualTo("Movies"));
        Assert.That(queue[0].PluginDisplayName, Is.EqualTo("IPTorrents"));
    }
}
