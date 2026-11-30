using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

// One group of the edit-area page (Item templates, NPC templates, Terrain types, Seed maps, Rooms): the area's entries, each with a link that opens it.
// Available is false when the group could not be loaded (core down, refused, anything else): the page then shows Unavailable for that group only.
public sealed record AreaContentEntry(string Label, string Href);

public sealed class AreaContentGroup
{
    public AreaContentGroup(string id, string title) { Id = id; Title = title; }
    public string Id { get; }
    public string Title { get; }
    public bool Available { get; set; } = true;
    public int Count { get; set; }
    public IReadOnlyList<AreaContentEntry> Entries { get; set; } = Array.Empty<AreaContentEntry>();
    // Entries not listed because of the cap (Rooms only).
    public int More => Math.Max(0, Count - Entries.Count);
    public string ListLabel { get; set; } = string.Empty;
    public string ListHref { get; set; } = string.Empty;
    public string? NewLabel { get; set; }
    public string? NewHref { get; set; }
    // The NPC group: no editor exists yet (specs/NPC_TEMPLATES.md), so it says so.
    public string? Stub { get; set; }
    public string CountText => Available ? Count.ToString() : "?";
}

// The items that belong to one area, for the edit-area page. Uses only the existing admin calls: ListItemTemplates(area), ListNpcTemplates(area),
// ListTerrainTypes(area), ListSeedMaps(area) and ListRooms (all rooms, filtered here by area; the call has no area filter). Free of the renderer.
// Each call is made on its own, so one failing never hides the others.
public sealed class AreaContentsPresenter
{
    public const int MaxRooms = 100;
    public const string Unavailable = "This list could not be loaded right now. Try again later.";

    private readonly IItemTemplateClient _itemTemplateClient;
    private readonly INpcTemplateClient _npcTemplateClient;
    private readonly IRoomClient _roomClient;
    private readonly ISeedMapClient _seedMapClient;
    private readonly ITerrainLibraryClient _terrainLibraryClient;
    private readonly string _token;

    public AreaContentsPresenter(IItemTemplateClient itemTemplateClient, INpcTemplateClient npcTemplateClient, IRoomClient roomClient, ISeedMapClient seedMapClient, ITerrainLibraryClient terrainLibraryClient, string token)
    {
        _itemTemplateClient = itemTemplateClient; _npcTemplateClient = npcTemplateClient; _roomClient = roomClient; _seedMapClient = seedMapClient; _terrainLibraryClient = terrainLibraryClient;
        _token = token;
    }

    public string Area { get; private set; } = string.Empty;
    public AreaContentGroup Items { get; } = new("items", "Item templates");
    public AreaContentGroup Npcs { get; } = new("npcs", "NPC templates");
    public AreaContentGroup Terrain { get; } = new("terrain", "Terrain types");
    public AreaContentGroup SeedMaps { get; } = new("seedmaps", "Seed maps");
    public AreaContentGroup Rooms { get; } = new("rooms", "Rooms");
    public IReadOnlyList<AreaContentGroup> Groups => new[] { Items, Npcs, Terrain, SeedMaps, Rooms };

    public async Task LoadAsync(string area, CancellationToken cancellation = default)
    {
        Area = area;
        Items.ListLabel = "All item templates"; Items.ListHref = WebRoutes.ItemTemplatesFor(area);
        Items.NewLabel = "New item template"; Items.NewHref = WebRoutes.ItemTemplateEdit(null, area);
        Npcs.ListLabel = "All NPC templates"; Npcs.ListHref = WebRoutes.NpcTemplatesFor(area);
        Npcs.Stub = NpcTemplateListPresenter.Notice;
        Terrain.ListLabel = "All terrain types"; Terrain.ListHref = WebRoutes.TerrainTypesFor(area);
        Terrain.NewLabel = "New terrain type"; Terrain.NewHref = WebRoutes.TerrainNewTypeFor(area);
        SeedMaps.ListLabel = "All seed maps"; SeedMaps.ListHref = WebRoutes.SeedMapsFor(area);
        SeedMaps.NewLabel = "New seed map"; SeedMaps.NewHref = WebRoutes.SeedMapEdit(null, area);
        Rooms.ListLabel = "Rooms in the world"; Rooms.ListHref = WebRoutes.WorldFor(area, null);
        Rooms.NewLabel = "New room"; Rooms.NewHref = WebRoutes.CreatorAt(area, null, null, null);

        await Fill(Items, async () =>
            (await _itemTemplateClient.ListItemTemplatesAsync(_token, area, cancellation)).Where(i => i.Area == area).OrderBy(i => i.Id, StringComparer.Ordinal)
                .Select(i => new AreaContentEntry(string.IsNullOrWhiteSpace(i.Short) ? i.Id : i.Short + " (" + i.Id + ")", WebRoutes.ItemTemplateEdit(i.Id))).ToList());
        await Fill(Npcs, async () =>
            (await _npcTemplateClient.ListNpcTemplatesAsync(_token, area, cancellation)).Where(i => i.Area == area).OrderBy(i => i.Id, StringComparer.Ordinal)
                .Select(i => new AreaContentEntry(string.IsNullOrWhiteSpace(i.Short) ? i.Id : i.Short + " (" + i.Id + ")", WebRoutes.NpcTemplatesFor(area))).ToList());
        await Fill(Terrain, async () =>
            (await _terrainLibraryClient.ListTerrainTypesAsync(_token, area, cancellation)).Where(t => t.Area == area).OrderBy(t => t.Id, StringComparer.Ordinal)
                .Select(t => new AreaContentEntry(string.IsNullOrWhiteSpace(t.Name) ? t.Id : t.Name + " (" + t.Id + ")", WebRoutes.TerrainFor(area, t.Id))).ToList());
        await Fill(SeedMaps, async () =>
            (await _seedMapClient.ListSeedMapsAsync(_token, area, cancellation)).Where(m => m.Area == area).OrderBy(m => m.Name, StringComparer.Ordinal)
                .Select(m => new AreaContentEntry(m.Name, WebRoutes.SeedMapEdit(m.Name, area))).ToList());
        await Fill(Rooms, async () =>
            (await _roomClient.ListRoomsAsync(_token, cancellation)).Where(r => r.Area == area).Select(r => r.Key).OrderBy(k => k, StringComparer.Ordinal)
                .Select(k => new AreaContentEntry(k, WebRoutes.RoomEdit(k))).ToList(), MaxRooms);
    }

    private static async Task Fill(AreaContentGroup group, Func<Task<List<AreaContentEntry>>> load, int cap = int.MaxValue)
    {
        try
        {
            var all = await load();
            group.Count = all.Count;
            group.Entries = all.Take(cap).ToList();
            group.Available = true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            group.Available = false;
            group.Count = 0;
            group.Entries = Array.Empty<AreaContentEntry>();
        }
    }
}
