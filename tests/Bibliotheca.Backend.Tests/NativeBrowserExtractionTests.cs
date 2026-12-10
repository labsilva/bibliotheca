using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bibliotheca.Backend.Extractors;
using Bibliotheca.Backend.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Bibliotheca.Backend.Tests;

public sealed class NativeBrowserExtractionTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aWZsAAAAASUVORK5CYII=");

    [JavaScriptExtractorTests.ExtractorBrowserFact]
    public async Task ProvidersUseNativeHttpsCookiesAndCoversThroughTheScopedProxy()
    {
        const string origin = "https://www.bertrand.pt";
        const string cover = "https://img.bertrand.pt";
        const string frame = "https://frame.catalogue.fixture.invalid";
        const string wook = "https://www.wook.pt";
        const string wookCdn = "https://img.wook.pt";
        const string redirectedWookIsbn = "9789720046833";
        const string isbn = "9780140328721";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Bibliotheca fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var requests = new ConcurrentQueue<(string Host, string Path)>();
        var slowRequestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowRequestClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Configure(new ConfigurationBuilder().Build());
            options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate));
        });
        await using var fixture = builder.Build();
        fixture.Run(async context =>
        {
            var input = context.Request;
            requests.Enqueue((input.Host.Host, input.Path.Value!));
            var session = input.Cookies["bertrand-session"] == "fixture";
            var wookSession = input.Cookies["wook-session"] == "fixture";
            switch ((input.Host.Host, input.Path.Value))
            {
                case ("www.bertrand.pt", "/challenge"):
                    context.Response.StatusCode = 403;
                    context.Response.Headers["cf-mitigated"] = "challenge";
                    context.Response.ContentType = "text/html";
                    await context.Response.WriteAsync("<script src='/challenge-script'></script>", context.RequestAborted);
                    break;
                case ("www.bertrand.pt", "/pesquisa/" + isbn):
                    context.Response.Headers.SetCookie = "bertrand-session=fixture; Domain=bertrand.pt; Path=/; Secure; HttpOnly";
                    context.Response.Redirect("/livro/fixture/12");
                    break;
                case ("www.bertrand.pt", "/livro/fixture/12") when session:
                    context.Response.ContentType = "text/html";
                    await context.Response.WriteAsync($$"""
                        <script type="application/ld+json">{"name":"Fixture Bertrand","isbn":"{{isbn}}","image":"{{cover}}/cover.png"}</script>
                        <a href="/select">Choose edition</a>
                        """, context.RequestAborted);
                    break;
                case ("www.bertrand.pt", "/select") when session:
                    context.Response.Redirect("/selected");
                    break;
                case ("www.bertrand.pt", "/selected") when session:
                    context.Response.ContentType = "text/html";
                    await context.Response.WriteAsync("<h1>Selected edition</h1>", context.RequestAborted);
                    break;
                case ("img.bertrand.pt", "/cover.png") when session:
                    context.Response.ContentType = "image/png";
                    context.Response.ContentLength = Png.Length;
                    await context.Response.Body.WriteAsync(Png, context.RequestAborted);
                    break;
                case ("www.bertrand.pt", "/frames"):
                    context.Response.ContentType = "text/html";
                    await context.Response.WriteAsync($$"""
                        <h1>Page</h1><iframe src="{{frame}}/frame" onload="document.querySelector('h1').textContent='Frame loaded'"></iframe>
                        """, context.RequestAborted);
                    break;
                case ("frame.catalogue.fixture.invalid", "/frame"):
                    context.Response.ContentType = "text/html";
                    await context.Response.WriteAsync($"<img src='{cover}/resource-redirect'>", context.RequestAborted);
                    break;
                case ("img.bertrand.pt", "/resource-redirect"):
                    context.Response.Redirect(origin + "/forbidden-resource");
                    break;
                case ("www.bertrand.pt", "/redirect-to-cdn"):
                    context.Response.Redirect(cover + "/forbidden-document");
                    break;
                case ("www.bertrand.pt", "/redirect-outside"):
                    context.Response.Redirect("https://outside.catalogue.fixture.invalid/forbidden-document");
                    break;
                case ("www.bertrand.pt", "/slow"):
                    slowRequestStarted.TrySetResult();
                    using (context.RequestAborted.Register(() => slowRequestClosed.TrySetResult()))
                    {
                        try { await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted); }
                        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
                    }
                    break;
                case ("www.wook.pt", "/pesquisa") when input.Query["keyword"] == redirectedWookIsbn:
                    context.Response.Redirect("https://www.google.pt/forbidden-wook");
                    break;
                case ("www.wook.pt", "/pesquisa") when input.Query["keyword"] == "Fixture title":
                    context.Response.ContentType = "text/html";
                    await context.Response.WriteAsync($$"""
                        <main id="search-results">
                          <article data-isbn="{{isbn}}"><h2><a href="/livro/fixture/34">Valid ISBN</a></h2></article>
                          <article data-isbn="9780140328722"><h2><a href="/livro/fixture/35">Invalid checksum</a></h2></article>
                          <article data-isbn="4006381333931"><h2><a href="/livro/fixture/36">Non-ISBN EAN</a></h2></article>
                        </main>
                        """, context.RequestAborted);
                    break;
                case ("www.wook.pt", "/pesquisa") when input.Query["keyword"] == isbn:
                    context.Response.Headers.SetCookie = "wook-session=fixture; Domain=wook.pt; Path=/; Secure; HttpOnly";
                    context.Response.ContentType = "text/html";
                    await context.Response.WriteAsync("""
                        <main id="search-results"><a href="/livro/fixture/34">Fixture Wook</a></main>
                        """, context.RequestAborted);
                    break;
                case ("www.wook.pt", "/livro/fixture/34") when wookSession:
                    context.Response.Redirect("/livro/fixture-wook/34");
                    break;
                case ("www.wook.pt", "/livro/fixture-wook/34") when wookSession:
                    context.Response.ContentType = "text/html";
                    await context.Response.WriteAsync($$"""
                        <meta property="og:image" content="{{wookCdn}}/wook-cover.png">
                        <table><caption><p class="font-medium">Fixture Wook</p></caption>
                        <tr><td>ISBN</td><td>{{isbn}}</td></tr></table>
                        """, context.RequestAborted);
                    break;
                case ("img.wook.pt", "/wook-cover.png") when wookSession:
                    context.Response.ContentType = "image/png";
                    context.Response.ContentLength = Png.Length;
                    await context.Response.Body.WriteAsync(Png, context.RequestAborted);
                    break;
                default:
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    break;
            }
        });
        await fixture.StartAsync(token);

        // Pin the fixture certificate in this Chromium process. The runtime
        // connects over Playwright's normal discovery and WebSocket endpoints.
        var certificatePin = Convert.ToBase64String(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
        var proxyStart = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var argument in new[] { "--input-type=module", "-e", """
            import net from 'node:net'
            import { createServer } from 'node:http'
            import { pathToFileURL } from 'node:url'
            const { startEgress } = await import(pathToFileURL(process.argv[1]))
            const { chromium } = await import(pathToFileURL(process.argv[3]))
            const proxy = await startEgress('127.0.0.1', { port: 0, scoped: true,
              resolve: async name => [
                'www.bertrand.pt', 'img.bertrand.pt', 'frame.catalogue.fixture.invalid',
                'outside.catalogue.fixture.invalid', 'www.wook.pt', 'img.wook.pt', 'www.google.pt'
              ].includes(name)
                ? [{ address: '8.8.8.8' }] : [],
              connect: () => net.connect({ host: '127.0.0.1', port: Number(process.argv[2]) }) })
            const proxyOrigin = 'http://127.0.0.1:' + proxy.address().port
            const browser = await chromium.launchServer({ host: '127.0.0.1', headless: true,
              proxy: { server: proxyOrigin },
              args: ['--site-per-process', '--ignore-certificate-errors-spki-list=' + process.argv[4]] })
            const ws = new URL(browser.wsEndpoint())
            const server = createServer((_, response) => response.end(JSON.stringify({
              wsPath: ws.pathname, port: Number(ws.port), extractorProxy: proxyOrigin
            })))
            await new Promise(resolve => server.listen(0, '127.0.0.1', resolve))
            console.log('http://127.0.0.1:' + server.address().port + '/endpoint')
            """, Path.Combine(AppContext.BaseDirectory, "egress.mjs"), new Uri(Assert.Single(fixture.Urls)).Port.ToString(),
            Path.Combine(AppContext.BaseDirectory, ".playwright", "package", "index.mjs"), certificatePin })
            proxyStart.ArgumentList.Add(argument);
        using var proxyProcess = Process.Start(proxyStart)!;
        try
        {
            var endpoint = await proxyProcess.StandardOutput.ReadLineAsync(token);
            var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions { Remote = endpoint! }));
            var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "extractor-fixture", "extract.js"), token);
            var manifest = new ExtractorManifest("bertrand", 1, "extract.js", ["cover"], [origin], [origin, cover]);
            var definition = new ExtractorDefinition(manifest, script, 6);
            var result = await runtime.RunAsync(definition, "cover", isbn, token);
            Assert.NotNull(result);
            Assert.Equal("Fixture Bertrand", result.Title);
            Assert.Equal(origin + "/livro/fixture/12", result.Source.AbsoluteUri);
            Assert.Equal(Png, result.Cover?.Image);

            var interactive = definition with { Script = $$"""
                async function extract(host, operation, isbn) {
                    await host.goto("{{origin}}/pesquisa/{{isbn}}");
                    await host.click("a[href='/select']");
                    await host.waitForSelector("h1:has-text('Selected edition')");
                    return { isbn, title: (await host.text("h1"))[0] };
                }
                """ };
            var selected = await runtime.RunAsync(interactive, "metadata", isbn, token);
            Assert.Equal(origin + "/selected", selected?.Source.AbsoluteUri);
            Assert.Equal("Selected edition", selected?.Title);

            foreach (var redirect in new[] { "redirect-outside", "redirect-to-cdn" })
            {
                var blocked = definition with { Script = $$"""
                    async function extract(host) { await host.goto("{{origin}}/{{redirect}}"); return null; }
                    """ };
                Assert.Contains("redirect", (await Assert.ThrowsAsync<InvalidDataException>(() =>
                    runtime.RunAsync(blocked, "metadata", isbn, token))).Message);
            }
            Assert.DoesNotContain(requests, entry => entry.Path == "/forbidden-document");

            var challenged = definition with { Script = $$"""
                async function extract(host) { await host.goto("{{origin}}/challenge"); return null; }
                """ };
            var challengeError = await Assert.ThrowsAsync<InvalidDataException>(() =>
                runtime.RunAsync(challenged, "metadata", isbn, token));
            Assert.Equal("upstream_challenge", ExtractorFailureReason.Classify(challengeError));
            Assert.DoesNotContain(requests, entry => entry.Path == "/challenge-script");

            var slow = definition with { Script = $$"""
                async function extract(host) { await host.goto("{{origin}}/slow"); return null; }
                """ };
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var pending = runtime.RunAsync(slow, "metadata", isbn, stop.Token);
                await slowRequestStarted.Task.WaitAsync(token);
                await stop.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(token));
                await slowRequestClosed.Task.WaitAsync(token);
            }

            var framed = new ExtractorDefinition(manifest with
            {
                Operations = ["metadata"], NavigationOrigins = [origin, frame], ResourceOrigins = [cover]
            }, $$"""
                async function extract(host, operation, isbn) {
                    await host.goto("{{origin}}/frames");
                    await host.waitForSelector("h1:has-text('Frame loaded')");
                    return { isbn, title: (await host.text("h1"))[0] };
                }
                """, 6);
            var framedResult = await runtime.RunAsync(framed, "metadata", isbn, token);
            Assert.Equal("Frame loaded", framedResult?.Title);
            Assert.Contains(("frame.catalogue.fixture.invalid", "/frame"), requests);
            Assert.Contains(("img.bertrand.pt", "/resource-redirect"), requests);
            Assert.DoesNotContain(("www.bertrand.pt", "/forbidden-resource"), requests);

            var wookScript = await File.ReadAllTextAsync(
                Path.Combine(AppContext.BaseDirectory, "provider-fixtures", "wook", "extract.js"), token);
            var wookDefinition = new ExtractorDefinition(
                new("wook", 1, "extract.js", ["metadata", "cover", "editionSearch"], [wook], [wook, wookCdn]), wookScript, 5);
            var editions = await new JavaScriptEditionProvider(wookDefinition, runtime).SearchAsync("Fixture title", null, 3, null, token);
            Assert.Collection(editions,
                edition => Assert.Equal(isbn, edition.Isbn),
                edition => Assert.Null(edition.Isbn),
                edition => Assert.Null(edition.Isbn));
            var wookResult = await runtime.RunAsync(wookDefinition, "cover", isbn, token);
            Assert.NotNull(wookResult);
            Assert.Equal(isbn, wookResult.Isbn);
            Assert.Equal("Fixture Wook", wookResult.Title);
            Assert.Equal(wook + "/livro/fixture-wook/34", wookResult.Source.AbsoluteUri);
            Assert.Equal(Png, wookResult.Cover?.Image);
            Assert.Contains(("www.wook.pt", "/pesquisa"), requests);
            Assert.Contains(("img.wook.pt", "/wook-cover.png"), requests);
            Assert.Contains("redirect", (await Assert.ThrowsAsync<InvalidDataException>(() =>
                runtime.RunAsync(wookDefinition, "metadata", redirectedWookIsbn, token))).Message);
            Assert.DoesNotContain(requests, entry => entry.Host == "www.google.pt");
        }
        finally
        {
            if (!proxyProcess.HasExited) proxyProcess.Kill(entireProcessTree: true);
            await proxyProcess.WaitForExitAsync();
        }
    }
}
