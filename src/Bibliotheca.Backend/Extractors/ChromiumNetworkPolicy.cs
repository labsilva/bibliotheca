using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Playwright;

namespace Bibliotheca.Backend.Extractors;

// Context routes see only the first request in a redirect chain. Inspect the
// response while Chromium has it paused, before it chooses the next request.
internal static class ChromiumNetworkPolicy
{
    private static readonly Dictionary<string, object> FetchOptions = new()
    {
        ["patterns"] = new[] { new { requestStage = "Request" }, new { requestStage = "Response" } }
    };

    private const int MaximumRedirects = 5;

    public static async Task AttachAsync(IBrowserContext context, IPage page,
        Func<Uri, bool, bool> allowsRequest, Func<Uri, Uri, bool, bool> allowsRedirect, Func<Uri, int> byteLimit,
        Func<CancellationToken, ValueTask<IDisposable>> requestGate,
        Action<Exception> fail, Action<Exception, bool, Uri> blocked, CancellationToken token)
    {
        var cdp = await context.NewCDPSessionAsync(page);
        var tree = await cdp.SendAsync("Page.getFrameTree");
        var mainFrameId = tree!.Value.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
        var root = new Target((method, args) => cdp.SendAsync(method, args), HandleAsync, fail, token);
        cdp.Close += (_, _) => root.Close();
        foreach (var name in new[]
        {
            "Fetch.requestPaused", "Network.dataReceived", "Network.loadingFinished", "Network.loadingFailed",
            "Target.attachedToTarget", "Target.detachedFromTarget", "Target.receivedMessageFromTarget"
        })
            cdp.Event(name).OnEvent += (_, data) => { if (data is { } payload) root.Dispatch(name, payload); };
        await root.EnableAsync();

        async Task HandleAsync(Target target, JsonElement data)
        {
            var args = new Dictionary<string, object> { ["requestId"] = data.GetProperty("requestId").GetString()! };
            var document = data.GetProperty("resourceType").GetString() == "Document";
            var mainDocument = document && data.TryGetProperty("frameId", out var frame) &&
                frame.GetString() == mainFrameId;
            var url = new Uri(data.GetProperty("request").GetProperty("url").GetString()!);
            if (data.TryGetProperty("responseErrorReason", out _))
            {
                target.ReleaseRequest(data);
                await target.SendAsync("Fetch.continueRequest", args);
                return;
            }
            if (!data.TryGetProperty("responseStatusCode", out var code))
            {
                if (!allowsRequest(url, document))
                {
                    await AbortAsync(new InvalidDataException("Extractor request is outside its browser policy."));
                    return;
                }
                try { await target.AcquireRequestAsync(data, requestGate); }
                catch (Exception error) when (error is InvalidDataException or HttpRequestException)
                {
                    await AbortAsync(error);
                    return;
                }
                await target.SendAsync("Fetch.continueRequest", args);
                return;
            }

            var status = code.GetInt32();
            var fields = data.TryGetProperty("responseHeaders", out var headers) ? headers.EnumerateArray().ToArray() : [];
            // Stop at the challenge response before Chromium runs its scripts.
            if (mainDocument && Values("cf-mitigated").Any(value =>
                string.Equals(value.Trim(), "challenge", StringComparison.OrdinalIgnoreCase)))
            {
                await AbortAsync(new InvalidDataException(ExtractorFailureReason.UpstreamChallenge));
                return;
            }

            var lengths = Values("Content-Length").ToArray();
            var limit = byteLimit(url);
            if (lengths.Any(length => !long.TryParse(length, out var bytes) || bytes < 0 || bytes > limit))
            {
                await AbortAsync(new InvalidDataException("Extractor response exceeds its size limit."));
                return;
            }

            if (status is 301 or 302 or 303 or 307 or 308)
            {
                var locations = Values("Location").ToArray();
                if (locations.Length != 1 || !Uri.TryCreate(url, locations[0], out var next))
                {
                    await AbortAsync(new InvalidDataException(ExtractorFailureReason.InvalidRedirect));
                    return;
                }
                if (!allowsRedirect(url, next, document))
                {
                    await AbortAsync(new InvalidDataException(ExtractorFailureReason.RedirectBlocked), next);
                    return;
                }
                if (!target.AcceptRedirect(data, MaximumRedirects))
                {
                    await AbortAsync(new InvalidDataException(ExtractorFailureReason.RedirectLimit));
                    return;
                }
                // A redirect is a new request. Release this hop before the
                // request-stage handler acquires a slot for the next hop.
                target.ReleaseRequest(data);
                await target.SendAsync("Fetch.continueResponse", args);
                return;
            }

            target.TrackResponse(data, limit);
            await target.SendAsync("Fetch.continueResponse", args);

            IEnumerable<string> Values(string name) => fields
                .Where(field => string.Equals(field.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase))
                .Select(field => field.GetProperty("value").GetString()!);

            async Task AbortAsync(Exception error, Uri? destination = null)
            {
                blocked(error, mainDocument, destination ?? url);
                target.ReleaseRequest(data);
                args["errorReason"] = "BlockedByClient";
                await target.SendAsync("Fetch.failRequest", args);
            }
        }
    }

