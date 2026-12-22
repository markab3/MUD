namespace MUD.Web.Components.Pages;

// The collapsible sections of the room edit page (native details, no script). The browser owns the open state: `open` is only ever a constant in the
// markup (true for Basics, false for the rest), so a re-render sends no change for it and a section the user toggled stays as they left it.
// ForceOpen re-creates a section (a new @key) with `open` set, so a message in it is never hidden.
public sealed class RoomEditSections
{
    public const string Basics = "basics", Exits = "exits", Features = "features", Shop = "shop", Bank = "bank", Behaviors = "behaviors",
        Generated = "generated", Move = "move", Delete = "delete";

    private readonly HashSet<string> _forcedOpen = new();
    private readonly Dictionary<string, int> _generation = new();

    public bool IsOpen(string section) => section == Basics || _forcedOpen.Contains(section);

    public string KeyOf(string section) => section + ":" + (_generation.TryGetValue(section, out var g) ? g : 0);

    public void ForceOpen(string section)
    {
        _forcedOpen.Add(section);
        _generation[section] = (_generation.TryGetValue(section, out var g) ? g : 0) + 1;
    }

    // The section that shows a core field (Short, Exits[0].To, Features[1].Handles, NewLocalKey, ...).
    public static string SectionOfField(string? field)
    {
        var f = field ?? string.Empty;
        if (f.StartsWith("Exits", StringComparison.Ordinal) || f == "ConfirmDangling") { return Exits; }
        if (f.StartsWith("Features", StringComparison.Ordinal)) { return Features; }
        if (f.StartsWith("Behaviors", StringComparison.Ordinal)) { return Behaviors; }
        if (f.StartsWith("Shop", StringComparison.Ordinal)) { return Shop; }
        if (f == "NewArea" || f == "NewLocalKey") { return Move; }
        return Basics;
    }
}
