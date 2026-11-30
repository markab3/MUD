using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// The behavior catalogue.
public interface IBehaviorClient
{
    // The behavior catalogue (creator or admin, read-only): core and module behaviors with their metadata, state and usage, plus stored behaviors nothing provides.
    Task<ListBehaviorsReply> ListBehaviorsAsync(string token, CancellationToken cancellation = default);
}

public sealed class GrpcBehaviorClient : GrpcCoreClient, IBehaviorClient
{
    public GrpcBehaviorClient(Admin.AdminClient client) : base(client) { }

    public Task<ListBehaviorsReply> ListBehaviorsAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.ListBehaviorsAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
}
