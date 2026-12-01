using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bibliotheca.Backend.Initialization;
using Bibliotheca.Backend.Services;
using NLog;
using NLog.Targets;

namespace Bibliotheca.Backend.Logging;

public sealed partial class BackendLogStore
{
    private readonly string directory;
    private readonly int maxFileBytes;
    private readonly int retentionDays;
    private readonly long maxTotalBytes;
    private readonly object sync = new();
    private bool reportedFailure;

    public BackendLogStore(string directory, int maxFileBytes, int retentionDays, long maxTotalBytes)
    {
        this.directory = directory;
        this.maxFileBytes = maxFileBytes;
        this.retentionDays = retentionDays;
        this.maxTotalBytes = maxTotalBytes;
    }

    public static void Register(WebApplicationBuilder builder)
    {
        var settings = builder.Configuration.GetSection("BackendLogs");
        var directory = Path.GetFullPath(settings["Directory"] ?? "data/logs", builder.Environment.ContentRootPath);
        var webRoot = builder.Environment.WebRootPath ?? Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
        PrivateStorageValidation.RequirePrivate(webRoot, builder.Environment.ContentRootPath, directory, "Backend logs");
        var fileBytes = settings.GetValue("MaxFileBytes", 10 * 1024 * 1024);
        var days = settings.GetValue("RetentionDays", 7);
        var totalBytes = settings.GetValue("MaxTotalBytes", 100L * 1024 * 1024);
        if (fileBytes < 1024 || days is < 1 or > 3650 || totalBytes < fileBytes)
            throw new InvalidOperationException("Invalid backend log rotation limits.");

        var store = new BackendLogStore(directory, fileBytes, days, totalBytes);
        builder.Services.AddSingleton(store);
        var configuration = LogManager.Configuration;
        if (configuration is null) return;
        var target = new BackendLogTarget(store) { Name = "backendLogFile" };
        configuration.AddTarget(target);
        foreach (var rule in configuration.LoggingRules.Where(rule => rule.Targets.Any(t => t.Name == "console")))
            rule.Targets.Add(target);
        LogManager.ReconfigExistingLoggers();
    }

