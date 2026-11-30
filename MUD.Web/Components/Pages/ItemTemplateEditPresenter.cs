using System.Text.Json;
using MUD.Contracts;
using MUD.Web.Services;

using MUD.Web.Components.Shared;
namespace MUD.Web.Components.Pages;

public enum ItemTemplateEditOutcome { Ok, NoChange, Invalid, Failed, Missing }
public enum ItemTemplateMissing { None, NotFound, Unavailable, Forbidden }


// The item template create/edit logic (/creator/items/edit), free of HttpContext, ModelState and IActionResult (WEB_BLAZOR.md 4.1). The id
// comes from the address only and has no setter, so a form can never change which template is written; a new template takes its area from
// the dropdown and the local key from the input (the page shows the fixed prefix). Core validates every field and owns the version. The
// page checks only what it can say better: JSON that does not parse is reported next to the field and nothing is sent.
public sealed class ItemTemplateEditPresenter
{
    public const string GoneText = "That item template does not exist.";
    public const string ExistsError = "An item template with that id already exists.";
    public const int MaxMatchPhrases = 12;
    // The component data limit of core (BehaviorRef.MaxConfigBytes); core is the judge, this only tells the user.
    public const int MaxComponentBytes = 4096;
    // The hooks core knows (BehaviorHooks.All), offered as suggestions only: core validates the hook.
    public static readonly IReadOnlyList<string> KnownHooks = new[] { "heartbeat", "command.entered", "living.exit", "living.enter", "item.drop", "item.take" };

    private readonly IAreaClient _areaClient;
    private readonly IBehaviorClient _behaviorClient;
    private readonly IItemTemplateClient _itemTemplateClient;
    private readonly string _token;

    public ItemTemplateEditPresenter(IAreaClient areaClient, IBehaviorClient behaviorClient, IItemTemplateClient itemTemplateClient, string token, string? id)
    {
        _areaClient = areaClient; _behaviorClient = behaviorClient; _itemTemplateClient = itemTemplateClient;
        _token = token;
        OriginalId = string.IsNullOrWhiteSpace(id) ? null : id;
    }

    public string? OriginalId { get; }
    public bool IsNew => OriginalId == null;

    // New template only: the area (a dropdown of existing areas) and the local part of the key.
    public string? NewArea { get; set; }
    public string? NewLocal { get; set; }
    // Edit: the stored area (read-only).
    public string StoredArea { get; private set; } = string.Empty;
    public string? Short { get; set; }
    public string? Long { get; set; }
    // Comma or space separated words.
    public string? Handles { get; set; }
    public string? Adjectives { get; set; }
    public string? Plurals { get; set; }
    public string? Components { get; set; }
    public List<BehaviorEditRow> Behaviors { get; set; } = new();
    // The (module, type) pairs core or a module provides, for the catalogue link under each behavior. Null when the catalogue could not be read.
    public HashSet<(string Module, string Type)>? Provided { get; private set; }
    // The catalogue the behaviors editor works from, read whenever the page loads. Null when it could not be read: the section is then the
    // read-only list (core refuses nothing it cannot judge, but the page does not offer edits it cannot check).
    public ListBehaviorsReply? Catalogue { get; private set; }
    // Core's notes after the last save (a behavior that also needs a second entry).
    public IReadOnlyList<string> Warnings { get; private set; } = Array.Empty<string>();

    public int Version { get; private set; }
    public IReadOnlyList<AreaRecord> Areas { get; private set; } = Array.Empty<AreaRecord>();
    public string? Error { get; private set; }
    public string? Notice { get; set; }
    public ItemTemplateMissing Missing { get; private set; }
    public bool IsMissing => Missing != ItemTemplateMissing.None;

    // Core's field messages after an Invalid reply, and the page's own JSON messages; the user's input stays in the form.
    public List<string> Problems { get; } = new();

    public string KeyPrefix => string.IsNullOrEmpty(NewArea) ? string.Empty : NewArea + ".";
    public string FullId => IsNew ? KeyPrefix + (NewLocal ?? string.Empty).Trim() : OriginalId!;
    public string Area => IsNew ? NewArea ?? string.Empty : StoredArea;

