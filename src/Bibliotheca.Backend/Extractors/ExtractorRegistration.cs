using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Services;

namespace Bibliotheca.Backend.Extractors;

internal interface IExtractor
{
    ExtractorDefinition Definition { get; }
    Task<ExtractorResult?> ExtractBookAsync(string operation, string isbn, CancellationToken token);
    Task<AuthorBiographyResult?> ExtractAuthorAsync(AuthorBiographyInput input, CancellationToken token);
}

internal sealed class JavaScriptExtractor(ExtractorDefinition definition, ExtractorRuntime runtime) : IExtractor
{
    public ExtractorDefinition Definition => definition;

    public Task<ExtractorResult?> ExtractBookAsync(string operation, string isbn, CancellationToken token) =>
        runtime.RunAsync(definition, operation, isbn, token);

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
        services.AddHttpClient(ExtractorRuntime.ClientName)
            .ConfigurePrimaryHttpMessageHandler(ExtractorTransport.CreateHandler)
            .RemoveAllLoggers();
        services.AddSingleton(_ => new ExtractorExecutionPolicy(settings.GetSection("Limits")));
        services.AddSingleton<ExtractorRuntime>();
        services.AddSingleton<ExtractorFactory>();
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
            if (definition.AuthorBiographyEnabled && definition.Manifest.Operations.Contains("authorBiography"))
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

    private static IReadOnlyList<ExtractorDefinition> LoadDefinitions(IConfigurationSection settings, string contentRoot)
    {
        if (settings["Directory"] is not null)
            return ExtractorCatalog.Load(settings, contentRoot);

        using var defaults = typeof(ExtractorRegistration).Assembly.GetManifestResourceStream("BundledExtractorSettings")
            ?? throw new InvalidOperationException("Bundled extractor settings are missing.");
        var configuration = new ConfigurationBuilder()
            .AddJsonStream(defaults)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Directory"] = Path.Combine(AppContext.BaseDirectory, "bundled-extractors")
            })
            .AddConfiguration(settings)
            .Build();
        return ExtractorCatalog.Load(configuration, contentRoot);
    }

}
