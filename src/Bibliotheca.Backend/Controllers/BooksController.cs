using Bibliotheca.Backend.Jobs;
using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Models;
using Microsoft.AspNetCore.Authorization;
using Bibliotheca.Backend.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bibliotheca.Backend.Controllers;

[ApiController]
[Route("api/books")]
public class BooksController : Controller
{
    private readonly ILogger<BooksController> _logger;
    private readonly IConfiguration? _configuration;

    public BooksController(ILogger<BooksController> logger, IConfiguration? configuration = null)
    {
        _logger = logger;
        _configuration = configuration;
    }

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [Route("")]
    public async Task<IActionResult> ListAsync(
        [FromServices] BibliothecaDbContext dbContext,
        string? list,
        int? page,
        int? size,
        CancellationToken cancellationToken,
        string? search = null)
    {
        if (BookPage.From(page, size) is not { } pagination)
            return BadRequest("Page must be non-negative and size must be between 1 and 100.");

        var username = User.GetUsername();
        var personal = list is "reading" or "read";
        if (personal && string.IsNullOrEmpty(username))
            return Challenge();

        var query = dbContext.Books.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(book => book.Title.Contains(term) ||
                book.Authors.Any(author => author.AuthorName.Contains(term)));
        }
        if (list == "unshelved")
            query = query.Where(book => !book.Users.Any(row => row.User.Name == username && row.Shelve != null));

        var readingStatus = list == "read" ? BookReadingStatus.Read : BookReadingStatus.Reading;
        if (personal)
            query = query.Where(book => book.Users.Any(userBook =>
                userBook.User.Name == username && userBook.ReadingStatus == readingStatus));

        var total = await query.CountAsync(cancellationToken);
        var ordered = list == "read"
            ? query.OrderByDescending(book => book.Users
                .Where(userBook => userBook.User.Name == username && userBook.ReadingStatus == readingStatus)
                .Max(userBook => userBook.ReadingTimestamp))
            : query.OrderByDescending(book => book.CreatedAt);

