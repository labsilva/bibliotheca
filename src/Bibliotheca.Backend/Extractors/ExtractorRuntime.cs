using System.Text.Json;
using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Options;
using Bibliotheca.Backend.Services;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Bibliotheca.Backend.Extractors;

internal sealed class ExtractorRuntime(IOptions<PlaywrightOptions> options, IHttpClientFactory? fixtureClients = null, ILogger<ExtractorRuntime>? logger = null,
    ExtractorExecutionPolicy? executionPolicy = null, IHostEnvironment? environment = null)
    : PlaywrightFetcher(options)
{
    internal const string FixtureClientName = "JavaScriptExtractors";
    private readonly ExtractorExecutionPolicy policy = executionPolicy ?? ExtractorExecutionPolicy.Default;
    private static readonly TimeSpan CleanupLimit = TimeSpan.FromSeconds(2);

    public Task<ExtractorResult?> RunAsync(ExtractorDefinition definition, string operation, string isbn,
        CancellationToken cancellationToken, Action<string>? onNoMatch = null) =>
        RunAsync(definition, operation, isbn, (json, session) =>
        {
            var result = ExtractorResult.Parse(json, isbn, session.Source, session.Cover);
            if (result is null) onNoMatch?.Invoke(session.NoMatchReason);
            return result;
        }, cancellationToken);

    internal Task<AuthorBiographyResult?> RunAuthorAsync(ExtractorDefinition definition, AuthorBiographyInput input,
        CancellationToken cancellationToken) =>
        RunAsync(definition, "authorBiography", JsonSerializer.Serialize(input, AuthorBiographyResult.JsonOptions),
            (json, session) => AuthorBiographyResult.Parse(json, definition.Manifest, input, session.Source,
                session.Visited, session.AuthorEvidence.Keys.ToHashSet()), cancellationToken);

    internal Task<ExternalEdition[]?> RunEditionAsync(ExtractorDefinition definition, string operation, EditionExtractorInput input,
        CancellationToken cancellationToken) =>
        RunAsync(definition, operation, JsonSerializer.Serialize(input, AuthorBiographyResult.JsonOptions),
            (json, session) => JavaScriptEditionProvider.Parse(json, definition.Manifest, input, session.Source),
            cancellationToken);

    private Task<T?> RunAsync<T>(ExtractorDefinition definition, string operation, string input,
        Func<string, ExtractorSession, T?> parse, CancellationToken cancellationToken) where T : class =>
        ExtractorTelemetry.ObserveAsync(definition.Manifest.Id, operation, "browser", logger,
            () => ExecuteAsync(definition, operation, input, parse, cancellationToken),
            result => result is not null && (result is not Array entries || entries.Length > 0), cancellationToken);

    private async Task<T?> ExecuteAsync<T>(ExtractorDefinition definition, string operation, string input,
        Func<string, ExtractorSession, T?> parse, CancellationToken cancellationToken) where T : class
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(policy.BrowserTimeout);
        using var hardStop = new CancellationTokenSource();
        using var registration = deadline.Token.Register(() => hardStop.CancelAfter(CleanupLimit));
        try
        {
            using var slot = await policy.EnterExecutionAsync(deadline.Token);
            using var client = fixtureClients?.CreateClient(FixtureClientName);
            var diagnosticsRoot = environment?.IsDevelopment() == true && BrowserOptions.CaptureScreenshotsOnFailure
                ? environment.ContentRootPath : null;
            return await WithBrowserAsync(async (browser, discoveredProxy) =>
            {
                await using var proxy = client is null
                    ? await ExtractorBrowserProxy.StartAsync(BrowserOptions, definition.Manifest, discoveredProxy, deadline.Token)
                    : null;
                return await RunInBrowserAsync(browser, client, definition, operation, input, parse, deadline.Token, logger, policy,
                    diagnosticsRoot, BrowserOptions.DiagnosticsDirectory, proxy?.Settings);
            }, hardStop.Token);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested)
            {
                logger?.LogWarning("Extractor {ExtractorId} {Operation} timed out", definition.Manifest.Id, operation);
                throw new TimeoutException("JavaScript extractor exceeded its deadline.");
            }
            throw;
        }
    }

    internal static Task<ExtractorResult?> RunInBrowserAsync(IBrowser browser, HttpClient client,
        ExtractorDefinition definition, string operation, string isbn, CancellationToken token, ILogger? logger = null) =>
        RunInBrowserAsync(browser, client, definition, operation, isbn,
            (json, session) => ExtractorResult.Parse(json, isbn, session.Source, session.Cover), token, logger,
            ExtractorExecutionPolicy.Default, null, null);

    private static async Task<T?> RunInBrowserAsync<T>(IBrowser browser, HttpClient? client,
        ExtractorDefinition definition, string operation, string input, Func<string, ExtractorSession, T?> parse,
        CancellationToken token, ILogger? logger, ExtractorExecutionPolicy policy, string? diagnosticsRoot,
        string? diagnosticsDirectory, Proxy? proxy = null) where T : class
    {
        token.ThrowIfCancellationRequested();
        if (client is null && proxy is null)
            throw new InvalidOperationException("Chromium extraction requires a scoped proxy.");
        var context = await browser.NewContextAsync(new()
        {
            JavaScriptEnabled = true,
            ServiceWorkers = ServiceWorkerPolicy.Block,
            Offline = client is not null,
            Proxy = proxy,
            AcceptDownloads = false
        });
        context.SetDefaultTimeout((float)policy.BrowserTimeout.TotalMilliseconds);
        using var sessionStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        ExtractorSession? session = null;
        IPage? page = null;
        try
        {
            token.ThrowIfCancellationRequested();
            await context.RouteWebSocketAsync("**/*", socket => _ = socket.CloseAsync());
            page = await context.NewPageAsync();
            session = new ExtractorSession(context, page, client, definition.Manifest, operation, sessionStop.Token, logger, policy);
            await session.ConfigureBrowserAsync();
            string json;
            try
            {
                json = await JintExtractorExecutor.EvaluateAsync(definition.Script, operation, input, session.CallAsync, token,
                    definition.Manifest.Id, logger, structuredInput: operation is "authorBiography" or "editionSearch" or "editionResolve",
                    hostBindings: ExtractorSession.HostBindings);
            }
            catch (Jint.Runtime.PromiseRejectedException) when (session.NetworkFailure is { } violation && !token.IsCancellationRequested)
            {
                throw violation;
            }
            catch (Jint.Runtime.PromiseRejectedException exception) when (session.RequestFailure is { } failure && !token.IsCancellationRequested)
            {
                throw new HttpRequestException(failure.Message, exception, failure.StatusCode);
            }
            catch (Jint.Runtime.PromiseRejectedException) when (!token.IsCancellationRequested &&
                session.HostFailure is (PlaywrightException or TimeoutException))
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(session.HostFailure!);
                throw;
            }
            if (session.FatalNetworkFailure is { } fatal)
                throw fatal;
            if (session.NetworkFailure is { } networkFailure && (json is "null" or "[]" || operation == "cover" && session.Cover is null))
                throw networkFailure;
            if (session.RequestFailure is { } requestFailure && (json is "null" or "[]" || operation == "cover" && session.Cover is null))
                throw requestFailure;
            try
            {
                var result = parse(json, session);
                logger?.LogDebug("Extractor {ExtractorId} {Operation} result: {Outcome}",
                    definition.Manifest.Id, operation, result is null ? "no match" : "validated");
                return result;
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException)
            {
                logger?.LogWarning("Extractor {ExtractorId} {Operation} returned an invalid result: {FailureType}",
                    definition.Manifest.Id, operation, exception is InvalidDataException ? exception.Message : exception.GetType().Name);
                throw;
            }
        }
        catch (Exception) when (diagnosticsRoot is not null && page is { IsClosed: false })
        {
            await CaptureFailureAsync(page, definition.Manifest.Id, operation, diagnosticsRoot, diagnosticsDirectory, logger);
            throw;
        }
        finally
        {
            await sessionStop.CancelAsync();
            // Closing the context interrupts any outstanding Playwright call before we drain it.
            try { await context.CloseAsync(); }
            finally
            {
                if (session is not null) await session.DrainAsync();
            }
        }
    }

    private static async Task CaptureFailureAsync(IPage page, string extractorId, string operation,
        string root, string? configuredDirectory, ILogger? logger)
    {
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            var directory = Path.GetFullPath(
                string.IsNullOrWhiteSpace(configuredDirectory) ? "data/playwright-diagnostics" : configuredDirectory, root);
            var filename = $"{extractorId}-{operation}-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.png";
            var path = Path.Combine(directory, filename);
            // Capture only the viewport and keep the work within the driver's cleanup window.
            var image = await page.ScreenshotAsync(new() { Timeout = 750, Animations = ScreenshotAnimations.Disabled })
                .WaitAsync(budget.Token);
            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(path, image, budget.Token);
            logger?.LogInformation("Extractor {ExtractorId} {Operation} failure screenshot saved to {ScreenshotPath}.",
                extractorId, operation, path);
        }
        catch (Exception exception)
        {
            logger?.LogWarning("Extractor {ExtractorId} {Operation} could not save a failure screenshot ({FailureType}).",
                extractorId, operation, exception.GetType().Name);
        }
    }
}