    public string VersionHint => IsNew
        ? "A new template starts at version 1."
        : "Every saved change raises the version from " + Version + " to " + (Version + 1) + ", so a copy of the template can be recognised as out of date later.";

    // ---- preview: how the item looks and what a player can type to match it

    public string PreviewShort => (Short ?? string.Empty).Trim();
    public string PreviewLong => (Long ?? string.Empty).Trim();

    // What a player may type to refer to the item: every handle alone and with each adjective in front, capped. Empty without a handle.
    public IReadOnlyList<string> MatchPhrases
    {
        get
        {
            var handles = ItemTemplateWords.Split(Handles);
            var adjectives = ItemTemplateWords.Split(Adjectives);
            var phrases = new List<string>();
            foreach (var h in handles)
            {
                phrases.Add(h);
                foreach (var a in adjectives) { phrases.Add(a + " " + h); }
            }
            return phrases.Take(MaxMatchPhrases).ToList();
        }
    }

    public bool MatchPhrasesTruncated => ItemTemplateWords.Split(Handles).Count * (1 + ItemTemplateWords.Split(Adjectives).Count) > MaxMatchPhrases;

    // ---- behavior rows

    public void AddBehavior() => Behaviors.Add(new BehaviorEditRow());

    public bool RemoveBehavior(int index)
    {
        if (index < 0 || index >= Behaviors.Count) { return false; }
        Behaviors.RemoveAt(index);
        return true;
    }

    // ---- load and save

    private async Task<HashSet<(string Module, string Type)>?> LoadProvidedAsync(CancellationToken cancellation)
    {
        try
        {
            Catalogue = await _behaviorClient.ListBehaviorsAsync(_token, cancellation);
            return BehaviorsPresenter.ProvidedKeys(Catalogue);
        }
        catch (Exception) { Catalogue = null; return null; }
    }

    // ---- component data of a behavior that manages a component (food.servings, wand.charges)

    // True when the component data JSON has "<module>": { "<name>": {...} } for the full name.
    public bool HasComponent(string fullName)
    {
        var dot = fullName.IndexOf('.');
        if (dot <= 0) { return false; }
        var data = BehaviorConfigForm.Parse(Components, out _);
        return data != null && data[fullName[..dot]] is System.Text.Json.Nodes.JsonObject module && module.ContainsKey(fullName[(dot + 1)..]);
    }

    // Puts the starting data of a component into the component data text (the form only; saved with the page's Save). An existing one is kept.
    public bool AddComponent(string fullName)
    {
        var dot = fullName.IndexOf('.');
        var data = BehaviorConfigForm.Parse(Components, out _);
        if (dot <= 0 || data == null || HasComponent(fullName)) { return false; }
        var start = System.Text.Json.Nodes.JsonNode.Parse(BehaviorCatalogueView.ComponentStart(fullName));
        var moduleName = fullName[..dot];
        if (data[moduleName] is not System.Text.Json.Nodes.JsonObject module) { module = new System.Text.Json.Nodes.JsonObject(); data[moduleName] = module; }
        module[fullName[(dot + 1)..]] = start;
        Components = BehaviorConfigForm.Format(data);
        return true;
    }

