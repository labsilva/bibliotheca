using System.Net.Http.Json;

namespace Bibliotheca.Backend.Fetchers;

public static class PlaywrightRemoteEndpoint
{
    public static async Task<string> ResolveAsync(string remote, HttpClient client, CancellationToken cancellationToken) =>
        (await DiscoverAsync(remote, client, cancellationToken)).WebSocket;

    internal static async Task<RemoteBrowser> DiscoverAsync(string remote, HttpClient client, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(remote, UriKind.Absolute, out var address))
            throw new InvalidOperationException("Playwright remote endpoint must be an absolute URL.");
        if (address.Scheme is "ws" or "wss") return new(remote, null);
        if (address.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Unsupported Playwright remote endpoint scheme.");

        var endpoint = await client.GetFromJsonAsync<BrowserEndpoint>(address, cancellationToken);
        if (endpoint is null || endpoint.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(endpoint.WsPath) ||
            !endpoint.WsPath.StartsWith('/') || endpoint.WsPath.StartsWith("//") ||
            endpoint.WsPath.IndexOfAny(['?', '#', '\\']) >= 0)
            throw new InvalidOperationException("The browser service returned an invalid endpoint.");

        // The browser cannot redirect the WebSocket connection to another host.
        var webSocket = new UriBuilder(address.Scheme == "https" ? "wss" : "ws", address.Host, endpoint.Port)
            { Path = endpoint.WsPath }.Uri.AbsoluteUri;
        return new(webSocket, endpoint.ExtractorProxy);
    }

    internal sealed record RemoteBrowser(string WebSocket, string? ExtractorProxy);
    private sealed record BrowserEndpoint(string WsPath, int Port, string? ExtractorProxy);
}
