using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

public enum NpcTemplateEditOutcome { Ok, NoChange, Invalid, Failed, Missing }
public enum NpcTemplateMissing { None, NotFound, Unavailable, Forbidden }

// One innate weapon of the editor: the form text of a weapon of the NPC (name, damage skill key and its wound bands). Core judges the stored weapon.
public sealed class InnateWeaponRow
{
    public string Name { get; set; } = string.Empty;
    public string Damage { get; set; } = "blunt";
    public List<WoundBandRow> WoundBands { get; set; } = new();
    // The sentence to show on the weapon, set by the last check.
    public string? Problem { get; set; }
}

// The NPC template create/edit logic (/creator/npcs/edit), free of HttpContext, ModelState and IActionResult (WEB_BLAZOR.md 4.1). Same shape as the item
// template editor: the id comes from the address only, a new template takes its area from the dropdown and the local key from the input, core validates
// every field and owns the version. A stat left empty is not set (the default of Living applies). The Innate weapons section holds the NPC's own weapons;
// none = the default fists and feet.
public sealed class NpcTemplateEditPresenter
{
    public const string GoneText = "That NPC template does not exist.";
    public const string ExistsError = "An NPC template with that id already exists.";
    public const string AnyPart = ItemTemplateEditPresenter.AnyPart;

    private readonly IAreaClient _areaClient;
    private readonly INpcTemplateClient _npcTemplateClient;
    private readonly IWoundTypeClient _woundTypeClient;
    private readonly string _token;

    public NpcTemplateEditPresenter(IAreaClient areaClient, INpcTemplateClient npcTemplateClient, IWoundTypeClient woundTypeClient, string token, string? id)
    {
        _areaClient = areaClient; _npcTemplateClient = npcTemplateClient; _woundTypeClient = woundTypeClient;
        _token = token;
        OriginalId = string.IsNullOrWhiteSpace(id) ? null : id;
    }

    public string? OriginalId { get; }
    public bool IsNew => OriginalId == null;

    // New template only: the area (a dropdown of existing areas) and the local part of the key.
    public string? NewArea { get; set; }
    public string? NewLocal { get; set; }
    public string StoredArea { get; private set; } = string.Empty;
    public string? Short { get; set; }
    public string? Long { get; set; }
    // Comma or space separated words.
    public string? Handles { get; set; }
    public string? Adjectives { get; set; }
    public string? Plurals { get; set; }

    // The stats as typed; empty = not set.
    public string? MaxHealth { get; set; }
    public string? MaxStamina { get; set; }
    public string? MaxAlacrity { get; set; }
    public string? Experience { get; set; }
    public string? Strength { get; set; }
    public string? Dexterity { get; set; }
    public string? Intelligence { get; set; }
    public string? Wisdom { get; set; }
    public string? Constitution { get; set; }
    public string? Charisma { get; set; }

    // The stance the NPC starts in: dodge (also when not set), parry or block.
    public static readonly IReadOnlyList<string> Stances = new[] { "dodge", "parry", "block" };
    public string Stance { get; set; } = "dodge";

    // The spells the NPC knows: one spell key per line, as the player editor lists known commands. Core checks the form of each key.
    public string? KnownSpells { get; set; }

    public static readonly IReadOnlyList<(string Value, string Label)> Damages = ItemTemplateEditPresenter.Damages;
    public static readonly IReadOnlyList<string> BodyPartNames = ItemTemplateEditPresenter.BodyPartNames;

    // The NPC's own innate weapons, in the order of its attacks. Empty = the default fists and feet.
    public List<InnateWeaponRow> InnateWeapons { get; set; } = new();
    public IReadOnlyList<WoundTypeRecord> WoundTypes { get; private set; } = Array.Empty<WoundTypeRecord>();
    public bool InnateWeaponProblemsShown => InnateWeapons.Any(w => w.Problem != null || w.WoundBands.Any(b => b.Problem != null)) || Problems.Any(m => m.StartsWith("InnateWeapons", StringComparison.Ordinal) || m.StartsWith("Innate weapon", StringComparison.Ordinal));

