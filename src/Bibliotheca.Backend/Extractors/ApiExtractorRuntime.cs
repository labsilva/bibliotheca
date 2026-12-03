using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Bibliotheca.Backend.Services;
using Microsoft.AspNetCore.WebUtilities;

namespace Bibliotheca.Backend.Extractors;

internal sealed record ApiExtractorSettings(string ProviderId, string Name, int MinimumIntervalMs = 0,
    int? ContactIntervalMs = null, bool RequiresCredential = false, string? AuthorKeyPattern = null,
    ApiCredentialSettings? Credential = null);
internal sealed record ApiCredentialSettings(string Origin, string Mode, string? Parameter = null,
    string? PathPrefix = null, string? SecretName = null);
internal sealed record ApiRequestOptions(string? Method = null, JsonElement? Body = null, int? TimeoutMs = null);

internal sealed class ApiExtractorRuntime(IHttpClientFactory clients, IConfiguration configuration, ILogger<ApiExtractorRuntime> logger,
    ExtractorExecutionPolicy? executionPolicy = null)
{
    private const string Bindings = """
        http: async (url, options = {}) => parse(await call("http", url, stringify(options))),
        isbn: async value => parse(await call("isbn", value ?? "", "")),
        fail: async status => await call("fail", String(status ?? 0), "")
        """;
    private readonly ExtractorExecutionPolicy policy = executionPolicy ?? ExtractorExecutionPolicy.Default;

    internal Task<T> RunAsync<T>(ExtractorDefinition definition, string operation, object input, string? credential,
        Func<string, T> parse, CancellationToken token) =>
        ExtractorTelemetry.ObserveAsync(definition.Manifest.Id, operation, "api", logger,
            async () => parse(await ExecuteAsync(definition, operation, input, credential, token)),
            result => result is not null && (result is not Array entries || entries.Length > 0), token);

    private async Task<string> ExecuteAsync(ExtractorDefinition definition, string operation, object input,
        string? credential, CancellationToken cancellationToken)
    {
        using var executionDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        executionDeadline.CancelAfter(policy.ApiTimeout);
        var token = executionDeadline.Token;
        var api = definition.Manifest.Api!;
        var contact = configuration[$"Extractors:Providers:{definition.Manifest.Id}:EditionSearch:ContactEmail"] ??
            configuration[$"ExternalEditionSearch:Providers:{api.ProviderId}:ContactEmail"];
        if (!System.Net.Mail.MailAddress.TryCreate(contact, out var address) || address.Address != contact) contact = null;
        var interval = contact is null ? api.MinimumIntervalMs : api.ContactIntervalMs ?? api.MinimumIntervalMs;
        using var client = clients.CreateClient(api.ProviderId);
        var requestGate = policy.RequestGate(definition.Manifest.Id, policy.ApiRequests, interval);
        ExceptionDispatchInfo? failure = null;
        try
        {
            using var execution = await policy.EnterExecutionAsync(token);
            return await JintExtractorExecutor.EvaluateAsync(definition.Script, operation,
                JsonSerializer.Serialize(input, AuthorBiographyResult.JsonOptions), CallAsync, token, definition.Manifest.Id,
                logger, structuredInput: true, hostBindings: Bindings);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && token.IsCancellationRequested)
        {
            throw new TimeoutException("API extractor exceeded its deadline.");
        }
        catch (Jint.Runtime.PromiseRejectedException) when (Volatile.Read(ref failure) is { } error && !token.IsCancellationRequested)
        {
            error.Throw();
            throw;
        }

        async Task<string> CallAsync(string method, string argument, string options)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                switch (method)
                {
                    case "isbn":
                        return JsonSerializer.Serialize(argument.Length <= 64 ? EditionIsbn.Normalize(argument) : null);
                    case "fail":
                        throw new HttpRequestException("Extractor upstream request failed.", null,
                            int.TryParse(argument, out var status) && status is >= 400 and <= 599 ? (HttpStatusCode)status : null);
                    case "http":
                        return await SendAsync(argument, options);
                    default:
                        throw new InvalidDataException("Unknown API extractor operation.");
                }
            }
            catch (Exception error) when (error is HttpRequestException or InvalidDataException)
            {
                Volatile.Write(ref failure, ExceptionDispatchInfo.Capture(error));
                throw;
            }
        }

        async Task<string> SendAsync(string address, string options)
        {
            if (address.Length > 8192 || options.Length > 65536 ||
                !Uri.TryCreate(address, UriKind.Absolute, out var url) ||
                !ExtractorDefinition.Allows(url, definition.Manifest.ResourceOrigins) || url.Fragment.Length != 0)
                throw new InvalidDataException("API extractor exceeded its request policy.");
            var parameters = JsonSerializer.Deserialize<ApiRequestOptions>(options, AuthorBiographyResult.JsonOptions)
                ?? throw new InvalidDataException("Invalid API request options.");
            var method = parameters.Method switch
            {
                null or "GET" when parameters.Body is null => HttpMethod.Get,
                "POST" when parameters.Body is { ValueKind: JsonValueKind.Object } => HttpMethod.Post,
                _ => throw new InvalidDataException("Invalid API request method or body.")
            };
            var headers = new Dictionary<string, string>
            {
                ["accept"] = "application/json",
                ["user-agent"] = contact is null ? "Bibliotheca/1.0" : $"Bibliotheca/1.0 ({contact})"
            };
            if (parameters.Body is not null) headers["content-type"] = "application/json";
            var binding = definition.Credential;
            var authenticated = binding is not null && url.GetLeftPart(UriPartial.Authority) == binding.Origin &&
                (binding.PathPrefix is not { } path || url.AbsolutePath == path ||
                    url.AbsolutePath.StartsWith(path + "/", StringComparison.Ordinal));
            if (authenticated)
            {
                if (string.IsNullOrWhiteSpace(credential))
                    throw new HttpRequestException("API extractor credential is missing.");
                if (binding!.Mode == "bearer")
                    headers["authorization"] = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", credential).ToString();
                else
                {
                    if (QueryHelpers.ParseQuery(url.Query).ContainsKey(binding.Parameter!))
                        throw new InvalidDataException("API extractor attempted to override a credential.");
                    url = new Uri(QueryHelpers.AddQueryString(url.AbsoluteUri, binding.Parameter!, credential));
                }
            }
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (parameters.TimeoutMs is { } timeout) deadline.CancelAfter(Math.Clamp(timeout, 1, 30_000));
            try
            {
                var response = await ExtractorTransport.SendAsync(client, url, definition.Manifest.ResourceOrigins,
                    policy.ResponseBytes, method, parameters.Body is { } body ? Encoding.UTF8.GetBytes(body.GetRawText()) : null,
                    headers, deadline.Token, rejectRedirects: true, requestGate: requestGate);
                if (response.Status is < 200 or >= 300) return Serialize(response.Status);
                if (credential is { Length: > 0 } && Encoding.UTF8.GetString(response.Body).Contains(credential, StringComparison.Ordinal))
                    throw new InvalidDataException("API extractor response contains a credential.");
                try
                {
                    using var json = JsonDocument.Parse(response.Body);
                    return Serialize(response.Status, json.RootElement);
                }
                catch (JsonException) { return Serialize(502); }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Serialize(504); }
            catch (HttpRequestException error) { return Serialize(error.StatusCode is { } code ? (int)code : 502); }
        }

        static string Serialize(int status, JsonElement? body = null) => JsonSerializer.Serialize(new { status, body });
    }

}