    // Auto-attach before resuming cross-site frames and workers so their
    // redirects are held to the same policy as the top-level document.
    private sealed class Target(Func<string, Dictionary<string, object>?, Task<JsonElement?>> send,
        Func<Target, JsonElement, Task> handle, Action<Exception> fail, CancellationToken token)
    {
        private readonly ConcurrentDictionary<string, Target> children = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement?>> commands = new();
        private readonly ConcurrentDictionary<string, (long Count, int Limit)> responses = new();
        private readonly ConcurrentDictionary<string, int> redirects = new();
        private readonly ConcurrentDictionary<string, IDisposable> requests = new();
        private int sequence;
        private int closed;

        public Task<JsonElement?> SendAsync(string method, Dictionary<string, object>? args = null) => send(method, args);

        public async Task EnableAsync()
        {
            await SendAsync("Fetch.enable", FetchOptions);
            await SendAsync("Network.enable");
            await SendAsync("Target.setAutoAttach", new()
            {
                ["autoAttach"] = true, ["waitForDebuggerOnStart"] = true, ["flatten"] = false
            });
        }

        public void Dispatch(string method, JsonElement data) => _ = ProcessAsync(method, data);

        public bool AcceptRedirect(JsonElement data, int limit) =>
            NetworkId(data) is { } id && redirects.AddOrUpdate(id, 1, (_, count) => count + 1) <= limit;

        public void TrackResponse(JsonElement data, int limit)
        {
            if (NetworkId(data) is { } id) responses[id] = (0, limit);
        }

        public async Task AcquireRequestAsync(JsonElement data, Func<CancellationToken, ValueTask<IDisposable>> gate)
        {
            var id = NetworkId(data) ?? throw new InvalidDataException("Chromium cannot track this extractor request.");
            var lease = await gate(token);
            if (!requests.TryAdd(id, lease))
            {
                lease.Dispose();
                throw new InvalidDataException("Chromium reported an overlapping extractor request.");
            }
            if (Volatile.Read(ref closed) != 0) ReleaseRequest(id);
        }

        public void ReleaseRequest(JsonElement data)
        {
            if (NetworkId(data) is { } id) ReleaseRequest(id);
        }

        private void ReleaseRequest(string id)
        {
            if (requests.TryRemove(id, out var lease)) lease.Dispose();
        }

        private async Task ProcessAsync(string method, JsonElement data)
        {
            try
            {
                if (token.IsCancellationRequested || Volatile.Read(ref closed) != 0) return;
                switch (method)
                {
                    case "Fetch.requestPaused":
                        await handle(this, data);
                        break;
                    case "Network.dataReceived":
                        var id = data.GetProperty("requestId").GetString()!;
                        if (responses.TryGetValue(id, out var response))
                        {
                            response.Count += data.GetProperty("dataLength").GetInt64();
                            responses[id] = response;
                            if (response.Count > response.Limit)
                                fail(new InvalidDataException("Extractor response exceeds its size limit."));
                        }
                        break;
                    case "Network.loadingFinished":
                    case "Network.loadingFailed":
                        var completed = data.GetProperty("requestId").GetString()!;
                        responses.TryRemove(completed, out _);
                        redirects.TryRemove(completed, out _);
                        ReleaseRequest(completed);
                        break;
                    case "Target.attachedToTarget":
                        await AttachChildAsync(data.GetProperty("sessionId").GetString()!, data.GetProperty("waitingForDebugger").GetBoolean());
                        break;
                    case "Target.detachedFromTarget":
                        if (children.TryRemove(data.GetProperty("sessionId").GetString()!, out var child))
                            child.Close();
                        break;
                    case "Target.receivedMessageFromTarget":
                        if (children.TryGetValue(data.GetProperty("sessionId").GetString()!, out var target))
                            target.Receive(data.GetProperty("message").GetString()!);
                        break;
                }
            }
            catch (Exception error) when (error is PlaywrightException or OperationCanceledException or
                InvalidDataException or JsonException or FormatException)
            {
                if (!token.IsCancellationRequested && Volatile.Read(ref closed) == 0) fail(error);
            }
        }

        private static string? NetworkId(JsonElement data) =>
            data.TryGetProperty("networkId", out var id) ? id.GetString() : null;

        private async Task AttachChildAsync(string sessionId, bool paused)
        {
            Target? child = null;
            child = new((method, args) => child!.SendViaParentAsync(this, sessionId, method, args), handle, fail, token);
            if (!children.TryAdd(sessionId, child)) return;
            await child.EnableAsync();
            if (paused) await child.SendAsync("Runtime.runIfWaitingForDebugger");
        }

        private async Task<JsonElement?> SendViaParentAsync(Target parent, string sessionId, string method,
            Dictionary<string, object>? args)
        {
            var id = Interlocked.Increment(ref sequence);
            var completion = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
            commands[id] = completion;
            try
            {
                await parent.SendAsync("Target.sendMessageToTarget", new()
                {
                    ["sessionId"] = sessionId, ["message"] = JsonSerializer.Serialize(new { id, method, @params = args ?? [] })
                });
                return await completion.Task.WaitAsync(token);
            }
            finally { commands.TryRemove(id, out _); }
        }

        private void Receive(string message)
        {
            using var document = JsonDocument.Parse(message);
            var data = document.RootElement;
            if (data.TryGetProperty("method", out var method))
                Dispatch(method.GetString()!, data.GetProperty("params").Clone());
            else if (commands.TryGetValue(data.GetProperty("id").GetInt32(), out var completion))
            {
                if (data.TryGetProperty("error", out _))
                    completion.TrySetException(new InvalidDataException("Chromium could not apply the extractor network policy."));
                else completion.TrySetResult(data.GetProperty("result").Clone());
            }
        }

        public void Close()
        {
            Interlocked.Exchange(ref closed, 1);
            foreach (var child in children.Values) child.Close();
            foreach (var command in commands.Values) command.TrySetCanceled();
            foreach (var id in requests.Keys) ReleaseRequest(id);
        }
    }
}