        var books = await ordered.ThenBy(book => book.BookId)
            .Skip(pagination.Offset)
            .Take(pagination.Size)
            .Select(s => new BookIndexItem
            {
                Title = s.Title,
                Subtitle = s.Subtitle,
                Author = string.Join(", ", s.Authors.Select(s => s.AuthorName)),
                Status = personal ? readingStatus.ToString() : "Unshelved",
                Id = s.BookId,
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
    [Route("{id}")]
    [ProducesResponseType<BookDetailsViewModel>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BookDetailsViewModel>> DetailsAsync(
        [FromServices] BibliothecaDbContext dbContext,
        int id,
        CancellationToken cancellationToken,
        [FromServices] IAuthorizationService? authorization = null)
    {
        var data = await dbContext
            .Books
            .AsNoTracking()
            .AsSplitQuery()
            .Include(i => i.Authors)
            .Include(i => i.Collection)
            .Include(i => i.Publisher)
            .Include(i => i.ExternalLinks)
            .Include(i => i.Genres)
            .Include(i => i.Series)
            .Include(i => i.Tags)
            .Where(w => w.BookId == id)
            .FirstOrDefaultAsync(cancellationToken);

        if (data is null)
            return NotFound();

        var username = User.GetUsername();
        ReaderBookDetails? userBook = null;
        ShelfDetails[] shelves = [];
        if (!string.IsNullOrEmpty(username))
        {
            userBook = await dbContext.UsersBooks.AsNoTracking()
                .Where(row => row.BookId == id && row.User.Name == username)
                .Select(row => new ReaderBookDetails(row.BookId, row.ReadingStatus, row.ReadingTimestamp,
                    row.Rating, row.Comments, row.Favorite, row.AddedToFavoritesAt, row.ModifiedOn,
                    row.Shelve == null ? null : new ShelfDetails(row.ShelveId, row.Shelve.ShelveName)))
                .FirstOrDefaultAsync(cancellationToken);

            shelves = await dbContext.Shelves.AsNoTracking()
                .Where(row => row.User.Name == username)
                .OrderBy(row => row.ShelveName).ThenBy(row => row.ShelveId)
                .Select(row => new ShelfDetails(row.ShelveId, row.ShelveName))
                .ToArrayAsync(cancellationToken);
        }

        var book = new CatalogueBookDetail(data.BookId, data.Isbn, data.Title, data.Subtitle, data.PublishedOn,
            data.ModifiedOn, data.AdditionalData, data.HasManualCover,
            data.Authors?.Select(row => new BookAuthorDetail(row.AuthorId, row.AuthorName, row.PhotoUrl)).ToArray() ?? [],
            data.Genres?.Select(row => new BookGenreDetail(row.BookGenreId, row.Genre)).ToArray() ?? [],
            data.Tags.Select(row => new BookTagDetail(row.TagId, row.Tag)).ToArray(),
            data.ExternalLinks?.Select(row => new BookLinkDetail(row.ExternalLinkId, row.Url, row.Notes)).ToArray() ?? [],
            data.Publisher is { } publisher ? new PublisherDetail(publisher.PublisherId, publisher.Name) : null,
            data.Collection is { } collection ? new CollectionDetail(collection.CollectionId, collection.Name) : null,
            data.Series is { } series ? new SeriesDetail(series.SeriesId, series.Name) : null);
        return Ok(new BookDetailsViewModel(book, userBook, shelves,
            userBook?.ReadingTimestamp is { } timestamp ? DateOnly.FromDateTime(timestamp) : null,
            authorization is not null &&
                (await authorization.AuthorizeAsync(User, null, CataloguePolicies.Manage)).Succeeded));
    }

    public sealed record BookDetailsViewModel(CatalogueBookDetail Book, ReaderBookDetails? UserBook,
        ShelfDetails[] Shelves, DateOnly? ReadingDate, bool CanManage);

    public sealed record CatalogueBookDetail(int BookId, string Isbn, string Title, string? Subtitle, DateTime? PublishedOn, DateTime ModifiedOn,
        Dictionary<string, object>? AdditionalData, bool HasManualCover, BookAuthorDetail[] Authors, BookGenreDetail[] Genres, BookTagDetail[] Tags,
        BookLinkDetail[] ExternalLinks, PublisherDetail? Publisher, CollectionDetail? Collection, SeriesDetail? Series);

    public sealed record ReaderBookDetails(int BookId, BookReadingStatus ReadingStatus, DateTime? ReadingTimestamp,
        short? Rating, string? Comments, bool Favorite, DateTime? AddedToFavoritesAt, DateTime? ModifiedOn, ShelfDetails? Shelve);

    public sealed record ShelfDetails(int ShelveId, string ShelveName);
    public sealed record BookAuthorDetail(int AuthorId, string AuthorName, string? PhotoUrl);
    public sealed record BookGenreDetail(int BookGenreId, string Genre);
    public sealed record BookTagDetail(int TagId, string Tag);
    public sealed record BookLinkDetail(string ExternalLinkId, string Url, string Notes);
    public sealed record PublisherDetail(int PublisherId, string Name);
    public sealed record CollectionDetail(int CollectionId, string Name);
    public sealed record SeriesDetail(int SeriesId, string Name);

    [HttpGet]
    [Route("list")]
    public async Task<IActionResult> ListAsync(
        [FromServices] BibliothecaDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var books = await dbContext
            .Books
            .Include(i => i.Authors)
            .Include(i => i.Collection)
            .Include(i => i.Publisher)
            .ToArrayAsync(cancellationToken);
        return Ok(books);
    }

    [HttpGet]
    [Route("isbn")]
    public async Task<IActionResult> ListIsbnAsync(
        [FromServices] BibliothecaDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var books = await dbContext
            .Books
            .Select(s => s.Isbn)
            .ToArrayAsync(cancellationToken);
        return Ok(books);
    }

    [HttpGet]
    [AllowAnonymous]
    [Route("{id}/cover")]
    public async Task<IActionResult> CoverAsync(
        [FromServices] BibliothecaDbContext dbContext,
        int id,
        CancellationToken cancellationToken)
    {
        var book = await dbContext.Books.AsNoTracking().Where(book => book.BookId == id)
            .Select(book => new { book.BookCover }).FirstOrDefaultAsync(cancellationToken);
        if (book is null)
            return NotFound();

        var cover = book.BookCover;
        var placeholder = cover is null || cover.Cover is not { Length: > 0 } || string.IsNullOrWhiteSpace(cover.MimeType);
        var (bytes, mimeType) = placeholder ? (PlaceholderCover.Value, "image/png") : (cover!.Cover, cover.MimeType);
        var seconds = Math.Clamp(_configuration?.GetValue<int?>("CoverCache:MaxAgeSeconds") ?? 86400, 0, 31536000);
        Response.Headers.CacheControl = placeholder ? "public, no-cache" : $"public, max-age={seconds}";
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(mimeType));
        hash.AppendData(bytes);
        var etag = new Microsoft.Net.Http.Headers.EntityTagHeaderValue(
            '"' + Convert.ToHexString(hash.GetHashAndReset()) + '"');
        return File(bytes, mimeType, lastModified: null, entityTag: etag);
    }

    private static readonly Lazy<byte[]> PlaceholderCover = new(() =>
    {
        using var image = typeof(BooksController).Assembly.GetManifestResourceStream("Bibliotheca.PlaceholderCover")!;
        using var buffer = new MemoryStream();
        image.CopyTo(buffer);
        return buffer.ToArray();
    });

    private const int MaxCoverBytes = 5 * 1024 * 1024;

    [HttpPut("{id}/cover")]
    [Authorize(Policy = CataloguePolicies.Manage)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxCoverBytes + 65536)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxCoverBytes + 65536)]
    public async Task<IActionResult> UploadCoverAsync(
        [FromServices] BibliothecaDbContext dbContext,
        int id,
        [FromForm] IFormFile image,
        CancellationToken cancellationToken)
    {
        if (image.Length is <= 0 or > MaxCoverBytes)
            return BadRequest("Choose an image up to 5 MB.");

        var bytes = new byte[(int)image.Length];
        await using var stream = image.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        var mimeType = CoverMimeType(bytes);
        if (mimeType is null)
            return BadRequest("Choose a JPEG, PNG or WebP image.");

        var book = await dbContext.Books.AsTracking()
            .Include(row => row.BookCover)
            .Include(row => row.ExternalLinks)
            .FirstOrDefaultAsync(row => row.BookId == id, cancellationToken);
        if (book is null)
            return NotFound();

        book.BookCover ??= new BookCover();
        book.BookCover.Cover = bytes;
        book.BookCover.MimeType = mimeType;
        book.HasManualCover = true;
        dbContext.RemoveRange(book.ExternalLinks.Where(link => link.Notes == "Book cover"));
        book.ModifiedOn = DateTime.UtcNow;
        book.ModifiedBy = User.GetUsername();
        await dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    /// <summary>Allows future catalogue refreshes to replace the current cover.</summary>
    [HttpDelete("{id}/cover/manual")]
    [Authorize(Policy = CataloguePolicies.Manage)]
    public async Task<IActionResult> RestoreAutomaticCoverAsync(
        [FromServices] BibliothecaDbContext dbContext,
        int id,
        CancellationToken cancellationToken)
    {
        var book = await dbContext.Books.AsTracking().SingleOrDefaultAsync(row => row.BookId == id, cancellationToken);
        if (book is null)
            return NotFound();
        if (!book.HasManualCover)
            return NoContent();

        book.HasManualCover = false;
        book.ModifiedBy = User.GetUsername();
        await dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private static string? CoverMimeType(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xff, 0xd8, 0xff }))
            return "image/jpeg";
        if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }))
            return "image/png";
        if (bytes.Length >= 16 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBPVP8"u8))
            return "image/webp";
        return null;
    }

    [HttpPut]
    [Route("{id}/tag")]
    [Authorize(Policy = CataloguePolicies.Manage)]
    public async Task<IActionResult> AddTagAsync(
        [FromServices] BibliothecaDbContext dbContext,
        int id,
        AddTagBody body,
        CancellationToken cancellationToken)
    {
        var book = await dbContext
            .Books
            .Include(i => i.BookCover)
            .FirstOrDefaultAsync(f => f.BookId == id, cancellationToken);
        if(book is null)
        {
            return NotFound();
        }
        var tagData = await dbContext
            .Tags
            .FirstAsync(f => f.TagId.Equals(body.TagId), cancellationToken);

        book.Tags.Add(tagData);
        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok();
    }

    public record AddTagBody(int TagId);

    [HttpPost]
    [Route("{id}/status")]
    [Authorize]
    public async Task<IActionResult> UpdateStatusAsync(
        [FromServices] BibliothecaDbContext dbContext,
        int id,
        UpdateStatusBody body,
        CancellationToken cancellationToken)
    {
        var book = await dbContext
            .Books
            .AsTracking()
            .Include(i => i.Users).ThenInclude(i => i.User)
            .FirstOrDefaultAsync(f => f.BookId == id, cancellationToken);

        if(book is null)
        {
            return NotFound();
        }

        var username = User.GetUsername();
        var ub = book.Users.FirstOrDefault(w => w.User.Name.Equals(username));

        if(ub is null)
        {
            ub = new UserBook
            {
                Book = book,
                Shelve = await dbContext.Shelves.FirstAsync(f => f.User.Name == username, cancellationToken),
                User = await dbContext.Users.FirstAsync(f => f.Name == username, cancellationToken)
            };
            book.Users.Add(ub);
        }

        var now = DateTime.Now;
        var status = Enum.Parse<BookReadingStatus>(body.Status);
        if (status != ub.ReadingStatus)
            ub.ReadingStartedAtUtc = status == BookReadingStatus.Reading ? DateTime.UtcNow : null;
        ub.ReadingStatus = status;
        ub.ModifiedOn = now;
        ub.ReadingTimestamp = ub.ReadingStatus == BookReadingStatus.Read
            ? body.ReadingDate?.ToDateTime(TimeOnly.MinValue) ?? now
            : null;
        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok();
    }

    /// <summary>Marks catalogue books as read for the caller and reports missing IDs.</summary>
    [HttpPut("reading-status/read")]
    [Authorize]
    [RequestSizeLimit(256 * 1024)]
    [ProducesResponseType<BulkReadResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> MarkReadAsync(
        [FromServices] BibliothecaDbContext database, BulkReadRequest request, CancellationToken token)
    {
        if (request.BookIds is not { Length: > 0 } || request.BookIds.Any(id => id <= 0))
            return BadRequest("Select at least one valid book.");

        var owner = User.GetUsername();
        var ids = request.BookIds.Distinct().ToArray();
        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, token);
        var userId = await database.Users.Where(user => user.Name == owner)
            .Select(user => user.Id).SingleAsync(token);
        var found = await database.Books.Where(book => ids.Contains(book.BookId))
            .Select(book => book.BookId).ToArrayAsync(token);
        var personal = await database.UsersBooks.AsTracking()
            .Where(row => row.UserId == userId && found.Contains(row.BookId))
            .ToDictionaryAsync(row => row.BookId, token);
        var now = DateTime.Now;
        foreach (var id in found)
        {
            if (!personal.TryGetValue(id, out var row))
            {
                row = new UserBook { UserId = userId, BookId = id, ReadingStatus = BookReadingStatus.Unread };
                database.UsersBooks.Add(row);
            }
            if (row.ReadingStatus == BookReadingStatus.Read)
                continue;

            row.ReadingStatus = BookReadingStatus.Read;
            row.ReadingStartedAtUtc = null;
            row.ReadingTimestamp = now;
            row.ModifiedOn = now;
        }
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return Ok(new BulkReadResult(found.Length, ids.Except(found).ToArray()));
    }

    public sealed record BulkReadRequest(int[] BookIds);
    public sealed record BulkReadResult(int Succeeded, int[] MissingBookIds);

    /// <summary>A personal reading status and, for a completed book, an optional calendar date.</summary>
    public sealed record UpdateStatusBody
    {
        public string Status { get; init; }
        public DateOnly? ReadingDate { get; init; }
    }

    [HttpPut]
    [Route("{id}/rating")]
    [Authorize]
    public async Task<IActionResult> UpdateRatingAsync(
        [FromServices] BibliothecaDbContext dbContext,
        int id,
        UpdateRatingBody body,
        CancellationToken cancellationToken)
    {
        var book = await dbContext
            .Books
            .AsTracking()
            .Include(i => i.Users).ThenInclude(i => i.User)
            .FirstOrDefaultAsync(f => f.BookId == id, cancellationToken);

        if (book is null)
        {
            return NotFound();
        }

        var username = User.GetUsername();
        var ub = book.Users.FirstOrDefault(w => w.User.Name.Equals(username));

        if (ub is null)
        {
            ub = new UserBook
            {
                Book = book,
                Shelve = await dbContext.Shelves.FirstAsync(f => f.User.Name == username, cancellationToken),
                User = await dbContext.Users.FirstAsync(f => f.Name == username, cancellationToken),
                Rating = body.Rating,
            };
            book.Users.Add(ub);
        }

        ub.Rating = body.Rating;
        ub.ModifiedOn = DateTime.Now;

        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok();
    }

    public record UpdateRatingBody
    {
        public short? Rating { get; set; }
    }

    [HttpPut]
    [Route("{id}/comments")]
    [Authorize]
    public async Task<IActionResult> UpdateCommnetsAsync(
        [FromServices] BibliothecaDbContext dbContext,
        int id,
        UpdateCommentsBody body,
        CancellationToken cancellationToken)
    {
        var book = await dbContext
            .Books
            .AsTracking()
            .Include(i => i.Users).ThenInclude(i => i.User)
            .FirstOrDefaultAsync(f => f.BookId == id, cancellationToken);

        if (book is null)
        {
            return NotFound();
        }

        var username = User.GetUsername();
        var ub = book.Users.FirstOrDefault(w => w.User.Name.Equals(username));

        if (ub is null)
        {
            ub = new UserBook
            {
                Book = book,
                Shelve = await dbContext.Shelves.FirstAsync(f => f.User.Name == username, cancellationToken),
                User = await dbContext.Users.FirstAsync(f => f.Name == username, cancellationToken),
                Comments = body.Comments,
            };
            book.Users.Add(ub);
        }

        ub.Comments = body.Comments;
        ub.ModifiedOn = DateTime.Now;

        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok();
    }

    public record UpdateCommentsBody
    {
        public string? Comments { get; set; }
    }

    [HttpPut]
    [Route("{id}/series")]
    [Authorize(Policy = CataloguePolicies.Manage)]
    public async Task<IActionResult> UpdateSeriesAsync(
        [FromServices] BibliothecaDbContext dbContext,
        int id,
        UpdateSeriesBody body,
        CancellationToken cancellationToken)
    {
        var book = await dbContext
            .Books
            .AsTracking()
            .Include(i => i.Series)
            .FirstOrDefaultAsync(f => f.BookId == id, cancellationToken);

        if (book is null)
        {
            return NotFound();
        }

        if (!string.IsNullOrEmpty(body.Series))
        {
            var series = await dbContext
            .BookSeries
            .FirstOrDefaultAsync(f => f.Name == body.Series, cancellationToken);

            if (series is null)
            {
                return NotFound();
            }
            book.Series = series;
        }
        else
        {
            book.Series = null;
        }

        book.ModifiedOn = DateTime.Now;
        
        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok();
    }

    public record UpdateSeriesBody
    {
        public string Series { get; set; }
    }

    [HttpPost]
    [Route("fetch")]
    [Authorize(Policy = CataloguePolicies.Import)]
    public Task<IActionResult> FetchAsync(
        [FromServices] BookImportQueue bookImportQueue,
        string isbn,
        CancellationToken cancellationToken,
        BookReadingStatus? initialReadingStatus = null)
        => bookImportQueue.SubmitAsync(User.GetUsername(), [isbn], cancellationToken,
            initialReadingStatus: initialReadingStatus);

    [HttpDelete]
    [Route("{id}")]
    [Authorize(Policy = CataloguePolicies.Manage)]
    public async Task<IActionResult> DeleteBookAsync(
        [FromServices] BibliothecaDbContext dbContext,
        int id,
        CancellationToken cancellationToken)
    {
        var deleted = await dbContext.Books
            .Where(book => book.BookId == id)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted == 0)
        {
            return NotFound();
        }

        _logger.LogInformation("Deleted book {BookId} from the catalogue", id);
        return NoContent();
    }
}
