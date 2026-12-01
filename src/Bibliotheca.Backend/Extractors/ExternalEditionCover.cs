using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Services;

namespace Bibliotheca.Backend.Extractors;

internal sealed class ExternalEditionCover(
    IEnumerable<ExtractorDefinition> definitions, IHttpClientFactory clients, ExtractorExecutionPolicy policy,
    FetchBookCoverService covers, ILogger<ExternalEditionCover> logger)
{
    internal const string ClientName = "external-edition-cover";

    internal async Task<FetchedCover?> FetchAsync(string providerId, ExternalEdition edition, CancellationToken token)
    {
        var definition = definitions.FirstOrDefault(item =>
            (item.Manifest.Api?.ProviderId ?? item.Manifest.Id) == providerId);
        if (definition is not null && Uri.TryCreate(edition.CoverUrl, UriKind.Absolute, out var address))
        {
            if (address.Scheme == Uri.UriSchemeHttp && address.IsDefaultPort)
                address = new UriBuilder(address) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;

            var origins = definition.Manifest.ResourceOrigins;
            if (ExtractorDefinition.Allows(address, origins))
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(policy.BrowserTimeout);
                try
                {
                    using var client = clients.CreateClient(ClientName);
                    var response = await ExtractorTransport.SendAsync(client, address, origins, policy.CoverBytes,
                        HttpMethod.Get, null, null, deadline.Token,
                        requestGate: policy.RequestGate(definition.Manifest.Id, 3));
                    if (response.Status is >= 200 and < 300 && response.Body.Length > 0 &&
                        ExtractorSession.IsCoverMediaType(response.MediaType?.ToLowerInvariant()))
                    {
                        return new FetchedCover
                        {
                            Success = true, Image = response.Body, MimeType = response.MediaType!,
                            Url = response.Url.AbsoluteUri
                        };
                    }
                }
                catch (Exception exception) when (exception is HttpRequestException or IOException or
                    InvalidDataException or OperationCanceledException && !token.IsCancellationRequested)
                {
                    logger.LogDebug("The selected {Provider} edition cover could not be downloaded: {FailureType}",
                        providerId, exception.GetType().Name);
                }
            }
        }

        token.ThrowIfCancellationRequested();
        if (EditionIsbn.Normalize(edition.Isbn) is not { } isbn)
            return null;

        var cover = await covers.ExecuteAsync(new FetchBookCoverServiceArgs { Isbn = isbn }, token);
        return cover.Success && cover.Image is { Length: > 0 } ? cover : null;
    }
}
