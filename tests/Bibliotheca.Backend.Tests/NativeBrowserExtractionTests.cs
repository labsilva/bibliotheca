using System.Collections.Concurrent;
using System.Net;
using Bibliotheca.Backend.Extractors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Playwright;

namespace Bibliotheca.Backend.Tests;

public sealed class NativeBrowserExtractionTests
{
    private const string CatalogueOrigin = "http://catalogue.fixture.invalid";
    private const string BlockedOrigin = "http://outside.fixture.invalid";

    [JavaScriptExtractorTests.ExtractorBrowserFact]
    public async Task NativeBrowserHandlesRedirectCookiesAndCannotLeaveTheCatalogueFixture()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        var accepted = new ConcurrentQueue<(string Path, string Cookie, string UserAgent)>();
        var rejected = new ConcurrentQueue<string>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Configure(new ConfigurationBuilder().Build());
            options.Listen(IPAddress.Loopback, 0);
        });
        await using var fixture = builder.Build();

        // This loopback server acts as a closed proxy. It synthesizes each
        // fixture response and has no code that forwards a request.
        fixture.Run(async context =>
        {
            var request = context.Request;
            var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
            if (!Uri.TryCreate(rawTarget, UriKind.Absolute, out var target) ||
                target.GetLeftPart(UriPartial.Authority) != CatalogueOrigin ||
                !HttpMethods.IsGet(request.Method))
            {
                rejected.Enqueue(rawTarget ?? "");
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            accepted.Enqueue((target.AbsolutePath, request.Headers.Cookie.ToString(),
                request.Headers.UserAgent.ToString()));
            switch (target.AbsolutePath)
            {
                case "/search":
                    context.Response.Headers.SetCookie = "fixture-session=ok; Path=/; HttpOnly";
                    context.Response.Redirect("/edition");
                    break;
                case "/edition" when request.Cookies["fixture-session"] == "ok":
                    context.Response.ContentType = "text/html";
                    await context.Response.WriteAsync("<h1>Fixture edition</h1>", context.RequestAborted);
                    break;
                case "/leaves-catalogue":
                    context.Response.Redirect(BlockedOrigin + "/edition");
                    break;
                default:
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    break;
            }
        });
        await fixture.StartAsync(token);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var proxy = new Uri(Assert.Single(fixture.Urls));
        const string isbn = "9780140328721";
        var manifest = new ExtractorManifest("native-fixture", 1, "extract.js", ["metadata"], [CatalogueOrigin], []);
        var definition = new ExtractorDefinition(manifest, """
            async function extract(host, operation, isbn) {
                if (!await host.goto("http://catalogue.fixture.invalid/search")) return null;
                return { isbn, title: (await host.text("h1"))[0] };
            }
            """, 6);
        var edition = await ExtractorRuntime.RunNativeFixtureAsync(browser, proxy, definition, isbn, token);
        Assert.NotNull(edition);
        Assert.Equal(CatalogueOrigin + "/edition", edition.Source.AbsoluteUri);
        Assert.Equal("Fixture edition", edition.Title);
        Assert.Contains(accepted, request => request.Path == "/search" && request.Cookie == "");
        Assert.Contains(accepted, request => request.Path == "/edition" &&
            request.Cookie == "fixture-session=ok" && request.UserAgent.Contains("Chrome/", StringComparison.Ordinal));

        var redirected = definition with { Script = """
            async function extract(host) {
                await host.goto("http://catalogue.fixture.invalid/leaves-catalogue");
                return null;
            }
            """ };
        var blocked = await Assert.ThrowsAsync<HttpRequestException>(() =>
            ExtractorRuntime.RunNativeFixtureAsync(browser, proxy, redirected, isbn, token));
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Contains(BlockedOrigin + "/edition", rejected);
        Assert.Equal(1, accepted.Count(request => request.Path == "/edition"));
    }
}
