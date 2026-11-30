using System.Text;
using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

// One group of the Behaviors page: the behaviors of one source (core, one module, or the dormant ones).
public sealed record BehaviorGroup(string Source, string Heading, string Note, IReadOnlyList<BehaviorEntry> Entries, bool IsModule, BehaviorSourceState State);

// The behavior catalogue page logic (specs/BEHAVIOR_CATALOGUE.md, WEB_BLAZOR.md): groups by source ('Built into the game', one group per module,
// 'Not provided (dormant)'), a live text filter over title, type, module, summary and config names, and the helpers the razor page shows.
// Read-only. Free of the renderer.
public sealed class BehaviorsPresenter
{
    public const string UnavailableError = Messages.Unavailable;
    public const string ForbiddenError = Messages.ModuleForbidden;
    public const string FailedError = Messages.BehaviorsFailed;
    public const string CoreHeading = "Built into the game";
    public const string DormantHeading = "Not provided (dormant)";
    public const string DormantNote = "Stored on rooms or item templates, but neither core nor any module provides them. They are skipped when the game runs. Check for a typo or a module that was removed.";
    public const string AddHint = "To add a behavior, open a room or an item template and use Add behavior in its Behaviors section. The `behavior` creator command in the game still works too.";
    public const string NoMetadata = "No description provided.";
    public const string NeverDescribed = "This module has not been described yet, so its behaviors are not known. Start it or check the Modules page.";
    public const int MaxFilterLength = 100;
    public const int MaxLinks = 50;

    private readonly IBehaviorClient _behaviorClient;
    private readonly string _token;
    private ListBehaviorsReply _reply = new();

    public BehaviorsPresenter(IBehaviorClient behaviorClient, string token)
    {
        _behaviorClient = behaviorClient;
        _token = token;
    }

    public string? Error { get; private set; }
    public bool Loaded { get; private set; }
    public string Filter { get; set; } = string.Empty;
    public bool UsageUnavailable => _reply.UsageUnavailable;
    public int Total => _reply.Behaviors.Count;

    // The editor card (adding behaviors from the website) has merged: the banner that said "coming" is off. The constant stays for the rooms-and-items pointer below.
    public bool ShowAddBanner => false;

    public bool Filtering => Filter.Length > 0;

