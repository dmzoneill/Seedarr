using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.Hnr.Plugins;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class PrivateHdHnrPluginTest
{
    private const string Fixture = """
        <html>
          <table class="table reseed">
            <thead>
              <tr><th>Torrent</th><th>Seeded</th><th>Ratio</th></tr>
            </thead>
            <tbody>
              <tr>
                <td>
                  <a class="torrent-link" href="/torrent/8869-underworld-awakening-2012-1080p-bluray-avc-dts-hd-ma-71-blurg">Underworld Awakening 2012 1080p BluRay AVC DTS-HD MA 7.1 BLURG</a>
                  <a class="torrent-download-icon" href="/download/torrent/8869.underworld.awakening.2012.1080p.bluray.avc.dts.hd.ma.7.1.blurg.torrent">Download</a>
                </td>
                <td>12 days / 14 days</td>
                <td>0.42</td>
              </tr>
            </tbody>
          </table>
        </html>
        """;

    private sealed class ExposedPlugin : PrivateHdHnrPlugin
    {
        public List<HnrRow> Parse(string html, HnrPluginInstance settings = null)
        {
            return ParseRows(html, settings ?? new HnrPluginInstance(), new HnrDebugTrace());
        }

        public string Resolve(HnrPluginInstance settings)
        {
            return ResolveHnrUrl(settings);
        }
    }

    [Test]
    public void parses_privatehd_reseed_rows_and_download_links()
    {
        var rows = new ExposedPlugin().Parse(Fixture);

        rows.Should().ContainSingle();
        var row = rows[0];
        row.Name.Should().Be("Underworld Awakening 2012 1080p BluRay AVC DTS-HD MA 7.1 BLURG");
        row.ExternalId.Should().Be("8869");
        row.DetailsUrl.Should().Be("/torrent/8869-underworld-awakening-2012-1080p-bluray-avc-dts-hd-ma-71-blurg");
        row.DownloadUrl.Should().Be("/download/torrent/8869.underworld.awakening.2012.1080p.bluray.avc.dts.hd.ma.7.1.blurg.torrent");
        row.CurrentSeedSeconds.Should().Be(12 * 24 * 3600);
        row.RequiredSeedSeconds.Should().Be(14 * 24 * 3600);
        row.RemainingSeedSeconds.Should().Be(2 * 24 * 3600);
        row.Ratio.Should().BeApproximately(0.42, 0.001);
        row.ClearanceRule.Mode.Should().Be(HnrClearanceMode.TimeOrRatio);
        row.ClearanceRule.RequiredRatio.Should().Be(0.9);
    }

    [Test]
    public void resolves_profile_username_in_default_reseed_url()
    {
        var plugin = new ExposedPlugin();
        var settings = new HnrPluginInstance { Username = "profile.user" };

        plugin.Resolve(settings).Should().Be("https://privatehd.to/profile/profile.user/reseed");

        settings.ExtraSettingsJson = HnrExtraSettings.Serialize(new Dictionary<string, string>
        {
            ["profileUsername"] = "account-name"
        });
        plugin.Resolve(settings).Should().Be("https://privatehd.to/profile/account-name/reseed");
    }

    [Test]
    public void matches_privatehd_website_and_tracker_hosts()
    {
        var plugin = new PrivateHdHnrPlugin();

        plugin.MatchesHost("https://tracker.privatehd.to/announce").Should().BeTrue();
        plugin.MatchesHost("https://privatehd.to/announce").Should().BeTrue();
        plugin.MatchesHost("https://example.com/announce").Should().BeFalse();
    }
}
