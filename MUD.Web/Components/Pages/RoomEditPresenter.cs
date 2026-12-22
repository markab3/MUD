using MUD.Contracts;
using MUD.Web.Services;

using MUD.Web.Components.Shared;
namespace MUD.Web.Components.Pages;

// Why the page shows no form: the room is gone, core cannot be reached, or the session may no longer edit rooms.
public enum RoomEditMissing { None, NotFound, Unavailable, Forbidden }

// Where the page goes after a write (Url null: stay) and the notice shown there; the page drops the draft of a finished write.
public sealed record RoomEditNext(string? Url, string? Notice);

public enum RoomEditOutcome
{
    Ok,         // done, the form shows the stored values and Notice may be set
    Problem,    // Error or Problems is set; the form stays as the user left it
    Missing,    // Missing says why; the form is not shown
    Moved,      // the room has a new key: NewKey
    Deleted,    // the room is gone
}

// The room edit logic (moved from RoomEditModel), free of HttpContext, ModelState, TempData and IActionResult. Core validates, audits and
// applies the edit (last write wins, D30). All messages are fixed strings; nothing from an exception is echoed. The room key and the token come
// from the constructor (route and circuit) only, so the form cannot redirect a save to another room.
public sealed class RoomEditPresenter
{
    // Web-only guard on form size; core applies the same limit (AdminRoomValidator.MaxExits).
    public const int MaxFormExits = 32;
    // Same limit as core (AdminFeatureValidator.MaxFeatures).
    public const int MaxFormFeatures = 64;

    private readonly IAreaClient _areaClient;
    private readonly IBehaviorClient _behaviorClient;
    private readonly IGenerationClient _generationClient;
    private readonly IRoomClient _roomClient;
    private readonly string _token;

    public RoomEditPresenter(IAreaClient areaClient, IBehaviorClient behaviorClient, IGenerationClient generationClient, IRoomClient roomClient, string token, string key)
    {
        _areaClient = areaClient; _behaviorClient = behaviorClient; _generationClient = generationClient; _roomClient = roomClient;
        _token = token;
        Key = key;
    }

    // Never settable from the form: the key comes from the route only.
    public string Key { get; }

    public string? Short { get; set; }
    public string? Long { get; set; }
    public string? NightDescription { get; set; }
    public bool Outside { get; set; }
    // Null when the field is empty: that blocks the save with a plain sentence (core judges the range).
    public int? Light { get; set; } = 120;
    public string? SunsetMessage { get; set; }
    public string? SunriseMessage { get; set; }
    public string? Area { get; set; }
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? Z { get; set; }
    public bool ConfirmDangling { get; set; }
    public List<ExitInput> Exits { get; set; } = new();
    public List<FeatureInput> Features { get; set; } = new();
    // The type of the room (specs/ROOM_FILES.md section 4a): the word of a RoomKindChoice. The page offers the type select with it.
    private string _kind = "room";
    // The type as it was stored, to say what a change drops.
    private string _storedKind = "room";

    public string Kind
    {
        get => _kind;
        set => _kind = string.IsNullOrEmpty(value) ? "room" : value;
    }

    // The choice of the current type; null for a word that is not a kind.
    public RoomKindChoice? Choice => RoomKindChoice.Of(Kind);

    // A plain sentence shown before saving when the type of the room is changed and the room holds what the new type does not own; null otherwise.
    public string? KindChangeNote
    {
        get
        {
            // A bank that holds money does not become another type (core refuses it); say so before saving (chosen).
            if (Choice != null && Kind != _storedKind && _storedKind == "bank" && VaultTotal > 0)
            {
                return "This bank cannot become a " + Choice.Label.ToLowerInvariant() + ": the vault holds " + VaultTotal + " gold in " + Accounts + (Accounts == 1 ? " account." : " accounts.");
            }
            if (Choice == null || Kind == _storedKind || !RoomKindChoice.Of(_storedKind)!.OwnsShop || Choice.OwnsShop) { return null; }
            return "Saving this room as a " + Choice.Label.ToLowerInvariant() + " keeps its descriptions, exits, features and behaviors and drops the fields that type does not own: the shop's prices, starting stock and the stock in the shop (" + ItemsInStock + " in stock now).";
        }
    }

    // The Shop section (specs/SHOPS.md), only for the shop type: the two price percents and the STARTING stock as typed. Core makes the items only the first time.
    public bool IsShop
    {
        get => Choice?.OwnsShop == true;
        set => Kind = value ? "shop" : "room";
    }
    // The Bank section (specs/BANKS.md), only for the bank type: what the vault holds and how many depositors have a balance, as stored (read-only).
    public bool IsBank => Kind == "bank";
    public long VaultTotal { get; private set; }
    public int Accounts { get; private set; }
    public string? SellPercent { get; set; } = "100";
    public string? BuyPercent { get; set; } = "50";
    public List<ShopStockInput> ShopStock { get; set; } = new();
    public int ItemsInStock { get; private set; }
    // The item templates a stock line can name, read when the page loads. Empty when they could not be read.
    public IReadOnlyList<ItemTemplateRecord> ShopTemplates { get; private set; } = Array.Empty<ItemTemplateRecord>();

