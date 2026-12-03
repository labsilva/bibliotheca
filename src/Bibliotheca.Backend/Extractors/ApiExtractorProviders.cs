using Bibliotheca.Backend.Options;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Services;

namespace Bibliotheca.Backend.Extractors;

internal sealed class ApiEditionExtractor(ExtractorDefinition definition, ApiExtractorRuntime runtime)
    : IExternalEditionProvider, IExternalEditionResolver
{
    public string Id => definition.Manifest.Api!.ProviderId;
    public string Name => definition.Manifest.Api!.Name;
    public bool RequiresCredential => definition.Manifest.Api!.RequiresCredential;
    public bool EnabledByManifest => true;
    public bool SupportsSearch => definition.Manifest.Operations.Contains("editionSearch");
    public int DefaultPriority => definition.Priority;
    public int DefaultTimeoutSeconds => definition.Manifest.EditionSearchTimeoutSeconds;
    public int DefaultResultLimit => definition.Manifest.EditionSearchResultLimit;
    public string? CredentialSecretName => definition.Credential?.SecretName;
    public bool HasCredentialBinding => !RequiresCredential || definition.Credential is not null;

    public async Task<IReadOnlyList<ExternalEdition>> SearchAsync(string title, string? author, int limit,
        string? credential, CancellationToken cancellationToken) =>
        limit <= 0 || !definition.Manifest.Operations.Contains("editionSearch") ? [] :
            await RunAsync("editionSearch", new(Math.Min(limit, 100), title.Trim(), author?.Trim()), credential, cancellationToken);

    public async Task<ExternalEdition?> GetEditionAsync(string externalId, string? credential, CancellationToken cancellationToken)
    {
        if (externalId is not { Length: > 0 and <= 256 } || !definition.Manifest.Operations.Contains("editionResolve")) return null;
        return (await RunAsync("editionResolve", new(1, ExternalId: externalId), credential, cancellationToken)).SingleOrDefault();
    }

    private Task<ExternalEdition[]> RunAsync(string operation, EditionExtractorInput input, string? credential,
        CancellationToken token)
    {
        if (RequiresCredential && (definition.Credential is null || string.IsNullOrWhiteSpace(credential)))
            throw new InvalidOperationException("API extractor requires an approved credential binding and secret.");
        return runtime.RunAsync(definition, operation, input, credential, Parse, token);

        ExternalEdition[] Parse(string json)
        {
            var entries = JsonSerializer.Deserialize<ExternalEdition[]>(json, AuthorBiographyResult.JsonOptions);
            if (entries is null || entries.Length > input.Limit ||
                entries.Any(entry => entry is null || entry.ExternalId is not { Length: > 0 and <= 256 } ||
                    entry.Title is not { Length: > 0 and <= 512 } || string.IsNullOrWhiteSpace(entry.Title) ||
                    input.ExternalId is not null && entry.ExternalId != input.ExternalId ||
                    entry.Isbn is not null && EditionIsbn.Normalize(entry.Isbn) is null))
                throw new InvalidDataException("API extractor returned an invalid edition.");
            return entries.Select(entry => entry with
            {
                Isbn = EditionIsbn.Normalize(entry.Isbn), SourceUrl = SafeLink(entry.SourceUrl), CoverUrl = SafeLink(entry.CoverUrl)
            }).ToArray();
        }
    }

    internal static string? SafeLink(string? url) =>
        url is { Length: <= 2048 } && Uri.TryCreate(url, UriKind.Absolute, out var link) &&
        link.Scheme is "https" or "http" && link.HostNameType == UriHostNameType.Dns &&
        link.IsDefaultPort && link.UserInfo.Length == 0 ? url : null;
}

