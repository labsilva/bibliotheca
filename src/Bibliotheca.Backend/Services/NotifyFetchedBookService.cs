using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Hubs;
using Bibliotheca.Backend.Jobs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Bibliotheca.Backend.Services;

public sealed class NotifyFetchedBookService(IHubContext<BibliothecaHub> hubContext, BookImportConnections connections,
    IServiceScopeFactory scopes)
{
    public async Task SendAsync(string owner, BookImportNotification notification, CancellationToken cancellationToken)
    {
        var recipients = connections.ForOwner(owner);
        if (recipients.Length == 0) return;

        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
        foreach (var connection in recipients)
        {
            // Read persistent state so a reset from a separate CLI process takes effect too.
            var now = DateTimeOffset.UtcNow;
            var tokenState = await database.Set<OpenIddictEntityFrameworkCoreToken>().AsNoTracking()
                .Where(token => token.Id == connection.TokenId && token.Status == Statuses.Valid &&
                    token.Authorization != null && token.Authorization.Id == connection.AuthorizationId &&
                    token.Authorization.Status == Statuses.Valid)
                .Select(token => new { token.ExpirationDate }).SingleOrDefaultAsync(cancellationToken);
            if (tokenState is null || tokenState.ExpirationDate <= now)
            {
                connections.Remove(connection.Id);
                continue;
            }

            await hubContext.Clients.Client(connection.Id)
                .SendAsync(BibliothecaHub.BookImported, notification, cancellationToken);
        }
    }
}

public sealed record BookImportNotification(
    string Isbn, bool Success, string? Title, int? BookId, BookImportStatus Import);
