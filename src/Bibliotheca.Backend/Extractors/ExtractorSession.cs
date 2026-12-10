using System.Diagnostics;
using System.Text.Json;
using Bibliotheca.Backend.Fetchers;
using Microsoft.Playwright;

namespace Bibliotheca.Backend.Extractors;

internal sealed class ExtractorSession(IBrowserContext context, IPage page, HttpClient? client,
    ExtractorManifest manifest, string operation, CancellationToken token, ILogger? logger, ExtractorExecutionPolicy policy)
{
    internal const string HostBindings = """
        report: async code => parse(await call("report", code, "")),
        goto: async (url, stage = "") => parse(await call("goto", url, stage)),
        submit: async (selector, stage = "") => parse(await call("submit", selector, stage)),
        fill: async (selector, value) => parse(await call("fill", selector, value)),
        click: async (selector, stage = "") => parse(await call("click", selector, stage)),
        waitForSelector: async (selector, timeoutMs = "") => parse(await call("waitForSelector", selector, String(timeoutMs))),
        text: async selector => parse(await call("text", selector, "")),
        attribute: async (selector, name) => parse(await call("attribute", selector, name)),
        json: async (selector, path) => parse(await call("json", selector, JSON.stringify(path))),
        authorEvidence: async (url, name) => parse(await call("authorEvidence", url, name)),
        rows: async (selector, columns) => parse(await call("rows", selector, JSON.stringify(columns))),
        downloadImage: async (url, mode = "") => parse(await call("downloadImage", url, mode))
        """;

    private readonly Func<CancellationToken, ValueTask<IDisposable>> requestGate =
        policy.RequestGate(manifest.Id, policy.BrowserRequests);
    private readonly object hostCalls = new();
    private Task<string>? pending;
    private int calls;
    private int requests;
    private Uri? source;
    private Uri? coverRequest;
    private IPage? coverPage;
    private Uri? requestedNavigation;
    private ExtractorResponse? canonicalResponse;
    private string? sourceRequestUrl;
    private bool sourceCommitted;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Uri, byte> nativeDocuments = new();
    private Uri? nativeSource;
    private Exception? networkFailure;
    private Exception? fatalNetworkFailure;

    private string? outcome;
    private int? navigationStatus;

    internal string NoMatchReason
    {
        get
        {
            var reason = navigationStatus switch
            {
                202 or 204 => "Upstream did not provide a usable page",
                404 or 410 when outcome is null or "Could not open the page" => "Page not found",
                _ => outcome ?? "No match reported by the extractor"
            };
            return navigationStatus is { } status ? $"{reason} (HTTP {status})" : reason;
        }
    }

    public Uri? Source
    {
        get
        {
            if (!Uri.TryCreate(page.Url, UriKind.Absolute, out var current) || !AllowsNavigation(current))
                return null;
            if (client is null)
            {
                if (nativeDocuments.ContainsKey(current)) nativeSource = current;
                if (nativeSource?.GetLeftPart(UriPartial.Authority) != current.GetLeftPart(UriPartial.Authority))
                    return null;
                Visited.TryAdd(current, 0);
                return current;
            }
            if (!sourceCommitted || source is null ||
                current.GetLeftPart(UriPartial.Authority) != source.GetLeftPart(UriPartial.Authority))
                return null;
            return sourceRequestUrl == page.Url ? source : current;
        }
    }
    public FetchedCover? Cover { get; private set; }
    public HttpRequestException? RequestFailure { get; private set; }
    internal Exception? HostFailure { get; private set; }
    public Exception? NetworkFailure => Volatile.Read(ref networkFailure) ?? FatalNetworkFailure;
    public Exception? FatalNetworkFailure => Volatile.Read(ref fatalNetworkFailure);
    public System.Collections.Concurrent.ConcurrentDictionary<Uri, byte> Visited { get; } = new();
    public System.Collections.Concurrent.ConcurrentDictionary<(Uri Edition, Uri Profile, string Name), byte> AuthorEvidence { get; } = new();

    public async Task ConfigureBrowserAsync()
    {
        if (client is null)
        {
            page.Response += (_, response) => ObserveNativeResponse(response, logDiagnostics: true);
            await AttachResponsePolicyAsync(page, cover: false);
            await context.RouteAsync("**/*", RouteNativeAsync);
            return;
        }

        page.FrameNavigated += (_, frame) =>
        {
            if (frame == page.MainFrame && frame.Url == sourceRequestUrl)
            {
                sourceCommitted = true;
                if (source is not null) Visited.TryAdd(source, 0);
            }
        };
        await context.RouteAsync("**/*", RelayAsync);
    }

    private Task AttachResponsePolicyAsync(IPage target, bool cover) =>
        ChromiumNetworkPolicy.AttachAsync(context, target,
            (url, document) => ExtractorDefinition.Allows(url, document && !cover ? manifest.NavigationOrigins : manifest.ResourceOrigins),
            (from, to, document) => !(cover && document) && from != coverRequest &&
                ExtractorDefinition.Allows(to, document ? manifest.NavigationOrigins : manifest.ResourceOrigins),
            url => url == coverRequest ? policy.CoverBytes : policy.ResponseBytes,
            requestGate, FailClosed, (error, main, destination) =>
            {
                logger?.LogDebug("Extractor {ExtractorId} {Operation} blocked a browser request to {Destination}: {Reason}",
                    manifest.Id, operation, DiagnosticAddress(destination), error.Message);
                if (main) Volatile.Write(ref networkFailure, error);
            }, token);

    private void FailClosed(Exception error)
    {
        if (Interlocked.CompareExchange(ref fatalNetworkFailure, error, null) is null)
        {
            logger?.LogWarning("Extractor {ExtractorId} {Operation} stopped by browser network policy: {FailureType} ({FailureReason})",
                manifest.Id, operation, error.GetType().Name, error.Message);
            _ = CloseFailedContextAsync();
        }
    }

    private async Task CloseFailedContextAsync()
    {
        try { await context.CloseAsync(); }
        catch (PlaywrightException) { /* The browser may already be disconnected. */ }
    }

    private async Task RouteNativeAsync(IRoute route)
    {
        var request = route.Request;
        try
        {
            var frame = request.Frame;
            var isDocument = request.IsNavigationRequest || request.ResourceType == "document";
            var cover = isDocument && frame.Page == coverPage;
            var main = isDocument && frame == page.MainFrame;
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var url) ||
                frame.Page != page && frame.Page != coverPage ||
                !ExtractorDefinition.Allows(url, isDocument && !cover ? manifest.NavigationOrigins : manifest.ResourceOrigins) ||
                cover && url != coverRequest ||
                request.Method is not ("GET" or "HEAD" or "POST" or "OPTIONS") ||
                request.PostDataBuffer is { Length: > 65_536 })
            {
                if (main || cover)
                    Volatile.Write(ref networkFailure, new InvalidDataException("Extractor request is outside its browser policy."));
                logger?.LogDebug("Extractor {ExtractorId} {Operation} blocked {ResourceType} request to {Destination}",
                    manifest.Id, operation, request.ResourceType, DiagnosticAddress(url));
                await route.AbortAsync();
                return;
            }
            if (main)
            {
                nativeDocuments.TryRemove(url, out _);
                nativeSource = null;
                Cover = null;
                RequestFailure = null;
                Volatile.Write(ref networkFailure, null);
            }
            await route.ContinueAsync();
        }
        catch (Exception error) when (error is PlaywrightException or InvalidOperationException or OperationCanceledException)
        {
            try { await route.AbortAsync(); }
            catch (PlaywrightException) { /* The context may already be closed. */ }
        }
    }

    private void ObserveNativeResponse(IResponse response, bool logDiagnostics = false)
    {
        if (coverRequest is { } image && Uri.TryCreate(response.Url, UriKind.Absolute, out var coverUrl) && coverUrl == image)
            ObserveStatus(response.Status);

        var request = response.Request;
        if (!request.IsNavigationRequest || request.Frame != page.MainFrame ||
            !Uri.TryCreate(response.Url, UriKind.Absolute, out var url) || !AllowsNavigation(url)) return;

        navigationStatus = response.Status;
        ObserveStatus(response.Status);
        if (logDiagnostics && response.Status == 202)
        {
            var wafAction = response.Headers.GetValueOrDefault("x-amzn-waf-action") switch
            {
                "challenge" => "challenge",
                "captcha" => "captcha",
                null => "absent",
                _ => "other"
            };
            logger?.LogInformation(
                "Extractor {ExtractorId} {Operation} received HTTP 202 from {Host} (x-amzn-waf-action: {WafAction})",
                manifest.Id, operation, url.IdnHost, wafAction);
        }
        if (response.Ok && response.Headers.TryGetValue("content-type", out var contentType) &&
            contentType.Split(';', 2)[0].Trim().ToLowerInvariant() is "text/html" or "application/xhtml+xml")
            nativeDocuments.TryAdd(url, 0);
    }

    private void ObserveStatus(int status)
    {
        if (status >= 400 && status is not (404 or 410))
            RequestFailure = new HttpRequestException("Extractor upstream request failed.", null, (System.Net.HttpStatusCode)status);
    }

    private async Task RelayAsync(IRoute route)
    {
        var request = route.Request;
        var isNavigation = request.IsNavigationRequest || request.ResourceType == "document";
        var mainNavigation = isNavigation && request.Frame == page.MainFrame;
        var coverNavigation = isNavigation && coverPage is not null && request.Frame == coverPage.MainFrame;
        var origins = isNavigation && !coverNavigation ? manifest.NavigationOrigins : manifest.ResourceOrigins;
        if (mainNavigation)
        {
            source = null;
            sourceRequestUrl = null;
            sourceCommitted = false;
            Cover = null;
            RequestFailure = null;
        }

        try
        {
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || !ExtractorDefinition.Allows(url, origins) ||
                (coverNavigation && url != coverRequest))
            {
                logger?.LogDebug("Extractor {ExtractorId} {Operation} blocked {ResourceType} destination {Destination}",
                    manifest.Id, operation, request.ResourceType, DiagnosticAddress(url));
                await route.AbortAsync();
                return;
            }

            if (Interlocked.Increment(ref requests) > policy.BrowserRequests ||
                request.Method is not ("GET" or "HEAD" or "POST" or "OPTIONS") ||
                request.PostDataBuffer is { Length: > 65_536 })
            {
                await route.AbortAsync();
                return;
            }

            // Playwright only routes the first URL in a redirect chain. The browser stays
            // offline and receives the final response from our origin-checking transport.
            var headers = (await request.AllHeadersAsync()).Where(pair => RequestHeaders.Contains(pair.Key))
                .ToDictionary();
            var downloadingCover = coverNavigation || request.ResourceType == "fetch" && url == coverRequest;
            var explicitNavigation = mainNavigation && request.Method == "GET" && requestedNavigation == url;
            var response = mainNavigation && canonicalResponse is { } cached && cached.Url == url
                ? cached
                : await ExtractorTransport.SendAsync(client!, url, origins,
                    downloadingCover ? policy.CoverBytes : policy.ResponseBytes,
                    new HttpMethod(request.Method), request.PostDataBuffer, headers, token,
                    sameOriginRedirects: true, rejectRedirects: downloadingCover, canonicalNavigation: explicitNavigation, requestGate: requestGate);
            if (explicitNavigation && response.Url != url && response.Status is >= 200 and < 300 &&
                response.MediaType?.ToLowerInvariant() is ("text/html" or "application/xhtml+xml"))
            {
                // Commit an inert document first, then replay the validated response at its real URL.
                // The browser sees the correct base for scripts, relative resources and final cookies.
                canonicalResponse = response;
                await route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = "<!doctype html>" });
                return;
            }
            if (mainNavigation) navigationStatus = response.Status;
            if ((mainNavigation || downloadingCover) && response.Status >= 400 && response.Status is not (404 or 410))
                RequestFailure = new HttpRequestException("Extractor upstream request failed.", null,
                    (System.Net.HttpStatusCode)response.Status);
            if (mainNavigation && response.Status >= 400)
            {
                logger?.Log(response.Status == 404 ? LogLevel.Debug : LogLevel.Warning,
                    "Extractor {ExtractorId} {Operation} navigation to {Host} returned HTTP {StatusCode}",
                    manifest.Id, operation, response.Url.IdnHost, response.Status);
            }
            if (coverNavigation && (response.Status is < 200 or >= 300 ||
                !IsCoverMediaType(response.MediaType?.ToLowerInvariant()) || response.Body.Length == 0))
            {
                await route.AbortAsync();
                return;
            }

            if (mainNavigation && response.Status is >= 200 and < 300 &&
                response.MediaType?.ToLowerInvariant() is "text/html" or "application/xhtml+xml")
            {
                source = response.Url;
                sourceRequestUrl = request.Url;
            }
            await route.FulfillAsync(new()
            {
                Status = response.Status,
                Headers = response.Headers,
                BodyBytes = response.Body
            });
        }
        catch (Exception exception) when (exception is InvalidDataException or HttpRequestException or
            IOException or PlaywrightException or OperationCanceledException)
        {
            if ((mainNavigation || coverNavigation) && exception is HttpRequestException requestFailure)
                RequestFailure = requestFailure;
            if (!token.IsCancellationRequested)
                logger?.Log(mainNavigation || coverNavigation || request.ResourceType == "fetch" && coverRequest is not null
                        ? LogLevel.Warning : LogLevel.Debug,
                    "Extractor {ExtractorId} {Operation} request failed: {ResourceType} {FailureType}",
                    manifest.Id, operation, request.ResourceType, exception switch
                    {
                        InvalidDataException => exception.Message,
                        HttpRequestException requestError => requestError.HttpRequestError.ToString(),
                        _ => exception.GetType().Name
                    });
            try { await route.AbortAsync(); }
            catch (PlaywrightException) { /* The context may already be closed. */ }
        }
    }

    private static readonly HashSet<string> RequestHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "accept", "content-type", "cookie", "origin", "referer", "user-agent",
        "access-control-request-method", "access-control-request-headers"
    };

    public Task<string> CallAsync(string method, string input, string argument)
    {
        lock (hostCalls)
        {
            token.ThrowIfCancellationRequested();
            if (pending is { IsCompleted: false } || ++calls > 64 || input.Length > 2048 || argument.Length > (method is "fill" or "json" or "rows" ? 2048 : method == "authorEvidence" ? 512 : 64))
                throw new InvalidDataException("Invalid or overlapping extractor host call.");
            return pending = ExecuteHostCallAsync(method, input, argument);
        }
    }

    private async Task<string> ExecuteHostCallAsync(string method, string input, string argument)
    {
        logger?.LogTrace("Extractor {ExtractorId} {Operation} starting host call {Method}", manifest.Id, operation, method);
        var stage = (method, argument) switch
        {
            ("goto", "homepage") => "homepage",
            ("submit", "isbn-search") => "submit ISBN search",
            ("goto", "edition") => "open edition",
            ("click", "edition-details") => "open edition details",
            _ => null
        };
        var navigationStage = stage is not null && method is ("goto" or "submit");
        if (navigationStage) navigationStatus = null;
        var started = Stopwatch.GetTimestamp();
        if (stage is not null)
            logger?.LogInformation("Extractor {ExtractorId} {Operation} starting {Stage}", manifest.Id, operation, stage);
        HostFailure = null;
        string result;
        try
        {
            result = await DispatchAsync(method, input, argument);
        }
        catch (Exception exception)
        {
            HostFailure = exception;
            if (stage is not null)
                LogStage(stage, navigationStage, started, token.IsCancellationRequested ? "cancelled" : "failed");
            if (!token.IsCancellationRequested)
                logger?.LogWarning("Extractor {ExtractorId} {Operation} host call {Method} ({Stage}) failed after {ElapsedMs} ms: {FailureType}",
                    manifest.Id, operation, method, stage ?? method, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    exception.GetType().Name);
            throw;
        }
        if (stage is not null)
            LogStage(stage, navigationStage, started, result is "null" or "false" ? "no usable result" : "completed");
        logger?.LogTrace("Extractor {ExtractorId} {Operation} host call {Method} returned {Length} characters",
            manifest.Id, operation, method, result.Length);
        return result;
    }

    private void LogStage(string stage, bool navigationStage, long started, string result)
    {
        var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (navigationStage && navigationStatus is { } status)
            logger?.LogInformation("Extractor {ExtractorId} {Operation} {Stage}: {Result}, HTTP {StatusCode}, {ElapsedMs} ms",
                manifest.Id, operation, stage, result, status, elapsed);
        else
            logger?.LogInformation("Extractor {ExtractorId} {Operation} {Stage}: {Result}, {ElapsedMs} ms",
                manifest.Id, operation, stage, result, elapsed);
    }

    public async Task DrainAsync()
    {
        Task<string>? call;
        lock (hostCalls) call = pending;
        if (call is null) return;
        try { await call; }
        catch (Exception) when (token.IsCancellationRequested) { }
    }

    private async Task<string> DispatchAsync(string method, string input, string argument)
    {
        switch (method)
        {
            case "report":
                outcome = input switch
                {
                    "page_unavailable" => "Could not open the page",
                    "no_candidates" => "No edition links found",
                    "edition_not_verified" when outcome == "No usable cover found" => outcome,
                    "edition_not_verified" => "Could not confirm the requested ISBN in the available editions",
                    "metadata_missing" => "Book metadata missing or unreadable",
                    "title_missing" => "Confirmed edition has no readable title",
                    "cover_missing" => "No usable cover found",
                    _ => outcome
                };
                return "null";

            case "goto":
                var destination = Resolve(input);
                if (!AllowsNavigation(destination))
                {
                    logger?.LogWarning("Extractor {ExtractorId} {Operation} blocked navigation origin {Host}",
                        manifest.Id, operation, destination.IdnHost);
                    throw new InvalidDataException("Extractor navigation requires an approved HTTPS origin.");
                }
                return await NavigateAsync(destination);

            case "fill" when Source is not null:
                await page.Locator(input).FillAsync(argument);
                return "true";

            case "submit" when Source is not null:
                var previousUrl = page.Url;
                var navigation = page.WaitForURLAsync(url => url != previousUrl, new()
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded
                });
                await Task.WhenAll(navigation, page.Locator(input).PressAsync("Enter"));
                return navigationStatus is 404 or 410 ? "null" : JsonSerializer.Serialize(Source?.AbsoluteUri);

            case "click" when Source is not null:
                try
                {
                    await page.Locator(input).ClickAsync(argument == "edition-details" ? new() { Timeout = 10000 } : null);
                    return "true";
                }
                catch (TimeoutException) when (argument == "edition-details" && !token.IsCancellationRequested)
                {
                    return "false";
                }

            case "waitForSelector":
                if (argument.Length == 0)
                {
                    await page.Locator(input).WaitForAsync();
                    return "true";
                }
                if (!int.TryParse(argument, out var timeoutMs) || timeoutMs is < 1 or > 10000)
                    throw new InvalidDataException("Extractor selector timeout must be between 1 and 10000 milliseconds.");
                try
                {
                    await page.Locator(input).First.WaitForAsync(new() { Timeout = timeoutMs });
                    return "true";
                }
                catch (TimeoutException) when (!token.IsCancellationRequested)
                {
                    logger?.LogInformation("Extractor {ExtractorId} {Operation} optional selector not visible within {TimeoutMs} ms",
                        manifest.Id, operation, timeoutMs);
                    return "false";
                }

            case "text" when Source is not null:
            case "attribute" when Source is not null:
                var values = await page.Locator(input).EvaluateAllAsync<string[]>(
                    "(elements, name) => elements.slice(0, 64).map(e => (name ? e.getAttribute(name) : e.textContent)?.slice(0, 32768) ?? '')",
                    method == "attribute" ? argument : "");
                return JsonSerializer.Serialize(values);

            case "json" when Source is not null:
                var path = JsonSerializer.Deserialize<string[]>(argument);
                if (path is not { Length: > 0 and <= 12 } || path.Any(part => part is null || part.Length > 256))
                    throw new InvalidDataException("Invalid extractor JSON path.");
                return await page.Locator(input).First.EvaluateAsync<string>("""
                    (element, path) => {
                        if ((element.textContent?.length ?? 0) > 2 * 1024 * 1024) return 'null';
                        try {
                            let value = JSON.parse(element.textContent);
                            for (const key of path) value = value != null && Object.hasOwn(value, key) ? value[key] : null;
                            const result = JSON.stringify(value);
                            return result && result.length <= 32768 ? result : 'null';
                        } catch { return 'null'; }
                    }
                    """, path);

            case "rows" when Source is not null:
                var columns = JsonSerializer.Deserialize<string?[][]>(argument);
                if (columns is not { Length: > 0 and <= 12 } || columns.Any(column =>
                    column is not { Length: 2 } || column[0]?.Length > 256 || column[1]?.Length > 64))
                    throw new InvalidDataException("Invalid extractor DOM projection.");
                return await page.Locator(input).EvaluateAllAsync<string>("""
                    (elements, columns) => JSON.stringify(elements.slice(0, 64).map(row =>
                        columns.map(([selector, attribute]) => {
                            const element = selector ? row.querySelector(selector) : row;
                            return (attribute ? element?.getAttribute(attribute) : element?.textContent)?.trim().slice(0, 512) || null;
                        })))
                    """, columns);

            case "authorEvidence" when operation == "authorBiography" && Source is { } edition:
                return await RecordAuthorEvidenceAsync(edition, Resolve(input), argument) ? "true" : "false";

            case "downloadImage" when operation == "cover" && Source is not null:
                return await DownloadCoverAsync(Resolve(input), argument);

            default:
                throw new InvalidDataException("Extractor host operation is unavailable.");
        }
    }

    private static string? DiagnosticAddress(Uri? address)
    {
        if (address?.Scheme is not ("http" or "https")) return null;
        var safe = address.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        return safe[..Math.Min(safe.Length, 512)];
    }

    private bool AllowsNavigation(Uri uri) => ExtractorDefinition.Allows(uri, manifest.NavigationOrigins);

    private async Task<string> NavigateAsync(Uri destination)
    {
        requestedNavigation = destination;
        try
        {
            var navigation = await page.GotoAsync(destination.AbsoluteUri, new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            if (client is null && navigation is not null) ObserveNativeResponse(navigation);
            if (canonicalResponse is { } canonical)
            {
                requestedNavigation = null;
                navigation = await page.GotoAsync(canonical.Url.AbsoluteUri, new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            }
            navigationStatus = navigation?.Status;
            return navigationStatus is 404 or 410 ? "null" : JsonSerializer.Serialize(Source?.AbsoluteUri);
        }
        finally
        {
            requestedNavigation = null;
            canonicalResponse = null;
        }
    }

    private async Task<bool> RecordAuthorEvidenceAsync(Uri edition, Uri profile, string name)
    {
        var expected = AuthorBiographyResult.Normalize(name);
        if (expected.Length == 0 || !ExtractorDefinition.Allows(profile, manifest.NavigationOrigins)) return false;

        var policy = manifest.AuthorEvidence;
        var links = await page.Locator(policy?.LinkSelector ?? "a[href]").EvaluateAllAsync<string[][]>("""
            (elements, nameSelector) => elements.slice(0, 512).map(element => [
                element.getAttribute('href') || '',
                ((nameSelector ? element.querySelector(nameSelector)?.textContent : null) ??
                    element.textContent ?? '').trim().slice(0, 512)
            ])
            """, policy?.NameSelector);
        if (policy?.CreditFragmentPrefix is { } prefix)
        {
            var profileId = AuthorBiographyResult.ProfileKey(policy, profile);
            var credited = profileId is not null && links.Any(link => link[0] == prefix + profileId &&
                AuthorBiographyResult.Normalize(link[1]) == expected);
            if (!credited) return false;
            links = links.Select(link => new[] { link[0], name }).ToArray();
        }
        if (policy?.ReadJsonLd == true)
        {
            var blocks = await page.Locator("script[type='application/ld+json']")
                .EvaluateAllAsync<string[]>("elements => elements.slice(0, 16).map(element => element.textContent.slice(0, 32768))");
            links = links.Concat(blocks.SelectMany(AuthorUrls)).ToArray();
        }
        if (!links.Any(link => CreditMatches(link[1]) &&
            Uri.TryCreate(edition, link[0], out var actual) &&
            AuthorBiographyResult.SameProfile(policy, profile, actual))) return false;
        AuthorEvidence.TryAdd((edition, profile, expected), 0);
        return true;

        bool CreditMatches(string credit)
        {
            if (AuthorBiographyResult.Normalize(credit) == expected) return true;
            if (policy?.AllowInvertedCredit != true) return false;
            return AuthorBiographyResult.Normalize(InvertCredit(credit)) ==
                AuthorBiographyResult.Normalize(InvertCredit(name));
        }

        static string InvertCredit(string credit)
        {
            var parts = credit.Split(',');
            return parts.Length == 2 && parts.All(part => !string.IsNullOrWhiteSpace(part))
                ? parts[1] + " " + parts[0]
                : credit;
        }
    }

    private static IReadOnlyList<string[]> AuthorUrls(string block)
    {
        var urls = new List<string[]>();
        try
        {
            using var document = JsonDocument.Parse(block);
            Read(document.RootElement);
        }
        catch (JsonException) { }
        return urls;

        void Read(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in node.EnumerateArray()) Read(child);
            }
            else if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("author", out var author))
                {
                    if (author.ValueKind == JsonValueKind.Array)
                        foreach (var credit in author.EnumerateArray()) Add(credit);
                    else Add(author);
                }
                if (node.TryGetProperty("@graph", out var graph)) Read(graph);
            }
        }

        void Add(JsonElement credit)
        {
            if (credit.ValueKind == JsonValueKind.Object && credit.TryGetProperty("url", out var url) &&
                url.ValueKind == JsonValueKind.String && url.GetString() is { } value &&
                credit.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
                name.GetString() is { } text)
                urls.Add([value, text]);
        }
    }

    private async Task<string> DownloadCoverAsync(Uri image, string mode)
    {
        Cover = null;
        RequestFailure = null;
        var product = Source;
        if (!ExtractorDefinition.Allows(image, manifest.ResourceOrigins))
        {
            logger?.LogWarning("Extractor {ExtractorId} {Operation} blocked cover origin {Host}",
                manifest.Id, operation, image.IdnHost);
            return "false";
        }

        if (mode is not ("" or "navigate"))
            throw new InvalidDataException("Unsupported extractor cover download mode.");
        coverRequest = image;
        try
        {
            var cover = mode == "navigate"
                ? await DownloadNavigatedCoverAsync(image)
                : await CoverDownloader.DownloadInPageAsync(page, image.AbsoluteUri, policy.CoverBytes);
            token.ThrowIfCancellationRequested();
            if (!cover.Success || Source != product || cover.Image is not { Length: > 0 } ||
                cover.Image.Length > policy.CoverBytes ||
                !IsCoverMediaType(cover.MimeType))
                return "false";

            Cover = cover;
            return "true";
        }
        catch (PlaywrightException)
        {
            token.ThrowIfCancellationRequested();
            return "false";
        }
        finally
        {
            if (coverPage is { } imagePage)
            {
                try { await imagePage.CloseAsync(); }
                catch (PlaywrightException) when (token.IsCancellationRequested) { }
                finally { coverPage = null; }
            }
            coverRequest = null;
        }
    }

    private async Task<FetchedCover> DownloadNavigatedCoverAsync(Uri image)
    {
        coverPage = await context.NewPageAsync();
        if (client is null)
        {
            coverPage.Response += (_, response) => ObserveStatus(response.Status);
            await AttachResponsePolicyAsync(coverPage, cover: true);
        }
        var response = await coverPage.GotoAsync(image.AbsoluteUri, new()
        {
            Referer = Source?.AbsoluteUri,
            WaitUntil = WaitUntilState.Commit
        });
        if (response is null || !response.Ok || !Uri.TryCreate(response.Url, UriKind.Absolute, out var actual) ||
            actual != image || !response.Headers.TryGetValue("content-type", out var contentType))
            return new() { Success = false };

        var type = contentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        if (!IsCoverMediaType(type))
            return new() { Success = false };

        var bytes = await response.BodyAsync();
        return new() { Success = bytes.Length <= policy.CoverBytes, Url = actual.AbsoluteUri, MimeType = type, Image = bytes };
    }

    internal static bool IsCoverMediaType(string? value) =>
        value is "image/jpeg" or "image/png" or "image/webp" or "image/gif" or "image/avif" or "image/bmp" or "image/tiff";

    private Uri Resolve(string input)
    {
        if (Uri.TryCreate(input, UriKind.Absolute, out var absolute) && absolute.Scheme != Uri.UriSchemeFile)
            return absolute;
        if (Source is not null && Uri.TryCreate(Source, input, out var relative))
            return relative;
        throw new InvalidDataException("Invalid extractor URL.");
    }
}
