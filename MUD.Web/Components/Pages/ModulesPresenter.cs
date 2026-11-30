using MUD.Contracts;
using MUD.Web.Services;

using MUD.Web.Components.Shared;
namespace MUD.Web.Components.Pages;

public enum ModulesOutcome { Ok, Failed }
public enum ModuleAction { Start, Stop, Restart }

// One module of the Modules page: what the branch has, what core knows about it, and what an update of it is doing. Every field is text the page prints as it is.
public sealed record ModuleEntry(
    string Name,
    string RepoPath,                 // MUD.Modules.<X>, or "not in the branch"
    bool Enabled,
    string Badge,                    // the run state in words, or "Updating"
    string BadgeKind,                // ok | warn | bad | plain (words carry the meaning; this is only styling)
    string RunText,                  // "Running" | "Not running" | "Not started by core"
    string Version,
    bool Required,
    string LastFailure,
    string StatusCode,               // up_to_date | out_of_date | not_deployed | wrong_place | deployed_not_running | orphan | unknown
    string StatusText,
    string StatusDetail,             // shas, commits behind and changed paths for an out of date module; the stale note
    bool UpdateNeeded,
    bool Updating,                   // an operation is running for this module now
    bool Known,                      // core's supervisor has a record of it (Start, Stop, Restart apply)
    bool Running,                    // its process runs
    IReadOnlyList<PhaseView> Phases, // the phase list while it is being updated, or how the last update got on
    string ResultState,              // the last operation's state for this module: ok | placed | failed | skipped | pending | running | ""
    string ResultLine);              // what to tell about it

// The modules page logic. The LIST comes from GetDeploymentStatus (one entry per module of the configured branch, merged with what core's supervisor
// knows; creator or admin, read-only). Admins also read GetUpdateStatus (the operation, its phases, the log tail) and can start Update module / Update all
// modules, which core audits first and runs in its own transient unit; Start, Stop and Restart stay (they only queue the request on core's supervisor).
// Core enforces the role on every call, so a forged event from a creator is refused there; the page also hides the controls.
//
// Like the Update page, nothing here assumes the circuit survives: every poll asks core again and the state is rebuilt from the status files. An unreachable
// core keeps the last good data on the screen with an error line, and a running operation keeps being polled.
public sealed class ModulesPresenter
{
    public static readonly TimeSpan PollInterval = UpdatePresenter.PollInterval;
    public static readonly TimeSpan HeadRefreshInterval = UpdatePresenter.HeadRefreshInterval;
    public const string StartFailedText = "The module update could not be started. Please try again later.";
    public const string NothingToUpdateText = "All modules are up to date";
    public const string StaleText = "The repository could not be reached; this is the last data that was read.";
    public const string UnknownText = "Unknown";

    private readonly IDeploymentClient _deploymentClient;
    private readonly IModuleClient _moduleClient;
    private readonly string _token;
    private readonly bool _admin;
    private readonly Func<DateTime> _now;
    private bool _sawRunning;

    public ModulesPresenter(IDeploymentClient deploymentClient, IModuleClient moduleClient, string token, bool admin = false, Func<DateTime>? utcNow = null)
    {
        _deploymentClient = deploymentClient; _moduleClient = moduleClient;
        _token = token;
        _admin = admin;
        _now = utcNow ?? (() => DateTime.UtcNow);
    }

    // The older list: the modules core found on disk (kept for the module actions and their tests).
    public IReadOnlyList<ModuleInfo> Items { get; private set; } = Array.Empty<ModuleInfo>();
    public string? Error { get; private set; }
    public string? Notice { get; private set; }

    // The last good answers from core, or null before the first one.
    public DeploymentStatusReply? Deployment { get; private set; }
    public UpdateStatusReply? Status { get; private set; }
    public bool Loaded => Deployment != null;
    public bool Admin => _admin;
    public bool Busy { get; private set; }
    // The last read failed because core could not be reached (the data on the screen is the last good data).
    public bool CoreAway { get; private set; }
    public bool SessionEnded { get; private set; }
    // Updating from the website is not configured on this host: the list is still shown, the buttons are not.
    public bool UpdatesNotConfigured { get; private set; }

    // ---- the operation ----

    // An operation (of any kind, not only a module one) runs now: every update button is disabled.
    public bool OperationRunning => Status is { Running: true, State: "running" };

    // The running operation is a module update.
    public bool ModuleOperationRunning => OperationRunning && UpdateProgress.IsModuleOperation(Status!.Component);

