using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

// Where the page goes after a finished write and the notice shown there.
public sealed record WoundTypeNext(string Url, string Notice);

public enum WoundTypeOutcome { Ok, Failed }

// The one page for a new and an existing wound type (/creator/wound-types/edit?id=<id>). Free of the renderer. Core validates and stores; its messages
// are shown as they are. The id is typed only for a new type and never changes afterwards. The numbers are typed text, read when saving.
public sealed class WoundTypeEditPresenter
{
    public const string UnavailableError = "The game is not reachable right now. Please try again later.";
    public const string ForbiddenError = "You are not allowed to do that.";
    public const string FailedError = "The wound type request could not be completed. Please try again later.";
    public const string RefusedError = "The wound library is not available on the game right now.";
    public const string AuditFailedError = "The change was not saved because it could not be recorded. Please try again later.";
    public const string GoneError = "That wound type does not exist.";
    public const string ExistsError = "A wound type with that id already exists.";
    public const string NumberError = "Health, fatigue, alacrity and duration must be whole numbers.";
    public const string DeleteConfirm = "Delete this wound type? Wounds of this type already on a living end with it.";

    private readonly IWoundTypeClient _client;
    private readonly string _token;
    private IReadOnlyList<WoundTypeRecord> _all = Array.Empty<WoundTypeRecord>();

    public WoundTypeEditPresenter(IWoundTypeClient client, string token)
    {
        _client = client;
        _token = token;
    }

    // Null = a new type (the id is typed); otherwise the stored id.
    public string? EditingId { get; private set; }
    public bool IsNew => EditingId == null;
    public WoundTypeRecord? Stored { get; private set; }

    public string FormId { get; set; } = string.Empty;
    public string FormName { get; set; } = string.Empty;
    public string DamageType { get; set; } = string.Empty;
    public string Health { get; set; } = "0";
    public string Fatigue { get; set; } = "0";
    public string Alacrity { get; set; } = "0";
    public string Duration { get; set; } = "1";
    public string PerHeartbeat { get; set; } = string.Empty;
    public string InflictedActor { get; set; } = string.Empty;
    public string InflictedTarget { get; set; } = string.Empty;
    public string InflictedRoom { get; set; } = string.Empty;
    public string Healed { get; set; } = string.Empty;

    public string? Error { get; private set; }
    public List<string> Problems { get; } = new();
    public bool ConfirmDelete { get; private set; }

    public string BackUrl => WebRoutes.WoundTypes;

    // The wound types the per-heartbeat select offers: every other type of the library, by id.
    public IReadOnlyList<WoundTypeRecord> PerHeartbeatChoices => _all.Where(t => t.Id != EditingId).OrderBy(t => t.Id, StringComparer.Ordinal).ToList();

    // Existing type by id, or a new one when no id is given. A missing type leaves Error set (GoneError) and returns false.
    public async Task<bool> LoadAsync(string? id, CancellationToken cancellation = default)
    {
        Error = null;
        try
        {
            _all = await _client.ListWoundTypesAsync(_token, cancellation);
            if (string.IsNullOrWhiteSpace(id)) { return true; }
            var found = await _client.GetWoundTypeAsync(_token, id.Trim(), cancellation);
            if (found == null) { Error = GoneError; return false; }
            Stored = found;
            EditingId = found.Id;
            FormId = found.Id;
            FormName = found.Name;
            DamageType = found.DamageType;
            Health = found.Health.ToString();
            Fatigue = found.Fatigue.ToString();
            Alacrity = found.Alacrity.ToString();
            Duration = found.Duration.ToString();
            PerHeartbeat = found.PerHeartbeat;
            InflictedActor = found.InflictedActor;
            InflictedTarget = found.InflictedTarget;
            InflictedRoom = found.InflictedRoom;
            Healed = found.Healed;
            return true;
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        return false;
    }

    public void AskDelete() => ConfirmDelete = true;

    public void CancelDelete() => ConfirmDelete = false;

    // Saves; on Ok says where the page goes (the wound types list) with the notice, otherwise the problems are shown and the input stays.
    public async Task<WoundTypeNext?> SaveAndSettleAsync(CancellationToken cancellation = default)
    {
        Error = null;
        Problems.Clear();
        if (!int.TryParse(Health, out var health) || !int.TryParse(Fatigue, out var fatigue) || !int.TryParse(Alacrity, out var alacrity) || !int.TryParse(Duration, out var duration))
        {
            Error = NumberError;
            return null;
        }
        var record = new WoundTypeRecord
        {
            Id = IsNew ? FormId.Trim() : EditingId!, Name = FormName.Trim(), DamageType = DamageType.Trim(), Health = health, Fatigue = fatigue, Alacrity = alacrity, Duration = duration,
            PerHeartbeat = PerHeartbeat ?? string.Empty, InflictedActor = InflictedActor, InflictedTarget = InflictedTarget, InflictedRoom = InflictedRoom, Healed = Healed,
        };
        try
        {
            var creating = IsNew;
            var reply = creating ? await _client.CreateWoundTypeAsync(_token, record, cancellation) : await _client.UpdateWoundTypeAsync(_token, record, cancellation);
            var message = string.IsNullOrWhiteSpace(reply.Message) ? null : reply.Message;
            switch (reply.Result)
            {
                case AdminResult.Ok: return new WoundTypeNext(BackUrl, creating ? "Wound type created." : "Wound type saved.");
                case AdminResult.NoChange: return new WoundTypeNext(BackUrl, "Nothing was changed.");
                case AdminResult.Invalid:
                    Problems.AddRange(reply.Errors.Select(e => e.Message));
                    if (Problems.Count == 0) { Error = message ?? FailedError; }
                    break;
                case AdminResult.AlreadyExists: Error = ExistsError; break;
                case AdminResult.NotFound: Error = GoneError; break;
                case AdminResult.Refused: Error = message ?? RefusedError; break;
                case AdminResult.AuditFailed: Error = AuditFailedError; break;
                case AdminResult.Forbidden: Error = ForbiddenError; break;
                default: Error = message ?? FailedError; break;
            }
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        return null;
    }

    // The confirmed delete: closes the dialog; on Ok says where the page goes (the list) with the notice. Core's refusal (it names the users) is shown as it is.
    public async Task<WoundTypeNext?> DeleteConfirmedAsync(CancellationToken cancellation = default)
    {
        ConfirmDelete = false;
        Error = null;
        Problems.Clear();
        if (EditingId == null) { return null; }
        try
        {
            var reply = await _client.DeleteWoundTypeAsync(_token, EditingId, cancellation);
            var message = string.IsNullOrWhiteSpace(reply.Message) ? null : reply.Message;
            switch (reply.Result)
            {
                case AdminResult.Ok: return new WoundTypeNext(BackUrl, "Wound type deleted.");
                case AdminResult.NotFound: return new WoundTypeNext(BackUrl, GoneError);
                case AdminResult.Refused: Error = message ?? RefusedError; break;
                case AdminResult.AuditFailed: Error = AuditFailedError; break;
                case AdminResult.Forbidden: Error = ForbiddenError; break;
                default: Error = message ?? FailedError; break;
            }
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        return null;
    }
}
