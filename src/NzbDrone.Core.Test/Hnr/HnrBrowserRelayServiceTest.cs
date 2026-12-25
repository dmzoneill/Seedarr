using System;
using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.Hnr.Plugins;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class HnrBrowserRelayServiceTest
{
    [Test]
    public void binds_claimed_capability_to_plugin_client_and_https_host()
    {
        var service = new HnrBrowserRelayService(new HnrPluginRegistry(new[] { new PrivateHdHnrPlugin() }));
        var pair = service.CreatePair("privatehd");

        pair.Should().NotBeNull();
        service.TryClaim(pair.PairingCode, "client-a", new[] { "privatehd.to" }, out var capability).Should().BeTrue();
        capability.Should().NotBeNull();

        service.TryValidate(
            capability.Token,
            "client-a",
            "privatehd",
            new Uri("https://privatehd.to/profile/user/history?hnr=1"),
            apply: false,
            out var error).Should().BeTrue();
        error.Should().BeNull();
    }

    [Test]
    public void rejects_wrong_client_host_and_apply_scope()
    {
        var service = new HnrBrowserRelayService(new HnrPluginRegistry(new[] { new PrivateHdHnrPlugin() }));
        var pair = service.CreatePair("privatehd");
        service.TryClaim(pair.PairingCode, "client-a", new[] { "privatehd.to" }, out var capability).Should().BeTrue();

        service.TryValidate(capability.Token, "client-b", "privatehd", new Uri("https://privatehd.to/history"), false, out _).Should().BeFalse();
        service.TryValidate(capability.Token, "client-a", "privatehd", new Uri("https://example.com/history"), false, out _).Should().BeFalse();
        service.TryValidate(capability.Token, "client-a", "privatehd", new Uri("http://privatehd.to/history"), false, out _).Should().BeFalse();
        service.TryValidate(capability.Token, "client-a", "privatehd", new Uri("https://privatehd.to/history"), true, out var applyError).Should().BeFalse();
        applyError.Should().Be("This browser relay capability is preview-only.");
    }

    [Test]
    public void consumes_pairing_code_once()
    {
        var service = new HnrBrowserRelayService(new HnrPluginRegistry(new[] { new PrivateHdHnrPlugin() }));
        var pair = service.CreatePair("privatehd");

        service.TryClaim(pair.PairingCode, "client-a", Array.Empty<string>(), out _).Should().BeTrue();
        service.TryClaim(pair.PairingCode, "client-b", Array.Empty<string>(), out _).Should().BeFalse();
    }

    [Test]
    public void accepts_typed_snapshot_cleanup_rows_without_http()
    {
        var plugin = new PrivateHdHnrPlugin();
        var snapshot = new HnrBrowserRelaySnapshot
        {
            Rows = new List<HnrRow>
            {
                new() { ExternalId = "42", Name = "Example" }
            },
            ActiveRows = new List<HnrCleanupRow>
            {
                new() { ExternalId = "42", Name = "Example", RequirementMet = true }
            }
        };

        var list = ((IHnrRelaySnapshotPlugin)plugin).ImportRelaySnapshot(snapshot, new HnrPluginInstance(), new HnrDebugTrace());
        var cleanup = ((IHnrRelaySnapshotPlugin)plugin).ImportRelayCleanup(snapshot, new HnrPluginInstance(), new HnrDebugTrace());

        list.Success.Should().BeTrue();
        list.Rows.Should().ContainSingle(row => row.ExternalId == "42");
        cleanup.Success.Should().BeTrue();
        cleanup.Rows.Should().ContainSingle(row => row.ExternalId == "42" && row.RequirementMet);
    }

    [Test]
    public void parses_privatehd_active_relay_page_into_cleanup_rows()
    {
        var plugin = new PrivateHdHnrPlugin();
        var html = """
            <table>
              <thead><tr><th>Torrent</th><th>Seeding time</th><th>Required</th><th>Ratio</th><th>Status</th></tr></thead>
              <tbody><tr>
                <td><a href="/torrent/42-example" title="Example">Example</a></td>
                <td>2 hours</td><td>1 hour</td><td>1.0</td><td>Requirement met</td>
              </tr></tbody>
            </table>
            """;

        var snapshot = ((IHnrRelaySnapshotPlugin)plugin).ParseRelayPage(
            "active",
            html,
            new HnrPluginInstance(),
            new HnrDebugTrace());

        snapshot.ActiveRows.Should().ContainSingle(row =>
            row.ExternalId == "42" && row.Name == "Example" && row.RequirementMet);
    }

    [Test]
    public void can_claim_without_pairing_code_for_an_allowlisted_host()
    {
        var service = new HnrBrowserRelayService(new HnrPluginRegistry(new[] { new PrivateHdHnrPlugin() }));
        service.TryClaimOpen("client-a", new[] { "privatehd.to" }, out var capability).Should().BeTrue();
        capability.Should().NotBeNull();
        capability.PluginId.Should().Be("privatehd");
        capability.AllowApply.Should().BeFalse();
        capability.Hosts.Should().Contain("privatehd.to");

        service.TryClaimOpen("client-b", new[] { "example.com" }, out _).Should().BeFalse();
    }
}
