using Bibliotheca.Backend.Authorization;
using Bibliotheca.Backend.Backups;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Bibliotheca.Backend.Controllers;

[ApiController]
[Route("api/admin/backups")]
[Authorize(Policy = CataloguePolicies.Administrator)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DatabaseBackupsController(DatabaseBackupStore backups) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<DatabaseBackupStatus>> Get(CancellationToken token)
    {
        try { return await backups.ReadAsync(token); }
        catch (Exception exception) when (DatabaseBackupStore.IsStorageFailure(exception))
        {
            return Problem(title: "The backup directory is temporarily unavailable.", statusCode: 503);
        }
    }

    [HttpPut("settings")]
    public async Task<IActionResult> Save(BackupSettings settings, CancellationToken token)
    {
        try
        {
            await backups.SaveSettingsAsync(settings, token);
            return NoContent();
        }
        catch (Exception exception) when (DatabaseBackupStore.IsStorageFailure(exception))
        {
            return Problem(title: "Backup settings could not be saved.", statusCode: 503);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<ActionResult<DatabaseBackup>> Run(CancellationToken token)
    {
        try
        {
            var backup = await backups.RunAsync(scheduled: false, token);
            if (backup is null) return Problem(title: "Another backup operation is running.", statusCode: 409);
            return Ok(backup);
        }
        catch (Exception exception) when (DatabaseBackupStore.IsStorageFailure(exception))
        {
            return Problem(title: "The database backup failed. Check the backend logs for details.", statusCode: 503);
        }
    }
}
