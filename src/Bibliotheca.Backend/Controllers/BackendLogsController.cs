using Bibliotheca.Backend.Authorization;
using Bibliotheca.Backend.Logging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Bibliotheca.Backend.Controllers;

[ApiController]
[Route("api/admin/logs")]
[Authorize(Policy = CataloguePolicies.Administrator)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class BackendLogsController(BackendLogStore logs) : ControllerBase
{
    [HttpGet]
    public ActionResult<BackendLogPage> Get(string? before, string? level, string? search, int limit = 50,
        CancellationToken cancellationToken = default, string? after = null)
    {
        if (limit is < 1 or > 100 || before is { Length: > 64 } || after is { Length: > 64 } ||
            after is not null && (before is not null || !BackendLogStore.IsValidLiveCursor(after)) ||
            before is not null && !BackendLogStore.IsValidCursor(before) || search is { Length: > 200 } ||
            level is not (null or "Info" or "Warn" or "Error" or "Fatal"))
            return BadRequest(new ProblemDetails { Title = "Invalid log filters or page limit." });
        try
        {
            return after is null
                ? logs.Read(before, level, search, limit, cancellationToken)
                : logs.ReadAfter(after, level, search, limit, cancellationToken);
        }
        catch (Exception exception) when (BackendLogStore.IsStorageFailure(exception))
        {
            return Problem(title: "The log files are temporarily unavailable.", statusCode: 503);
        }
    }
}
