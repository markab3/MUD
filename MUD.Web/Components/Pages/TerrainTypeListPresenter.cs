using MUD.Contracts;
using MUD.Web.Services;

using MUD.Web.Components.Shared;
namespace MUD.Web.Components.Pages;

// The terrain types of one area (/creator/terrain-types?area=<prefix>): a list with the counts of fragments, feature templates and neighbour
// phrases of each type. Read-only here; a row opens the terrain page (where the type's own sections are edited) and New opens that page with
// its "New terrain type" section open. Free of the renderer. A count that could not be loaded is null (shown as "?").
public sealed class TerrainTypeListPresenter
{
    public sealed record Row(TerrainTypeRecord Type, int? Fragments, int? Features, int? Phrases)
    {
        public string OpenUrl => WebRoutes.TerrainFor(Type.Area, Type.Id);
    }

    private readonly IAreaClient _areaClient;
    private readonly ITerrainLibraryClient _terrainLibraryClient;
    private readonly string _token;

    public TerrainTypeListPresenter(IAreaClient areaClient, ITerrainLibraryClient terrainLibraryClient, string token)
    {
        _areaClient = areaClient; _terrainLibraryClient = terrainLibraryClient;
        _token = token;
    }

    public AreaScope Scope { get; private set; } = new(null, null);
    public IReadOnlyList<Row> Rows { get; private set; } = Array.Empty<Row>();
    public string? Error { get; private set; }

    public string NewUrl => Scope.IsKnown ? WebRoutes.TerrainNewTypeFor(Scope.Area!.Id) : WebRoutes.Terrain;

    public async Task<bool> LoadAsync(string? area, CancellationToken cancellation = default)
    {
        Error = null;
        try
        {
            var areas = await _areaClient.ListAreasAsync(_token, cancellation);
            Scope = AreaScope.Resolve(areas, area);
            if (!Scope.IsKnown) { Rows = Array.Empty<Row>(); return true; }
            var id = Scope.Area!.Id;
            var types = (await _terrainLibraryClient.ListTerrainTypesAsync(_token, id, cancellation)).Where(t => t.Area == id).OrderBy(t => t.Id, StringComparer.Ordinal).ToList();
            var fragments = await CountsAsync(async () => (await _terrainLibraryClient.ListFragmentsAsync(_token, null, id, cancellation)).Select(f => f.Terrain));
            var features = await CountsAsync(async () => (await _terrainLibraryClient.ListFeatureTemplatesAsync(_token, null, id, cancellation)).Select(f => f.Terrain));
            var phrases = await CountsAsync(async () => (await _terrainLibraryClient.ListNeighborPhrasesAsync(_token, null, id, cancellation)).Select(f => f.Terrain));
            Rows = types.Select(t => new Row(t, Of(fragments, t.Id), Of(features, t.Id), Of(phrases, t.Id))).ToList();
            return true;
        }
        catch (CoreUnavailableException) { Error = TerrainLibrary.UnavailableError; }
        catch (CoreRefusedException) { Error = TerrainLibrary.ForbiddenError; }
        catch (Exception) { Error = TerrainLibrary.FailedError; }
        Rows = Array.Empty<Row>();
        return false;
    }

    private static int? Of(Dictionary<string, int>? counts, string terrain) => counts == null ? null : counts.TryGetValue(terrain, out var n) ? n : 0;

    private static async Task<Dictionary<string, int>?> CountsAsync(Func<Task<IEnumerable<string>>> load)
    {
        try { return (await load()).GroupBy(t => t, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal); }
        catch (Exception) { return null; }
    }
}
