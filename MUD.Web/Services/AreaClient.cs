using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// Areas (creator or admin).
public interface IAreaClient
{
    // Areas (creator or admin; specs/ADMIN_API.md "Areas"). Same exceptions as the room calls. Get returns null for an unknown id. Create,
    // update and delete answer in the reply's result (Ok, NoChange, Invalid, NotFound, AlreadyExists, Refused, AuditFailed, Failed). Delete is
    // Refused while rooms still use the area (the message names the count). The id (prefix) never changes; update changes name and description only.
    Task<IReadOnlyList<AreaRecord>> ListAreasAsync(string token, CancellationToken cancellation = default);

    Task<AreaRecord?> GetAreaAsync(string token, string id, CancellationToken cancellation = default);

    Task<AreaEditReply> CreateAreaAsync(string token, AreaRecord area, CancellationToken cancellation = default);

    Task<AreaEditReply> UpdateAreaAsync(string token, AreaRecord area, CancellationToken cancellation = default);

    Task<AreaEditReply> DeleteAreaAsync(string token, string id, CancellationToken cancellation = default);
}

public sealed class GrpcAreaClient : GrpcCoreClient, IAreaClient
{
    public GrpcAreaClient(Admin.AdminClient client) : base(client) { }

    public async Task<IReadOnlyList<AreaRecord>> ListAreasAsync(string token, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListAreasAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Areas.ToList();

    public async Task<AreaRecord?> GetAreaAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetAreaAsync(new AreaIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Area : null;
    }

    public Task<AreaEditReply> CreateAreaAsync(string token, AreaRecord area, CancellationToken cancellation = default) =>
        Call(() => _client.CreateAreaAsync(new SaveAreaRequest { Token = token ?? string.Empty, Area = area }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<AreaEditReply> UpdateAreaAsync(string token, AreaRecord area, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateAreaAsync(new SaveAreaRequest { Token = token ?? string.Empty, Area = area }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<AreaEditReply> DeleteAreaAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteAreaAsync(new AreaIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
}
