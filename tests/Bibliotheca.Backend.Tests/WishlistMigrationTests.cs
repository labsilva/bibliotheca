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
            await database.Database.ExecuteSqlRawAsync("""
                INSERT INTO "Users" ("Id", "Name", "Email", "FullName", "Password", "Settings")
                VALUES (1, 'reader', 'reader@example.invalid', 'Reader', 'fixture', '{{}}')
                """);
            await database.Database.ExecuteSqlRawAsync("""
                INSERT INTO "Books" ("BookId", "Isbn", "Title", "Search", "CreatedBy", "ModifiedBy",
                    "CreatedAt", "ModifiedOn", "LastMetadataRefreshOn")
                VALUES (1, '9780140328721', 'Matilda', 'matilda', 'reader', 'reader',
                    '2026-01-01', '2026-01-01', '2026-01-01')
                """);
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
        var user = await reopened.Users.SingleAsync();
        Assert.Equal("reader", user.Name);
        Assert.False(user.WishlistPublic);
        Assert.Equal(1, (await reopened.WishlistEntries.SingleAsync()).BookId);
    }

    private sealed class TemporaryDatabaseDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("bibliotheca-wishlist-migration-");
        public string DatabasePath => Path.Combine(directory.FullName, "wishlist.db");
        public void Dispose() => directory.Delete(recursive: true);
    }
}