    public async Task<bool> LoadAsync(CancellationToken cancellation = default)
    {
        Error = null;
        try
        {
            _reply = await _behaviorClient.ListBehaviorsAsync(_token, cancellation);
            Loaded = true;
            return true;
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        _reply = new ListBehaviorsReply();
        return false;
    }

    // The matches of the filter as groups, module being the primary grouping: 'Built into the game' first (core behaviors of different module names such as
    // bleeding, food, secretexit and wand are ONE group, listed by module then type), then one group per module by name, then the dormant group. Inside a
    // module group the entries are by title. A group with no match is left out while filtering; without a filter a module that has no behaviors (stopped
    // and never described, or none) still shows, with its note. Computed on every call from the filter, never cached.
    public IReadOnlyList<BehaviorGroup> Groups
    {
        get
        {
            var groups = new List<BehaviorGroup>();
            var core = _reply.Sources.FirstOrDefault(s => s.Source == "core");
            if (core != null)
            {
                var entries = _reply.Behaviors.Where(b => b.Source == "core" && Matches(b))
                    .OrderBy(b => b.Module, StringComparer.Ordinal).ThenBy(b => b.Type, StringComparer.Ordinal).ToList();
                if (!(Filtering && entries.Count == 0)) { groups.Add(new BehaviorGroup("core", CoreHeading, string.Empty, entries, false, core.State)); }
            }
            foreach (var source in _reply.Sources.Where(s => s.Source != "core").OrderBy(s => s.Label, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Source, StringComparer.Ordinal))
            {
                var entries = _reply.Behaviors.Where(b => b.Source == source.Source && Matches(b)).OrderBy(b => b.Title, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Type, StringComparer.Ordinal).ToList();
                if (Filtering && entries.Count == 0) { continue; }
                var note = !source.Described ? NeverDescribed : string.Empty;
                groups.Add(new BehaviorGroup(source.Source, source.Label, note, entries, true, source.State));
            }
            // Behaviors whose source is not in the list (a defensive case): shown under their source name rather than lost.
            foreach (var orphan in _reply.Behaviors.Where(b => b.Source != "dormant" && _reply.Sources.All(s => s.Source != b.Source) && Matches(b)).GroupBy(b => b.Source))
            {
                groups.Add(new BehaviorGroup(orphan.Key, orphan.Key, string.Empty, orphan.OrderBy(b => b.Title, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Type, StringComparer.Ordinal).ToList(), true, BehaviorSourceState.Unspecified));
            }
            var dormant = _reply.Behaviors.Where(b => b.Source == "dormant" && Matches(b)).OrderBy(b => b.Module, StringComparer.Ordinal).ThenBy(b => b.Type, StringComparer.Ordinal).ToList();
            if (dormant.Count > 0) { groups.Add(new BehaviorGroup("dormant", DormantHeading, DormantNote, dormant, false, BehaviorSourceState.Dormant)); }
            return groups;
        }
    }

    // The summary row shows the path only when it fits on one line at 360px (the path line is nowrap and clipped, so it can never wrap): at most this many characters.
    public const int SummaryPathMaxChars = 34;
    public const string NoPath = "path not provided";

    // The path line of the expanded content; null for a dormant entry (nothing provides it, so there is no file).
    public static string? PathText(BehaviorEntry entry) =>
        entry.Source == "dormant" ? null : string.IsNullOrEmpty(entry.SourceFile) ? NoPath : entry.SourceFile;

    // The muted path line of the summary row: only a real path that fits.
    public static bool ShowPathInSummary(BehaviorEntry entry) =>
        entry.Source != "dormant" && entry.SourceFile.Length > 0 && entry.SourceFile.Length <= SummaryPathMaxChars;

    public int MatchCount => Groups.Sum(g => g.Entries.Count);

    // Title, type, module, summary and config names; case-insensitive, any part of the text.
    public bool Matches(BehaviorEntry entry)
    {
        var text = (Filter ?? string.Empty).Trim();
        if (text.Length == 0) { return true; }
        bool Has(string? s) => s != null && s.Contains(text, StringComparison.OrdinalIgnoreCase);
        return Has(entry.Title) || Has(entry.Type) || Has(entry.Module) || Has(entry.Summary) || entry.Config.Any(c => Has(c.Name));
    }

    // The (module, type) pairs that core or a module provides (the dormant group does not count): the room and item template pages use them
    // to link a stored entry to the catalogue, or to say it is dormant.
    public static HashSet<(string Module, string Type)> ProvidedKeys(ListBehaviorsReply reply) =>
        reply.Behaviors.Where(b => b.Source != "dormant").Select(b => (b.Module, b.Type)).ToHashSet();

    // The anchor id of an entry: letters, digits, '-', '_' and '.' are kept, anything else becomes '_'. Module and type are joined by "--".
    public static string AnchorId(string module, string type)
    {
        static string Safe(string s)
        {
            var b = new StringBuilder(s.Length);
            foreach (var c in s) { b.Append(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_'); }
            return b.ToString();
        }
        return "bh-" + Safe(module ?? string.Empty) + "--" + Safe(type ?? string.Empty);
    }

    public static string StateText(BehaviorSourceState state) => state switch
    {
        BehaviorSourceState.Available => "Available",
        BehaviorSourceState.Running => "Running",
        BehaviorSourceState.Stopped => "Stopped",
        BehaviorSourceState.NotStarted => "Not started",
        BehaviorSourceState.FolderMissing => "Folder missing",
        BehaviorSourceState.Unavailable => "Not available now",
        BehaviorSourceState.Dormant => "Dormant",
        _ => "Unknown",
    };

    // A state that works right now gets the ok styling, a dormant or broken one the warning styling.
    public static string StateClass(BehaviorSourceState state) =>
        state is BehaviorSourceState.Available or BehaviorSourceState.Running ? "mud-badge mud-badge-ok" : "mud-badge mud-badge-warn";

    public static string FieldRange(BehaviorConfigField f)
    {
        if (f.Values.Count > 0) { return "one of: " + string.Join(", ", f.Values); }
        if (f.HasMin && f.HasMax) { return f.Min + " to " + f.Max; }
        if (f.HasMin) { return "at least " + f.Min; }
        if (f.HasMax) { return "at most " + f.Max; }
        return "-";
    }

    public static string FieldDefault(BehaviorConfigField f) => string.IsNullOrEmpty(f.DefaultJson) ? "-" : f.DefaultJson;

    // The example config as shown: indented when it parses, as it came otherwise.
    public static string ExampleText(string json) => string.IsNullOrWhiteSpace(json) ? string.Empty : RoomEditPresenter.PrettyJson(json);

    public static string UsedTotal(BehaviorUsage u) =>
        u.RoomCount + (u.RoomCount == 1 ? " room" : " rooms") + ", " + u.ItemTemplateCount + (u.ItemTemplateCount == 1 ? " item template" : " item templates");

    // Description paragraphs: split on newlines, empty lines dropped.
    public static IReadOnlyList<string> Paragraphs(string text) =>
        (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
