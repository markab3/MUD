using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// Players (creator or admin).
public interface IPlayerClient
{
    // Players (creator or admin). Core applies the rules, audits every changed field and updates the live player; edits are last
    // write wins (D30). Same exceptions as the room calls. The reply never carries a password.
    Task<ListPlayersReply> ListPlayersAsync(string token, string nameFilter, bool descending, int page, int pageSize, CancellationToken cancellation = default);

    // Null when no player has this name key.
    Task<PlayerDetail?> GetPlayerAsync(string token, string nameKey, CancellationToken cancellation = default);

    Task<UpdatePlayerReply> UpdatePlayerAsync(string token, UpdatePlayerRequest request, CancellationToken cancellation = default);
}

public sealed class GrpcPlayerClient : GrpcCoreClient, IPlayerClient
{
    public GrpcPlayerClient(Admin.AdminClient client) : base(client) { }

    public Task<ListPlayersReply> ListPlayersAsync(string token, string nameFilter, bool descending, int page, int pageSize, CancellationToken cancellation = default) =>
        Call(() => _client.ListPlayersAsync(
            new ListPlayersRequest { Token = token ?? string.Empty, NameFilter = nameFilter ?? string.Empty, Descending = descending, Page = page, PageSize = pageSize },
            deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public async Task<PlayerDetail?> GetPlayerAsync(string token, string nameKey, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetPlayerAsync(new GetPlayerRequest { Token = token ?? string.Empty, NameKey = nameKey ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
        return reply.Found ? reply.Player : null;
    }

    public Task<UpdatePlayerReply> UpdatePlayerAsync(string token, UpdatePlayerRequest request, CancellationToken cancellation = default)
    {
        request.Token = token ?? string.Empty;
        return Call(() => _client.UpdatePlayerAsync(request, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
    }
}
