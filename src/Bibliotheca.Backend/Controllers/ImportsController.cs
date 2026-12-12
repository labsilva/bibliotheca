using Bibliotheca.Backend.Authorization;
using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Services;
using Bibliotheca.Backend.Jobs;
using Bibliotheca.Backend.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bibliotheca.Backend.Controllers;

[ApiController]
[Route("api/imports")]
[Authorize(Policy = CataloguePolicies.Import)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ImportsController : ControllerBase
{
    [HttpGet]
    public async Task<ImportBatchSummary[]> ListAsync(
        [FromServices] BibliothecaDbContext database, CancellationToken cancellationToken)
    {
        var owner = User.GetUsername();
        var batches = await database.BookImports.Where(import => import.Owner == owner)
            .GroupBy(import => import.BatchId ?? import.Id)
            .Select(group => new
            {
                Id = group.Key, CreatedAt = group.Max(import => import.CreatedAtUtc),
                ShelfId = group.Max(import => import.ShelfId), Total = group.Sum(import => import.Total),
                Succeeded = group.Sum(import => import.Succeeded), Failed = group.Sum(import => import.Failed),
                Started = group.Any(import => import.StartedAtUtc != null || import.CompletedAtUtc != null),
                IsbnFailureCount = group.Sum(import => import.IsbnFailurePositions.Length)
            })
            .OrderByDescending(batch => batch.CreatedAt).ThenBy(batch => batch.Id)
            .Take(20).ToArrayAsync(cancellationToken);
        return batches.Select(batch =>
        {
            var pending = batch.Total - batch.Succeeded - batch.Failed;
            var status = pending > 0 ? (batch.Started ? "processing" : "queued") :
                (batch.Failed > 0 ? "completedWithErrors" : "completed");
            return new ImportBatchSummary(batch.Id, DateTime.SpecifyKind(batch.CreatedAt, DateTimeKind.Utc),
                batch.ShelfId, batch.Total, batch.Succeeded, pending, batch.Failed, batch.IsbnFailureCount, status);
        }).ToArray();
    }

    [HttpGet("isbn-failures")]
    public async Task<ActionResult<ImportFailurePage>> ListIsbnFailuresAsync(Guid? batchId, bool resolved, int? page, int? size,
        [FromServices] BibliothecaDbContext database, CancellationToken cancellationToken)
    {
        if (BookPage.From(page, size) is not { } pagination)
            return BadRequest("Page must be non-negative and size must be between 1 and 100.");

        var owner = User.GetUsername();
        var rows = await database.Database.SqlQuery<ImportFailureRow>($"""
            WITH owned AS (
                SELECT i.*, coalesce(i.BatchId, i.Id) AS GroupId
                FROM BookImports i WHERE i.Owner = {owner}
            ), batches AS (
                SELECT GroupId, max(CreatedAtUtc) AS BatchDate FROM owned GROUP BY GroupId
            ), retry_outcomes AS (
                SELECT link.SourceImportId, link.SourcePosition,
                    max(CASE WHEN link.RetryPosition < retry.Succeeded + retry.Failed AND NOT EXISTS (
                        SELECT 1 FROM json_each(retry.IsbnFailurePositions) f WHERE f.value = link.RetryPosition
                    ) THEN 1 ELSE 0 END) AS Resolved,
                    max(CASE WHEN retry.CompletedAtUtc IS NULL AND link.RetryPosition >= retry.Succeeded + retry.Failed
                        THEN 1 ELSE 0 END) AS Retrying
                FROM ImportRetryLinks link JOIN owned retry ON retry.Id = link.RetryImportId
                GROUP BY link.SourceImportId, link.SourcePosition
            ), retry_reasons AS (
                SELECT link.SourceImportId, link.SourcePosition,
                    json_extract(retry.IsbnFailureReasons, '$[' || f.key || ']') AS Reason,
                    row_number() OVER (PARTITION BY link.SourceImportId, link.SourcePosition
                        ORDER BY retry.CreatedAtUtc DESC, retry.Id DESC) AS Attempt
                FROM ImportRetryLinks link JOIN owned retry ON retry.Id = link.RetryImportId
                CROSS JOIN json_each(retry.IsbnFailurePositions) f
                WHERE f.value = link.RetryPosition
            ), failures AS (
                SELECT i.Id AS ImportId, i.GroupId AS BatchId, f.value AS Position,
                    batches.BatchDate AS CreatedAtUtc, shelf.ShelveName AS ShelfName,
                    coalesce(json_extract(i.Isbns, '$[' || f.value || ']'), '') AS Isbn,
                    coalesce(lastRetry.Reason, json_extract(i.IsbnFailureReasons, '$[' || f.key || ']'), '') AS Reason,
                    coalesce(outcome.Resolved, 0) AS Resolved, coalesce(outcome.Retrying, 0) AS Retrying
                FROM owned i JOIN batches ON i.GroupId = batches.GroupId
                CROSS JOIN json_each(i.IsbnFailurePositions) f
                LEFT JOIN Users u ON u.Name = i.Owner
                LEFT JOIN Shelves shelf ON shelf.UserId = u.Id AND shelf.ShelveId = i.ShelfId
                LEFT JOIN retry_outcomes outcome ON outcome.SourceImportId = i.Id AND outcome.SourcePosition = f.value
                LEFT JOIN retry_reasons lastRetry ON lastRetry.SourceImportId = i.Id AND
                    lastRetry.SourcePosition = f.value AND lastRetry.Attempt = 1
                WHERE NOT EXISTS (SELECT 1 FROM ImportRetryLinks link WHERE link.RetryImportId = i.Id AND link.RetryPosition = f.value)
            ), visible AS (
                SELECT * FROM failures WHERE Resolved = {resolved} AND ({batchId} IS NULL OR BatchId = {batchId})
            ), numbered AS (
                SELECT *, count(*) OVER () AS Total, count(*) OVER (PARTITION BY BatchId) AS BatchFailureCount,
                    (SELECT count(DISTINCT BatchId) FROM visible) AS BatchCount,
                    (SELECT count(DISTINCT other.BatchId) FROM failures other
                     WHERE other.Isbn = visible.Isbn AND other.Isbn <> '' AND other.Resolved = visible.Resolved) AS RepeatedInBatches
                FROM visible
            )
            SELECT * FROM numbered
            ORDER BY CreatedAtUtc DESC, BatchId, ImportId, Position
            LIMIT {pagination.Size} OFFSET {pagination.Offset}
            """).ToArrayAsync(cancellationToken);
        var first = rows.FirstOrDefault();
        return new ImportFailurePage(pagination.Index, first?.Total ?? 0, first?.BatchCount ?? 0,
            rows.Select(row => new ImportFailureItem(row.ImportId, row.BatchId, row.Position,
                DateTime.SpecifyKind(row.CreatedAtUtc, DateTimeKind.Utc), row.ShelfName, row.Isbn, row.Reason,
                row.Retrying && !row.Resolved, row.RepeatedInBatches, row.BatchFailureCount)).ToArray());
    }

    private sealed record ImportFailureRow(Guid ImportId, Guid BatchId, int Position, DateTime CreatedAtUtc,
        string? ShelfName, string Isbn, string Reason, bool Resolved, bool Retrying, int Total, int BatchCount,
        int RepeatedInBatches, int BatchFailureCount);

    [HttpGet("isbn-failures/table")]
    public async Task<ActionResult<PaginatedResult<IsbnFailureSummary>>> FailureTableAsync(
        Guid? batchId, bool resolved, int? page, int? size,
        [FromServices] BibliothecaDbContext database, CancellationToken token)
    {
        if (BookPage.From(page, size) is not { } pagination)
            return BadRequest("Page must be non-negative and size must be between 1 and 100.");

        var owner = User.GetUsername();
        var rows = await database.Database.SqlQuery<IsbnFailureSummaryRow>($"""
            WITH owned AS (
                SELECT * FROM BookImports WHERE Owner = {owner}
            ), attempts AS (
                SELECT i.Id AS ImportId, coalesce(i.BatchId, i.Id) AS BatchId, isbn.key AS Position,
                    upper(replace(replace(trim(coalesce(isbn.value, '')), '-', ''), ' ', '')) AS Isbn,
                    coalesce(json_extract(i.IsbnAttemptedAtUtc, '$[' || isbn.key || ']'),
                        i.CompletedAtUtc, i.StartedAtUtc, i.CreatedAtUtc) AS AttemptedAt,
                    f.key IS NOT NULL AS Failed,
                    (f.key IS NULL AND isbn.key >= i.Succeeded + i.Failed) AS Pending,
                    coalesce(json_extract(i.IsbnFailureReasons, '$[' || f.key || ']'), '') AS Reason
                FROM owned i
                CROSS JOIN json_each(i.Isbns) isbn
                LEFT JOIN json_each(i.IsbnFailurePositions) f ON f.value = isbn.key
            -- A retry can represent several source rows. Label it with each original ISBN
            -- and deduplicate the physical attempt before counting its outcome.
            ), linked AS (
                SELECT retry.ImportId, retry.Position, source.Isbn, source.BatchId
                FROM ImportRetryLinks link
                JOIN attempts retry ON retry.ImportId = link.RetryImportId AND retry.Position = link.RetryPosition
                JOIN attempts source ON source.ImportId = link.SourceImportId AND source.Position = link.SourcePosition
            ), labelled AS (
                SELECT a.*, a.Isbn AS GroupIsbn, a.BatchId AS OriginBatch FROM attempts a
                WHERE NOT EXISTS (SELECT 1 FROM linked WHERE ImportId = a.ImportId AND Position = a.Position)
                UNION ALL
                SELECT a.*, linked.Isbn, linked.BatchId FROM linked
                JOIN attempts a ON a.ImportId = linked.ImportId AND a.Position = linked.Position
            ), batch_matches AS (
                SELECT DISTINCT GroupIsbn FROM labelled WHERE Failed AND ({batchId} IS NULL OR OriginBatch = {batchId})
            ), events AS (
                SELECT DISTINCT a.ImportId, a.BatchId, a.Position, a.GroupIsbn AS Isbn,
                    a.AttemptedAt, a.Failed, a.Pending, a.Reason
                FROM labelled a JOIN batch_matches b USING (GroupIsbn)
            ), ranked AS (
                SELECT *,
                    sum(Failed) OVER (PARTITION BY Isbn) AS FailureCount,
                    max(Pending) OVER (PARTITION BY Isbn) AS Retrying,
                    row_number() OVER (PARTITION BY Isbn ORDER BY Pending, julianday(AttemptedAt) DESC,
                        ImportId DESC, Position DESC) AS Latest,
                    row_number() OVER (PARTITION BY Isbn ORDER BY Failed DESC, julianday(AttemptedAt) DESC,
                        ImportId DESC, Position DESC) AS LatestFailure
                FROM events
            ), visible AS (
                SELECT failed.ImportId, failed.BatchId, failed.Position, failed.Isbn,
                    latest.AttemptedAt AS LastAttemptAtUtc, failed.FailureCount, failed.Reason, latest.Retrying
                FROM ranked latest JOIN ranked failed ON latest.Isbn = failed.Isbn AND failed.LatestFailure = 1
                WHERE latest.Latest = 1 AND latest.Failed <> {resolved}
                    AND NOT EXISTS (
                        SELECT 1 FROM ImportFailureDismissals d WHERE d.Owner = {owner} AND d.Isbn = failed.Isbn
                            AND d.ImportId = failed.ImportId AND d.Position = failed.Position
                    )
            )
            SELECT *, count(*) OVER () AS Total FROM visible
            ORDER BY julianday(LastAttemptAtUtc) DESC, Isbn
            LIMIT {pagination.Size} OFFSET {pagination.Offset}
            """).ToArrayAsync(token);

        return new PaginatedResult<IsbnFailureSummary>
        {
            Page = pagination.Index,
            Total = rows.FirstOrDefault()?.Total ?? 0,
            Items = rows.Select(row => new IsbnFailureSummary(row.ImportId, row.BatchId, row.Position, row.Isbn,
                DateTime.SpecifyKind(row.LastAttemptAtUtc, DateTimeKind.Utc), row.FailureCount, row.Reason, row.Retrying)).ToArray()
        };
    }

    [HttpPut("isbn-failures/discard")]
    public async Task<IActionResult> DiscardFailureAsync(
        DiscardIsbnFailure request, [FromServices] BibliothecaDbContext database, CancellationToken token)
    {
        var owner = User.GetUsername();
        var belongsToReader = await database.BookImports.AnyAsync(import => import.Owner == owner &&
            import.Id == request.ImportId && import.IsbnFailurePositions.Contains(request.Position), token);
        if (!belongsToReader)
            return NotFound();

        await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ImportFailureDismissals (Owner, Isbn, ImportId, Position)
            VALUES ({owner}, {request.Isbn}, {request.ImportId}, {request.Position})
            ON CONFLICT (Owner, Isbn) DO UPDATE SET ImportId = excluded.ImportId, Position = excluded.Position
            """, token);
        return NoContent();
    }

    private sealed record IsbnFailureSummaryRow(Guid ImportId, Guid BatchId, int Position, string Isbn,
        DateTime LastAttemptAtUtc, int FailureCount, string Reason, bool Retrying, int Total);

    [HttpGet("{id:guid}/failures")]
    public async Task<ActionResult<PaginatedResult<BatchIsbnFailure>>> FailuresAsync(Guid id, int? page, int? size,
        [FromServices] BibliothecaDbContext database, CancellationToken cancellationToken)
    {
        if (BookPage.From(page, size) is not { } pagination)
            return BadRequest("Page must be non-negative and size must be between 1 and 100.");

        var owner = User.GetUsername();
        var total = await database.BookImports.Where(import => import.Owner == owner && (import.BatchId ?? import.Id) == id)
            .GroupBy(import => import.Owner).Select(group => (int?)group.Sum(import => import.IsbnFailurePositions.Length))
            .SingleOrDefaultAsync(cancellationToken);
        if (total is null)
            return NotFound();

        // Positions index the original ISBN array. Reasons use the ordinal within the failure array.
        var items = await database.Database.SqlQuery<BatchIsbnFailure>($"""
            SELECT i.Id AS ImportId, f.value AS Position,
                   json_extract(i.Isbns, '$[' || f.value || ']') AS Isbn,
                   json_extract(i.IsbnFailureReasons, '$[' || f.key || ']') AS Reason
            FROM BookImports AS i, json_each(i.IsbnFailurePositions) AS f
            WHERE i.Owner = {owner} AND coalesce(i.BatchId, i.Id) = {id}
            ORDER BY i.CreatedAtUtc, i.Id, f.key
            LIMIT {pagination.Size} OFFSET {pagination.Offset}
            """).ToArrayAsync(cancellationToken);
        return Ok(new PaginatedResult<BatchIsbnFailure> { Page = pagination.Index, Total = total.Value, Items = items });
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<BookImportStatus>> GetAsync(
        Guid id, [FromServices] BibliothecaDbContext database, CancellationToken cancellationToken)
    {
        var owner = User.GetUsername();
        var import = await database.BookImports.AsNoTracking().FirstOrDefaultAsync(
            import => import.Id == id && import.Owner == owner, cancellationToken);
        return import is null ? NotFound() : Ok(BookImportStatus.From(import));
    }

    /// <summary>Queues failed ISBNs from an import or a scan batch on its original shelf.</summary>
    [HttpPost("{id:guid}/retry")]
    [ProducesResponseType<BookImportStatus>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RetryAsync(
        Guid id, RetryImportRequest request, [FromServices] BibliothecaDbContext database,
        [FromServices] BookImportQueue queue, CancellationToken cancellationToken)
    {
        var owner = User.GetUsername();
        var owned = database.BookImports.Where(import => import.Owner == owner && (import.BatchId ?? import.Id) == id);
        var batch = await owned.OrderBy(import => import.CreatedAtUtc).ThenBy(import => import.Id)
            .Select(import => new { import.ShelfId, import.InitialReadingStatus }).FirstOrDefaultAsync(cancellationToken);
        if (batch == null)
            return NotFound();

        var failedImports = owned.Where(import => import.IsbnFailurePositions.Length > 0);
        if (request.Items != null)
        {
            if (request.Items.Any(item => item == null))
                return BadRequest("Select a failed item and enter a valid ISBN.");
            var ids = request.Items.Select(item => item.ImportId).Distinct().ToArray();
            failedImports = failedImports.Where(import => ids.Contains(import.Id));
        }
        var imports = await failedImports.OrderBy(import => import.CreatedAtUtc).ThenBy(import => import.Id)
            .Select(import => new { import.Id, import.IsbnFailurePositions, import.Isbns })
            .ToArrayAsync(cancellationToken);

        var failures = imports.SelectMany(import => import.IsbnFailurePositions
            .Select(position => KeyValuePair.Create((import.Id, position), import.Isbns[position])))
            .ToDictionary();
        var requested = request.Items ?? failures.Select(failure =>
            new IsbnCorrection(failure.Key.Id, failure.Key.position, failure.Value)).ToArray();
        if (requested.DistinctBy(item => (item.ImportId, item.Position)).Count() != requested.Length)
            return BadRequest("Select each failed item only once.");
        var corrected = new List<IsbnRetrySource>();
        var retryIds = imports.Select(import => import.Id).ToArray();
        var priorLinks = await database.ImportRetryLinks.AsNoTracking()
            .Where(link => retryIds.Contains(link.RetryImportId))
            .ToArrayAsync(cancellationToken);
        foreach (var item in requested)
        {
            if (!failures.ContainsKey((item.ImportId, item.Position)) ||
                (request.Items is not null && EditionIsbn.Normalize(item.Isbn) is null))
                return Problem(statusCode: StatusCodes.Status400BadRequest,
                    detail: "Select a failed item and enter a valid ISBN.");

            var isbn = EditionIsbn.Normalize(item.Isbn) ?? item.Isbn;
            var origins = priorLinks.Where(link => link.RetryImportId == item.ImportId && link.RetryPosition == item.Position)
                .Select(link => new IsbnRetrySource(link.SourceImportId, link.SourcePosition, isbn)).ToArray();
            if (origins.Length == 0) corrected.Add(new(item.ImportId, item.Position, isbn));
            else corrected.AddRange(origins);
        }

        return await queue.SubmitAsync(owner, corrected.Select(item => item.Isbn).Distinct().ToArray(),
            cancellationToken, batch.ShelfId, retrySources: corrected.DistinctBy(item => (item.ImportId, item.Position)).ToArray(),
            initialReadingStatus: batch.InitialReadingStatus);
    }
}

/// <summary>Identifies a failed ISBN within an import and supplies its correction.</summary>
public sealed record IsbnCorrection(Guid ImportId, int Position, string Isbn);

/// <summary>Retry all ISBN failures, or only the specified ones with corrections.</summary>
public sealed record RetryImportRequest(IsbnCorrection[]? Items);

public sealed record ImportBatchSummary(Guid Id, DateTime CreatedAtUtc, int? ShelfId, int Total, int Succeeded,
    int Pending, int Failed, int IsbnFailureCount, string Status);

public sealed record BatchIsbnFailure(Guid ImportId, int Position, string Isbn, string Reason);


public sealed record ImportFailurePage(int Page, int Total, int BatchCount, ImportFailureItem[] Items);

public sealed record ImportFailureItem(Guid ImportId, Guid BatchId, int Position, DateTime CreatedAtUtc,
    string? ShelfName, string Isbn, string Reason, bool Retrying, int RepeatedInBatches, int BatchFailureCount);


public sealed record IsbnFailureSummary(Guid ImportId, Guid BatchId, int Position, string Isbn,
    DateTime LastAttemptAtUtc, int FailureCount, string Reason, bool Retrying);

public sealed record DiscardIsbnFailure(string Isbn, Guid ImportId, int Position);