    public void Append(DateTimeOffset timestamp, string level, string category, string message)
    {
        var entry = new BackendLogEntry(timestamp.ToUniversalTime(), level, category,
            message.Length > 8192 ? message[..8192] : message);
        var line = JsonSerializer.Serialize(entry) + "\n";
        var lineBytes = Encoding.UTF8.GetByteCount(line);
        if (lineBytes > maxFileBytes)
        {
            line = JsonSerializer.Serialize(entry with { Message = "[message exceeds file size limit]" }) + "\n";
            lineBytes = Encoding.UTF8.GetByteCount(line);
            if (lineBytes > maxFileBytes) return;
        }
        lock (sync)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var day = entry.Timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                var files = Files();
                var current = files.LastOrDefault(file => file.Day == day);
                var number = current?.Number ?? 0;
                if (current is not null && current.Info.Length + lineBytes > maxFileBytes) number++;
                var name = $"backend-{day}-{number:D9}.log";
                if (current?.Info.Name == name && current.Info.Length != 0 && !EndsWithNewline(current.Info))
                {
                    number++;
                    name = $"backend-{day}-{number:D9}.log";
                }
                using (var stream = new FileStream(Path.Combine(directory, name),
                    current?.Info.Name == name ? FileMode.Append : FileMode.CreateNew,
                    FileAccess.Write, FileShare.Read | FileShare.Delete))
                {
                    stream.Write(Encoding.UTF8.GetBytes(line));
                }
                Prune(day, name);
                reportedFailure = false;
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                if (!reportedFailure)
                    Console.Error.WriteLine($"Backend file logging failed ({exception.GetType().Name}). Check the log directory and available disk space.");
                reportedFailure = true;
            }
        }
    }

    private static bool EndsWithNewline(FileInfo file)
    {
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(-1, SeekOrigin.End);
        return stream.ReadByte() == '\n';
    }

    private void Prune(string day, string active)
    {
        var cutoff = DateOnly.ParseExact(day, "yyyyMMdd", CultureInfo.InvariantCulture)
            .AddDays(1 - retentionDays).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var files = Files();
        var total = files.Sum(file => file.Info.Length);
        foreach (var file in files)
        {
            if (file.Info.Name == active) continue;
            if (string.CompareOrdinal(file.Day, cutoff) >= 0 && total <= maxTotalBytes) break;
            total -= file.Info.Length;
            file.Info.Delete();
        }
    }

    public BackendLogPage Read(string? before, string? level, string? search, int limit, CancellationToken cancellationToken)
    {
        var cursor = before?.Split(':');
        var entries = new List<(BackendLogEntry Entry, string Cursor)>();
        foreach (var file in Files().Reverse())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var comparison = cursor is null ? -1 : string.CompareOrdinal(file.Info.Name, cursor[0]);
            if (comparison > 0) continue;
            var maxLine = comparison == 0 ? int.Parse(cursor![1], CultureInfo.InvariantCulture) : int.MaxValue;
            var remaining = limit + 1 - entries.Count;
            var matches = new Queue<(BackendLogEntry, string)>(remaining);
            try
            {
                using var stream = file.Info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                for (var index = 1; index < maxLine && reader.ReadLine() is { } line; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    BackendLogEntry? entry;
                    try { entry = JsonSerializer.Deserialize<BackendLogEntry>(line); }
                    catch (JsonException) { continue; } // A writer may have been interrupted mid-entry.
                    if (entry?.Message is null || entry.Category is null ||
                        level is not null && !level.Equals(entry.Level, StringComparison.OrdinalIgnoreCase) ||
                        search is not null && !entry.Message.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                        !entry.Category.Contains(search, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (matches.Count == remaining) matches.Dequeue();
                    matches.Enqueue((entry, $"{file.Info.Name}:{index}"));
                }
            }
            catch (FileNotFoundException) { continue; } // Retention removed the file after enumeration.
            entries.AddRange(matches.Reverse());
            if (entries.Count > limit) break;
        }
        return new BackendLogPage(entries.Take(limit).Select(item => item.Entry).ToArray(),
            entries.Count > limit ? entries[limit - 1].Cursor : null);
    }

    private LogFile[] Files()
    {
        try
        {
            return new DirectoryInfo(directory).EnumerateFiles("backend-*.log")
                .Where(file => (file.Attributes & FileAttributes.ReparsePoint) == 0)
                .Select(file => (Info: file, Match: FileName().Match(file.Name)))
                .Where(file => file.Match.Success)
                .Select(file => new LogFile(file.Info, file.Match.Groups[1].Value,
                    int.Parse(file.Match.Groups[2].Value, CultureInfo.InvariantCulture)))
                .OrderBy(file => file.Info.Name, StringComparer.Ordinal).ToArray();
        }
        catch (DirectoryNotFoundException) { return []; }
    }

    public static bool IsValidCursor(string value)
    {
        var parts = value.Split(':');
        return parts.Length == 2 && FileName().IsMatch(parts[0]) &&
            int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index > 0;
    }

    public static bool IsStorageFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException;

    [GeneratedRegex(@"\Abackend-([0-9]{8})-([0-9]{9})\.log\z", RegexOptions.CultureInvariant)]
    private static partial Regex FileName();
    private sealed record LogFile(FileInfo Info, string Day, int Number);

    private sealed class BackendLogTarget(BackendLogStore store) : Target
    {
        private readonly NLog.Layouts.Layout safeMessage = NLog.Layouts.Layout.FromString("${safe-message}");
        protected override void Write(LogEventInfo logEvent) => store.Append(logEvent.TimeStamp, logEvent.Level.Name,
            logEvent.LoggerName, safeMessage.Render(logEvent));
    }
}

public sealed record BackendLogEntry(DateTimeOffset Timestamp, string Level, string Category, string Message);
public sealed record BackendLogPage(BackendLogEntry[] Entries, string? NextCursor);
