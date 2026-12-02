using Bibliotheca.Backend.Backups;
using Bibliotheca.Backend.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bibliotheca.Backend.Tests;

public sealed class DatabaseBackupTests
{
    [Fact]
    public async Task CopiesCommittedWalDataAndPersistsScheduleAndRotationAcrossRestarts()
    {
        var root = Directory.CreateTempSubdirectory("bibliotheca-backup-test-");
        try
        {
            var connectionString = $"Data Source={Path.Combine(root.FullName, "books.sqlite")};Pooling=False";
            await using var source = new SqliteConnection(connectionString);
            await source.OpenAsync();
            using var seed = source.CreateCommand();
            seed.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE books (title TEXT); INSERT INTO books VALUES ('Matilda');";
            await seed.ExecuteNonQueryAsync();

            await using var services = new ServiceCollection()
                .AddDbContext<BibliothecaDbContext>(options => options.UseSqlite(connectionString))
                .BuildServiceProvider();
            var scopes = services.GetRequiredService<IServiceScopeFactory>();
            var environment = new PrivateStorageTests.StorageEnvironment { ContentRootPath = root.FullName };
            var configuration = new ConfigurationBuilder().Build();
            var clock = new BackupClock();
            var backupsDirectory = Path.Combine(root.FullName, "data", "backups");

            using (var first = new DatabaseBackupStore(scopes, environment, configuration,
                NullLogger<DatabaseBackupStore>.Instance, clock))
            {
                Assert.Null(await first.RunAsync(scheduled: true, default));
                var snapshot = Assert.IsType<DatabaseBackup>(await first.RunAsync(scheduled: false, default));
                await using var copy = new SqliteConnection($"Data Source={Path.Combine(backupsDirectory, snapshot.Name)};Mode=ReadOnly;Pooling=False");
                await copy.OpenAsync();
                using var read = copy.CreateCommand();
                read.CommandText = "SELECT title FROM books";
                Assert.Equal("Matilda", await read.ExecuteScalarAsync());
                Assert.True(snapshot.SizeBytes > 0);

                clock.Advance();
                await first.RunAsync(scheduled: false, default);
                Assert.Equal(2, (await first.ReadAsync(default)).Backups.Count);
                await first.SaveSettingsAsync(new(true, 1, true, 1), default);
            }

            using var restarted = new DatabaseBackupStore(scopes, environment, configuration,
                NullLogger<DatabaseBackupStore>.Instance, clock);
            File.WriteAllText(Path.Combine(backupsDirectory, ".interrupted.partial"), "incomplete");
            File.WriteAllText(Path.Combine(backupsDirectory, "bibliotheca-unrelated.sqlite"), "unmanaged");
            var status = await restarted.ReadAsync(default);
            Assert.Equal(new BackupSettings(true, 1, true, 1), status.Settings);
            Assert.Equal(2, status.Backups.Count);
            Assert.Null(await restarted.RunAsync(scheduled: true, default));
            clock.Advance();
            var scheduled = await restarted.RunAsync(scheduled: true, default);
            Assert.Equal(scheduled?.Name, Assert.Single((await restarted.ReadAsync(default)).Backups).Name);
            Assert.True(File.Exists(Path.Combine(backupsDirectory, "bibliotheca-unrelated.sqlite")));
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class BackupClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => now;
        public void Advance() => now = now.AddMinutes(1);
    }
}
