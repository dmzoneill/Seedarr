using System;
using System.Threading;
using System.Threading.Tasks;

namespace NzbDrone.Core.Hnr;

public sealed record BrowserSessionInfo(string SessionId, string PluginId, string Status, string Url, DateTime CreatedAt, DateTime ExpiresAt, bool Authenticated, string Error = null);
public sealed record BrowserInput(string Type, double X = 0, double Y = 0, string Key = null, string Text = null, double DeltaX = 0, double DeltaY = 0);

public interface IHnrBrowserSessionProvider : IAsyncDisposable
{
    Task<BrowserSessionInfo> StartAsync(string pluginId, string url, CancellationToken cancellationToken);
    Task<BrowserSessionInfo> EnsureAsync(string pluginId, string url, CancellationToken cancellationToken);
    Task<BrowserSessionInfo> GetAsync(string sessionId, CancellationToken cancellationToken);
    Task SendInputAsync(string sessionId, BrowserInput input, CancellationToken cancellationToken);
    Task<byte[]> ScreenshotAsync(string sessionId, CancellationToken cancellationToken);
    Task<string> FetchHtmlAsync(string pluginId, string url, CancellationToken cancellationToken);
    Task<byte[]> DownloadAsync(string pluginId, string url, CancellationToken cancellationToken);
}