    public async Task LoadShopTemplatesAsync(IItemTemplateClient client, CancellationToken cancellation = default)
    {
        try { ShopTemplates = (await client.ListItemTemplatesAsync(_token, null, cancellation)).OrderBy(t => t.Id, StringComparer.Ordinal).ToList(); }
        catch (Exception) { ShopTemplates = Array.Empty<ItemTemplateRecord>(); }
    }

    public const int MaxShopLines = 50;

    public void AddShopLine() { ClearMessages(); if (ShopStock.Count < MaxShopLines) { ShopStock.Add(new ShopStockInput { Template = ShopTemplates.FirstOrDefault()?.Id }); } }

    public void RemoveShopLine(int index) { ClearMessages(); if (index >= 0 && index < ShopStock.Count) { ShopStock.RemoveAt(index); } }
    public string? NewArea { get; set; }
    public string? NewLocalKey { get; set; }

    public string? Error { get; private set; }
    public string? Notice { get; set; }
    public RoomEditMissing Missing { get; private set; }
    // Core's validation sentences (with "Feature N: " where it names a feature), in core's order.
    public List<string> Problems { get; } = new();
    // Core's field name for each entry of Problems (same order), so the page can open the section that holds the field.
    public List<string> ProblemFields { get; } = new();
    public string? NewKey { get; private set; }

    // Generator provenance of the loaded room (null for authored rooms). Regen and Update show only when it is set.
    public string? GenMap { get; private set; }
    public string? GenTerrain { get; private set; }
    public bool IsGenerated => GenTerrain != null;

    // Read-only views of the room's behavior entries and search entries, in core's stored order. Never sent back on save
    // (RoomEditRequest has no field for them). Empty when core is older and does not send them.
    public IReadOnlyList<BehaviorRow> Behaviors { get; private set; } = Array.Empty<BehaviorRow>();
    public IReadOnlyList<SearchRow> Searches { get; private set; } = Array.Empty<SearchRow>();
    // The (module, type) pairs core or a module provides, for the catalogue links on the behaviors. Null when the catalogue could not be read: the links are then plain.
    public HashSet<(string Module, string Type)>? Provided { get; private set; }
    // The catalogue the behaviors editor works from, read whenever the page loads. Null when it could not be read: the section is then the
    // read-only list, and a save leaves the room's behaviors alone (behaviors_set stays false), so nothing stored is lost.
    public ListBehaviorsReply? Catalogue { get; private set; }
    // The editable rows (the same entries as Behaviors, as stored until the user changes them).
    public List<BehaviorEditRow> BehaviorEdits { get; set; } = new();
    // Core's notes after the last save (a behavior that also needs a second entry).
    public IReadOnlyList<string> Warnings { get; private set; } = Array.Empty<string>();

    public bool IsMissing => Missing != RoomEditMissing.None;

    public async Task<RoomEditOutcome> LoadAsync(CancellationToken cancellation = default)
    {
        try
        {
            var room = await _roomClient.GetRoomAsync(_token, Key, cancellation);
            if (room == null) { return NotFoundPage(); }
            Load(room);
            Provided = await LoadProvidedAsync(cancellation);
            return RoomEditOutcome.Ok;
        }
        catch (CoreUnavailableException) { return UnavailablePage(); }
        catch (CoreRefusedException) { return ForbiddenPage(); }
    }

    // Best effort: the room page never fails because the catalogue could not be read.
    private async Task<HashSet<(string Module, string Type)>?> LoadProvidedAsync(CancellationToken cancellation)
    {
        try
        {
            Catalogue = await _behaviorClient.ListBehaviorsAsync(_token, cancellation);
            return BehaviorsPresenter.ProvidedKeys(Catalogue);
        }
        catch (Exception) { Catalogue = null; return null; }
    }

