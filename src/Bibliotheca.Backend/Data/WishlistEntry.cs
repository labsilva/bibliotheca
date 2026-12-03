using Microsoft.EntityFrameworkCore;

namespace Bibliotheca.Backend.Data;

[Index(nameof(UserId), nameof(EditionKey), IsUnique = true)]
public sealed class WishlistEntry
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public string EditionKey { get; set; } = null!;
    public int? BookId { get; set; }
    public Book? Book { get; set; }
    public string Title { get; set; } = null!;
    public string? Author { get; set; }
    public string? Isbn { get; set; }
    public string? CoverUrl { get; set; }
    public string? SourceUrl { get; set; }
    public string? ProviderId { get; set; }
    public string? ExternalId { get; set; }
}
