using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Options;
using Microsoft.Extensions.Options;
using Bibliotheca.Backend.Services;

namespace Bibliotheca.Backend.Extractors;

internal interface IExtractor
{
    ExtractorDefinition Definition { get; }
    Task<ExtractorResult?> ExtractBookAsync(string operation, string isbn, CancellationToken token, Action<string>? onNoMatch = null);
    Task<AuthorBiographyResult?> ExtractAuthorAsync(AuthorBiographyInput input, CancellationToken token);
}

internal sealed class JavaScriptExtractor(ExtractorDefinition definition, ExtractorRuntime runtime) : IExtractor
{
    public ExtractorDefinition Definition => definition;

    public Task<ExtractorResult?> ExtractBookAsync(string operation, string isbn, CancellationToken token, Action<string>? onNoMatch = null) =>
        runtime.RunAsync(definition, operation, isbn, token, onNoMatch);

    public Task<AuthorBiographyResult?> ExtractAuthorAsync(AuthorBiographyInput input, CancellationToken token) =>
        runtime.RunAuthorAsync(definition, input, token);
}

internal sealed class ExtractorFactory(ExtractorRuntime runtime)
{
    public IExtractor Create(ExtractorDefinition definition) => new JavaScriptExtractor(definition, runtime);
}

internal static class ExtractorRegistration
{
    public static IServiceCollection AddExtractors(this IServiceCollection services, IConfiguration configuration,
        string contentRoot)
    {
        var settings = configuration.GetSection("Extractors");
        var definitions = LoadDefinitions(settings, contentRoot);
        services.AddSingleton(_ => new ExtractorExecutionPolicy(settings.GetSection("Limits")));
        services.AddSingleton(provider => new ExtractorRuntime(
            provider.GetRequiredService<IOptions<PlaywrightOptions>>(),
            logger: provider.GetRequiredService<ILogger<ExtractorRuntime>>(),
            executionPolicy: provider.GetRequiredService<ExtractorExecutionPolicy>(),
            environment: provider.GetService<IHostEnvironment>()));
        services.AddSingleton<ExtractorFactory>();
        services.AddHttpClient(ExternalEditionCover.ClientName)
            .ConfigurePrimaryHttpMessageHandler(ExtractorTransport.CreateHandler).RemoveAllLoggers();
        services.AddScoped<ExternalEditionCover>();
        foreach (var definition in definitions) services.AddSingleton(definition);
        foreach (var definition in definitions.Where(definition => definition.Manifest.NavigationOrigins.Length > 0))
        {
            var id = definition.Manifest.Id;
            services.AddKeyedSingleton<IExtractor>(id, (provider, _) =>
                provider.GetRequiredService<ExtractorFactory>().Create(definition));

            if (definition.Manifest.Operations.Contains("metadata"))
                services.AddSingleton<IBookFetcher>(provider =>
                    new JavaScriptExtractorFetcher(provider.GetRequiredKeyedService<IExtractor>(id), definition.Priority));
            if (definition.Manifest.Operations.Contains("cover"))
                services.AddSingleton<ICoverFetcher>(provider =>
                    new JavaScriptExtractorFetcher(provider.GetRequiredKeyedService<IExtractor>(id),
                        definition.CoverPriority ?? definition.Priority));
            if (definition.Manifest.Operations.Contains("authorBiography"))
                services.AddSingleton<IAuthorBiographyLookup>(provider =>
                    new JavaScriptAuthorBiographyLookup(provider.GetRequiredKeyedService<IExtractor>(id)));
        }

        services.AddSingleton(provider => new ApiExtractorRuntime(provider.GetRequiredService<IHttpClientFactory>(),
            configuration, provider.GetRequiredService<ILogger<ApiExtractorRuntime>>(),
            provider.GetRequiredService<ExtractorExecutionPolicy>()));
        services.AddSingleton(provider => new ApiAuthorProfileExtractor(definitions,
            provider.GetRequiredService<ApiExtractorRuntime>(), configuration));
        services.AddSingleton<IAuthorPhotoLookup>(provider => provider.GetRequiredService<ApiAuthorProfileExtractor>());
        services.AddSingleton<IAuthorProfileLookup>(provider => provider.GetRequiredService<IAuthorPhotoLookup>());

        foreach (var definition in definitions)
        {
            if (definition.Manifest.Api is { } api)
                services.AddHttpClient(api.ProviderId).ConfigurePrimaryHttpMessageHandler(ExtractorTransport.CreateHandler)
                    .RemoveAllLoggers();
            if (definition.Manifest.Operations.Any(operation => operation is "editionSearch" or "editionResolve"))
            {
                services.AddSingleton<IExternalEditionProvider>(provider => definition.Manifest.Api is null
                    ? new JavaScriptEditionProvider(definition, provider.GetRequiredService<ExtractorRuntime>())
                    : new ApiEditionExtractor(definition, provider.GetRequiredService<ApiExtractorRuntime>()));
            }
        }
        return services;
    }

    public static void LogExtractorInventory(this IServiceProvider services, IConfiguration configuration, ILogger logger)
    {
        var definitions = services.GetServices<ExtractorDefinition>().ToArray();
        var adapters = services.GetServices<IExternalEditionProvider>().ToLookup(provider => provider.Id);
        var options = services.GetRequiredService<IOptions<ExternalEditionSearchOptions>>().Value;
        logger.LogInformation("External extractors loaded: {Count} from {ExtractorSource}.", definitions.Length,
            configuration["Extractors:Directory"] is null ? "bundled packages" : "custom directory");
        foreach (var definition in definitions)
        {
            var manifest = definition.Manifest;
            var providerId = manifest.Api?.ProviderId ?? manifest.Id;
            var overrides = options.Providers.GetValueOrDefault(providerId);
            var editionState = adapters[providerId].FirstOrDefault() is { } adapter
                ? EditionProviderPolicy.Resolve(adapter, overrides, configuration).State : null;
            var credentialMissing = manifest.Api?.RequiresCredential == true &&
                (definition.Credential is null || string.IsNullOrWhiteSpace(EditionProviderPolicy.ReadCredential(
                    configuration, definition.Credential.SecretName, EditionProviderPolicy.CredentialKey(configuration, providerId))));
            var operations = manifest.Operations.Select(operation =>
            {
                var state = operation is "editionSearch" or "editionResolve" ? editionState :
                    credentialMissing ? "requiresConfiguration" : "active";
                return $"{operation}={state}";
            });
            logger.LogInformation("External extractor {ExtractorId} ({Transport}) capabilities: {Capabilities}.",
                manifest.Id, manifest.Api is null ? "Playwright" : "API",
                manifest.Operations.Length == 0 ? "none enabled" : string.Join(", ", operations));
        }
    }

    private static IReadOnlyList<ExtractorDefinition> LoadDefinitions(IConfigurationSection settings, string contentRoot) =>
        ExtractorCatalog.Load(settings, contentRoot, Path.Combine(AppContext.BaseDirectory, "bundled-extractors"));
}
