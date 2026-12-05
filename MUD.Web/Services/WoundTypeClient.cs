using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// The wound library (creator or admin).
public interface IWoundTypeClient
{
    // Wound types (creator or admin; specs/ADMIN_API.md "Wound types"). Same exceptions as the room calls. List is ordered by id. Get returns null for
    // an unknown id. Create, update and delete answer in the reply's result (Ok, NoChange, Invalid, NotFound, AlreadyExists, Refused, AuditFailed,
    // Failed). The id never changes; core owns the version.
    Task<IReadOnlyList<WoundTypeRecord>> ListWoundTypesAsync(string token, CancellationToken cancellation = default);

    Task<WoundTypeRecord?> GetWoundTypeAsync(string token, string id, CancellationToken cancellation = default);

    Task<WoundTypeEditReply> CreateWoundTypeAsync(string token, WoundTypeRecord woundType, CancellationToken cancellation = default);

    Task<WoundTypeEditReply> UpdateWoundTypeAsync(string token, WoundTypeRecord woundType, CancellationToken cancellation = default);

    Task<WoundTypeEditReply> DeleteWoundTypeAsync(string token, string id, CancellationToken cancellation = default);
}

public sealed class GrpcWoundTypeClient : GrpcCoreClient, IWoundTypeClient
{
    public GrpcWoundTypeClient(Admin.AdminClient client) : base(client) { }

    public async Task<IReadOnlyList<WoundTypeRecord>> ListWoundTypesAsync(string token, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListWoundTypesAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).WoundTypes.ToList();

    public async Task<WoundTypeRecord?> GetWoundTypeAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetWoundTypeAsync(new WoundTypeIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.WoundType : null;
    }

    public Task<WoundTypeEditReply> CreateWoundTypeAsync(string token, WoundTypeRecord woundType, CancellationToken cancellation = default) =>
        Call(() => _client.CreateWoundTypeAsync(new SaveWoundTypeRequest { Token = token ?? string.Empty, WoundType = woundType }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<WoundTypeEditReply> UpdateWoundTypeAsync(string token, WoundTypeRecord woundType, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateWoundTypeAsync(new SaveWoundTypeRequest { Token = token ?? string.Empty, WoundType = woundType }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<WoundTypeEditReply> DeleteWoundTypeAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteWoundTypeAsync(new WoundTypeIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
}
