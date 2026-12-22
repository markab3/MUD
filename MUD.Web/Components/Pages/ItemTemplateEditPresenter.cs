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
    public static readonly IReadOnlyList<string> KnownHooks = new[] { "heartbeat", "command.entered", "living.exit", "living.enter", "item.drop", "item.take", "item.used" };

    private readonly IAreaClient _areaClient;
    private readonly IBehaviorClient _behaviorClient;
    private readonly IItemTemplateClient _itemTemplateClient;
    private readonly IWoundTypeClient _woundTypeClient;
    private readonly string _token;

    public ItemTemplateEditPresenter(IAreaClient areaClient, IBehaviorClient behaviorClient, IItemTemplateClient itemTemplateClient, IWoundTypeClient woundTypeClient, string token, string? id)
    {
        _areaClient = areaClient; _behaviorClient = behaviorClient; _itemTemplateClient = itemTemplateClient; _woundTypeClient = woundTypeClient;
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

    // ---- equipment (specs/ITEM_TEMPLATES.md "Item properties"): the form text of the four fields. Core is the judge (the website cannot
    // reference core's ItemProperties); the page applies the same rules before sending so a mistake is shown next to the field.
    public const int MaxHands = 2;
    public const int MaxSlots = 8;
    public const int MaxSlotLength = 30;
    private static readonly System.Text.RegularExpressions.Regex SlotName = new("^[a-z]+([ _][a-z]+)*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // Units of 0.1 oz, as typed (empty = 0).
    public string? Weight { get; set; }
    // Gold, as typed (empty = 0).
    public string? Value { get; set; }
    public int ValueValue => int.TryParse((Value ?? string.Empty).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
    // 1 one-handed, 2 two-handed; only a held kind owns it (0 until one is chosen).
    public int Hands { get; set; }
    // Armor and clothing are worn: they own the slots.
    public bool Wearable => Choice?.OwnsSlots == true;
    // One slot per line.
    public string? Slots { get; set; }
    // Slot names other templates already use, for the suggestion under the Slots box. Empty when the list could not be read.
    public IReadOnlyList<string> KnownSlots { get; private set; } = Array.Empty<string>();

    public int WeightValue => int.TryParse((Weight ?? string.Empty).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var w) ? w : 0;

    // The typed slots, one per line, trimmed, empty lines dropped.
    public List<string> SlotList => (Slots ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    // The Equipment section starts open when any of its values is set.
    public bool EquipmentSet => WeightValue > 0 || ValueValue > 0 || (Choice?.OwnsHands == true && Hands != 0) || (Wearable && SlotList.Count > 0) || (Choice?.OwnsCapacity == true && CapacityValue > 0);

    // True while a problem about the section's fields is listed, so the section is open to show it.
    public bool EquipmentProblemsShown => Problems.Any(m => m.StartsWith("Weight", StringComparison.Ordinal) || m.StartsWith("Value", StringComparison.Ordinal) || m.StartsWith("Hands", StringComparison.Ordinal) || m.StartsWith("Slots", StringComparison.Ordinal) || m.StartsWith("Capacity", StringComparison.Ordinal));

    // "= 4 oz" for 40; "= 2 lb 3 oz" for 350; "= 0 oz" for none.
    public string WeightHint => "= " + new ItemWeight(WeightValue).Text;

    // Problems with the four fields the page can see before sending (fixed sentences naming the field).
    public IReadOnlyList<string> EquipmentProblems()
    {
        var problems = new List<string>();
        var weight = (Weight ?? string.Empty).Trim();
        if (weight.Length > 0 && (!int.TryParse(weight, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var w) || w > ItemWeight.Max))
        {
            problems.Add("Weight: must be a whole number from 0 to " + ItemWeight.Max + " (units of 0.1 oz).");
        }
        var value = (Value ?? string.Empty).Trim();
        if (value.Length > 0 && !int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)) { problems.Add("Value: must be a whole number of gold, 0 or more."); }
        if (Choice?.OwnsHands == true && Hands != 1 && Hands != MaxHands) { problems.Add("Hands: choose one-handed or two-handed."); }
        if (Wearable)
        {
            var slots = SlotList;
            if (slots.Count > MaxSlots) { problems.Add("Slots: at most " + MaxSlots + " slots."); }
            if (slots.Any(x => x.Length > MaxSlotLength || !SlotName.IsMatch(x)))
            {
                problems.Add("Slots: each slot must be a lower-case name of at most " + MaxSlotLength + " characters, made of letters and single spaces or underscores.");
            }
            if (slots.Distinct().Count() != slots.Count) { problems.Add("Slots: a slot is listed twice."); }
        }
        return problems;
    }
    // ---- armor, covered body parts and weapon wound bands (specs/WOUNDS.md 7.3): the form text. Core is the judge (the website cannot
    // reference core's ItemProperties and WoundBand); the page applies the same rules before sending so a mistake is shown next to the field.
    public const string AnyPart = "any";
    public const int LowestRoll = 0;
    public const int HighestRoll = 100;
    // The eight body parts, in core's order (BodyPart.All).
    public static readonly IReadOnlyList<string> BodyPartNames = new[] { "head", "neck", "torso", "left arm", "right arm", "hands", "legs", "feet" };

    // Armor value as typed (empty = 0); only sent while wearable.
    public string? Armor { get; set; }
    // The ticked body parts; only sent while wearable.
    public List<string> Covers { get; set; } = new();
    // The weapon's bands, in the order core judges them (the first matching band wins).
    public List<WoundBandRow> WoundBands { get; set; } = new();
    // The wound library, for the wound type selects. Empty when it could not be read.
    public IReadOnlyList<WoundTypeRecord> WoundTypes { get; private set; } = Array.Empty<WoundTypeRecord>();

    public int ArmorValue => int.TryParse((Armor ?? string.Empty).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var a) ? a : 0;

    // The Armor section starts open when the template has an armor value or covers a part, or one of its problems is listed.
    public bool ArmorSet => ArmorValue > 0 || Covers.Count > 0;
    public bool ArmorProblemsShown => Problems.Any(m => m.StartsWith("Armor", StringComparison.Ordinal) || m.StartsWith("Covers", StringComparison.Ordinal));
    public bool WoundBandProblemsShown => WoundBands.Any(b => b.Problem != null) || Problems.Any(m => m.StartsWith("WoundBands", StringComparison.Ordinal) || m.StartsWith("Wound band", StringComparison.Ordinal));

    public void SetCovers(string part, bool covered)
    {
        if (covered && !Covers.Contains(part)) { Covers.Add(part); }
        if (!covered) { Covers.Remove(part); }
    }

    public void AddWoundBand() => WoundBands.Add(new WoundBandRow { Part = AnyPart, First = "0", Last = "100", Wound = WoundTypes.Count > 0 ? WoundTypes[0].Id : string.Empty, IsNew = true });

    public bool RemoveWoundBand(int index)
    {
        if (index < 0 || index >= WoundBands.Count) { return false; }
        WoundBands.RemoveAt(index);
        return true;
    }

    // Problems with armor and covers (fixed sentences naming the field; ignored for a kind that is not armor, as core does not store them then).
    public IReadOnlyList<string> ArmorProblems()
    {
        var problems = new List<string>();
        if (Choice?.OwnsArmor != true) { return problems; }
        var armor = (Armor ?? string.Empty).Trim();
        if (armor.Length > 0 && !int.TryParse(armor, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)) { problems.Add("Armor: must be a whole number, 0 or more."); }
        if (Covers.Any(c => !BodyPartNames.Contains(c))) { problems.Add("Covers: each covered body part must be one of: " + string.Join(", ", BodyPartNames) + "."); }
        if (Covers.Distinct().Count() != Covers.Count) { problems.Add("Covers: a body part is listed twice."); }
        return problems;
    }

    // Problems with each band (the same rules as core's WoundBand.Check), also kept on the row to show inline. Numbering starts at 1.
    public IReadOnlyList<string> WoundBandProblems()
    {
        var problems = new List<string>();
        if (Choice?.OwnsWeapon != true) { return problems; }
        for (var i = 0; i < WoundBands.Count; i++)
        {
            var band = WoundBands[i];
            band.Problem = null;
            string? problem = null;
            if (band.Part != AnyPart && !BodyPartNames.Contains(band.Part)) { problem = "choose a body part (" + string.Join(", ", BodyPartNames) + ") or 'any'."; }
            else if (!band.FirstRoll.HasValue || !band.LastRoll.HasValue || band.FirstRoll < LowestRoll || band.FirstRoll > HighestRoll || band.LastRoll < LowestRoll || band.LastRoll > HighestRoll)
            {
                problem = "the rolls must be whole numbers from " + LowestRoll + " to " + HighestRoll + ".";
            }
            else if (band.FirstRoll > band.LastRoll) { problem = "the first roll cannot be above the last roll."; }
            if (problem != null) { band.Problem = "Wound band " + (i + 1) + ": " + problem; problems.Add(band.Problem); }
        }
        return problems;
    }

    // ---- kind (specs/ITEM_KINDS.md): the kind word, the uses of food and wand, and the two skills of a weapon, as form text. Core is the judge; the page
    // applies the same rules first and sends only what the chosen kind owns.
    public static readonly IReadOnlyList<(string Value, string Label)> Damages = new[] { ("piercing", "Piercing"), ("slashing", "Slashing"), ("cleaving", "Cleaving"), ("blunt", "Blunt") };

    private string _kind = string.Empty;
    // The kind as it was stored (edit), to say what a change drops. Empty for a new template.
    private string _storedKind = string.Empty;

    // "" (plain item), food, wand, weapon, shield, torch, armor, clothing, pouch or knapsack. Choosing a held kind gives hands 1 when none is chosen yet.
    public string Kind
    {
        get => _kind;
        set { _kind = value ?? string.Empty; if (Choice?.OwnsHands == true && Hands != 1 && Hands != MaxHands) { Hands = 1; } }
    }
    // The choice of the current kind; null for a word that is not a kind.
    public ItemKindChoice? Choice => ItemKindChoice.Of(Kind);
    // Uses a new item starts with, and the most it can have, as typed (empty = 0).
    public string? Uses { get; set; }
    public string? MaxUses { get; set; }
    // The weapon's polearm flag (a polearm needs two hands) and damage skill key (empty = not set).
    public bool Polearm { get; set; }
    public string? Damage { get; set; }
    // The weapon's miss line (0..100, empty = 30) and penetration (0 or more, empty = 0), and the shield's scaling percent (0 or more, empty = 100), as typed
    // (specs/COMBAT.md R5, R3). Core is the judge; the page applies the same rules before sending.
    public const int DefaultMissLine = 30;
    public const int MaxMissLine = 100;
    public const int DefaultScaling = 100;
    public string? MissLine { get; set; } = DefaultMissLine.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string? Penetration { get; set; } = "0";
    public string? Scaling { get; set; } = DefaultScaling.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // The number of coins as typed (specs/ITEM_KINDS.md, Coins). Core is the judge; the page applies the same rule before sending.
    public string? Count { get; set; } = "1";
    public int CountValue => ParseUses(Count);

    private static bool IsWhole(string? text, int fallback, out int value)
    {
        var typed = (text ?? string.Empty).Trim();
        value = fallback;
        return typed.Length == 0 || int.TryParse(typed, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    public int MissLineValue => IsWhole(MissLine, DefaultMissLine, out var n) ? n : DefaultMissLine;
    public int PenetrationValue => IsWhole(Penetration, 0, out var n) ? n : 0;
    public int ScalingValue => IsWhole(Scaling, DefaultScaling, out var n) ? n : DefaultScaling;
    // The capacity of a pouch or knapsack in weight units (0.1 oz), as typed (empty = 0).
    public string? Capacity { get; set; }

    public int CapacityValue => ParseUses(Capacity);
    // "= 4 oz" for 40, like the weight hint.
    public string CapacityHint => "= " + new ItemWeight(CapacityValue).Text;

    public int UsesValue => ParseUses(Uses);
    public int MaxUsesValue => ParseUses(MaxUses);
    private static int ParseUses(string? text) => int.TryParse((text ?? string.Empty).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;

    // True while a problem about the kind's own fields is listed.
    public bool KindProblemsShown => Problems.Any(m => m.StartsWith("Kind", StringComparison.Ordinal) || m.StartsWith("Uses", StringComparison.Ordinal) || m.StartsWith("Maximum uses", StringComparison.Ordinal)
        || m.StartsWith("Polearm", StringComparison.Ordinal) || m.StartsWith("Damage", StringComparison.Ordinal)
        || m.StartsWith("Miss line", StringComparison.Ordinal) || m.StartsWith("Penetration", StringComparison.Ordinal) || m.StartsWith("Scaling", StringComparison.Ordinal)
        || m.StartsWith("Count", StringComparison.Ordinal));

    // A plain sentence shown before saving when the kind of a stored template is changed and the form still holds fields the new kind does not own; null otherwise.
    public string? KindChangeNote
    {
        get
        {
            if (IsNew || Choice == null || Kind == _storedKind) { return null; }
            var dropped = new List<string>();
            if (!Choice.OwnsHands && Choice.FixedHands == 0 && Hands != 0) { dropped.Add("hands"); }
            if (!Choice.OwnsSlots && SlotList.Count > 0) { dropped.Add("slots"); }
            if (!Choice.OwnsArmor && (ArmorValue > 0 || Covers.Count > 0)) { dropped.Add("armor value and covered body parts"); }
            if (!Choice.OwnsWeapon && WoundBands.Count > 0) { dropped.Add("wound bands"); }
            if (!Choice.OwnsWeapon && (Polearm || !string.IsNullOrEmpty(Damage))) { dropped.Add("polearm and damage"); }
            if (!Choice.OwnsWeapon && (MissLineValue != DefaultMissLine || PenetrationValue != 0)) { dropped.Add("miss line and penetration"); }
            if (!Choice.OwnsShield && ScalingValue != DefaultScaling) { dropped.Add("scaling"); }
            if (!Choice.OwnsUses && (UsesValue > 0 || MaxUsesValue > 0)) { dropped.Add("uses"); }
            if (!Choice.OwnsCapacity && CapacityValue > 0) { dropped.Add("capacity"); }
            if (!Choice.OwnsCoins && CountValue != 1) { dropped.Add("count"); }
            if (dropped.Count == 0) { return null; }
            return "Saving this template as " + Choice.Label.ToLowerInvariant() + " keeps its weight and descriptions and drops the fields that kind does not own: " + string.Join(", ", dropped) + ".";
        }
    }

    // Problems with the kind, the uses and the weapon skills the page can see before sending (fixed sentences naming the field). Fields the kind does not own are not looked at.
    public IReadOnlyList<string> KindProblems()
    {
        var problems = new List<string>();
        if (Choice == null) { problems.Add("Kind: choose one of " + string.Join(", ", ItemKindChoice.All.Select(k => k.Label.ToLowerInvariant())) + "."); return problems; }
        if (Choice.OwnsUses)
        {
            foreach (var (label, text) in new[] { ("Uses", Uses), ("Maximum uses", MaxUses) })
            {
                var typed = (text ?? string.Empty).Trim();
                if (typed.Length > 0 && !int.TryParse(typed, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
                {
                    problems.Add(label + ": must be a whole number, 0 or more.");
                }
            }
            if (problems.Count == 0 && UsesValue > MaxUsesValue) { problems.Add("Uses: cannot be more than the maximum uses."); }
        }
        if (Choice.OwnsCapacity)
        {
            var typedCapacity = (Capacity ?? string.Empty).Trim();
            if (typedCapacity.Length > 0 && !int.TryParse(typedCapacity, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                problems.Add("Capacity: must be a whole number, 0 or more (units of 0.1 oz).");
            }
            else if (CapacityValue == 0) { problems.Add("Capacity: a pouch or knapsack needs a capacity above 0 (units of 0.1 oz); a capacity of 0 holds nothing."); }
        }
        if (Choice.OwnsWeapon)
        {
            if (Polearm && Hands != MaxHands) { problems.Add("Polearm: a polearm needs two hands."); }
            if (!string.IsNullOrEmpty(Damage) && Damages.All(d => d.Value != Damage)) { problems.Add("Damage: choose one of " + string.Join(", ", Damages.Select(d => d.Value)) + "."); }
            if (!IsWhole(MissLine, DefaultMissLine, out var missLine) || missLine > MaxMissLine) { problems.Add("Miss line: must be a whole number from 0 to " + MaxMissLine + "."); }
            if (!IsWhole(Penetration, 0, out _)) { problems.Add("Penetration: must be a whole number, 0 or more."); }
        }
        if (Choice.OwnsCoins)
        {
            if (CountValue < 1) { problems.Add("Count: must be a whole number, 1 or more."); }
        }
        if (Choice.OwnsShield && !IsWhole(Scaling, DefaultScaling, out _)) { problems.Add("Scaling: must be a whole number, 0 or more."); }
        return problems;
    }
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

    // The slot names the templates already use, for suggestions. A failure only means no suggestions.
    private async Task LoadKnownSlotsAsync(CancellationToken cancellation)
    {
        try
        {
            KnownSlots = (await _itemTemplateClient.ListItemTemplatesAsync(_token, null, cancellation))
                .Where(t => t.Wearable).SelectMany(t => t.Slots).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        }
        catch (Exception) { KnownSlots = Array.Empty<string>(); }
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
                await LoadKnownSlotsAsync(cancellation);
                await LoadWoundTypesAsync(cancellation);
                return ItemTemplateEditOutcome.Ok;
            }
            var item = await _itemTemplateClient.GetItemTemplateAsync(_token, OriginalId!, cancellation);
            if (item == null) { return Gone(ItemTemplateMissing.NotFound, GoneText); }
            Fill(item);
            Provided = await LoadProvidedAsync(cancellation);
            await LoadKnownSlotsAsync(cancellation);
            await LoadWoundTypesAsync(cancellation);
            await LoadReferencesAsync(cancellation);
            return ItemTemplateEditOutcome.Ok;
        }
        catch (CoreUnavailableException) { return Gone(ItemTemplateMissing.Unavailable, ItemTemplateListPresenter.UnavailableError); }
        catch (CoreRefusedException) { return Gone(ItemTemplateMissing.Forbidden, ItemTemplateListPresenter.ForbiddenError); }
        catch (Exception) { return Gone(ItemTemplateMissing.Unavailable, ItemTemplateListPresenter.FailedError); }
    }

    // The wound types for the band selects. A failure only means the selects offer no new type.
    private async Task LoadWoundTypesAsync(CancellationToken cancellation)
    {
        try { WoundTypes = await _woundTypeClient.ListWoundTypesAsync(_token, cancellation); }
        catch (Exception) { WoundTypes = Array.Empty<WoundTypeRecord>(); }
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
        Weight = item.Weight == 0 ? string.Empty : item.Weight.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Value = item.Value == 0 ? string.Empty : item.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Hands = item.Hands;
        Slots = string.Join("\n", item.Slots);
        Armor = item.Armor == 0 ? string.Empty : item.Armor.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Covers = item.Covers.ToList();
        WoundBands = item.WoundBands.Select(b => new WoundBandRow { Part = b.BodyPart, First = b.FirstRoll.ToString(System.Globalization.CultureInfo.InvariantCulture), Last = b.LastRoll.ToString(System.Globalization.CultureInfo.InvariantCulture), Wound = b.WoundType }).ToList();
        Kind = item.Kind ?? string.Empty;
        _storedKind = Kind;
        Polearm = item.Polearm;
        Damage = item.Damage;
        MissLine = (item.HasMissLine ? item.MissLine : DefaultMissLine).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Penetration = item.Penetration.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Scaling = (item.HasScaling ? item.Scaling : DefaultScaling).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Capacity = item.Capacity == 0 ? string.Empty : item.Capacity.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Count = item.Count == 0 ? "1" : item.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Uses = item.Uses == 0 ? string.Empty : item.Uses.ToString(System.Globalization.CultureInfo.InvariantCulture);
        MaxUses = item.MaxUses == 0 ? string.Empty : item.MaxUses.ToString(System.Globalization.CultureInfo.InvariantCulture);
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
        Problems.AddRange(KindProblems());
        Problems.AddRange(EquipmentProblems());
        Problems.AddRange(ArmorProblems());
        Problems.AddRange(WoundBandProblems());
        if (Problems.Count > 0) { return ItemTemplateEditOutcome.Invalid; }

        var record = new ItemTemplateRecord
        {
            Id = FullId, Area = Area, Short = Short ?? string.Empty, Long = Long ?? string.Empty,
            ComponentsJson = (Components ?? string.Empty).Trim(),
            Kind = Kind, Weight = WeightValue, Value = ValueValue,
        };
        // Only what the kind owns is sent.
        if (Choice!.OwnsHands) { record.Hands = Hands; }
        if (Choice.FixedHands > 0) { record.Hands = Choice.FixedHands; }
        if (Choice.OwnsSlots) { record.Wearable = true; record.Slots.AddRange(SlotList); }
        if (Choice.OwnsArmor) { record.Armor = ArmorValue; record.Covers.AddRange(Covers); }
        if (Choice.OwnsWeapon)
        {
            record.Polearm = Polearm; record.Damage = Damage ?? string.Empty;
            record.MissLine = MissLineValue; record.Penetration = PenetrationValue;
            record.WoundBands.AddRange(WoundBands.Select(b => new WoundBandRecord { BodyPart = b.Part, FirstRoll = b.FirstRoll!.Value, LastRoll = b.LastRoll!.Value, WoundType = b.Wound }));
        }
        if (Choice.OwnsShield) { record.Scaling = ScalingValue; }
        if (Choice.OwnsCapacity) { record.Capacity = CapacityValue; }
        if (Choice.OwnsCoins) { record.Count = CountValue; }
        if (Choice.OwnsUses) { record.Uses = UsesValue; record.MaxUses = MaxUsesValue; }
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

// One row of the weapon wound bands editor: the form text of a band. Core judges the stored band; the rolls are kept as typed.
public sealed class WoundBandRow
{
    public string Part { get; set; } = ItemTemplateEditPresenter.AnyPart;
    public string? First { get; set; }
    public string? Last { get; set; }
    public string Wound { get; set; } = string.Empty;
    // True for a row added on this page and not saved yet.
    public bool IsNew { get; set; }
    // The sentence to show on the row, set by the last check.
    public string? Problem { get; set; }

    public int? FirstRoll => Roll(First);
    public int? LastRoll => Roll(Last);

    private static int? Roll(string? text) => int.TryParse((text ?? string.Empty).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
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
