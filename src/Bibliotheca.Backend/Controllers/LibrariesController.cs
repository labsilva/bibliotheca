using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Models;
using Bibliotheca.Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Bibliotheca.Backend.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bibliotheca.Backend.Controllers;

[ApiController]
[Route("/api/library")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class LibrariesController : Controller
{
    [HttpGet]
    [Route("")]
    public async Task<IActionResult> IndexAsync(
        [FromServices]BibliothecaDbContext context,
        CancellationToken cancellationToken)
    {
        var data = await context
            .Users
            .AsNoTracking()
            .GroupBy(g => g.FullName, e => new { e.FullName, e.Id, Total = e.Books.Count() })
            .Select(s => new LibraryIndexViewModelItem
            {
                LibraryId = s.First().Id,
                Library = s.First().FullName,
                BookCount = s.First().Total
            })
            .ToArrayAsync(cancellationToken);
        return Ok(new LibraryIndexViewModel
        {
            Libraries = data
        });
    }

    public record LibraryIndexViewModel
    {
        public LibraryIndexViewModelItem[] Libraries { get; init; }
    }

    public record LibraryIndexViewModelItem
    {
        public int LibraryId { get; init; }
        public string Library { get; init; }
        public int BookCount { get; init; }
    }

    [HttpGet]
    [Route("books")]
    [Authorize]
    public async Task<IActionResult> ListAsync(
        [FromServices] BibliothecaDbContext dbContext,
        string? list,
        int? page,
        int? size,
        CancellationToken cancellationToken,
        int? genreId = null, int? authorId = null)
    {
        if (BookPage.From(page, size) is not { } pagination)
            return BadRequest("Page must be non-negative and size must be between 1 and 100.");

        var username = User.GetUsername();
        var query = dbContext.UsersBooks.AsNoTracking()
            .Where(userBook => userBook.User.Name == username);
        query = list switch
        {
            "unread" => query.Where(userBook => userBook.ReadingStatus == BookReadingStatus.Unread),
            "reading" => query.Where(userBook => userBook.ReadingStatus == BookReadingStatus.Reading),
            "read" => query.Where(userBook => userBook.ReadingStatus == BookReadingStatus.Read),
            _ => query
        };

        if (genreId is { } genre)
            query = genre == 0 ? query.Where(row => !row.Book.Genres!.Any()) :
                query.Where(row => row.Book.Genres!.Any(item => item.BookGenreId == genre));
        if (authorId is { } author)
            query = query.Where(row => row.Book.Authors!.Any(item => item.AuthorId == author));

        var total = await query.CountAsync(cancellationToken);
        var ordered = list == "read"
            ? query.OrderByDescending(userBook => userBook.ReadingTimestamp)
            : query.OrderByDescending(userBook => userBook.Book.CreatedAt);

        var books = await ordered.ThenBy(userBook => userBook.BookId)
            .Skip(pagination.Offset)
            .Take(pagination.Size)
            .Select(s => new BookIndexItem
            {
                Title = s.Book.Title,
                Subtitle = s.Book.Subtitle,
                Author = string.Join(", ", s.Book.Authors.Select(s => s.AuthorName)),
                Status = s.ReadingStatus.ToString(),
                Id = s.BookId,
                Series = s.Book.Series != null ? s.Book.Series!.Name : null,
                Cover = $"/api/books/{s.BookId}/cover"
            }).ToArrayAsync(cancellationToken);

        return Ok(new PaginatedResult<BookIndexItem>
        {
            Items = books,
            Page = pagination.Index,
            Total = total
        });
    }

    [HttpGet]
    [Route("shelves")]
    [Authorize]
    public async Task<IActionResult> ShelvesAsync(
        [FromServices] BibliothecaDbContext context,
        CancellationToken cancellationToken)
    {
        var username = User.GetUsername();
        var data = await context
            .Shelves
            .AsNoTracking()
            .AsSplitQuery()
            .Include(i => i.User)
            .Where(w => w.User.Name.Equals(username))
            .Select(s => new
            {
                LibraryId = s.User.Id,
                Library = s.User.FullName,
                ShelveId = s.ShelveId,
                Shelve = s.ShelveName,
                BookCount = s.Books.Count(),
            })
            .GroupBy(g => new
            {
                g.LibraryId,
                g.Library,
                g.ShelveId,
                g.Shelve
            }, e => new
            {
                e.LibraryId,
                e.Library,
                e.ShelveId,
                e.Shelve,
                e.BookCount
            })
            .ToArrayAsync(cancellationToken);

        return Ok(new ShelvesIndexViewModel
        {
            LibraryId = data.First().Key.LibraryId,
            Library = data.First().Key.Library,
            Shelves = data.Select(s => new ShelvesIndexViewModelItem
            {
                ShelveId = s.Key.ShelveId,
                Shelve = s.Key.Shelve,
                BookCount = s.First().BookCount
            }).ToArray()
        });
    }

    public record ShelvesIndexViewModel
    {
        public int LibraryId { get; init; }
        public string Library { get; init; }
        public ShelvesIndexViewModelItem[] Shelves { get; init; }
    }

    public record ShelvesIndexViewModelItem
    {
        public int ShelveId { get; init; }
        public string Shelve { get; init; }
        public int BookCount { get; init; }
    }

    [HttpPost]
    [Route("shelves/{name}")]
    [Authorize]
    public async Task<IActionResult> AddShelveAsync(
        [FromServices] BibliothecaDbContext context,
        string name,
        CancellationToken cancellationToken)
    {
        var username = User.GetUsername();
        var user = await context
            .Users
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Name.Equals(username), cancellationToken);

        if (user == null) 
        {
            return NotFound();
        }

        var shelve = new Shelve
        {
            ShelveId = (await context.Shelves.CountAsync(cancellationToken)) + 1,
            UserId = user.Id,
            ShelveName = name
        };
        await context.Shelves.AddAsync(shelve, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        return Ok();
    }

    [HttpGet]
    [Route("shelves/{name}/books")]
    [Authorize]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetBooksFromShelfAsync(
        [FromServices] BibliothecaDbContext context,
        string name,
        CancellationToken cancellationToken,
        [FromQuery] int? page = null,
        [FromQuery] int? size = null)
    {
        if (BookPage.From(page, size) is not { } pagination)
            return BadRequest("Page must be non-negative and size must be between 1 and 100.");

        var username = User.GetUsername();
        var shelf = context.Shelves.AsNoTracking()
            .Where(entry => entry.ShelveName == name && entry.User.Name == username);
        if (!await shelf.AnyAsync(cancellationToken))
            return NotFound();

        var query = shelf.SelectMany(entry => entry.Books);
        var ordered = query.OrderBy(entry => entry.Book.Title).ThenBy(entry => entry.BookId);
        var paged = page.HasValue || size.HasValue;
        var total = paged ? await query.CountAsync(cancellationToken) : 0;
        var content = await (paged ? ordered.Skip(pagination.Offset).Take(pagination.Size) : ordered)
            .Select(entry => new BookIndexItem
            {
                Title = entry.Book.Title,
                Subtitle = entry.Book.Subtitle,
                Author = string.Join(", ", entry.Book.Authors.Select(author => author.AuthorName)),
                AuthorId = entry.Book.Authors.Select(author => (int?)author.AuthorId).FirstOrDefault(),
                Status = entry.ReadingStatus.ToString(),
                Id = entry.BookId,
                SeriesId = entry.Book.Series == null ? null : entry.Book.Series.SeriesId,
                Series = entry.Book.Series == null ? null : entry.Book.Series.Name,
                Cover = $"/api/books/{entry.BookId}/cover"
            })
            .ToArrayAsync(cancellationToken);

        if (!paged)
            return Ok(content);

        return Ok(new PaginatedResult<BookIndexItem>
        {
            Items = content,
            Page = pagination.Index,
            Total = total
        });
    }

    [HttpPut]
    [Route("shelves/{name}/books/{bookId}")]
    [Authorize]
    public async Task<IActionResult> AddOrUpdateBookToShelfAsync(
        [FromServices] BibliothecaDbContext context,
        string name,
        int bookId,
        CancellationToken cancellationToken)
    {
        var username = User.GetUsername();

        var shelve = await context
            .Shelves
            .FirstOrDefaultAsync(f => f.ShelveName == name && f.User.Name == username, cancellationToken);

        if(shelve is null)
        {
            return NotFound();
        }

        var user = await context
            .Users
            .FirstAsync(f => f.Name == username, cancellationToken);

        var userBook = await context
            .UsersBooks
            .AsTracking()
            .Include(book => book.Shelve)
            .FirstOrDefaultAsync(f => f.BookId == bookId && f.UserId == user.Id, cancellationToken);

        var addedToFavorites = shelve.IsFavorites && userBook?.Shelve?.IsFavorites != true;
        if(userBook is null)
        {
            // Add to shelf
            userBook = new UserBook
            {
                BookId = bookId,
                ShelveId = shelve.ShelveId,
                Shelve = shelve,
                User = user,
                ReadingStatus = BookReadingStatus.Unread,
                ModifiedOn = DateTime.Now,
                Favorite = false,
            };
            await context.UsersBooks.AddAsync(userBook, cancellationToken);
        }
        else
        {
            // Update shelf
            userBook.ShelveId = shelve.ShelveId;
            userBook.Shelve = shelve;
        }

        if (addedToFavorites)
            userBook.AddedToFavoritesAt = DateTime.Now;

        try
        {

            await context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            return Problem(
                statusCode: 500,
                detail: ex.Message);
        }

        return Ok();
    }

    [HttpGet("unshelved/books")]
    [Authorize]
    public Task<BookIndexItem[]> UnshelvedBooksAsync([FromServices] BibliothecaDbContext context, CancellationToken token)
    {
        var username = User.GetUsername();
        return context.Books.AsNoTracking().Where(book => !book.Users.Any(row => row.User.Name == username && row.Shelve != null))
            .OrderBy(book => book.Title).ThenBy(book => book.BookId)
            .Select(book => new BookIndexItem
            {
                Id = book.BookId, Title = book.Title, Subtitle = book.Subtitle,
                Author = string.Join(", ", book.Authors.Select(author => author.AuthorName)),
                Status = book.Users.Where(row => row.User.Name == username)
                    .Select(row => row.ReadingStatus.ToString()).FirstOrDefault() ?? "Unshelved",
                Cover = $"/api/books/{book.BookId}/cover"
            }).ToArrayAsync(token);
    }

    [HttpPut("unshelved/move-books")]
    [Authorize]
    [RequestSizeLimit(256 * 1024)]
    public async Task<IActionResult> AssignUnshelvedAsync([FromServices] BibliothecaDbContext context,
        MoveShelfBooksRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Destination) || !ValidBooks(request.BookIds))
            return BadRequest("Choose a destination shelf and at least one book.");

        var username = User.GetUsername();
        await using var transaction = await context.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, token);
        var destination = await context.Shelves.AsTracking()
            .FirstOrDefaultAsync(shelf => shelf.User.Name == username && shelf.ShelveName == request.Destination, token);
        if (destination is null) return NotFound();

        var ids = request.BookIds.Distinct().ToArray();
        if (await context.Books.CountAsync(book => ids.Contains(book.BookId) &&
            !book.Users.Any(row => row.UserId == destination.UserId && row.Shelve != null), token) != ids.Length)
            return SelectionChanged();

        var assignedAt = DateTime.UtcNow;
        var existing = await context.UsersBooks.AsTracking()
            .Where(row => row.UserId == destination.UserId && ids.Contains(row.BookId))
            .ToDictionaryAsync(row => row.BookId, token);
        foreach (var id in ids)
        {
            if (!existing.TryGetValue(id, out var row))
            {
                row = new UserBook { UserId = destination.UserId, BookId = id, ReadingStatus = BookReadingStatus.Unread };
                context.UsersBooks.Add(row);
            }
            row.ShelveId = destination.ShelveId;
            row.Shelve = destination;
            row.ModifiedOn = assignedAt;
            if (destination.IsFavorites)
                row.AddedToFavoritesAt = assignedAt;
        }
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return Ok(new { AssignedAt = assignedAt, ExistingBookIds = existing.Keys.ToArray() });
    }

    [HttpPut("shelves/{sourceName}/undo-assignment")]
    [Authorize]
    [RequestSizeLimit(256 * 1024)]
    public async Task<IActionResult> UndoAssignmentAsync([FromServices] BibliothecaDbContext context,
        string sourceName, UndoShelfAssignmentRequest request, CancellationToken token)
    {
        if (!ValidBooks(request.BookIds) || request.AssignedAt == default)
            return BadRequest("Choose an assignment to undo.");

        var username = User.GetUsername();
        await using var transaction = await context.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, token);
        var ids = request.BookIds.Distinct().ToArray();
        var rows = await context.UsersBooks.AsTracking().Where(row => row.User.Name == username && ids.Contains(row.BookId))
            .Include(row => row.Shelve).ThenInclude(shelf => shelf.User).ToArrayAsync(token);
        if (rows.Length == 0) return NoContent();
        var existing = (request.ExistingBookIds ?? []).ToHashSet();
        if (rows.Length != ids.Length || rows.Any(row => row.Shelve is null || row.Shelve.User.Name != username ||
            row.Shelve.ShelveName != sourceName || row.ModifiedOn != request.AssignedAt ||
            (!existing.Contains(row.BookId) && (row.ReadingStatus != BookReadingStatus.Unread ||
                row.ReadingTimestamp.HasValue || row.Rating.HasValue || row.Comments is not null || row.Favorite ||
                row.AddedToFavoritesAt != (row.Shelve.IsFavorites ? request.AssignedAt : null)))))
            return SelectionChanged();

        foreach (var row in rows)
        {
            if (row.AddedToFavoritesAt == request.AssignedAt && row.Shelve?.IsFavorites == true)
                row.AddedToFavoritesAt = null;
            if (!existing.Contains(row.BookId))
                context.UsersBooks.Remove(row);
            else
            {
                row.Shelve = null;
                row.ShelveId = 0;
            }
        }
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return NoContent();
    }

    private static bool ValidBooks(int[]? ids) => ids is { Length: > 0 } && ids.All(id => id > 0);

    private ObjectResult SelectionChanged() => Problem(statusCode: StatusCodes.Status409Conflict,
        detail: "The selection has changed. Reload the shelf and select the books again.");

    public sealed record UndoShelfAssignmentRequest(int[] BookIds, DateTime AssignedAt, int[]? ExistingBookIds = null);

    [HttpPut("shelves/{sourceName}/move-books")]
    [Authorize]
    [RequestSizeLimit(256 * 1024)]
    public async Task<IActionResult> MoveBooksAsync(
        [FromServices] BibliothecaDbContext context, string sourceName, MoveShelfBooksRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Destination) || !ValidBooks(request.BookIds))
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: "Choose a destination shelf and at least one book.");

        var username = User.GetUsername();
        await using var transaction = await context.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken);
        var shelves = await context.Shelves.AsTracking()
            .Where(shelf => shelf.User.Name == username &&
                (shelf.ShelveName == sourceName || shelf.ShelveName == request.Destination))
            .ToArrayAsync(cancellationToken);
        var source = shelves.FirstOrDefault(shelf => shelf.ShelveName == sourceName);
        var destination = shelves.FirstOrDefault(shelf => shelf.ShelveName == request.Destination);
        if (source is null || destination is null) return NotFound();
        if (source.ShelveId == destination.ShelveId)
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Choose another shelf.");

        var ids = request.BookIds.Distinct().ToArray();
        var books = await context.UsersBooks.AsTracking().Include(book => book.Shelve)
            .Where(book => book.UserId == source.UserId && book.Shelve.UserId == source.UserId &&
                ids.Contains(book.BookId))
            .ToArrayAsync(cancellationToken);
        // A retry after a lost response must not change data already committed.
        if (books.Length == ids.Length && books.All(book => book.Shelve.ShelveId == destination.ShelveId))
            return NoContent();
        if (books.Length != ids.Length || books.Any(book => book.Shelve.ShelveId != source.ShelveId))
            return SelectionChanged();

        var now = DateTime.Now;
        foreach (var book in books)
        {
            book.ShelveId = destination.ShelveId;
            book.Shelve = destination;
            if (destination.IsFavorites && !source.IsFavorites)
                book.AddedToFavoritesAt = now;
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return NoContent();
    }

    public sealed record MoveShelfBooksRequest(string Destination, int[] BookIds);

    [HttpDelete]
    [Route("shelves/{name}/books/{bookId}")]
    [Authorize]
    public async Task<IActionResult> RemoveBookFromShelfAsync(
        [FromServices] BibliothecaDbContext context,
        string name,
        int bookId,
        CancellationToken cancellationToken)
    {
        var username = User.GetUsername();

        var user = await context
            .Users
            .FirstAsync(f => f.Name == username, cancellationToken);

        var userBook = await context
            .UsersBooks
            .FirstOrDefaultAsync(f => f.User.Name == username &&
                f.Shelve.ShelveName == name && 
                f.BookId == bookId, cancellationToken);

        if(userBook is null)
        {
            return NotFound();
        }
        
        try
        {
            context.UsersBooks.Remove(userBook);
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            return Problem(
                statusCode: 500,
                detail: ex.Message);
        }

        return Ok();
    }

    [HttpPost]
    [Route("_upload")]
    [RequestSizeLimit(1024 * 1024)]
    [Authorize(Policy = CataloguePolicies.Import)]
    public async Task<IActionResult> UploadBooksAsync(
        [FromServices] IsbnFileUploadPreProcessService preProcessService,
        [FromServices] IsbnFileUploadProcessService isbnFileUploadProcess,
        LibraryUploadModel model,
        CancellationToken cancellationToken)
    {
        if(model.File is null)
        {
            return Problem("No file provided");
        }

        // Parse file type
        var preProcessResult = await preProcessService.ExecuteAsync(new IsbnFileUploadPreProcessArgs { File = model.File }, cancellationToken);
        if(!preProcessResult.Success)
        {
            return Problem(
                preProcessResult.ProblemDetails!.Detail,
                preProcessResult.ProblemDetails!.Instance,
                preProcessResult.ProblemDetails!.Status,
                preProcessResult.ProblemDetails!.Title,
                preProcessResult.ProblemDetails!.Type,
                preProcessResult.ProblemDetails!.Extensions);
        }

        return await isbnFileUploadProcess.ExecuteAsync(new IsbnFileUploadProcessArgs
        {
            File = model.File,
            Separator = preProcessResult.Separator,
            Owner = User.GetUsername(),
            InitialReadingStatus = model.InitialReadingStatus
        }, cancellationToken);
    }

    public record LibraryUploadModel
    {
        public int LibraryId { get; set; }
        public BookReadingStatus? InitialReadingStatus { get; set; }
        public IFormFile File { get; set; }
    }
}
