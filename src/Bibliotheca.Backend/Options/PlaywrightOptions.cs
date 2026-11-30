namespace Bibliotheca.Backend.Options;

public class PlaywrightOptions
{
    public const string ConfigurationName = "Playwright";

    public string Remote { get; set; }
    public string? ExtractorProxy { get; set; }
    public bool Headless { get; set; } = true;
    public string? Channel { get; set; }
    public bool CaptureScreenshotsOnFailure { get; set; }
    public string DiagnosticsDirectory { get; set; } = "data/playwright-diagnostics";
    public bool IsPlaywrightRemoteEnabled
    {
        get
        {
            return !string.IsNullOrEmpty(Remote);
        }
    }
}
