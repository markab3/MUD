using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// Regenerating and updating generated rooms (creator or admin).
public interface IGenerationClient
{
    // Generated rooms (creator or admin; specs/TERRAIN_GENERATORS.md sections 9 and 10). Regen replaces description, ALL features and properties
    // with the generator's output; update rewrites only template-referenced features whose template is newer. Same exceptions as the room calls.
    Task<GenerationReply> RegenerateRoomsAsync(string token, string key, CancellationToken cancellation = default);

    Task<GenerationReply> UpdateRoomsAsync(string token, string key, CancellationToken cancellation = default);
}

public sealed class GrpcGenerationClient : GrpcCoreClient, IGenerationClient
{
    public GrpcGenerationClient(Admin.AdminClient client) : base(client) { }

    public Task<GenerationReply> RegenerateRoomsAsync(string token, string key, CancellationToken cancellation = default) =>
        Call(() => _client.RegenerateRoomsAsync(new RegenerateRoomsRequest { Token = token ?? string.Empty, Keys = { key ?? string.Empty } }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<GenerationReply> UpdateRoomsAsync(string token, string key, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateRoomsAsync(new UpdateRoomsRequest { Token = token ?? string.Empty, Keys = { key ?? string.Empty } }, deadline: Deadline(), cancellationToken: cancellation));
}