    public async Task<RoomEditOutcome> SaveAsync(CancellationToken cancellation = default)
    {
        Reset();
        TrimExits();
        TrimFeatures();
        if (Light == null)
        {
            Problems.Add(Messages.RoomLightInvalid);
            ProblemFields.Add("Light");
            return RoomEditOutcome.Problem;
        }
        // JSON that does not parse blocks the save and names the entry; everything else is core's to judge.
        if (Catalogue != null)
        {
            foreach (var (index, message) in BehaviorEditorModel.JsonProblems(BehaviorEdits))
            {
                Problems.Add(message);
                ProblemFields.Add("Behaviors[" + index + "].Config");
                BehaviorEdits[index].Problem = message;
                BehaviorEdits[index].Generation++;
            }
            if (Problems.Count > 0) { return RoomEditOutcome.Problem; }
        }
        if (Choice == null)
        {
            Problems.Add("Room type: choose one of " + string.Join(", ", RoomKindChoice.All.Select(k => k.Label.ToLowerInvariant())) + ".");
            ProblemFields.Add("Kind");
            return RoomEditOutcome.Problem;
        }
        if (IsShop)
        {
            var shopWholeNumbers = int.TryParse((SellPercent ?? string.Empty).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _) && int.TryParse((BuyPercent ?? string.Empty).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)
                && ShopStock.All(l => int.TryParse((l.Count ?? string.Empty).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _));
            if (!shopWholeNumbers)
            {
                Problems.Add(Messages.RoomShopNumbers);
                ProblemFields.Add("Shop");
                return RoomEditOutcome.Problem;
            }
        }
        try
        {
            var request = new RoomEditRequest
            {
                Key = Key,
                ShortDescription = Short ?? string.Empty,
                LongDescription = Long ?? string.Empty,
                Area = Area ?? string.Empty,
                ConfirmDangling = ConfirmDangling,
                // Always sent, so presence is set: the form shows these fields, so what it holds is what is saved.
                NightDescription = (NightDescription ?? string.Empty).Trim(),
                Outside = Outside,
                Light = Light.Value,
                SunsetMessage = (SunsetMessage ?? string.Empty).Trim(),
                SunriseMessage = (SunriseMessage ?? string.Empty).Trim(),
                Kind = Kind,
            };
            if (X.HasValue) { request.X = X.Value; }
            if (Y.HasValue) { request.Y = Y.Value; }
            if (Z.HasValue) { request.Z = Z.Value; }
            request.Exits.AddRange(Exits.Select(ToExit));
            // The Shop section shows only for the shop type, so a shop sends what the section holds; another type sends no shop (core drops it with the type change).
            if (IsShop)
            {
                request.ShopSet = true;
                request.Shop = new RoomShop { SellPercent = int.Parse(SellPercent!.Trim(), System.Globalization.CultureInfo.InvariantCulture), BuyPercent = int.Parse(BuyPercent!.Trim(), System.Globalization.CultureInfo.InvariantCulture) };
                request.Shop.StartingStock.AddRange(ShopStock.Select(l => new ShopStockLine { Template = (l.Template ?? string.Empty).Trim(), Count = int.Parse(l.Count!.Trim(), System.Globalization.CultureInfo.InvariantCulture) }));
            }
            // The whole list in page order: core replaces the Features and keeps the behavior config of those matched by short.
            request.FeaturesPresent = true;
            request.Features.AddRange(Features.Select(ToFeature));
            // The whole list in page order, only when the editor could work from the catalogue (otherwise the stored entries stay as they are).
            if (Catalogue != null)
            {
                request.BehaviorsSet = true;
                request.Behaviors.AddRange(BehaviorEditorModel.ToWire(BehaviorEdits));
            }

            var reply = await _roomClient.UpdateRoomAsync(_token, request, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    if (reply.Room != null) { Load(reply.Room); }
                    Notice = Messages.RoomSaved;
                    Warnings = reply.Warnings.ToList();
                    return RoomEditOutcome.Ok;
                case AdminResult.NoChange:
                    if (reply.Room != null) { Load(reply.Room); }
                    Notice = Messages.RoomNoChange;
                    return RoomEditOutcome.Ok;
                case AdminResult.Invalid:
                    foreach (var e in reply.Errors) { Problems.Add(FeatureErrorText(e)); ProblemFields.Add(e.Field ?? string.Empty); }
                    BehaviorEditorModel.MarkProblems(BehaviorEdits, reply.Errors);
                    return RoomEditOutcome.Problem;
                case AdminResult.NotFound:
                    return NotFoundPage();
                case AdminResult.AuditFailed:
                    return Fail(Messages.RoomAuditFailed);
                case AdminResult.Forbidden:
                    return Fail(Messages.RoomForbidden);
                default:
                    return Fail(Messages.RoomSaveFailed);
            }
        }
        catch (CoreUnavailableException) { return Fail(Messages.Unavailable); }
        catch (CoreRefusedException) { return Fail(Messages.RoomForbidden); }
    }

    // Row edits are local to the form (no write, no core call): they change the form only.
    public void AddExit()
    {
        ClearMessages();
        if (Exits.Count < MaxFormExits) { Exits.Add(new ExitInput()); }
    }

    public void RemoveExit(int index)
    {
        ClearMessages();
        if (index >= 0 && index < Exits.Count) { Exits.RemoveAt(index); }
    }

