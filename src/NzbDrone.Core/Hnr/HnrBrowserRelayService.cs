using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace NzbDrone.Core.Hnr;

public sealed class HnrBrowserRelayPair
{
    public string PairingCode { get; init; }

    public DateTime ExpiresAt { get; init; }

    public string PluginId { get; init; }

    public bool AllowApply { get; init; }
}

public sealed class HnrBrowserRelayCapability
{
    public string Token { get; init; }

    public DateTime ExpiresAt { get; init; }

    public string PluginId { get; init; }

    public bool AllowApply { get; init; }

    public IReadOnlyList<string> Hosts { get; init; }
}

public interface IHnrBrowserRelayService
{
    HnrBrowserRelayPair CreatePair(string pluginId, bool allowApply = false, TimeSpan? lifetime = null);

    bool TryClaim(string pairingCode, string clientId, IReadOnlyList<string> hosts, out HnrBrowserRelayCapability capability);

    bool TryClaimOpen(string clientId, IReadOnlyList<string> hosts, out HnrBrowserRelayCapability capability);

    bool TryValidate(string token, string clientId, string pluginId, Uri pageUri, bool apply, out string error);

    void Revoke(string token);
}

public sealed class HnrBrowserRelayService : IHnrBrowserRelayService
{
    private static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CapabilityLifetime = TimeSpan.FromMinutes(30);
    private readonly IHnrPluginRegistry _registry;
    private readonly ConcurrentDictionary<string, PendingPair> _pairs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Capability> _capabilities = new(StringComparer.Ordinal);

    public HnrBrowserRelayService(IHnrPluginRegistry registry)
    {
        _registry = registry;
    }

    public HnrBrowserRelayPair CreatePair(string pluginId, bool allowApply = false, TimeSpan? lifetime = null)
    {
        var plugin = _registry.Get(pluginId);
        if (plugin == null)
        {
            return null;
        }

        var expiresAt = DateTime.UtcNow.Add(lifetime ?? DefaultLifetime);
        var code = GenerateCode();
        _pairs[code] = new PendingPair(plugin.Id, expiresAt, allowApply, plugin.Hosts.ToArray());
        CleanupExpired();
        return new HnrBrowserRelayPair
        {
            PairingCode = code,
            ExpiresAt = expiresAt,
            PluginId = plugin.Id,
            AllowApply = allowApply
        };
    }

    public bool TryClaim(string pairingCode, string clientId, IReadOnlyList<string> hosts, out HnrBrowserRelayCapability capability)
    {
        capability = null;
        if (string.IsNullOrWhiteSpace(pairingCode) || string.IsNullOrWhiteSpace(clientId) ||
            !_pairs.TryGetValue(pairingCode.Trim(), out var pair) || pair.ExpiresAt <= DateTime.UtcNow)
        {
            return false;
        }

        var requestedHosts = hosts ?? Array.Empty<string>();
        if (requestedHosts.Any(host => !pair.Hosts.Contains(host, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!_pairs.TryRemove(pairingCode.Trim(), out _))
        {
            return false;
        }

        capability = IssueCapability(pair.PluginId, clientId, pair.Hosts, pair.AllowApply);
        CleanupExpired();
        return true;
    }

    public bool TryClaimOpen(string clientId, IReadOnlyList<string> hosts, out HnrBrowserRelayCapability capability)
    {
        capability = null;
        if (string.IsNullOrWhiteSpace(clientId) || hosts == null || hosts.Count == 0)
        {
            return false;
        }

        var requestedHosts = hosts
            .Where(host => !string.IsNullOrWhiteSpace(host))
            .Select(host => host.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var plugin = requestedHosts.Length == 0 ? null : _registry.FindByHost(requestedHosts[0]);
        if (plugin == null || requestedHosts.Any(host => !plugin.Hosts.Contains(host, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        capability = IssueCapability(plugin.Id, clientId, plugin.Hosts, allowApply: false);
        CleanupExpired();
        return true;
    }

    public bool TryValidate(string token, string clientId, string pluginId, Uri pageUri, bool apply, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(clientId) ||
            !_capabilities.TryGetValue(token, out var capability))
        {
            error = "Browser relay capability is invalid or expired.";
            return false;
        }

        if (capability.ExpiresAt <= DateTime.UtcNow)
        {
            _capabilities.TryRemove(token, out _);
            error = "Browser relay capability is expired.";
            return false;
        }

        if (!string.Equals(capability.ClientId, clientId.Trim(), StringComparison.Ordinal) ||
            !string.Equals(capability.PluginId, pluginId, StringComparison.OrdinalIgnoreCase))
        {
            error = "Browser relay capability is not valid for this client or plugin.";
            return false;
        }

        if (apply && !capability.AllowApply)
        {
            error = "This browser relay capability is preview-only.";
            return false;
        }

        if (pageUri == null || !pageUri.IsAbsoluteUri ||
            !string.Equals(pageUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !capability.Hosts.Contains(pageUri.Host, StringComparer.OrdinalIgnoreCase))
        {
            error = "The browser page is not an allowed HTTPS indexer page.";
            return false;
        }

        return true;
    }

    public void Revoke(string token)
    {
        if (!string.IsNullOrWhiteSpace(token))
        {
            _capabilities.TryRemove(token, out _);
        }
    }

    private void CleanupExpired()
    {
        var now = DateTime.UtcNow;
        foreach (var pair in _pairs.Where(item => item.Value.ExpiresAt <= now).Select(item => item.Key).ToList())
        {
            _pairs.TryRemove(pair, out _);
        }

        foreach (var token in _capabilities.Where(item => item.Value.ExpiresAt <= now).Select(item => item.Key).ToList())
        {
            _capabilities.TryRemove(token, out _);
        }
    }

    private static string GenerateCode()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes);
    }

    private HnrBrowserRelayCapability IssueCapability(
        string pluginId,
        string clientId,
        IReadOnlyList<string> hosts,
        bool allowApply)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var expiresAt = DateTime.UtcNow.Add(CapabilityLifetime);
        _capabilities[token] = new Capability(pluginId, clientId.Trim(), expiresAt, allowApply, hosts);
        return new HnrBrowserRelayCapability
        {
            Token = token,
            ExpiresAt = expiresAt,
            PluginId = pluginId,
            AllowApply = allowApply,
            Hosts = hosts
        };
    }

    private sealed record PendingPair(string PluginId, DateTime ExpiresAt, bool AllowApply, IReadOnlyList<string> Hosts);

    private sealed record Capability(string PluginId, string ClientId, DateTime ExpiresAt, bool AllowApply, IReadOnlyList<string> Hosts);
}
