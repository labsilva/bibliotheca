using System.Security.Claims;
using Bibliotheca.Backend.Controllers;
using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Models;
using Bibliotheca.Backend.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Bibliotheca.Backend.Tests;

public class ImportHistoryTests
{
    [Fact]
    public async Task LargeBatchSummariesAndFailurePagesAreScopedToTheReader()
    {
        await using var db = await TestDatabase.CreateDatabaseAsync();
        var batch = Guid.NewGuid();
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var imports = Enumerable.Range(0, 512).Select(i => new BookImport
        {
            BatchId = batch, Owner = "alice", CreatedAtUtc = start.AddSeconds(i),
            Isbns = [$"good-{i}", $"failed-{i}-1", $"failed-{i}-2"], Total = 3, Failed = 2,
            IsbnFailurePositions = [1, 2], IsbnFailureReasons = ["reason 1", "reason 2"],
            Succeeded = i == 511 ? 0 : 1, CompletedAtUtc = i == 511 ? null : start.AddHours(1)
        }).ToArray();
        db.BookImports.AddRange(imports);
        db.BookImports.Add(new BookImport
        {
            BatchId = batch, Owner = "bob", CreatedAtUtc = start, Isbns = ["private"], Total = 1, Failed = 1,
            IsbnFailurePositions = [0], IsbnFailureReasons = ["private reason"]
        });
        await db.SaveChangesAsync();

        var alice = For("alice");
        var summary = Assert.Single(await alice.ListAsync(db, default));
        Assert.Equal((1536, 511, 1, 1024, 1024, "processing"), (summary.Total, summary.Succeeded, summary.Pending,
            summary.Failed, summary.IsbnFailureCount, summary.Status));
        var first = await Page(alice, 0);
        var second = await Page(alice, 1);
        var last = await Page(alice, 53);
        Assert.Equal(1024, second.Total);
        Assert.Equal(19, first.Items.Length);
        Assert.Equal(new BatchIsbnFailure(imports[9].Id, 1, "failed-9-1", "reason 1"), first.Items[^1]);
        Assert.Equal(new BatchIsbnFailure(imports[9].Id, 2, "failed-9-2", "reason 2"), second.Items[0]);
        Assert.Equal(17, last.Items.Length);
        Assert.Empty((await Page(alice, 54)).Items);

        var bob = For("bob");
        Assert.Equal("private", Assert.Single((await Page(bob, 0)).Items).Isbn);
        Assert.Equal(1, Assert.Single(await bob.ListAsync(db, default)).Failed);
        Assert.IsType<NotFoundResult>((await For("unknown").FailuresAsync(batch, 0, 19, db, default)).Result);
        Assert.IsType<BadRequestObjectResult>((await alice.FailuresAsync(batch, 0, 101, db, default)).Result);

        async Task<PaginatedResult<BatchIsbnFailure>> Page(ImportsController controller, int index)
        {
            var response = await controller.FailuresAsync(batch, index, 19, db, default);
            return Assert.IsType<PaginatedResult<BatchIsbnFailure>>(Assert.IsType<OkObjectResult>(response.Result).Value);
        }
    }

    [Fact]
    public async Task RetryKeepsTheOriginalImportsReadingStatus()
    {
        await using var db = await TestDatabase.CreateDatabaseAsync();
        var original = new BookImport
        {
            Owner = "alice", Isbns = ["9780140328721"], Total = 1, Failed = 1,
            IsbnFailurePositions = [0], IsbnFailureReasons = ["Failed"],
            InitialReadingStatus = BookReadingStatus.Read, CompletedAtUtc = DateTime.UtcNow
        };
        db.BookImports.Add(original);
        await db.SaveChangesAsync();
        var queue = new BookImportQueue(db, new BookImportSignal());

        Assert.IsType<NotFoundResult>(await For("bob").RetryAsync(original.Id, new(null), db, queue, default));
        Assert.IsType<AcceptedResult>(await For("alice").RetryAsync(original.Id, new(null), db, queue, default));
        var retry = await db.BookImports.SingleAsync(row => row.Id != original.Id);
        Assert.Equal("alice", retry.Owner);
        Assert.Equal<BookReadingStatus?>(BookReadingStatus.Read, retry.InitialReadingStatus);
    }

    [Fact]
    public async Task FailureTableCountsRealAttemptsAndDiscardsOnlyForTheCurrentReaderAndAttempt()
    {
        await using var db = await TestDatabase.CreateDatabaseAsync();
        const string isbn = "9780140328721";
        var start = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
        BookImport Failure(string owner, int minutes, string reason) => new()
        {
            Owner = owner, Isbns = [isbn], Total = 1, Failed = 1, CreatedAtUtc = start.AddMinutes(minutes),
            CompletedAtUtc = start.AddMinutes(minutes + 1), IsbnAttemptedAtUtc = [start.AddMinutes(minutes + 1)],
            IsbnFailurePositions = [0], IsbnFailureReasons = [reason]
        };

        var first = Failure("alice", 0, "First");
        var second = Failure("alice", 2, "Second");
        var retry = Failure("alice", 4, "Timeout\nGoodreads: Request timed out");
        db.BookImports.AddRange(first, second, retry, Failure("bob", 6, "Private"));
        db.ImportRetryLinks.AddRange(
            new ImportRetryLink { SourceImportId = first.Id, RetryImportId = retry.Id },
            new ImportRetryLink { SourceImportId = second.Id, RetryImportId = retry.Id });
        await db.SaveChangesAsync();

        var alice = For("alice");
        var bob = For("bob");
        var row = Assert.Single((await alice.FailureTableAsync(first.Id, false, 0, 20, db, default)).Value!.Items);
        Assert.Equal(3, row.FailureCount);
        Assert.Equal(retry.IsbnFailureReasons[0], row.Reason);
        Assert.Equal(start.AddMinutes(5), row.LastAttemptAtUtc);
        Assert.Equal(DateTimeKind.Utc, row.LastAttemptAtUtc.Kind);
        Assert.IsType<NotFoundResult>(await bob.DiscardFailureAsync(new(isbn, retry.Id, 0), db, default));
        Assert.IsType<NoContentResult>(await alice.DiscardFailureAsync(new(isbn, retry.Id, 0), db, default));
        Assert.Empty((await alice.FailureTableAsync(null, false, 0, 20, db, default)).Value!.Items);
        Assert.Equal("Private", Assert.Single((await bob.FailureTableAsync(null, false, 0, 20, db, default)).Value!.Items).Reason);

        db.BookImports.Add(Failure("alice", 8, "New failure"));
        await db.SaveChangesAsync();
        row = Assert.Single((await alice.FailureTableAsync(null, false, 0, 20, db, default)).Value!.Items);
        Assert.Equal(4, row.FailureCount);
        Assert.Equal("New failure", row.Reason);

        db.BookImports.Add(new BookImport
        {
            Owner = "alice", Isbns = [isbn], Total = 1, Succeeded = 1, CreatedAtUtc = start.AddMinutes(10),
            CompletedAtUtc = start.AddMinutes(11)
        });
        await db.SaveChangesAsync();
        Assert.Empty((await alice.FailureTableAsync(null, false, 0, 20, db, default)).Value!.Items);
        row = Assert.Single((await alice.FailureTableAsync(null, true, 0, 20, db, default)).Value!.Items);
        Assert.Equal(start.AddMinutes(11), row.LastAttemptAtUtc);
    }

    private static ImportsController For(string owner) => new()
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", owner)], "test"))
            }
        }
    };
}