    // "Link Adjacent Rooms": adds exits to the form only (no write, no core call). The user reviews them and presses Save.
    public LinkAdjacentResult LinkAdjacent(IReadOnlyList<RoomRecord> rooms)
    {
        ClearMessages();
        Exits ??= new List<ExitInput>();
        var plan = AdjacentRoomLinker.Plan(Key, Area, X, Y, Z, rooms, Exits.Where(e => e != null).Select(e => e.Dir));
        var added = new List<ExitInput>();
        var skipped = 0;
        foreach (var exit in plan.Add)
        {
            if (Exits.Count >= MaxFormExits) { skipped++; continue; }
            var input = new ExitInput { Dir = exit.Name, To = exit.To };
            Exits.Add(input);
            added.Add(input);
        }
        return new LinkAdjacentResult(added, skipped, plan.Conflicts);
    }

    public void AddFeature()
    {
        ClearMessages();
        TrimFeatures();
        if (Features.Count < MaxFormFeatures) { Features.Add(new FeatureInput()); }
    }

    public void RemoveFeature(int index)
    {
        ClearMessages();
        TrimFeatures();
        if (index >= 0 && index < Features.Count) { Features.RemoveAt(index); }
    }

    public void MoveFeatureUp(int index) => MoveFeature(index, -1);

    public void MoveFeatureDown(int index) => MoveFeature(index, 1);

    // Swaps a feature row with its neighbour in the form.
    private void MoveFeature(int index, int step)
    {
        ClearMessages();
        TrimFeatures();
        var target = index + step;
        if (index >= 0 && index < Features.Count && target >= 0 && target < Features.Count)
        {
            (Features[index], Features[target]) = (Features[target], Features[index]);
        }
    }

    // The area records for the move form's dropdown; none when core cannot answer.
    public async Task<IReadOnlyList<AreaRecord>> GetAreasAsync(CancellationToken cancellation = default)
    {
        try
        {
            return (await _areaClient.ListAreasAsync(_token, cancellation)).OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
        }
        catch (CoreUnavailableException) { return Array.Empty<AreaRecord>(); }
        catch (CoreRefusedException) { return Array.Empty<AreaRecord>(); }
    }

    // ---- what the page keeps between renders: areas, the open sections, the draft offer, the link-adjacent marks, the regen confirmation, the back link

    private IReadOnlyList<AreaRecord> _areas = Array.Empty<AreaRecord>();
    private RoomEditDraft? _stored;

    public RoomEditSections Sections { get; } = new();

    // The browser's saved draft, offered to the user when it differs from what core returned.
    public RoomEditDraft? DraftOffer { get; private set; }

    // Back to the world: the area and level the room is stored on (not unsaved form edits), centred on the room. No area: the bare world page.
    public string BackUrl { get; private set; } = WebRoutes.World;

    // The regen button asks first.
    public bool ConfirmRegen { get; private set; }

    public void AskRegen() => ConfirmRegen = true;

    public void CancelRegen() => ConfirmRegen = false;

    // "Link Adjacent Rooms": the added rows stay marked until a save succeeds or a draft replaces the rows.
    public HashSet<ExitInput> NewExits { get; } = new(ReferenceEqualityComparer.Instance);
    public string? LinkStatus { get; private set; }
    public IReadOnlyList<string> LinkWarnings { get; private set; } = Array.Empty<string>();

    public IReadOnlyList<AreaRecord> Areas => _areas;

    public async Task LoadAreasAsync(CancellationToken cancellation = default) => _areas = await GetAreasAsync(cancellation);

    // "prefix - Name": the prefix is what the key starts with, the name says which region it is.
    public static string AreaLabel(AreaRecord a) => string.IsNullOrWhiteSpace(a.Name) ? a.Id : a.Id + " - " + a.Name;

    public string AreaText(string? area) =>
        string.IsNullOrEmpty(area) ? "(none)" : _areas.FirstOrDefault(a => a.Id == area) is { } a ? AreaLabel(a) : area;

    // The form as the draft sees it; null while there is no form.
    public RoomEditDraft? Snapshot() => IsMissing ? null : RoomEditDraft.From(this);

    // What core gave us last: the draft is not worth keeping while it equals this. Also fixes the back link to the room's stored area and level.
    public void RememberStored()
    {
        _stored = Snapshot();
        var area = (Area ?? string.Empty).Trim();
        BackUrl = area.Length == 0 ? WebRoutes.World : WebRoutes.WorldFor(area, Z ?? 0, null, null, Key);
    }

    public bool MatchesStored(RoomEditDraft snapshot) => _stored != null && snapshot.SameAs(_stored);

    // Offers a draft the browser had, when it differs from the stored form. An old draft has no behavior rows: it is compared as if it carried the stored ones.
    public bool OfferDraft(RoomEditDraft? draft)
    {
        if (draft != null && draft.Behaviors == null && _stored != null) { draft.Behaviors = _stored.Behaviors; }
        if (draft != null && draft.Kind == null && _stored != null) { draft.Kind = _stored.Kind; }
        if (draft != null && !draft.ShopSet && _stored != null) { draft.IsShop = _stored.IsShop; draft.SellPercent = _stored.SellPercent; draft.BuyPercent = _stored.BuyPercent; draft.ShopStock = _stored.ShopStock; }
        if (draft == null || _stored == null || draft.SameAs(_stored)) { return false; }
        DraftOffer = draft;
        return true;
    }

