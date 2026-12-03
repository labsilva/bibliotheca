using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Bibliotheca.Backend.Extractors;

internal static class ExtractorTelemetry
{
    private static readonly Meter Meter = new("Bibliotheca.Extractors");
    private static readonly Counter<long> Executions = Meter.CreateCounter<long>("bibliotheca.extractors.executions");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("bibliotheca.extractors.duration", "ms");

    internal static async Task<T> ObserveAsync<T>(string provider, string operation, string runtime, ILogger? logger,
        Func<Task<T>> execute, Func<T, bool> hasMatch, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = "failed";
        string? reason = null;
        try
        {
            var result = await execute();
            outcome = hasMatch(result) ? "matched" : "no_match";
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        catch (Exception error)
        {
            reason = ExtractorFailureReason.Classify(error) ?? "execution_failed";
            throw;
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var tags = new TagList
            {
                { "extractor.provider", provider }, { "extractor.operation", operation },
                { "extractor.runtime", runtime }, { "extractor.outcome", outcome }
            };
            Executions.Add(1, tags);
            Duration.Record(elapsed, tags);
            logger?.Log(outcome == "failed" ? LogLevel.Warning : LogLevel.Information,
                "Extractor {ExtractorId} {Operation} ({Runtime}) finished with {Outcome} in {ElapsedMs:F0} ms; reason {Reason}",
                provider, operation, runtime, outcome, elapsed, reason);
        }
    }
}
