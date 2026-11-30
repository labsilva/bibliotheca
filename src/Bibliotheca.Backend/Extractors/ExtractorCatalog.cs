using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bibliotheca.Backend.Extractors;

internal static class ExtractorCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public static IReadOnlyList<ExtractorDefinition> Load(IConfiguration configuration, string contentRoot,
        string defaultDirectory = "extractors")
    {
        var definitions = new List<ExtractorDefinition>();
        var root = Path.GetFullPath(configuration["Directory"] ?? defaultDirectory, contentRoot);
        var providers = configuration.GetSection("Providers");
        var directories = Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Where(directory => File.Exists(Path.Combine(directory, "manifest.json")))
                .ToDictionary(directory => Path.GetFileName(directory)!, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var provider in providers.GetChildren().Where(provider => provider.GetValue<bool?>("Enabled") == true))
            if (!directories.Keys.Contains(provider.Key, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException($"Enabled extractor '{provider.Key}' has no manifest in the extractor directory.");

        foreach (var (id, directory) in directories.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var provider = providers.GetSection(id);
            if (provider.GetValue<bool?>("Enabled") == false) continue;
            if (!Regex.IsMatch(id, @"\A[a-z][a-z0-9-]{0,63}\z"))
                throw new InvalidDataException("Invalid extractor identifier.");

            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Enabled extractor '{id}' must be installed as a local directory.");
            var manifest = JsonSerializer.Deserialize<ExtractorManifest>(
                ReadFile(Path.Combine(directory, "manifest.json"), 16_384), JsonOptions);
            if (manifest is null || manifest.Id != id || manifest.ContractVersion != 1 ||
                manifest.Entry != "extract.js" || manifest.EditionSearchTimeoutSeconds is < 1 or > 60 ||
                manifest.EditionSearchResultLimit is < 1 or > 100 || manifest.Operations is not { Length: > 0 } ||
                manifest.Operations.Any(operation => manifest.Api is not null
                    ? operation is not ("editionSearch" or "editionResolve" or "authorProfile")
                    : operation is not ("metadata" or "cover" or "editionSearch" or "editionResolve" or "authorBiography")) ||
                (manifest.Api is { } api && (manifest.NavigationOrigins is not { Length: 0 } ||
                    !Regex.IsMatch(api.ProviderId ?? "", @"\A[A-Za-z][A-Za-z0-9-]{0,63}\z") ||
                    !string.Equals(api.ProviderId, id, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(api.Name) || api.MinimumIntervalMs is < 0 or > 60_000 ||
                    api.ContactIntervalMs is < 1 or > 60_000)))
                throw new InvalidDataException($"Invalid version 1 manifest for extractor '{id}'.");

            ValidateOrigins(manifest.NavigationOrigins, provider.GetSection("NavigationOrigins").Get<string[]>(), manifest.Api is null);
            var approvedResources = provider.GetSection("ResourceOrigins").Get<string[]>();
            ValidateOrigins(manifest.ResourceOrigins, approvedResources, false);
            var optionalResources = manifest.OptionalResourceOrigins ?? [];
            ValidateOrigins(optionalResources, optionalResources, false);
            var availableOptionalResources = approvedResources is null
                ? optionalResources : optionalResources.Intersect(approvedResources, StringComparer.Ordinal).ToArray();
            manifest = manifest with
            {
                RequireAuthorEvidence = manifest.Operations.Contains("authorBiography"),
                ResourceOrigins = manifest.ResourceOrigins.Concat(availableOptionalResources)
                    .Distinct(StringComparer.Ordinal).ToArray()
            };
            var enabledOperations = provider.GetSection("EnabledOperations").Get<string[]>();
            if (enabledOperations is not null)
            {
                if (enabledOperations.Any(operation => !manifest.Operations.Contains(operation, StringComparer.Ordinal)))
                    throw new InvalidDataException($"Extractor '{id}' enables an undeclared operation.");
                manifest = manifest with { Operations = manifest.Operations.Intersect(enabledOperations, StringComparer.Ordinal).ToArray() };
            }
            if (manifest.CoverRequiresOptionalOrigin && availableOptionalResources.Length == 0)
                manifest = manifest with { Operations = manifest.Operations.Where(operation => operation != "cover").ToArray() };

            if (provider.GetValue<bool?>("AuthorBiographyEnabled") == false)
                manifest = manifest with { Operations = manifest.Operations.Where(operation => operation != "authorBiography").ToArray() };

            if (manifest.Api is { } apiSettings && manifest.Operations.Contains("authorProfile"))
            {
                if (apiSettings.AuthorKeyPattern is null)
                    throw new InvalidDataException("API author profile packages must declare an author key pattern.");
                ValidatePattern(apiSettings.AuthorKeyPattern);
            }
            if (manifest.AuthorRefresh is { } refresh)
            {
                if (refresh.ReplaceShortBiographyUnder is < 1 or > 16_384 ||
                    refresh.ReplacementLengthMultiplier is < 1 or > 10 ||
                    refresh.EditionUrlTemplate is { } template && (template.Length > 2048 ||
                        !template.EndsWith("{id}", StringComparison.Ordinal) ||
                        !Uri.TryCreate(template.Replace("{id}", "sample", StringComparison.Ordinal), UriKind.Absolute, out var editionUrl) ||
                        !ExtractorDefinition.Allows(editionUrl, manifest.ResourceOrigins)))
                    throw new InvalidDataException("Invalid extractor author refresh policy.");
            }
            if (manifest.AuthorEvidence is { } evidence)
            {
                ValidatePattern(evidence.ProfilePath);
                ValidatePattern(evidence.EditionPath);
                if (string.IsNullOrWhiteSpace(evidence.LinkSelector) || evidence.LinkSelector.Length > 512 ||
                    evidence.NameSelector is { Length: > 512 } ||
                    evidence.CreditFragmentPrefix is { } prefix &&
                        (!prefix.StartsWith('#') || evidence.ProfilePath is null))
                    throw new InvalidDataException("Invalid extractor author evidence policy.");
            }
            var declaredCredential = manifest.Api?.Credential;
            if (declaredCredential is not null &&
                (declaredCredential.PathPrefix is null || manifest.Api?.RequiresCredential != true ||
                 declaredCredential.SecretName is { } secretName && !Regex.IsMatch(secretName, @"\A[A-Za-z][A-Za-z0-9-]{0,63}\z")))
                throw new InvalidDataException($"Extractor '{id}' must declare a credential requirement and path scope, with a valid secret name if provided.");
            var credential = declaredCredential ?? provider.GetSection("Credential").Get<ApiCredentialSettings>();
            if (credential is not null && (manifest.Api is null ||
                !manifest.ResourceOrigins.Contains(credential.Origin, StringComparer.Ordinal) ||
                credential.Mode is not ("bearer" or "query") ||
                credential.PathPrefix is { } path && !Regex.IsMatch(path, @"\A(?:/[A-Za-z0-9._~-]+)+\z") ||
                (credential.Mode == "query" && !Regex.IsMatch(credential.Parameter ?? "", @"\A[A-Za-z0-9_-]+\z"))))
                throw new InvalidDataException($"Invalid API credential binding for extractor '{id}'.");
            definitions.Add(new(manifest, ReadFile(Path.Combine(directory, manifest.Entry), 131_072),
                provider.GetValue("Priority", manifest.Priority),
                provider.GetValue<int?>("CoverPriority") ?? manifest.CoverPriority,
                credential));
        }
        return definitions;
    }

    private static void ValidatePattern(string? pattern)
    {
        if (pattern is null) return;
        if (pattern.Length > 256 || !(pattern.StartsWith('^') && pattern.EndsWith('$')))
            throw new InvalidDataException("Extractor URL patterns must be bounded and anchored.");
        try { _ = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Invalid extractor URL pattern.", exception);
        }
    }

    private static string ReadFile(string path, int limit)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Missing or linked extractor file '{Path.GetFileName(path)}'.");
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new InvalidDataException("Extractor file exceeds its size limit.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Extractor file changed while being read.");
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private static void ValidateOrigins(string[]? declared, string[]? approved, bool required)
    {
        if (declared is null || (required && declared.Length == 0) || declared.Any(origin =>
            !Uri.TryCreate(origin, UriKind.Absolute, out var uri) || !ExtractorDefinition.Allows(uri, [origin]) ||
            !StringComparer.Ordinal.Equals(uri.GetLeftPart(UriPartial.Authority), origin) ||
            (approved is not null && !approved.Contains(origin, StringComparer.Ordinal))))
            throw new InvalidDataException("Extractor declares an invalid or unapproved HTTPS origin.");
    }

}
