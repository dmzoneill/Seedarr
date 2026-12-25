using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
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
          <table class="table table-condensed table-striped table-bordered">
            <thead>
              <tr>
                <th></th><th>File</th><th>Dl</th><th>A</th><th>Co</th><th>Up</th><th>Down</th><th>Ratio</th><th>Added</th><th>Updated</th><th></th><th>H&amp;R</th>
              </tr>
            </thead>
            <tbody>
              <tr class="danger">
                <td><i class="torrent-icon"></i></td>
                <td>
                  <a class="torrent-filename" href="https://privatehd.to/torrent/8869-underworld-awakening-2012-1080p-bluray-avc-dts-hd-ma-71-blurg" title="Underworld Awakening 2012 1080p BluRay AVC DTS-HD MA 7.1 BLURG">Underworld Awakening 2012 1080p...</a>
                  <span title="File Size">4.77 GB</span>
                </td>
                <td><a class="torrent-download-icon" href="https://privatehd.to/download/torrent/8869.underworld.awakening.2012.1080p.bluray.avc.dts.hd.ma.7.1.blurg.torrent">Download</a></td>
                <td>no</td><td>yes</td>
                <td><span>0.00 B</span></td>
                <td><span>4.77 GB</span></td>
                <td><span>0.00</span></td>
                <td><span title="2026-12-22 17:28:55">1 day</span></td>
                <td><span title="2026-12-22 20:14:08">1 day</span></td>
                <td><span title="130 Mins">2h</span></td>
                <td><span class="text-danger" title="Hit and Run Download, You need to seed this for 2 days!" data-hnr="4190">Yes: 2d</span></td>
              </tr>
              <tr>
                <td></td><td><a class="torrent-filename" href="/torrent/9999-cleared">Cleared torrent</a></td>
                <td></td><td>yes</td><td>yes</td><td>1 GB</td><td>1 GB</td><td>1.00</td><td></td><td></td><td>7d</td><td>Yes</td>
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

        public bool UsesPidAuthentication(HnrPluginInstance settings)
        {
            return UsesAlternativeAuthentication(settings);
        }
    }

    private sealed class FakeBrowser : IHnrBrowserSessionProvider
    {
        public int FetchCount { get; private set; }

        public Task<BrowserSessionInfo> StartAsync(string pluginId, string url, CancellationToken cancellationToken)
        {
            return EnsureAsync(pluginId, url, cancellationToken);
        }

        public Task<BrowserSessionInfo> EnsureAsync(string pluginId, string url, CancellationToken cancellationToken)
        {
            return Task.FromResult(new BrowserSessionInfo(
                "session",
                pluginId,
                "authenticated",
                url,
                DateTime.UtcNow,
                DateTime.UtcNow.AddMinutes(30),
                true));
        }

        public Task<BrowserSessionInfo> GetAsync(string sessionId, CancellationToken cancellationToken)
        {
            return Task.FromResult<BrowserSessionInfo>(null);
        }

        public Task SendInputAsync(string sessionId, BrowserInput input, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        public Task<byte[]> ScreenshotAsync(string sessionId, CancellationToken cancellationToken)
        {
            return Task.FromResult(Array.Empty<byte>());
        }

        public Task<string> FetchHtmlAsync(string pluginId, string url, CancellationToken cancellationToken)
        {
            FetchCount++;
            return Task.FromResult(Fixture);
        }

        public Task<byte[]> DownloadAsync(string pluginId, string url, CancellationToken cancellationToken)
        {
            return Task.FromResult(new byte[] { 1, 2, 3 });
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }

    [Test]
    public void parses_privatehd_history_hnr_rows()
    {
        var rows = new ExposedPlugin().Parse(Fixture);

        rows.Should().ContainSingle();
        var row = rows[0];
        row.Name.Should().Be("Underworld Awakening 2012 1080p BluRay AVC DTS-HD MA 7.1 BLURG");
        row.ExternalId.Should().Be("8869");
        row.DetailsUrl.Should().Be("https://privatehd.to/torrent/8869-underworld-awakening-2012-1080p-bluray-avc-dts-hd-ma-71-blurg");
        row.DownloadUrl.Should().Be("https://privatehd.to/download/torrent/8869.underworld.awakening.2012.1080p.bluray.avc.dts.hd.ma.7.1.blurg.torrent");
        row.CurrentSeedSeconds.Should().Be(130 * 60);
        row.RequiredSeedSeconds.Should().Be(2 * 24 * 3600);
        row.RemainingSeedSeconds.Should().Be(2 * 24 * 3600 - 130 * 60);
        row.Ratio.Should().Be(0);
        row.UploadedBytes.Should().Be(0);
        row.DownloadedBytes.Should().Be(4770000000);
        row.ClearanceRule.Mode.Should().Be(HnrClearanceMode.TimeOrRatio);
        row.ClearanceRule.RequiredRatio.Should().Be(0.9);
    }

    [Test]
    public void returns_empty_for_a_privatehd_history_table_without_hnr_rows()
    {
        var html = """
            <table>
              <thead><tr><th>File</th><th>Ratio</th><th>H&amp;R</th></tr></thead>
              <tbody><tr><td>No outstanding H&amp;R</td><td>1.00</td><td></td></tr></tbody>
            </table>
            """;

        new ExposedPlugin().Parse(html).Should().BeEmpty();
    }

    [Test]
    public void resolves_profile_username_in_default_history_url()
    {
        var plugin = new ExposedPlugin();
        var settings = new HnrPluginInstance { Username = "profile.user" };

        plugin.Resolve(settings).Should().Be("https://privatehd.to/profile/profile.user/history?hnr=1");

        settings.ExtraSettingsJson = HnrExtraSettings.Serialize(new Dictionary<string, string>
        {
            ["profileUsername"] = "account-name"
        });
        plugin.Resolve(settings).Should().Be("https://privatehd.to/profile/account-name/history?hnr=1");
    }

    [Test]
    public void matches_privatehd_website_and_tracker_hosts()
    {
        var plugin = new PrivateHdHnrPlugin();

        plugin.MatchesHost("https://tracker.privatehd.to/announce").Should().BeTrue();
        plugin.MatchesHost("https://privatehd.to/announce").Should().BeTrue();
        plugin.MatchesHost("https://example.com/announce").Should().BeFalse();
    }

    [Test]
    public void exposes_pid_authentication_and_requires_all_api_credentials()
    {
        var plugin = new ExposedPlugin();

        plugin.ExtraSettingsSchema.Should().Contain(field => field.Key == "pid");
        plugin.UsesPidAuthentication(new HnrPluginInstance
        {
            Username = "account",
            Password = "password",
            ExtraSettingsJson = HnrExtraSettings.Serialize(new Dictionary<string, string>
            {
                ["pid"] = "pid-value"
            })
        }).Should().BeTrue();

        plugin.UsesPidAuthentication(new HnrPluginInstance
        {
            Username = "account",
            Password = "password"
        }).Should().BeFalse();
    }

    [Test]
    public void uses_authenticated_browser_session_for_privatehd_history_and_downloads()
    {
        var browser = new FakeBrowser();
        var plugin = new PrivateHdHnrPlugin(browser);
        var settings = new HnrPluginInstance
        {
            Username = "account",
            ExtraSettingsJson = HnrExtraSettings.Serialize(new Dictionary<string, string>
            {
                ["browserMode"] = "true",
                ["profileUsername"] = "account",
                ["hnrUrl"] = "https://privatehd.to/profile/account/history?hnr=1"
            })
        };

        var result = plugin.FetchList(settings, new HnrDebugTrace());

        result.Success.Should().BeTrue();
        result.Rows.Should().ContainSingle();
        browser.FetchCount.Should().Be(1);
        plugin.DownloadTorrent(settings, result.Rows[0], new HnrDebugTrace())
            .Should().Equal(1, 2, 3);
    }
}