    public bool ShouldPoll => _admin && (OperationRunning || (_sawRunning && CoreAway));

    public string? BannerText => UpdateProgress.BannerText(Status, CoreAway && _sawRunning, _now());

    public bool CanStartUpdate => _admin && Loaded && !UpdatesNotConfigured && !OperationRunning && !Busy && !SessionEnded && !(CoreAway && _sawRunning);

    // ---- the header ----

    public string Branch => Deployment?.Branch ?? string.Empty;
    public string BranchSource => Deployment?.BranchSource ?? string.Empty;
    public string HeadShort => UpdateProgress.ShortSha(Deployment?.HeadCommit);
    public string HeadSubject => Deployment?.HeadSubject ?? string.Empty;
    public string FetchedText => string.IsNullOrEmpty(Deployment?.FetchedAt) ? "not fetched yet" : "fetched " + Deployment!.FetchedAt;
    // The fetch failed: core says so beside the last good data.
    public string RepoError => Deployment?.RepoError ?? string.Empty;
    public bool Stale => RepoError.Length > 0;
    public bool HasHead => !string.IsNullOrEmpty(Deployment?.HeadCommit);

    // ---- the list ----

    public IReadOnlyList<ModuleEntry> Entries { get; private set; } = Array.Empty<ModuleEntry>();

    // Update all: the modules that need it (out of date, not deployed, deployed but not running the deployed build) and nobody else.
    public int UpdateAllCount => Entries.Count(e => e.UpdateNeeded);

    public string UpdateAllText => UpdateAllCount == 0 ? NothingToUpdateText : "Update all modules (" + UpdateAllCount + ")";

    public bool UpdateAllEnabled => CanStartUpdate && UpdateAllCount > 0;

    // The module buttons of an entry: disabled while its own update runs; Start, Stop and Restart are for admins and need core's record.
    public bool CanAct(ModuleEntry entry) => _admin && !Busy && !entry.Updating && entry.Known;

    public bool CanUpdate(ModuleEntry entry) => entry.UpdateNeeded && CanStartUpdate;

    // ---- the operation as a whole (the box at the top while one runs, and the last result) ----

    public bool HasModuleOperation => Status != null && UpdateProgress.IsModuleOperation(Status.Component) && !string.IsNullOrEmpty(Status.State);

    public string OperationLine
    {
        get
        {
            if (Status == null || !HasModuleOperation) { return string.Empty; }
            var word = UpdateProgress.ComponentWord(Status.Component);
            var count = UpdateProgress.ModuleCountText(Status);
            var tail = count.Length == 0 ? string.Empty : " (" + count + ")";
            return Status.State switch
            {
                "running" => (CoreAway ? UpdateProgress.RestartingText : "Updating " + word + ": " + UpdateProgress.PhaseText(Status, _now())) + tail,
                "ok" => "Updated " + word + tail,
                "partial" => "Partly updated " + word + ": some modules failed" + tail,
                "failed" => "Failed to update " + word,
                _ => string.Empty,
            };
        }
    }

    public string ElapsedText => OperationRunning ? UpdateProgress.ElapsedText(Status!.StartedAt, _now()) : string.Empty;

    public IReadOnlyList<ModuleUpdateResult> Results => Status != null && HasModuleOperation ? Status.ModuleResults : (IReadOnlyList<ModuleUpdateResult>)Array.Empty<ModuleUpdateResult>();

    public IReadOnlyList<string> LogLines => HasModuleOperation ? Status!.LogTail : (IReadOnlyList<string>)Array.Empty<string>();

    public IReadOnlyList<PhaseView> OperationPhases => HasModuleOperation ? UpdateProgress.Phases(Status) : Array.Empty<PhaseView>();

    public string ResultMessage => HasModuleOperation ? Status!.ResultMessage : string.Empty;

    // ---- text of the older list ----

    public static string RunningText(ModuleInfo m) => m.Running ? "Running" : "Not running";

    public static string StateText(ModuleInfo m) => m.State switch
    {
        ModuleRunState.Stopped => "Stopped",
        ModuleRunState.Starting => "Starting",
        ModuleRunState.Connected => "Connected",
        ModuleRunState.Ready => "Ready",
        ModuleRunState.Backoff => "Backoff (waiting to retry)",
        ModuleRunState.Failed => "Failed",
        ModuleRunState.Refused => "Refused",
        ModuleRunState.Stopping => "Stopping",
        _ => "Unknown",
    };

