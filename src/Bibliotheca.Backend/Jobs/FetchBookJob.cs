using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Services;

namespace Bibliotheca.Backend.Jobs;

public class FetchBookJob 
{
    private readonly FetchBookMetadataService _fetchBookMetadataService;
    private readonly StoreFetchedBookService _storeFetchedBookService;
    private readonly ILogger<FetchBookJob> _logger;

    public FetchBookJob(
        FetchBookMetadataService fetchBookMetadataService,
        StoreFetchedBookService storeFetchedBookService,
        ILogger<FetchBookJob> logger)
    {
        _fetchBookMetadataService = fetchBookMetadataService;
        _storeFetchedBookService = storeFetchedBookService;
        _logger = logger;
    }

    internal async Task<StoreFetchedBookArgs> FetchAsync(string isbn, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Processing request for ISBN {Isbn}", isbn);
        var data = await _fetchBookMetadataService.ExecuteAsync(new FetchBookMetadataServiceArgs
        {
            Isbn = isbn
        }, cancellationToken);
        if (data.Success)
            return new StoreFetchedBookArgs { Book = data.Book, Cover = data.Cover };

        _logger.LogWarning("ISBN {Isbn} data fetch failed", isbn);
        var metadataFailed = !data.Book.Success;
        var summary = metadataFailed ? "No metadata was found for this ISBN." : "Could not retrieve the book cover.";
        var attempts = metadataFailed ? data.Book.FailedAttempts : data.Cover.FailedAttempts;
        throw new BookImportException(string.Join("\n", new[] { summary }.Concat(attempts)));
    }

    internal async Task<int> StoreAsync(StoreFetchedBookArgs data, CancellationToken cancellationToken)
    {
        var result = await _storeFetchedBookService.ExecuteAsync(data, cancellationToken);
        if (!result.Result || result.BookId is not { } bookId)
            throw new InvalidOperationException("Could not save the imported book.");
        return bookId;
    }

    public ICoverFetcher[] PrioritizeFetchers(IEnumerable<ICoverFetcher> fetchers)
    {
        return fetchers
            .Select(s => new
            {
                Fetcher = s,
                HasPriority = s.GetType().IsAssignableTo(typeof(IFetcherPriority)),
            })
            .Select(s => new
            {
                s.Fetcher,
                s.HasPriority,
                Priority = s.HasPriority ? s.Fetcher.GetType().GetProperty("Priority").GetValue(s.Fetcher) : 100
            })
            .OrderBy(o => o.Priority)
            .Select(s => s.Fetcher)
            .ToArray();
    }
}

internal sealed class BookImportException(string message) : Exception(message);