internal sealed class ApiAuthorProfileExtractor(IEnumerable<ExtractorDefinition> definitions, ApiExtractorRuntime runtime,
    IConfiguration configuration) : IAuthorPhotoLookup
{
    private sealed record ProfileResult(string Name, AuthorProfile Profile);
    private readonly ExtractorDefinition[] packages = definitions.Where(item => item.Manifest.Api is not null &&
            item.Manifest.Operations.Contains("authorProfile"))
        .OrderBy(item => item.Priority).ThenBy(item => item.Manifest.Id, StringComparer.Ordinal).ToArray();

    public IReadOnlyCollection<string> EditionProviderIds => packages
        .Where(item => item.Manifest.AuthorRefresh?.EditionUrlTemplate is not null)
        .Select(item => item.Manifest.Api!.ProviderId).ToArray();

    public string? GetEditionUrl(string providerId, string externalId) =>
        packages.FirstOrDefault(item => item.Manifest.Api!.ProviderId == providerId)?.Manifest.AuthorRefresh?.EditionUrlTemplate
            is { } template ? ApiEditionExtractor.SafeLink(template.Replace("{id}", Uri.EscapeDataString(externalId), StringComparison.Ordinal)) : null;

    public async Task<IReadOnlyDictionary<string, string>> FindPhotosAsync(FetchedBook book, IReadOnlyList<string> authors,
        CancellationToken cancellationToken) =>
        (await ReadAsync(book, authors, false, cancellationToken)).Where(pair => pair.Value.PhotoUrl is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value.PhotoUrl!, StringComparer.Ordinal);

    public Task<IReadOnlyDictionary<string, AuthorProfile>> FindProfilesAsync(FetchedBook book, IReadOnlyList<string> authors,
        CancellationToken cancellationToken) => ReadAsync(book, authors, true, cancellationToken);

    private async Task<IReadOnlyDictionary<string, AuthorProfile>> ReadAsync(FetchedBook book, IReadOnlyList<string> authors,
        bool includeBiography, CancellationToken token)
    {
        var results = new Dictionary<string, AuthorProfile>(StringComparer.Ordinal);
        if (authors.Count == 0) return results;
        foreach (var definition in packages)
        {
            var credential = Credential(definition);
            if (!CanRun(definition, credential)) continue;
            var profiles = await runtime.RunAsync(definition, "authorProfile",
                new { book.Isbn, book.Title, book.Subtitle, book.Url, authors, includeBiography },
                credential, Parse, token);
            foreach (var item in profiles) results.TryAdd(item.Name, item.Profile);
            if (results.Count == authors.Count) break;

            ProfileResult[] Parse(string json)
            {
                var entries = JsonSerializer.Deserialize<ProfileResult[]>(json, AuthorBiographyResult.JsonOptions);
                if (entries is null || entries.Length > authors.Count ||
                    entries.Any(item => item is null || item.Profile is null || !authors.Contains(item.Name, StringComparer.Ordinal)) ||
                    entries.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != entries.Length)
                    throw new InvalidDataException("API extractor returned invalid author profiles.");
                return entries.Select(item => item with { Profile = Validate(item.Profile, definition) }).ToArray();
            }
        }
        return results;
    }

    public Task<AuthorProfile?> FindProfileByKeyAsync(string sourceAuthorKey, string authorName, CancellationToken token) =>
        FindProfileByReferenceAsync(null, sourceAuthorKey, authorName, token);

    public async Task<AuthorProfile?> FindProfileByReferenceAsync(string? providerId, string sourceAuthorKey, string authorName,
        CancellationToken token)
    {
        // Unqualified keys only dispatch when exactly one package accepts the legacy format.
        var candidates = packages.Where(definition => (providerId is null ||
                definition.Manifest.Api!.ProviderId == providerId) && MatchesKey(definition, sourceAuthorKey)).Take(2).ToArray();
        if (candidates.Length != 1) return null;
        var definition = candidates[0];
        var credential = Credential(definition);
        if (!CanRun(definition, credential)) return null;
        return await runtime.RunAsync(definition, "authorProfile", new { sourceAuthorKey, name = authorName },
            credential, Parse, token);

        AuthorProfile? Parse(string json)
        {
            var profile = JsonSerializer.Deserialize<AuthorProfile>(json, AuthorBiographyResult.JsonOptions);
            if (profile is null) return null;
            if (profile.SourceAuthorKey != sourceAuthorKey)
                throw new InvalidDataException("API extractor returned a different author key.");
            return Validate(profile, definition);
        }
    }

    private static bool CanRun(ExtractorDefinition definition, string? credential) =>
        definition.Manifest.Api?.RequiresCredential != true ||
        definition.Credential is not null && !string.IsNullOrWhiteSpace(credential);

    private string? Credential(ExtractorDefinition definition)
    {
        var key = EditionProviderPolicy.CredentialKey(configuration, definition.Manifest.Api!.ProviderId);
        return EditionProviderPolicy.ReadCredential(configuration, definition.Credential?.SecretName, key);
    }

    private static AuthorProfile Validate(AuthorProfile profile, ExtractorDefinition definition)
    {
        if (!MatchesKey(definition, profile.SourceAuthorKey) || profile.Biography is { Length: > 16_384 })
            throw new InvalidDataException("API extractor returned invalid author metadata.");
        return profile with { PhotoUrl = ApiEditionExtractor.SafeLink(profile.PhotoUrl),
            BiographySourceUrl = ApiEditionExtractor.SafeLink(profile.BiographySourceUrl),
            SourceAuthorProviderId = definition.Manifest.Api!.ProviderId, RefreshSettings = definition.Manifest.AuthorRefresh };
    }

    private static bool MatchesKey(ExtractorDefinition definition, string? key) =>
        key is { Length: > 0 and <= 256 } &&
        Regex.IsMatch(key, definition.Manifest.Api!.AuthorKeyPattern!, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
}
