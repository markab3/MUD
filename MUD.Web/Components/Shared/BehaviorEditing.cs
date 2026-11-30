using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MUD.Contracts;
using MUD.Web.Services;

using MUD.Web.Components.Pages;
namespace MUD.Web.Components.Shared;

// One row of the behaviors editor (BehaviorEditor.razor), shared by the room and item template pages. Config is JSON text and is the single
// source of truth: the generated form and the Raw JSON box both read and write it, so they cannot disagree. Empty means {}.
public sealed class BehaviorEditRow
{
    public string Hook { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    // Not shown in the form (the editor card's answer 2): 0 for a new entry, as stored for an existing one.
    public int Priority { get; set; }
    public string Config { get; set; } = string.Empty;
    // Added in this editing session (nothing stored yet).
    public bool IsNew { get; set; }
    // Core's sentence for this entry after a refused save; the row is marked and opened while it is set.
    public string? Problem { get; set; }
    // Bumped when a problem opens the row again, so a row the user closed is re-created open.
    public int Generation { get; set; }
    // A json field whose text is not valid JSON yet: the text as typed and the problem, by field name. Never part of Config until it parses.
    public Dictionary<string, string> FieldDrafts { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> FieldProblems { get; } = new(StringComparer.Ordinal);
    // The row is asking "remove this?" (the confirmation dialog is shown).
    public bool ConfirmingRemove { get; set; }
    public Guid Id { get; } = Guid.NewGuid();

    public BehaviorEditRow Copy() => new()
    {
        Hook = Hook, Module = Module, Type = Type, Priority = Priority, Config = Config, IsNew = IsNew,
    };
}

// The browser draft of one row (the room page's draft). A draft saved before the editor existed has no rows at all.
public sealed class BehaviorDraftRow
{
    public string Hook { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public int Priority { get; set; }
    public string Config { get; set; } = string.Empty;
    public bool IsNew { get; set; }

    public static BehaviorDraftRow From(BehaviorEditRow r) => new() { Hook = r.Hook, Module = r.Module, Type = r.Type, Priority = r.Priority, Config = r.Config, IsNew = r.IsNew };

    public BehaviorEditRow ToRow() => new() { Hook = Hook ?? string.Empty, Module = Module ?? string.Empty, Type = Type ?? string.Empty, Priority = Priority, Config = Config ?? string.Empty, IsNew = IsNew };
}

// What the editor knows about a (module, type) from the catalogue, and the rules of the add and remove flows. Free of the renderer.
public sealed class BehaviorCatalogueView
{
    private readonly Dictionary<(string, string), BehaviorEntry> _byKey = new();
    private readonly Dictionary<(string, string), BehaviorEntry> _provided = new();

    public BehaviorCatalogueView(ListBehaviorsReply reply)
    {
        Reply = reply;
        foreach (var b in reply.Behaviors)
        {
            if (b.Source == "dormant") { continue; }
            _provided[(b.Module, b.Type)] = b;
            // A behavior its provider sent no metadata for is provided but cannot be edited or added: kept or removed only.
            if (b.HasMetadata) { _byKey[(b.Module, b.Type)] = b; }
        }
    }

    public ListBehaviorsReply Reply { get; }

    // The entry with a schema (the only kind that can be added or edited).
    public BehaviorEntry? Find(string module, string type) => _byKey.TryGetValue((module, type), out var e) ? e : null;

    // Any entry core or a module provides, with or without metadata. Null means dormant (nothing provides it).
    public BehaviorEntry? Provided(string module, string type) => _provided.TryGetValue((module, type), out var e) ? e : null;

    // The behaviors that may be added to this kind of entity ("room" or "item"), core first, then modules by name.
    public IReadOnlyList<BehaviorEntry> Addable(string kind) =>
        _byKey.Values.Where(b => b.AppliesTo.Contains(kind)).OrderBy(b => b.Source == "core" ? 0 : 1).ThenBy(b => b.Source, StringComparer.Ordinal).ThenBy(b => b.Title, StringComparer.Ordinal).ToList();

    public string SourceLabel(string source) =>
        source == "core" ? BehaviorsPresenter.CoreHeading : Reply.Sources.FirstOrDefault(s => s.Source == source)?.Label ?? source;

    public static string AddLabel(BehaviorEntry e) => (string.IsNullOrEmpty(e.Title) ? e.Type : e.Title) + " (" + e.Module + "." + e.Type + ")";

    // The hook a new entry starts with: the first required hook, else the first one the behavior lists.
    public static string DefaultHook(BehaviorEntry e) => (e.Hooks.FirstOrDefault(h => h.Required) ?? e.Hooks.FirstOrDefault())?.Hook ?? string.Empty;

    // A module that is not running now: an entry added for it stays dormant until it runs.
    public static bool IsDormantUntilRuns(BehaviorEntry e) => e.State is not (BehaviorSourceState.Available or BehaviorSourceState.Running);

    public const string StoppedHint = "this module is stopped: the entry stays dormant until it runs";

    // The hooks the behavior needs that no row of the same behavior carries yet (required hooks only): each is offered as one click.
    public static IReadOnlyList<string> MissingCompanionHooks(BehaviorEntry e, IEnumerable<BehaviorEditRow> rows)
    {
        var mine = rows.Where(r => r.Module == e.Module && r.Type == e.Type).Select(r => r.Hook).ToHashSet(StringComparer.Ordinal);
        return e.Hooks.Where(h => h.Required && !mine.Contains(h.Hook)).Select(h => h.Hook).ToList();
    }

    // A component the notes of the behavior say it manages ("the component food.servings"): removing the entry never removes it. Empty when none.
    public static IReadOnlyList<string> ComponentsNamed(BehaviorEntry e)
    {
        var found = new List<string>();
        foreach (Match m in Regex.Matches((e.Notes ?? string.Empty) + " " + (e.Description ?? string.Empty), @"component\s+([a-z][a-z0-9_]*\.[a-z][a-z0-9_]*)"))
        {
            if (!found.Contains(m.Groups[1].Value)) { found.Add(m.Groups[1].Value); }
        }
        return found;
    }

    public static string RemoveText(string title, IReadOnlyList<string> components) =>
        "Remove " + title + " from the " + "list? It is removed when you press Save."
        + (components.Count == 0 ? string.Empty
            : " It manages the component " + string.Join(", ", components) + ": the component data stays on the item and is not deleted. Only the entry is removed.");

    // Starting data for a component an item template can carry, offered when its behavior is added (specs/BEHAVIOR_CATALOGUE.md, "The editor").
    // The behaviors' own examples are empty (they have no settings), so the starting values live here, keyed by the component name the notes give.
    public static string ComponentStart(string component) => component switch
    {
        "food.servings" => "{\"servings\":1}",
        "wand.charges" => "{\"current\":3,\"max\":3}",
        _ => "{}",
    };
}

// Reads and writes one config field of a behavior in the config JSON text, by the field's type.
public static class BehaviorConfigForm
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // The text as an object; null when it is not valid JSON or not an object (problem says why). Empty text is {}.
    public static JsonObject? Parse(string? text, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(text)) { return new JsonObject(); }
        try
        {
            var node = JsonNode.Parse(text);
            if (node is JsonObject o) { return o; }
            problem = "must be a JSON object, such as {\"key\": \"value\"}.";
        }
        catch (JsonException e) { problem = "is not valid JSON (line " + ((e.LineNumber ?? 0) + 1) + ")."; }
        return null;
    }

    // Null when the text is empty or a JSON object; otherwise a fixed sentence that names the line of a syntax error.
    public static string? Problem(string? text)
    {
        Parse(text, out var problem);
        return problem;
    }

    public static string Format(JsonObject o) => o.Count == 0 ? string.Empty : o.ToJsonString(Pretty);

    public static string TextOf(JsonObject config, BehaviorConfigField f)
    {
        if (!config.TryGetPropertyValue(f.Name, out var v) || v == null) { return string.Empty; }
        switch (f.Type)
        {
            case "stringlist":
                return v is JsonArray a ? string.Join("\n", a.Select(x => x?.GetValue<string>() ?? string.Empty)) : string.Empty;
            case "json":
                return v.ToJsonString(Pretty);
            default:
                return v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v.ToJsonString();
        }
    }

    public static bool BoolOf(JsonObject config, BehaviorConfigField f) =>
        config.TryGetPropertyValue(f.Name, out var v) && v is JsonValue jv && jv.TryGetValue<bool>(out var b) && b;

    // The config text after the field was set. An empty value removes an optional key (the default applies). problem is set, and the config
    // returned unchanged, when the value cannot be stored (a whole number that is not one, JSON that does not parse).
    public static string Set(string? configText, BehaviorConfigField f, string? value, out string? problem)
    {
        problem = null;
        var config = Parse(configText, out var bad);
        if (config == null) { problem = "the config " + bad; return configText ?? string.Empty; }
        var text = value ?? string.Empty;
        switch (f.Type)
        {
            case "integer":
                if (text.Trim().Length == 0) { config.Remove(f.Name); }
                else if (long.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n)) { Put(config, f.Name, JsonValue.Create(n)); }
                else { problem = "must be a whole number."; return configText ?? string.Empty; }
                break;
            case "boolean":
                Put(config, f.Name, JsonValue.Create(text == "true"));
                break;
            case "stringlist":
                var lines = text.Replace("\r", string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                if (lines.Count == 0 && !f.Required) { config.Remove(f.Name); }
                else { Put(config, f.Name, new JsonArray(lines.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray())); }
                break;
            case "json":
                if (text.Trim().Length == 0) { config.Remove(f.Name); break; }
                try { Put(config, f.Name, JsonNode.Parse(text)); }
                catch (JsonException e) { problem = "is not valid JSON (line " + ((e.LineNumber ?? 0) + 1) + ")."; return configText ?? string.Empty; }
                break;
            default:
                if (text.Length == 0 && !f.Required) { config.Remove(f.Name); }
                else { Put(config, f.Name, JsonValue.Create(text)); }
                break;
        }
        return Format(config);
    }

    // Replaces a key in place so the order of the keys stays as it was.
    private static void Put(JsonObject o, string name, JsonNode? value)
    {
        if (o.ContainsKey(name)) { o[name] = value; } else { o.Add(name, value); }
    }

    // The indented text of a stored compact config ("{}" becomes empty), as the item template page has always shown it.
    public static string PrettyText(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return string.Empty; }
        var o = Parse(json, out var problem);
        return o == null ? json : Format(o);
    }
}

