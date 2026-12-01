using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bibliotheca.Backend.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bibliotheca.Backend.Tests;

public sealed partial class HttpApplicationTests
{
    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.Forbidden)]
    public async Task PrivateLogsRequireAnAdministratorAndRedactSecrets(bool administrator, HttpStatusCode expected)
    {
        var directory = Directory.CreateTempSubdirectory("bibliotheca-logs-");
        try
        {
            await using var original = CreateFactory(directory);
            await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(
                (_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["BackendLogs:Directory"] = Path.Combine(directory.FullName, "logs"),
                    ["Authorization:AdministratorUserIds:0"] = administrator ? "1" : "2",
                })));
            const string path = "/api/admin/logs";
            using var browser = CreateClient(factory);
            using var anonymous = await browser.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            await RegisterAndLoginAsync(browser);
            using var api = CreateApiClient(factory, browser);
            var tokens = await GetTokensAsync(browser, api);
            api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                tokens.GetProperty("access_token").GetString());

            factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("LogFixture")
                .LogError("Log privacy fixture: password=\"credential marker\"");
            using var response = await api.GetAsync(path + "?level=Error&search=Log%20privacy%20fixture&limit=1");
            Assert.Equal(expected, response.StatusCode);
            if (!administrator) return;
            Assert.True(response.Headers.CacheControl?.NoStore);
            var page = await response.Content.ReadFromJsonAsync<BackendLogPage>();
            var entry = Assert.Single(page!.Entries);
            Assert.Contains("[redacted]", entry.Message);
            Assert.DoesNotContain("credential marker", entry.Message);
            factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("LogFixture")
                .LogError("Log privacy fixture: newer entry");
            var newer = await api.GetFromJsonAsync<BackendLogPage>(
                path + "?level=Error&search=Log%20privacy%20fixture&after=" + Uri.EscapeDataString(page.LiveCursor));
            Assert.Equal("Log privacy fixture: newer entry", Assert.Single(newer!.Entries).Message);
            using var invalidCursor = await api.GetAsync(path + "?after=invalid");
            Assert.Equal(HttpStatusCode.BadRequest, invalidCursor.StatusCode);
            using var invalid = await api.GetAsync(path + "?limit=101");
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        finally { directory.Delete(recursive: true); }
    }
}
