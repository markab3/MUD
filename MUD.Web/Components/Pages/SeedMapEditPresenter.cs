using MUD.Contracts;
using MUD.Web.Services;

using MUD.Web.Components.Shared;
namespace MUD.Web.Components.Pages;

// Where the page goes after a finished write and the notice shown there.
public sealed record SeedMapNext(string Url, string Notice);

public enum SeedMapOutcome { Ok, Failed }

// The one page for a new and an existing seed map (/creator/seed-maps/edit?name=<name> or ?area=<prefix>). Free of the renderer. Core validates
// and stores; its messages (the generator's, verbatim) are shown as they are. The name is typed only for a new map and never changes afterwards.
public sealed class SeedMapEditPresenter
{
    public const string UnavailableError = "The game is not reachable right now. Please try again later.";
    public const string ForbiddenError = "You are not allowed to do that.";
    public const string FailedError = "The seed map request could not be completed. Please try again later.";
    public const string RefusedError = "Seed maps are not available on the game right now.";
    public const string AuditFailedError = "The change was not saved because it could not be recorded. Please try again later.";
    public const string GoneError = "That seed map does not exist.";
    public const string ExistsError = "A seed map with that name already exists.";
    public const string DeleteConfirm = "Delete this seed map? Its file text is removed from the database.";
    public const string RegenConfirm = "Regenerate every room made from this seed map? Their descriptions, features and properties are replaced by the generator's output; hand edits are lost. Exits follow the map; items and occupants stay.";

    private readonly IAreaClient _areaClient;
    private readonly ISeedMapClient _seedMapClient;
    private readonly string _token;

    public SeedMapEditPresenter(IAreaClient areaClient, ISeedMapClient seedMapClient, string token)
    {
        _areaClient = areaClient; _seedMapClient = seedMapClient;
        _token = token;
    }

    // Null = a new map (the name is typed); otherwise the stored name.
    public string? EditingName { get; private set; }
    public bool IsNew => EditingName == null;
    public string FormName { get; set; } = string.Empty;
    public string FormYaml { get; set; } = string.Empty;
    // The area of the page: the stored map's area, or the URL's area for a new map.
    public AreaScope Scope { get; private set; } = new(null, null);
    public string AreaId => Scope.Area?.Id ?? string.Empty;
    public SeedMapRecord? Stored { get; private set; }
    public IReadOnlyList<string> GeneratedKeys { get; private set; } = Array.Empty<string>();

    public string? Error { get; private set; }
    public string? Notice { get; private set; }
    public List<SeedMapProblem> Problems { get; } = new();
    // The last Check (or the validation of a save): null until one ran.
    public ValidateSeedMapReply? Preview { get; private set; }

    // Regenerate: the dry-run report is shown first; Confirm runs it for real.
    public GenerationReply? RegenReport { get; private set; }
    public bool RegenDryRunShown { get; private set; }
    public string? RegenNotice { get; private set; }

    public string BackUrl => Scope.IsKnown ? WebRoutes.SeedMapsFor(Scope.Area!.Id) : WebRoutes.SeedMaps;

    // The starting text of a new map: small and valid, one legend entry, this area's prefix. The name is part of the seed so two maps differ.
    public static string Template(string area, string name)
    {
        var map = string.IsNullOrWhiteSpace(name) ? "new_map" : name.Trim();
        return "# A seed map: the generator's ASCII map. The first grid row is the NORTH edge; the bottom-left cell is generator.origin.\n"
            + "generator:\n"
            + "  prefix: " + area + "\n"
            + "  name: \"New map\"\n"
            + "  seed: \"" + map + "-1\"\n"
            + "  z: 0\n"
            + "\n"
            + "grid:\n"
            + "  - \"...\"\n"
            + "  - \"...\"\n"
            + "  - \"...\"\n"
            + "\n"
            + "legend:\n"
            + "  \".\": {template: ground, color: \"#8A9A5B\"}\n"
            + "\n"
            + "templates:\n"
            + "  ground:\n"
            + "    short: \"open ground\"\n"
            + "    long:\n"
            + "      - - \"Open ground stretches out in every direction.\"\n";
    }

