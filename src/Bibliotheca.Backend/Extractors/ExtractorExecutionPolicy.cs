using System.Collections.Concurrent;
using System.Net;
using System.Threading.RateLimiting;

namespace Bibliotheca.Backend.Extractors;

internal sealed class ExtractorExecutionPolicy : IDisposable
{
    internal static ExtractorExecutionPolicy Default { get; } = new(new ConfigurationBuilder().Build());
    private readonly SemaphoreSlim executions;
    private readonly SemaphoreSlim network;
    private readonly int minimumInterval;
    private readonly ConcurrentDictionary<string, Lazy<TokenBucketRateLimiter>> rateLimits = new(StringComparer.Ordinal);

    internal int ApiRequests { get; }
    internal int BrowserRequests { get; }
    internal int ResponseBytes { get; }
    internal int CoverBytes { get; }
    internal TimeSpan ApiTimeout { get; }
    internal TimeSpan BrowserTimeout { get; }

    internal ExtractorExecutionPolicy(IConfiguration limits)
    {
        executions = new(Read("ConcurrentExecutions", 4), 4);
        network = new(Read("ConcurrentRequests", 8), 8);
        ApiRequests = Read("ApiRequests", 48);
        BrowserRequests = Read("BrowserRequests", 512, defaultValue: 128);
        ResponseBytes = Read("ResponseBytes", 2 * 1024 * 1024);
        CoverBytes = Read("CoverBytes", 5 * 1024 * 1024);
        ApiTimeout = TimeSpan.FromSeconds(Read("ApiTimeoutSeconds", 60));
        BrowserTimeout = TimeSpan.FromSeconds(Read("BrowserTimeoutSeconds", 120, defaultValue: 15));
        minimumInterval = limits.GetValue("MinimumRequestIntervalMs", 25);
        if (minimumInterval is < 25 or > 60_000)
            throw new InvalidDataException("MinimumRequestIntervalMs must be between 25 and 60000.");

        int Read(string key, int maximum, int? defaultValue = null)
        {
            var value = limits.GetValue(key, defaultValue ?? maximum);
            if (value < 1 || value > maximum)
                throw new InvalidDataException($"Extractor limit {key} must be between 1 and {maximum}.");
            return value;
        }
    }

    internal async ValueTask<IDisposable> EnterExecutionAsync(CancellationToken token)
    {
        await executions.WaitAsync(token);
        return new Slot(executions);
    }

    internal Func<CancellationToken, ValueTask<IDisposable>> RequestGate(string packageId, int requests, int declaredInterval = 0)
    {
        var remaining = requests;
        return async token =>
        {
            if (Interlocked.Decrement(ref remaining) < 0)
                throw new InvalidDataException("Extractor exceeded its network request budget.");

            var limiter = rateLimits.GetOrAdd(packageId, _ => new(() => new TokenBucketRateLimiter(new()
            {
                TokenLimit = 1,
                TokensPerPeriod = 1,
                ReplenishmentPeriod = TimeSpan.FromMilliseconds(Math.Max(declaredInterval, minimumInterval)),
                AutoReplenishment = true,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 32
            }))).Value;
            using var lease = await limiter.AcquireAsync(1, token);
            if (!lease.IsAcquired)
                throw new HttpRequestException("Extractor rate limit queue is full.", null, HttpStatusCode.TooManyRequests);

            await network.WaitAsync(token);
            return new Slot(network);
        };
    }

    public void Dispose()
    {
        executions.Dispose();
        network.Dispose();
        foreach (var limiter in rateLimits.Values)
            if (limiter.IsValueCreated) limiter.Value.Dispose();
    }

    private sealed class Slot(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? gate = semaphore;
        public void Dispose() => Interlocked.Exchange(ref gate, null)?.Release();
    }
}
