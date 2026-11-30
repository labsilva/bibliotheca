using Bibliotheca.Backend.Options;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Bibliotheca.Backend.Fetchers;

public class PlaywrightFetcher(IOptions<PlaywrightOptions> options)
{
    private static readonly HttpClient DiscoveryClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false
    }) { Timeout = TimeSpan.FromSeconds(10) };
    protected static Task<IBrowserContext> NewContextAsync(IBrowser browser) =>
        browser.NewContextAsync();

    protected PlaywrightOptions BrowserOptions => options.Value;

    protected Task<T> WithBrowserAsync<T>(Func<IBrowser, string?, Task<T>> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return RunAsync().WaitAsync(cancellationToken);

        async Task<T> RunAsync()
        {
            using var playwright = await Playwright.CreateAsync();
            // Playwright operations have no token overload. Disconnect this operation's
            // driver to interrupt in-flight navigation, including on a remote browser.
            using var registration = cancellationToken.Register(playwright.Dispose);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remote = BrowserOptions.IsPlaywrightRemoteEnabled
                    ? await PlaywrightRemoteEndpoint.DiscoverAsync(BrowserOptions.Remote, DiscoveryClient, cancellationToken)
                    : null;
                await using var browser = remote is not null
                    ? await playwright.Chromium.ConnectAsync(remote.WebSocket)
                    : await playwright.Chromium.LaunchAsync(new()
                    {
                        Headless = options.Value.Headless,
                        Channel = string.IsNullOrWhiteSpace(options.Value.Channel) ? null : options.Value.Channel,
                        Args = ["--disable-quic", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"]
                    });
                return await operation(browser, remote?.ExtractorProxy);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }
    }
}

public sealed class PageNavigationException(int statusCode, string? url = null) : Exception("Browser navigation failed.")
{
    public int StatusCode { get; } = statusCode;
    public string? Url { get; } = url;
}
