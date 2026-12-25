using System;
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
}
