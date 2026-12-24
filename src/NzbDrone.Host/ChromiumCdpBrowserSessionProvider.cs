using System;
using System.Collections.Concurrent;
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
        public DateTime Created { get; init; }
        public DateTime Expires { get; init; }
        public ClientWebSocket Socket { get; init; }
        public int NextId;
        public async ValueTask DisposeAsync() { if (Socket.State == WebSocketState.Open) await Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "shutdown", CancellationToken.None); Socket.Dispose(); }
    }

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, Session> _sessions = new();
    private readonly string _endpoint;
    private readonly TimeSpan _lifetime = TimeSpan.FromMinutes(10);

    public ChromiumCdpBrowserSessionProvider(IHttpClientFactory factory)
    {
        _http = factory.CreateClient();
        var port = Environment.GetEnvironmentVariable("SEEDARR__CHROMIUM_CDP_PORT") ?? "9222";
        _endpoint = $"http://127.0.0.1:{port}";
    }

    public async Task<BrowserSessionInfo> StartAsync(string pluginId, string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, _endpoint + "/json/new?" + Uri.EscapeDataString(url ?? "about:blank"));
        using var response = await _http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var targets = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var ws = targets.RootElement.GetProperty("webSocketDebuggerUrl").GetString();
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(ws), cancellationToken);
        var now = DateTime.UtcNow;
        var session = new Session { Id = Guid.NewGuid().ToString("N"), PluginId = pluginId, Created = now, Expires = now + _lifetime, Socket = socket };
        _sessions[session.Id] = session;
        await Command(session, "Page.enable", null, cancellationToken);
        await Command(session, "Page.navigate", new { url }, cancellationToken);
        return await GetAsync(session.Id, cancellationToken);
    }

    public async Task<BrowserSessionInfo> GetAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(sessionId, out var s) || s.Expires <= DateTime.UtcNow) return null;
        var result = await Command(s, "Runtime.evaluate", new { expression = "JSON.stringify({url:location.href,auth:!!document.body && !/login|sign in/i.test(document.title+' '+location.pathname)})", returnByValue = true }, cancellationToken);
        var value = result.GetProperty("result").GetProperty("result").GetProperty("value").GetString();
        using var doc = JsonDocument.Parse(value);
        var auth = doc.RootElement.GetProperty("auth").GetBoolean();
        return new BrowserSessionInfo(s.Id, s.PluginId, auth ? "authenticated" : "login_required", doc.RootElement.GetProperty("url").GetString(), s.Created, s.Expires, auth);
    }

    public async Task SendInputAsync(string sessionId, BrowserInput input, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(sessionId, out var s) || s.Expires <= DateTime.UtcNow) throw new InvalidOperationException("Browser session expired.");
        var method = input.Type?.ToLowerInvariant() switch { "mouse" or "click" => "Input.dispatchMouseEvent", "key" => "Input.dispatchKeyEvent", "text" => "Input.insertText", _ => throw new ArgumentException("Unsupported input type.") };
        object parameters = method == "Input.dispatchMouseEvent" ? new { type = "mousePressed", x = input.X, y = input.Y, button = "left", clickCount = 1 } : method == "Input.dispatchKeyEvent" ? new { type = "keyDown", key = input.Key, text = input.Text } : new { text = input.Text };
        await Command(s, method, parameters, cancellationToken);
    }

    public async Task<byte[]> ScreenshotAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(sessionId, out var s) || s.Expires <= DateTime.UtcNow) throw new InvalidOperationException("Browser session expired.");
        var result = await Command(s, "Page.captureScreenshot", new { format = "png" }, cancellationToken);
        return Convert.FromBase64String(result.GetProperty("result").GetProperty("data").GetString());
    }

    private static async Task<JsonElement> Command(Session s, string method, object parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref s.NextId);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id, method, @params = parameters }));
        await s.Socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
        var buffer = new byte[1024 * 1024];
        while (true)
        {
            var count = 0;
            WebSocketReceiveResult part;
            do { part = await s.Socket.ReceiveAsync(buffer.AsMemory(count), ct); count += part.Count; } while (!part.EndOfMessage);
            using var doc = JsonDocument.Parse(buffer.AsSpan(0, count));
            if (doc.RootElement.TryGetProperty("id", out var responseId) && responseId.GetInt32() == id)
            {
                return doc.RootElement.Clone();
            }
        }
    }

    public async ValueTask DisposeAsync() { foreach (var pair in _sessions) await pair.Value.DisposeAsync(); _sessions.Clear(); _http.Dispose(); }
}
