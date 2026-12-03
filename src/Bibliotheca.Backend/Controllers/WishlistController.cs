using System.ComponentModel.DataAnnotations;
using System.Data;
using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bibliotheca.Backend.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/wishlist")]
public sealed class WishlistController(
    BibliothecaDbContext database, IExternalEditionSearch search, StoreExternalEdition editions) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<WishlistItem[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<WishlistItem[]>> ListAsync(CancellationToken cancellationToken)
    {
        if (await OwnerIdAsync(cancellationToken) is not { } owner)
            return Forbid();

        return await ReadEntriesAsync(database.WishlistEntries.Where(entry => entry.UserId == owner), cancellationToken);
    }

    [HttpGet("visibility")]
    public async Task<ActionResult<WishlistVisibility>> GetVisibilityAsync(CancellationToken token)
    {
        if (await OwnerIdAsync(token) is not { } owner) return Forbid();
        return new WishlistVisibility(await database.Users.Where(user => user.Id == owner)
            .Select(user => user.WishlistPublic).SingleAsync(token));
    }

    [HttpPut("visibility")]
    public async Task<IActionResult> SetVisibilityAsync(WishlistVisibilityUpdate request, CancellationToken token)
    {
        if (await OwnerIdAsync(token) is not { } owner) return Forbid();
        await database.Users.Where(user => user.Id == owner)
            .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.WishlistPublic, request.IsPublic!.Value), token);
        return NoContent();
    }

    [HttpGet("shared")]
    public async Task<ActionResult<SharedWishlistOwner[]>> SharedOwnersAsync(CancellationToken token)
    {
        if (await OwnerIdAsync(token) is not { } owner) return Forbid();
        return await database.Users.AsNoTracking().Where(user => user.WishlistPublic && user.Id != owner)
            .OrderBy(user => user.FullName).ThenBy(user => user.Id)
            .Select(user => new SharedWishlistOwner(user.Id, user.FullName == "" ? user.Name : user.FullName))
            .ToArrayAsync(token);
    }

    [HttpGet("shared/{id:int}")]
    public async Task<ActionResult<WishlistItem[]>> SharedListAsync(int id, CancellationToken token)
    {
        if (await OwnerIdAsync(token) is null) return Forbid();
        var visible = database.Users.Where(user => user.Id == id && user.WishlistPublic);
        if (!await visible.AnyAsync(token)) return NotFound();

        // Apply visibility in the entries query too, in case the owner changes it meanwhile.
        return await ReadEntriesAsync(database.WishlistEntries.Where(entry =>
            visible.Any(user => user.Id == entry.UserId)), token);
    }

    private async Task<WishlistItem[]> ReadEntriesAsync(IQueryable<WishlistEntry> query, CancellationToken token)
    {
        var entries = await query.AsNoTracking().OrderByDescending(entry => entry.Id)
            .Select(entry => new
            {
                Entry = entry,
                BookId = entry.BookId ?? database.BookEditionReferences
                    .Where(reference => reference.ProviderId == entry.ProviderId && reference.ExternalId == entry.ExternalId)
                    .Select(reference => (int?)reference.BookId).FirstOrDefault()
            }).ToArrayAsync(token);
        return entries.Select(item => WishlistItem.From(item.Entry, item.BookId)).ToArray();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [ProducesResponseType<WishlistItem>(StatusCodes.Status200OK)]
    public async Task<ActionResult<WishlistItem>> AddAsync(WishlistRequest request, CancellationToken cancellationToken)
    {
        if (await OwnerIdAsync(cancellationToken) is not { } owner)
            return Forbid();

        WishlistEntry entry;
        if (request.BookId is { } bookId && request.ProviderId is null && request.ExternalId is null)
        {
            var book = await database.Books.AsNoTracking().Include(book => book.Authors)
                .SingleOrDefaultAsync(book => book.BookId == bookId, cancellationToken);
            if (book is null)
                return NotFound();

            var isbn = EditionIsbn.Normalize(book.Isbn);
            entry = new WishlistEntry
            {
                BookId = book.BookId, Title = book.Title, Isbn = isbn,
                Author = string.Join(", ", book.Authors?.Select(author => author.AuthorName) ?? []),
                EditionKey = isbn is null ? $"book:{book.BookId}" : $"isbn:{isbn}"
            };
        }
        else if (request.BookId is null && request.ProviderId is { Length: > 0 } provider &&
                 request.ExternalId is { Length: > 0 } externalId)
        {
            var saved = await database.WishlistEntries.AsNoTracking().FirstOrDefaultAsync(item =>
                item.UserId == owner && item.ProviderId == provider && item.ExternalId == externalId, cancellationToken);
            if (saved is not null)
                return WishlistItem.From(saved);

            ExternalEdition? edition;
            try
            {
                edition = await search.ResolveAsync(provider, externalId, cancellationToken);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return Problem(statusCode: StatusCodes.Status502BadGateway, detail: "The provider could not resolve this edition.");
            }

            if (edition is null)
                return NotFound();

            var book = await editions.FindBookAsync(provider, externalId, edition.Isbn, cancellationToken);
            var isbn = EditionIsbn.Normalize(book?.Isbn) ?? EditionIsbn.Normalize(edition.Isbn);
            entry = new WishlistEntry
            {
                BookId = book?.BookId, Title = edition.Title, Isbn = isbn,
                Author = edition.Author ?? string.Join(", ", edition.Details?.Authors ?? []),
                CoverUrl = WebUrl(edition.CoverUrl), SourceUrl = WebUrl(edition.SourceUrl),
                ProviderId = provider, ExternalId = externalId,
                EditionKey = isbn is not null ? $"isbn:{isbn}" :
                    book is not null ? $"book:{book.BookId}" : $"edition:{provider.Length}:{provider}{externalId}"
            };
        }
        else
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: "Specify a catalogue book or a provider and external edition ID.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var wishlist = database.WishlistEntries.AsTracking().Where(item => item.UserId == owner);
        var existing = await wishlist.SingleOrDefaultAsync(item => item.EditionKey == entry.EditionKey, cancellationToken);
        if (existing is null && entry.BookId is { } catalogueId)
        {
            existing = await wishlist.Where(item => item.BookId == catalogueId || database.BookEditionReferences.Any(reference =>
                    reference.BookId == catalogueId && reference.ProviderId == item.ProviderId &&
                    reference.ExternalId == item.ExternalId))
                .OrderBy(item => item.Id).FirstOrDefaultAsync(cancellationToken);
        }
        if (existing is not null)
        {
            // Enrich an existing wishlist entry without losing the originally selected edition.
            if (existing.BookId is null)
                existing.BookId = entry.BookId;
            if (existing.ProviderId is null && entry.ProviderId is not null)
            {
                existing.ProviderId = entry.ProviderId;
                existing.ExternalId = entry.ExternalId;
                existing.SourceUrl = entry.SourceUrl;
            }
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return WishlistItem.From(existing);
        }

        entry.UserId = owner;
        database.WishlistEntries.Add(entry);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return WishlistItem.From(entry);
    }

    [HttpDelete("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveAsync(int id, CancellationToken cancellationToken)
    {
        if (await OwnerIdAsync(cancellationToken) is not { } owner)
            return Forbid();

        await database.WishlistEntries.Where(entry => entry.UserId == owner && entry.Id == id)
            .ExecuteDeleteAsync(cancellationToken);
        return NoContent();
    }

    private Task<int?> OwnerIdAsync(CancellationToken cancellationToken)
    {
        var username = User.GetUsername();
        return database.Users.Where(user => user.Name == username).Select(user => (int?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    private static string? WebUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "https" or "http" ? url.AbsoluteUri : null;
}

public sealed record WishlistRequest(
    [Range(1, int.MaxValue)] int? BookId,
    [StringLength(64)] string? ProviderId,
    [StringLength(200)] string? ExternalId);

public sealed record WishlistItem(int Id, int? BookId, string Title, string? Author, string? Isbn,
    string? CoverUrl, string? SourceUrl, string? ProviderId, string? ExternalId)
{
    internal static WishlistItem From(WishlistEntry entry, int? catalogueId = null)
    {
        var bookId = catalogueId ?? entry.BookId;
        return new(entry.Id, bookId, entry.Title, entry.Author, entry.Isbn,
            bookId is { } id ? $"/api/books/{id}/cover" : entry.CoverUrl,
            entry.SourceUrl, entry.ProviderId, entry.ExternalId);
    }
}

public sealed record WishlistVisibility(bool IsPublic);
public sealed record WishlistVisibilityUpdate([Required] bool? IsPublic);
public sealed record SharedWishlistOwner(int Id, string Name);
