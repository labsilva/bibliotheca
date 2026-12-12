using System.Net;
using System.Text;
using System.Text.Json;
using Bibliotheca.Backend.Extractors;
using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Options;
using Bibliotheca.Backend.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

const string Isbn = "9780140328721";
if (args.Contains("--split", StringComparer.Ordinal))
{
    using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(2) };
    using var readiness = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (true)
    {
        try
        {
            using var response = await client.GetAsync("http://localhost:5500/api/health", readiness.Token);
            if (response.IsSuccessStatusCode)
            {
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(readiness.Token));
                if (body.RootElement.GetProperty("ready").GetBoolean())
                    break;
            }
        }
        catch (HttpRequestException) when (!readiness.IsCancellationRequested) { }
        catch (OperationCanceledException) when (!readiness.IsCancellationRequested) { }
        await Task.Delay(250, readiness.Token);
    }
}
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
var playwright = configuration.GetSection("Playwright");
if (string.IsNullOrWhiteSpace(playwright["Remote"]))
    throw new InvalidOperationException("The deployed smoke test requires a Playwright endpoint.");
var registrations = new ServiceCollection().AddLogging().AddOptions();
registrations.Configure<PlaywrightOptions>(playwright);
registrations.AddExtractors(configuration, AppContext.BaseDirectory);
registrations.AddHttpClient("googleBooks").ConfigurePrimaryHttpMessageHandler(() => new UpstreamFixture());
registrations.AddHttpClient(ExtractorRuntime.FixtureClientName).ConfigurePrimaryHttpMessageHandler(() => new UpstreamFixture());
registrations.AddSingleton(services => new ExtractorRuntime(
    services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PlaywrightOptions>>(),
    services.GetRequiredService<IHttpClientFactory>()));

await using var services = registrations.BuildServiceProvider();
var packages = services.GetServices<ExtractorDefinition>().Select(item => item.Manifest.Id).Order().ToArray();
if (!packages.SequenceEqual(["abebooks", "amazon", "bertrand", "biblio", "goodreads", "googlebooks", "hardcover", "isbndb", "openlibrary", "sitiodolivro", "wook"]))
    throw new InvalidOperationException("The deployed package inventory is incorrect.");

var provider = services.GetServices<IExternalEditionProvider>().Single(item => item.Id == "googleBooks");
var editions = await provider.SearchAsync("Fixture edition", null, 2, "smoke-key", deadline.Token);
if (editions is not [{ ExternalId: "volume_fixture", Isbn: Isbn }])
    throw new InvalidOperationException("The deployed API package did not return the fixture edition.");

var books = services.GetServices<IBookFetcher>().OfType<JavaScriptExtractorFetcher>();
var book = await books.Single(item => item.Id == "wook").FetchBookAsync(Isbn, deadline.Token);
if (!book.Success || book.Isbn != Isbn || book.Title != "Fixture edition")
    throw new InvalidOperationException("The deployed browser package did not return the fixture metadata.");

var covers = services.GetServices<ICoverFetcher>().OfType<JavaScriptExtractorFetcher>().ToArray();
foreach (var id in new[] { "amazon", "isbndb" })
{
    var cover = await covers.Single(item => item.Id == id).FetchCoverAsync(Isbn, deadline.Token);
    if (!cover.Success || cover.MimeType != "image/png" || !cover.Image.SequenceEqual(UpstreamFixture.Image))
        throw new InvalidOperationException($"The deployed cover package '{id}' did not return the fixture image.");
}

Console.WriteLine("Bundled inventory and deployed API, Playwright metadata and Playwright cover fixtures passed.");

internal sealed class UpstreamFixture : HttpMessageHandler
{
    internal static readonly byte[] Image = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1sAAAAASUVORK5CYII=");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var url = request.RequestUri!;
        var response = url.IdnHost switch
        {
            "www.googleapis.com" when url.AbsolutePath == "/books/v1/volumes" &&
                Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(url.Query)["key"] == "smoke-key" => Text("""
                    {"items":[{"id":"volume_fixture","volumeInfo":{"title":"Fixture edition",
                    "industryIdentifiers":[{"type":"ISBN_13","identifier":"9780140328721"}]}}]}
                    """, "application/json"),
            "www.wook.pt" when url.AbsolutePath == "/pesquisa" => new HttpResponseMessage(HttpStatusCode.Redirect)
                { Headers = { Location = new Uri("/livro/fixture/12", UriKind.Relative) } },
            "www.wook.pt" when url.AbsolutePath == "/livro/fixture/12" => Text("""
                <table><caption><p class="font-medium">Fixture edition</p></caption>
                <tr><td>ISBN</td><td>9780140328721</td></tr></table>
                """, "text/html"),
            "www.amazon.com" when url.AbsolutePath == "/s" => Text("""
                <div data-component-type="s-search-result" data-asin="9780140328721"><h2>Fixture edition</h2>
                  <img class="s-image" src="https://m.media-amazon.com/fixture.png"></div>
                """, "text/html"),
            "isbndb.com" when url.AbsolutePath == "/book/9780140328721" => Text("""
                <h1>Fixture edition</h1><meta property="book:isbn" content="9780140328721">
                <div class="artwork"><img src="https://images.isbndb.com/fixture.png"></div>
                """, "text/html"),
            "m.media-amazon.com" or "images.isbndb.com" when url.AbsolutePath == "/fixture.png" =>
                new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new ByteArrayContent(Image) { Headers = { ContentType = new("image/png") } } },
            _ => throw new InvalidDataException("Unexpected request from an extractor smoke fixture.")
        };
        return Task.FromResult(response);
    }

    private static HttpResponseMessage Text(string value, string contentType) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, contentType) };
}
