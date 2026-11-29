using Bibliotheca.Backend.Services;

namespace Bibliotheca.Backend.Jobs;

public sealed class FetchBookJob(FetchBookMetadataService metadata)
{
    internal async Task<StoreFetchedBookArgs> FetchAsync(string isbn, CancellationToken cancellationToken)
    {
        var fetched = await metadata.ExecuteAsync(new FetchBookMetadataServiceArgs
        {
            Isbn = isbn,
            FailOnProviderErrors = true
        }, cancellationToken);
        if (!fetched.Book.Success)
            throw new BookImportException("No metadata was found for this ISBN.");

        return new StoreFetchedBookArgs
        {
            Book = fetched.Book,
            Cover = fetched.Cover.Success ? fetched.Cover : null
        };
    }
}

internal sealed class BookImportException(string message) : Exception(message);
