using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// The Claude usage history (admin only, read-only; specs/ADMIN_API.md "Claude usage"). The website asks core, core reads the log file; the website never sees a file or a login.
public interface IUsageClient
{
    // Same exceptions as the room calls: CoreRefusedException (not an admin, or the session ended), CoreUnavailableException (core did not answer).
    Task<ClaudeUsageReply> GetClaudeUsageAsync(string token, UsageRange range, CancellationToken cancellation = default);
}

public sealed class GrpcUsageClient : GrpcCoreClient, IUsageClient
{
    public GrpcUsageClient(Admin.AdminClient client) : base(client) { }

    public Task<ClaudeUsageReply> GetClaudeUsageAsync(string token, UsageRange range, CancellationToken cancellation = default) =>
        Call(() => _client.GetClaudeUsageAsync(new GetClaudeUsageRequest { Token = token ?? string.Empty, Range = range }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
}
