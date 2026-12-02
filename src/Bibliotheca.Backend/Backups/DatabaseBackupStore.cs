using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bibliotheca.Backend.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Bibliotheca.Backend.Backups;

public sealed record BackupSettings(
    bool Automatic,
    [Range(1, 525600)] int IntervalMinutes,
    bool Rotation,
    [Range(1, 1000)] int RetainCount)
{
    internal static readonly BackupSettings Default = new(false, 1440, false, 7);
}

public sealed record DatabaseBackup(string Name, DateTimeOffset CreatedAtUtc, long SizeBytes);
public sealed record DatabaseBackupStatus(BackupSettings Settings, IReadOnlyList<DatabaseBackup> Backups,
    DateTimeOffset? NextBackupAtUtc, string? LastError);

public sealed class DatabaseBackupStore : IDisposable
{
    private const string SnapshotPattern = "bibliotheca-*.sqlite";
    private static readonly Regex SnapshotName = new(
        @"\Abibliotheca-[0-9]{8}-[0-9]{9}-[a-f0-9]{32}\.sqlite\z", RegexOptions.NonBacktracking);
    private readonly IServiceScopeFactory scopes;
    private readonly TimeProvider clock;
    private readonly ILogger<DatabaseBackupStore> logger;
    private readonly string directory;
    private readonly SemaphoreSlim operation = new(1, 1);
    private string? lastError;

    public DatabaseBackupStore(IServiceScopeFactory scopes, IWebHostEnvironment environment,
        IConfiguration configuration, ILogger<DatabaseBackupStore> logger, TimeProvider? clock = null)
    {
        this.scopes = scopes;
        this.logger = logger;
        this.clock = clock ?? TimeProvider.System;
        var subdirectory = configuration["DatabaseBackups:Subdirectory"] ?? "backups";
        if (subdirectory is "." or ".." || string.IsNullOrWhiteSpace(subdirectory) ||
            subdirectory.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            throw new InvalidOperationException("DatabaseBackups:Subdirectory must be a directory name under data.");
        directory = Path.Combine(environment.ContentRootPath, "data", subdirectory);
    }

    private string SettingsPath => Path.Combine(directory, "settings.json");

    public async Task<DatabaseBackupStatus> ReadAsync(CancellationToken token)
    {
        await operation.WaitAsync(token);
        try
        {
            var settings = ReadSettings();
            var backups = List();
            return new(settings.Options, backups, NextRun(settings, backups), lastError);
        }
        finally { operation.Release(); }
    }

    public async Task SaveSettingsAsync(BackupSettings options, CancellationToken token)
    {
        await operation.WaitAsync(token);
        try
        {
            var previous = ReadSettings();
            var changedAt = previous.Options.Automatic != options.Automatic ||
                previous.Options.IntervalMinutes != options.IntervalMinutes
                ? clock.GetUtcNow() : previous.ScheduleChangedAtUtc;
            CreateDirectory();
            var temporary = SettingsPath + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new StoredSettings(options, changedAt)), token);
                File.Move(temporary, SettingsPath, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        finally { operation.Release(); }
    }

    internal async Task<DatabaseBackup?> RunAsync(bool scheduled, CancellationToken token)
    {
        if (!await operation.WaitAsync(0, token)) return null;
        try
        {
            var settings = ReadSettings();
            if (scheduled && (!settings.Options.Automatic || NextRun(settings, List()) > clock.GetUtcNow()))
                return null;

            // SQLite copies a consistent snapshot, including committed pages still in the WAL.
            var result = await Task.Run(CreateSnapshot, token);
            lastError = null;
            if (settings.Options.Rotation)
            {
                try
                {
                    foreach (var old in List().Skip(settings.Options.RetainCount))
                        File.Delete(Path.Combine(directory, old.Name));
                }
                catch (Exception exception) when (IsStorageFailure(exception))
                {
                    ReportFailure("Backup saved, but rotation failed.", exception);
                }
            }
            return result;
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            ReportFailure("The database backup could not be completed.", exception);
            throw;
        }
        finally { operation.Release(); }
    }

    private DatabaseBackup CreateSnapshot()
    {
        CreateDirectory();
        var id = Guid.NewGuid().ToString("N");
        var temporary = Path.Combine(directory, $".{id}.partial");
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
            var source = (SqliteConnection)db.Database.GetDbConnection();
            source.Open();
            using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = temporary,
                Pooling = false
            }.ToString()))
            {
                destination.Open();
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                source.BackupDatabase(destination);
            }

            var created = clock.GetUtcNow();
            File.SetLastWriteTimeUtc(temporary, created.UtcDateTime);
            var name = FormattableString.Invariant($"bibliotheca-{created:yyyyMMdd-HHmmssfff}-{id}.sqlite");
            var size = new FileInfo(temporary).Length;
            File.Move(temporary, Path.Combine(directory, name));
            return new(name, created, size);
        }
        finally { File.Delete(temporary); }
    }

    private void CreateDirectory()
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private StoredSettings ReadSettings()
    {
        try
        {
            return JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(SettingsPath))
                ?? throw new JsonException("Missing backup settings.");
        }
        catch (FileNotFoundException) { return new(BackupSettings.Default, DateTimeOffset.MinValue); }
        catch (DirectoryNotFoundException) { return new(BackupSettings.Default, DateTimeOffset.MinValue); }
    }

    private DatabaseBackup[] List()
    {
        if (!Directory.Exists(directory)) return [];
        return new DirectoryInfo(directory).EnumerateFiles(SnapshotPattern)
            .Where(file => SnapshotName.IsMatch(file.Name) &&
                !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length > 0)
            .Select(file => new DatabaseBackup(file.Name, file.LastWriteTimeUtc, file.Length))
            .OrderByDescending(backup => backup.CreatedAtUtc)
            .ThenByDescending(backup => backup.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private static DateTimeOffset? NextRun(StoredSettings settings, IReadOnlyList<DatabaseBackup> backups)
    {
        if (!settings.Options.Automatic) return null;
        var latest = backups.FirstOrDefault()?.CreatedAtUtc;
        var baseline = latest > settings.ScheduleChangedAtUtc ? latest.Value : settings.ScheduleChangedAtUtc;
        return baseline.AddMinutes(settings.Options.IntervalMinutes);
    }

    private void ReportFailure(string message, Exception exception)
    {
        lastError = message;
        logger.LogError(exception, "{BackupFailure}", message);
    }

    internal static bool IsStorageFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SqliteException or JsonException;

    public void Dispose() => operation.Dispose();

    private sealed record StoredSettings(BackupSettings Options, DateTimeOffset ScheduleChangedAtUtc);
}
