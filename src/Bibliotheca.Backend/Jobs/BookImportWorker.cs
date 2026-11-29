using Bibliotheca.Backend.Data;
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

        using var importLogScope = NLog.ScopeContext.PushProperty("ImportId", import.Id);
        if (!import.StartedAtUtc.HasValue)
        {
            import.StartedAtUtc = DateTime.UtcNow;
            await database.SaveChangesAsync(cancellationToken);
        }

        var edition = import.SelectedEdition;
        var position = import.Succeeded + import.Failed;
        var isbn = edition is null ? import.Isbns[position] : EditionIsbn.Normalize(edition.Isbn);
        var persistence = scope.ServiceProvider.GetRequiredService<StoreFetchedBookService>();
        var editions = scope.ServiceProvider.GetRequiredService<StoreExternalEdition>();
        (int BookId, string Title)? book = null;
        try
        {
            StoreFetchedBookArgs prepared;
            if (edition is null)
            {
                IsbnImportMetrics.Queue.Record((DateTime.UtcNow - import.CreatedAtUtc).TotalMilliseconds);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(90));
                prepared = await scope.ServiceProvider.GetRequiredService<FetchBookJob>()
                    .FetchAsync(isbn!, deadline.Token).WaitAsync(deadline.Token);
            }
            else
            {
                prepared = new StoreFetchedBookArgs { Book = edition.ToFetchedBook() };
            }
            await persistence.PrepareProfilesAsync(prepared, cancellationToken);

            await using var transaction = await database.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable, cancellationToken);
            await database.Entry(import).ReloadAsync(cancellationToken);
            if (!IsCurrent()) return true;
            var shelf = import.ShelfId is { } shelfId ? await editions.FindShelfAsync(import.Owner, shelfId, cancellationToken) : null;
            if (import.ShelfId.HasValue && shelf is null)
                throw new BookImportException("The destination shelf no longer exists.");

            Book stored;
            if (edition is null)
            {
                stored = await persistence.ApplyAsync(prepared, cancellationToken);
                if (shelf is not null)
                    await editions.AssignShelfAsync(stored, shelf, cancellationToken);
            }
            else
            {
                stored = await editions.StoreAsync(import.EditionProviderId!, edition, prepared, shelf, cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                import.ResultBookId = stored.BookId;
            }
            import.Succeeded++;
            CompleteIfFinished();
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
            if (!IsCurrent()) return true;
            if (edition is null)
            {
                import.IsbnFailurePositions = [.. import.IsbnFailurePositions, position];
                import.IsbnFailureReasons = [.. import.IsbnFailureReasons, exception switch
                {
                    BookImportException or BookMetadataProvidersUnavailableException => exception.Message,
                    OperationCanceledException => "Provider request timed out.",
                    _ => "Could not import this ISBN."
                }];
            }
            import.Failed++;
            CompleteIfFinished();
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

        bool IsCurrent() => import.CompletedAtUtc is null && import.Succeeded + import.Failed == position;

        void CompleteIfFinished()
        {
            if (import.Succeeded + import.Failed == import.Total)
                import.CompletedAtUtc = DateTime.UtcNow;
        }
    }
}
