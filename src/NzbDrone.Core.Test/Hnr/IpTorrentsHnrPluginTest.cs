using System;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.Hnr.Plugins;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class IpTorrentsHnrPluginTest
{
    private const string RealPageFixture = """
        <html>
            <a href="/lout.php">Logout</a>
            <a href="/seeding_required.php"><b class="red"> 2 torrents require seeding</b></a>
            <table class=t1>
            <tr>
                <th class=al>Torrent
                <th>Uploaded
                <th>Downloaded
                <th>Gap
                <th>Seeding Time
                <th colspan=2>Zap (Delete 1 Hit & Run)
            <tr id="line7883571">
                <td><a href="/t/7883571">Clayface 2026 1080p REPACK WEB-DL AAC5 1 H 264 (HC-Korean Subs)-DUDU</a>
                <td class=ac><nobr>0.00 kB</nobr>
                <td class=ac><nobr>3.70 GB</nobr>
                <td class=ac><nobr>3.70 GB</nobr>
                <td class="ac tTipWrap">0.3 hours<div class="tTip ttop">10.3 hours ago</div></td>
                <td><form method="post" class="zap" id="7883571" rel="1"><input type=hidden name=t value=7883571><input type=submit value="370.29 Points"></form>
                <td><form method="post" class="zap" id="7883571" rel="0"><input type=hidden name=t value=7883571><input type=submit value="3.70 GB Surplus Credit"></form>
            <tr id="line7883999">
                <td><a href="/t/7883999">Other.Show.S01E01</a>
                <td class=ac><nobr>1.20 GB</nobr>
                <td class=ac><nobr>2.00 GB</nobr>
                <td class=ac><nobr>0.80 GB</nobr>
                <td class="ac tTipWrap">120.0 hours<div class="tTip ttop">2 hours ago</div></td>
                <td><form method="post" class="zap"><input type=hidden name=t value=7883999></form>
                <td></td>
            </table>
            <table class=t1 width="940">
            <tr><td><div align="left"><b style="color:red">This list is just a record we keep to see if you are seeding your torrents correctly.<br>
            The only torrents that will appear in this list are those you are no longer seeding with a ratio below 1:1 <br>
            You can permanently remove any torrent from your list by using one of the following methods:<br>
            &raquo; Seed the torrent for 336 Hours and it will reset and be removed from the log<br>
            &raquo; Continue seeding it until it eventually reaches a ratio of 1:1<br>
            &raquo; Zap it using your bonus points<br>
            </b></div></td></tr>
            </table>
        </html>
        """;

    private const string AlternateFixture = """
        <html>
            <a href="/lout.php">Logout</a>
            <h1>Torrents that require seeding</h1>
            <table id="torrents">
            <thead>
                <tr>
                <th></th>
                <th>Name</th>
                <th>Sort by files</th>
                <th>Sort by size</th>
                <th>Seed Time</th>
                <th>Ratio</th>
                </tr>
            </thead>
            <tbody>
                <tr>
                <td><a href="?72">Movies</a></td>
                <td>
                    <a class="hv" href="/t/111222">Movie.Name.2024.1080p.BluRay</a>
                    <a href="/download.php/111222/Movie.Name.2024.1080p.BluRay.torrent">DL</a>
                    <div class="sub">tags | 3 days ago by user</div>
                </td>
                <td>1</td>
                <td>12.3 GB</td>
                <td>13 days, 4 hours</td>
                <td>0.12</td>
                </tr>
                <tr>
                <td><a href="?5">TV</a></td>
                <td>
                    <a class="hv" href="/t/333444">Show.S01E01.1080p</a>
                </td>
                <td>1</td>
                <td>800 MB</td>
                <td>2d 3h / 14d</td>
                <td>0.00</td>
                </tr>
            </tbody>
            </table>
            <div class="pager">
            <a href="seeding_required.php?p=2">Next &gt;&gt;</a>
            </div>
        </html>
        """;

    private const string ActivePeersFixture = """
        <html>
            <a href="/lout.php">Logout</a>
            <table class="peer-table">
                <thead>
                    <tr><th class="pr-c-torrent">Torrent</th><th>Status</th><th>Uploaded</th><th>Downloaded</th><th>Seeding</th></tr>
                </thead>
                <tbody>
                    <tr>
                        <td class="pr-c-torrent" data-label="Torrent"><a class="pr-name" href="/t/6930129" title="1923 S02 1080p BluRay x264-OFT">1923 S02 1080p BluRay x264-OFT</a> 19.2 GB</td>
                        <td data-label="Status">Seeding</td>
                        <td data-label="Uploaded">-</td>
                        <td data-label="Downloaded">26.4 GB</td>
                        <td data-label="Seeding">13 days<span class="requirement">Requirement met</span></td>
                    </tr>
                    <tr>
                        <td class="pr-c-torrent" data-label="Torrent"><a class="pr-name" href="/t/7925480" title="[Knight-Subs] Bleach Thousand-Year Blood War - E47v2 - THE END 2">[Knight-Subs] Bleach Thousand-Year Blood War - E47v2 - THE END 2</a> 1.51 GB</td>
                        <td data-label="Status">Seeding</td>
                        <td data-label="Uploaded">-</td>
                        <td data-label="Downloaded">2.56 GB</td>
                        <td data-label="Seeding">13 days to go</td>
                    </tr>
                </tbody>
            </table>
        </html>
        """;

    private const string ActivePeersPaginationFixture = """
        <html>
            <nav class="pr-pager" aria-label="Pages">
                <span>1-100 of 753</span>
                <span>Page 1 of 8</span>
                <a href="?p=2" rel="next">Next</a>
                <a href="?p=8">Last</a>
            </nav>
        </html>
        """;

    private sealed class ExposedIpTorrentsPlugin : IpTorrentsHnrPlugin
    {
        public System.Collections.Generic.List<HnrRow> Parse(string html, HnrPluginInstance settings = null, HnrDebugTrace trace = null)
        {
            return ParseRows(html, settings ?? new HnrPluginInstance(), trace ?? new HnrDebugTrace());
        }

        public string NextPage(string html, string currentUrl)
        {
            return GetNextPageUrl(html, currentUrl);
        }

        public static string ExtractDownload(string html, string torrentId)
        {
            return ExtractDownloadUrlFromTorrentPage(html, torrentId);
        }

        public static string BuildUrl(string externalId, string name)
        {
            return BuildDownloadUrl(externalId, name);
        }

        public static System.Collections.Generic.List<HnrCleanupRow> ParseCleanup(string html)
        {
            return ParseCleanupRows(html, new HnrDebugTrace());
        }

        public static int LastActivePage(string html, string baseUrl)
        {
            return ParseLastActivePage(html, new Uri(baseUrl));
        }

        public static string ActivePageUrl(string baseUrl, int page)
        {
            return BuildActivePageUrl(new Uri(baseUrl), page);
        }
    }

    [Test]
    public void parses_active_peers_requirement_markers()
    {
        var rows = ExposedIpTorrentsPlugin.ParseCleanup(ActivePeersFixture);

        Assert.That(rows.Count, Is.EqualTo(2));
        Assert.That(rows[0].ExternalId, Is.EqualTo("6930129"));
        Assert.That(rows[0].Name, Is.EqualTo("1923 S02 1080p BluRay x264-OFT"));
        Assert.That(rows[0].Status, Is.EqualTo("Seeding"));
        Assert.That(rows[0].RequirementMet, Is.True);
        Assert.That(rows[0].RequirementLabel, Is.EqualTo("13 days Requirement met"));
        Assert.That(rows[1].ExternalId, Is.EqualTo("7925480"));
        Assert.That(rows[1].Name, Is.EqualTo("[Knight-Subs] Bleach Thousand-Year Blood War - E47v2 - THE END 2"));
        Assert.That(rows[1].RequirementMet, Is.False);
        Assert.That(rows[1].RequirementLabel, Does.Contain("13 days to go"));
    }

    [Test]
    public void discovers_last_active_peers_page_and_preserves_filters()
    {
        Assert.That(
            ExposedIpTorrentsPlugin.LastActivePage(ActivePeersPaginationFixture, "https://www.iptorrents.com/peers?filter=all"),
            Is.EqualTo(8));

        var pageUrl = ExposedIpTorrentsPlugin.ActivePageUrl("https://www.iptorrents.com/peers?filter=all&p=3", 8);
        Assert.That(pageUrl, Does.Contain("filter=all"));
        Assert.That(pageUrl, Does.Contain("p=8"));
        Assert.That(pageUrl, Does.Not.Contain("p=3"));
    }

    [Test]
    public void parses_real_iptorrents_seeding_required_table()
    {
        var plugin = new ExposedIpTorrentsPlugin();
        var trace = new HnrDebugTrace();
        var rows = plugin.Parse(RealPageFixture, trace: trace);

        Assert.That(rows.Count, Is.EqualTo(2));

        var clayface = rows[0];
        Assert.That(clayface.Name, Does.Contain("Clayface 2026"));
        Assert.That(clayface.ExternalId, Is.EqualTo("7883571"));
        Assert.That(clayface.DetailsUrl, Is.EqualTo("/t/7883571"));
        Assert.That(clayface.CurrentSeedSeconds, Is.EqualTo((long)(0.3 * 3600)));
        Assert.That(clayface.RequiredSeedSeconds, Is.EqualTo(336 * 3600));
        Assert.That(clayface.RemainingSeedSeconds, Is.EqualTo((336 * 3600) - (long)(0.3 * 3600)));
        Assert.That(clayface.Ratio, Is.EqualTo(0).Within(0.001));
        Assert.That(clayface.DownloadedBytes, Is.EqualTo((long)(3.70 * 1024 * 1024 * 1024)));
        Assert.That(
            clayface.DownloadUrl,
            Is.EqualTo("/download.php/7883571/Clayface%202026%201080p%20REPACK%20WEB-DL%20AAC5%201%20H%20264-DUDU.torrent"));
        Assert.That(clayface.ClearanceRule.Mode, Is.EqualTo(HnrClearanceMode.TimeOrRatio));
        Assert.That(clayface.ClearanceRule.RequiredRatio, Is.EqualTo(1.0));
        Assert.That(clayface.LastActionAt, Is.Not.Null);
        Assert.That((DateTime.UtcNow - clayface.LastActionAt.Value).TotalHours, Is.GreaterThan(10).And.LessThan(11));
        Assert.That(trace.Log.Any(l => l.Message.Contains("0.3 hours") && l.Message.Contains("current=")), Is.True);
        Assert.That(trace.Log.Any(l => l.Message.Contains("10.6")), Is.False);

        var other = rows[1];
        Assert.That(other.Name, Does.Contain("Other.Show.S01E01"));
        Assert.That(other.ExternalId, Is.EqualTo("7883999"));
        Assert.That(other.CurrentSeedSeconds, Is.EqualTo(120 * 3600));
        Assert.That(other.RemainingSeedSeconds, Is.EqualTo((336 - 120) * 3600));
        Assert.That(other.Ratio, Is.EqualTo(0.6).Within(0.001));
    }

    [Test]
    public void parses_live_page_inside_layout_table()
    {
        var html = """
            <html>
                <a href="/seeding_required.php"><b class="red"> 1 torrents require seeding</b></a>
                <table id="body"><tr><td align="center">
                <table class=t1><tr><th class=al>Torrent<th>Uploaded<th>Downloaded<th>Gap<th>Seeding Time<th colspan=2>Zap (Delete 1 Hit & Run)<tr id="line7883571"><td><a href="/t/7883571">Clayface 2026 1080p REPACK WEB-DL AAC5 1 H 264 (HC-Korean Subs)-DUDU</a><td class=ac><nobr>0.00 kB</nobr><td class=ac><nobr>3.70 GB</nobr><td class=ac><nobr>3.70 GB</nobr><td class="ac tTipWrap">0.3 hours<div class="tTip ttop">10.3 hours ago</div></td><td><form method="post" class="zap" id="7883571"><input type=hidden name=t value=7883571></form><td></td></table>
                <table class=t1 width="940"><tr><td>This list is just a record we keep to see if you are seeding your torrents correctly. Seed the torrent for 336 Hours.</td></tr></table>
                </td></tr></table>
            </html>
            """;

        var rows = new ExposedIpTorrentsPlugin().Parse(html);
        Assert.That(rows.Count, Is.EqualTo(1));
        Assert.That(rows[0].ExternalId, Is.EqualTo("7883571"));
        Assert.That(rows[0].CurrentSeedSeconds, Is.EqualTo((long)(0.3 * 3600)));
        Assert.That(rows[0].RemainingSeedSeconds, Is.EqualTo((336 * 3600) - (long)(0.3 * 3600)));
    }

    [Test]
    public void parses_seed_time_and_slash_current_required()
    {
        var plugin = new ExposedIpTorrentsPlugin();
        var rows = plugin.Parse(AlternateFixture);

        Assert.That(rows.Count, Is.EqualTo(2));

        var movie = rows[0];
        Assert.That(movie.Name, Does.Contain("Movie.Name.2024.1080p.BluRay"));
        Assert.That(movie.ExternalId, Is.EqualTo("111222"));
        Assert.That(movie.CurrentSeedSeconds, Is.EqualTo((13 * 24 * 3600) + (4 * 3600)));
        Assert.That(movie.RequiredSeedSeconds, Is.EqualTo(336 * 3600));
        Assert.That(movie.RemainingSeedSeconds, Is.EqualTo((336 * 3600) - ((13 * 24 * 3600) + (4 * 3600))));
        Assert.That(movie.Ratio, Is.EqualTo(0.12).Within(0.001));
        Assert.That(movie.DownloadUrl, Does.Contain("/download.php/111222"));

        var show = rows[1];
        Assert.That(show.Name, Does.Contain("Show.S01E01"));
        Assert.That(show.ExternalId, Is.EqualTo("333444"));
        Assert.That(show.CurrentSeedSeconds, Is.EqualTo((2 * 24 * 3600) + (3 * 3600)));
        Assert.That(show.RequiredSeedSeconds, Is.EqualTo(14 * 24 * 3600));
        Assert.That(show.RemainingSeedSeconds, Is.EqualTo((14 * 24 * 3600) - ((2 * 24 * 3600) + (3 * 3600))));
        Assert.That(show.DownloadUrl, Does.Contain("/download.php/333444"));
    }

    [Test]
    public void matches_iptorrents_announce_hosts()
    {
        var plugin = new IpTorrentsHnrPlugin();
        Assert.That(plugin.MatchesHost("https://routing.bgp.technology/announce"), Is.True);
        Assert.That(plugin.MatchesHost("https://ssl.empirehost.me/announce"), Is.True);
        Assert.That(plugin.MatchesHost("https://localhost.stackoverflow.tec/announce"), Is.True);
        Assert.That(plugin.MatchesHost("https://localhost.stackoverflow.tech/announce"), Is.True);
        Assert.That(plugin.MatchesHost("https://www.iptorrents.com/announce"), Is.True);
        Assert.That(plugin.MatchesHost("https://landof.tv/announce"), Is.False);
    }

    [Test]
    public void next_page_follows_ipt_pager()
    {
        var plugin = new ExposedIpTorrentsPlugin();
        var next = plugin.NextPage(AlternateFixture, "https://www.iptorrents.com/seeding_required.php");
        Assert.That(next, Does.Contain("p=2"));
        Assert.That(next, Does.StartWith("https://www.iptorrents.com/"));
    }

    [Test]
    public void login_page_fails_closed()
    {
        var plugin = new ExposedIpTorrentsPlugin();
        var html = """
            <html>
                <h1>Welcome Back</h1>
                <p>Sign in to access your account</p>
                <a href="/signup.php">Create Account</a>
            </html>
            """;

        Assert.That(
            () => plugin.Parse(html),
            Throws.TypeOf<InvalidOperationException>().With.Message.Contains("login page"));
    }

    [Test]
    public void empty_required_list_returns_no_rows()
    {
        var plugin = new ExposedIpTorrentsPlugin();
        var html = """
            <html>
                <a href="/seeding_required.php"><b class="red"> 0 torrents require seeding</b></a>
                <table class=t1 width="940">
                <tr><td>This list is just a record we keep to see if you are seeding your torrents correctly.</td></tr>
                </table>
            </html>
            """;

        Assert.That(plugin.Parse(html), Is.Empty);
    }

    [Test]
    public void torrent_page_download_url_keeps_filename_and_drops_www()
    {
        var html = """
            <html>
                <h1>Clayface 2026</h1>
                <a href="https://iptorrents.com/download.php/7883571/Clayface%202026%201080p%20REPACK%20WEB-DL%20AAC5%201%20H%20264-DUDU.torrent">Download</a>
            </html>
            """;

        var url = ExposedIpTorrentsPlugin.ExtractDownload(html, "7883571");
        Assert.That(
            url,
            Is.EqualTo("/download.php/7883571/Clayface%202026%201080p%20REPACK%20WEB-DL%20AAC5%201%20H%20264-DUDU.torrent"));
    }

    [Test]
    public void crafted_download_url_strips_parenthetical_tags()
    {
        var url = ExposedIpTorrentsPlugin.BuildUrl(
            "7883571",
            "Clayface 2026 1080p REPACK WEB-DL AAC5 1 H 264 (HC-Korean Subs)-DUDU");
        Assert.That(
            url,
            Is.EqualTo("/download.php/7883571/Clayface%202026%201080p%20REPACK%20WEB-DL%20AAC5%201%20H%20264-DUDU.torrent"));
    }

    [Test]
    public void ignores_browse_table_with_seeders_when_hnr_table_is_present()
    {
        var html = """
            <html>
                <a href="/lout.php">Logout</a>
                <table id="torrents">
                <tr><th>Name</th><th>Seeders</th></tr>
                <tr>
                    <td><a href="/t/573">Fullmetal Alchemist 2003 S01E02 MULTI 1080p WEB-DL H264-2B1C</a></td>
                    <td>12</td>
                </tr>
                </table>
                <table class=t1>
                <tr>
                    <th>Torrent</th>
                    <th>Uploaded</th>
                    <th>Downloaded</th>
                    <th>Seeding Time</th>
                </tr>
                <tr id="line7883571">
                    <td><a href="/t/7883571">Clayface 2026 1080p REPACK WEB-DL AAC5 1 H 264-DUDU</a></td>
                    <td>0.00 kB</td>
                    <td>3.70 GB</td>
                    <td class="ac tTipWrap">0.3 hours<div class="tTip ttop">10.3 hours ago</div></td>
                </tr>
                </table>
            </html>
            """;

        var rows = new ExposedIpTorrentsPlugin().Parse(html);
        Assert.That(rows.Count, Is.EqualTo(1));
        Assert.That(rows[0].Name, Does.Contain("Clayface"));
        Assert.That(rows[0].ExternalId, Is.EqualTo("7883571"));
    }

    [Test]
    public void missing_seed_text_uses_default_required_without_a_warning()
    {
        var trace = new HnrDebugTrace();
        var row = ParseSeedRow(string.Empty, trace);

        Assert.That(row.CurrentSeedSeconds, Is.Null);
        Assert.That(row.RequiredSeedSeconds, Is.EqualTo(DefaultRequiredSeconds));
        Assert.That(row.RemainingSeedSeconds, Is.EqualTo(DefaultRequiredSeconds));
        Assert.That(trace.Parse.Warnings, Is.Empty);
    }

    [Test]
    public void disabled_seed_text_warns_and_keeps_default_required()
    {
        var trace = new HnrDebugTrace();
        var row = ParseSeedRow("disabled", trace);

        Assert.That(row.CurrentSeedSeconds, Is.Null);
        Assert.That(row.RequiredSeedSeconds, Is.EqualTo(DefaultRequiredSeconds));
        Assert.That(row.RemainingSeedSeconds, Is.EqualTo(DefaultRequiredSeconds));
        Assert.That(trace.Parse.Warnings, Does.Contain("duration regex miss on cell 'disabled'"));
        Assert.That(trace.Log, Is.Empty);
    }

    [Test]
    public void disabled_remaining_text_warns_when_seed_text_is_missing()
    {
        var trace = new HnrDebugTrace();
        var row = ParseSeedRow(string.Empty, trace, "Remaining", "disabled");

        Assert.That(row.CurrentSeedSeconds, Is.Null);
        Assert.That(row.RequiredSeedSeconds, Is.EqualTo(DefaultRequiredSeconds));
        Assert.That(row.RemainingSeedSeconds, Is.EqualTo(DefaultRequiredSeconds));
        Assert.That(trace.Parse.Warnings, Does.Contain("duration regex miss on cell 'disabled'"));
    }

    [Test]
    public void remaining_duration_sets_current_required_and_remaining()
    {
        var trace = new HnrDebugTrace();
        var row = ParseSeedRow("disabled", trace, "Remaining", "48 hours");
        var remaining = 48 * 3600L;

        Assert.That(row.CurrentSeedSeconds, Is.EqualTo(DefaultRequiredSeconds - remaining));
        Assert.That(row.RequiredSeedSeconds, Is.EqualTo(DefaultRequiredSeconds));
        Assert.That(row.RemainingSeedSeconds, Is.EqualTo(remaining));
        Assert.That(trace.Parse.Warnings, Is.Empty);
        Assert.That(trace.Log.Any(line => line.Message.Contains($"remaining={remaining}")), Is.True);
    }

    [Test]
    public void remaining_current_required_is_used_when_seed_text_does_not_parse()
    {
        var trace = new HnrDebugTrace();
        var row = ParseSeedRow("disabled", trace, "Left", "2d 3h / 14d");
        var current = (2 * 24 * 3600) + (3 * 3600);
        var required = 14 * 24 * 3600;

        Assert.That(row.CurrentSeedSeconds, Is.EqualTo(current));
        Assert.That(row.RequiredSeedSeconds, Is.EqualTo(required));
        Assert.That(row.RemainingSeedSeconds, Is.EqualTo(required - current));
        Assert.That(trace.Log.Any(line => line.Message.Contains("parsed remaining")), Is.True);
    }

    [Test]
    public void seed_current_required_takes_priority_over_remaining_duration()
    {
        var trace = new HnrDebugTrace();
        var row = ParseSeedRow("10 hours / 20 hours", trace, "To Go", "5 days");

        Assert.That(row.CurrentSeedSeconds, Is.EqualTo(10 * 3600));
        Assert.That(row.RequiredSeedSeconds, Is.EqualTo(20 * 3600));
        Assert.That(row.RemainingSeedSeconds, Is.EqualTo(10 * 3600));
        Assert.That(trace.Log.Any(line => line.Message.Contains("parsed seed time")), Is.True);
        Assert.That(trace.Log.Any(line => line.Message.Contains("parsed remaining")), Is.False);
    }

    [Test]
    public void registry_includes_iptorrents_plugin()
    {
        var registry = new HnrPluginRegistry(new IHnrPlugin[] { new BtnHnrPlugin(), new IpTorrentsHnrPlugin() });
        Assert.That(registry.Get("iptorrents"), Is.Not.Null);
        Assert.That(registry.FindByHost("ssl.empirehost.me").Id, Is.EqualTo("iptorrents"));
        Assert.That(registry.FindByHost("routing.bgp.technology").Id, Is.EqualTo("iptorrents"));
        Assert.That(registry.FindByHost("localhost.stackoverflow.tec").Id, Is.EqualTo("iptorrents"));
        Assert.That(registry.FindByHost("localhost.stackoverflow.tech").Id, Is.EqualTo("iptorrents"));
    }

    private const long DefaultRequiredSeconds = IpTorrentsHnrPlugin.DefaultRequiredHours * 3600;
    [Test]
    public void delete_cleared_torrents_is_disabled_by_default()
    {
        var schema = new IpTorrentsHnrPlugin().ExtraSettingsSchema;
        var field = schema.Single(f => f.Key == "deleteClearedTorrents");
        var nameMatch = schema.Single(f => f.Key == "matchByName");

        Assert.That(field.DefaultValue, Is.EqualTo("false"));
        Assert.That(nameMatch.DefaultValue, Is.EqualTo("false"));
    }

    [Test]
    public void coordinator_deletes_only_external_id_matched_requirement_met_torrent_when_enabled()
    {
        var plugin = new CleanupFixturePlugin();
        var registry = Substitute.For<IHnrPluginRegistry>();
        registry.Get("iptorrents").Returns(plugin);
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        var instance = new HnrPluginInstance
        {
            PluginId = "iptorrents",
            ExtraSettingsJson = "{\"deleteClearedTorrents\":\"true\"}"
        };
        instances.GetByPluginId("iptorrents").Returns(instance);
        var obligation = new HnrObligation { PluginId = "iptorrents", ExternalId = "6930129", TorrentId = 42 };
        var obligations = Substitute.For<IHnrObligationRepository>();
        obligations.GetByPluginId("iptorrents").Returns(new List<HnrObligation> { obligation });
        var torrent = new Torrent
        {
            Id = 42,
            Name = "1923 S02 1080p BluRay x264-OFT",
            TrackerUrl = "https://www.iptorrents.com/announce",
            Status = TorrentStatus.Seeding
        };
        var torrentService = Substitute.For<ITorrentService>();
        torrentService.GetAll().Returns(new List<Torrent> { torrent });
        var coordinator = new HnrCoordinator(registry, instances, obligations, new HnrMatcher(), torrentService);

        var result = coordinator.Refresh("iptorrents");

        Assert.That(result.CleanupCandidates, Has.Count.EqualTo(1));
        Assert.That(result.CleanupCandidates[0].Eligible, Is.True);
        Assert.That(result.CleanupCandidates[0].Deleted, Is.True);
        Assert.That(result.CleanupCandidates[0].SeedarrState, Is.EqualTo("deleted"));
        torrentService.Received(1).Delete(42, deleteFiles: false, overrideHnr: true);
    }

    [Test]
    public void coordinator_allows_name_match_when_explicitly_enabled()
    {
        var plugin = new CleanupFixturePlugin();
        var registry = Substitute.For<IHnrPluginRegistry>();
        registry.Get("iptorrents").Returns(plugin);
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        var instance = new HnrPluginInstance
        {
            PluginId = "iptorrents",
            ExtraSettingsJson = "{\"deleteClearedTorrents\":\"true\",\"matchByName\":\"true\"}"
        };
        instances.GetByPluginId("iptorrents").Returns(instance);
        var obligations = Substitute.For<IHnrObligationRepository>();
        obligations.GetByPluginId("iptorrents").Returns(new List<HnrObligation>());
        var torrent = new Torrent
        {
            Id = 43,
            Name = "1923 S02 1080p BluRay x264-OFT",
            TrackerUrl = "https://www.iptorrents.com/announce",
            Status = TorrentStatus.Seeding
        };
        var torrentService = Substitute.For<ITorrentService>();
        torrentService.GetAll().Returns(new List<Torrent> { torrent });
        var coordinator = new HnrCoordinator(registry, instances, obligations, new HnrMatcher(), torrentService);

        var result = coordinator.Refresh("iptorrents");

        Assert.That(result.CleanupCandidates, Has.Count.EqualTo(1));
        Assert.That(result.CleanupCandidates[0].Eligible, Is.True);
        Assert.That(result.CleanupCandidates[0].MatchReason, Is.EqualTo("tracker-name"));
        Assert.That(result.CleanupCandidates[0].Deleted, Is.True);
        torrentService.Received(1).Delete(43, deleteFiles: false, overrideHnr: true);
    }

    [Test]
    public void coordinator_matches_unique_name_when_torrent_tracker_url_is_a_proxy()
    {
        var plugin = new CleanupFixturePlugin();
        var registry = Substitute.For<IHnrPluginRegistry>();
        registry.Get("iptorrents").Returns(plugin);
        var instances = Substitute.For<IHnrPluginInstanceRepository>();
        instances.GetByPluginId("iptorrents").Returns(new HnrPluginInstance
        {
            PluginId = "iptorrents",
            ExtraSettingsJson = "{\"matchByName\":\"true\"}"
        });
        var obligations = Substitute.For<IHnrObligationRepository>();
        obligations.GetByPluginId("iptorrents").Returns(new List<HnrObligation>());
        var torrentService = Substitute.For<ITorrentService>();
        torrentService.GetAll().Returns(new List<Torrent>
        {
            new()
            {
                Id = 44,
                Name = "X-Men Days of Future Past 2014 1080p DSNP WEB-DL DDP 5 1 H 264-PiRaTeS",
                TrackerUrl = "https://routing.bgp.technology/announce",
                Status = TorrentStatus.Seeding
            }
        });
        var coordinator = new HnrCoordinator(registry, instances, obligations, new HnrMatcher(), torrentService);

        var result = coordinator.Refresh("iptorrents");

        Assert.That(result.CleanupCandidates, Has.Count.EqualTo(1));
        Assert.That(result.CleanupCandidates[0].TorrentId, Is.EqualTo(44));
        Assert.That(result.CleanupCandidates[0].MatchReason, Is.EqualTo("name-only"));
        Assert.That(result.CleanupCandidates[0].Eligible, Is.True);
        Assert.That(result.CleanupCandidates[0].Deleted, Is.False);
    }

    private sealed class CleanupFixturePlugin : HnrPluginBase
    {
        public override string Id => "iptorrents";
        public override string DisplayName => "IPTorrents";
        public override IReadOnlyList<string> Hosts => new[] { "iptorrents.com" };
        public override string DefaultHnrUrl => "https://www.iptorrents.com/seeding_required.php";
        public override HnrClearanceRule DefaultClearanceRule => HnrClearanceRule.Time(1);

        public override HnrListResult FetchList(HnrPluginInstance settings, HnrDebugTrace trace)
        {
            return new HnrListResult { Success = true, Rows = new List<HnrRow>() };
        }

        public override HnrCleanupResult FetchCleanupList(HnrPluginInstance settings, HnrDebugTrace trace)
        {
            return new HnrCleanupResult
            {
                Success = true,
                Rows = new List<HnrCleanupRow>
                {
                    new() { ExternalId = "6930129", Name = "1923 S02 1080p BluRay x264-OFT", RequirementMet = true }
                }
            };
        }

        protected override List<HnrRow> ParseRows(string html, HnrPluginInstance settings, HnrDebugTrace trace)
        {
            return new List<HnrRow>();
        }
    }


    private static HnrRow ParseSeedRow(
        string seedText,
        HnrDebugTrace trace,
        string remainingHeader = null,
        string remainingText = null)
    {
        var html = SeedTable(seedText, remainingHeader, remainingText);
        var rows = new ExposedIpTorrentsPlugin().Parse(html, trace: trace);
        Assert.That(rows.Count, Is.EqualTo(1));
        return rows[0];
    }

    private static string SeedTable(string seedText, string remainingHeader, string remainingText)
    {
        var extraHeader = remainingHeader == null ? string.Empty : $"<th>{remainingHeader}</th>";
        var extraCell = remainingText == null ? string.Empty : $"<td>{remainingText}</td>";
        return $"""
            <html>
                <a href="/lout.php">Logout</a>
                <table class="t1">
                <tr>
                    <th>Torrent</th>
                    <th>Seeding Time</th>
                    {extraHeader}
                </tr>
                <tr id="line42">
                    <td><a href="/t/42">Example.Show.S01E01</a></td>
                    <td>{seedText}</td>
                    {extraCell}
                </tr>
                </table>
            </html>
            """;
    }
}
