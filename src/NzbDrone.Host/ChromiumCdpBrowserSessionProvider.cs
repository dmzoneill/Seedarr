using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NzbDrone.Core.Hnr;

namespace NzbDrone.Host;

public sealed class ChromiumCdpBrowserSessionProvider : IHnrBrowserSessionProvider
{
    private sealed class Session : IAsyncDisposable
    {
        public string Id { get; init; }
        public string PluginId { get; init; }
        public string TargetId { get; init; }
        public DateTime Created { get; init; }
        public DateTime Expires { get; init; }
        public ClientWebSocket Socket { get; init; }
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int NextId;
        public async ValueTask DisposeAsync()
        {
            if (Socket.State == WebSocketState.Open)
            {
                await Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "shutdown", CancellationToken.None);
            }

            Socket.Dispose();
            Gate.Dispose();
        }
    }

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, Session> _sessions = new();
    private readonly ConcurrentDictionary<string, string> _pluginSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly string _endpoint;
    private readonly TimeSpan _lifetime = TimeSpan.FromMinutes(30);
    private bool _targetsInitialized;

    public ChromiumCdpBrowserSessionProvider(IHttpClientFactory factory)
    {
        _http = factory.CreateClient();
        var port = Environment.GetEnvironmentVariable("SEEDARR__CHROMIUM_CDP_PORT") ?? "9222";
        _endpoint = $"http://127.0.0.1:{port}";
    }

    public async Task<BrowserSessionInfo> StartAsync(string pluginId, string url, CancellationToken cancellationToken)
    {
        await _startGate.WaitAsync(cancellationToken);
        try
        {
            if (_pluginSessions.TryGetValue(pluginId, out var existingId) && _sessions.TryGetValue(existingId, out var existing))
            {
                if (existing.Expires > DateTime.UtcNow)
                {
                    try
                    {
                        return await GetAsync(existing.Id, cancellationToken);
                    }
                    catch (InvalidOperationException)
                    {
                        await RemoveSessionAsync(existing);
                    }
                }
                else
                {
                    await RemoveSessionAsync(existing);
                }
            }

            if (!_targetsInitialized)
            {
                await CloseOrphanedTargetsAsync(cancellationToken);
                _targetsInitialized = true;
            }

            using var request = new HttpRequestMessage(HttpMethod.Put, _endpoint + "/json/new?" + Uri.EscapeDataString(url ?? "about:blank"));
            using var response = await _http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var targets = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = targets.RootElement;
            var ws = root.GetProperty("webSocketDebuggerUrl").GetString();
            var targetId = root.GetProperty("id").GetString();
            var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri(ws), cancellationToken);
            var now = DateTime.UtcNow;
            var session = new Session { Id = Guid.NewGuid().ToString("N"), PluginId = pluginId, TargetId = targetId, Created = now, Expires = now + _lifetime, Socket = socket };
            _sessions[session.Id] = session;
            _pluginSessions[pluginId] = session.Id;
            await Command(session, "Page.enable", null, cancellationToken);
            await Command(session, "Runtime.enable", null, cancellationToken);
            return await GetAsync(session.Id, cancellationToken);
        }
        finally
        {
            _startGate.Release();
        }
    }

    public async Task<BrowserSessionInfo> EnsureAsync(string pluginId, string url, CancellationToken cancellationToken)
    {
        if (_pluginSessions.TryGetValue(pluginId, out var sessionId))
        {
            if (_sessions.TryGetValue(sessionId, out var session))
            {
                try
                {
                    var current = await GetAsync(sessionId, cancellationToken);
                    if (current != null)
                    {
                        return current;
                    }
                }
                catch (InvalidOperationException)
                {
                }

                await RemoveSessionAsync(session);
            }
            else
            {
                _pluginSessions.TryRemove(pluginId, out _);
            }
        }

        var created = await StartAsync(pluginId, url, cancellationToken);
        _pluginSessions[pluginId] = created.SessionId;
        return created;
    }

    public async Task<BrowserSessionInfo> GetAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(sessionId, out var s) || s.Expires <= DateTime.UtcNow) return null;
        var result = await Command(s, "Runtime.evaluate", new
        {
            expression = """(()=>{const p=location.pathname.toLowerCase(),t=((document.title||'')+' '+(document.body?.innerText||'')).toLowerCase(),challenge=/cloudflare|turnstile|just a moment|security verification/.test(t),login=!!document.querySelector('input[type=password],form[action*="login" i]')||challenge,member=!!document.querySelector('a[href*="/logout" i],a[href*="/profile/" i],form[action*="logout" i]')||p.startsWith('/profile/'),auth=!login&&!/(?:^|\/)auth\/login(?:[/?#]|$)|(?:^|\/)login(?:[/?#]|$)/i.test(p)&&member;return JSON.stringify({url:location.href,auth,status:challenge?'challenge_required':auth?'authenticated':'login_required'})})()""",
            returnByValue = true
        }, cancellationToken);
        var value = result.GetProperty("result").GetProperty("result").GetProperty("value").GetString();
        using var doc = JsonDocument.Parse(value);
        var auth = doc.RootElement.GetProperty("auth").GetBoolean();
        var status = doc.RootElement.GetProperty("status").GetString() ?? (auth ? "authenticated" : "login_required");
        return new BrowserSessionInfo(s.Id, s.PluginId, status, doc.RootElement.GetProperty("url").GetString(), s.Created, s.Expires, auth);
    }

    public async Task SendInputAsync(string sessionId, BrowserInput input, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(sessionId, out var s) || s.Expires <= DateTime.UtcNow) throw new InvalidOperationException("Browser session expired.");
        var type = input.Type?.ToLowerInvariant();
        switch (type)
        {
            case "mouse":
            case "click":
                await Command(s, "Input.dispatchMouseEvent", new { type = "mousePressed", x = input.X, y = input.Y, button = "left", clickCount = 1 }, cancellationToken);
                await Command(s, "Input.dispatchMouseEvent", new { type = "mouseReleased", x = input.X, y = input.Y, button = "left", clickCount = 1 }, cancellationToken);
                return;
            case "wheel":
                await Command(s, "Input.dispatchMouseEvent", new { type = "mouseWheel", x = input.X, y = input.Y, deltaX = input.DeltaX, deltaY = input.DeltaY }, cancellationToken);
                return;
            case "key":
                await Command(s, "Input.dispatchKeyEvent", new { type = "keyDown", key = input.Key, text = input.Text }, cancellationToken);
                await Command(s, "Input.dispatchKeyEvent", new { type = "keyUp", key = input.Key }, cancellationToken);
                return;
            case "text":
                await Command(s, "Input.insertText", new { text = input.Text }, cancellationToken);
                return;
            default:
                throw new ArgumentException("Unsupported input type.");
        }
    }

    public async Task<byte[]> ScreenshotAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(sessionId, out var s) || s.Expires <= DateTime.UtcNow) throw new InvalidOperationException("Browser session expired.");
        var result = await Command(s, "Page.captureScreenshot", new { format = "png" }, cancellationToken);
        return Convert.FromBase64String(result.GetProperty("result").GetProperty("data").GetString());
    }

    public async Task<string> FetchHtmlAsync(string pluginId, string url, CancellationToken cancellationToken)
    {
        var session = await EnsureAsync(pluginId, url, cancellationToken);
        if (session?.Authenticated != true)
        {
            throw new InvalidOperationException("Browser login is required before fetching tracker pages.");
        }

        var current = _sessions[session.SessionId];
        await Command(current, "Page.navigate", new { url }, cancellationToken);
        await Task.Delay(750, cancellationToken);
        var result = await Command(current, "Runtime.evaluate", new
        {
            expression = "document.documentElement ? document.documentElement.outerHTML : ''",
            returnByValue = true
        }, cancellationToken);
        return result.GetProperty("result").GetProperty("result").GetProperty("value").GetString() ?? string.Empty;
    }

    public async Task<byte[]> DownloadAsync(string pluginId, string url, CancellationToken cancellationToken)
    {
        var session = await EnsureAsync(pluginId, url, cancellationToken);
        if (session?.Authenticated != true)
        {
            throw new InvalidOperationException("Browser login is required before downloading tracker payloads.");
        }

        var current = _sessions[session.SessionId];
        var escapedUrl = JsonSerializer.Serialize(url);
        var expression = $"(async()=>{{const r=await fetch({escapedUrl},{{credentials:'include'}});if(!r.ok)throw new Error('HTTP '+r.status);const b=new Uint8Array(await r.arrayBuffer());let s='';for(let i=0;i<b.length;i+=32768)s+=String.fromCharCode(...b.subarray(i,i+32768));return btoa(s);}})()";
        var result = await Command(current, "Runtime.evaluate", new { expression, awaitPromise = true, returnByValue = true }, cancellationToken);
        var base64 = result.GetProperty("result").GetProperty("result").GetProperty("value").GetString();
        return Convert.FromBase64String(base64 ?? string.Empty);
    }

    private static async Task<JsonElement> Command(Session s, string method, object parameters, CancellationToken ct)
    {
        await s.Gate.WaitAsync(ct);
        try
        {
            var id = Interlocked.Increment(ref s.NextId);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id, method, @params = parameters }));
            await s.Socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
            while (true)
            {
                using var payload = new MemoryStream();
                var buffer = new byte[64 * 1024];
                ValueWebSocketReceiveResult part;
                do
                {
                    part = await s.Socket.ReceiveAsync(buffer.AsMemory(), ct);
                    if (part.MessageType == WebSocketMessageType.Close)
                    {
                        throw new InvalidOperationException("Chromium CDP connection closed.");
                    }

                    payload.Write(buffer, 0, part.Count);
                }
                while (!part.EndOfMessage);

                using var doc = JsonDocument.Parse(payload.ToArray());
                if (!doc.RootElement.TryGetProperty("id", out var responseId) || responseId.GetInt32() != id)
                {
                    continue;
                }

                if (doc.RootElement.TryGetProperty("error", out var error))
                {
                    throw new InvalidOperationException($"Chromium CDP command failed: {error}");
                }

                return doc.RootElement.Clone();
            }
        }
        finally
        {
            s.Gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var pair in _sessions)
        {
            await CloseTargetAsync(pair.Value.TargetId);
            await pair.Value.DisposeAsync();
        }

        _sessions.Clear();
        _pluginSessions.Clear();
        _startGate.Dispose();
        _http.Dispose();
    }

    private async Task RemoveSessionAsync(Session session)
    {
        _sessions.TryRemove(session.Id, out _);
        _pluginSessions.TryRemove(session.PluginId, out _);
        await CloseTargetAsync(session.TargetId);
        await session.DisposeAsync();
    }

    private async Task CloseTargetAsync(string targetId)
    {
        if (string.IsNullOrWhiteSpace(targetId))
        {
            return;
        }

        try
        {
            using var response = await _http.DeleteAsync(_endpoint + "/json/close/" + Uri.EscapeDataString(targetId));
        }
        catch (HttpRequestException)
        {
            // Chromium may already have closed the target during shutdown.
        }
    }

    private async Task CloseOrphanedTargetsAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(_endpoint + "/json/list", cancellationToken);
        response.EnsureSuccessStatusCode();
        using var targets = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        foreach (var target in targets.RootElement.EnumerateArray())
        {
            if (!target.TryGetProperty("type", out var type) || !string.Equals(type.GetString(), "page", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (target.TryGetProperty("id", out var id))
            {
                await CloseTargetAsync(id.GetString());
            }
        }
    }
}