    public void DropDraftOffer() => DraftOffer = null;

    public void RestoreDraft()
    {
        var d = DraftOffer;
        DraftOffer = null;
        if (d == null) { return; }
        Short = d.Short; Long = d.Long;
        // A draft from before these fields existed has them null: the stored values stay.
        if (d.Outside != null) { Outside = d.Outside.Value; }
        if (d.LightSet) { Light = d.Light; }
        if (d.NightDescription != null) { NightDescription = d.NightDescription; }
        if (d.SunsetMessage != null) { SunsetMessage = d.SunsetMessage; }
        if (d.SunriseMessage != null) { SunriseMessage = d.SunriseMessage; }
        X = d.X; Y = d.Y; Z = d.Z;
        ConfirmDangling = d.ConfirmDangling;
        Exits = (d.Exits ?? new()).Where(e => e != null).Take(MaxFormExits).ToList();
        NewExits.Clear();
        LinkStatus = null;
        LinkWarnings = Array.Empty<string>();
        Features = (d.Features ?? new()).Where(f => f != null).Take(MaxFormFeatures).ToList();
        // A draft from before the Shop section has ShopSet false: the stored shop stays.
        // A draft from before the room type has none (null): the stored type stays.
        if (d.Kind != null) { Kind = d.Kind; }
        if (d.ShopSet) { SellPercent = d.SellPercent; BuyPercent = d.BuyPercent; ShopStock = (d.ShopStock ?? new()).Where(l => l != null).Take(MaxShopLines).ToList(); }
        // A draft from before the editor has no rows (null): the stored rows stay.
        if (d.Behaviors != null) { BehaviorEdits = d.Behaviors.Where(b => b != null).Take(64).Select(b => b.ToRow()).ToList(); }
    }

    public void ClearLinkWarnings() => LinkWarnings = Array.Empty<string>();

    // "Link Adjacent Rooms" over the room list the page fetched (null: it could not be read). Changes the form only, no write.
    // True when rows were added, so the page keeps a draft.
    public bool LinkAdjacentRooms(IReadOnlyList<RoomRecord>? rooms)
    {
        if (rooms == null) { LinkStatus = Messages.LinkAdjacentUnavailable; return false; }
        var result = LinkAdjacent(rooms);
        foreach (var e in result.Added) { NewExits.Add(e); }
        LinkStatus = result.Status;
        LinkWarnings = result.Warnings.ToList();
        return result.Added.Count > 0;
    }

    // What a finished write means for the page: the marks, the sections, the stored form, and where to go (null: stay) with which notice.
    // Saved (Ok with mapAfterOk): the map of the level the room is on now, with the saved notice. Moved: the room under its new key. Deleted: the world.
    public RoomEditNext? Settle(RoomEditOutcome outcome, string origin, bool mapAfterOk)
    {
        switch (outcome)
        {
            case RoomEditOutcome.Problem:
                OpenSectionsForProblems(origin);
                return null;
            case RoomEditOutcome.Ok:
                NewExits.Clear();
                RememberStored();
                return mapAfterOk ? new RoomEditNext(BackUrl, Notice ?? Messages.RoomSaved) : new RoomEditNext(null, null);
            case RoomEditOutcome.Moved:
                return new RoomEditNext(WebRoutes.RoomEdit(NewKey ?? Key), Notice ?? Messages.RoomMoved);
            case RoomEditOutcome.Deleted:
                return new RoomEditNext(WebRoutes.World, Messages.RoomDeleted);
            default:
                return null;
        }
    }

    private void OpenSectionsForProblems(string origin)
    {
        if (Error == null && Problems.Count == 0) { return; }
        Sections.ForceOpen(RoomEditSections.Basics);
        Sections.ForceOpen(origin);
        foreach (var field in ProblemFields) { Sections.ForceOpen(RoomEditSections.SectionOfField(field)); }
    }