    public static string VersionText(ModuleInfo m) => string.IsNullOrEmpty(m.Version) ? "unknown" : m.Version;

    public static string NameText(ModuleInfo m) => m.Name + (m.FolderMissing ? " (folder missing)" : string.Empty);

    public static string StatusWords(string code) => code switch
    {
        "up_to_date" => "In place and up to date",
        "out_of_date" => "Out of date",
        "not_deployed" => "Not deployed",
        "wrong_place" => "Wrong place",
        "deployed_not_running" => "Deployed, not running the deployed build",
        "orphan" => "Not in the repo (orphan)",
        _ => UnknownText,
    };

    private static string BadgeKindOf(ModuleRunState state) => state switch
    {
        ModuleRunState.Ready or ModuleRunState.Connected => "ok",
        ModuleRunState.Failed or ModuleRunState.Refused => "bad",
        ModuleRunState.Starting or ModuleRunState.Backoff or ModuleRunState.Stopping => "warn",
        _ => "plain",
    };

    // ---- the module logs (one ModuleLogView per module; created when first asked for, loaded when its section is first opened) ----

    private readonly Dictionary<string, ModuleLogView> _logs = new(StringComparer.Ordinal);

    public ModuleLogView LogOf(string module)
    {
        if (!_logs.TryGetValue(module, out var view)) { view = _logs[module] = new ModuleLogView(_moduleClient, _token, module); }
        return view;
    }

    public bool AnyLogOpen => _logs.Values.Any(v => v.Open);

    // One timer step: every open log asks for the lines after its last one.
    public async Task PollLogsAsync(CancellationToken cancellation = default)
    {
        foreach (var view in _logs.Values.Where(v => v.Open).ToList()) { await view.PollAsync(cancellation); }
    }

    // ---- loading ----

    public async Task<ModulesOutcome> LoadAsync(CancellationToken cancellation = default)
    {
        Error = null;
        try
        {
            Items = await _moduleClient.ListModulesAsync(_token, cancellation);
            return ModulesOutcome.Ok;
        }
        catch (CoreUnavailableException) { Error = Messages.Unavailable; }
        catch (CoreRefusedException) { Error = Messages.ModuleForbidden; }
        catch (Exception) { Error = Messages.ModuleListFailed; }
        Items = Array.Empty<ModuleInfo>();
        return ModulesOutcome.Failed;
    }

    // Reads the deployment status (everyone) and, for an admin, the update status. Failure keeps the last good data and sets Error; a running operation
    // that core cannot be asked about is shown as such and polled until core answers.
    public async Task<ModulesOutcome> LoadListAsync(CancellationToken cancellation = default)
    {
        DeploymentStatusReply reply;
        try { reply = await _deploymentClient.GetDeploymentStatusAsync(_token, cancellation); }
        catch (CoreUnavailableException)
        {
            CoreAway = true;
            Error = Messages.Unavailable;
            Rebuild();
            return ModulesOutcome.Failed;
        }
        catch (CoreRefusedException ex)
        {
            if (ex.SessionEnded) { SessionEnded = true; Error = UpdatePresenter.SessionEndedText; }
            else { Error = Messages.ModuleForbidden; }
            return ModulesOutcome.Failed;
        }
        catch (Exception)
        {
            Error = Messages.ModuleListFailed;
            return ModulesOutcome.Failed;
        }

        CoreAway = false;
        SessionEnded = false;
        if (reply.Result != AdminResult.Ok)
        {
            Error = string.IsNullOrWhiteSpace(reply.Message) ? Messages.ModuleListFailed : reply.Message;
            return ModulesOutcome.Failed;
        }
        Error = null;
        Deployment = reply;

        if (_admin)
        {
            try
            {
                var status = await _deploymentClient.GetUpdateStatusAsync(_token, cancellation);
                UpdatesNotConfigured = status.Result == AdminResult.Refused || !status.Enabled;
                Status = UpdatesNotConfigured ? null : status;
                if (OperationRunning) { _sawRunning = true; }
                else if (_sawRunning && Status != null && !string.IsNullOrEmpty(Status.State) && Status.State != "running") { _sawRunning = false; }
            }
            catch (CoreUnavailableException) { CoreAway = true; }
            catch (CoreRefusedException) { Status = null; }
            catch (Exception) { Status = null; }
        }
        Rebuild();
        return ModulesOutcome.Ok;
    }

