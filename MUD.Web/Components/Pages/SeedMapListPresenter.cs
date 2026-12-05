using System.Text;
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

    public const int MaxUploadBytes = 200 * 1024;
    public const string UploadSuffix = ".map.yaml";
    public const string UploadTooLargeError = "That file is larger than 200 KB.";
    public const string UploadNotMapError = "Choose a file whose name ends in .map.yaml.";
    public const string UploadNoAreaError = "Choose an area before uploading a seed map.";
    public const string UploadUnreadableError = "That file could not be read as text.";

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
    // Upload: one sentence, or the generator's/core's problems, shown under the Upload button.
    public string? UploadError { get; private set; }
    public List<SeedMapProblem> UploadProblems { get; } = new();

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

    // Upload: the seed map is named from the file (<name>.map.yaml). The text is checked with ValidateSeedMap for this area (so a generator
    // prefix that differs from the area is refused), then created with CreateSeedMap. Returns the edit URL of the new map, or null with the
    // error or problems set.
    public async Task<string?> UploadAsync(string fileName, long size, Stream content, CancellationToken cancellation = default)
    {
        UploadError = null;
        UploadProblems.Clear();
        if (!Scope.IsKnown) { UploadError = UploadNoAreaError; return null; }
        if (!fileName.EndsWith(UploadSuffix, StringComparison.OrdinalIgnoreCase)) { UploadError = UploadNotMapError; return null; }
        if (size > MaxUploadBytes) { UploadError = UploadTooLargeError; return null; }
        var name = fileName.Substring(0, fileName.Length - UploadSuffix.Length).Trim();
        var area = Scope.Area!.Id;
        try
        {
            string yaml;
            try { using var reader = new StreamReader(content, new UTF8Encoding(true, true), false); yaml = await reader.ReadToEndAsync(cancellation); }
            catch (DecoderFallbackException) { UploadError = UploadUnreadableError; return null; }
            var check = await _seedMapClient.ValidateSeedMapAsync(_token, name, area, yaml, cancellation);
            if (!check.Valid)
            {
                UploadProblems.AddRange(check.Problems);
                if (UploadProblems.Count == 0) { UploadError = SeedMapEditPresenter.FailedError; }
                return null;
            }
            var reply = await _seedMapClient.CreateSeedMapAsync(_token, name, yaml, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok: return WebRoutes.SeedMapEdit(name, area);
                case AdminResult.Invalid:
                    UploadProblems.AddRange(reply.Problems);
                    if (UploadProblems.Count == 0) { UploadError = string.IsNullOrWhiteSpace(reply.Message) ? SeedMapEditPresenter.FailedError : reply.Message; }
                    break;
                case AdminResult.AlreadyExists: UploadError = SeedMapEditPresenter.ExistsError; break;
                case AdminResult.AuditFailed: UploadError = SeedMapEditPresenter.AuditFailedError; break;
                case AdminResult.Forbidden: UploadError = SeedMapEditPresenter.ForbiddenError; break;
                default: UploadError = string.IsNullOrWhiteSpace(reply.Message) ? SeedMapEditPresenter.FailedError : reply.Message; break;
            }
        }
        catch (CoreUnavailableException) { UploadError = UnavailableError; }
        catch (CoreRefusedException) { UploadError = ForbiddenError; }
        catch (Exception) { UploadError = SeedMapEditPresenter.FailedError; }
        return null;
    }
}