    // Gives the room a new key (area prefix and/or local key). Players inside, contents and exits that led here follow it.
    public async Task<RoomEditOutcome> MoveAsync(CancellationToken cancellation = default)
    {
        Reset();
        try
        {
            var reply = await _roomClient.MoveRoomAsync(_token, Key, (NewArea ?? string.Empty).Trim(), (NewLocalKey ?? string.Empty).Trim(), cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    Notice = string.IsNullOrEmpty(reply.Message) ? Messages.RoomMoved : reply.Message;
                    NewKey = reply.Room?.Key ?? Key;
                    return RoomEditOutcome.Moved;
                case AdminResult.NoChange:
                    Notice = Messages.RoomNoChange;
                    break;
                case AdminResult.Invalid:
                    foreach (var e in reply.Errors) { Problems.Add(e.Message); ProblemFields.Add(e.Field ?? string.Empty); }
                    break;
                case AdminResult.AlreadyExists:
                    Error = Messages.RoomKeyExists;
                    break;
                case AdminResult.Refused:
                    Error = string.IsNullOrEmpty(reply.Message) ? Messages.RoomSaveFailed : reply.Message;
                    break;
                case AdminResult.NotFound:
                    return NotFoundPage();
                case AdminResult.AuditFailed:
                    Error = Messages.RoomAuditFailed;
                    break;
                case AdminResult.Forbidden:
                    Error = Messages.RoomForbidden;
                    break;
                default:
                    Error = Messages.RoomSaveFailed;
                    break;
            }
            return await ReloadAfterError();
        }
        catch (CoreUnavailableException) { return UnavailablePage(); }
        catch (CoreRefusedException) { return ForbiddenPage(); }
    }

    // Regen: throws away hand edits by design (no lock). The component asks first (Messages.RegenWarning); core is authoritative.
    public Task<RoomEditOutcome> RegenAsync(CancellationToken cancellation = default) => RunGeneration(regen: true, cancellation);

    // Update: rewrites only features that came from a library template, when the template is newer. Never touches the description.
    public Task<RoomEditOutcome> UpdateAsync(CancellationToken cancellation = default) => RunGeneration(regen: false, cancellation);

    private async Task<RoomEditOutcome> RunGeneration(bool regen, CancellationToken cancellation)
    {
        Reset();
        try
        {
            var reply = regen ? await _generationClient.RegenerateRoomsAsync(_token, Key, cancellation) : await _generationClient.UpdateRoomsAsync(_token, Key, cancellation);
            var line = reply.Rooms.FirstOrDefault();
            if (line != null && line.Outcome == RoomGenOutcome.RoomGenNotGenerated)
            {
                Error = Messages.RoomNotGenerated;
            }
            else
            {
                switch (reply.Result)
                {
                    case AdminResult.Ok:
                    case AdminResult.NoChange:
                        Notice = GenerationNotice(reply, regen);
                        break;
                    case AdminResult.NotFound: return NotFoundPage();
                    case AdminResult.Refused: Error = Messages.LibraryUnavailable; break;
                    case AdminResult.AuditFailed: Error = Messages.RoomAuditFailed; break;
                    case AdminResult.Forbidden: Error = Messages.RoomForbidden; break;
                    default: Error = regen ? Messages.RegenFailed : Messages.UpdateFailed; break;
                }
            }
            return await ReloadAfterError();
        }
        catch (CoreUnavailableException) { return UnavailablePage(); }
        catch (CoreRefusedException) { return ForbiddenPage(); }
    }

    // Fixed wording around core's counts; nothing else from the reply is echoed.
    public static string GenerationNotice(GenerationReply reply, bool regen) => regen
        ? "Regenerated: " + reply.UpdatedCount + " room replaced, " + reply.UnchangedCount + " unchanged."
        : "Updated: " + reply.UpdatedCount + " features updated, " + reply.UnchangedCount + " already current, " + reply.DeletedTemplateCount + " whose template was deleted (left as they are).";

    public async Task<RoomEditOutcome> DeleteAsync(CancellationToken cancellation = default)
    {
        Reset();
        try
        {
            var reply = await _roomClient.DeleteRoomAsync(_token, Key, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    Notice = Messages.RoomDeleted;
                    return RoomEditOutcome.Deleted;
                case AdminResult.Refused:
                    // Core's fixed sentence; it never contains stored values.
                    Error = string.IsNullOrEmpty(reply.Message) ? Messages.RoomSaveFailed : reply.Message;
                    return await ReloadAfterError();
                case AdminResult.NotFound:
                    return NotFoundPage();
                case AdminResult.AuditFailed:
                    Error = Messages.RoomAuditFailed;
                    return await ReloadAfterError();
                case AdminResult.Forbidden:
                    Error = Messages.RoomForbidden;
                    return await ReloadAfterError();
                default:
                    Error = Messages.RoomSaveFailed;
                    return await ReloadAfterError();
            }
        }
        catch (CoreUnavailableException) { return UnavailablePage(); }
        catch (CoreRefusedException) { return ForbiddenPage(); }
    }

    // After a refused action the form shows the stored values again. A pending Error or Notice is kept; the problem list is cleared by the reload only on success paths.
    private async Task<RoomEditOutcome> ReloadAfterError()
    {
        var error = Error;
        var notice = Notice;
        var problems = Problems.ToList();
        var fields = ProblemFields.ToList();
        try
        {
            var room = await _roomClient.GetRoomAsync(_token, Key);
            if (room == null) { return NotFoundPage(); }
            Load(room);
            Provided = await LoadProvidedAsync(default);
            Error = error;
            Notice = notice;
            Problems.Clear();
            Problems.AddRange(problems);
            ProblemFields.Clear();
            ProblemFields.AddRange(fields);
            return error != null || problems.Count > 0 ? RoomEditOutcome.Problem : RoomEditOutcome.Ok;
        }
        catch (CoreUnavailableException) { return UnavailablePage(); }
        catch (CoreRefusedException) { return ForbiddenPage(); }
    }