    public async Task<ItemTemplateEditOutcome> LoadAsync(CancellationToken cancellation = default)
    {
        Error = null;
        Problems.Clear();
        Missing = ItemTemplateMissing.None;
        try
        {
            Areas = (await _areaClient.ListAreasAsync(_token, cancellation)).OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
            if (IsNew)
            {
                // The default area unless a link supplied one (the page sets NewArea from the query string after this load).
                if (string.IsNullOrEmpty(NewArea) && Areas.Any(a => a.Id == MUD.Data.AreaRules.DefaultId)) { NewArea = MUD.Data.AreaRules.DefaultId; }
                // A new template can be given behaviors too: the editor needs the catalogue.
                Provided = await LoadProvidedAsync(cancellation);
                return ItemTemplateEditOutcome.Ok;
            }
            var item = await _itemTemplateClient.GetItemTemplateAsync(_token, OriginalId!, cancellation);
            if (item == null) { return Gone(ItemTemplateMissing.NotFound, GoneText); }
            Fill(item);
            Provided = await LoadProvidedAsync(cancellation);
            await LoadReferencesAsync(cancellation);
            return ItemTemplateEditOutcome.Ok;
        }
        catch (CoreUnavailableException) { return Gone(ItemTemplateMissing.Unavailable, ItemTemplateListPresenter.UnavailableError); }
        catch (CoreRefusedException) { return Gone(ItemTemplateMissing.Forbidden, ItemTemplateListPresenter.ForbiddenError); }
        catch (Exception) { return Gone(ItemTemplateMissing.Unavailable, ItemTemplateListPresenter.FailedError); }
    }

    // ---- referenced by (read-only; nothing here refreshes a copy)

    public const string ReferencesUnavailableText = "The places that use this template could not be read.";

    // Every stored search reward copied from this template, ordered by room then entry (core's order).
    public IReadOnlyList<ItemTemplateReferenceRecord> References { get; private set; } = Array.Empty<ItemTemplateReferenceRecord>();
    // The rewards whose copied version is lower than the template's current one.
    public IReadOnlyList<ItemTemplateReferenceRecord> StaleReferences => References.Where(r => r.Stale).ToList();
    public string? ReferencesError { get; private set; }

    public string ReferencesSummary => References.Count == 0
        ? "No search reward uses this template yet."
        : References.Count + (References.Count == 1 ? " search reward uses" : " search rewards use") + " this template; "
            + (StaleReferences.Count == 0 ? "all hold the current version." : StaleReferences.Count + " hold an older version.");

    // A failure here does not hide the template: the page shows a note instead of the list.
    private async Task LoadReferencesAsync(CancellationToken cancellation)
    {
        References = Array.Empty<ItemTemplateReferenceRecord>();
        ReferencesError = null;
        try { References = (await _itemTemplateClient.ListItemTemplateReferencesAsync(_token, OriginalId!, cancellation)).References.ToList(); }
        catch (Exception) { ReferencesError = ReferencesUnavailableText; }
    }

    private void Fill(ItemTemplateRecord item)
    {
        StoredArea = item.Area;
        Short = item.Short;
        Long = item.Long;
        Handles = ItemTemplateWords.Join(item.Handles);
        Adjectives = ItemTemplateWords.Join(item.Adjectives);
        Plurals = ItemTemplateWords.Join(item.Plurals);
        Components = ItemTemplateWords.Pretty(item.ComponentsJson);
        Behaviors = item.Behaviors.Select(b => new BehaviorEditRow
        {
            Hook = b.Hook, Module = b.Module, Type = b.Type, Priority = b.Priority, Config = ItemTemplateWords.Pretty(b.ConfigJson),
        }).ToList();
        Version = item.Version;
    }

