using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bibliotheca.Backend.Backups;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bibliotheca.Backend.Tests;

public sealed partial class HttpApplicationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DatabaseBackupsAreRestrictedToAdministrators(bool administrator)
    {
        var temp = Directory.CreateTempSubdirectory("bibliotheca-backup-api-");
        var subdirectory = "backup-test-" + Guid.NewGuid().ToString("N");
        string? backupPath = null;
        try
        {
            await using var original = CreateFactory(temp);
            await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(
                (_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DatabaseBackups:Subdirectory"] = subdirectory,
                    ["Authorization:AdministratorUserIds:0"] = administrator ? "1" : "2",
                })));
            const string path = "/api/admin/backups";
            using var browser = CreateClient(factory);
            using var anonymous = await browser.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            await RegisterAndLoginAsync(browser);
            using var api = CreateApiClient(factory, browser);
            var tokens = await GetTokensAsync(browser, api);
            api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                tokens.GetProperty("access_token").GetString());
            var environment = factory.Services.GetRequiredService<IWebHostEnvironment>();
            backupPath = Path.Combine(environment.ContentRootPath, "data", subdirectory);

            if (administrator)
            {
                using var missingToken = await api.PostAsync(path, null);
                Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
                await SetAntiforgeryAsync(api);
                using var invalid = await api.PutAsJsonAsync(path + "/settings", new BackupSettings(true, 0, true, 2));
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }
            using var save = await api.PutAsJsonAsync(path + "/settings", new BackupSettings(false, 60, true, 2));
            using var run = await api.PostAsync(path, null);
            using var list = await api.GetAsync(path);

            Assert.Equal(administrator ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden, save.StatusCode);
            Assert.Equal(administrator ? HttpStatusCode.OK : HttpStatusCode.Forbidden, run.StatusCode);
            Assert.Equal(administrator ? HttpStatusCode.OK : HttpStatusCode.Forbidden, list.StatusCode);
            if (!administrator) return;
            Assert.True(list.Headers.CacheControl?.NoStore);
            var status = await list.Content.ReadFromJsonAsync<DatabaseBackupStatus>();
            Assert.Equal(new BackupSettings(false, 60, true, 2), status!.Settings);
            Assert.True(File.Exists(Path.Combine(backupPath, Assert.Single(status.Backups).Name)));
        }
        finally
        {
            if (backupPath is not null && Directory.Exists(backupPath)) Directory.Delete(backupPath, recursive: true);
            temp.Delete(recursive: true);
        }
    }
}
