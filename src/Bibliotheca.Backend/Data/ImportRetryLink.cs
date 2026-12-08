namespace Bibliotheca.Backend.Data;

public sealed class ImportRetryLink
{
    public Guid SourceImportId { get; init; }
    public int SourcePosition { get; init; }
    public Guid RetryImportId { get; init; }
    public int RetryPosition { get; init; }
}
