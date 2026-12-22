using MUD.Contracts;
using MUD.Core.Skills;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

public enum PlayerEditOutcome { Ok, NoChange, Invalid, Failed, Missing }
public enum PlayerEditMissing { None, NotFound, Unavailable, Forbidden }

// What the page does after a save: Done (the form is the stored one now, so drop the draft), then go to Url with Notice when there is a Url.
public sealed record PlayerEditNext(bool Done, string? Url, string? Notice);

// The player edit logic (moved from PlayerEditModel), free of HttpContext, ModelState and IActionResult (WEB_BLAZOR.md 4.1).
// Core applies the rules, audits every changed field and updates the live player; edits are last write wins (D30). The name key comes
// from the route only and has no setter. There is no name, inventory, equipment, location or credential member. All messages are fixed
// strings; nothing from the request or from an exception is echoed.
public sealed class PlayerEditPresenter
{
    private readonly IPlayerClient _playerClient;
    private readonly string _token;
    private readonly AccountRole _editor;

    public PlayerEditPresenter(IPlayerClient playerClient, string token, AccountRole editorRole, string nameKey)
    {
        _playerClient = playerClient;
        _token = token;
        _editor = editorRole;
        NameKey = nameKey;
    }

    public string NameKey { get; }

    // Never edited: the player as core last reported it.
    public PlayerDetail? Current { get; private set; }

    // What the signed-in editor may do to this player; decides which controls the page shows. Core re-checks every change.
    public bool CanEdit { get; private set; }
    public bool CanSetRole { get; private set; }
    public bool CanSetRetired { get; private set; }

    public string? Short { get; set; }
    public string? Long { get; set; }
    public string? Race { get; set; }
    public string? Gender { get; set; }
    public string? Class { get; set; }
    public string? Guild { get; set; }
    // The gold coins in the purse, as typed (a whole number, 0 or more).
    public string? Coins { get; set; }
    // The known commands as plain words, one per line (what the page's text box holds); core validates them against the learned commands.
    public string? KnownCommands { get; set; }

    // The skills the player has (stored, level 0 included), in the order of the game's skill list, with the level as typed. A skill with no entry
    // is one the player does not have: AddSkill gives it an entry at 0 in the form only; the save sends the whole list and core adds it. Nothing here removes one.
    public List<PlayerSkillEntry> Skills { get; set; } = new();
    public IEnumerable<Skill> AbsentSkills => Skill.All.Where(s => Skills.All(e => e.Key != s.Key));

    public void AddSkill(Skill skill)
    {
        if (Skills.Any(e => e.Key == skill.Key)) { return; }
        Skills.Add(new PlayerSkillEntry { Key = skill.Key });
        Skills = Skills.OrderBy(e => Skill.All.ToList().FindIndex(s => s.Key == e.Key)).ToList();
    }

    // Core's message about this skill's level after an Invalid reply, shown under its row; null when there is none.
    public string? SkillProblem(Skill skill) => Problems.FirstOrDefault(m => m.StartsWith("The level of " + skill.Name + " ", StringComparison.Ordinal));
    public bool IsSkillProblem(string message) => Skill.All.Any(s => message.StartsWith("The level of " + s.Name + " ", StringComparison.Ordinal));
    public bool Retired { get; set; }
    public AccountRole Role { get; set; }

    public string? Error { get; private set; }
    public string? Notice { get; set; }
    public PlayerEditMissing Missing { get; private set; }
    public bool IsMissing => Missing != PlayerEditMissing.None;

    // Core's field messages after an Invalid reply; the user's input stays in the form.
    public List<string> Problems { get; } = new();

    // True when saving would newly retire the character: the page asks for confirmation first.
    public bool WouldRetire => CanSetRetired && Retired && Current != null && !Current.Retired;

