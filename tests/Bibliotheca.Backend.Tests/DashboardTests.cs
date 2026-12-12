using System.Security.Claims;
using Bibliotheca.Backend.Controllers;
using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bibliotheca.Backend.Tests;

public class DashboardTests
{
    [Fact]
    public async Task DashboardMatchesPersonalStatisticsAndOrderedListsOnALargeLibrary()
    {
        await using var db = await TestDatabase.CreateDatabaseAsync();
        var start = new DateTime(DateTime.Today.Year, 1, 1);
        var alice = Shelf("alice");
        var bob = Shelf("bob");
        var authors = new[] { new Author { AuthorName = "Writer A" }, new Author { AuthorName = "Writer B" } };
        var fiction = new BookGenre { Genre = "Fiction" };
        var mystery = new BookGenre { Genre = "Mystery" };
        object?[] pages = [120, " +28 ", "none", "10 pages", -10, null, true, 3.5, "2147483648"];
        var books = Enumerable.Range(0, 300).Select(i =>
        {
            var pageValue = pages[i / 3 % pages.Length];
            var book = new Book
            {
                BookId = i + 1, Title = $"Book {i}", Isbn = $"test-{i}", CreatedBy = "test", ModifiedBy = "test",
                CreatedAt = start.AddDays(-(i / 8)), Authors = authors.ToList(),
                Genres = i % 3 == 0 ? [fiction, mystery] : i % 3 == 1 ? [fiction] : [],
                AdditionalData = new() { ["description"] = new string('a', 1024) },
            };
            if (pageValue != null)
                book.AdditionalData["pages"] = pageValue;
            return new UserBook
            {
                Book = book, User = alice.User, Shelve = alice, ReadingStatus = (BookReadingStatus)(i % 3),
                ModifiedOn = i % 2 == 0 ? start.AddDays(i / 7) : null,
                ReadingStartedAtUtc = i % 3 == 1 && i % 2 == 0 ? DateTime.SpecifyKind(start.AddDays(-i), DateTimeKind.Utc) : null,
                ReadingTimestamp = i % 7 == 0 ? null : start.AddDays(i % 14 == 1 ? -1 : i),
                AddedToFavoritesAt = i % 3 == 0 ? start.AddDays(i) : null
            };
        }).ToArray();
        db.UsersBooks.AddRange(books);
        db.UsersBooks.Add(new UserBook
        {
            Book = books[0].Book, User = bob.User, Shelve = bob, ReadingStatus = BookReadingStatus.Read,
            ReadingTimestamp = start.AddYears(2)
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var dashboard = await LoadDashboardAsync(db, "alice");

        var completed = books.Where(book => book.ReadingStatus == BookReadingStatus.Read).ToArray();
        var months = Enumerable.Range(1, 12).Select(month => completed.Count(book =>
            book.ReadingTimestamp?.Year == start.Year && book.ReadingTimestamp.Value.Month == month));
        Assert.Equal(months, dashboard.ReadByMonth);
        Assert.Equal(months.Sum(), dashboard.CurrentYearReadBooks.Count);
        Assert.Equal(100, dashboard.ReadBooks.Count);
        Assert.Equal(100, dashboard.ReadingBooks.Count);
        Assert.Equal(100, dashboard.UnreadBooks.Count);
        Assert.Equal(12 * 120 + 11 * 28, dashboard.TotalPagesRead.Count);

        var current = books.Where(book => book.ReadingStatus == BookReadingStatus.Reading)
            .OrderByDescending(book => book.ModifiedOn).ThenBy(book => book.BookId)
            .Select(book => new DashboardBook(book.BookId, book.Book.Title, "Writer A, Writer B", "alice shelf", book.ReadingStartedAtUtc))
            .ToArray();
        Assert.Equal(current, dashboard.CurrentBooks);
        Assert.Equal(current[0], dashboard.CurrentBook);
        Assert.Equal(new[] { ("Fiction", 200), ("Mystery", 100) }, dashboard.Genres.Select(row => (row.Name, row.Count)));
        Assert.Equal(new[] { ("Writer A", 300), ("Writer B", 300) }, dashboard.TopAuthors.Select(row => (row.Name, row.Count)));
        Assert.Equal(100, dashboard.UnclassifiedBooks);
        var next = books.Where(book => book.ReadingStatus == BookReadingStatus.Unread)
            .OrderBy(book => book.Book.CreatedAt).ThenBy(book => book.BookId).Take(3);
        Assert.Equal(next.Select(book => new DashboardBook(book.BookId, book.Book.Title, "Writer A, Writer B", "alice shelf")), dashboard.NextBooks);
        var activity = completed.Where(book => book.ReadingTimestamp.HasValue)
            .Select(book => new DashboardActivity(book.BookId, book.Book.Title, book.ReadingTimestamp!.Value, "read"))
            .Concat(books.Where(book => book.AddedToFavoritesAt.HasValue)
                .Select(book => new DashboardActivity(book.BookId, book.Book.Title, book.AddedToFavoritesAt!.Value, "favorite")))
            .OrderByDescending(entry => entry.Date).ThenBy(entry => entry.Id).Take(5);
        Assert.Equal(activity, dashboard.Activity);
        Assert.Equal(new DashboardShelf("alice shelf", 300), Assert.Single(dashboard.Shelves));

        var library = new LibrariesController
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "bob")], "test"))
                }
            }
        };
        var filtered = Assert.IsType<OkObjectResult>(await library.ListAsync(db, null, 0, 20, default, genreId: fiction.BookGenreId));
        Assert.Equal(books[0].BookId, Assert.Single(Assert.IsType<PaginatedResult<BookIndexItem>>(filtered.Value).Items).Id);
        filtered = Assert.IsType<OkObjectResult>(await library.ListAsync(db, null, 0, 20, default, authorId: authors[0].AuthorId));
        Assert.Equal(books[0].BookId, Assert.Single(Assert.IsType<PaginatedResult<BookIndexItem>>(filtered.Value).Items).Id);
        filtered = Assert.IsType<OkObjectResult>(await library.ListAsync(db, null, 0, 20, default, genreId: 0));
        Assert.Empty(Assert.IsType<PaginatedResult<BookIndexItem>>(filtered.Value).Items);

        var bobInsights = await DashboardFor("bob").LibraryInsightsAsync(db, default);
        var insight = Assert.Single(bobInsights);
        Assert.Equal(books[0].BookId, insight.Id);
        Assert.Equal(BookReadingStatus.Read, insight.Status);
        Assert.Equal(120, insight.Pages);
        Assert.Equal("bob shelf", insight.Shelf);
        Assert.Equal(new[] { "Writer A", "Writer B" }, insight.Authors.Select(author => author.Name));
        Assert.Equal(new[] { "Fiction", "Mystery" }, insight.Genres.Select(genre => genre.Name));
        Assert.Empty(await DashboardFor("no-books").LibraryInsightsAsync(db, default));

        var empty = await LoadDashboardAsync(db, "no-books");
        Assert.Null(empty.CurrentBook);
        Assert.Empty(empty.CurrentBooks);
        Assert.Empty(empty.Genres);
        Assert.Empty(empty.TopAuthors);
        Assert.Equal(0, empty.UnclassifiedBooks);
        Assert.Empty(empty.NextBooks);
        Assert.Empty(empty.Activity);
        Assert.Empty(empty.Shelves);
        Assert.Equal(0, empty.TotalPagesRead.Count);
        Assert.Equal(new int[12], empty.ReadByMonth);
    }

    private static Shelve Shelf(string name) => new()
    {
        ShelveId = 1, ShelveName = $"{name} shelf",
        User = new User { Name = name, Email = $"{name}@example.invalid", FullName = name, Password = "test", Settings = "{}" }
    };

    private static async Task<DashboardModel> LoadDashboardAsync(BibliothecaDbContext db, string username)
    {
        var response = Assert.IsType<OkObjectResult>(await DashboardFor(username).DashboardAsync(db, default));
        return Assert.IsType<DashboardModel>(response.Value);
    }

    private static DashboardController DashboardFor(string username) => new()
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", username)], "test"))
            }
        }
    };
}