// The editing logic behind BehaviorEditor.razor: free of the renderer, so it is tested directly. It changes the rows only; nothing is sent
// until the page's Save.
public sealed class BehaviorEditorModel
{
    public const string RawInvalid = "The raw JSON is not valid, so the form cannot show it. Fix the raw JSON first.";

    public BehaviorEditorModel(List<BehaviorEditRow> rows, string kind, BehaviorCatalogueView catalogue)
    {
        Rows = rows;
        Kind = kind;
        Catalogue = catalogue;
    }

    public List<BehaviorEditRow> Rows { get; }
    public string Kind { get; }
    public BehaviorCatalogueView Catalogue { get; }

    // A new row for the chosen behavior: its default hook, the example config, priority 0.
    public BehaviorEditRow? Add(string module, string type)
    {
        var info = Catalogue.Find(module, type);
        if (info == null || !info.AppliesTo.Contains(Kind)) { return null; }
        var hook = BehaviorCatalogueView.DefaultHook(info);
        // The same binding twice is refused by core; offer the first hook that is not on the entity yet.
        if (Rows.Any(r => r.Module == module && r.Type == type && r.Hook == hook))
        {
            hook = info.Hooks.Select(h => h.Hook).FirstOrDefault(h => !Rows.Any(r => r.Module == module && r.Type == type && r.Hook == h)) ?? string.Empty;
            if (hook.Length == 0) { return null; }
        }
        var row = new BehaviorEditRow { Hook = hook, Module = module, Type = type, Priority = 0, Config = BehaviorConfigForm.PrettyText(info.ExampleJson), IsNew = true };
        Rows.Add(row);
        return row;
    }

