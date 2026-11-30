using System.Collections.Concurrent;
using System.Text.Json;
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
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Proxy = new() { Server = Assert.Single(fixture.Urls) }
        });
        await using var browserContext = await browser.NewContextAsync(new()
        {
            ServiceWorkers = ServiceWorkerPolicy.Block,
            AcceptDownloads = false
        });
        var page = await browserContext.NewPageAsync();
        const string bindings = """
            goto: async url => parse(await call("goto", url, "")),
            text: async selector => parse(await call("text", selector, ""))
            """;
        var result = await JintExtractorExecutor.EvaluateAsync("""
            async function extract(host) {
                const url = await host.goto("http://catalogue.fixture.invalid/search");
                return { url, title: (await host.text("h1"))[0] };
            }
            """, "editionSearch", "fixture", async (method, input, _) =>
        {
            if (method == "text")
                return JsonSerializer.Serialize(await page.Locator(input).AllTextContentsAsync());
            if (method != "goto" || input != CatalogueOrigin + "/search")
                throw new InvalidOperationException("Unexpected fixture host call.");

            var response = await page.GotoAsync(input, new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            Assert.Equal(StatusCodes.Status200OK, response?.Status);
            return JsonSerializer.Serialize(page.Url);
        }, token, hostBindings: bindings);

        using var edition = JsonDocument.Parse(result);
        Assert.Equal(CatalogueOrigin + "/edition", edition.RootElement.GetProperty("url").GetString());
        Assert.Equal("Fixture edition", edition.RootElement.GetProperty("title").GetString());
        Assert.Contains(accepted, request => request.Path == "/search" && request.Cookie == "");
        Assert.Contains(accepted, request => request.Path == "/edition" &&
            request.Cookie == "fixture-session=ok" && request.UserAgent.Contains("Chrome/", StringComparison.Ordinal));

        var blocked = await page.GotoAsync(CatalogueOrigin + "/leaves-catalogue");
        Assert.Equal(StatusCodes.Status403Forbidden, blocked?.Status);
        Assert.Contains(BlockedOrigin + "/edition", rejected);
        Assert.Equal(1, accepted.Count(request => request.Path == "/edition"));
    }
}