    public int Version { get; private set; }
    public IReadOnlyList<AreaRecord> Areas { get; private set; } = Array.Empty<AreaRecord>();
    public string? Error { get; private set; }
    public string? Notice { get; set; }
    public NpcTemplateMissing Missing { get; private set; }
    public bool IsMissing => Missing != NpcTemplateMissing.None;
    public List<string> Problems { get; } = new();

    public string KeyPrefix => string.IsNullOrEmpty(NewArea) ? string.Empty : NewArea + ".";
    public string FullId => IsNew ? KeyPrefix + (NewLocal ?? string.Empty).Trim() : OriginalId!;
    public string Area => IsNew ? NewArea ?? string.Empty : StoredArea;

    public string VersionHint => IsNew
        ? "A new template starts at version 1."
        : "Every saved change raises the version from " + Version + " to " + (Version + 1) + ".";

    public void AddInnateWeapon() => InnateWeapons.Add(new InnateWeaponRow());

    public bool RemoveInnateWeapon(int index)
    {
        if (index < 0 || index >= InnateWeapons.Count) { return false; }
        InnateWeapons.RemoveAt(index);
        return true;
    }

    public void AddWoundBand(InnateWeaponRow weapon) =>
        weapon.WoundBands.Add(new WoundBandRow { Part = AnyPart, First = "0", Last = "100", Wound = WoundTypes.Count > 0 ? WoundTypes[0].Id : string.Empty, IsNew = true });

    public async Task<NpcTemplateEditOutcome> LoadAsync(CancellationToken cancellation = default)
    {
        Error = null;
        Problems.Clear();
        Missing = NpcTemplateMissing.None;
        try
        {
            Areas = (await _areaClient.ListAreasAsync(_token, cancellation)).OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
            await LoadWoundTypesAsync(cancellation);
            if (IsNew)
            {
                if (string.IsNullOrEmpty(NewArea) && Areas.Any(a => a.Id == MUD.Data.AreaRules.DefaultId)) { NewArea = MUD.Data.AreaRules.DefaultId; }
                return NpcTemplateEditOutcome.Ok;
            }
            var stored = await _npcTemplateClient.GetNpcTemplateAsync(_token, OriginalId!, cancellation);
            if (stored == null) { return Gone(NpcTemplateMissing.NotFound, GoneText); }
            Fill(stored);
            return NpcTemplateEditOutcome.Ok;
        }
        catch (CoreUnavailableException) { return Gone(NpcTemplateMissing.Unavailable, NpcTemplateListPresenter.UnavailableError); }
        catch (CoreRefusedException) { return Gone(NpcTemplateMissing.Forbidden, NpcTemplateListPresenter.ForbiddenError); }
        catch (Exception) { return Gone(NpcTemplateMissing.Unavailable, NpcTemplateListPresenter.FailedError); }
    }

    // The wound types for the band selects. A failure only means the selects offer no new type.
    private async Task LoadWoundTypesAsync(CancellationToken cancellation)
    {
        try { WoundTypes = await _woundTypeClient.ListWoundTypesAsync(_token, cancellation); }
        catch (Exception) { WoundTypes = Array.Empty<WoundTypeRecord>(); }
    }

    private static string Text(int? value) => value.HasValue ? value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;

    private void Fill(NpcTemplateRecord record)
    {
        StoredArea = record.Area;
        Short = record.Short;
        Long = record.Long;
        Handles = ItemTemplateWords.Join(record.Handles);
        Adjectives = ItemTemplateWords.Join(record.Adjectives);
        Plurals = ItemTemplateWords.Join(record.Plurals);
        MaxHealth = Text(record.HasMaxHealth ? record.MaxHealth : null);
        MaxStamina = Text(record.HasMaxStamina ? record.MaxStamina : null);
        MaxAlacrity = Text(record.HasMaxAlacrity ? record.MaxAlacrity : null);
        Experience = record.HasExperience ? record.Experience.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
        Strength = Text(record.HasStrength ? record.Strength : null);
        Dexterity = Text(record.HasDexterity ? record.Dexterity : null);
        Intelligence = Text(record.HasIntelligence ? record.Intelligence : null);
        Wisdom = Text(record.HasWisdom ? record.Wisdom : null);
        Constitution = Text(record.HasConstitution ? record.Constitution : null);
        Charisma = Text(record.HasCharisma ? record.Charisma : null);
        KnownSpells = string.Join('\n', record.KnownSpells);
        Stance = Stances.Contains(record.Stance) ? record.Stance : "dodge";
        InnateWeapons = record.InnateWeapons.Select(w => new InnateWeaponRow
        {
            Name = w.Name, Damage = w.Damage,
            WoundBands = w.WoundBands.Select(b => new WoundBandRow { Part = b.BodyPart, First = b.FirstRoll.ToString(System.Globalization.CultureInfo.InvariantCulture), Last = b.LastRoll.ToString(System.Globalization.CultureInfo.InvariantCulture), Wound = b.WoundType }).ToList(),
        }).ToList();
        Version = record.Version;
    }