    // "Add the <hook> entry too": the same behavior under a hook it needs, with the same config as the entry it follows.
    public BehaviorEditRow? AddCompanion(BehaviorEditRow from, string hook)
    {
        var info = Catalogue.Find(from.Module, from.Type);
        if (info == null || !info.Hooks.Any(h => h.Hook == hook) || Rows.Any(r => r.Module == from.Module && r.Type == from.Type && r.Hook == hook)) { return null; }
        var row = new BehaviorEditRow { Hook = hook, Module = from.Module, Type = from.Type, Priority = 0, Config = from.Config, IsNew = true };
        var at = Rows.IndexOf(from);
        Rows.Insert(at < 0 ? Rows.Count : at + 1, row);
        return row;
    }

    public void Remove(BehaviorEditRow row) => Rows.Remove(row);

    public string RemoveText(BehaviorEditRow row)
    {
        var info = Catalogue.Find(row.Module, row.Type);
        var title = info == null || string.IsNullOrEmpty(info.Title) ? row.Module + "." + row.Type : info.Title;
        return BehaviorCatalogueView.RemoveText(title, info == null ? Array.Empty<string>() : BehaviorCatalogueView.ComponentsNamed(info));
    }

    // Sets one field of the form. A value that cannot be stored (JSON that does not parse, a number that is not whole) is kept as typed in
    // FieldDrafts with its problem until it is right, and the config is not changed meanwhile.
    public void SetField(BehaviorEditRow row, BehaviorConfigField field, string? value)
    {
        var next = BehaviorConfigForm.Set(row.Config, field, value, out var problem);
        if (problem != null) { row.FieldDrafts[field.Name] = value ?? string.Empty; row.FieldProblems[field.Name] = problem; return; }
        row.FieldDrafts.Remove(field.Name);
        row.FieldProblems.Remove(field.Name);
        row.Config = next;
        row.Problem = null;
    }

