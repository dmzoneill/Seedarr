using System.IO;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using Seedarr.Http.Security;

namespace Seedarr.Http.Test.Security;

[TestFixture]
public class CsrfProtectionMiddlewareTest
{
    private IConfigService _config;
    private IConfigFileProvider _configFileProvider;

    [SetUp]
    public void SetUp()
    {
        _config = Substitute.For<IConfigService>();
        _config.CsrfProtectionEnabled.Returns(true);

        _configFileProvider = Substitute.For<IConfigFileProvider>();
        _configFileProvider.ApiKey.Returns("valid_master_api_key_123");
    }

    [Test]
    public async Task RequestsWithSeedarrAuthCookie_RequireValidOriginOrReferer_BlocksWhenMissing()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/system/restart";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=session_token_abc";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task RequestsWithLegacySeedarrAuthCookie_RequireValidOriginOrReferer_BlocksWhenMissing()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/system/restart";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Cookie"] = "SeedarrAuth=session_token_legacy";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task RequestsWithSidCookie_OnRpcEndpoint_RequireValidOriginOrReferer_BlocksWhenMissing()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v2/torrents/delete";
        context.Request.Host = new HostString("seedarr.local:8080");
        context.Request.Headers["Cookie"] = "SID=qbittorrent_sid_123";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [TestCase("Seedarr_Auth", "/api/v1/torrents/delete")]
    [TestCase("SeedarrAuth", "/api/v1/torrents/delete")]
    [TestCase("SID", "/api/v2/torrents/delete")]
    [TestCase(".AspNetCore.Cookies", "/api/v1/torrents/delete")]
    public async Task MaliciousOrigin_WithAmbientCookie_IsRejected403Forbidden(string cookieName, string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = path;
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Cookie"] = $"{cookieName}=some_session_value";
        context.Request.Headers["Origin"] = "http://evil-attacker.com";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task LegitimateOrigin_WithAmbientCookie_IsAllowed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/pause";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=legitimate_session";
        context.Request.Headers["Origin"] = "http://seedarr.local:9898";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task BrowserRelayClaim_BypassesOriginCheckForCapabilityValidation()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/hnr/relay/claim";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Origin"] = "https://browser-extension.invalid";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK));
    }

    [Test]
    public async Task BrowserRelay_RejectsCookiesEvenWhenOriginIsMissing()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/hnr/relay/import";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=ambient-session";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task LegitimateOrigin_OnRpcEndpoint_WithSidCookie_IsAllowed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v2/torrents/resume";
        context.Request.Host = new HostString("seedarr.local:8080");
        context.Request.Headers["Cookie"] = "SID=qbittorrent_sid";
        context.Request.Headers["Origin"] = "http://seedarr.local:8080";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task LegitimateReferer_WithAmbientCookie_IsAllowed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/pause";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=legitimate_session";
        context.Request.Headers["Referer"] = "http://seedarr.local:9898/torrents";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task NonAmbientApiKeyBypass_RequiresValidKey_ValidHeaderBypasses()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/delete";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["X-Api-Key"] = "valid_master_api_key_123";
        context.Request.Headers["Origin"] = "https://external.cross-origin.com";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task NonAmbientApiKeyBypass_RequiresValidKey_BearerTokenBypasses()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/delete";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Authorization"] = "Bearer valid_master_api_key_123";
        context.Request.Headers["Origin"] = "https://external.cross-origin.com";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task NonAmbientApiKeyBypass_RequiresValidKey_InvalidKeyDoesNotBypass()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/delete";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["X-Api-Key"] = "invalid_api_key";
        context.Request.Headers["Origin"] = "http://evil-attacker.com";
        context.Request.Headers["Cookie"] = "Seedarr_Auth=session_value";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task QueryParameterApiKey_DoesNotBypassCsrfWhenInvalid()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/delete";
        context.Request.QueryString = new QueryString("?apikey=attacker_fake_key");
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Origin"] = "http://evil-attacker.com";
        context.Request.Headers["Cookie"] = "Seedarr_Auth=session_value";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task ReverseProxy_WithHttps_MatchesOriginWithoutPortMismatchRejection()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/settings";
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("seedarr.example.com");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=valid_session";
        context.Request.Headers["Origin"] = "https://seedarr.example.com";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task ReverseProxy_WithHttpsPort443_MatchesOriginWithoutPortMismatchRejection()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/settings";
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("seedarr.example.com:443");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=valid_session";
        context.Request.Headers["Origin"] = "https://seedarr.example.com";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task ReverseProxy_WithXForwardedHeaders_MatchesOriginWithoutPortMismatchRejection()
    {
        _configFileProvider.TrustedProxies.Returns("127.0.0.1,::1");

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/settings";
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("seedarr.internal:80");
        context.Request.Headers["X-Forwarded-Proto"] = "https";
        context.Request.Headers["X-Forwarded-Host"] = "seedarr.example.com";
        context.Request.Headers["Cookie"] = "Seedarr_Auth=valid_session";
        context.Request.Headers["Origin"] = "https://seedarr.example.com";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task BothOriginAndRefererPresent_BothLegitimate_IsAllowed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/pause";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=legitimate_session";
        context.Request.Headers["Origin"] = "http://seedarr.local:9898";
        context.Request.Headers["Referer"] = "http://seedarr.local:9898/torrents";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task BothOriginAndRefererPresent_LegitimateOrigin_MaliciousReferer_IsBlocked403Forbidden()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/pause";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=legitimate_session";
        context.Request.Headers["Origin"] = "http://seedarr.local:9898";
        context.Request.Headers["Referer"] = "http://evil-attacker.com/exploit";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task BothOriginAndRefererPresent_MaliciousOrigin_LegitimateReferer_IsBlocked403Forbidden()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/pause";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=legitimate_session";
        context.Request.Headers["Origin"] = "http://evil-attacker.com";
        context.Request.Headers["Referer"] = "http://seedarr.local:9898/torrents";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task StateChangingRequest_MissingBothOriginAndReferer_WithoutAmbientCookie_IsBlocked403Forbidden()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/pause";
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task ReverseProxy_WithXForwardedHeaders_FromUntrustedRemoteIp_IgnoresForwardedHeadersAndRejectsUntrustedOrigin()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.1");
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/settings";
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("seedarr.internal:80");
        context.Request.Headers["X-Forwarded-Proto"] = "https";
        context.Request.Headers["X-Forwarded-Host"] = "seedarr.example.com";
        context.Request.Headers["Cookie"] = "Seedarr_Auth=valid_session";
        context.Request.Headers["Origin"] = "https://seedarr.example.com";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task ReverseProxy_WithXForwardedHeaders_FromLoopbackWithoutTrustedProxies_RejectsForgedOrigin()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/system/restart";
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("127.0.0.1:9898");
        context.Request.Headers["X-Forwarded-Proto"] = "http";
        context.Request.Headers["X-Forwarded-Host"] = "evil.example";
        context.Request.Headers["Cookie"] = "Seedarr_Auth=valid_session";
        context.Request.Headers["Origin"] = "http://evil.example";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task ReverseProxy_WithXForwardedHeaders_FromConfiguredTrustedProxy_MatchesForwardedHost()
    {
        _configFileProvider.TrustedProxies.Returns("198.51.100.0/24");

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.1");
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/settings";
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("seedarr.internal:80");
        context.Request.Headers["X-Forwarded-Proto"] = "https";
        context.Request.Headers["X-Forwarded-Host"] = "seedarr.example.com";
        context.Request.Headers["Cookie"] = "Seedarr_Auth=valid_session";
        context.Request.Headers["Origin"] = "https://seedarr.example.com";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task ConfiguredAllowedOrigin_IsAllowedWhenItDiffersFromRequestHost()
    {
        _configFileProvider.AllowedOrigins.Returns("https://public.seedarr.example");

        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/settings";
        context.Request.Host = new HostString("seedarr.internal:9898");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=valid_session";
        context.Request.Headers["Origin"] = "https://public.seedarr.example";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [TestCase("apikey")]
    [TestCase("api_key")]
    [TestCase("access_token")]
    [TestCase("token")]
    public async Task QueryParameterApiKey_WithValidAliases_BypassesCsrf(string paramName)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/delete";
        context.Request.QueryString = new QueryString($"?{paramName}=valid_master_api_key_123");
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Origin"] = "http://external-site.com";

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [TestCase("access_token")]
    [TestCase("token")]
    public async Task QueryParameterApiKey_WithInvalidAliases_DoesNotBypassCsrf(string paramName)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/torrents/delete";
        context.Request.QueryString = new QueryString($"?{paramName}=invalid_key");
        context.Request.Host = new HostString("seedarr.local:9898");
        context.Request.Headers["Origin"] = "http://evil-attacker.com";
        context.Request.Headers["Cookie"] = "Seedarr_Auth=session_value";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task RpcPath_WithoutAmbientCookies_BypassesCsrfForAutomatedClients()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v2/torrents/add";
        context.Request.Host = new HostString("seedarr.local:8080");

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task AuthLogin_WithConfiguredUrlBase_BeforeUsePathBase_BypassesCsrfWithoutOrigin()
    {
        _configFileProvider.UrlBase.Returns("seedarr");

        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/seedarr/api/v1/auth/login";
        context.Request.Host = new HostString("seedarr.local:9898");

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task RpcPath_WithConfiguredUrlBase_BeforeUsePathBase_BypassesCsrfWithoutOriginOrCookies()
    {
        _configFileProvider.UrlBase.Returns("/seedarr/");

        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/seedarr/api/v2/torrents/add";
        context.Request.Host = new HostString("seedarr.local:8080");

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.True);
    }

    [TestCase("http://127.0.0.1:3000", "localhost", 9898, false)]
    [TestCase("http://127.0.0.1:9898", "localhost", 9898, false)]
    [TestCase("http://localhost:9898", "127.0.0.1", 9898, false)]
    [TestCase("http://[::1]:9898", "localhost", 9898, false)]
    [TestCase("http://localhost:9898", "localhost", 9898, true)]
    public void IsOriginAllowed_DoesNotTreatLoopbackAliasesAsEquivalent(
        string origin,
        string requestHostName,
        int requestPort,
        bool expectedAllowed)
    {
        var requestHost = new HostString($"{requestHostName}:{requestPort}");
        Assert.That(CsrfProtectionMiddleware.IsOriginAllowed(origin, requestHost, "http"), Is.EqualTo(expectedAllowed));
    }

    [Test]
    public async Task CrossLoopbackAliasOrigin_WithAmbientCookie_IsRejected403Forbidden()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/system/restart";
        context.Request.Host = new HostString("localhost:9898");
        context.Request.Headers["Cookie"] = "Seedarr_Auth=valid_session";
        context.Request.Headers["Origin"] = "http://127.0.0.1:3000";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new CsrfProtectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, _config, _configFileProvider);

        Assert.That(nextCalled, Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [TestCase("/seedarr", "/seedarr/api/v1/auth/login", true)]
    [TestCase("seedarr", "/seedarr/api/v2/torrents/add", true)]
    [TestCase("/seedarr", "/api/v1/auth/login", false)]
    public void ResolveUrlBaseForPath_UsesConfiguredUrlBaseWhenPathBaseEmpty(string configuredUrlBase, string requestPath, bool expectAuthOrRpc)
    {
        _configFileProvider.UrlBase.Returns(configuredUrlBase);

        var context = new DefaultHttpContext();
        context.Request.Path = requestPath;

        var urlBase = CsrfProtectionMiddleware.ResolveUrlBaseForPath(context, _configFileProvider);
        var path = context.Request.Path.Value ?? string.Empty;

        Assert.That(
            CsrfProtectionMiddleware.IsAuthPath(path, urlBase) || CsrfProtectionMiddleware.IsRpcPath(path, urlBase),
            Is.EqualTo(expectAuthOrRpc));
    }
}
