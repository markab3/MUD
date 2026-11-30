using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's terrain library calls: terrain types, fragments, feature templates, neighbor phrases and the legend colours.
public class FakeTerrainLibraryClient : ITerrainLibraryClient
{
    public bool Unavailable { get; set; }
    public List<TerrainColor> TerrainColors { get; } = new();
    public bool ColorsUnavailable { get; set; }
    public int ColorCalls { get; set; }

    public AdminResult TerrainTypeResult { get; set; } = AdminResult.Ok;
    public string TerrainTypeMessage { get; set; } = string.Empty;
    public List<FieldError> TerrainTypeErrors { get; } = new();
    public bool RefuseTerrainTypeCalls { get; set; }
    public List<string> TerrainTypeTokens { get; } = new();
    public List<string> TerrainTypeCalls { get; } = new();
    public Dictionary<string, TerrainTypeRecord> TerrainTypes { get; } = new();

    public FakeTerrainLibraryClient AddTerrainType(string id, string name = "", string description = "")
    {
        TerrainTypes[id] = new TerrainTypeRecord { Id = id, Area = id.Substring(0, id.LastIndexOf('.')), Name = string.IsNullOrEmpty(name) ? id : name, Description = description };
        return this;
    }

    // The optional terrain and area filters of the library list calls (the area of a terrain id is the part before the last '.').
    private static bool ScopeMatches(string entityTerrain, string? terrain, string? area) =>
        (string.IsNullOrEmpty(terrain) || entityTerrain == terrain)
        && (string.IsNullOrEmpty(area) || (entityTerrain.Contains('.') && entityTerrain.Substring(0, entityTerrain.LastIndexOf('.')) == area));

