using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.Hnr.Plugins;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class TorrentLeechHnrPluginTest
{
    private const string Fixture = """
        <html>
            <table id="hit-and-run">
            <tr><th>Torrent</th><th>Seed Time</th><th>Ratio</th></tr>
            <tr>
                <td><a href="/t/12345">Movie.Name.2026.1080p</a><a href="/download/12345/Movie.Name.torrent">DL</a></td>
                <td>9 days / 10 days</td>
                <td>0.42</td>
            </tr>
            <tr>
                <td><a href="/t/67890">Series.S01E01</a></td>
                <td>1.0 days</td>
                <td>1.00</td>
            </tr>
            </table>
            <a rel="next" href="/profile?page=2">Next</a>
        </html>
        """;

    private const string EmptyHnrFixture = """
        <div class="navbar navbar-default tl loggedin"></div>
        <span>You currently have 0 HnR torrents.</span>
        <table id="harsTable">
            <thead><tr><th>Torrent</th><th>Downloaded</th><th>Uploaded</th><th>Ratio</th><th>Seeding Time</th><th></th></tr></thead>
            <tbody></tbody>
        </table>
        """;

    private const string NumericNameHnrFixture = """
        <div class="navbar navbar-default tl loggedin"></div>
        <table id="harsTable">
            <thead><tr><th>Torrent</th><th>Downloaded</th><th>Uploaded</th><th>Ratio</th><th>Seeding Time</th></tr></thead>
            <tbody>
            <tr>
                <td>241918059</td><td>1 KB</td><td>2 KB</td><td>0.89</td><td>16 hrs, 50 mins, 58 secs</td>
            </tr>
            </tbody>
        </table>
        """;

    private const string SeedingFixture = """
        <div class="navbar navbar-default tl loggedin"></div>
        <table id="profile-seedingTable">
            <thead>
                <tr><th>Name</th><th>Size</th><th>Sna</th><th>Dld</th><th>Uld</th><th>Rto</th><th>Ann</th><th>Co</th><th>Act.</th><th>S.T.</th><th>HnR</th><th>Cl.</th></tr>
            </thead>
            <tbody>
            <tr>
                <td data-sort="Example.Movie.2026"><a id="12345" class="torrent_name" href="/torrent/12345">Example.Movie.2026<span class="labelfreeleech">FL</span></a></td>
                <td data-sort="1000">1 KB</td><td>1</td><td title="Downloaded">1 KB</td><td title="Uploaded">2 KB</td>
                <td title="Ratio">2.00</td><td>1</td><td>1</td><td title="Active">Yes</td>
                <td data-sort="864000" title="Seeding Time">10 days, 0 hrs, 0 mins, 0 secs</td>
                <td title="Contained in HitnRUn list">No</td><td>client</td>
            </tr>
            </tbody>
        </table>
        """;

    private sealed class ExposedPlugin : TorrentLeechHnrPlugin
    {
        public List<HnrRow> Parse(string html, HnrPluginInstance settings = null, HnrDebugTrace trace = null)
        {
            return ParseRows(html, settings ?? new HnrPluginInstance(), trace ?? new HnrDebugTrace());
        }

        public string NextPage(string html, string currentUrl)
        {
            return GetNextPageUrl(html, currentUrl);
        }

        public HnrLoginForm LoginForm(HnrPluginInstance settings = null)
        {
            return GetLoginForm(settings ?? new HnrPluginInstance());
        }

        public static List<HnrCleanupRow> ParseSeeding(string html, HnrPluginInstance settings = null, HnrDebugTrace trace = null)
        {
            return ParseSeedingRows(html, settings ?? new HnrPluginInstance(), trace ?? new HnrDebugTrace());
        }
    }

    [Test]
    public void parses_torrentleech_table()
    {
        var trace = new HnrDebugTrace();
        var rows = new ExposedPlugin().Parse(Fixture, trace: trace);

        Assert.That(rows.Count, Is.EqualTo(2));
        Assert.That(rows[0].Name, Is.EqualTo("Movie.Name.2026.1080p"));
        Assert.That(rows[0].ExternalId, Is.EqualTo("12345"));
        Assert.That(rows[0].CurrentSeedSeconds, Is.EqualTo(9 * 24 * 3600));
        Assert.That(rows[0].RequiredSeedSeconds, Is.EqualTo(10 * 24 * 3600));
        Assert.That(rows[0].RemainingSeedSeconds, Is.EqualTo(24 * 3600));
        Assert.That(rows[0].Ratio, Is.EqualTo(0.42).Within(0.001));
        Assert.That(rows[0].DownloadUrl, Does.Contain("/download/12345/"));
        Assert.That(rows[0].ClearanceRule.Mode, Is.EqualTo(HnrClearanceMode.TimeOrRatio));
        Assert.That(trace.Log.Any(line => line.Message.Contains("9 days / 10 days")), Is.True);
    }

    [Test]
    public void matches_torrentleech_hosts_and_pagination()
    {
        var plugin = new TorrentLeechHnrPlugin();

        Assert.That(plugin.MatchesHost("https://tracker.torrentleech.org/announce"), Is.True);
        Assert.That(plugin.MatchesHost("https://example.com/announce"), Is.False);
        Assert.That(new ExposedPlugin().NextPage(Fixture, "https://www.torrentleech.org/profile"),
            Is.EqualTo("https://www.torrentleech.org/profile?page=2"));
    }

    [Test]
    public void uses_torrentleech_username_password_login_form()
    {
        var form = new ExposedPlugin().LoginForm();

        Assert.That(form.Url, Is.EqualTo("https://www.torrentleech.org/user/account/login/"));
        Assert.That(form.UsernameField, Is.EqualTo("username"));
        Assert.That(form.PasswordField, Is.EqualTo("password"));
    }

    [Test]
    public void exposes_cleanup_and_matching_settings()
    {
        var keys = new TorrentLeechHnrPlugin().ExtraSettingsSchema
            .Select(field => field.Key)
            .ToList();

        Assert.That(keys, Does.Contain("deleteClearedTorrents"));
        Assert.That(keys, Does.Contain("matchByExternalId"));
        Assert.That(keys, Does.Contain("matchByInfoHash"));
        Assert.That(keys, Does.Contain("matchByName"));
    }

    [Test]
    public void parses_empty_hnr_page_using_the_tracker_table_contract()
    {
        var rows = new ExposedPlugin().Parse(EmptyHnrFixture);

        Assert.That(rows, Is.Empty);
    }

    [Test]
    public void uses_numeric_torrent_name_as_external_id_when_the_tracker_omits_a_link()
    {
        var rows = new ExposedPlugin().Parse(NumericNameHnrFixture);

        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].Name, Is.EqualTo("241918059"));
        Assert.That(rows[0].ExternalId, Is.EqualTo("241918059"));
    }

    [Test]
    public void parses_seeding_rows_for_cleanup_matching()
    {
        var rows = ExposedPlugin.ParseSeeding(SeedingFixture);

        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].ExternalId, Is.EqualTo("12345"));
        Assert.That(rows[0].Name, Is.EqualTo("Example.Movie.2026"));
        Assert.That(rows[0].CurrentSeedSeconds, Is.EqualTo(864000));
        Assert.That(rows[0].RatioCurrent, Is.EqualTo(2.0).Within(0.001));
        Assert.That(rows[0].RequirementMet, Is.True);
        Assert.That(rows[0].Status, Is.EqualTo("No"));
    }
}
