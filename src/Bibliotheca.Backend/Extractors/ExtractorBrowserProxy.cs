using System.Diagnostics;
using System.Text;
using Bibliotheca.Backend.Options;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Playwright;

namespace Bibliotheca.Backend.Extractors;

internal sealed class ExtractorBrowserProxy(Proxy settings, Process? process = null) : IAsyncDisposable
{
    public Proxy Settings { get; } = settings;

    public static async Task<ExtractorBrowserProxy> StartAsync(PlaywrightOptions options, ExtractorManifest manifest,
        string? discoveredProxy, CancellationToken token)
    {
        if (options.IsPlaywrightRemoteEnabled)
        {
            if (!Uri.TryCreate(options.ExtractorProxy ?? discoveredProxy, UriKind.Absolute, out var proxy) ||
                proxy.Scheme != Uri.UriSchemeHttp || proxy.UserInfo.Length != 0 ||
                proxy.PathAndQuery != "/" || proxy.Fragment.Length != 0)
                throw new InvalidDataException("Remote Chromium requires Playwright:ExtractorProxy to name its scoped HTTP proxy.");
            return new(CreateSettings(proxy.GetLeftPart(UriPartial.Authority), manifest));
        }

        var startInfo = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardOutput = true };
        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "egress.mjs"));
        startInfo.ArgumentList.Add("--extractor-local");
        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the extractor proxy.");
        try
        {
            if (!int.TryParse(await process.StandardOutput.ReadLineAsync(token), out var port) || port is < 1 or > 65535)
                throw new InvalidOperationException("The extractor proxy did not publish a loopback port.");
            return new(CreateSettings($"http://127.0.0.1:{port}", manifest), process);
        }
        catch
        {
            await StopAsync(process);
            throw;
        }
    }

    private static Proxy CreateSettings(string server, ExtractorManifest manifest)
    {
        var hosts = manifest.NavigationOrigins.Concat(manifest.ResourceOrigins)
            .Select(origin => new Uri(origin).IdnHost).Distinct(StringComparer.Ordinal);
        var scope = WebEncoders.Base64UrlEncode(Encoding.ASCII.GetBytes(string.Join('\n', hosts)));
        if (scope.Length is 0 or > 5000)
            throw new InvalidDataException("Extractor browser origin scope is outside the proxy limits.");
        return new() { Server = server, Username = "extractor", Password = scope, Bypass = "<-loopback>" };
    }

    public ValueTask DisposeAsync() => process is null ? ValueTask.CompletedTask : StopAsync(process);

    private static async ValueTask StopAsync(Process child)
    {
        using (child)
        {
            try { child.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (child.HasExited) { }
            await child.WaitForExitAsync();
        }
    }
}
