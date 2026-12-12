using System.Net;
using System.Text.Json;
using Bibliotheca.Backend.Extractors;
using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Options;
using Bibliotheca.Backend.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;

namespace Bibliotheca.Backend.Tests;

public class JavaScriptExtractorTests
{
    private const string Isbn = "9782047330081";
    private const string Origin = "https://www.bertrand.pt";
    private const string Product = Origin + "/livro/example/1";

    [Theory]
    [InlineData("""{"isbn":"9789722536486","title":"Wrong edition"}""")]
    [InlineData("""{"isbn":"9782047330081","title":"Example","source":"https://other.example/"}""")]
    [InlineData("""{"isbn":"9782047330081","title":" "}""")]
    public async Task InvalidScriptResultKeepsMetadataFallback(string result)
    {
        var invalid = new ResultFetcher(result);
        var fallback = new ResultFetcher("""{"isbn":"9782047330081","title":"Fallback"}""");
        var service = new FetchBookService([invalid, fallback], NullLogger<FetchBookService>.Instance);

        var book = await service.ExecuteAsync(new() { Isbn = Isbn, FailOnProviderErrors = true });
        Assert.Equal("Fallback", book.Title);
    }

    [Fact]
    public async Task ProhibitedRedirectIsNeverSent()
    {
        using var handler = new FixtureHandler((string _) => new(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("https://other.example/forbidden") }
        });
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ExtractorTransport.SendAsync(client, new(Product), [Origin], 4_096, HttpMethod.Get, null, null, default));
        Assert.Equal([Product], handler.Requests);
    }

    [Fact]
    public async Task PendingPromiseHonorsDeadline()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => JintExtractorExecutor.EvaluateAsync(
            "async function extract() { await new Promise(() => {}); }", "metadata", Isbn,
            (_, _, _) => throw new InvalidOperationException(), deadline.Token));
    }

    [Fact]
    public async Task JintMemoryLimitStillAppliesAfterAnAsynchronousHostCall()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<Jint.Runtime.MemoryLimitExceededException>(() => JintExtractorExecutor.EvaluateAsync(
            """
            async function extract(host) {
                await host.goto("https://www.bertrand.pt/");
                const value = "x".repeat(20 * 1024 * 1024);
                return value.length;
            }
            """, "metadata", Isbn, async (_, _, _) =>
            {
                await Task.Yield();
                return "null";
            }, deadline.Token, hostBindings: ExtractorSession.HostBindings));
    }

    [Fact]
    public void PackageDiscoveryReadsUpdatedScriptAndHonoursDeploymentOriginRestrictions()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var provider = root.CreateSubdirectory("bertrand");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "extractor-fixture", "manifest.json"),
                Path.Combine(provider.FullName, "manifest.json"));
            var script = Path.Combine(provider.FullName, "extract.js");
            var settings = new Dictionary<string, string?> { ["Directory"] = root.FullName };
            File.WriteAllText(script, "first");
            var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var first = Assert.Single(ExtractorCatalog.Load(config, root.FullName));
            File.WriteAllText(script, "second");
            var second = Assert.Single(ExtractorCatalog.Load(config, root.FullName));
            Assert.Equal("first", first.Script);
            Assert.Equal("second", second.Script);
            config["Providers:bertrand:ResourceOrigins:0"] = "https://other.example";
            Assert.Throws<InvalidDataException>(() => ExtractorCatalog.Load(config, root.FullName));
        }
        finally { root.Delete(recursive: true); }
    }

    [ExtractorBrowserFact]
    public async Task FailureScreenshotRequiresDevelopmentAndOptIn()
    {
        var root = Directory.CreateTempSubdirectory("bibliotheca-screenshots-");
        try
        {
            const string output = "failure-images";
            var directory = Path.Combine(root.FullName, output);
            var status = HttpStatusCode.Forbidden;
            var clients = new FixtureClientFactory(_ => new HttpResponseMessage(status)
            {
                Content = new StringContent("<h1>Upstream fixture</h1>", System.Text.Encoding.UTF8, "text/html")
            });
            var definition = new ExtractorDefinition(new("fixture", 1, "extract.js", ["metadata"], [Origin], []),
                $$"""
                async function extract(host) {
                    await host.goto("{{Product}}");
                    return null;
                }
                """, 6);
            var settings = new PlaywrightOptions { DiagnosticsDirectory = output };
            var environment = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
            {
                ContentRootPath = root.FullName,
                EnvironmentName = "Development"
            };
            var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(settings),
                clients, environment: environment);

            await ExpectForbiddenAsync();
            Assert.False(Directory.Exists(directory));
            settings.CaptureScreenshotsOnFailure = true;
            environment.EnvironmentName = "Production";
            await ExpectForbiddenAsync();
            Assert.False(Directory.Exists(directory));

            environment.EnvironmentName = "Development";
            status = HttpStatusCode.NotFound;
            Assert.Null(await runtime.RunAsync(definition, "metadata", Isbn, default));
            Assert.False(Directory.Exists(directory));

            status = HttpStatusCode.Forbidden;
            await ExpectForbiddenAsync();
            var image = Assert.Single(Directory.GetFiles(directory, "fixture-metadata-*.png"));
            var bytes = await File.ReadAllBytesAsync(image);
            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, bytes[..8]);

            // A failed disk write cannot replace the upstream error.
            settings.DiagnosticsDirectory = image;
            await ExpectForbiddenAsync();

            async Task ExpectForbiddenAsync()
            {
                var failure = await Assert.ThrowsAsync<HttpRequestException>(
                    () => runtime.RunAsync(definition, "metadata", Isbn, default));
                Assert.Equal(HttpStatusCode.Forbidden, failure.StatusCode);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [ExtractorBrowserFact]
    public async Task BertrandReadsConfirmedEditionMetadataAndCover()
    {
        const string search = Origin + "/pesquisa/" + Isbn;
        const string wrongProduct = Origin + "/livro/wrong/2";
        const string coverUrl = Origin + "/cover.png";
        var coverBytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        var pages = new Dictionary<string, string>
        {
            [search] = """
                <a href="/livro/wrong/2">Wrong edition</a>
                <a href="/livro/example/1">Matching edition</a>
                <img src="https://other.example/no">
                """,
            [wrongProduct] = """
                <script type="application/ld+json">{"isbn":"9789722536486","name":"Wrong"}</script>
                """,
            [Product] = """
                <script type="application/ld+json">{</script>
                <script type="application/ld+json">
                    {"@graph":[{"isbn":"9789722536486","name":"Wrong edition"}, {
                        "isbn":"9782047330081","name":"Example",
                        "author":[{"name":"Jane Doe","url":"/autor/jane-doe/12"},"jane doe","John Doe"],
                        "publisher":{"name":"Publisher"},"datePublished":"2024-05-03",
                        "description":"Synopsis","inLanguage":"pt","numberOfPages":224,
                        "image":{"url":"/cover.png"}
                    }]}
                </script>
                """
        };
        var directory = Path.Combine(AppContext.BaseDirectory, "extractor-fixture");
        var script = await File.ReadAllTextAsync(Path.Combine(directory, "extract.js"));
        var definition = new ExtractorDefinition(new("bertrand", 1, "extract.js", ["metadata", "cover"],
            [Origin], [Origin]), script, 6);
        var requests = new List<string>();
        var redirectCover = false;
        var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions()), new FixtureClientFactory(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            requests.Add(url);
            if (pages.TryGetValue(url, out var html))
            {
                var document = Html(html);
                if (url == Product)
                    document.Headers.TryAddWithoutValidation("Set-Cookie", "bertrand-cover=fixture; Secure; HttpOnly; Path=/");
                return document;
            }
            if (url != coverUrl) throw new InvalidOperationException("Unexpected fixture request");
            if (!request.Headers.TryGetValues("Cookie", out var cookies) || !cookies.Contains("bertrand-cover=fixture"))
                return new(HttpStatusCode.Forbidden);
            if (redirectCover)
                return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("/redirected.png", UriKind.Relative) } };
            return new(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(coverBytes) { Headers = { ContentType = new("image/png") } }
            };
        }));
        var fetcher = new JavaScriptExtractorFetcher(definition, runtime);

        var book = await fetcher.FetchBookAsync(Isbn, default);
        Assert.True(book.Success);
        Assert.Equal(Isbn, book.Isbn);
        Assert.Equal("Example", book.Title);
        Assert.Equal(Product, book.Url);
        Assert.Equal(new[] { "Jane Doe", "John Doe" }, book.Authors);
        Assert.True(book.HasStructuredAuthors);
        Assert.Equal("Publisher", book.PublishedBy);
        Assert.Equal(new DateTime(2024, 5, 3), book.PublishedOn);
        Assert.Equal("Synopsis", book.Metadata[FetchedBook.FetchedBookMetadataSynopsis]);
        Assert.Equal("pt", book.Metadata[FetchedBook.FetchedBookMetadataLanguage]);

        var cover = await fetcher.FetchCoverAsync(Isbn, default);
        Assert.True(cover.Success);
        Assert.Equal(Origin + "/cover.png", cover.Url);
        Assert.Equal("image/png", cover.MimeType);
        Assert.Equal(coverBytes, cover.Image);
        Assert.Equal([search, wrongProduct, Product, search, wrongProduct, Product, coverUrl], requests);

        requests.Clear();
        redirectCover = true;
        Assert.False((await fetcher.FetchCoverAsync(Isbn, default)).Success);
        Assert.Equal([search, wrongProduct, Product, coverUrl], requests);
    }

    [Fact]
    public void AuthorPhotoMustUseAnApprovedResourceOrigin()
    {
        var edition = new Uri(Product);
        var profile = new Uri(Origin + "/autor/jane-doe/1");
        var manifest = new ExtractorManifest("bertrand", 1, "extract.js", ["authorBiography"], [Origin],
            ["https://img.bertrand.pt"], RequireAuthorEvidence: true);
        var input = new AuthorBiographyInput("Jane Doe", [new(Isbn)]);
        var visited = new Dictionary<Uri, byte> { [edition] = 0, [profile] = 0 };
        var observed = new HashSet<(Uri, Uri, string)> { (edition, profile, "janedoe") };
        var json = $$"""
            {"name":"Jane Doe","editionIndex":0,"editionUrl":"{{Product}}","isbn":"{{Isbn}}",
             "photoUrl":"https://img.bertrand.pt/photo.jpg"}
            """;

        var result = AuthorBiographyResult.Parse(json, manifest, input, profile, visited, observed);
        Assert.Equal("https://img.bertrand.pt/photo.jpg", result?.PhotoUrl);
        Assert.Null(result?.Biography);
        Assert.Null(AuthorBiographyResult.Parse(json.Replace("img.bertrand.pt", "blocked.example"),
            manifest, input, profile, visited, observed));
        Assert.Throws<InvalidDataException>(() => AuthorBiographyResult.Parse(json, manifest, input,
            profile, visited, new HashSet<(Uri, Uri, string)> { (edition, profile, "otherperson") }));
    }

    [ExtractorBrowserFact]
    public async Task BiblioReadsConfirmedEditionAndVerifiesInvertedAuthorCredit()
    {
        const string origin = "https://biblio.pt";
        const string listing = "/livro/example/1";
        const string profile = "/autores/jane-doe/12";
        const string image = "https://d3525k1ryd2155.cloudfront.net/cover.png";
        var coverBytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        var listingIsbn = Isbn;
        var editionIsbn = Isbn;
        var profileRequests = 0;
        var showResults = false;
        var navigations = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions()),
            new FixtureClientFactory(request =>
            {
                if (request.RequestUri!.AbsoluteUri == image)
                    return new(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(coverBytes) { Headers = { ContentType = new("image/png") } }
                    };

                navigations.Enqueue(request.RequestUri.PathAndQuery);
                return request.RequestUri.AbsolutePath switch
                {
                    "/" => Html("""
                        <form id="hdr-search" action="/bgsearch.php">
                          <input type="search" id="top-search" name="searchstring" required>
                        </form>
                        """),
                    "/bgsearch.php" when request.RequestUri.Query == "?searchstring=" + Isbn => showResults
                        ? Html($"""<main id="page-content"><a href="/{Isbn}">Edition</a></main>""")
                        : new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(origin + "/" + Isbn) } },
                    "/" + Isbn => Html(Edition(editionIsbn, "Jane Doe") + $$"""
                        <div id="page-content"><a href="{{listing}}">Listing</a></div>
                        <section id="biblio-summary"><div>Synopsis.</div></section>
                        <img id="main-image" src="{{image}}">
                        """),
                    listing => Html(Edition(listingIsbn, $"""<a class="urlfact-creator" href="{profile}">Doe, Jane</a>""")),
                    profile => AuthorProfile(),
                    _ => new(HttpStatusCode.NotFound)
                };
            }));

        var folder = Path.Combine(AppContext.BaseDirectory, "bundled-extractors", "biblio");
        var manifest = JsonSerializer.Deserialize<ExtractorManifest>(
            await File.ReadAllTextAsync(Path.Combine(folder, "manifest.json")), AuthorBiographyResult.JsonOptions)!;
        var definition = new ExtractorDefinition(manifest with { RequireAuthorEvidence = true },
            await File.ReadAllTextAsync(Path.Combine(folder, manifest.Entry)), manifest.Priority);
        var fetcher = new JavaScriptExtractorFetcher(definition, runtime);
        var lookup = new JavaScriptAuthorBiographyLookup(definition, runtime);
        AuthorBiographyEdition[] editions = [new(Isbn)];

        var book = await fetcher.FetchBookAsync(Isbn, default);
        Assert.True(book.Success);
        Assert.Equal("Example", book.Title);
        Assert.Equal(["Jane Doe"], book.Authors);
        Assert.Equal("Publisher", book.PublishedBy);
        Assert.Equal(new DateTime(1981, 1, 1), book.PublishedOn);
        Assert.Equal("Synopsis.", book.Metadata[FetchedBook.FetchedBookMetadataSynopsis]);
        Assert.Equal("368", book.Metadata[FetchedBook.FetchedBookMetadataTotalPages]);

        Assert.Equal(["/", "/bgsearch.php?searchstring=" + Isbn, "/" + Isbn], navigations.ToArray());
        navigations.Clear();
        showResults = true;
        var cover = await fetcher.FetchCoverAsync(Isbn, default);
        Assert.True(cover.Success);
        Assert.Equal(image, cover.Url);
        Assert.Equal(coverBytes, cover.Image);
        Assert.Equal(["/", "/bgsearch.php?searchstring=" + Isbn, "/" + Isbn], navigations.ToArray());

        var biography = await lookup.FindAsync("Jane Doe", editions, default);
        Assert.Equal("A biography.", biography?.Biography);
        Assert.Equal(origin + profile, biography?.SourceUrl);

        listingIsbn = "9780708860731";
        Assert.Null(await lookup.FindAsync("Jane Doe", editions, default));
        Assert.Equal(1, profileRequests);

        editionIsbn = listingIsbn;
        Assert.False((await fetcher.FetchBookAsync(Isbn, default)).Success);
        Assert.False((await fetcher.FetchCoverAsync(Isbn, default)).Success);

        HttpResponseMessage AuthorProfile()
        {
            Interlocked.Increment(ref profileRequests);
            return Html("""
                <main id="primary"><header class="page-head">
                  <h1>Jane Doe <span>(1941 – 2021)</span></h1>
                  <p class="lead">A biography.</p>
                </header></main>
                """);
        }

        static string Edition(string isbn, string author) => $$"""
            <section id="isbn-details"><ul>
              <li><span class="term">Título</span><span class="def">Example</span></li>
              <li><span class="term">Autor</span><span class="def">{{author}}</span></li>
              <li><span class="term">Editorial</span><span class="def">Publisher</span></li>
              <li><span class="term">Data de publicação</span><span class="def">1981</span></li>
              <li><span class="term">Páginas</span><span class="def">368</span></li>
              <li><span class="term">ISBN</span><span class="def">{{isbn}} / 2047330084</span></li>
            </ul></section>
            """;
    }

    [ExtractorBrowserFact]
    public async Task SitioDoLivroVerifiesEditionBeforeReturningCoverOrAuthor()
    {
        const string origin = "https://old.sitiodolivro.pt";
        const string profile = "/pt/autor/jane-doe/42/";
        const string image = "/fotos/livros/cover.jpg";
        const string photo = "/fotos/autores/jane-doe.jpg";
        byte[] coverBytes = [255, 216, 255, 217];
        var reportedIsbn = Isbn;
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions()),
            new FixtureClientFactory(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                requests.Enqueue(path);
                return path switch
                {
                    "/pt/livro/isbn/" + Isbn + "/" => Html($$"""
                        <div class="resumoInfo">
                          <div class="info"><h1>Example</h1><h3><a href="{{profile}}">Jane Doe</a></h3></div>
                          <div id="galeriazoom1"><div class="img"><img src="{{image}}"></div></div>
                        </div>
                        <div class="tabsMain"><h2><a id="sinopseDetalhe">Sinopse</a></h2> A synopsis.</div>
                        <ul id="fichaTecnica">
                          <li><b>ISBN:</b> {{reportedIsbn}}</li>
                          <li><b>Editora:</b> Publisher</li>
                          <li><b>Idioma:</b> Português</li>
                          <li><b>Data de Publicação:</b> 2010</li>
                          <li><b>Encadernação:</b> Capa Mole - 576 páginas</li>
                        </ul>
                        """),
                    image => new(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(coverBytes) { Headers = { ContentType = new("image/jpeg") } }
                    },
                    profile => Html($$"""
                        <div class="resumoInfo">
                          <div class="capa"><img src="{{photo}}"></div>
                          <div class="infoAutor"><h1>Jane Doe</h1><div class="texto">A biography.</div></div>
                        </div>
                        """),
                    _ => new(HttpStatusCode.NotFound)
                };
            }));

        var folder = Path.Combine(AppContext.BaseDirectory, "bundled-extractors", "sitiodolivro");
        var manifest = JsonSerializer.Deserialize<ExtractorManifest>(
            await File.ReadAllTextAsync(Path.Combine(folder, "manifest.json")), AuthorBiographyResult.JsonOptions)!;
        var definition = new ExtractorDefinition(manifest with { RequireAuthorEvidence = true },
            await File.ReadAllTextAsync(Path.Combine(folder, manifest.Entry)), manifest.Priority);
        var fetcher = new JavaScriptExtractorFetcher(definition, runtime);
        var lookup = new JavaScriptAuthorBiographyLookup(definition, runtime);
        AuthorBiographyEdition[] editions = [new(Isbn)];

        var book = await fetcher.FetchBookAsync(Isbn, default);
        Assert.True(book.Success);
        Assert.Equal("Example", book.Title);
        Assert.Equal(["Jane Doe"], book.Authors);
        Assert.Equal("Publisher", book.PublishedBy);
        Assert.Equal(new DateTime(2010, 1, 1), book.PublishedOn);
        Assert.Equal("576", book.Metadata[FetchedBook.FetchedBookMetadataTotalPages]);
        Assert.Equal("A synopsis.", book.Metadata[FetchedBook.FetchedBookMetadataSynopsis]);

        var cover = await fetcher.FetchCoverAsync(Isbn, default);
        Assert.Equal(origin + image, cover.Url);
        Assert.Equal(coverBytes, cover.Image);
        var biography = await lookup.FindAsync("Jane Doe", editions, default);
        Assert.Equal("A biography.", biography?.Biography);
        Assert.Equal(origin + profile, biography?.SourceUrl);
        Assert.Equal(origin + photo, biography?.PhotoUrl);

        requests.Clear();
        reportedIsbn = "9789896370923";
        Assert.False((await fetcher.FetchBookAsync(Isbn, default)).Success);
        Assert.False((await fetcher.FetchCoverAsync(Isbn, default)).Success);
        Assert.Null(await lookup.FindAsync("Jane Doe", editions, default));
        Assert.DoesNotContain(profile, requests);
    }

    [ExtractorBrowserFact]
    public async Task BiographyPilotsRequireAConfirmedEditionAndUnambiguousAuthor()
    {
        foreach (var id in new[] { "wook", "bertrand", "goodreads" })
        {
            var origin = "https://www." + id + (id == "goodreads" ? ".com" : ".pt");
            var portuguese = id != "goodreads";
            var product = origin + (portuguese ? "/livro/example/1" : "/book/show/1.Example");
            var profilePath = portuguese ? "/autor/jane-doe/12" : "/author/show/12.Jane_Doe";
            var otherPath = portuguese ? "/autor/jane-doe/13" : "/author/show/13.Jane_Doe";
            var profile = origin + profilePath;
            var mode = "match";
            var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions()),
                new FixtureClientFactory(request =>
                {
                    var url = request.RequestUri!.AbsoluteUri;
                    requests.Enqueue(url);
                    if (id == "goodreads" && url == origin + "/")
                        return Html("""
                            <form action="/search" method="get">
                              <input id="sitesearch_field" name="q">
                            </form>
                            """);
                    if (request.RequestUri.AbsolutePath is "/pesquisa" or "/search" ||
                        request.RequestUri.AbsolutePath.StartsWith("/pesquisa/", StringComparison.Ordinal))
                        return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(product) } };
                    if (url == profile)
                    {
                        if (mode == "redirect")
                            return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://blocked.example/author") } };
                        var profileName = mode == "different-name" ? "Different Person" : "Jane Doe";
                        return id switch
                        {
                            "wook" => Html($$"""
                                <main itemtype="https://schema.org/Person">
                                  <h1 itemprop="name">{{profileName}}</h1>
                                  <div itemprop="description"><p class="bio-text">A biography.</p></div>
                                </main>
                                """),
                            "bertrand" => Html($$"""
                                <script type="application/ld+json">
                                  {"@type":"Person","name":"{{profileName}}","description":"A <b>biography</b>."}
                                </script>
                                """),
                            _ => Html($$"""
                                <meta property="og:image" content="https://images.gr-assets.com/authors/123/12.jpg">
                                <h1 class="authorName">{{profileName}}</h1><div class="aboutAuthorInfo">A biography.</div>
                                """)
                        };
                    }
                    if (url != product) throw new InvalidOperationException("Unexpected author fixture request.");
                    var isbn = mode == "wrong-isbn" ? "9789895870714" : Isbn;
                    var ambiguous = mode == "ambiguous";
                    var extraCredit = ambiguous
                        ? "," + System.Text.Json.JsonSerializer.Serialize(new { name = "Jane Doe", url = otherPath })
                        : "";
                    return id switch
                    {
                        "wook" => Html($$"""
                            <table><caption><p class="authors">
                              <a href="#author-12">Jane Doe</a>
                              {{(ambiguous ? "<a href='#author-13'>Jane Doe</a>" : "")}}
                            </p></caption><tr><td>ISBN:</td><td>{{isbn}}</td></tr></table>
                            <a href="{{profilePath}}">Profile</a><a href="{{otherPath}}">Other profile</a>
                            """),
                        "bertrand" => Html($$"""
                            <script type="application/ld+json">{
                              "isbn":"{{isbn}}","name":"Example","author":[{"name":"Jane Doe","url":"{{profilePath}}"}
                              {{extraCredit}}]
                            }</script>
                            """),
                        _ => Html($$"""
                            <div class="ContributorLinksList">
                              <a class="ContributorLink" href="{{profilePath}}"><span class="ContributorLink__name">Jane Doe</span></a>
                              {{(ambiguous ? "<a class='ContributorLink' href='" + otherPath + "'><span class='ContributorLink__name'>Jane Doe</span></a>" : "")}}
                            </div>
                            <button aria-label="Book details and editions">Details</button>
                            <script>
                            document.querySelector('button').onclick = () => document.body.insertAdjacentHTML(
                              'beforeend', '<div class="EditionDetails"><dl class="DescListItem"><dt>ISBN</dt><dd>{{isbn}}</dd></dl></div>');
                            </script>
                            """)
                    };
                }));
            var folder = id == "bertrand" ? Path.Combine(AppContext.BaseDirectory, "extractor-fixture") :
                Path.Combine(AppContext.BaseDirectory, "provider-fixtures", id);
            var script = await File.ReadAllTextAsync(Path.Combine(folder, "extract.js"));
            var manifest = JsonSerializer.Deserialize<ExtractorManifest>(
                await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "bundled-extractors", id, "manifest.json")),
                AuthorBiographyResult.JsonOptions)!;
            var definition = new ExtractorDefinition(manifest with { ResourceOrigins = id == "goodreads" ? [origin, "https://images.gr-assets.com"] : [origin] }, script, 6);
            var lookup = new JavaScriptAuthorBiographyLookup(definition, runtime);
            AuthorBiographyEdition[] editions = [new(Isbn, id == "wook" ? "livro/example/1" : null)];

            var biography = await lookup.FindAsync("Jane Doe", editions, default);
            Assert.NotNull(biography);
            Assert.Equal("A biography.", biography.Biography);
            Assert.Equal(profile, biography.SourceUrl);
            if (id == "goodreads") Assert.Equal("https://images.gr-assets.com/authors/123/12.jpg", biography.PhotoUrl);
            if (id == "wook") Assert.Equal([product, profile], requests.ToArray());

            requests.Clear();
            mode = "ambiguous";
            Assert.True((await lookup.FindAsync("Jane Doe", editions, default))?.Ambiguous, id);
            Assert.DoesNotContain(profile, requests);

            requests.Clear();
            mode = "wrong-isbn";
            Assert.Null(await lookup.FindAsync("Jane Doe", editions, default));
            Assert.DoesNotContain(profile, requests);

            requests.Clear();
            mode = "different-name";
            Assert.Null(await lookup.FindAsync("Jane Doe", editions, default));
            Assert.Contains(profile, requests);

            requests.Clear();
            mode = "redirect";
            await Assert.ThrowsAsync<PlaywrightException>(() => lookup.FindAsync("Jane Doe", editions, default));
            Assert.DoesNotContain(requests, url => url.Contains("blocked.example", StringComparison.Ordinal));
        }
    }

    [ExtractorBrowserFact]
    public async Task CoverPilotsOnlyDownloadImagesForTheRequestedEdition()
    {
        const string isbn = "9780140328721";
        const string amazon = "https://www.amazon.com";
        const string amazonCdn = "https://m.media-amazon.com";
        const string isbndb = "https://isbndb.com";
        const string isbndbCdn = "https://images.isbndb.com";
        var options = Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions());
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1sAAAAASUVORK5CYII=");
        foreach (var (id, origin, cdn, pagePath) in new[]
        {
            ("amazon", amazon, amazonCdn, "/s?k=" + isbn),
            ("isbndb", isbndb, isbndbCdn, "/book/" + isbn)
        })
        {
            var page = origin + pagePath;
            var image = cdn + "/cover.png";
            var matches = true;
            var requests = new List<string>();
            var runtime = new ExtractorRuntime(options, new FixtureClientFactory(request =>
            {
                var url = request.RequestUri!.AbsoluteUri;
                requests.Add(url);
                if (url == image)
                    return new(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("image/png") } }
                    };
                if (url != page) throw new InvalidOperationException("Unexpected cover pilot request.");
                return id == "amazon"
                    ? Html($$"""
                        <div data-component-type="s-search-result" data-asin="0000000000">
                          <h2>Wrong edition</h2><img class="s-image" src="https://blocked.example/wrong.png">
                        </div>
                        <div data-component-type="s-search-result" data-asin="{{(matches ? "0140328726" : "1111111111")}}">
                          <h2>Matilda</h2><img class="s-image" src="{{image}}">
                        </div>
                        """)
                    : Html($$"""
                        <h1>Matilda</h1><span itemprop="isbn">{{(matches ? isbn : "9789895870714")}}</span>
                        <div class="artwork"><object data="{{image}}"></object></div>
                        """);
            }));
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Directory"] = Path.Combine(AppContext.BaseDirectory, "provider-fixtures"),
                [$"Providers:{id}:Enabled"] = "true",
                [$"Providers:{id}:NavigationOrigins:0"] = origin,
                [$"Providers:{id}:ResourceOrigins:0"] = cdn,
                [$"Providers:{id}:ResourceOrigins:1"] = id == "amazon" ? "https://images-na.ssl-images-amazon.com" : origin
            }).Build();
            var definition = Assert.Single(ExtractorCatalog.Load(configuration, AppContext.BaseDirectory), item => item.Manifest.Id == id);
            Assert.Equal(id == "amazon" ? 2 : 100, definition.Priority);
            var fetcher = new JavaScriptExtractorFetcher(definition, runtime);
            var cover = await fetcher.FetchCoverAsync(isbn, default);
            Assert.True(cover.Success, id);
            Assert.Equal(image, cover.Url);
            Assert.Equal(bytes, cover.Image);

            matches = false;
            requests.Clear();
            Assert.False((await fetcher.FetchCoverAsync(isbn, default)).Success);
            // HTML can load the image before the extractor verifies the ISBN. The
            // explicit cover navigation is a separate request and must not occur.
            Assert.InRange(requests.Count(url => url == image), 0, 1);
        }
    }

    [ExtractorBrowserFact]
    public async Task GoodreadsReadsMetadataAfterOpeningEditionDetails()
    {
        const string origin = "https://www.goodreads.com";
        const string home = origin + "/";
        const string search = origin + "/search?utf8=%E2%9C%93&q=" + Isbn;
        const string product = origin + "/book/show/123.Example";
        const string wrong = origin + "/book/show/456.Other_Edition";
        const string coverUrl = "https://dryofg8nmyqjw.cloudfront.net/fixture.png";
        var bytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        const string structured = """
            <script id="__NEXT_DATA__" type="application/json">
            {"props":{"pageProps":{"apolloState":{
              "ROOT_QUERY":{"getBookByLegacyId({\"legacyId\":\"123\"})":{"__ref":"Book:1"}},
              "Book:1":{"primaryContributorEdge":{"role":"Author","node":{"__ref":"Author:1"}},
                        "secondaryContributorEdges":[{"role":"Editor","node":{"name":"Exclude"}}]},
              "Author:1":{"name":"Jane Doe"}
            }}}}
            </script>
            """;
        const string details = """
            <div class="EditionDetails">
              <dl class="DescListItem"><dt>ISBN</dt><dd>0-14-032872-6 (ISBN13: 9782047330081)</dd></dl>
              <dl class="DescListItem"><dt>Language</dt><dd>English</dd></dl>
              <dl class="DescListItem"><dt>Format</dt><dd>120 pages</dd></dl>
              <dl class="DescListItem"><dt>Published</dt><dd>January 16, 1988 by Publisher</dd></dl>
            </div>
            """;
        const string description = """
            <div class="BookPageTitleSection__title"><h1>Example</h1></div>
            <div class="ContributorLinksList">
              <a class="ContributorLink"><span class="ContributorLink__name">Jane Doe</span></a>
              <a class="ContributorLink"><span class="ContributorLink__name">Jim Kay</span>
                <span class="ContributorLink__role">(Illustrator)</span></a>
            </div>
            <div class="BookPageMetadataSection__description">Synopsis</div>
            """;
        var options = Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions());
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Directory"] = Path.Combine(AppContext.BaseDirectory, "provider-fixtures"),
        }).Build();
        var definition = Assert.Single(ExtractorCatalog.Load(configuration, AppContext.BaseDirectory),
            item => item.Manifest.Id == "goodreads");
        var correctEdition = true;
        var schemaOnly = false;
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var runtime = new ExtractorRuntime(options, new FixtureClientFactory(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            requests.Enqueue(url);
            return url switch
            {
                home => Html("""
                    <form id="headerSearchForm" action="/search" method="get">
                      <input type="hidden" name="utf8" value="✓">
                      <input id="sitesearch_field" name="q">
                    </form>
                    """),
                search => Html("""<main><div id="search-results-region"><a href="/book/show/456.Other_Edition">Another edition</a><a href="/book/show/123.Example">Example</a></div></main>"""),
                wrong => Html("""<div class="EditionDetails"><dl class="DescListItem"><dt>ISBN</dt><dd>9789895870714</dd></dl></div>"""),
                product when schemaOnly => Html($$"""
                    <button aria-label="Book details and editions" disabled>Details</button>
                    <div class="BookCover"><img src="{{coverUrl}}"></div>
                    <script type="application/ld+json">
                    {"@type":"Book","isbn":"{{Isbn}}","name":"Structured edition","author":{"name":"Jane Doe"},
                     "description":"Structured synopsis","numberOfPages":120,"datePublished":"1988-01-16"}
                    </script>
                    <script id="__NEXT_DATA__" type="application/json">
                    {"props":{"pageProps":{"apolloState":{
                      "ROOT_QUERY":{"getBookByLegacyId({\"legacyId\":\"123\"})":{"__ref":"Book:1"} },
                      "Book:1":{"details":{"isbn13":"{{Isbn}}","publisher":"Rocco"} }
                    } } } }
                    </script>
                    """),
                coverUrl => new(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("image/png") } }
                },
                product => Html(description + structured + """
                    <button aria-label="Book details and editions">Details</button>
                    <div class="BookCover"><img src="https://dryofg8nmyqjw.cloudfront.net/fixture.png"></div>
                    <script>
                    document.querySelector('button').addEventListener('click', () => {
                      document.body.insertAdjacentHTML('beforeend',
                    """ + System.Text.Json.JsonSerializer.Serialize(correctEdition ? details : details.Replace(Isbn, "9789895870714"))
                    + ");});</script>"),
                _ => throw new InvalidOperationException("Unexpected Goodreads request.")
            };
        }));
        var fetcher = new JavaScriptExtractorFetcher(definition, runtime);
        var actual = await fetcher.FetchBookAsync(Isbn, default);
        Assert.True(actual.Success);
        Assert.Equal(product, actual.Url);
        Assert.Equal(Isbn, actual.Isbn);
        Assert.Equal("Example", actual.Title);
        Assert.Equal(new[] { "Jane Doe" }, actual.Authors);
        Assert.Equal("Publisher", actual.PublishedBy);
        Assert.Equal(new DateTime(1988, 1, 16), actual.PublishedOn);
        Assert.Equal("Synopsis", actual.Metadata[FetchedBook.FetchedBookMetadataSynopsis]);
        Assert.Equal("English", actual.Metadata[FetchedBook.FetchedBookMetadataLanguage]);
        Assert.Equal([home, search, wrong, product], requests.Where(url => url != coverUrl).ToArray());
        requests.Clear();
        var cover = await fetcher.FetchCoverAsync(Isbn, default);
        Assert.True(cover.Success);
        Assert.Equal(bytes, cover.Image);
        Assert.Equal([home, search, wrong, product], requests.Where(url => url != coverUrl).ToArray());

        correctEdition = false;
        var unavailable = await fetcher.FetchBookAsync(Isbn, default);
        Assert.False(unavailable.Success);
        Assert.Equal("Could not confirm the requested ISBN in the available editions (HTTP 200)", unavailable.FailureReason);
        Assert.False((await fetcher.FetchCoverAsync(Isbn, default)).Success);

        schemaOnly = true;
        var fromSchema = await fetcher.FetchBookAsync(Isbn, default);
        Assert.True(fromSchema.Success);
        Assert.Equal("Structured edition", fromSchema.Title);
        Assert.Equal("Rocco", fromSchema.PublishedBy);
        Assert.Equal(new[] { "Jane Doe" }, fromSchema.Authors);
        Assert.Equal(new DateTime(1988, 1, 16), fromSchema.PublishedOn);
        Assert.False(fromSchema.Metadata.ContainsKey(FetchedBook.FetchedBookMetadataLanguage));
        var coverFromSchema = await fetcher.FetchCoverAsync(Isbn, default);
        Assert.True(coverFromSchema.Success);
        Assert.Equal(bytes, coverFromSchema.Image);

        var invalidSelector = new ExtractorDefinition(definition.Manifest, """
            async function extract(host, operation, isbn) {
                await host.goto("https://www.goodreads.com/", "homepage");
                await host.click("css=[");
                return null;
            }
            """, 10);
        await Assert.ThrowsAsync<PlaywrightException>(() =>
            new JavaScriptExtractorFetcher(invalidSelector, runtime).FetchBookAsync(Isbn, default));
    }

    [ExtractorBrowserFact]
    public async Task HttpFailurePropagatesAndNotFoundRemainsANoMatch()
    {
        var status = HttpStatusCode.ServiceUnavailable;
        var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions()),
            new FixtureClientFactory(_ => new HttpResponseMessage(status) { Content = new StringContent("") }));
        var definition = new ExtractorDefinition(new("fixture", 1, "extract.js", ["metadata"], [Origin], [Origin]), """
            async function extract(host) {
                await host.goto("https://www.bertrand.pt/");
                return null;
            }
            """, 6);
        var fetcher = new JavaScriptExtractorFetcher(definition, runtime);
        await Assert.ThrowsAsync<HttpRequestException>(() => fetcher.FetchBookAsync(Isbn, default));
        status = HttpStatusCode.NotFound;
        Assert.False((await fetcher.FetchBookAsync(Isbn, default)).Success);
    }

    [ExtractorBrowserFact]
    public async Task ExplicitNavigationCommitsTheApprovedRedirectUrlAndFinalCookies()
    {
        const string original = Origin + "/search";
        const string product = Origin + "/library/book";
        const string scriptUrl = Origin + "/library/details.js";
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions()),
            new FixtureClientFactory(request =>
            {
                var url = request.RequestUri!.AbsoluteUri;
                requests.Enqueue(url);
                if (url == original)
                    return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(product) } };
                if (url == product)
                {
                    var response = Html("<script src='details.js'></script>");
                    response.Headers.TryAddWithoutValidation("Set-Cookie", "fixture=confirmed; Path=/library; Secure; HttpOnly");
                    return response;
                }
                if (url == scriptUrl)
                {
                    Assert.Equal(product, request.Headers.Referrer?.AbsoluteUri);
                    Assert.Contains("fixture=confirmed", request.Headers.GetValues("Cookie"));
                    return new(HttpStatusCode.OK)
                    {
                        Content = new StringContent("document.addEventListener('DOMContentLoaded', () => "
                            + "document.body.innerHTML = '<h1>Example title</h1>');", System.Text.Encoding.UTF8, "text/javascript")
                    };
                }
                throw new InvalidOperationException("Unexpected canonical-navigation request.");
            }));
        var definition = new ExtractorDefinition(new("fixture", 1, "extract.js", ["metadata"], [Origin], [Origin]), """
            async function extract(host, operation, isbn) {
                await host.goto("https://www.bertrand.pt/search");
                await host.waitForSelector("h1");
                return { isbn, title: (await host.text("h1"))[0] };
            }
            """, 6);
        var book = await new JavaScriptExtractorFetcher(definition, runtime).FetchBookAsync(Isbn, default);
        Assert.Equal("Example title", book.Title);
        Assert.Equal(product, book.Url);
        Assert.Equal([original, product, scriptUrl], requests.ToArray());
    }

    [ExtractorBrowserFact]
    public async Task WookEditionPackageSearchesAndResolvesExistingIdentifiersWithoutIsbn()
    {
        const string origin = "https://www.wook.pt";
        const string search = origin + "/pesquisa?keyword=Fixture%20Jane%20Doe";
        const string externalId = "livro/original/123";
        const string canonical = origin + "/livro/new-slug/123";
        const string html = """
            <table><caption><p class="font-medium">Fixture edition</p>
            <p class="authors">de <a href="#author-42">Jane Doe</a></p></caption>
            <tr><td>Editor:</td><td>Publisher</td></tr></table>
            <div class="author"><a id="author-42" href="/autor/jane-doe/42">(ver mais) sobre Jane Doe</a></div>
            <div class="authors portlet-product-author-456"><a href="/autor/another-author/43">Another Author</a></div>
            """;
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "provider-fixtures", "wook", "extract.js"));
        var definition = new ExtractorDefinition(new("wook", 1, "extract.js",
            ["editionSearch", "editionResolve"], [origin], [origin]), script, 5);
        var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions()),
            new FixtureClientFactory(request => request.RequestUri!.AbsoluteUri switch
            {
                search => Html("""
                    <main id="search-results"><article><h2><a href="/livro/original/123">Fixture edition</a></h2>
                    <span class="author">Jane Doe</span><span class="publisher">Publisher</span></article></main>
                    """),
                origin + "/" + externalId => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(canonical) } },
                canonical => Html(html),
                _ => throw new InvalidOperationException("Unexpected Wook edition request.")
            }));
        var provider = new JavaScriptEditionProvider(definition, runtime);

        var found = Assert.Single(await provider.SearchAsync("Fixture", "Jane Doe", 1, null, default));
        Assert.Equal(externalId, found.ExternalId);
        Assert.Equal("Jane Doe", found.Author);
        Assert.Null(found.Isbn);

        var resolved = await provider.GetEditionAsync(externalId, null, default);
        Assert.NotNull(resolved);
        Assert.Equal(externalId, resolved.ExternalId);
        Assert.Equal(canonical, resolved.SourceUrl);
        Assert.Equal("Publisher", resolved.Publisher);
        Assert.Equal("Jane Doe", resolved.Author);
        Assert.True(resolved.Details?.HasStructuredAuthors);
        Assert.Null(resolved.Isbn);
    }

    [Fact]
    public async Task ApiPackageCredentialsAreBoundToOneOriginAndRedirectsAreRejected()
    {
        const string api = "https://api.example";
        const string other = "https://other.example";
        var requests = new List<Uri>();
        var runtime = new ApiExtractorRuntime(new FixtureClientFactory(request =>
        {
            requests.Add(request.RequestUri!);
            return request.RequestUri!.Host == "other.example"
                ? new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(api + "/private") } }
                : new(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }), new ConfigurationBuilder().Build(), NullLogger<ApiExtractorRuntime>.Instance);
        var manifest = new ExtractorManifest("fixture", 1, "extract.js", ["editionSearch"], [],
            [api, other], Api: new("fixture", "Fixture", RequiresCredential: true));
        var definition = new ExtractorDefinition(manifest, """
            async function extract(host) {
                await host.http("https://api.example/public");
                await host.http("https://api.example/search/books");
                await host.http("https://other.example/redirect");
                return [];
            }
            """, 6, Credential: new(api, "query", "key", "/search"));

        await Assert.ThrowsAsync<InvalidDataException>(() => new ApiEditionExtractor(definition, runtime)
            .SearchAsync("Book", null, 4, "test-secret", default));
        Assert.Equal([api + "/public", api + "/search/books?key=test-secret", other + "/redirect"],
            requests.Select(uri => uri.AbsoluteUri));
    }

    [ExtractorBrowserFact]
    public async Task BertrandPilotReadsCompactJsonLdFromLargePageAndNavigatesToCdnCover()
    {
        const string cdn = "https://img.bertrand.pt";
        const string image = cdn + "/cover.png";
        const string search = Origin + "/pesquisa/" + Isbn;
        var html = $$"""
            <script type="application/ld+json">{"isbn":"{{Isbn}}","name":"Example","image":"{{image}}"}</script>
            <script type="application/json">"{{new string('x', 1_110_000)}}"</script>
            """;
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "extractor-fixture", "extract.js"));
        var definition = new ExtractorDefinition(new("bertrand", 1, "extract.js", ["cover"], [Origin], [Origin, cdn]), script, 6);
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1sAAAAASUVORK5CYII=");
        var requests = new List<string>();
        var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions()),
            new FixtureClientFactory(request =>
            {
                var url = request.RequestUri!.AbsoluteUri;
                requests.Add(url);
                return url switch
                {
                    search => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(Product) } },
                    Product => Html(html),
                    image when request.Headers.Referrer?.AbsoluteUri == Product => new(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("image/png") } }
                    },
                    _ => throw new InvalidOperationException("Unexpected Bertrand CDN request.")
                };
            }));
        var cover = await new JavaScriptExtractorFetcher(definition, runtime).FetchCoverAsync(Isbn, default);
        Assert.True(cover.Success);
        Assert.Equal(image, cover.Url);
        Assert.Equal(bytes, cover.Image);
        Assert.Equal([search, Product, image], requests);
    }

    [ExtractorBrowserFact]
    public async Task WookPackageReadsMetadataAndNavigatesToCoverWithProductReferer()
    {
        const string isbn = "9780140328721";
        const string origin = "https://www.wook.pt";
        const string imageOrigin = "https://img.wook.pt";
        const string search = origin + "/pesquisa?keyword=" + isbn;
        const string product = origin + "/livro/matilda/123";
        const string wrong = origin + "/livro/wrong/456";
        const string image = imageOrigin + "/covers/matilda.png";
        var coverBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1sAAAAASUVORK5CYII=");
        var productHtml = $"""<meta property="og:image" content="{image}">""" + WookMetadataTests.ProductHtml(isbn);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Directory"] = Path.Combine(AppContext.BaseDirectory, "provider-fixtures"),
            ["Providers:wook:Enabled"] = "true",
            ["Providers:wook:NavigationOrigins:0"] = origin,
            ["Providers:wook:ResourceOrigins:0"] = origin,
            ["Providers:wook:ResourceOrigins:1"] = imageOrigin
        }).Build();
        var definition = Assert.Single(ExtractorCatalog.Load(configuration, AppContext.BaseDirectory), item => item.Manifest.Id == "wook");
        Assert.Equal(5, definition.Priority);
        Assert.Equal(0, definition.CoverPriority);
        var requests = new List<string>();
        var direct = false;
        var redirectCover = false;
        var factory = new FixtureClientFactory(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            requests.Add(url);
            return url switch
            {
                search when direct => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(product) } },
                search => Html("""
                    <main class="search-results">
                        <a href="/livro/wrong/456">Wrong</a>
                        <a href="/livro/matilda/123">Matilda</a>
                    </main>
                    """),
                wrong => Html(WookMetadataTests.ProductHtml("9789895870714")),
                product => Html(productHtml),
                image when redirectCover => new(HttpStatusCode.Redirect)
                {
                    Headers = { Location = new Uri("/covers/redirected.png", UriKind.Relative) }
                },
                image when request.Headers.Referrer?.AbsoluteUri == product => new(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(coverBytes) { Headers = { ContentType = new("image/png") } }
                },
                image => new(HttpStatusCode.Forbidden),
                _ => throw new InvalidOperationException("Unexpected fixture request")
            };
        });
        var runtime = new ExtractorRuntime(Microsoft.Extensions.Options.Options.Create(new PlaywrightOptions()), factory);
        var fetcher = new JavaScriptExtractorFetcher(definition, runtime);
        var book = await fetcher.FetchBookAsync(isbn, default);
        Assert.True(book.Success);
        Assert.Equal(isbn, book.Isbn);
        Assert.Equal("Matilda", book.Title);
        Assert.Equal("A novel", book.Subtitle);
        Assert.Equal(new[] { "Roald Dahl" }, book.Authors);
        Assert.False(book.HasStructuredAuthors);
        Assert.Equal("Test publisher", book.PublishedBy);
        Assert.Equal(new DateTime(1988, 3, 1), book.PublishedOn);
        Assert.Equal("Children's classics", book.Metadata[FetchedBook.FetchedBookMetadataCollection]);
        Assert.Equal("240", book.Metadata[FetchedBook.FetchedBookMetadataTotalPages]);
        Assert.Equal("Português", book.Metadata[FetchedBook.FetchedBookMetadataLanguage]);
        Assert.Equal("A young reader discovers her powers.", book.Metadata[FetchedBook.FetchedBookMetadataSynopsis]);
        Assert.Equal(new[] { "Fantasy" }, Assert.IsType<string[]>(book.Metadata[FetchedBook.FetchedBookMetadataGenres]));
        Assert.Equal([search, wrong, product], requests);

        requests.Clear();
        direct = true;
        var cover = await fetcher.FetchCoverAsync(isbn, default);
        Assert.True(cover.Success);
        Assert.Equal(image, cover.Url);
        Assert.Equal("image/png", cover.MimeType);
        Assert.Equal(coverBytes, cover.Image);
        Assert.Equal([search, product, image], requests);

        requests.Clear();
        redirectCover = true;
        Assert.False((await fetcher.FetchCoverAsync(isbn, default)).Success);
        Assert.Equal([search, product, image], requests);
    }

    [ExtractorBrowserFact]
    public async Task BrowserSubmitsSearchAndBlocksUnapprovedRequestsBeforeContact()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        const string search = Origin + "/search";
        const string query = Origin + "/results?isbn=" + Isbn;
        const string resourceOrigin = "https://assets.example";
        const string redirect = Origin + "/redirect";
        using var handler = new FixtureHandler((string url) => url switch
        {
            search => Html("""
                <form action="/results">
                    <input name="isbn">
                    <button>Search</button>
                </form>
                """),
            query => Html("""
                <iframe src="https://assets.example/not-a-navigation-origin"></iframe>
                <img src="https://blocked.example/image">
                <button id="open">Open</button>
                <script>
                    document.querySelector('#open').onclick = () => location.assign('/livro/example/1');
                </script>
                """),
            Product => Html("""
                <img src="/redirect">
                <a href="https://assets.example/not-a-navigation-origin">Forbidden</a>
                <h1>Example</h1>
                """),
            redirect => new(HttpStatusCode.Redirect)
            {
                Headers = { Location = new Uri("https://blocked.example/redirect-target") }
            },
            _ => throw new InvalidOperationException("Unexpected fixture request")
        });
        using var client = new HttpClient(handler);
        var definition = new ExtractorDefinition(new("fixture", 1, "extract.js", ["metadata"],
            [Origin], [Origin, resourceOrigin]), """
            async function extract(host, operation, isbn) {
                await host.goto("https://www.bertrand.pt/search");
                await host.fill("input", isbn);
                await host.click("button");
                await host.waitForSelector("#open");
                await host.click("#open");
                await host.waitForSelector("h1");
                return { isbn, title: (await host.text("h1"))[0] };
            }
            """, 6);

        var result = await ExtractorRuntime.RunInBrowserAsync(browser, client, definition, "metadata", Isbn, deadline.Token);

        Assert.Equal("Example", result!.ToBook().Title);
        Assert.Equal(Product, result.Source.AbsoluteUri);
        Assert.Equal([search, query, Product, redirect], handler.Requests);
    }

    [ExtractorBrowserFact]
    public async Task WookExtractorCannotNavigateToGoogle()
    {
        const string wook = "https://wook.pt";
        const string search = wook + "/search";
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var handler = new FixtureHandler((string url) => url == search
            ? Html("""<a href="https://google.pt/">Google</a>""")
            : throw new InvalidOperationException("Unexpected fixture request"));
        using var client = new HttpClient(handler);
        var definition = new ExtractorDefinition(new("wook", 1, "extract.js", ["metadata"], [wook], []), """
            async function extract(host) {
                await host.goto("https://wook.pt/search");
                try {
                    await host.goto("https://google.pt/");
                } catch (error) {
                    if (!String(error).includes("approved HTTPS origin")) throw error;
                    return null;
                }
                throw new Error("The Google navigation was accepted.");
            }
            """, 6);

        var result = await ExtractorRuntime.RunInBrowserAsync(browser, client, definition, "metadata", Isbn, deadline.Token);

        Assert.Null(result);
        Assert.Equal([search], handler.Requests);
    }

    [ExtractorBrowserFact]
    public async Task BrowserContextClosesWhenExecutionIsCancelled()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        using var deadline = new CancellationTokenSource();
        var documentRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var signal = new FixtureHandler((string _) =>
        {
            documentRequested.TrySetResult();
            return Html("<p>Fixture</p>");
        });
        using var fixtureClient = new HttpClient(signal);
        var definition = new ExtractorDefinition(new("fixture", 1, "extract.js", ["metadata"], [Origin], []),
            """
            async function extract(host) {
                await host.goto("https://www.bertrand.pt/livro/example/1");
                await new Promise(() => {});
            }
            """, 6);
        var run = ExtractorRuntime.RunInBrowserAsync(browser, fixtureClient, definition, "metadata", Isbn, deadline.Token);
        try
        {
            await documentRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Single(browser.Contexts);
        }
        finally
        {
            await deadline.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        Assert.Empty(browser.Contexts);
    }

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(html, System.Text.Encoding.UTF8, "text/html")
    };

    private sealed class ResultFetcher(string json) : IBookFetcher
    {
        public async Task<FetchedBook> FetchBookAsync(string isbn, CancellationToken token)
        {
            var output = await JintExtractorExecutor.EvaluateAsync(
                "async function extract() { return " + json + "; }", "metadata", isbn,
                (_, _, _) => throw new InvalidOperationException(), token);
            return ExtractorResult.Parse(output, isbn, new(Product), null)!.ToBook();
        }
    }

    private sealed class FixtureHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public FixtureHandler(Func<string, HttpResponseMessage> response)
            : this((HttpRequestMessage request) => response(request.RequestUri!.AbsoluteUri)) { }

        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            return Task.FromResult(response(request));
        }
    }

    private sealed class FixtureClientFactory(Func<HttpRequestMessage, HttpResponseMessage> response) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new FixtureHandler(response));
    }

    internal sealed class ExtractorBrowserFactAttribute : FactAttribute
    {
        public ExtractorBrowserFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("BIBLIOTHECA_EXTRACTOR_BROWSER_TESTS") != "1")
                Skip = "Requires Playwright Chromium. Set BIBLIOTHECA_EXTRACTOR_BROWSER_TESTS=1.";
        }
    }
}
