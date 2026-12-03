using Bibliotheca.Backend.Hubs;
using Bibliotheca.Backend.Jobs;
using Microsoft.AspNetCore.SignalR;
using OpenIddict.Abstractions;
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
        var grants = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        foreach (var connection in recipients)
        {
            var grant = await grants.FindByIdAsync(connection.AuthorizationId, cancellationToken);
            var token = await tokens.FindByIdAsync(connection.TokenId, cancellationToken);
            if (grant is null || token is null ||
                !await grants.HasStatusAsync(grant, Statuses.Valid, cancellationToken) ||
                !await tokens.HasStatusAsync(token, Statuses.Valid, cancellationToken) ||
                await tokens.GetExpirationDateAsync(token, cancellationToken) <= DateTimeOffset.UtcNow)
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