    // A stat typed as a whole number, or null when empty. A word that is not a number is a problem named by the label.
    private int? Number(string label, string? text, List<string> problems)
    {
        var typed = (text ?? string.Empty).Trim();
        if (typed.Length == 0) { return null; }
        if (int.TryParse(typed, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)) { return n; }
        problems.Add(label + ": must be a whole number, 0 or more.");
        return null;
    }

    // Problems of the innate weapons the page can see before sending: the same rules as core's InnateWeapon.Check and WoundBand.Check.
    private IReadOnlyList<string> InnateWeaponProblems()
    {
        var problems = new List<string>();
        for (var i = 0; i < InnateWeapons.Count; i++)
        {
            var weapon = InnateWeapons[i];
            weapon.Problem = null;
            if (string.IsNullOrWhiteSpace(weapon.Name)) { weapon.Problem = "Innate weapon " + (i + 1) + ": a weapon needs a name."; }
            else if (Damages.All(d => d.Value != weapon.Damage)) { weapon.Problem = "Innate weapon " + (i + 1) + ": choose a damage of " + string.Join(", ", Damages.Select(d => d.Value)) + "."; }
            if (weapon.Problem != null) { problems.Add(weapon.Problem); }
            for (var j = 0; j < weapon.WoundBands.Count; j++)
            {
                var band = weapon.WoundBands[j];
                band.Problem = null;
                string? problem = null;
                if (band.Part != AnyPart && !BodyPartNames.Contains(band.Part)) { problem = "choose a body part (" + string.Join(", ", BodyPartNames) + ") or 'any'."; }
                else if (!band.FirstRoll.HasValue || !band.LastRoll.HasValue || band.FirstRoll > ItemTemplateEditPresenter.HighestRoll || band.LastRoll > ItemTemplateEditPresenter.HighestRoll)
                {
                    problem = "the rolls must be whole numbers from " + ItemTemplateEditPresenter.LowestRoll + " to " + ItemTemplateEditPresenter.HighestRoll + ".";
                }
                else if (band.FirstRoll > band.LastRoll) { problem = "the first roll cannot be above the last roll."; }
                if (problem != null) { band.Problem = "Innate weapon " + (i + 1) + ", wound band " + (j + 1) + ": " + problem; problems.Add(band.Problem); }
            }
        }
        return problems;
    }