    public async Task<PlayerEditOutcome> LoadAsync(CancellationToken cancellation = default)
    {
        Error = null;
        Problems.Clear();
        try
        {
            var player = await _playerClient.GetPlayerAsync(_token, NameKey, cancellation);
            if (player == null) { return Gone(PlayerEditMissing.NotFound, Messages.PlayerNotFound); }
            Load(player);
            return PlayerEditOutcome.Ok;
        }
        catch (CoreUnavailableException) { return Gone(PlayerEditMissing.Unavailable, Messages.Unavailable); }
        catch (CoreRefusedException) { return Gone(PlayerEditMissing.Forbidden, Messages.PlayerForbidden); }
    }

    // ---- what the page keeps between renders: the form as core gave it, the draft the browser offers, the retire confirmation

    private PlayerEditDraft? _stored;

    // The browser's saved draft, offered to the user when it differs from what core returned.
    public PlayerEditDraft? DraftOffer { get; private set; }

    // Newly retiring a character asks first (touch-sized confirmation); every other save goes straight through.
    public bool ConfirmRetire { get; private set; }

    public void CancelRetire() => ConfirmRetire = false;

    // True when the save should go ahead now; false when the page must first show the retire confirmation.
    public bool Submit()
    {
        if (WouldRetire) { ConfirmRetire = true; return false; }
        return true;
    }

    // The form as the draft sees it; null while there is no form.
    public PlayerEditDraft? Snapshot() => IsMissing ? null : PlayerEditDraft.From(this);

    // What core gave us last: the draft is not worth keeping while it equals this.
    public void RememberStored() => _stored = Snapshot();

    public bool MatchesStored(PlayerEditDraft snapshot) => _stored != null && snapshot.SameAs(_stored);

    public bool OfferDraft(PlayerEditDraft? draft)
    {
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
        Short = d.Short; Long = d.Long; Race = d.Race; Gender = d.Gender; Class = d.Class; Guild = d.Guild; Coins = d.Coins; KnownCommands = d.KnownCommands;
        Skills = d.Skills.Select(s => new PlayerSkillEntry { Key = s.Key, Level = s.Level }).ToList();
        // A role or retired flag the editor may not set is not taken from a draft; core would refuse it anyway.
        if (CanSetRetired) { Retired = d.Retired; }
        if (CanSetRole) { Role = d.Role == AccountRole.Admin ? Role : d.Role; }
    }

    // Saves and says what the page does next: Done (Ok or no change: the form is the stored one now, so drop the draft) and, after Ok, the
    // parent list (the players) with the notice.
    public async Task<PlayerEditNext> SaveAndSettleAsync(CancellationToken cancellation = default)
    {
        var outcome = await SaveAsync(cancellation);
        var done = outcome is PlayerEditOutcome.Ok or PlayerEditOutcome.NoChange;
        if (done) { RememberStored(); }
        return new PlayerEditNext(done, outcome == PlayerEditOutcome.Ok ? WebRoutes.Players : null, outcome == PlayerEditOutcome.Ok ? Notice ?? Messages.PlayerSaved : null);
    }