    // One poll step for the timer: asks core again and reports whether polling should go on.
    public async Task<bool> PollAsync(CancellationToken cancellation = default)
    {
        await LoadListAsync(cancellation);
        return ShouldPoll;
    }

    private void Rebuild()
    {
        if (Deployment == null) { Entries = Array.Empty<ModuleEntry>(); return; }
        Entries = Deployment.Components.Where(c => c.Kind == "module").OrderBy(c => c.Name, StringComparer.Ordinal).Select(Make).ToList();
    }

    private ModuleEntry Make(ComponentDeployment c)
    {
        var code = string.IsNullOrEmpty(c.ModuleStatus) ? (c.State is "up_to_date" or "out_of_date" or "not_deployed" or "orphan" ? c.State : "unknown") : c.ModuleStatus;
        var updating = ModuleOperationRunning && UpdateProgress.ModuleNames(Status!.Component).Contains(c.Name);
        var known = c.Module != null && !string.IsNullOrEmpty(c.Module.Name);
        var info = c.Module ?? new ModuleInfo();
        string badge, kind;
        if (updating) { badge = "Updating"; kind = "warn"; }
        else if (!known) { badge = "Not started"; kind = "plain"; }
        else { badge = StateText(info); kind = BadgeKindOf(info.State); }
        var run = !known ? "Not started by core" : RunningText(info);
        var phases = UpdateProgress.ModulePhases(Status, c.Name);
        var result = UpdateProgress.ModuleResult(Status, c.Name);
        var finished = Status != null && Status.State != "running" && result != null;
        return new ModuleEntry(
            c.Name,
            string.IsNullOrEmpty(c.RepoPath) ? "not in the branch" : c.RepoPath,
            c.Enabled,
            badge, kind, run,
            known ? VersionText(info) : "unknown",
            known && info.Required,
            known ? info.LastFailure : string.Empty,
            code, StatusWords(code), Detail(c, code),
            c.UpdateNeeded,
            updating, known, known && info.Running,
            updating || finished ? phases : Array.Empty<PhaseView>(),
            finished || updating ? result?.State ?? string.Empty : string.Empty,
            finished || updating ? ResultText(result) : string.Empty);
    }

    // The words under the status: for an out of date module the short shas, how far behind it is and the changed paths; the stale note when the fetch failed.
    private string Detail(ComponentDeployment c, string code)
    {
        var parts = new List<string>();
        if (code == "out_of_date" || code == "deployed_not_running")
        {
            var deployed = c.Deployed is { Present: true } d ? UpdateProgress.ShortSha(d.Commit) : string.Empty;
            var running = c.Running is { Present: true, Alive: true } r ? UpdateProgress.ShortSha(r.Commit) : string.Empty;
            var head = HeadShort;
            if (code == "deployed_not_running") { parts.Add("deployed " + (deployed.Length == 0 ? "unknown" : deployed) + ", the running process holds " + (running.Length == 0 ? "unknown" : running)); }
            else { parts.Add("deployed " + (deployed.Length == 0 ? "unknown" : deployed) + ", branch head " + (head.Length == 0 ? "unknown" : head)); }
            if (c.CommitsBehind >= 0) { parts.Add(c.CommitsBehind == 1 ? "1 commit behind" : c.CommitsBehind + " commits behind"); }
            if (c.ChangedAreas.Count > 0) { parts.Add("changed: " + string.Join(", ", c.ChangedAreas)); }
        }
        else if (code == "not_deployed") { parts.Add("it is in the branch but there is no folder at modules/" + c.Name + "/" + c.Name + " in the current release"); }
        else if (code == "wrong_place") { parts.Add("a folder exists but not at modules/" + c.Name + "/" + c.Name + ", or the file is not executable"); }
        else if (code == "orphan") { parts.Add("a deployed or running copy exists but the branch no longer has it"); }
        if (Stale) { parts.Add(StaleText); }
        return string.Join("; ", parts);
    }

