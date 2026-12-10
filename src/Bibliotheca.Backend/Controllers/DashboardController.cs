using System.Linq.Expressions;
using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bibliotheca.Backend.Controllers;

[ApiController]
[Route("api/dashboard")]
public class DashboardController : Controller
{
    [HttpGet]
    [Route("")]
    [Authorize]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> DashboardAsync(
        [FromServices]BibliothecaDbContext context,
        CancellationToken cancellationToken)
    {
        var username = User.GetUsername();
        var userBooks = context.UsersBooks.Where(book => book.User.Name == username);
        var counts = await userBooks.GroupBy(book => book.ReadingStatus)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Status, row => row.Count, cancellationToken);

        var completed = userBooks.Where(book => book.ReadingStatus == BookReadingStatus.Read &&
            book.ReadingTimestamp.HasValue);
        var yearStart = new DateTime(DateTime.Today.Year, 1, 1);
        var yearEnd = yearStart.AddYears(1);
        var monthlyCounts = await completed
            .Where(book => book.ReadingTimestamp >= yearStart && book.ReadingTimestamp < yearEnd)
            .GroupBy(book => book.ReadingTimestamp!.Value.Month)
            .Select(group => new { Month = group.Key, Count = group.Count() })
            .ToArrayAsync(cancellationToken);
        var months = new int[12];
        foreach (var month in monthlyCounts)
            months[month.Month - 1] = month.Count;

        var readActivity = completed.Select(book => new
        {
            Id = book.BookId, book.Book.Title, Date = book.ReadingTimestamp!.Value, Kind = "read"
        });
        var favoriteActivity = userBooks.Where(book => book.AddedToFavoritesAt.HasValue).Select(book => new
        {
            Id = book.BookId, book.Book.Title, Date = book.AddedToFavoritesAt!.Value, Kind = "favorite"
        });
        var activity = await readActivity.Concat(favoriteActivity)
            .OrderByDescending(entry => entry.Date).ThenBy(entry => entry.Id).ThenByDescending(entry => entry.Kind)
            .Take(5).Select(entry => new DashboardActivity(entry.Id, entry.Title, entry.Date, entry.Kind))
            .ToArrayAsync(cancellationToken);

        var shelves = await context.Shelves.AsNoTracking().Where(shelf => shelf.User.Name == username)
            .OrderBy(shelf => shelf.ShelveName)
            .Select(shelf => new DashboardShelf(shelf.ShelveName, shelf.Books.Count))
            .ToArrayAsync(cancellationToken);
        var cutoff = DateTime.UtcNow.AddDays(-7);
        var imports = context.BookImports.Where(import => import.Owner == username);

        var currentBooks = await userBooks.Where(book => book.ReadingStatus == BookReadingStatus.Reading)
            .OrderByDescending(book => book.ModifiedOn).ThenBy(book => book.BookId)
            .Select(BookProjection).ToArrayAsync(cancellationToken);
        var genres = await userBooks.SelectMany(book => book.Book.Genres!)
            .GroupBy(genre => new { genre.BookGenreId, genre.Genre })
            .Select(group => new { Id = group.Key.BookGenreId, Name = group.Key.Genre, Count = group.Count() })
            .OrderByDescending(row => row.Count).ThenBy(row => row.Name).ThenBy(row => row.Id)
            .Take(5).Select(row => new DashboardBreakdown(row.Id, row.Name, row.Count)).ToArrayAsync(cancellationToken);
        var topAuthors = await userBooks.SelectMany(book => book.Book.Authors!)
            .GroupBy(author => new { author.AuthorId, author.AuthorName })
            .Select(group => new { Id = group.Key.AuthorId, Name = group.Key.AuthorName, Count = group.Count() })
            .OrderByDescending(row => row.Count).ThenBy(row => row.Name).ThenBy(row => row.Id)
            .Take(5).Select(row => new DashboardBreakdown(row.Id, row.Name, row.Count)).ToArrayAsync(cancellationToken);

        var model = new DashboardModel
        {
            CurrentYearReadBooks = new DashboardPanel { Title = "Books read this year", Description = "Books in your library that been read this year", Count = months.Sum() },
            ReadBooks = new DashboardPanel { Title = "Total Read books", Description = "Books in your library that have already been read", Count = counts.GetValueOrDefault(BookReadingStatus.Read) },
            UnreadBooks = new DashboardPanel { Title = "Unread books", Description = "Books in your library that are yet to be read", Count = counts.GetValueOrDefault(BookReadingStatus.Unread) },
            ReadingBooks = new DashboardPanel { Title = "Reading books", Description = "Books in your library that are currently being read", Count = counts.GetValueOrDefault(BookReadingStatus.Reading) },
            TotalPagesRead = new DashboardPanel { Title = "Total pages read", Description = "Sum of pages in your read books", Count = await TotalPagesReadAsync(context, username, cancellationToken) },
            CurrentBook = currentBooks.FirstOrDefault(),
            CurrentBooks = currentBooks,
            Genres = genres,
            TopAuthors = topAuthors,
            UnclassifiedBooks = await userBooks.CountAsync(book => !book.Book.Genres!.Any(), cancellationToken),
            NextBooks = await userBooks.Where(book => book.ReadingStatus == BookReadingStatus.Unread)
                .OrderBy(book => book.Book.CreatedAt).ThenBy(book => book.BookId)
                .Take(3).Select(BookProjection).ToArrayAsync(cancellationToken),
            ReadByMonth = months,
            Activity = activity,
            Shelves = shelves,
            UnshelvedCount = await context.Books.CountAsync(book => !book.Users.Any(row => row.User.Name == username && row.Shelve != null), cancellationToken),
            ActiveImports = await imports.CountAsync(import => import.CompletedAtUtc == null, cancellationToken),
            RecentFailedImports = await imports.CountAsync(import =>
                import.CompletedAtUtc >= cutoff && import.Failed > 0, cancellationToken)
        };