    private void CheckTerrainTypeCall(string token, string call)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        TerrainTypeTokens.Add(token);
        TerrainTypeCalls.Add(call);
        if (RefuseTerrainTypeCalls) { throw new CoreRefusedException(false); }
    }

    private TerrainTypeEditReply TerrainTypeReply()
    {
        var reply = new TerrainTypeEditReply { Result = TerrainTypeResult, Message = TerrainTypeMessage };
        reply.Errors.AddRange(TerrainTypeErrors);
        return reply;
    }

    public Task<IReadOnlyList<TerrainTypeRecord>> ListTerrainTypesAsync(string token, string? area = null, CancellationToken cancellation = default)
    {
        CheckTerrainTypeCall(token, "ListTerrainTypes");
        return Task.FromResult<IReadOnlyList<TerrainTypeRecord>>(TerrainTypes.Values.Where(t => string.IsNullOrEmpty(area) || t.Area == area).OrderBy(t => t.Id, StringComparer.Ordinal).ToList());
    }

    public Task<TerrainTypeRecord?> GetTerrainTypeAsync(string token, string id, CancellationToken cancellation = default)
    {
        CheckTerrainTypeCall(token, "GetTerrainType");
        return Task.FromResult(TerrainTypes.TryGetValue(id, out var t) ? t : null);
    }

    public Task<TerrainTypeEditReply> CreateTerrainTypeAsync(string token, TerrainTypeRecord terrainType, CancellationToken cancellation = default)
    {
        CheckTerrainTypeCall(token, "CreateTerrainType");
        var reply = TerrainTypeReply();
        if (reply.Result == AdminResult.Ok) { terrainType.Area = terrainType.Id.Substring(0, terrainType.Id.LastIndexOf('.')); TerrainTypes[terrainType.Id] = terrainType; reply.TerrainType = terrainType; }
        return Task.FromResult(reply);
    }

    public Task<TerrainTypeEditReply> UpdateTerrainTypeAsync(string token, TerrainTypeRecord terrainType, CancellationToken cancellation = default)
    {
        CheckTerrainTypeCall(token, "UpdateTerrainType");
        var reply = TerrainTypeReply();
        if (reply.Result == AdminResult.Ok) { TerrainTypes[terrainType.Id] = terrainType; reply.TerrainType = terrainType; }
        return Task.FromResult(reply);
    }

    public Task<TerrainTypeEditReply> DeleteTerrainTypeAsync(string token, string id, CancellationToken cancellation = default)
    {
        CheckTerrainTypeCall(token, "DeleteTerrainType:" + id);
        var reply = TerrainTypeReply();
        if (reply.Result == AdminResult.Ok) { TerrainTypes.Remove(id); }
        return Task.FromResult(reply);
    }

    public Task<IReadOnlyList<TerrainColor>> ListTerrainColorsAsync(string token, CancellationToken cancellation = default)
    {
        ColorCalls++;
        if (ColorsUnavailable) { throw new CoreUnavailableException(); }
        return Task.FromResult<IReadOnlyList<TerrainColor>>(TerrainColors.ToList());
    }

    public AdminResult LibraryResult { get; set; } = AdminResult.Ok;
    public string LibraryMessage { get; set; } = string.Empty;
    public bool RefuseLibraryCalls { get; set; }
    public bool RefuseBecauseSessionEndedForLibrary { get; set; }
    public List<string> LibraryTokens { get; } = new();
    public List<string> LibraryCalls { get; } = new();
    public Dictionary<string, FragmentRecord> Fragments { get; } = new();
    public Dictionary<string, FeatureTemplateRecord> FeatureTemplates { get; } = new();
    public Dictionary<string, NeighborPhraseRecord> NeighborPhrases { get; } = new();

    private void CheckLibraryCall(string token, string call)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        LibraryTokens.Add(token);
        LibraryCalls.Add(call);
        if (RefuseLibraryCalls) { throw new CoreRefusedException(RefuseBecauseSessionEndedForLibrary); }
    }

    private LibraryEditReply LibraryReply() => new() { Result = LibraryResult, Message = LibraryMessage };

    public Task<IReadOnlyList<FragmentRecord>> ListFragmentsAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "ListFragments");
        return Task.FromResult<IReadOnlyList<FragmentRecord>>(Fragments.Values.Where(f => ScopeMatches(f.Terrain, terrain, area)).OrderBy(f => f.Id, StringComparer.Ordinal).ToList());
    }

    public Task<FragmentRecord?> GetFragmentAsync(string token, string id, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "GetFragment");
        return Task.FromResult(Fragments.TryGetValue(id, out var f) ? f : null);
    }

    public Task<LibraryEditReply> CreateFragmentAsync(string token, FragmentRecord fragment, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "CreateFragment");
        var reply = LibraryReply();
        if (reply.Result == AdminResult.Ok) { Fragments[fragment.Id] = fragment; reply.Fragment = fragment; }
        return Task.FromResult(reply);
    }

    public Task<LibraryEditReply> UpdateFragmentAsync(string token, FragmentRecord fragment, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "UpdateFragment");
        var reply = LibraryReply();
        if (reply.Result == AdminResult.Ok) { Fragments[fragment.Id] = fragment; reply.Fragment = fragment; }
        return Task.FromResult(reply);
    }

    public Task<LibraryEditReply> DeleteFragmentAsync(string token, string id, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "DeleteFragment");
        var reply = LibraryReply();
        if (reply.Result == AdminResult.Ok) { Fragments.Remove(id); }
        return Task.FromResult(reply);
    }

    public Task<IReadOnlyList<FeatureTemplateRecord>> ListFeatureTemplatesAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "ListFeatureTemplates");
        return Task.FromResult<IReadOnlyList<FeatureTemplateRecord>>(FeatureTemplates.Values.Where(f => ScopeMatches(f.Terrain, terrain, area)).OrderBy(f => f.Id, StringComparer.Ordinal).ToList());
    }

    public Task<FeatureTemplateRecord?> GetFeatureTemplateAsync(string token, string id, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "GetFeatureTemplate");
        return Task.FromResult(FeatureTemplates.TryGetValue(id, out var f) ? f : null);
    }

    public Task<LibraryEditReply> CreateFeatureTemplateAsync(string token, FeatureTemplateRecord template, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "CreateFeatureTemplate");
        var reply = LibraryReply();
        if (reply.Result == AdminResult.Ok) { template.Version = 1; FeatureTemplates[template.Id] = template; reply.Template = template; }
        return Task.FromResult(reply);
    }

    public Task<LibraryEditReply> UpdateFeatureTemplateAsync(string token, FeatureTemplateRecord template, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "UpdateFeatureTemplate");
        var reply = LibraryReply();
        if (reply.Result == AdminResult.Ok)
        {
            // Like core: the client-sent version is ignored; a text change bumps the stored one.
            var stored = FeatureTemplates.TryGetValue(template.Id, out var s) ? s : null;
            template.Version = stored == null ? 1 : (stored.Short != template.Short || stored.Long != template.Long ? stored.Version + 1 : stored.Version);
            FeatureTemplates[template.Id] = template;
            reply.Template = template;
        }
        return Task.FromResult(reply);
    }

    public Task<LibraryEditReply> DeleteFeatureTemplateAsync(string token, string id, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "DeleteFeatureTemplate");
        var reply = LibraryReply();
        if (reply.Result == AdminResult.Ok) { FeatureTemplates.Remove(id); }
        return Task.FromResult(reply);
    }

    public Task<IReadOnlyList<NeighborPhraseRecord>> ListNeighborPhrasesAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "ListNeighborPhrases");
        return Task.FromResult<IReadOnlyList<NeighborPhraseRecord>>(NeighborPhrases.Values.Where(f => ScopeMatches(f.Terrain, terrain, area)).OrderBy(f => f.Id, StringComparer.Ordinal).ToList());
    }

    public Task<NeighborPhraseRecord?> GetNeighborPhraseAsync(string token, string id, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "GetNeighborPhrase");
        return Task.FromResult(NeighborPhrases.TryGetValue(id, out var f) ? f : null);
    }

    public Task<LibraryEditReply> CreateNeighborPhraseAsync(string token, NeighborPhraseRecord phrase, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "CreateNeighborPhrase");
        var reply = LibraryReply();
        if (reply.Result == AdminResult.Ok) { NeighborPhrases[phrase.Id] = phrase; reply.Phrase = phrase; }
        return Task.FromResult(reply);
    }

    public Task<LibraryEditReply> UpdateNeighborPhraseAsync(string token, NeighborPhraseRecord phrase, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "UpdateNeighborPhrase");
        var reply = LibraryReply();
        if (reply.Result == AdminResult.Ok) { NeighborPhrases[phrase.Id] = phrase; reply.Phrase = phrase; }
        return Task.FromResult(reply);
    }

    public Task<LibraryEditReply> DeleteNeighborPhraseAsync(string token, string id, CancellationToken cancellation = default)
    {
        CheckLibraryCall(token, "DeleteNeighborPhrase");
        var reply = LibraryReply();
        if (reply.Result == AdminResult.Ok) { NeighborPhrases.Remove(id); }
        return Task.FromResult(reply);
    }
}
