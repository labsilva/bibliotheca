using Bibliotheca.Backend.Controllers;
using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Bibliotheca.Backend.Tests;

public partial class HttpApplicationTests
{
    [Fact]
    public async Task WishlistIsPersonalAndAddingToCollectionKeepsMembershipAndReadingStatus()
    {
        var directory = Directory.CreateTempSubdirectory("bibliotheca-wishlist-");
        try
        {
            await using var original = CreateFactory(directory);
            await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IExternalEditionSearch>();
                services.AddSingleton<IExternalEditionSearch, WishlistEditionFixture>();
            }));

            using var aliceBrowser = CreateClient(factory);
            using var alice = CreateApiClient(factory, aliceBrowser);
            using var anonymous = await alice.GetAsync("/api/wishlist");
            Assert.True(anonymous.StatusCode == HttpStatusCode.Unauthorized,
                await anonymous.Content.ReadAsStringAsync());
            await RegisterAndLoginAsync(aliceBrowser);
            alice.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                (await GetTokensAsync(aliceBrowser, alice)).GetProperty("access_token").GetString());

            using var bobBrowser = CreateClient(factory);
            using var bob = CreateApiClient(factory, bobBrowser);
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
                var account = new User
                {
                    Name = "bob", FullName = "Bob Reader", Email = "bob@example.invalid", Settings = "{}",
                };
                var hasher = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.IPasswordHasher<User>>();
                account.Password = hasher.HashPassword(account, "private test password");
                db.Users.Add(account);
                await db.SaveChangesAsync();
            }
            await LoginAsync(bobBrowser, "bob");
            bob.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                (await GetTokensAsync(bobBrowser, bob)).GetProperty("access_token").GetString());

            using var import = await alice.PutAsJsonAsync("/api/fetch/isbn", new { isbns = new[] { "9780140328721" } });
            Assert.Equal(HttpStatusCode.Accepted, import.StatusCode);
            Assert.Equal(1, (await WaitForImportAsync(alice, import.Headers.Location!)).Succeeded);
            int bookId;
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
                bookId = await db.Books.Where(book => book.Isbn == "9780140328721").Select(book => book.BookId).SingleAsync();
            }

            async Task<WishlistItem> Add(HttpClient client, WishlistRequest request)
            {
                using var response = await client.PostAsJsonAsync("/api/wishlist", request);
                response.EnsureSuccessStatusCode();
                return (await response.Content.ReadFromJsonAsync<WishlistItem>())!;
            }

            var local = new WishlistRequest(bookId, null, null);
            using (var missingToken = await alice.PostAsJsonAsync("/api/wishlist", local))
                Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
            await SetAntiforgeryAsync(alice);
            await SetAntiforgeryAsync(bob);
            var first = await Add(alice, local);
            Assert.Equal(first.Id, (await Add(alice, local)).Id);
            var sameEdition = await Add(alice, new WishlistRequest(null, "wishlist-fixture", "edition-1"));
            Assert.Equal(first.Id, sameEdition.Id);
            Assert.Equal("edition-1", sameEdition.ExternalId);
            Assert.Empty((await bob.GetFromJsonAsync<WishlistItem[]>("/api/wishlist"))!);
            int aliceId;
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
                aliceId = await db.Users.Where(user => user.Name == "alice").Select(user => user.Id).SingleAsync();
            }
            const string shared = "/api/wishlist/shared";
            var sharedList = $"{shared}/{aliceId}";
            Assert.False((await alice.GetFromJsonAsync<WishlistVisibility>("/api/wishlist/visibility"))!.IsPublic);
            Assert.Empty((await bob.GetFromJsonAsync<SharedWishlistOwner[]>(shared))!);
            using (var hidden = await bob.GetAsync(sharedList))
                Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

            using (var publish = await alice.PutAsJsonAsync("/api/wishlist/visibility", new WishlistVisibility(true)))
                Assert.Equal(HttpStatusCode.NoContent, publish.StatusCode);
            Assert.Equal(aliceId, Assert.Single((await bob.GetFromJsonAsync<SharedWishlistOwner[]>(shared))!).Id);
            using (var visible = await bob.GetAsync(sharedList))
            {
                Assert.True(visible.Headers.CacheControl?.NoStore);
                Assert.Equal(first.Id, Assert.Single((await visible.Content.ReadFromJsonAsync<WishlistItem[]>())!).Id);
            }
            using (var anonymousClient = CreateClient(factory))
            using (var unauthenticated = await anonymousClient.GetAsync(sharedList))
                Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

            using (var withdraw = await alice.PutAsJsonAsync("/api/wishlist/visibility", new WishlistVisibility(false)))
                Assert.Equal(HttpStatusCode.NoContent, withdraw.StatusCode);
            Assert.Empty((await bob.GetFromJsonAsync<SharedWishlistOwner[]>(shared))!);
            using (var hiddenAgain = await bob.GetAsync(sharedList))
                Assert.Equal(HttpStatusCode.NotFound, hiddenAgain.StatusCode);
            Assert.Equal(first.Id, Assert.Single((await alice.GetFromJsonAsync<WishlistItem[]>("/api/wishlist"))!).Id);

            var bobEntry = await Add(bob, local);
            Assert.NotEqual(first.Id, bobEntry.Id);
            Assert.Equal(HttpStatusCode.NoContent, (await bob.DeleteAsync($"/api/wishlist/{first.Id}")).StatusCode);

            var external = new WishlistRequest(null, "wishlist-fixture", "edition-2");
            var selected = await Add(alice, external);
            Assert.Equal(selected.Id, (await Add(alice, external)).Id);
            Assert.Equal(("wishlist-fixture", "edition-2", "Selected edition"),
                (selected.ProviderId, selected.ExternalId, selected.Title));
            Assert.Null(selected.BookId);
            Assert.Equal(2, (await alice.GetFromJsonAsync<WishlistItem[]>("/api/wishlist"))!.Length);

            var shelf = (await alice.GetFromJsonAsync<JsonElement>("/api/library/shelves")).GetProperty("shelves")[0];
            var shelfId = shelf.GetProperty("shelveId").GetInt32();
            var shelfName = Uri.EscapeDataString(shelf.GetProperty("shelve").GetString()!);
            using var shelved = await alice.PutAsync($"/api/library/shelves/{shelfName}/books/{bookId}", null);
            shelved.EnsureSuccessStatusCode();
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
                var reading = await db.UsersBooks.AsTracking().SingleAsync(item => item.BookId == bookId);
                Assert.Equal(BookReadingStatus.Unread, reading.ReadingStatus);
                reading.ReadingStatus = BookReadingStatus.Reading;
                await db.SaveChangesAsync();
            }
            using var repeatedShelf = await alice.PutAsync($"/api/library/shelves/{shelfName}/books/{bookId}", null);
            repeatedShelf.EnsureSuccessStatusCode();
            using var externalImport = await alice.PostAsJsonAsync("/api/external-editions/import",
                new ImportExternalEditionRequest("wishlist-fixture", "edition-2", shelfId));
            Assert.Equal(HttpStatusCode.Accepted, externalImport.StatusCode);
            Assert.Equal(1, (await WaitForImportAsync(alice, externalImport.Headers.Location!)).Succeeded);
            var afterImport = (await alice.GetFromJsonAsync<WishlistItem[]>("/api/wishlist"))!;
            Assert.Equal(2, afterImport.Length);
            var importedEdition = Assert.Single(afterImport, item => item.Id == selected.Id);
            Assert.NotNull(importedEdition.BookId);
            Assert.Equal(selected.ExternalId, importedEdition.ExternalId);

            Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync($"/api/wishlist/{first.Id}")).StatusCode);
            Assert.Equal(selected.Id, Assert.Single((await alice.GetFromJsonAsync<WishlistItem[]>("/api/wishlist"))!).Id);
            Assert.Equal(bobEntry.Id, Assert.Single((await bob.GetFromJsonAsync<WishlistItem[]>("/api/wishlist"))!).Id);
            using var finalScope = factory.Services.CreateScope();
            var finalDatabase = finalScope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
            Assert.Equal(2, await finalDatabase.Books.CountAsync());
            var collection = await finalDatabase.UsersBooks.Include(item => item.User).ToArrayAsync();
            Assert.Equal(2, collection.Length);
            Assert.All(collection, item =>
            {
                Assert.Equal("alice", item.User.Name);
                Assert.Equal(shelfId, item.ShelveId);
                Assert.Equal(item.BookId == bookId ? BookReadingStatus.Reading : BookReadingStatus.Unread, item.ReadingStatus);
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class WishlistEditionFixture : IExternalEditionSearch
    {
        public IReadOnlyList<ExternalProviderStatus> GetProviders() => [];

        public Task<ExternalEditionSearchResponse> SearchAsync(string title, string? author, CancellationToken cancellationToken) =>
            Task.FromResult(new ExternalEditionSearchResponse([], []));

        public Task<ExternalEdition?> ResolveAsync(string providerId, string externalId, CancellationToken cancellationToken) =>
            Task.FromResult<ExternalEdition?>(providerId == "wishlist-fixture" ? externalId switch
            {
                "edition-1" => new ExternalEdition(externalId, "Matilda", "Roald Dahl", "0140328726"),
                "edition-2" => new ExternalEdition(externalId, "Selected edition", "Selected author", "9780140328738",
                    SourceUrl: "https://example.invalid/edition-2"),
                _ => null
            } : null);
    }
}
