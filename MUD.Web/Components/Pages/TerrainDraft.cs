namespace MUD.Web.Components.Pages;

// The editable fields of the terrain entry form kept in the browser while editing (WEB_BLAZOR.md 6.4). No secret is in here: the form has none.
public sealed class TerrainDraft
{
    public string? NewId { get; set; }
    public string? Area { get; set; }
    public string? Terrain { get; set; }
    public string? Slot { get; set; }
    public string? Text { get; set; }
    public int Weight { get; set; }
    public string? Tags { get; set; }
    public string? Short { get; set; }
    public string? Long { get; set; }
    public string? RoomLine { get; set; }
    public string? Handles { get; set; }
    public string? Adjectives { get; set; }
    public double Chance { get; set; }
    public string? NeighborTerrain { get; set; }
    public bool Merge { get; set; }

    public bool SameAs(TerrainDraft other) =>
        System.Text.Json.JsonSerializer.Serialize(this) == System.Text.Json.JsonSerializer.Serialize(other);

    public static TerrainDraft From(TerrainEditPresenter p) => new()
    {
        NewId = p.NewId, Area = p.Area, Terrain = p.Terrain,
        Slot = p.Slot, Text = p.Text, Weight = p.Weight, Tags = p.Tags, Short = p.Short,
        Long = p.Long, RoomLine = p.RoomLine, Handles = p.Handles,
        Adjectives = p.Adjectives, Chance = p.Chance, NeighborTerrain = p.NeighborTerrain, Merge = p.Merge,
    };
}
