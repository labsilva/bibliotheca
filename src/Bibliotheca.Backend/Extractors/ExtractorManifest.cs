namespace Bibliotheca.Backend.Extractors;

internal sealed record ExtractorManifest(string Id, int ContractVersion, string Entry, string[] Operations,
    string[] NavigationOrigins, string[] ResourceOrigins, string[]? OptionalResourceOrigins = null, bool RequireAuthorEvidence = false, ApiExtractorSettings? Api = null,
    string? Name = null, int Priority = 6, int? CoverPriority = null, bool CoverRequiresOptionalOrigin = false,
    AuthorEvidenceSettings? AuthorEvidence = null, AuthorRefreshSettings? AuthorRefresh = null,
    int EditionSearchTimeoutSeconds = 15, int EditionSearchResultLimit = 20);

internal sealed record AuthorEvidenceSettings(string LinkSelector, string? NameSelector = null,
    string? ProfilePath = null, string? EditionPath = null, string? CreditFragmentPrefix = null,
    bool ReadJsonLd = false, bool AcceptEditionReference = false, bool AllowInvertedCredit = false);

internal sealed record AuthorRefreshSettings(int Order = 100, bool RunWithExistingBiography = false,
    bool ReportAmbiguity = false, int? ReplaceShortBiographyUnder = null,
    string? ReplaceBiographySourceOrigin = null, int ReplacementLengthMultiplier = 2,
    string? EditionUrlTemplate = null, string? PreserveBiographyOrigin = null, string? FallbackBiographyOrigin = null);

internal sealed record ExtractorDefinition(ExtractorManifest Manifest, string Script, int Priority, int? CoverPriority = null,
    ApiCredentialSettings? Credential = null)
{
    public static bool Allows(Uri uri, IReadOnlyCollection<string> origins) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.HostNameType == UriHostNameType.Dns && !uri.IdnHost.EndsWith('.') &&
        uri.UserInfo.Length == 0 && origins.Contains(uri.GetLeftPart(UriPartial.Authority), StringComparer.Ordinal);
}