    // Existing map by name (the area comes from the stored record), or a new one for the area of the URL.
    public async Task<bool> LoadAsync(string? name, string? area, CancellationToken cancellation = default)
    {
        Error = null;
        try
        {
            var areas = await _areaClient.ListAreasAsync(_token, cancellation);
            if (!string.IsNullOrWhiteSpace(name))
            {
                var reply = await _seedMapClient.GetSeedMapAsync(_token, name.Trim(), cancellation);
                if (reply == null) { Error = GoneError; Scope = AreaScope.Resolve(areas, area); return false; }
                Stored = reply.SeedMap;
                EditingName = reply.SeedMap.Name;
                FormName = reply.SeedMap.Name;
                FormYaml = reply.SeedMap.Yaml;
                GeneratedKeys = reply.GeneratedKeys.ToList();
                Scope = AreaScope.Resolve(areas, reply.SeedMap.Area);
                return true;
            }
            Scope = AreaScope.Resolve(areas, area);
            if (!Scope.IsKnown) { Error = null; return false; }
            FormYaml = Template(Scope.Area!.Id, FormName);
            return true;
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        return false;
    }

    // Runs ValidateSeedMap (read-only): fills Preview and Problems. Never saves.
    public async Task<bool> CheckAsync(CancellationToken cancellation = default)
    {
        Error = null;
        Notice = null;
        Problems.Clear();
        try
        {
            var reply = await _seedMapClient.ValidateSeedMapAsync(_token, IsNew ? FormName.Trim() : EditingName, AreaId, FormYaml, cancellation);
            Preview = reply;
            Problems.AddRange(reply.Problems);
            return reply.Valid;
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        return false;
    }

    // Saves: the text is checked first (the mismatch between the generator prefix and the area is shown before anything is written), then
    // create or update. On Ok the page returns to the list with Notice.
    public async Task<SeedMapOutcome> SaveAsync(CancellationToken cancellation = default)
    {
        Notice = null;
        if (!await CheckAsync(cancellation)) { if (Error == null && Problems.Count == 0) { Error = FailedError; } return SeedMapOutcome.Failed; }
        try
        {
            var creating = IsNew;
            var reply = creating
                ? await _seedMapClient.CreateSeedMapAsync(_token, FormName.Trim(), FormYaml, cancellation)
                : await _seedMapClient.UpdateSeedMapAsync(_token, EditingName!, FormYaml, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    Notice = creating ? "Seed map created." : "Seed map saved.";
                    return SeedMapOutcome.Ok;
                case AdminResult.NoChange:
                    Notice = "Nothing was changed.";
                    return SeedMapOutcome.Ok;
                case AdminResult.Invalid:
                    Problems.AddRange(reply.Problems);
                    if (Problems.Count == 0) { Error = string.IsNullOrWhiteSpace(reply.Message) ? FailedError : reply.Message; }
                    break;
                case AdminResult.AlreadyExists: Error = ExistsError; break;
                case AdminResult.NotFound: Error = GoneError; break;
                case AdminResult.Refused: Error = string.IsNullOrWhiteSpace(reply.Message) ? RefusedError : reply.Message; break;
                case AdminResult.AuditFailed: Error = AuditFailedError; break;
                case AdminResult.Forbidden: Error = ForbiddenError; break;
                default: Error = string.IsNullOrWhiteSpace(reply.Message) ? FailedError : reply.Message; break;
            }
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        return SeedMapOutcome.Failed;
    }

    // Core refuses while generated rooms exist; its message (it names the count) is shown as it is.
    public async Task<SeedMapOutcome> DeleteAsync(CancellationToken cancellation = default)
    {
        Error = null;
        Notice = null;
        if (EditingName == null) { return SeedMapOutcome.Failed; }
        try
        {
            var reply = await _seedMapClient.DeleteSeedMapAsync(_token, EditingName, cancellation);
            var message = string.IsNullOrWhiteSpace(reply.Message) ? null : reply.Message;
            switch (reply.Result)
            {
                case AdminResult.Ok: Notice = "Seed map deleted."; return SeedMapOutcome.Ok;
                case AdminResult.NotFound: Notice = GoneError; return SeedMapOutcome.Ok;
                case AdminResult.Refused: Error = message ?? RefusedError; break;
                case AdminResult.AuditFailed: Error = AuditFailedError; break;
                case AdminResult.Forbidden: Error = ForbiddenError; break;
                default: Error = message ?? FailedError; break;
            }
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        return SeedMapOutcome.Failed;
    }

    // Regenerate rooms: the first call is a dry run (report shown, nothing written); ConfirmRegenAsync runs it for real.
    public Task<bool> RegenerateDryRunAsync(CancellationToken cancellation = default) => RunRegenAsync(true, cancellation);

    public Task<bool> ConfirmRegenAsync(CancellationToken cancellation = default) => RunRegenAsync(false, cancellation);

    public void DismissRegen() { RegenReport = null; RegenDryRunShown = false; }

    // ---- what the page keeps between renders: the delete confirmation, the preview's render key, and the texts the form shows

    public bool ConfirmDelete { get; private set; }

    // Changes whenever the preview should be re-created (so it opens or closes with the new result).
    public int PreviewGeneration { get; private set; }

    public void AskDelete() => ConfirmDelete = true;

    public void CancelDelete() => ConfirmDelete = false;

    public async Task CheckAndMarkAsync(CancellationToken cancellation = default)
    {
        await CheckAsync(cancellation);
        PreviewGeneration++;
    }

    // Saves; on Ok says where the page goes (the seed maps list) with the notice, otherwise the preview is re-created to show the problems.
    public async Task<SeedMapNext?> SaveAndSettleAsync(CancellationToken cancellation = default)
    {
        if (await SaveAsync(cancellation) == SeedMapOutcome.Ok) { return new SeedMapNext(BackUrl, Notice ?? "Seed map saved."); }
        PreviewGeneration++;
        return null;
    }

    // The confirmed delete: closes the dialog; on Ok says where the page goes (the seed maps list) with the notice.
    public async Task<SeedMapNext?> DeleteConfirmedAsync(CancellationToken cancellation = default)
    {
        ConfirmDelete = false;
        if (await DeleteAsync(cancellation) == SeedMapOutcome.Ok) { return new SeedMapNext(BackUrl, Notice ?? "Seed map deleted."); }
        return null;
    }

    // ---- the grid painter: the grid is core's own reading of the text (ValidateSeedMap's rows and legend), read again whenever the text is changed by hand

    public SeedMapGrid? Grid { get; private set; }
    public string? GridError { get; private set; }
    // The glyph painted next; a space is the eraser.
    public string SelectedGlyph { get; set; } = string.Empty;
    public bool BigCells { get; set; }
    public bool DragPaints { get; set; }

    // Reads the text through ValidateSeedMap (read-only; Preview and Problems stay as the last Check left them).
    public async Task LoadGridAsync(CancellationToken cancellation = default)
    {
        GridError = null;
        try
        {
            var reply = await _seedMapClient.ValidateSeedMapAsync(_token, IsNew ? FormName.Trim() : EditingName, AreaId, FormYaml, cancellation);
            Grid = new SeedMapGrid(reply.Preview, reply.Legend);
            if (SelectedGlyph != SeedMapGrid.EmptyGlyph && Grid.Palette.All(l => l.Glyph != SelectedGlyph)) { SelectedGlyph = Grid.Palette.FirstOrDefault()?.Glyph ?? SeedMapGrid.EmptyGlyph; }
        }
        catch (CoreUnavailableException) { GridError = UnavailableError; }
        catch (CoreRefusedException) { GridError = ForbiddenError; }
        catch (Exception) { GridError = FailedError; }
    }

    // Paints cells (row, column pairs) with a glyph and writes the rows back into the text. Nothing is called on core.
    public void Paint(string glyph, IReadOnlyList<int> cells)
    {
        if (Grid == null || glyph.Length != 1) { return; }
        var changed = false;
        for (var i = 0; i + 1 < cells.Count; i += 2) { changed |= Grid.Paint(glyph[0], cells[i], cells[i + 1]); }
        if (changed && Grid.WriteInto(FormYaml) is { } yaml) { FormYaml = yaml; }
    }

    // The textarea fits the grid: one row per line of the text, at least 12, at most 40 (it scrolls beyond that).
    public static int YamlRows(string text) => Math.Clamp((text ?? string.Empty).Count(c => c == '\n') + 2, 12, 40);

    public static IEnumerable<string> RegenLines(GenerationReply report)
    {
        yield return (report.DryRun ? "Dry run: " + report.UpdatedCount + " rooms would be replaced, " : "Regenerated: " + report.UpdatedCount + " rooms replaced, ") + report.UnchangedCount + " unchanged.";
        foreach (var e in report.Errors) { yield return "error: " + e; }
        foreach (var r in report.Rooms.Take(50)) { yield return r.Key + ": " + r.Outcome.ToString().Replace("RoomGen", string.Empty) + (string.IsNullOrEmpty(r.Detail) ? string.Empty : " (" + r.Detail + ")"); }
        if (report.Rooms.Count > 50) { yield return "... and " + (report.Rooms.Count - 50) + " more rooms."; }
        foreach (var o in report.Orphans) { yield return "orphaned (kept): " + o; }
    }

    private async Task<bool> RunRegenAsync(bool dryRun, CancellationToken cancellation)
    {
        Error = null;
        RegenNotice = null;
        if (EditingName == null) { return false; }
        try
        {
            var reply = await _seedMapClient.RegenerateMapAsync(_token, EditingName, dryRun, cancellation);
            RegenReport = reply;
            RegenDryRunShown = false;
            switch (reply.Result)
            {
                case AdminResult.Ok:
                case AdminResult.NoChange:
                    // Only a successful dry run offers the confirmation; a real run ends with the notice.
                    if (dryRun) { RegenDryRunShown = true; }
                    else { RegenNotice = "Regenerated: " + reply.UpdatedCount + " rooms replaced, " + reply.UnchangedCount + " unchanged."; }
                    return true;
                case AdminResult.AuditFailed: Error = AuditFailedError; break;
                case AdminResult.Refused: Error = reply.Errors.FirstOrDefault() ?? RefusedError; break;
                case AdminResult.Invalid: Error = reply.Errors.FirstOrDefault() ?? FailedError; break;
                default: Error = reply.Errors.FirstOrDefault() ?? FailedError; break;
            }
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        RegenReport = null;
        return false;
    }
}
