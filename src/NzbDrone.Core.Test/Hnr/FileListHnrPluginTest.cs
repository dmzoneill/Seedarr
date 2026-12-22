using System.Collections.Generic;
using NUnit.Framework;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.Hnr.Plugins;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class FileListHnrPluginTest
{
    private const string Fixture = """
        <html>
          <table class="torrents">
            <thead><tr><th>Name</th><th>Seeded</th><th>Ratio</th></tr></thead>
            <tbody>
              <tr>
                <td><a href="/details.php?id=456">Documentary.Title</a><a href="/download.php?id=456">DL</a></td>
                <td>2d 3h / 7d</td>
                <td>0.80:1</td>
              </tr>
              <tr>
                <td><a href="/details.php?id=789">Another.Release</a></td>
                <td>7 days</td>
                <td>1.20</td>
              </tr>
            </tbody>
          </table>
          <a href="/my.php?page=2">Next &gt;&gt;</a>
        </html>
        """;

    private sealed class ExposedPlugin : FileListHnrPlugin
    {
        public List<HnrRow> Parse(string html, HnrPluginInstance settings = null)
        {
            return ParseRows(html, settings ?? new HnrPluginInstance(), new HnrDebugTrace());
        }

        public string NextPage(string html, string currentUrl)
        {
            return GetNextPageUrl(html, currentUrl);
        }
    }

    [Test]
    public void parses_filelist_table()
    {
        var rows = new ExposedPlugin().Parse(Fixture);

        Assert.That(rows.Count, Is.EqualTo(2));
        Assert.That(rows[0].Name, Is.EqualTo("Documentary.Title"));
        Assert.That(rows[0].ExternalId, Is.EqualTo("456"));
        Assert.That(rows[0].CurrentSeedSeconds, Is.EqualTo((2 * 24 + 3) * 3600));
        Assert.That(rows[0].RequiredSeedSeconds, Is.EqualTo(7 * 24 * 3600));
        Assert.That(rows[0].RemainingSeedSeconds, Is.EqualTo((7 * 24 - (2 * 24 + 3)) * 3600));
        Assert.That(rows[0].Ratio, Is.EqualTo(0.80).Within(0.001));
        Assert.That(rows[0].DownloadUrl, Is.EqualTo("/download.php?id=456"));
    }

    [Test]
    public void supports_filelist_host_and_default_fallback_requirement()
    {
        var plugin = new FileListHnrPlugin();
        Assert.That(plugin.MatchesHost("https://tracker.filelist.io/announce"), Is.True);
        Assert.That(plugin.MatchesHost("https://example.com/announce"), Is.False);

        var rows = new ExposedPlugin().Parse(Fixture.Replace("2d 3h / 7d", "3 days"));
        Assert.That(rows[0].RequiredSeedSeconds, Is.EqualTo(FileListHnrPlugin.DefaultRequiredHoursValue * 3600));
        Assert.That(new ExposedPlugin().NextPage(Fixture, "https://filelist.io/my.php"),
            Is.EqualTo("https://filelist.io/my.php?page=2"));
    }
}
