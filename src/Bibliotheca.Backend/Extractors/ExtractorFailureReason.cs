namespace Bibliotheca.Backend.Extractors;

internal static class ExtractorFailureReason
{
    internal const string RedirectBlocked = "Extractor blocked a redirect outside its request policy.";
    internal const string RedirectLimit = "Extractor exceeded its redirect limit.";
    internal const string InvalidRedirect = "Extractor response contains an invalid redirect destination.";
    internal const string UpstreamChallenge = "Upstream requires browser verification.";
    internal const string InvalidEditionIsbn = "Extractor returned an invalid edition ISBN.";

    internal static string Describe(Exception error) => error switch
    {
        InvalidDataException { Message: UpstreamChallenge } => UpstreamChallenge,
        HttpRequestException { StatusCode: { } status } => $"Upstream returned HTTP {(int)status}",
        HttpRequestException => "Could not reach the upstream service",
        TimeoutException => "Extractor timed out",
        Microsoft.Playwright.PlaywrightException => "Browser could not complete the extraction",
        _ => Classify(error)?.Replace('_', ' ') ?? "Unexpected extractor error"
    };

    public static string? Classify(Exception error) => error switch
    {
        InvalidDataException data => data.Message switch
        {
            RedirectBlocked or "Extractor requested an unapproved destination." or
                "Extractor request is outside its browser policy." => "origin_blocked",
            InvalidRedirect => "invalid_redirect",
            RedirectLimit => "redirect_limit",
            UpstreamChallenge => "upstream_challenge",
            "Extractor response exceeds its size limit." => "response_size_limit",
            "Extractor output is missing or exceeds its size limit." => "invalid_or_oversized_output",
            "Extractor exceeded its network request budget." => "request_budget_exhausted",
            "Chromium cannot track this extractor request." or "Chromium reported an overlapping extractor request." or
                "Chromium could not apply the extractor network policy." => "browser_policy_error",
            "Remote Chromium requires Playwright:ExtractorProxy to name its scoped HTTP proxy." or
                "Extractor browser origin scope is outside the proxy limits." => "invalid_browser_proxy_configuration",
            InvalidEditionIsbn => "invalid_edition_isbn",
            "Extractor returned an invalid edition." or "Extractor returned too many editions." => "invalid_edition_result",
            _ => "invalid_package_or_result"
        },
        HttpRequestException { StatusCode: { } status } => $"upstream_http_{(int)status}",
        TimeoutException or OperationCanceledException => "timeout",
        _ => null
    };
}
