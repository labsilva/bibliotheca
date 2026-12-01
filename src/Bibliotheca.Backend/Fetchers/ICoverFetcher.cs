namespace Bibliotheca.Backend.Fetchers;

public interface ICoverFetcher
{
    Task<FetchedCover> FetchCoverAsync(
        string isbn,
        CancellationToken cancellationToken);
}

public record FetchedCover
{
    public bool Success { get; set; }
    internal string? FailureReason { get; init; }
    internal IReadOnlyList<string> FailedAttempts { get; init; } = [];
    public string Url { get; set; }
    public byte[] Image { get; set; }
    public string MimeType { get; set; }
}