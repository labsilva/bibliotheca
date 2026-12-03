using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using OpenIddict.Abstractions;

namespace Bibliotheca.Backend.Hubs;

public sealed class BibliothecaHub(BookImportConnections connections) : Hub
{
    public const string BookImported = "BookImported";

    public override Task OnConnectedAsync()
    {
        if (Context.UserIdentifier is { } owner &&
            Context.User?.GetAuthorizationId() is { } authorizationId &&
            Context.User.GetTokenId() is { } tokenId)
        {
            connections.Add(new(Context.ConnectionId, owner, authorizationId, tokenId));
        }
        else
        {
            Context.Abort();
        }
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

public sealed class BookImportConnections
{
    private readonly ConcurrentDictionary<string, BookImportConnection> active = new(StringComparer.Ordinal);

    internal void Add(BookImportConnection connection) => active[connection.Id] = connection;
    internal void Remove(string id) => active.TryRemove(id, out _);
    internal BookImportConnection[] ForOwner(string owner) =>
        active.Values.Where(connection => connection.Owner == owner).ToArray();
}

internal sealed record BookImportConnection(string Id, string Owner, string AuthorizationId, string TokenId);
