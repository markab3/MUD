using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// The terrain library: terrain types, fragments, feature templates, neighbor phrases and the legend colours.
public interface ITerrainLibraryClient
{
    // Legend colours by map and terrain, for the map view only. Empty when there are none.
    Task<IReadOnlyList<TerrainColor>> ListTerrainColorsAsync(string token, CancellationToken cancellation = default);

    // Terrain library (creator or admin; specs/TERRAIN_GENERATORS.md section 6). Same exceptions as the room calls. Get returns null when
    // no entity has the id. Create/update/delete answer in the reply's result (Ok, NoChange, Invalid, NotFound, AlreadyExists, Refused,
    // AuditFailed, Failed). Every entity is scoped to exactly one terrain type (terrain). The list calls take optional terrain and area filters
    // (null or empty = all). A feature template's version is set by core.
    Task<IReadOnlyList<FragmentRecord>> ListFragmentsAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default);

    Task<FragmentRecord?> GetFragmentAsync(string token, string id, CancellationToken cancellation = default);

    Task<LibraryEditReply> CreateFragmentAsync(string token, FragmentRecord fragment, CancellationToken cancellation = default);

    Task<LibraryEditReply> UpdateFragmentAsync(string token, FragmentRecord fragment, CancellationToken cancellation = default);

    Task<LibraryEditReply> DeleteFragmentAsync(string token, string id, CancellationToken cancellation = default);

    Task<IReadOnlyList<FeatureTemplateRecord>> ListFeatureTemplatesAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default);

    Task<FeatureTemplateRecord?> GetFeatureTemplateAsync(string token, string id, CancellationToken cancellation = default);

    Task<LibraryEditReply> CreateFeatureTemplateAsync(string token, FeatureTemplateRecord template, CancellationToken cancellation = default);

    Task<LibraryEditReply> UpdateFeatureTemplateAsync(string token, FeatureTemplateRecord template, CancellationToken cancellation = default);

    Task<LibraryEditReply> DeleteFeatureTemplateAsync(string token, string id, CancellationToken cancellation = default);

    Task<IReadOnlyList<NeighborPhraseRecord>> ListNeighborPhrasesAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default);

    Task<NeighborPhraseRecord?> GetNeighborPhraseAsync(string token, string id, CancellationToken cancellation = default);

    Task<LibraryEditReply> CreateNeighborPhraseAsync(string token, NeighborPhraseRecord phrase, CancellationToken cancellation = default);

    Task<LibraryEditReply> UpdateNeighborPhraseAsync(string token, NeighborPhraseRecord phrase, CancellationToken cancellation = default);

    Task<LibraryEditReply> DeleteNeighborPhraseAsync(string token, string id, CancellationToken cancellation = default);

    // Terrain types (creator or admin; specs/ADMIN_API.md "Terrain types"). Same exceptions as the room calls. List takes an optional area
    // (null or empty = all). Get returns null for an unknown id. Create, update and delete answer in the reply's result (Ok, NoChange, Invalid,
    // NotFound, AlreadyExists, Refused, AuditFailed, Failed). Delete is Refused while library entries still use the terrain type (the message
    // names the counts). The id (<area>.<local>) never changes; update changes name and description only.
    Task<IReadOnlyList<TerrainTypeRecord>> ListTerrainTypesAsync(string token, string? area = null, CancellationToken cancellation = default);

    Task<TerrainTypeRecord?> GetTerrainTypeAsync(string token, string id, CancellationToken cancellation = default);

    Task<TerrainTypeEditReply> CreateTerrainTypeAsync(string token, TerrainTypeRecord terrainType, CancellationToken cancellation = default);

    Task<TerrainTypeEditReply> UpdateTerrainTypeAsync(string token, TerrainTypeRecord terrainType, CancellationToken cancellation = default);

    Task<TerrainTypeEditReply> DeleteTerrainTypeAsync(string token, string id, CancellationToken cancellation = default);
}

public sealed class GrpcTerrainLibraryClient : GrpcCoreClient, ITerrainLibraryClient
{
    public GrpcTerrainLibraryClient(Admin.AdminClient client) : base(client) { }

