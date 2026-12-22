using MUD.Web.Services;
using MUD.Web.Components.Shared;

namespace MUD.Web.Components.Pages;

// The editable fields of the room form kept in the browser while editing (WEB_BLAZOR.md 6.4). No secret is in here.
public sealed class RoomEditDraft
{
    public string? Short { get; set; }
    public string? Long { get; set; }
    // Null in a draft saved before these fields existed: such a draft loads fine and leaves the stored values alone.
    public string? NightDescription { get; set; }
    public bool? Outside { get; set; }
    // A draft saved before the light level existed has LightSet false and leaves the stored level alone; Light null is an emptied field.
    public bool LightSet { get; set; }
    public int? Light { get; set; }
    public string? SunsetMessage { get; set; }
    public string? SunriseMessage { get; set; }
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? Z { get; set; }
    public bool ConfirmDangling { get; set; }
    public List<ExitInput> Exits { get; set; } = new();
    public List<FeatureInput> Features { get; set; } = new();
    // The Shop section. A draft saved before it existed has ShopSet false and leaves the stored shop alone.
    public bool ShopSet { get; set; }
    // Null in a draft saved before the room type existed: such a draft loads fine and leaves the stored type alone.
    public string? Kind { get; set; }
    public bool IsShop { get; set; }
    public string? SellPercent { get; set; }
    public string? BuyPercent { get; set; }
    public List<ShopStockInput> ShopStock { get; set; } = new();
    // The behavior rows. Null in a draft saved before the behaviors editor existed: such a draft loads fine and leaves the rows alone.
    public List<BehaviorDraftRow>? Behaviors { get; set; }

    public bool SameAs(RoomEditDraft other) =>
        System.Text.Json.JsonSerializer.Serialize(this) == System.Text.Json.JsonSerializer.Serialize(other);

    public static RoomEditDraft From(RoomEditPresenter p) => new()
    {
        Short = p.Short, Long = p.Long, NightDescription = p.NightDescription ?? string.Empty, Outside = p.Outside, LightSet = true, Light = p.Light,
        SunsetMessage = p.SunsetMessage ?? string.Empty, SunriseMessage = p.SunriseMessage ?? string.Empty, X = p.X, Y = p.Y, Z = p.Z,
        ConfirmDangling = p.ConfirmDangling,
        Exits = p.Exits.Select(e => new ExitInput { Dir = e.Dir, To = e.To }).ToList(),
        Features = p.Features.Select(f => new FeatureInput
        {
            Short = f.Short, Long = f.Long, NightDescription = f.NightDescription, RoomLine = f.RoomLine, Handles = f.Handles, Adjectives = f.Adjectives, Plurals = f.Plurals,
        }).ToList(),
        Behaviors = p.BehaviorEdits.Select(BehaviorDraftRow.From).ToList(),
        ShopSet = true, Kind = p.Kind, IsShop = p.IsShop, SellPercent = p.SellPercent, BuyPercent = p.BuyPercent,
        ShopStock = p.ShopStock.Select(l => new ShopStockInput { Template = l.Template, Count = l.Count }).ToList(),
    };
}
