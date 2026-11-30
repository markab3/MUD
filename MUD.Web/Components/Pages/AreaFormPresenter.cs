using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

// The new-area page (/creator/areas/new) and the edit-area page (/creator/areas/edit?id=): one form each, the logic moved out of the
// former inline form of the hub. Free of the renderer. The prefix is typed only for a new area and can never change afterwards. An edit
// always writes the id it loaded (EditingId), never the typed one. Core validates every field; its messages are shown as they are.
public sealed class AreaFormPresenter
{
    private readonly IAreaClient _areaClient;
    private readonly string _token;

    public AreaFormPresenter(IAreaClient areaClient, string token)
    {
        _areaClient = areaClient;
        _token = token;
    }

    // Null = a new area (the prefix is typed); otherwise the area being edited.
    public string? EditingId { get; private set; }
    public bool IsNew => EditingId == null;
    public string? FormId { get; set; }
    public string? FormName { get; set; }
    public string? FormDescription { get; set; }

    // The notice for the hub after a successful save.
    public string? Notice { get; private set; }
    public string? Error { get; private set; }
    // Core's field messages after an Invalid reply; the user's input stays in the form.
    public List<string> Problems { get; } = new();

    // Edit page: true when the area was loaded into the form; false sets Error (unknown area, core down, refused).
    public async Task<bool> LoadAsync(string? id, CancellationToken cancellation = default)
    {
        Error = null;
        if (string.IsNullOrWhiteSpace(id)) { Error = AreaListPresenter.GoneError; return false; }
        try
        {
            var area = await _areaClient.GetAreaAsync(_token, id.Trim(), cancellation);
            if (area == null) { Error = AreaListPresenter.GoneError; return false; }
            EditingId = area.Id;
            FormId = area.Id;
            FormName = area.Name;
            FormDescription = area.Description;
            return true;
        }
        catch (CoreUnavailableException) { Error = AreaListPresenter.UnavailableError; }
        catch (CoreRefusedException) { Error = AreaListPresenter.ForbiddenError; }
        catch (Exception) { Error = AreaListPresenter.FailedError; }
        return false;
    }

    public async Task<AreaOutcome> SaveAsync(CancellationToken cancellation = default)
    {
        Error = null;
        Notice = null;
        Problems.Clear();
        var creating = EditingId == null;
        var record = new AreaRecord
        {
            Id = (creating ? FormId : EditingId) ?? string.Empty,
            Name = FormName ?? string.Empty,
            Description = FormDescription ?? string.Empty,
        };
        try
        {
            var reply = creating ? await _areaClient.CreateAreaAsync(_token, record, cancellation) : await _areaClient.UpdateAreaAsync(_token, record, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    Notice = creating ? "Area created." : "Area saved.";
                    return AreaOutcome.Ok;
                case AdminResult.NoChange:
                    Notice = "Nothing was changed.";
                    return AreaOutcome.Ok;
                case AdminResult.Invalid:
                    foreach (var e in reply.Errors) { Problems.Add(string.IsNullOrEmpty(e.Field) ? e.Message : e.Field + ": " + e.Message); }
                    if (Problems.Count == 0) { Error = AreaListPresenter.FailedError; }
                    break;
                case AdminResult.AlreadyExists: Error = AreaListPresenter.ExistsError; break;
                case AdminResult.NotFound: Error = AreaListPresenter.GoneError; break;
                case AdminResult.Refused: Error = AreaListPresenter.RefusedError; break;
                case AdminResult.AuditFailed: Error = AreaListPresenter.AuditFailedError; break;
                case AdminResult.Forbidden: Error = AreaListPresenter.ForbiddenError; break;
                default: Error = AreaListPresenter.FailedError; break;
            }
        }
        catch (CoreUnavailableException) { Error = AreaListPresenter.UnavailableError; }
        catch (CoreRefusedException) { Error = AreaListPresenter.ForbiddenError; }
        catch (Exception) { Error = AreaListPresenter.FailedError; }
        return AreaOutcome.Failed;
    }
}