    private RoomEditOutcome Fail(string message)
    {
        Error = message;
        return RoomEditOutcome.Problem;
    }

    private RoomEditOutcome NotFoundPage() => MissingPage(RoomEditMissing.NotFound, Messages.RoomNotFound);

    private RoomEditOutcome UnavailablePage() => MissingPage(RoomEditMissing.Unavailable, Messages.Unavailable);

    private RoomEditOutcome ForbiddenPage() => MissingPage(RoomEditMissing.Forbidden, Messages.RoomForbidden);

    private RoomEditOutcome MissingPage(RoomEditMissing why, string message)
    {
        Missing = why;
        Error = message;
        return RoomEditOutcome.Missing;
    }

    private void Reset()
    {
        Error = null;
        Notice = null;
        NewKey = null;
        Warnings = Array.Empty<string>();
        Problems.Clear();
        ProblemFields.Clear();
    }

    private void ClearMessages()
    {
        Problems.Clear();
        ProblemFields.Clear();
    }

    private static RoomExit ToExit(ExitInput e) => new() { Name = (e.Dir ?? string.Empty).Trim(), To = (e.To ?? string.Empty).Trim() };

    private static RoomFeature ToFeature(FeatureInput f)
    {
        var feature = new RoomFeature
        {
            Short = (f.Short ?? string.Empty).Trim(),
            Long = (f.Long ?? string.Empty).Trim(),
            NightDescription = (f.NightDescription ?? string.Empty).Trim(),
            RoomLine = (f.RoomLine ?? string.Empty).Trim(),
        };
        feature.Handles.AddRange(SplitWords(f.Handles));
        feature.Adjectives.AddRange(SplitWords(f.Adjectives));
        feature.Plurals.AddRange(SplitWords(f.Plurals));
        return feature;
    }

    // Words are separated by commas and/or white space; empty pieces are dropped.
    public static IEnumerable<string> SplitWords(string? text) =>
        (text ?? string.Empty).Split(new[] { ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

    // Core names a feature error "Features[i].Field"; say which feature (1-based, as on the page). The text stays core's fixed sentence.
    private static string FeatureErrorText(FieldError e)
    {
        var m = System.Text.RegularExpressions.Regex.Match(e.Field ?? string.Empty, @"^Features\[(\d+)\]\.");
        return m.Success && int.TryParse(m.Groups[1].Value, out var i) ? "Feature " + (i + 1) + ": " + e.Message : e.Message;
    }

    private void TrimFeatures()
    {
        Features ??= new List<FeatureInput>();
        if (Features.Count > MaxFormFeatures) { Features = Features.Take(MaxFormFeatures).ToList(); }
        Features = Features.Where(f => f != null).ToList();
    }

    private void TrimExits()
    {
        Exits ??= new List<ExitInput>();
        if (Exits.Count > MaxFormExits) { Exits = Exits.Take(MaxFormExits).ToList(); }
        Exits = Exits.Where(e => e != null).ToList();
    }

    // Core sends compact JSON. Indent it for reading; text that is not valid JSON is shown as it came.
    public static string PrettyJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return "{}"; }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return System.Text.Json.JsonSerializer.Serialize(doc.RootElement, new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
        }
        catch (System.Text.Json.JsonException) { return json; }
    }

    private void Load(RoomDetail room)
    {
        Behaviors = room.Behaviors.Select(b => new BehaviorRow(b.Hook, b.Module, b.Type, b.Priority, PrettyJson(b.ConfigJson))).ToList();
        BehaviorEdits = BehaviorEditorModel.FromWire(room.Behaviors);
        Searches = room.Searches.Select(x => new SearchRow(x.Id, x.Target, x.RefreshMs, x.RewardShort, x.Discovery == null ? null : new SearchDiscoveryRow(x.Discovery.Id, x.Discovery.Found, x.Discovery.Again))).ToList();
        var dot = room.Key.IndexOf('.');
        NewArea ??= dot > 0 ? room.Key.Substring(0, dot) : room.Area;
        NewLocalKey ??= dot > 0 ? room.Key.Substring(dot + 1) : room.Key;

        GenMap = room.Gen?.Map;
        GenTerrain = room.Gen?.Terrain;
        Short = room.ShortDescription;
        Long = room.LongDescription;
        NightDescription = room.NightDescription;
        Outside = room.Outside;
        Light = room.Light;
        SunsetMessage = room.SunsetMessage;
        SunriseMessage = room.SunriseMessage;
        Area = room.Area;
        X = room.HasX ? room.X : null;
        Y = room.HasY ? room.Y : null;
        Z = room.HasZ ? room.Z : null;
        ConfirmDangling = false;
        Exits = room.Exits.Select(e => new ExitInput { Dir = e.Name, To = e.To }).ToList();
        Kind = room.Kind;
        _storedKind = Kind;
        SellPercent = (room.Shop?.SellPercent ?? 100).ToString(System.Globalization.CultureInfo.InvariantCulture);
        BuyPercent = (room.Shop?.BuyPercent ?? 50).ToString(System.Globalization.CultureInfo.InvariantCulture);
        ShopStock = (room.Shop?.StartingStock ?? new Google.Protobuf.Collections.RepeatedField<ShopStockLine>()).Select(l => new ShopStockInput { Template = l.Template, Count = l.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) }).ToList();
        ItemsInStock = room.Shop?.ItemsInStock ?? 0;
        VaultTotal = room.Bank?.VaultTotal ?? 0;
        Accounts = room.Bank?.Accounts ?? 0;
        Features = room.Features.Select(f => new FeatureInput
        {
            Short = f.Short, Long = f.Long, NightDescription = f.NightDescription, RoomLine = f.RoomLine,
            Handles = string.Join(", ", f.Handles), Adjectives = string.Join(", ", f.Adjectives), Plurals = string.Join(", ", f.Plurals),
        }).ToList();
    }
}

