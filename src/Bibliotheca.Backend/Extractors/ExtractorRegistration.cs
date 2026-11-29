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

        foreach (var definition in definitions.Where(definition => definition.Manifest.NavigationOrigins.Length > 0 &&
            definition.Manifest.Operations.Any(operation => operation is "editionSearch" or "editionResolve")))
        {
            services.AddSingleton<IExternalEditionProvider>(provider => new JavaScriptEditionProvider(definition,
                provider.GetRequiredService<ExtractorRuntime>()));
        }

        services.AddApiExtractorProviders(definitions);

        var hardcover = definitions.SingleOrDefault(definition => definition.Manifest.Id == HardcoverEditionProvider.ProviderId);
        services.AddHttpClient(HardcoverEditionProvider.ProviderId)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        if (hardcover is not null)
            services.AddSingleton<IExternalEditionProvider>(provider => new HardcoverEditionProvider(
                provider.GetRequiredService<IHttpClientFactory>(), hardcover,
                provider.GetRequiredService<ILogger<HardcoverEditionProvider>>()));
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
