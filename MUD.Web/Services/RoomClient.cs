using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// Rooms and the area export (creator or admin).
public interface IRoomClient
{
    // Rooms (creator or admin). Core validates, audits and applies every edit; edits are last write wins (D30), so there is no revision.
    // Every room call throws CoreUnavailableException when core could not answer and CoreRefusedException when core refused the
    // token or the caller's current role.
    Task<IReadOnlyList<RoomDetail>> ListRoomsAsync(string token, CancellationToken cancellation = default);

    // Null when no room has this key.
    Task<RoomDetail?> GetRoomAsync(string token, string key, CancellationToken cancellation = default);

    Task<RoomEditReply> CreateRoomAsync(string token, RoomEditRequest request, CancellationToken cancellation = default);

    Task<RoomEditReply> UpdateRoomAsync(string token, RoomEditRequest request, CancellationToken cancellation = default);

    Task<RoomEditReply> DeleteRoomAsync(string token, string key, CancellationToken cancellation = default);

    Task<RoomEditReply> MoveRoomAsync(string token, string key, string newArea, string newLocalKey, CancellationToken cancellation = default);

    // One area as an area file (read-only, creator or admin). Found is false for an unknown or empty area; Errors holds the exporter's refusal (Yaml is then empty).
    Task<ExportAreaReply> ExportAreaAsync(string token, string area, CancellationToken cancellation = default);
}

public sealed class GrpcRoomClient : GrpcCoreClient, IRoomClient
{
    public GrpcRoomClient(Admin.AdminClient client) : base(client) { }

    public async Task<IReadOnlyList<RoomDetail>> ListRoomsAsync(string token, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.ListRoomsAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
        return reply.Rooms.ToList();
    }

    public async Task<RoomDetail?> GetRoomAsync(string token, string key, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetRoomAsync(new GetRoomRequest { Token = token ?? string.Empty, Key = key ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
        return reply.Found ? reply.Room : null;
    }

    public Task<RoomEditReply> CreateRoomAsync(string token, RoomEditRequest request, CancellationToken cancellation = default)
    {
        request.Token = token ?? string.Empty;
        return Call(() => _client.CreateRoomAsync(request, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
    }

    public Task<RoomEditReply> UpdateRoomAsync(string token, RoomEditRequest request, CancellationToken cancellation = default)
    {
        request.Token = token ?? string.Empty;
        return Call(() => _client.UpdateRoomAsync(request, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
    }

    public Task<RoomEditReply> DeleteRoomAsync(string token, string key, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteRoomAsync(new DeleteRoomRequest { Token = token ?? string.Empty, Key = key ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public Task<RoomEditReply> MoveRoomAsync(string token, string key, string newArea, string newLocalKey, CancellationToken cancellation = default) =>
        Call(() => _client.MoveRoomAsync(new MoveRoomRequest { Token = token ?? string.Empty, Key = key ?? string.Empty, NewArea = newArea ?? string.Empty, NewLocalKey = newLocalKey ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public Task<ExportAreaReply> ExportAreaAsync(string token, string area, CancellationToken cancellation = default) =>
        Call(() => _client.ExportAreaAsync(new ExportAreaRequest { Token = token ?? string.Empty, Area = area ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
}
