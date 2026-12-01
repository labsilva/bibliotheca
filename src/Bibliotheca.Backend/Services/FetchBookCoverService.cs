using Bibliotheca.Backend.Fetchers;

namespace Bibliotheca.Backend.Services;

public class FetchBookCoverService : FetcherBaseService, IServiceExecutor<FetchBookCoverServiceArgs, FetchedCover>
{
    private readonly IEnumerable<ICoverFetcher> _coverFetchers;
    private readonly ILogger<FetchBookCoverService> _logger;

    public FetchBookCoverService(
        IEnumerable<ICoverFetcher> coverFetchers,
        ILogger<FetchBookCoverService> logger)
    {
        _coverFetchers = coverFetchers;
        _logger = logger;
    }

    public async Task<FetchedCover> ExecuteAsync(
        FetchBookCoverServiceArgs args, 
        CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Prioritizing cover fetchers");
        var fetchers = PrioritizeFetchers(_coverFetchers);
        FetchedCover? cover = null;
        var attempts = new List<string>();
        foreach (var coverFetcher in fetchers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fetcherName = coverFetcher is Extractors.JavaScriptExtractorFetcher extractor ? extractor.Id : coverFetcher.GetType().Name;
            _logger.LogInformation("Trying {fetcher}", fetcherName);
            try
            {
                cover = await coverFetcher.FetchCoverAsync(args.Isbn, cancellationToken);
                if (cover.Success)
                {
                    _logger.LogInformation("Cover fetched from {fetcher}", fetcherName);
                    break;
                }
                var reason = cover.FailureReason ?? "No match reported by the extractor";
                attempts.Add($"{fetcherName}: {reason}");
                _logger.LogInformation("No cover returned by {Fetcher} for ISBN {Isbn}: {Reason}", fetcherName, args.Isbn, reason);
            }
            catch (Exception ex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var reason = Extractors.ExtractorFailureReason.Describe(ex);
                attempts.Add($"{fetcherName}: {reason}");
                _logger.LogError(ex, "Fetching cover from {Fetcher} failed for ISBN {Isbn}: {Reason}", fetcherName, args.Isbn, reason);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return cover?.Success == true
            ? cover
            : (cover ?? new FetchedCover { Success = false }) with { FailedAttempts = attempts };
    }
}

public record FetchBookCoverServiceArgs 
{
    public string Isbn { get; init; }  

}