    public async Task<ItemTemplateEditOutcome> SaveAsync(CancellationToken cancellation = default)
    {
        Error = null;
        Notice = null;
        Problems.Clear();

        // JSON that does not parse is reported here and nothing is sent; everything else is core's to judge.
        var componentsProblem = ItemTemplateWords.CheckJsonObject(Components);
        if (componentsProblem != null) { Problems.Add("Component data: " + componentsProblem); }
        for (var i = 0; i < Behaviors.Count; i++)
        {
            var configProblem = ItemTemplateWords.CheckJsonObject(Behaviors[i].Config);
            if (configProblem != null) { Problems.Add("Behavior " + (i + 1) + " config: " + configProblem); Behaviors[i].Problem = Problems[^1]; Behaviors[i].Generation++; }
            foreach (var p in Behaviors[i].FieldProblems) { Problems.Add("Behavior " + (i + 1) + " " + p.Key + " " + p.Value); Behaviors[i].Problem = Problems[^1]; Behaviors[i].Generation++; }
        }
        if (Problems.Count > 0) { return ItemTemplateEditOutcome.Invalid; }

        var record = new ItemTemplateRecord
        {
            Id = FullId, Area = Area, Short = Short ?? string.Empty, Long = Long ?? string.Empty,
            ComponentsJson = (Components ?? string.Empty).Trim(),
        };
        record.Handles.AddRange(ItemTemplateWords.Split(Handles));
        record.Adjectives.AddRange(ItemTemplateWords.Split(Adjectives));
        record.Plurals.AddRange(ItemTemplateWords.Split(Plurals));
        record.Behaviors.AddRange(BehaviorEditorModel.ToWire(Behaviors));

        try
        {
            var reply = IsNew ? await _itemTemplateClient.CreateItemTemplateAsync(_token, record, cancellation) : await _itemTemplateClient.UpdateItemTemplateAsync(_token, record, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    Notice = IsNew ? "Item template created." : "Item template saved.";
                    Warnings = reply.Warnings.ToList();
                    if (!IsNew && reply.Template != null) { Fill(reply.Template); }
                    return ItemTemplateEditOutcome.Ok;
                case AdminResult.NoChange:
                    Notice = "Nothing was changed.";
                    return ItemTemplateEditOutcome.NoChange;
                case AdminResult.Invalid:
                    foreach (var e in reply.Errors) { Problems.Add(string.IsNullOrEmpty(e.Field) ? e.Message : e.Field + ": " + e.Message); }
                    BehaviorEditorModel.MarkProblems(Behaviors, reply.Errors);
                    if (Problems.Count == 0) { Error = ItemTemplateListPresenter.FailedError; }
                    return ItemTemplateEditOutcome.Invalid;
                case AdminResult.AlreadyExists: Error = ExistsError; return ItemTemplateEditOutcome.Failed;
                case AdminResult.NotFound: return Gone(ItemTemplateMissing.NotFound, GoneText);
                case AdminResult.Refused: Error = string.IsNullOrWhiteSpace(reply.Message) ? ItemTemplateListPresenter.RefusedError : reply.Message; return ItemTemplateEditOutcome.Failed;
                case AdminResult.AuditFailed: Error = ItemTemplateListPresenter.AuditFailedError; return ItemTemplateEditOutcome.Failed;
                case AdminResult.Forbidden: Error = ItemTemplateListPresenter.ForbiddenError; return ItemTemplateEditOutcome.Failed;
                default: Error = ItemTemplateListPresenter.FailedError; return ItemTemplateEditOutcome.Failed;
            }
        }
        catch (CoreUnavailableException) { Error = ItemTemplateListPresenter.UnavailableError; return ItemTemplateEditOutcome.Failed; }
        catch (CoreRefusedException) { Error = ItemTemplateListPresenter.ForbiddenError; return ItemTemplateEditOutcome.Failed; }
        catch (Exception) { Error = ItemTemplateListPresenter.FailedError; return ItemTemplateEditOutcome.Failed; }
    }

    private ItemTemplateEditOutcome Gone(ItemTemplateMissing why, string error)
    {
        Missing = why;
        Error = error;
        return ItemTemplateEditOutcome.Missing;
    }
}

// Small text helpers of the item template pages.
public static class ItemTemplateWords
{
    public static List<string> Split(string? text) => TerrainLibrary.Split(text);

    public static string Join(IEnumerable<string> items) => TerrainLibrary.Join(items);

    // Null for empty text or a JSON object; otherwise a fixed sentence.
    public static string? CheckJsonObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) { return null; }
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? null : "must be a JSON object, such as {\"key\": \"value\"}.";
        }
        catch (JsonException) { return "is not valid JSON."; }
    }

    // Indented JSON for editing; "{}" and empty text become empty; text that is not JSON is shown as it is.
    public static string Pretty(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return string.Empty; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && !doc.RootElement.EnumerateObject().Any()) { return string.Empty; }
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (JsonException) { return json; }
    }
}
