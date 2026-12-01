using Bibliotheca.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Bibliotheca.Backend.Tests;

public sealed class WishlistMigrationTests
{
    [Fact]
    public async Task WishlistMigrationPreservesCatalogueDataAndEntriesSurviveReopening()
    {
        using var directory = new TemporaryDatabaseDirectory();
        var options = new DbContextOptionsBuilder<BibliothecaDbContext>()
            .UseSqlite($"Data Source={directory.DatabasePath};Pooling=False").Options;

        await using (var database = new BibliothecaDbContext(options))
        {
            await database.GetService<IMigrator>().MigrateAsync("20261130090000_QualifyAuthorProfileIdentity");
            database.Users.Add(new User
            {
                Id = 1, Name = "reader", Email = "reader@example.invalid", FullName = "Reader",
                Password = "fixture", Settings = "{}"
            });
            database.Books.Add(new Book
            {
                BookId = 1, Isbn = "9780140328721", Title = "Matilda", Search = "matilda",
                CreatedBy = "reader", ModifiedBy = "reader"
            });
            await database.SaveChangesAsync();
        }

        await using (var database = new BibliothecaDbContext(options))
        {
            await database.Database.MigrateAsync();
            database.WishlistEntries.Add(new WishlistEntry
            {
                UserId = 1, BookId = 1, Title = "Matilda", EditionKey = "isbn:9780140328721"
            });
            await database.SaveChangesAsync();
        }

        await using var reopened = new BibliothecaDbContext(options);
        Assert.Equal("Matilda", (await reopened.Books.SingleAsync()).Title);
        Assert.Equal("reader", (await reopened.Users.SingleAsync()).Name);
        Assert.Equal(1, (await reopened.WishlistEntries.SingleAsync()).BookId);
    }

    private sealed class TemporaryDatabaseDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("bibliotheca-wishlist-migration-");
        public string DatabasePath => Path.Combine(directory.FullName, "wishlist.db");
        public void Dispose() => directory.Delete(recursive: true);
    }
}