    public void SetRaw(BehaviorEditRow row, string? text)
    {
        row.Config = text ?? string.Empty;
        row.FieldDrafts.Clear();
        row.FieldProblems.Clear();
        row.Problem = null;
    }

    // The raw text shown: what was typed.
    public static string? RawProblem(BehaviorEditRow row) => BehaviorConfigForm.Problem(row.Config);

    // Every JSON problem of the rows, named by entry: they block Save.
    public static List<(int Index, string Message)> JsonProblems(IReadOnlyList<BehaviorEditRow> rows)
    {
        var found = new List<(int, string)>();
        for (var i = 0; i < rows.Count; i++)
        {
            var raw = RawProblem(rows[i]);
            if (raw != null) { found.Add((i, "Behavior " + (i + 1) + " config " + raw)); }
            foreach (var p in rows[i].FieldProblems) { found.Add((i, "Behavior " + (i + 1) + " " + p.Key + " " + p.Value)); }
        }
        return found;
    }

    // Marks the rows core named: fields "Behaviors[2].Config" or a message starting "Behavior 3:". Returns the indexes marked.
    public static IReadOnlyList<int> MarkProblems(IReadOnlyList<BehaviorEditRow> rows, IEnumerable<FieldError> errors)
    {
        var marked = new List<int>();
        foreach (var e in errors)
        {
            var m = Regex.Match(e.Field ?? string.Empty, @"^Behaviors\[(\d+)\]");
            var n = m.Success ? int.Parse(m.Groups[1].Value) : -1;
            if (n < 0) { var t = Regex.Match(e.Message ?? string.Empty, @"^Behavior (\d+):"); if (t.Success) { n = int.Parse(t.Groups[1].Value) - 1; } }
            if (n < 0 || n >= rows.Count) { continue; }
            rows[n].Problem = e.Message;
            rows[n].Generation++;
            if (!marked.Contains(n)) { marked.Add(n); }
        }
        return marked;
    }

    public static bool IsBehaviorField(string? field) => (field ?? string.Empty).StartsWith("Behaviors", StringComparison.Ordinal);

    // The RoomBehavior messages for a save: hook, module and type trimmed, the config as typed.
    public static IEnumerable<RoomBehavior> ToWire(IEnumerable<BehaviorEditRow> rows) =>
        rows.Select(b => new RoomBehavior
        {
            Hook = (b.Hook ?? string.Empty).Trim(), Module = (b.Module ?? string.Empty).Trim(), Type = (b.Type ?? string.Empty).Trim(),
            Priority = b.Priority, ConfigJson = (b.Config ?? string.Empty).Trim(),
        });

    public static List<BehaviorEditRow> FromWire(IEnumerable<RoomBehavior> stored) =>
        stored.Select(b => new BehaviorEditRow { Hook = b.Hook, Module = b.Module, Type = b.Type, Priority = b.Priority, Config = BehaviorConfigForm.PrettyText(b.ConfigJson) }).ToList();
}

// Fixed texts of the behaviors editor.
public static class BehaviorEditorText
{
    public const string CatalogueDown = "The behavior catalogue could not be read, so behaviors cannot be edited right now. The stored behaviors are listed below and are kept as they are when you save. Reload the page to try again.";

    public static string ComponentHelp(string component, bool present) =>
        present ? "The component data already has " + component + "."
                : "This behavior also needs the component " + component + " on the item. Adding the entry alone does not create it, and the item will say there is nothing left.";

    public static string NeedsComponentElsewhere(IReadOnlyList<string> components) =>
        "This behavior also needs the component " + string.Join(", ", components) + " on the thing. This page cannot set it: set it another way (the in-game creator commands) after saving.";
}