    public async Task<NpcTemplateEditOutcome> SaveAsync(CancellationToken cancellation = default)
    {
        Error = null;
        Notice = null;
        Problems.Clear();

        var numbers = new List<string>();
        var maxHealth = Number("Max health", MaxHealth, numbers);
        var maxStamina = Number("Max stamina", MaxStamina, numbers);
        var maxAlacrity = Number("Max alacrity", MaxAlacrity, numbers);
        var strength = Number("Strength", Strength, numbers);
        var dexterity = Number("Dexterity", Dexterity, numbers);
        var intelligence = Number("Intelligence", Intelligence, numbers);
        var wisdom = Number("Wisdom", Wisdom, numbers);
        var constitution = Number("Constitution", Constitution, numbers);
        var charisma = Number("Charisma", Charisma, numbers);
        long? experience = null;
        var typedExperience = (Experience ?? string.Empty).Trim();
        if (typedExperience.Length > 0)
        {
            if (long.TryParse(typedExperience, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var e)) { experience = e; }
            else { numbers.Add("Experience: must be a whole number, 0 or more."); }
        }
        Problems.AddRange(numbers);
        Problems.AddRange(InnateWeaponProblems());
        if (Problems.Count > 0) { return NpcTemplateEditOutcome.Invalid; }

        var record = new NpcTemplateRecord { Id = FullId, Area = Area, Short = Short ?? string.Empty, Long = Long ?? string.Empty };
        record.Handles.AddRange(ItemTemplateWords.Split(Handles));
        record.Adjectives.AddRange(ItemTemplateWords.Split(Adjectives));
        record.Plurals.AddRange(ItemTemplateWords.Split(Plurals));
        if (maxHealth.HasValue) { record.MaxHealth = maxHealth.Value; }
        if (maxStamina.HasValue) { record.MaxStamina = maxStamina.Value; }
        if (maxAlacrity.HasValue) { record.MaxAlacrity = maxAlacrity.Value; }
        if (experience.HasValue) { record.Experience = experience.Value; }
        if (strength.HasValue) { record.Strength = strength.Value; }
        if (dexterity.HasValue) { record.Dexterity = dexterity.Value; }
        if (intelligence.HasValue) { record.Intelligence = intelligence.Value; }
        if (wisdom.HasValue) { record.Wisdom = wisdom.Value; }
        if (constitution.HasValue) { record.Constitution = constitution.Value; }
        if (charisma.HasValue) { record.Charisma = charisma.Value; }
        record.Stance = Stance;
        record.KnownSpells.AddRange((KnownSpells ?? string.Empty).Split('\n').Select(w => w.Trim()).Where(w => w.Length > 0));
        foreach (var weapon in InnateWeapons)
        {
            var innate = new InnateWeaponRecord { Name = weapon.Name.Trim(), Damage = weapon.Damage };
            innate.WoundBands.AddRange(weapon.WoundBands.Select(b => new WoundBandRecord { BodyPart = b.Part, FirstRoll = b.FirstRoll!.Value, LastRoll = b.LastRoll!.Value, WoundType = b.Wound }));
            record.InnateWeapons.Add(innate);
        }

        try
        {
            var reply = IsNew ? await _npcTemplateClient.CreateNpcTemplateAsync(_token, record, cancellation) : await _npcTemplateClient.UpdateNpcTemplateAsync(_token, record, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    Notice = IsNew ? "NPC template created." : "NPC template saved.";
                    return NpcTemplateEditOutcome.Ok;
                case AdminResult.NoChange:
                    Notice = "Nothing was changed.";
                    return NpcTemplateEditOutcome.NoChange;
                case AdminResult.Invalid:
                    foreach (var e in reply.Errors) { Problems.Add(string.IsNullOrEmpty(e.Field) ? e.Message : e.Field + ": " + e.Message); }
                    if (Problems.Count == 0) { Error = NpcTemplateListPresenter.FailedError; }
                    return NpcTemplateEditOutcome.Invalid;
                case AdminResult.AlreadyExists: Error = ExistsError; return NpcTemplateEditOutcome.Failed;
                case AdminResult.NotFound: return Gone(NpcTemplateMissing.NotFound, GoneText);
                case AdminResult.Refused: Error = string.IsNullOrWhiteSpace(reply.Message) ? NpcTemplateListPresenter.FailedError : reply.Message; return NpcTemplateEditOutcome.Failed;
                case AdminResult.AuditFailed: Error = ItemTemplateListPresenter.AuditFailedError; return NpcTemplateEditOutcome.Failed;
                case AdminResult.Forbidden: Error = NpcTemplateListPresenter.ForbiddenError; return NpcTemplateEditOutcome.Failed;
                default: Error = NpcTemplateListPresenter.FailedError; return NpcTemplateEditOutcome.Failed;
            }
        }
        catch (CoreUnavailableException) { Error = NpcTemplateListPresenter.UnavailableError; return NpcTemplateEditOutcome.Failed; }
        catch (CoreRefusedException) { Error = NpcTemplateListPresenter.ForbiddenError; return NpcTemplateEditOutcome.Failed; }
        catch (Exception) { Error = NpcTemplateListPresenter.FailedError; return NpcTemplateEditOutcome.Failed; }
    }

    private NpcTemplateEditOutcome Gone(NpcTemplateMissing why, string error)
    {
        Missing = why;
        Error = error;
        return NpcTemplateEditOutcome.Missing;
    }
}
