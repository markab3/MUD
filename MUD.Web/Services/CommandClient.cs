using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// The command catalogue.
public interface ICommandClient
{
    // Every command the game has, by source (creator or admin, read-only): core first, then one group per module.
    Task<ListCommandsReply> ListCommandsAsync(string token, CancellationToken cancellation = default);
}

public sealed class GrpcCommandClient : GrpcCoreClient, ICommandClient
{
    public GrpcCommandClient(Admin.AdminClient client) : base(client) { }

    public Task<ListCommandsReply> ListCommandsAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.ListCommandsAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
}
