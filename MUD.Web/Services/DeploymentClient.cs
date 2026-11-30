using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// The deployment status and the Update page (Update Core / Update Website, abort, branch); admin except the read-only deployment status.
public interface IDeploymentClient
{
    // Update page (admin only; specs/DEPLOYMENT.md "Updating from the website"). Nothing here names a path, command or ref: core takes them from its
    // own configuration. Both answer Refused with a fixed message when updating is not configured on the host. Same exceptions as the room calls;
    // while core restarts during an update these throw CoreUnavailableException.
    Task<UpdateStatusReply> GetUpdateStatusAsync(string token, CancellationToken cancellation = default);

    // Deployment status (creator or admin, read-only; specs/ADMIN_API.md "Deployment status"): what runs, what is deployed and what the branch holds.
    Task<DeploymentStatusReply> GetDeploymentStatusAsync(string token, CancellationToken cancellation = default);

    // Update Core / Update Website (admin only). The request carries the component and nothing else; the branch is core's. A countdown can be aborted
    // (AbortUpdateAsync) and the branch changed (SetUpdateBranchAsync, which builds and restarts nothing). Same exceptions as the room calls.
    Task<StartUpdateReply> StartUpdateAsync(string token, UpdateComponent component, CancellationToken cancellation = default);

    Task<AbortUpdateReply> AbortUpdateAsync(string token, CancellationToken cancellation = default);

    Task<SetUpdateBranchReply> SetUpdateBranchAsync(string token, string branch, CancellationToken cancellation = default);
}

public sealed class GrpcDeploymentClient : GrpcCoreClient, IDeploymentClient
{
    public GrpcDeploymentClient(Admin.AdminClient client) : base(client) { }

    public Task<DeploymentStatusReply> GetDeploymentStatusAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.GetDeploymentStatusAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public Task<UpdateStatusReply> GetUpdateStatusAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.GetUpdateStatusAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    // The request carries the token only: no field can name a path, command or ref.
    public Task<StartUpdateReply> StartUpdateAsync(string token, UpdateComponent component, CancellationToken cancellation = default) =>
        Call(() => _client.StartUpdateAsync(new StartUpdateRequest { Token = token ?? string.Empty, Component = component }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public Task<AbortUpdateReply> AbortUpdateAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.AbortUpdateAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    // Core asks the remote whether the branch exists (up to 15 s), so this call gets a longer deadline.
    public Task<SetUpdateBranchReply> SetUpdateBranchAsync(string token, string branch, CancellationToken cancellation = default) =>
        Call(() => _client.SetUpdateBranchAsync(new SetUpdateBranchRequest { Token = token ?? string.Empty, Branch = branch ?? string.Empty }, deadline: DateTime.UtcNow + TimeSpan.FromSeconds(30), cancellationToken: cancellation));
}
