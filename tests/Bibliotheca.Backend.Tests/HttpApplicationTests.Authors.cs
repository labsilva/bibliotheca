using Bibliotheca.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Bibliotheca.Backend.Tests;

public partial class HttpApplicationTests
{
    [Theory]
    [InlineData(true, HttpStatusCode.NoContent)]
    [InlineData(false, HttpStatusCode.Forbidden)]
    public async Task AuthorDeletionRequiresCataloguePermissionAndPreservesBooks(bool manager, HttpStatusCode expected)
    {
        var directory = Directory.CreateTempSubdirectory("bibliotheca-author-delete-");
        try
        {
            await using var original = CreateFactory(directory);
            await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(
                (_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Authorization:CatalogueManagerUserIds:0"] = manager ? "1" : "2",
                })));
            using var browser = CreateClient(factory);
            await RegisterAndLoginAsync(browser);
            using var api = CreateApiClient(factory, browser);
            api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                (await GetTokensAsync(browser, api)).GetProperty("access_token").GetString());

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
            var removed = new Author { AuthorName = "Author A", AuthorSearch = "author a" };
            var retained = new Author { AuthorName = "Author B", AuthorSearch = "author b" };
            var book = new Book { Title = "Shared book", Isbn = "", CreatedBy = "test", ModifiedBy = "test", Authors = [removed, retained] };
            database.Books.Add(book);
            await database.SaveChangesAsync();

            var url = $"/api/authors/{removed.AuthorId}";
            var detail = await api.GetFromJsonAsync<JsonElement>(url);
            Assert.Equal(manager, detail.GetProperty("canManage").GetBoolean());
            using var response = await api.DeleteAsync(url);
            Assert.Equal(expected, response.StatusCode);
            if (!manager) return;

            database.ChangeTracker.Clear();
            Assert.False(await database.Authors.AnyAsync(author => author.AuthorId == removed.AuthorId));
            var stored = await database.Books.Include(item => item.Authors).SingleAsync();
            Assert.Equal(retained.AuthorId, Assert.Single(stored.Authors!).AuthorId);
            using var repeated = await api.DeleteAsync(url);
            Assert.Equal(HttpStatusCode.NotFound, repeated.StatusCode);
        }
        finally { directory.Delete(recursive: true); }
    }
}