    public async Task<PlayerEditOutcome> SaveAsync(CancellationToken cancellation = default)
    {
        Error = null;
        Notice = null;
        Problems.Clear();
        var coinsText = (Coins ?? string.Empty).Trim();
        var coins = 0;
        if (coinsText.Length > 0 && !int.TryParse(coinsText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out coins)) { Problems.Add("Coins: must be a whole number, 0 or more."); return PlayerEditOutcome.Invalid; }
        try
        {
            var request = new UpdatePlayerRequest
            {
                NameKey = NameKey,
                ShortDescription = Short ?? string.Empty,
                LongDescription = Long ?? string.Empty,
                Race = Race ?? string.Empty,
                Gender = Gender ?? string.Empty,
                Class = Class ?? string.Empty,
                Guild = Guild ?? string.Empty,
                Retired = Retired,
                Role = ToAdminRole(Role),
            };
            // Sent only when the person changed it, so a save does not overwrite what the player earned or spent meanwhile.
            if (coinsText.Length > 0 && (Current == null || coins != Current.Coins)) { request.Coins = coins; }
            request.KnownCommands.AddRange((KnownCommands ?? string.Empty).Split('\n').Select(w => w.Trim()).Where(w => w.Length > 0));
            request.Skills.AddRange(Skills.Select(s => new SkillSetting { Key = s.Key, Level = s.Level ?? string.Empty }));
            var reply = await _playerClient.UpdatePlayerAsync(_token, request, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    if (reply.Player != null) { Load(reply.Player); }
                    Notice = Messages.PlayerSaved;
                    return PlayerEditOutcome.Ok;
                case AdminResult.NoChange:
                    if (reply.Player != null) { Load(reply.Player); }
                    Notice = Messages.PlayerNoChange;
                    return PlayerEditOutcome.NoChange;
                case AdminResult.Invalid:
                    // The user's input stays in the form.
                    Current = reply.Player;
                    Describe(Current);
                    foreach (var e in reply.Errors) { Problems.Add(e.Message); }
                    return PlayerEditOutcome.Invalid;
                case AdminResult.NotFound:
                    return Gone(PlayerEditMissing.NotFound, Messages.PlayerNotFound);
                case AdminResult.AuditFailed:
                    return await Reload(Messages.PlayerAuditFailed, reply.Player, cancellation);
                case AdminResult.LastAdmin:
                    return await Reload(Messages.PlayerLastAdmin, reply.Player, cancellation);
                case AdminResult.Forbidden:
                    return await Reload(Messages.PlayerForbidden, reply.Player, cancellation);
                default:
                    return await Reload(Messages.PlayerSaveFailed, reply.Player, cancellation);
            }
        }
        catch (CoreUnavailableException) { return Gone(PlayerEditMissing.Unavailable, Messages.Unavailable); }
        catch (CoreRefusedException) { return Gone(PlayerEditMissing.Forbidden, Messages.PlayerForbidden); }
    }

    // Shows the error beside the stored values of the player, as core last reported them or else as core reports them now.
    // The typed input stays in the form fields.
    private async Task<PlayerEditOutcome> Reload(string error, PlayerDetail? known, CancellationToken cancellation)
    {
        Error = error;
        Current = known ?? await _playerClient.GetPlayerAsync(_token, NameKey, cancellation);
        if (Current == null) { return Gone(PlayerEditMissing.NotFound, Messages.PlayerNotFound); }
        Describe(Current);
        return PlayerEditOutcome.Failed;
    }

    private PlayerEditOutcome Gone(PlayerEditMissing why, string error)
    {
        Missing = why;
        Error = error;
        return PlayerEditOutcome.Missing;
    }

    private void Load(PlayerDetail player)
    {
        Missing = PlayerEditMissing.None;
        Current = player;
        Short = player.ShortDescription;
        Long = player.LongDescription;
        Race = player.Race;
        Gender = player.Gender;
        Class = player.Class;
        Guild = player.Guild;
        Coins = player.Coins.ToString(System.Globalization.CultureInfo.InvariantCulture);
        KnownCommands = string.Join('\n', player.KnownCommands);
        Skills = player.Skills.Select(s => new PlayerSkillEntry { Key = s.Key, Level = s.Level.ToString(System.Globalization.CultureInfo.InvariantCulture) }).ToList();
        Retired = player.Retired;
        Role = SessionAuthentication.RoleFrom(player.Role);
        Describe(player);
    }

    private void Describe(PlayerDetail? player)
    {
        var target = player == null ? AccountRole.Admin : SessionAuthentication.RoleFrom(player.Role);
        CanEdit = player != null && PlayerRules.CanEdit(_editor, target);
        CanSetRole = player != null && PlayerRules.CanSetRole(_editor, target, AccountRole.Creator);
        CanSetRetired = player != null && PlayerRules.CanSetRetired(_editor, target);
    }

    private static AdminRole ToAdminRole(AccountRole role) => role switch
    {
        AccountRole.Admin => AdminRole.Admin,
        AccountRole.Creator => AdminRole.Creator,
        _ => AdminRole.Player,
    };
}
