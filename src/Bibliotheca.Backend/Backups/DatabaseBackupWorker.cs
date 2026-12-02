namespace Bibliotheca.Backend.Backups;

internal sealed class DatabaseBackupWorker(DatabaseBackupStore backups) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await backups.RunAsync(scheduled: true, stoppingToken); }
            catch (Exception exception) when (DatabaseBackupStore.IsStorageFailure(exception))
            {
                // The store reported the failure. Retry on the next tick.
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