    public async Task<IReadOnlyList<TerrainColor>> ListTerrainColorsAsync(string token, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListTerrainColorsAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Colors.ToList();

    public async Task<IReadOnlyList<FragmentRecord>> ListFragmentsAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListFragmentsAsync(new ListLibraryRequest { Token = token ?? string.Empty, Terrain = terrain ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Fragments.ToList();

    public async Task<FragmentRecord?> GetFragmentAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetFragmentAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Fragment : null;
    }

    public Task<LibraryEditReply> CreateFragmentAsync(string token, FragmentRecord fragment, CancellationToken cancellation = default) =>
        Call(() => _client.CreateFragmentAsync(new SaveFragmentRequest { Token = token ?? string.Empty, Fragment = fragment }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> UpdateFragmentAsync(string token, FragmentRecord fragment, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateFragmentAsync(new SaveFragmentRequest { Token = token ?? string.Empty, Fragment = fragment }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> DeleteFragmentAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteFragmentAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public async Task<IReadOnlyList<FeatureTemplateRecord>> ListFeatureTemplatesAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListFeatureTemplatesAsync(new ListLibraryRequest { Token = token ?? string.Empty, Terrain = terrain ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Templates.ToList();

    public async Task<FeatureTemplateRecord?> GetFeatureTemplateAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetFeatureTemplateAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Template : null;
    }

    public Task<LibraryEditReply> CreateFeatureTemplateAsync(string token, FeatureTemplateRecord template, CancellationToken cancellation = default) =>
        Call(() => _client.CreateFeatureTemplateAsync(new SaveFeatureTemplateRequest { Token = token ?? string.Empty, Template = template }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> UpdateFeatureTemplateAsync(string token, FeatureTemplateRecord template, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateFeatureTemplateAsync(new SaveFeatureTemplateRequest { Token = token ?? string.Empty, Template = template }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> DeleteFeatureTemplateAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteFeatureTemplateAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public async Task<IReadOnlyList<NeighborPhraseRecord>> ListNeighborPhrasesAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListNeighborPhrasesAsync(new ListLibraryRequest { Token = token ?? string.Empty, Terrain = terrain ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Phrases.ToList();

    public async Task<NeighborPhraseRecord?> GetNeighborPhraseAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetNeighborPhraseAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Phrase : null;
    }

    public Task<LibraryEditReply> CreateNeighborPhraseAsync(string token, NeighborPhraseRecord phrase, CancellationToken cancellation = default) =>
        Call(() => _client.CreateNeighborPhraseAsync(new SaveNeighborPhraseRequest { Token = token ?? string.Empty, Phrase = phrase }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> UpdateNeighborPhraseAsync(string token, NeighborPhraseRecord phrase, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateNeighborPhraseAsync(new SaveNeighborPhraseRequest { Token = token ?? string.Empty, Phrase = phrase }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> DeleteNeighborPhraseAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteNeighborPhraseAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public async Task<IReadOnlyList<TerrainTypeRecord>> ListTerrainTypesAsync(string token, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListTerrainTypesAsync(new ListTerrainTypesRequest { Token = token ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).TerrainTypes.ToList();

    public async Task<TerrainTypeRecord?> GetTerrainTypeAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetTerrainTypeAsync(new TerrainTypeIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.TerrainType : null;
    }

    public Task<TerrainTypeEditReply> CreateTerrainTypeAsync(string token, TerrainTypeRecord terrainType, CancellationToken cancellation = default) =>
        Call(() => _client.CreateTerrainTypeAsync(new SaveTerrainTypeRequest { Token = token ?? string.Empty, TerrainType = terrainType }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<TerrainTypeEditReply> UpdateTerrainTypeAsync(string token, TerrainTypeRecord terrainType, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateTerrainTypeAsync(new SaveTerrainTypeRequest { Token = token ?? string.Empty, TerrainType = terrainType }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<TerrainTypeEditReply> DeleteTerrainTypeAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteTerrainTypeAsync(new TerrainTypeIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
}
