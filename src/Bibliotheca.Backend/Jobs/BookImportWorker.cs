using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Extractors;
using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Services;
using Microsoft.EntityFrameworkCore;

namespace Bibliotheca.Backend.Jobs;

public sealed class BookImportWorker(
    BookImportSignal signal,
    IServiceScopeFactory scopeFactory,
    NotifyFetchedBookService notifications,
    ILogger<BookImportWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await ProcessNextAsync(stoppingToken))
                    await signal.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Could not update the import queue");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
        var import = await database.BookImports.AsTracking()
            .Where(import => import.CompletedAtUtc == null)
            .OrderBy(import => import.CreatedAtUtc).ThenBy(import => import.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (import is null)
            return false;

        if (!import.StartedAtUtc.HasValue)
        {
            import.StartedAtUtc = DateTime.UtcNow;
            await database.SaveChangesAsync(cancellationToken);
        }

        var edition = import.SelectedEdition;
        var position = import.Succeeded + import.Failed;
        var isbn = edition is null ? import.Isbns[position] : EditionIsbn.Normalize(edition.Isbn);
        (int? BookId, string Title)? book = null;
        try
        {
            var store = scope.ServiceProvider.GetRequiredService<StoreExternalEdition>();
            var job = scope.ServiceProvider.GetRequiredService<FetchBookJob>();
            StoreFetchedBookArgs? fetched = null;
            FetchedCover? cover = null;
            if (edition is null)
            {
                IsbnImportMetrics.Queue.Record((DateTime.UtcNow - import.CreatedAtUtc).TotalMilliseconds);
                fetched = await job.FetchAsync(isbn!, cancellationToken);
            }
            else if (await store.FindBookAsync(import.EditionProviderId!, edition.ExternalId, edition.Isbn, cancellationToken) is null)
            {
                cover = await scope.ServiceProvider.GetRequiredService<ExternalEditionCover>()
                    .FetchAsync(import.EditionProviderId!, edition, cancellationToken);
            }

            await using var transaction = await database.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable, cancellationToken);
            await database.Entry(import).ReloadAsync(cancellationToken);
            if (import.CompletedAtUtc.HasValue || import.Succeeded + import.Failed != position)
                return true;

            var shelf = import.ShelfId is { } id
                ? await store.FindShelfAsync(import.Owner, id, cancellationToken)
                    ?? throw new BookImportException("The destination shelf no longer exists.")
                : null;
            Book stored;
            if (edition is null)
            {
                var bookId = await job.StoreAsync(fetched!, cancellationToken);
                stored = await database.Books.SingleAsync(row => row.BookId == bookId, cancellationToken);
                if (shelf is not null)
                    await store.AssignShelfAsync(stored, shelf, cancellationToken, import.InitialReadingStatus);
                else if (import.InitialReadingStatus is { } status)
                {
                    var userId = await database.Users.Where(user => user.Name == import.Owner)
                        .Select(user => user.Id).SingleAsync(cancellationToken);
                    if (!await database.UsersBooks.AnyAsync(
                        row => row.UserId == userId && row.BookId == stored.BookId, cancellationToken))
                    {
                        database.UsersBooks.Add(new UserBook
                        {
                            UserId = userId, BookId = stored.BookId, ReadingStatus = status,
                            ReadingStartedAtUtc = status == BookReadingStatus.Reading ? DateTime.UtcNow : null,
                            ReadingTimestamp = status == BookReadingStatus.Read ? DateTime.Now : null
                        });
                    }
                }
            }
            else
            {
                stored = await store.StoreAsync(import.EditionProviderId!, edition, cover, shelf, cancellationToken);
                import.ResultBookId = stored.BookId;
            }

            if (edition is null) RecordIsbnAttempt(import, position);
            import.Succeeded++;
            if (import.Succeeded + import.Failed == import.Total)
                import.CompletedAtUtc = DateTime.UtcNow;
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            book = (stored.BookId, stored.Title);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Import {ImportId} failed", import.Id);
            var importId = import.Id;
            database.ChangeTracker.Clear();
            await using var transaction = await database.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable, cancellationToken);
            import = await database.BookImports.AsTracking().SingleAsync(row => row.Id == importId, cancellationToken);
            if (import.CompletedAtUtc.HasValue || import.Succeeded + import.Failed != position)
                return true;
            if (edition is null)
            {
                RecordIsbnAttempt(import, position);
                import.IsbnFailurePositions = [.. import.IsbnFailurePositions, position];
                import.IsbnFailureReasons = [.. import.IsbnFailureReasons, exception is BookImportException
                    ? exception.Message : "Could not import this ISBN."];
            }
            import.Failed++;
            if (import.Succeeded + import.Failed == import.Total)
                import.CompletedAtUtc = DateTime.UtcNow;
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        try
        {
            await notifications.SendAsync(import.Owner,
                new BookImportNotification(isbn ?? "", book.HasValue, book?.Title, book?.BookId, BookImportStatus.From(import)),
                cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not send notification for import {ImportId}", import.Id);
        }

        return true;
    }
    private static void RecordIsbnAttempt(BookImport import, int position)
    {
        // Older, partially processed batches have no timestamp for their earlier positions.
        import.IsbnAttemptedAtUtc = [.. import.IsbnAttemptedAtUtc,
            .. new DateTime?[position - import.IsbnAttemptedAtUtc.Length], DateTime.UtcNow];
    }
}
