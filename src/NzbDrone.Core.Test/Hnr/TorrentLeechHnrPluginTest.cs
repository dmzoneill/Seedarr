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
}