    private static string ResultText(ModuleUpdateResult? r)
    {
        if (r == null) { return string.Empty; }
        var step = string.IsNullOrEmpty(r.Step) ? string.Empty : UpdateProgress.PhaseLabel(r.Step).ToLowerInvariant();
        return r.State switch
        {
            "ok" => "Updated" + (string.IsNullOrEmpty(r.Message) ? string.Empty : ": " + r.Message),
            "placed" => string.IsNullOrEmpty(r.Message) ? "Deployed; not started" : r.Message,
            "failed" => "Failed at " + (step.Length == 0 ? "an unknown step" : step) + (string.IsNullOrEmpty(r.Message) ? string.Empty : ": " + r.Message.TrimEnd('.', ' ')) + ". The old build keeps serving.",
            "skipped" => "Skipped" + (string.IsNullOrEmpty(r.Message) ? string.Empty : ": " + r.Message),
            "running" => "Running" + (step.Length == 0 ? string.Empty : ": " + step),
            "pending" or "built" => "Waiting",
            _ => string.Empty,
        };
    }

    // ---- starting an update ----

    // Update one module (admin only; core checks again). Returns Ok when core started it.
    public Task<ModulesOutcome> UpdateModuleAsync(string name, CancellationToken cancellation = default) => StartAsync(name, cancellation);

    // Update every module that needs it. The request carries nothing: core works the list out itself from a fresh fetch.
    public Task<ModulesOutcome> UpdateAllAsync(CancellationToken cancellation = default) => StartAsync(null, cancellation);

    private async Task<ModulesOutcome> StartAsync(string? name, CancellationToken cancellation)
    {
        if (!CanStartUpdate) { return ModulesOutcome.Failed; }
        if (name != null && !Entries.Any(e => e.Name == name && e.UpdateNeeded)) { return ModulesOutcome.Failed; }
        if (name == null && UpdateAllCount == 0) { return ModulesOutcome.Failed; }
        Busy = true;
        Notice = null;
        Error = null;
        try
        {
            var reply = name == null ? await _moduleClient.StartModulesUpdateAllAsync(_token, cancellation) : await _moduleClient.StartModuleUpdateAsync(_token, name, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    Notice = string.IsNullOrWhiteSpace(reply.Message) ? "The module update has started." : reply.Message;
                    _sawRunning = true;
                    return ModulesOutcome.Ok;
                case AdminResult.NoChange:
                case AdminResult.NotFound:
                case AdminResult.Refused:
                case AdminResult.Invalid:
                    Notice = string.IsNullOrWhiteSpace(reply.Message) ? Messages.ModuleCoreRefused : reply.Message;
                    return ModulesOutcome.Failed;
                case AdminResult.AuditFailed:
                    Error = Messages.PlayerAuditFailed;
                    return ModulesOutcome.Failed;
                default:
                    Error = StartFailedText;
                    return ModulesOutcome.Failed;
            }
        }
        catch (CoreUnavailableException) { Error = Messages.Unavailable; }
        catch (CoreRefusedException) { Error = Messages.ModuleForbidden; }
        catch (Exception) { Error = StartFailedText; }
        finally { Busy = false; }
        return ModulesOutcome.Failed;
    }

    // Sends one request and sets Notice (core's message or a fixed sentence) or Error. The list is reloaded by the caller on Ok.
    public async Task<ModulesOutcome> ActAsync(ModuleAction action, string? name, CancellationToken cancellation = default)
    {
        Error = null;
        Notice = null;
        try
        {
            var n = name ?? string.Empty;
            var (call, okText) = action switch
            {
                ModuleAction.Start => (_moduleClient.StartModuleAsync(_token, n, cancellation), "Start requested."),
                ModuleAction.Stop => (_moduleClient.StopModuleAsync(_token, n, cancellation), "Stop requested."),
                _ => (_moduleClient.RestartModuleAsync(_token, n, cancellation), "Restart requested. " + Messages.ModuleRestartHint),
            };
            var reply = await call;
            var message = string.IsNullOrWhiteSpace(reply.Message) ? null : reply.Message;
            switch (reply.Result)
            {
                case AdminResult.Ok: Notice = message ?? okText; break;
                case AdminResult.NoChange: Notice = message ?? Messages.ModuleNothingChanged; break;
                case AdminResult.NotFound: Notice = message ?? Messages.ModuleNotFound; break;
                case AdminResult.Refused: Notice = message ?? Messages.ModuleCoreRefused; break;
                case AdminResult.Forbidden: Notice = Messages.ModuleForbidden; break;
                default: Notice = message ?? Messages.ModuleFailed; break;
            }
            return ModulesOutcome.Ok;
        }
        catch (CoreUnavailableException) { Error = Messages.Unavailable; }
        catch (CoreRefusedException) { Error = Messages.ModuleForbidden; }
        catch (Exception) { Error = Messages.ModuleFailed; }
        return ModulesOutcome.Failed;
    }
}
