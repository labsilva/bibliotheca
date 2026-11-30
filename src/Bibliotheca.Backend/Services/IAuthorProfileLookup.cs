using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Fetchers;

namespace Bibliotheca.Backend.Services;

public interface IAuthorProfileLookup
{
    IReadOnlyCollection<string> EditionProviderIds => Array.Empty<string>();
    string? GetEditionUrl(string providerId, string externalId) => null;

    Task<IReadOnlyDictionary<string, AuthorProfile>> FindProfilesAsync(
        FetchedBook book, IReadOnlyList<string> authors, CancellationToken cancellationToken);

    Task<AuthorProfile?> FindProfileByReferenceAsync(string? providerId, string sourceAuthorKey, string authorName,
        CancellationToken cancellationToken) => FindProfileByKeyAsync(sourceAuthorKey, authorName, cancellationToken);

    Task<AuthorProfile?> FindProfileByKeyAsync(string sourceAuthorKey, string authorName, CancellationToken cancellationToken) =>
        Task.FromResult<AuthorProfile?>(null);
}

public sealed record AuthorProfile(string? SourceAuthorKey, string? PhotoUrl, string? Biography, string? BiographySourceUrl)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SourceAuthorProviderId { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal Bibliotheca.Backend.Extractors.AuthorRefreshSettings? RefreshSettings { get; init; }

    public bool ApplyTo(Author author, bool refreshBiography = false)
    {
        if (author.SourceAuthorKey is not null && (author.SourceAuthorKey != SourceAuthorKey ||
            author.SourceAuthorProviderId is not null && author.SourceAuthorProviderId != SourceAuthorProviderId))
            return false;

        var changed = false;
        if (string.IsNullOrWhiteSpace(author.PhotoUrl) && !string.IsNullOrWhiteSpace(PhotoUrl))
        {
            author.PhotoUrl = PhotoUrl;
            changed = true;
        }

        var keepArticle = RefreshSettings is { PreserveBiographyOrigin: { } preferred, FallbackBiographyOrigin: { } fallback }
            && MatchesOrigin(author.BiographySourceUrl, preferred) && !string.IsNullOrWhiteSpace(author.Biography)
            && MatchesOrigin(BiographySourceUrl, fallback);
        if (!keepArticle && (refreshBiography || string.IsNullOrWhiteSpace(author.Biography) || string.IsNullOrWhiteSpace(author.BiographySourceUrl))
            && !string.IsNullOrWhiteSpace(Biography) && !string.IsNullOrWhiteSpace(BiographySourceUrl)
            && (author.Biography != Biography || author.BiographySourceUrl != BiographySourceUrl))
        {
            author.Biography = Biography;
            author.BiographySourceUrl = BiographySourceUrl;
            changed = true;
        }

        if (changed)
            author.SourceAuthorKey ??= SourceAuthorKey;
        if (author.SourceAuthorKey is not null && author.SourceAuthorProviderId is null &&
            SourceAuthorProviderId is not null)
        {
            author.SourceAuthorProviderId = SourceAuthorProviderId;
            changed = true;
        }
        return changed;
    }

    internal static bool MatchesOrigin(string? address, string origin) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 &&
        uri.GetLeftPart(UriPartial.Authority) == origin;
}
