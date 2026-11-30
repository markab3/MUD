using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// Seed maps (creator or admin).
public interface ISeedMapClient
{
    // Seed maps (creator or admin; specs/ADMIN_API.md "Seed maps"). Same exceptions as the room calls. List takes an optional area (null or empty =
    // all) and carries no yaml. Get returns null for an unknown name and carries the yaml and the keys of the generated rooms. Create, update and delete
    // answer in the reply's result (Ok, NoChange, Invalid, NotFound, AlreadyExists, Refused, AuditFailed, Failed); Invalid carries the generator's
    // messages verbatim. Validate is read-only. RegenerateMap regenerates every generated room of the map (dryRun reports without writing).
    Task<IReadOnlyList<SeedMapRecord>> ListSeedMapsAsync(string token, string? area = null, CancellationToken cancellation = default);

    Task<GetSeedMapReply?> GetSeedMapAsync(string token, string name, CancellationToken cancellation = default);

    Task<SeedMapEditReply> CreateSeedMapAsync(string token, string name, string yaml, CancellationToken cancellation = default);

    Task<SeedMapEditReply> UpdateSeedMapAsync(string token, string name, string yaml, CancellationToken cancellation = default);

    Task<SeedMapEditReply> DeleteSeedMapAsync(string token, string name, CancellationToken cancellation = default);

    Task<ValidateSeedMapReply> ValidateSeedMapAsync(string token, string? name, string? area, string yaml, CancellationToken cancellation = default);

    Task<GenerationReply> RegenerateMapAsync(string token, string map, bool dryRun, CancellationToken cancellation = default);
}

public sealed class GrpcSeedMapClient : GrpcCoreClient, ISeedMapClient
{
    public GrpcSeedMapClient(Admin.AdminClient client) : base(client) { }

    public async Task<IReadOnlyList<SeedMapRecord>> ListSeedMapsAsync(string token, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListSeedMapsAsync(new ListSeedMapsRequest { Token = token ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).SeedMaps.ToList();

    public async Task<GetSeedMapReply?> GetSeedMapAsync(string token, string name, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetSeedMapAsync(new SeedMapNameRequest { Token = token ?? string.Empty, Name = name ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply : null;
    }

    public Task<SeedMapEditReply> CreateSeedMapAsync(string token, string name, string yaml, CancellationToken cancellation = default) =>
        Call(() => _client.CreateSeedMapAsync(new SaveSeedMapRequest { Token = token ?? string.Empty, Name = name ?? string.Empty, Yaml = yaml ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<SeedMapEditReply> UpdateSeedMapAsync(string token, string name, string yaml, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateSeedMapAsync(new SaveSeedMapRequest { Token = token ?? string.Empty, Name = name ?? string.Empty, Yaml = yaml ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<SeedMapEditReply> DeleteSeedMapAsync(string token, string name, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteSeedMapAsync(new SeedMapNameRequest { Token = token ?? string.Empty, Name = name ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<ValidateSeedMapReply> ValidateSeedMapAsync(string token, string? name, string? area, string yaml, CancellationToken cancellation = default) =>
        Call(() => _client.ValidateSeedMapAsync(new ValidateSeedMapRequest { Token = token ?? string.Empty, Name = name ?? string.Empty, Area = area ?? string.Empty, Yaml = yaml ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<GenerationReply> RegenerateMapAsync(string token, string map, bool dryRun, CancellationToken cancellation = default) =>
        Call(() => _client.RegenerateMapAsync(new RegenerateMapRequest { Token = token ?? string.Empty, Map = map ?? string.Empty, DryRun = dryRun }, deadline: Deadline(), cancellationToken: cancellation));
}
