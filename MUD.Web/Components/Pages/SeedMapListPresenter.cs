using System.Text.RegularExpressions;
using MUD.Contracts;
using MUD.Web.Services;

using MUD.Web.Components.Shared;
namespace MUD.Web.Components.Pages;

// The seed maps of one area (/creator/seed-maps?area=<prefix>): a list of rows (name, version, source, legend terrains with colour swatches, grid size,
// generated rooms) with Open and a New button. Read-only here; the edit page changes them. Free of the renderer.
public sealed class SeedMapListPresenter
{
    public const string UnavailableError = "The game is not reachable right now. Please try again later.";
    public const string ForbiddenError = "You are not allowed to do that.";
    public const string FailedError = "The seed maps could not be loaded. Please try again later.";
    public const string Help = "A seed map is the generator's ASCII map: a grid, a legend of terrains and the text templates the generator builds rooms from. "
        + "Maps are stored in the database, so changes made here survive a new release of the game.";

    private static readonly Regex ColorPattern = new("^#[0-9A-Fa-f]{6}$");

    private readonly IAreaClient _areaClient;
    private readonly ISeedMapClient _seedMapClient;
    private readonly string _token;

    public SeedMapListPresenter(IAreaClient areaClient, ISeedMapClient seedMapClient, string token)
    {
        _areaClient = areaClient; _seedMapClient = seedMapClient;
        _token = token;
    }

    public AreaScope Scope { get; private set; } = new(null, null);
    public IReadOnlyList<SeedMapRecord> Maps { get; private set; } = Array.Empty<SeedMapRecord>();
    public string? Error { get; private set; }
    public string? Notice { get; set; }

    public string NewUrl => Scope.IsKnown ? WebRoutes.SeedMapEdit(null, Scope.Area!.Id) : WebRoutes.SeedMaps;

    public string OpenUrl(SeedMapRecord map) => WebRoutes.SeedMapEdit(map.Name, map.Area);

    // A colour is shown only when it is exactly #RRGGBB (the page puts it in a style attribute).
    public static string? SafeColor(string? color) => color != null && ColorPattern.IsMatch(color) ? color : null;

    public static string Size(SeedMapRecord map) => map.Width + " x " + map.Height + " (" + map.RoomCount + (map.RoomCount == 1 ? " room)" : " rooms)");

    public static string Generated(SeedMapRecord map) => map.GeneratedCount < 0 ? "?" : map.GeneratedCount.ToString();

    public async Task<bool> LoadAsync(string? area, CancellationToken cancellation = default)
    {
        Error = null;
        try
        {
            Scope = AreaScope.Resolve(await _areaClient.ListAreasAsync(_token, cancellation), area);
            if (!Scope.IsKnown) { Maps = Array.Empty<SeedMapRecord>(); return true; }
            var id = Scope.Area!.Id;
            Maps = (await _seedMapClient.ListSeedMapsAsync(_token, id, cancellation)).Where(m => m.Area == id).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
            return true;
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        Maps = Array.Empty<SeedMapRecord>();
        return false;
    }
}
