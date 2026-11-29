using System.Linq;
using NUnit.Framework;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.Hnr.Plugins;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class BtnHnrPluginTest
{
    private const string Fixture = """
        <html>
          <h2>Hit and Runs</h2>
          <p>50 torrents</p>
          <table class="torrent_table">
            <tr class="colhead">
              <td>Torrent</td>
              <td>Seed Time</td>
              <td>Downloaded</td>
              <td>Uploaded</td>
              <td>Ratio</td>
            </tr>
            <tr class="row">
              <td>
                <a href="torrents.php?id=111&amp;torrentid=222">The Paper S01E01</a>
                [<a href="torrents.php?action=download&amp;id=222&amp;authkey=secretkey&amp;torrent_pass=pass123">DL</a>]
              </td>
              <td>119 / 120 hours</td>
              <td>1.10 GB</td>
              <td>0 B</td>
              <td>0.00</td>
            </tr>
            <tr class="row">
              <td>
                <a href="torrents.php?id=333&amp;torrentid=444">Zero Seed Show S01E02</a>
              </td>
              <td>0 / 120 hours</td>
              <td>800 MB</td>
              <td>0 B</td>
              <td>0.00</td>
            </tr>
          </table>
          <div class="linkbox">
            <a href="user.php?action=hnr&amp;page=2">Next &gt;&gt;</a>
          </div>
        </html>
        """;

    private sealed class ExposedBtnPlugin : BtnHnrPlugin
    {
        public System.Collections.Generic.List<HnrRow> Parse(string html, HnrPluginInstance settings = null, HnrDebugTrace trace = null)
        {
            return ParseRows(html, settings ?? new HnrPluginInstance(), trace ?? new HnrDebugTrace());
        }

        public string NextPage(string html, string currentUrl)
        {
            return GetNextPageUrl(html, currentUrl);
        }
    }

    [Test]
    public void parses_btn_hit_and_runs_table()
    {
        var plugin = new ExposedBtnPlugin();
        var trace = new HnrDebugTrace();
        var rows = plugin.Parse(Fixture, trace: trace);

        Assert.That(rows.Count, Is.EqualTo(2));

        var paper = rows[0];
        Assert.That(paper.Name, Does.Contain("The Paper S01E01"));
        Assert.That(paper.ExternalId, Is.EqualTo("222"));
        Assert.That(paper.CurrentSeedSeconds, Is.EqualTo(119 * 3600));
        Assert.That(paper.RequiredSeedSeconds, Is.EqualTo(120 * 3600));
        Assert.That(paper.RemainingSeedSeconds, Is.EqualTo(3600));
        Assert.That(paper.Ratio, Is.EqualTo(0.00).Within(0.001));
        Assert.That(paper.DownloadUrl, Does.Contain("action=download"));
        Assert.That(paper.DownloadUrl, Does.Contain("id=222"));
        Assert.That(paper.ClearanceRule.Mode, Is.EqualTo(HnrClearanceMode.Time));
        Assert.That(trace.Log.Any(l => l.Message.Contains("119 / 120 hours")), Is.True);

        var zero = rows[1];
        Assert.That(zero.Name, Does.Contain("Zero Seed Show"));
        Assert.That(zero.ExternalId, Is.EqualTo("444"));
        Assert.That(zero.CurrentSeedSeconds, Is.EqualTo(0));
        Assert.That(zero.RemainingSeedSeconds, Is.EqualTo(120 * 3600));
        Assert.That(zero.DownloadUrl, Is.EqualTo("torrents.php?action=download&id=444"));
    }

    [Test]
    public void matches_btn_announce_hosts()
    {
        var plugin = new BtnHnrPlugin();
        Assert.That(plugin.MatchesHost("https://tracker.broadcasthe.net/announce"), Is.True);
        Assert.That(plugin.MatchesHost("https://landof.tv/announce"), Is.True);
        Assert.That(plugin.MatchesHost("https://example.com/announce"), Is.False);
    }

    [Test]
    public void next_page_follows_gazelle_pager()
    {
        var plugin = new ExposedBtnPlugin();
        var next = plugin.NextPage(Fixture, "https://broadcasthe.net/user.php?action=hnr");
        Assert.That(next, Does.Contain("page=2"));
        Assert.That(next, Does.StartWith("https://broadcasthe.net/"));
    }

    [Test]
    public void registry_includes_btn_plugin()
    {
        var registry = new HnrPluginRegistry(new[] { new BtnHnrPlugin() });
        Assert.That(registry.Get("btn"), Is.Not.Null);
        Assert.That(registry.FindByHost("landof.tv").Id, Is.EqualTo("btn"));
    }
}
