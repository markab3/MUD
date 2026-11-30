using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

public enum AreaOutcome { Ok, Failed }

// The areas page logic (/creator/areas): list, create, edit (name and description only) and delete. Free of HttpContext and IActionResult
// (WEB_BLAZOR.md 4.1). Everything goes through IAreaClient and the template, seed map and terrain clients; core enforces the role, validates every field and refuses a delete while
// rooms still use the area. The id (prefix) is typed only for a new area and can never change afterwards: renaming an area means moving
// its rooms, which this page does not do.
public sealed class AreaListPresenter
{
    public const string UnavailableError = "The game is not reachable right now. Please try again later.";
    public const string ForbiddenError = "You are not allowed to do that.";
    public const string FailedError = "The area request could not be completed. Please try again later.";
    public const string RefusedError = "The area list is not available on the game right now.";
    public const string AuditFailedError = "The change was not saved because it could not be recorded. Please try again later.";
    public const string GoneError = "That area does not exist.";
    public const string ExistsError = "An area with that prefix already exists.";
    public const string DeleteConfirm = "Delete this area? Rooms must be moved out of it first.";
    public const string Help = "An area is an organisational label for the back end; areas usually line up with regions of the game. "
        + "The prefix is the start of every room key in the area and cannot be changed once the area exists: renaming an area means moving its rooms, which is done on each room's page.";

    private readonly IAreaClient _areaClient;
    private readonly IItemTemplateClient _itemTemplateClient;
    private readonly INpcTemplateClient _npcTemplateClient;
    private readonly ISeedMapClient _seedMapClient;
    private readonly ITerrainLibraryClient _terrainLibraryClient;
    private readonly string _token;

    public AreaListPresenter(IAreaClient areaClient, IItemTemplateClient itemTemplateClient, INpcTemplateClient npcTemplateClient, ISeedMapClient seedMapClient, ITerrainLibraryClient terrainLibraryClient, string token)
    {
        _areaClient = areaClient; _itemTemplateClient = itemTemplateClient; _npcTemplateClient = npcTemplateClient; _seedMapClient = seedMapClient; _terrainLibraryClient = terrainLibraryClient;
        _token = token;
    }

    public IReadOnlyList<AreaRecord> Areas { get; private set; } = Array.Empty<AreaRecord>();
    public string? Error { get; private set; }
    public string? Notice { get; set; }



    public async Task<AreaOutcome> LoadAsync(CancellationToken cancellation = default)
    {
        Error = null;
        try
        {
            Areas = (await _areaClient.ListAreasAsync(_token, cancellation)).OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
            await LoadCountsAsync(cancellation);
            return AreaOutcome.Ok;
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        Areas = Array.Empty<AreaRecord>();
        return AreaOutcome.Failed;
    }

    // What each area contains today (the hub): terrain types (ListTerrainTypes) and item templates (ListItemTemplates) per area prefix; rooms come
    // from the area record itself (RoomCount); NPC templates likewise (ListNpcTemplates). A count that could not be loaded is null.
    public IReadOnlyDictionary<string, int>? TerrainTypeCounts { get; private set; }
    public IReadOnlyDictionary<string, int>? ItemTemplateCounts { get; private set; }
    public IReadOnlyDictionary<string, int>? NpcTemplateCounts { get; private set; }

    public int? TerrainTypesIn(string area) => TerrainTypeCounts == null ? null : TerrainTypeCounts.TryGetValue(area, out var n) ? n : 0;
    public int? ItemTemplatesIn(string area) => ItemTemplateCounts == null ? null : ItemTemplateCounts.TryGetValue(area, out var n) ? n : 0;
    public int? NpcTemplatesIn(string area) => NpcTemplateCounts == null ? null : NpcTemplateCounts.TryGetValue(area, out var n) ? n : 0;
    public IReadOnlyDictionary<string, int>? SeedMapCounts { get; private set; }
    public int? SeedMapsIn(string area) => SeedMapCounts == null ? null : SeedMapCounts.TryGetValue(area, out var n) ? n : 0;

    private async Task LoadCountsAsync(CancellationToken cancellation)
    {
        TerrainTypeCounts = null;
        ItemTemplateCounts = null;
        NpcTemplateCounts = null;
        SeedMapCounts = null;
        try
        {
            SeedMapCounts = (await _seedMapClient.ListSeedMapsAsync(_token, null, cancellation)).GroupBy(m => m.Area, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        }
        catch (Exception) { SeedMapCounts = null; }
        try
        {
            TerrainTypeCounts = (await _terrainLibraryClient.ListTerrainTypesAsync(_token, null, cancellation)).GroupBy(t => t.Area, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        }
        catch (Exception) { TerrainTypeCounts = null; }
        try
        {
            ItemTemplateCounts = (await _itemTemplateClient.ListItemTemplatesAsync(_token, null, cancellation)).GroupBy(i => i.Area, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        }
        catch (Exception) { ItemTemplateCounts = null; }
        try
        {
            NpcTemplateCounts = (await _npcTemplateClient.ListNpcTemplatesAsync(_token, null, cancellation)).GroupBy(i => i.Area, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        }
        catch (Exception) { NpcTemplateCounts = null; }
    }

    public static string RoomsUrl(string area) => WebRoutes.WorldFor(area, null);
    public static string TerrainTypesUrl(string area) => WebRoutes.TerrainTypesFor(area);
    public static string ItemTemplatesUrl(string area) => WebRoutes.ItemTemplatesFor(area);
    // The NPC template page is a placeholder list; the area parameter limits it to one area.
    public static string NpcTemplatesUrl(string area) => WebRoutes.NpcTemplatesFor(area);
    public static string SeedMapsUrl(string area) => WebRoutes.SeedMapsFor(area);

    // Deletes one area. Core refuses while rooms still use it; its message (it names the count) becomes the notice. The caller reloads afterwards.
    public async Task<AreaOutcome> DeleteAsync(string? id, CancellationToken cancellation = default)
    {
        Error = null;
        Notice = null;
        try
        {
            var reply = await _areaClient.DeleteAreaAsync(_token, id ?? string.Empty, cancellation);
            var message = string.IsNullOrWhiteSpace(reply.Message) ? null : reply.Message;
            switch (reply.Result)
            {
                case AdminResult.Ok: Notice = "Area deleted."; return AreaOutcome.Ok;
                case AdminResult.NotFound: Notice = GoneError; return AreaOutcome.Ok;
                case AdminResult.Refused: Error = message ?? RefusedError; break;
                case AdminResult.AuditFailed: Error = AuditFailedError; break;
                case AdminResult.Forbidden: Error = ForbiddenError; break;
                default: Error = FailedError; break;
            }
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        return AreaOutcome.Failed;
    }
}
