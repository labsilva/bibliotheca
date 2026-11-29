using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Fetchers;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Bibliotheca.Backend.Services;

public class StoreFetchedBookService : IServiceExecutor<StoreFetchedBookArgs, StoreFetchedBookResult>
{
    private readonly BibliothecaDbContext _dbContext;
    private readonly ILogger<StoreFetchedBookService> _logger;
    private readonly IAuthorProfileLookup _authorProfiles;

    public StoreFetchedBookService(
        BibliothecaDbContext dbContext,
        ILogger<StoreFetchedBookService> logger,
        IAuthorProfileLookup authorProfiles)
    {
        _dbContext = dbContext;
        _logger = logger;
        _authorProfiles = authorProfiles;
    }

    public async Task<StoreFetchedBookResult> ExecuteAsync(
        StoreFetchedBookArgs args, 
        CancellationToken cancellationToken = default)
    {
        await PrepareProfilesAsync(args, cancellationToken);
        var book = await ApplyAsync(args, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return new StoreFetchedBookResult { Result = true, BookId = book.BookId };
    }

    internal async Task PrepareProfilesAsync(StoreFetchedBookArgs args, CancellationToken token)
    {
        var names = AuthorNames(args.Book);
        var complete = await _dbContext.Authors.Where(author => names.Contains(author.AuthorName))
            .GroupBy(author => author.AuthorName)
            .Where(group => group.All(author =>
                author.PhotoUrl != null && author.PhotoUrl != "" && author.Biography != null && author.Biography != "" &&
                author.BiographySourceUrl != null && author.BiographySourceUrl != ""))
            .Select(group => group.Key).ToArrayAsync(token);
        args.PreparedProfiles = await LookupProfilesAsync(args.Book, names.Except(complete, StringComparer.Ordinal).ToArray(), token);
    }

    internal async Task<Book> ApplyAsync(StoreFetchedBookArgs args, CancellationToken cancellationToken)
    {
        var canonical = EditionIsbn.Normalize(args.Book.Isbn);
        var isbn = canonical ?? args.Book.Isbn.Replace("-", string.Empty);
        args.Book = args.Book with { Isbn = isbn };
        var variants = canonical is null ? new[] { isbn } : EditionIsbn.CatalogueVariants(canonical).ToArray();
        var book = await _dbContext.Books.AsSplitQuery().AsTracking()
            .Include(i => i.BookCover).Include(i => i.Authors).Include(i => i.Collection)
            .Include(i => i.ExternalLinks).Include(i => i.Publisher).Include(i => i.Genres)
            .Where(i => canonical == null ? i.Isbn == isbn : variants.Contains(i.Isbn.Replace("-", "").Replace(" ", "").ToUpper()))
            .OrderByDescending(i => i.Isbn == isbn).ThenBy(i => i.BookId)
            .FirstOrDefaultAsync(cancellationToken);
        if (book is null)
            return await ProcessNewBook(args, cancellationToken);

        await RefreshExistingAsync(book, args, cancellationToken);
        return book;
    }

    public async Task<bool> RefreshExistingAsync(Book book, StoreFetchedBookArgs args, CancellationToken cancellationToken)
    {
        var fetched = args.Book;
        var previous = (book.Title, book.Subtitle, book.PublishedOn, book.Publisher, book.Collection, book.Genres?.Count ?? 0);
        book.LastMetadataRefreshOn = DateTime.Now;
        if (!string.IsNullOrWhiteSpace(fetched.Title))
            book.Title = fetched.Title;
        if (!string.IsNullOrWhiteSpace(fetched.Subtitle))
            book.Subtitle = fetched.Subtitle;
        if (fetched.PublishedOn.HasValue)
            book.PublishedOn = fetched.PublishedOn;
        if (!string.IsNullOrWhiteSpace(fetched.PublishedBy) && fetched.PublishedBy != book.Publisher?.Name)
            await ProcessPublisherAsync(book, args, cancellationToken);

        var coverChanged = RefreshCover(book, args.Cover);
        var metadataChanged = MergeMetadata(book, fetched);
        var authorsChanged = await ProcessAuthorsAsync(book, args, cancellationToken, useExistingAuthors: true);
        await ProcessMetadataAsync(book, args, cancellationToken);
        var changed = coverChanged || metadataChanged || authorsChanged ||
            previous != (book.Title, book.Subtitle, book.PublishedOn, book.Publisher, book.Collection, book.Genres?.Count ?? 0);
        if (changed)
            book.ModifiedOn = book.LastMetadataRefreshOn;
        return changed;
    }

    private static bool RefreshCover(Book book, FetchedCover? cover)
    {
        if (cover is not { Image.Length: > 0 } || string.IsNullOrWhiteSpace(cover.MimeType))
            return false;

        var changed = book.BookCover?.MimeType != cover.MimeType ||
            !cover.Image.AsSpan().SequenceEqual(book.BookCover?.Cover);
        if (changed)
        {
            book.BookCover ??= new BookCover();
            book.BookCover.Cover = cover.Image;
            book.BookCover.MimeType = cover.MimeType;
        }

        if (string.IsNullOrWhiteSpace(cover.Url))
            return changed;

        var link = book.ExternalLinks.FirstOrDefault(link => link.Notes == "Book cover");
        if (link?.Url == cover.Url)
            return changed;

        if (link is null)
            book.ExternalLinks.Add(new BookExternalLinks { Url = cover.Url, Notes = "Book cover" });
        else
            link.Url = cover.Url;
        return true;
    }

    private static bool MergeMetadata(Book book, FetchedBook fetched)
    {
        Dictionary<string, object>? metadata = null;
        foreach (var (key, value) in fetched.Metadata)
        {
            if (value is null ||
                value is string text && string.IsNullOrWhiteSpace(text) ||
                value is string[] values && !values.Any(text => !string.IsNullOrWhiteSpace(text)) ||
                value is System.Collections.ICollection { Count: 0 })
                continue;

            if (book.AdditionalData?.TryGetValue(key, out var current) == true &&
                JsonSerializer.Serialize(current) == JsonSerializer.Serialize(value))
                continue;

            metadata ??= new Dictionary<string, object>(book.AdditionalData ?? []);
            metadata[key] = value;
        }
        if (metadata is not null)
            book.AdditionalData = metadata;
        return metadata is not null;
    }

    internal async Task<Book> ProcessNewBook(StoreFetchedBookArgs args, CancellationToken cancellationToken)
    {
        var book = new Book
        {
            Title = args.Book.Title,
            Subtitle = args.Book.Subtitle,
            Isbn = args.Book.Isbn,
            Authors = new List<Author>(),
            CreatedAt = DateTime.Now,
            CreatedBy = "System",
            ModifiedBy = "System",
            ModifiedOn = DateTime.Now,
            LastMetadataRefreshOn = DateTime.Now,
            ExternalLinks = new List<BookExternalLinks>(),
            Genres = new List<BookGenre>(),
            PublishedOn = args.Book.PublishedOn,
        };

        RefreshCover(book, args.Cover);

        book.ExternalLinks.Add(new BookExternalLinks { Url = args.Book.Url, Notes = "Metadata fetched from" });
        book.AdditionalData = args.Book.Metadata;

        await ProcessAuthorsAsync(book, args, cancellationToken);
        if (!string.IsNullOrWhiteSpace(args.Book.PublishedBy))
            await ProcessPublisherAsync(book, args, cancellationToken);
        await ProcessMetadataAsync(book, args, cancellationToken);
        await _dbContext.Books.AddAsync(book, cancellationToken);
        return book;
    }

    private async Task ProcessMetadataAsync(
        Book book,
        StoreFetchedBookArgs args,
        CancellationToken cancellationToken)
    {
        if (args.Book.Metadata.TryGetValue(FetchedBook.FetchedBookMetadataGenres, out var genres) &&
            genres is string[] genreNames)
        {
            book.Genres ??= new List<BookGenre>();
            foreach (var name in genreNames.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct())
            {
                if (book.Genres.Any(genre => genre.Genre == name))
                    continue;
                var genre = _dbContext.Genres.Local.FirstOrDefault(genre => genre.Genre == name)
                    ?? await _dbContext.Genres.FirstOrDefaultAsync(genre => genre.Genre == name, cancellationToken);
                if (genre is null)
                    _dbContext.Genres.Add(genre = new BookGenre { Genre = name });
                book.Genres.Add(genre);
            }
        }

        if (args.Book.Metadata.TryGetValue(FetchedBook.FetchedBookMetadataCollection, out var collection) &&
            collection?.ToString() is { } collectionName && !string.IsNullOrWhiteSpace(collectionName) &&
            book.Collection?.Name != collectionName)
        {
            _logger.LogDebug("Collection metadata present, processing");
            var findCollectionQuery = _dbContext.Collections.Where(w => w.Name.Equals(collectionName));
            var collectionData = await findCollectionQuery.FirstOrDefaultAsync(cancellationToken);
            if (collectionData is not null)
            {
                _logger.LogDebug("Found collection in database");
                book.Collection = collectionData;
            }
            else
            {
                _logger.LogDebug("Collection not found in database, creating");
                collectionData = new Collection
                {
                    Name = collectionName
                };
                book.Collection = collectionData;
                await _dbContext.Collections.AddAsync(collectionData, cancellationToken);
            }
        }
    }

    private async Task<bool> ProcessAuthorsAsync(
        Book book,
        StoreFetchedBookArgs args,
        CancellationToken cancellationToken,
        bool useExistingAuthors = false)
    {
        book.Authors ??= new List<Author>();
        var changed = false;
        var incompleteProfiles = new List<Author>();
        var names = AuthorNames(args.Book);
        string[][] evidence = args.Book.HasStructuredAuthors && names.Length > 0 ? [names] : [];
        if (useExistingAuthors && names.Length == 0)
            names = book.Authors.Select(author => author.AuthorName).Distinct().ToArray();

        foreach (var name in names)
        {
            var author = await AuthorCreditRepair.FindOrCreateAuthorAsync(_dbContext, book, name, cancellationToken);
            if (!book.Authors.Contains(author))
            {
                book.Authors.Add(author);
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(author.PhotoUrl) || string.IsNullOrWhiteSpace(author.Biography)
                || string.IsNullOrWhiteSpace(author.BiographySourceUrl))
                incompleteProfiles.Add(author);
        }

        if (book.BookId != 0)
        {
            var repaired = await AuthorCreditRepair.RepairBookAsync(_dbContext, book, evidence,
                WookCatalogue.IsWookAddress(args.Book.Url), null, cancellationToken);
            changed |= repaired > 0;
            incompleteProfiles.RemoveAll(author => !book.Authors.Contains(author));
        }

        if (incompleteProfiles.Count == 0)
            return changed;

        var profiles = args.PreparedProfiles ??
            await LookupProfilesAsync(args.Book, incompleteProfiles.Select(author => author.AuthorName).ToArray(), cancellationToken);
        foreach (var author in incompleteProfiles)
            if (profiles.TryGetValue(author.AuthorName, out var profile))
                changed |= profile.ApplyTo(author);
        return changed;
    }

    private static string[] AuthorNames(FetchedBook book) =>
        (book.Authors ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .Distinct(StringComparer.Ordinal).ToArray();

    private async Task<IReadOnlyDictionary<string, AuthorProfile>> LookupProfilesAsync(
        FetchedBook book, string[] names, CancellationToken token)
    {
        if (names.Length == 0) return new Dictionary<string, AuthorProfile>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            return await _authorProfiles.FindProfilesAsync(book, names, deadline.Token).WaitAsync(deadline.Token);
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "Could not look up profiles for imported book authors.");
            return new Dictionary<string, AuthorProfile>();
        }
    }

    private async Task ProcessPublisherAsync(
        Book book,
        StoreFetchedBookArgs args, 
        CancellationToken cancellationToken)
    {
        var findPublisherQuery = _dbContext.Publishers.Where(w => w.Name.Equals(args.Book.PublishedBy));
        var publisherData = await findPublisherQuery.FirstOrDefaultAsync(cancellationToken);
        if (publisherData is not null)
        {
            _logger.LogDebug("Publisher found in database");
            book.Publisher = publisherData;
        }
        else
        {
            _logger.LogDebug("Publisher not found, creating");
            var newPublisher = new Publisher
            {
                Name = args.Book.PublishedBy,
            };
            book.Publisher = newPublisher;
            await _dbContext.Publishers.AddAsync(newPublisher, cancellationToken);
        }
    }
}

public record StoreFetchedBookArgs
{
    public FetchedBook Book { get; set; }
    public FetchedCover? Cover { get; set; }
    internal IReadOnlyDictionary<string, AuthorProfile>? PreparedProfiles { get; set; }
}

public record StoreFetchedBookResult
{
    public bool Result { get; init; }
    public int? BookId { get; init; }
}
