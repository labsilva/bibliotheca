using Bibliotheca.Backend.Services;

namespace Bibliotheca.Backend.Options;

public sealed class ExternalEditionSearchOptions
{
    public const string SectionName = "ExternalEditionSearch";

    public int MaxConcurrentRequests { get; set; } = 4;
    public Dictionary<string, ExternalEditionProviderOptions> Providers { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public bool IsValid() => MaxConcurrentRequests is >= 1 and <= 32 &&
        Providers.Values.All(provider => provider.TimeoutSeconds is null or (>= 1 and <= 60) &&
            provider.ResultLimit is null or (>= 1 and <= 100));
}

public sealed class ExternalEditionProviderOptions
{
    public bool? Enabled { get; set; }
    public int? Priority { get; set; }
    public int? TimeoutSeconds { get; set; }
    public int? ResultLimit { get; set; }
    public string? CredentialKey { get; set; }
    public string? ContactEmail { get; set; }
}

internal sealed record EditionProviderPolicy(bool Enabled, int Priority, int TimeoutSeconds, int ResultLimit,
    string? Credential, string State)
{
    internal static EditionProviderPolicy Resolve(IExternalEditionProvider provider,
        ExternalEditionProviderOptions? restrictions, IConfiguration configuration)
    {
        var policy = configuration.GetSection($"Extractors:Providers:{provider.Id}:EditionSearch")
            .Get<ExternalEditionProviderOptions>();
        var enabled = policy?.Enabled ?? restrictions?.Enabled ?? provider.EnabledByManifest;
        var key = policy?.CredentialKey ?? restrictions?.CredentialKey;
        var credential = ReadCredential(configuration, provider.CredentialSecretName, key);
        var state = !enabled ? "disabled" :
            !provider.HasCredentialBinding ||
            (provider.RequiresCredential || !string.IsNullOrWhiteSpace(key)) && string.IsNullOrWhiteSpace(credential)
                ? "requiresConfiguration" : "active";
        var timeout = policy?.TimeoutSeconds ?? restrictions?.TimeoutSeconds ?? provider.DefaultTimeoutSeconds;
        var limit = policy?.ResultLimit ?? restrictions?.ResultLimit ?? provider.DefaultResultLimit;
        if (timeout is < 1 or > 60 || limit is < 1 or > 100)
            throw new InvalidDataException("External edition search limits are out of range.");
        return new(enabled, policy?.Priority ?? restrictions?.Priority ?? provider.DefaultPriority,
            Math.Min(timeout, provider.DefaultTimeoutSeconds), Math.Min(limit, provider.DefaultResultLimit),
            credential, state);
    }

    internal static string? CredentialKey(IConfiguration configuration, string id) =>
        configuration[$"Extractors:Providers:{id}:EditionSearch:CredentialKey"] ??
        configuration[$"ExternalEditionSearch:Providers:{id}:CredentialKey"];

    internal static string? ReadCredential(IConfiguration configuration, string? secretName, string? key) =>
        !string.IsNullOrWhiteSpace(key) ? configuration[key] :
        secretName is not null ? configuration[$"ExternalEditionSecrets:{secretName}"] : null;
}
