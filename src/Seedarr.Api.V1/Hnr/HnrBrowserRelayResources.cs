using System;
using System.Collections.Generic;
using NzbDrone.Core.Hnr;

namespace Seedarr.Api.V1.Hnr;

public class HnrBrowserRelayPairRequest
{
    public string PluginId { get; set; }

    public bool AllowApply { get; set; }
}

public class HnrBrowserRelayPairResource
{
    public string PairingCode { get; set; }

    public DateTime ExpiresAt { get; set; }

    public string PluginId { get; set; }

    public bool AllowApply { get; set; }
}

public class HnrBrowserRelayClaimRequest
{
    public string ClientId { get; set; }

    public List<string> Hosts { get; set; } = new();
}

public class HnrBrowserRelayCapabilityResource
{
    public string Token { get; set; }

    public DateTime ExpiresAt { get; set; }

    public string PluginId { get; set; }

    public bool AllowApply { get; set; }

    public IReadOnlyList<string> Hosts { get; set; }
}

public class HnrBrowserRelayImportResource
{
    public string PluginId { get; set; }

    public string PageUrl { get; set; }

    public string PageType { get; set; }

    public string Html { get; set; }

    public bool Apply { get; set; }

    public HnrBrowserRelaySnapshot Snapshot { get; set; }
}
