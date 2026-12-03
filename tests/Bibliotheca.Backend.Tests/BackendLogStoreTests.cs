using Bibliotheca.Backend.Logging;

namespace Bibliotheca.Backend.Tests;

public sealed class BackendLogStoreTests
{
    [Fact]
    public void RotatesBySizeAndUtcDayAndContinuesAfterRestart()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var day = new DateTimeOffset(2026, 12, 1, 23, 59, 0, TimeSpan.Zero);
            var store = new BackendLogStore(directory.FullName, 1024, 7, 8192);
            store.Append(day, "Info", "Fixture", new string('a', 750));
            store.Append(day, "Warn", "Fixture", new string('b', 750));
            store.Append(day.AddMinutes(2), "Error", "Fixture", "new day");

            Assert.Equal(3, directory.GetFiles("*.log").Length);
            Assert.All(directory.GetFiles("*.log"), file => Assert.InRange(file.Length, 1, 1024));
            var restarted = new BackendLogStore(directory.FullName, 1024, 7, 8192);
            var first = restarted.Read(null, null, null, 2, default);
            Assert.Equal(["Error", "Warn"], first.Entries.Select(e => e.Level));
            Assert.NotNull(first.NextCursor);

            restarted.Append(day.AddMinutes(3), "Error", "Fixture", "new entry after reading page one");
            var second = restarted.Read(first.NextCursor, null, null, 2, default);
            Assert.Equal("Info", Assert.Single(second.Entries).Level);
            Assert.Null(second.NextCursor);
            Assert.Equal("new day", Assert.Single(restarted.Read(null, "Error", "NEW DAY", 10, default).Entries).Message);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void LiveCursorDeliversFilteredBatchesInOrderAcrossRotation()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var day = new DateTimeOffset(2026, 12, 1, 23, 59, 0, TimeSpan.Zero);
            var store = new BackendLogStore(directory.FullName, 1024, 7, 8192);
            var empty = store.Read(null, "Error", null, 2, default);
            Assert.Equal("start", empty.LiveCursor);
            store.Append(day, "Info", "Fixture", "old entry");
            var snapshot = store.Read(null, "Error", null, 2, default);
            Assert.Empty(snapshot.Entries);
            store.Append(day, "Warn", "Fixture", "ignored");
            store.Append(day, "Error", "Fixture", "first é");
            store.Append(day.AddMinutes(2), "Error", "Fixture", "second");
            store.Append(day.AddMinutes(2), "Error", "Fixture", "third");

            var first = store.ReadAfter(snapshot.LiveCursor, "Error", null, 2, default);
            Assert.Equal(["first é", "second"], first.Entries.Select(e => e.Message));
            var second = store.ReadAfter(first.LiveCursor, "Error", null, 2, default);
            Assert.Equal("third", Assert.Single(second.Entries).Message);
            Assert.Empty(store.ReadAfter(second.LiveCursor, "Error", null, 2, default).Entries);
            store.Append(day.AddMinutes(2), "Info", "Fixture", "advances even with no matches");
            var filtered = store.ReadAfter(second.LiveCursor, "Error", null, 2, default);
            Assert.Empty(filtered.Entries);
            Assert.NotEqual(second.LiveCursor, filtered.LiveCursor);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void PrunesOldestFilesByAgeAndTotalSize()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var day = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
            var store = new BackendLogStore(directory.FullName, 1024, 2, 1500);
            store.Append(day, "Info", "Fixture", "too old");
            store.Append(day.AddDays(2), "Info", "Fixture", "current");
            Assert.Equal("current", Assert.Single(store.Read(null, null, null, 10, default).Entries).Message);
            store.Append(day.AddDays(2), "Info", "Fixture", new string('a', 750));
            store.Append(day.AddDays(2), "Info", "Fixture", new string('b', 750));
            Assert.Equal(new string('b', 750), Assert.Single(store.Read(null, null, null, 10, default).Entries).Message);
            Assert.InRange(directory.GetFiles("*.log").Sum(file => file.Length), 1, 1500);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void UnwritableStorageDoesNotThrow()
    {
        var path = Path.GetTempFileName();
        try
        {
            var store = new BackendLogStore(path, 1024, 7, 8192);
            store.Append(DateTimeOffset.UtcNow, "Error", "Fixture", "write failure");
        }
        finally { File.Delete(path); }
    }
}
