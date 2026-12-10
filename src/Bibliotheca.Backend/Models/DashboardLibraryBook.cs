using Bibliotheca.Backend.Data;

namespace Bibliotheca.Backend.Models;

public sealed record DashboardLibraryBook(int Id, string Title, int? PublicationYear, int? Pages,
    BookReadingStatus Status, DateTime? FinishedOn, bool Favorite, short? Rating,
    int? ShelfId, string? Shelf, DashboardLibraryTag[] Authors, DashboardLibraryTag[] Genres,
    DashboardLibraryTag? Series);

public sealed record DashboardLibraryTag(int Id, string Name);
