using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net.Sockets;
using System.Text.Json;
using Jint.Runtime;
using Microsoft.Playwright;

namespace Bibliotheca.Backend.Extractors;

internal sealed class ExtractorOriginBlockedException(string message) : IOException(message);

internal static class ExtractorTelemetry
{
    internal const string MeterName = "Bibliotheca.Extractors";
    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Attempts = Meter.CreateCounter<long>("bibliotheca.extractor.attempts");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("bibliotheca.extractor.duration", "ms");
    private static readonly Histogram<double> BrowserWait = Meter.CreateHistogram<double>("bibliotheca.extractor.browser.wait", "ms");
    private static long activeBrowserSlots;
    private static readonly ObservableGauge<long> ActiveBrowsers =
        Meter.CreateObservableGauge("bibliotheca.extractor.browser.active", () => Interlocked.Read(ref activeBrowserSlots));
    private static readonly Counter<long> Rejections = Meter.CreateCounter<long>("bibliotheca.extractor.network.rejected");

    internal const string Success = "success";
    internal const string NoMatch = "no_match";
    internal const string AmbiguousAuthor = "ambiguous_author";
    internal const string OriginBlocked = "origin_blocked";

    internal static string Match(bool hasResult) => hasResult ? Success : NoMatch;

    internal static string Classify(Exception error) => error switch
    {
        ExtractorOriginBlockedException => OriginBlocked,
        TimeoutException => "timeout",
        OperationCanceledException => "cancelled",
        HttpRequestException { InnerException: ExtractorOriginBlockedException } => OriginBlocked,
        HttpRequestException { StatusCode: not null } => "upstream_http",
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => "dns_failure",
        HttpRequestException { InnerException: SocketException
            { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } } => "dns_failure",
        HttpRequestException => "network_failure",
        MemoryLimitExceededException => "memory_limit",
        InvalidDataException or JsonException => "invalid_result",
        PlaywrightException => "browser_failure",
        PromiseRejectedException or JavaScriptException => "script_failure",
        _ => "unexpected_failure"
    };

    internal static async Task<T> ObserveAsync<T>(ExtractorDefinition definition, string operation, ILogger? logger,
        Func<Task<T>> execute, Func<T, string> resultCode)
    {
        var start = Stopwatch.GetTimestamp();
        T result;
        try
        {
            result = await execute();
        }
        catch (Exception error)
        {
            Finish(Classify(error), (error as HttpRequestException)?.StatusCode);
            throw;
        }

        Finish(resultCode(result));
        return result;

        void Finish(string code, System.Net.HttpStatusCode? httpStatus = null)
        {
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            TagList tags = new() { { "provider", definition.Manifest.Id }, { "operation", operation }, { "outcome", code } };
            Attempts.Add(1, tags);
            Duration.Record(elapsed, tags);
            NLog.ScopeContext.TryGetProperty("ImportId", out var importId);
            logger?.Log(code is Success or NoMatch or AmbiguousAuthor or "cancelled" ? LogLevel.Information : LogLevel.Warning,
                "Extractor {ExtractorId} {Operation} revision {ScriptRevision} finished with {Outcome} in {ElapsedMs} ms (import {ImportId}, upstream HTTP {HttpStatus})",
                definition.Manifest.Id, operation, definition.ScriptRevision, code, elapsed, importId, (int?)httpStatus);
        }
    }

    internal static void RecordBrowserWait(string provider, string operation, long start) =>
        BrowserWait.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds, new TagList
        {
            { "provider", provider }, { "operation", operation }
        });

    internal static void ChangeActiveBrowserSlots(int count) => Interlocked.Add(ref activeBrowserSlots, count);

    internal static void RecordBlockedOrigin(string provider, string operation) =>
        Rejections.Add(1, new TagList { { "provider", provider }, { "operation", operation }, { "outcome", OriginBlocked } });
}
