using System.Text.Json;
using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Services;

namespace Bibliotheca.Backend.Extractors;

internal static class ApiExtractorProviders
{
    public static IServiceCollection AddApiExtractorProviders(this IServiceCollection services, IReadOnlyList<ExtractorDefinition> definitions,
        bool useBuiltIn)
    {
        var library = Find("openlibrary");
        var google = Find("googlebooks");
        services.AddHttpClient(OpenLibraryEditionProvider.ProviderId);
        services.AddSingleton<OpenLibraryEditionProvider>();
        if (useBuiltIn || library?.Manifest.Operations.Any(operation => operation is "editionSearch" or "editionResolve") == true)
            services.AddSingleton<IExternalEditionProvider>(provider => Wrap(library, provider.GetRequiredService<OpenLibraryEditionProvider>(), provider));
        services.AddSingleton<IAuthorPhotoLookup>(provider =>
        {
            var transport = provider.GetRequiredService<OpenLibraryEditionProvider>();
            return library?.Manifest.Operations.Contains("authorProfile") == true
                ? new ApiAuthorProfileExtractor(library, transport, provider.GetRequiredService<ILogger<ApiAuthorProfileExtractor>>())
                : useBuiltIn ? transport : new EmptyAuthorPhotoLookup();
        });
        services.AddSingleton<IAuthorProfileLookup>(provider => provider.GetRequiredService<IAuthorPhotoLookup>());
        services.AddHttpClient(GoogleBooksEditionProvider.ProviderId)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddSingleton<GoogleBooksEditionProvider>();
        if (useBuiltIn || google is not null)
            services.AddSingleton<IExternalEditionProvider>(provider => Wrap(google, provider.GetRequiredService<GoogleBooksEditionProvider>(), provider));
        return services;

        ExtractorDefinition? Find(string id) => definitions.SingleOrDefault(definition => definition.Manifest.Id == id);
        IExternalEditionProvider Wrap(ExtractorDefinition? definition, IExternalEditionProvider transport, IServiceProvider services) =>
            definition is null ? transport : new ApiEditionExtractor(definition, transport, useBuiltIn,
                services.GetRequiredService<ILogger<ApiEditionExtractor>>());
    }
}

internal sealed class EmptyAuthorPhotoLookup : IAuthorPhotoLookup
{
    public Task<IReadOnlyDictionary<string, string>> FindPhotosAsync(FetchedBook book, IReadOnlyList<string> authors,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
}

internal sealed class ApiEditionExtractor(ExtractorDefinition definition, IExternalEditionProvider transport, bool useBuiltIn,
    ILogger<ApiEditionExtractor> logger)
    : IExternalEditionProvider, IExternalEditionResolver
{
    public string Id => transport.Id;
    public string Name => transport.Name;
    public bool RequiresCredential => transport.RequiresCredential;

    public async Task<IReadOnlyList<ExternalEdition>> SearchAsync(string title, string? author, int limit,
        string? credential, CancellationToken cancellationToken)
    {
        const string operation = "editionSearch";
        if (!definition.Manifest.Operations.Contains(operation))
            return useBuiltIn ? await transport.SearchAsync(title, author, limit, credential, cancellationToken) : [];

        return await ExtractorTelemetry.ObserveAsync(definition, operation, logger, async () =>
        {
            var candidates = await transport.SearchAsync(title, author, limit, credential, cancellationToken);
            var selected = await ApiExtractorSelection.SelectAsync(definition, operation, candidates, cancellationToken);
            return selected.Select(index => candidates[index]).ToArray();
        }, result => ExtractorTelemetry.Match(result.Length > 0));
    }

    public async Task<ExternalEdition?> GetEditionAsync(string externalId, string? credential, CancellationToken cancellationToken)
    {
        const string operation = "editionResolve";
        if (transport is not IExternalEditionResolver resolver) return null;
        if (!definition.Manifest.Operations.Contains(operation))
            return useBuiltIn ? await resolver.GetEditionAsync(externalId, credential, cancellationToken) : null;

        return await ExtractorTelemetry.ObserveAsync(definition, operation, logger, async () =>
        {
            var candidate = await resolver.GetEditionAsync(externalId, credential, cancellationToken);
            if (candidate is null) return null;
            var selected = await ApiExtractorSelection.SelectAsync(definition, operation, [candidate], cancellationToken);
            return selected.Length == 0 ? null : candidate;
        }, result => ExtractorTelemetry.Match(result is not null));
    }
}

internal sealed class ApiAuthorProfileExtractor(ExtractorDefinition definition, IAuthorPhotoLookup transport,
    ILogger<ApiAuthorProfileExtractor> logger) : IAuthorPhotoLookup
{
    public async Task<IReadOnlyDictionary<string, string>> FindPhotosAsync(FetchedBook book, IReadOnlyList<string> authors,
        CancellationToken cancellationToken) =>
        (await FindProfilesAsync(book, authors, cancellationToken))
            .Where(pair => pair.Value.PhotoUrl is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value.PhotoUrl!, StringComparer.Ordinal);

    public async Task<IReadOnlyDictionary<string, AuthorProfile>> FindProfilesAsync(FetchedBook book, IReadOnlyList<string> authors,
        CancellationToken cancellationToken) =>
        await ExtractorTelemetry.ObserveAsync(definition, "authorProfile", logger, async () =>
        {
            var candidates = (await transport.FindProfilesAsync(book, authors, cancellationToken)).ToArray();
            var selected = await ApiExtractorSelection.SelectAsync(definition, "authorProfile",
                candidates.Select(pair => new { name = pair.Key, profile = pair.Value }).ToArray(), cancellationToken);
            return selected.ToDictionary(index => candidates[index].Key, index => candidates[index].Value, StringComparer.Ordinal);
        }, result => ExtractorTelemetry.Match(result.Count > 0));

    public Task<AuthorProfile?> FindProfileByKeyAsync(string sourceAuthorKey, string authorName, CancellationToken cancellationToken) =>
        ExtractorTelemetry.ObserveAsync(definition, "authorProfile", logger, async () =>
        {
            var candidate = await transport.FindProfileByKeyAsync(sourceAuthorKey, authorName, cancellationToken);
            if (candidate is null) return null;
            var selected = await ApiExtractorSelection.SelectAsync(definition, "authorProfile",
                new[] { new { name = authorName, profile = candidate } }, cancellationToken);
            return selected.Length == 0 ? null : candidate;
        }, result => ExtractorTelemetry.Match(result is not null));
}

internal static class ApiExtractorSelection
{
    public static async Task<int[]> SelectAsync<T>(ExtractorDefinition definition, string operation,
        IReadOnlyList<T> candidates, CancellationToken token)
    {
        var input = JsonSerializer.Serialize(candidates, AuthorBiographyResult.JsonOptions);
        if (input.Length > 512 * 1024)
            throw new InvalidDataException("API extractor input exceeds its size limit.");
        var json = await JintExtractorExecutor.EvaluateAsync(definition.Script, operation, input,
            (_, _, _) => throw new InvalidDataException("API extractor cannot call the transport."),
            token, definition.Manifest.Id, structuredInput: true);
        var selection = JsonSerializer.Deserialize<int[]>(json);
        if (selection is null || selection.Length > candidates.Count ||
            selection.Any(index => (uint)index >= candidates.Count) || selection.Distinct().Count() != selection.Length)
            throw new InvalidDataException("API extractor selected an invalid result.");
        return selection;
    }
}
