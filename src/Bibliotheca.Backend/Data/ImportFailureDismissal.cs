namespace Bibliotheca.Backend.Data;

public sealed class ImportFailureDismissal
{
    public required string Owner { get; init; }
    public required string Isbn { get; init; }
    public Guid ImportId { get; init; }
    public int Position { get; init; }
}