        return Ok(model);
    }

    [HttpGet("library-insights")]
    [Authorize]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<DashboardLibraryBook[]> LibraryInsightsAsync(
        [FromServices] BibliothecaDbContext context, CancellationToken token)
    {
        var owner = User.GetUsername();
        var books = await context.UsersBooks.AsNoTracking().Where(row => row.User.Name == owner)
            .OrderBy(row => row.Book.Title).ThenBy(row => row.BookId)
            .Select(row => new
            {
                Id = row.BookId, row.Book.Title, row.Book.PublishedOn, row.ReadingStatus,
                row.ReadingTimestamp, row.Rating, Favorite = row.Favorite || row.AddedToFavoritesAt != null,
                ShelfId = row.Shelve == null ? null : (int?)row.Shelve.ShelveId,
                Shelf = row.Shelve == null ? null : row.Shelve.ShelveName,
                Authors = row.Book.Authors!.OrderBy(author => author.AuthorName)
                    .Select(author => new DashboardLibraryTag(author.AuthorId, author.AuthorName)).ToArray(),
                Genres = row.Book.Genres!.OrderBy(genre => genre.Genre)
                    .Select(genre => new DashboardLibraryTag(genre.BookGenreId, genre.Genre)).ToArray(),
                Series = row.Book.Series == null ? null : new DashboardLibraryTag(row.Book.Series.SeriesId, row.Book.Series.Name)
            }).AsSplitQuery().ToArrayAsync(token);

        var pages = await context.Database.SqlQuery<LibraryPageCount>($"""
            SELECT b.BookId AS Id, CAST(json_extract(b.AdditionalData, '$.pages') AS TEXT) AS Value
            FROM UsersBooks ub JOIN Users u ON u.Id = ub.UserId JOIN Books b ON b.BookId = ub.BookId
            WHERE u.Name = {owner} AND json_type(b.AdditionalData, '$.pages') IN ('integer', 'text')
            """).ToDictionaryAsync(row => row.Id, row => row.Value, token);

        return books.Select(book => new DashboardLibraryBook(book.Id, book.Title, book.PublishedOn?.Year,
            int.TryParse(pages.GetValueOrDefault(book.Id), out var count) && count > 0 ? count : null,
            book.ReadingStatus, book.ReadingTimestamp, book.Favorite, book.Rating, book.ShelfId, book.Shelf,
            book.Authors, book.Genres, book.Series)).ToArray();
    }

    private sealed record LibraryPageCount(int Id, string Value);

    private static readonly Expression<Func<UserBook, DashboardBook>> BookProjection = book => new DashboardBook(
        book.BookId, book.Book.Title,
        string.Join(", ", book.Book.Authors!.OrderBy(author => author.AuthorId).Select(author => author.AuthorName)),
        book.Shelve == null ? null : book.Shelve.ShelveName,
        book.ReadingStartedAtUtc.HasValue ? DateTime.SpecifyKind(book.ReadingStartedAtUtc.Value, DateTimeKind.Utc) : null);

    private static async Task<int> TotalPagesReadAsync(BibliothecaDbContext context, string username, CancellationToken cancellationToken)
    {
        // AdditionalData uses a value converter. Extract only the page value, then retain the
        // catalogue's integer parsing rules for legacy metadata such as "+120" and "120 pages".
        var values = context.Database.SqlQuery<string>($"""
            SELECT CAST(json_extract(b.AdditionalData, '$.pages') AS TEXT) AS Value
            FROM UsersBooks AS ub
            JOIN Users AS u ON u.Id = ub.UserId
            JOIN Books AS b ON b.BookId = ub.BookId
            WHERE u.Name = {username} AND ub.ReadingStatus = {nameof(BookReadingStatus.Read)}
              AND json_type(b.AdditionalData, '$.pages') IN ('integer', 'text')
            """);
        var total = 0;
        await foreach (var value in values.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            if (int.TryParse(value, out var pages) && pages > 0)
                total = checked(total + pages);
        }
        return total;
    }
}