/// <summary>The outcome of "Link Adjacent Rooms". Status is the fixed-text line the page shows; nothing was written anywhere.</summary>
public sealed record LinkAdjacentResult(IReadOnlyList<ExitInput> Added, int NotAddedForLimit, IReadOnlyList<AdjacentConflict> Conflicts)
{
    public string Status
    {
        get
        {
            var text = Added.Count == 0
                ? Messages.LinkAdjacentNone
                : "Added " + Added.Count + (Added.Count == 1 ? " exit" : " exits") + " to the form: "
                  + string.Join(", ", Added.Select(e => e.Dir + " -> " + e.To)) + ". Save to apply.";
            if (NotAddedForLimit > 0) { text += " " + NotAddedForLimit + " more not added: the form holds at most " + RoomEditPresenter.MaxFormExits + " exits."; }
            return text;
        }
    }

    public IEnumerable<string> Warnings => Conflicts.Select(c =>
        "Not linked " + c.Direction + ": these rooms share the same coordinates: " + string.Join(", ", c.Keys) + ".");
}

/// <summary>One behavior entry of the room as shown read-only on the edit page. Config is pretty-printed JSON text.</summary>
public sealed record BehaviorRow(string Hook, string Module, string Type, int Priority, string Config);

/// <summary>One entry of the room's search component as shown read-only on the edit page.</summary>
public sealed record SearchRow(string Id, string Target, int RefreshMs, string RewardShort, SearchDiscoveryRow? Discovery = null)
{
    /// <summary>The refresh time in readable units (10 minutes, 1 hour 30 minutes, 500 ms).</summary>
    public string Cooldown => Duration(RefreshMs);

    /// <summary>One line saying what typing the search does: the reward and/or the discovery.</summary>
    public string Summary
    {
        get
        {
            var what = new List<string>();
            if (!string.IsNullOrEmpty(RewardShort)) { what.Add($"finds {RewardShort} (again after {Cooldown})"); }
            if (Discovery != null) { what.Add($"records the discovery '{Discovery.Id}' for the player (once per player)"); }
            return $"Typing `search {Target}` " + (what.Count == 0 ? "finds nothing." : string.Join(" and ", what) + ".");
        }
    }

    public static string Duration(int ms)
    {
        if (ms < 1000) { return ms + " ms"; }
        var parts = new List<string>();
        var rest = (long)ms;
        foreach (var (unit, size) in new[] { ("day", 86400000L), ("hour", 3600000L), ("minute", 60000L), ("second", 1000L) })
        {
            var n = rest / size;
            rest %= size;
            if (n > 0) { parts.Add(n + " " + unit + (n == 1 ? "" : "s")); }
        }
        if (rest > 0) { parts.Add(rest + " ms"); }
        return string.Join(" ", parts);
    }
}

/// <summary>The discovery of a search entry (per-player flag id and its two messages). Messages may be empty: core then uses a default text.</summary>
public sealed record SearchDiscoveryRow(string Id, string Found, string Again);

/// <summary>One feature row of the room edit form. Each word list is one text field: words separated by commas or spaces.</summary>
public class FeatureInput
{
    public string? Short { get; set; }
    public string? Long { get; set; }
    public string? NightDescription { get; set; }
    public string? RoomLine { get; set; }
    public string? Handles { get; set; }
    public string? Adjectives { get; set; }
    public string? Plurals { get; set; }
}

/// <summary>One line of a shop's starting stock on the room edit form: an item template key and a count, as typed.</summary>
public class ShopStockInput
{
    public string? Template { get; set; }
    public string? Count { get; set; } = "1";
}
