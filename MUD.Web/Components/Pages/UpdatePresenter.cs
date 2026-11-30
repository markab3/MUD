using MUD.Contracts;
using MUD.Web.Services;

using MUD.Web.Components.Shared;
namespace MUD.Web.Components.Pages;

public enum UpdateOutcome { Ok, Failed }

// What one section (Update Core / Update Website) shows. Built from core's two read calls; every field is text the page prints as it is.
public sealed record ComponentSection(
    string Component,            // "core" | "web"
    string Title,                // "Update Core" | "Update Website"
    string ButtonText,
    string Branch,
    string RunningCommit,        // short sha, or "unknown"
    string DeployedCommit,
    string HeadCommit,           // short sha, or "unknown"
    string HeadSubject,
    string BehindText,           // "3 commits behind", "up to date", "unknown"
    string FetchedText,          // "fetched 2026-11-29T12:01:44Z" or "not fetched yet"
    string StateText,            // derived state in words
    string StateCode,            // up_to_date | out_of_date | deployed_not_running | not_deployed | orphan | unknown
    string LastOperation,
    bool OutOfDate);

// The Update page logic (admin only; specs/DEPLOYMENT.md "Updating from the website"). Plain logic over IDeploymentClient so it can be tested with a fake
// client. Core does the work: this only asks for the status and for an update, an abort or a branch change. A request can name a component from the
// fixed enum or a branch (which core checks against a strict pattern and the remote) and nothing else.
//
// The restarts an update causes drop the browser's circuit, and core itself is gone for a while. The presenter therefore keeps no promise that the
// old circuit survives: every poll asks core again, and the state is rebuilt from what core reads out of the status file and the operations record.
// After an update was running (or was just started) an unreachable core is "Restarting", a normal state, not an error; when core answers again the
// final result is shown.
public sealed class UpdatePresenter
{
    public const string RestartingText = UpdateProgress.RestartingText;
    public const string SessionEndedText = "The game restarted and ended your session. Sign in again to see the result of the update.";
    public const string StartFailedText = "The update could not be started. Please try again later.";
    public const string NotConfiguredText = "Updating from the website is not configured on this host.";
    public const string AbortFailedText = "The restart could not be cancelled.";
    public const string BranchFailedText = "The branch could not be changed. Nothing was changed.";
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan HeadRefreshInterval = TimeSpan.FromSeconds(60);

    private readonly IDeploymentClient _deploymentClient;
    private readonly string _token;
    private readonly Func<DateTime> _now;
    private bool _sawRunning;

    public UpdatePresenter(IDeploymentClient deploymentClient, string token, Func<DateTime>? utcNow = null)
    {
        _deploymentClient = deploymentClient;
        _token = token;
        _now = utcNow ?? (() => DateTime.UtcNow);
    }

    // The last good answers from core, or null before the first one.
    public UpdateStatusReply? Status { get; private set; }
    public DeploymentStatusReply? Deployment { get; private set; }
    public bool Loaded => Status != null;
    public bool NotConfigured { get; private set; }
    public bool Running { get; private set; }
    // True while core cannot be reached after an update was running or was started: the game is restarting.
    public bool Restarting { get; private set; }
    public bool SessionEnded { get; private set; }
    public string? Error { get; private set; }
    public string? Notice { get; private set; }
    public string? BranchError { get; private set; }
    public string? BranchNotice { get; private set; }
    public bool Busy { get; private set; }
    public bool BranchBusy { get; private set; }

    // The page keeps polling (about every 3 seconds) while this is true.
    public bool ShouldPoll => Running || Restarting;

    // A button starts something only when updating is configured, nothing is running and core is reachable.
    public bool CanStart => Loaded && !NotConfigured && !Running && !Restarting && !Busy && !SessionEnded;

    public bool CanChangeBranch => CanStart && !BranchBusy;

    // The abort button shows while core says the restart countdown can still be cancelled.
    public bool CanAbort => Loaded && !NotConfigured && Running && Status!.CanAbort && !Busy && !SessionEnded;

    public string ConfiguredRef => !string.IsNullOrEmpty(Status?.Branch) ? Status!.Branch : (string.IsNullOrEmpty(Status?.ConfiguredRef) ? "hermes" : Status!.ConfiguredRef);
    public string BranchSource => string.IsNullOrEmpty(Status?.BranchSource) ? "config default" : Status!.BranchSource;
    public IReadOnlyList<string> RemoteBranches => Status?.RemoteBranches.ToList() ?? new List<string>();
    public int PlayersOnline => Status?.PlayersOnline ?? -1;
    public int CountdownSeconds => Status == null || Status.ConfiguredCountdownSeconds <= 0 ? 30 : Status.ConfiguredCountdownSeconds;
    public IReadOnlyList<string> LogLines => Status?.LogTail ?? (IReadOnlyList<string>)Array.Empty<string>();
    public IReadOnlyList<string> Problems => Status?.Problems ?? (IReadOnlyList<string>)Array.Empty<string>();
    public IReadOnlyList<PhaseView> Phases => UpdateProgress.Phases(Status);

    // "ok", "failed", "running", "up_to_date", "cancelled" or "" (no update recorded).
    public string LastState => Status?.State ?? string.Empty;

    public string? BannerText => UpdateProgress.BannerText(Status, Restarting, _now());
    public string PhaseLine => Running && Status != null ? UpdateProgress.PhaseText(Status, _now()) : string.Empty;
    public int SecondsLeft => Status == null ? 0 : UpdateProgress.SecondsLeft(Status, _now());

    public async Task<UpdateOutcome> LoadAsync(CancellationToken cancellation = default)
    {
        UpdateStatusReply reply;
        try
        {
            reply = await _deploymentClient.GetUpdateStatusAsync(_token, cancellation);
        }
        catch (CoreUnavailableException)
        {
            // Core being away while an update ran or was just started is the restart itself.
            if (_sawRunning || Running) { Restarting = true; Error = null; Running = true; }
            else { Error = Messages.Unavailable; }
            return UpdateOutcome.Failed;
        }
        catch (CoreRefusedException ex)
        {
            if (ex.SessionEnded && (_sawRunning || Restarting)) { SessionEnded = true; Error = SessionEndedText; Restarting = false; Running = false; }
            else { Error = Messages.ModuleForbidden; }
            return UpdateOutcome.Failed;
        }
        catch (Exception)
        {
            Error = Messages.Unavailable;
            return UpdateOutcome.Failed;
        }

        Error = null;
        Restarting = false;
        SessionEnded = false;
        if (reply.Result == AdminResult.Refused || !reply.Enabled)
        {
            NotConfigured = true;
            Running = false;
            Status = reply;
            return UpdateOutcome.Ok;
        }
        NotConfigured = false;
        Status = reply;
        Running = reply.Running;
        if (Running) { _sawRunning = true; }
        else if (_sawRunning && IsFinal(reply.State)) { _sawRunning = false; }

        // The commits side by side. A failure here is not the page's failure: the sections then say "unknown".
        try { Deployment = await _deploymentClient.GetDeploymentStatusAsync(_token, cancellation); }
        catch (Exception ex) when (ex is CoreUnavailableException || ex is CoreRefusedException) { }
        return UpdateOutcome.Ok;
    }

    private static bool IsFinal(string state) => state is "ok" or "failed" or "up_to_date" or "cancelled" or "partial";

    // One poll step for the timer: asks core again and reports whether polling should go on.
    public async Task<bool> PollAsync(CancellationToken cancellation = default)
    {
        await LoadAsync(cancellation);
        return ShouldPoll;
    }

    // ---- what the page keeps between renders: the open confirmation and the branch text being typed

    // "core", "web" or "branch": the confirmation dialog that is open.
    public string? Confirm { get; private set; }

    public string BranchText { get; set; } = string.Empty;

    public string? BranchProblemText { get; private set; }

    // The branch box shows the configured branch (at load, and again after a change).
    public void ShowConfiguredBranch() => BranchText = ConfiguredRef;

    public void Ask(string component) { if (CanStart) { Confirm = component; } }

    public void AskBranch()
    {
        if (!CanChangeBranch) { return; }
        BranchProblemText = BranchProblem(BranchText);
        if (BranchProblemText == null) { Confirm = "branch"; }
    }

    public void CancelConfirm() => Confirm = null;

    // Choosing a branch from the list fills the box; the empty choice leaves it alone.
    public void PickBranch(string? value)
    {
        if (!string.IsNullOrEmpty(value)) { BranchText = value; }
    }

    // The confirmed start: closes the dialog and starts the component it was open for.
    public async Task StartConfirmedAsync(CancellationToken cancellation = default)
    {
        var which = Confirm;
        Confirm = null;
        if (which == null) { return; }
        await StartAsync(which, cancellation);
    }

    // The confirmed branch change: closes the dialog, changes the branch and shows the configured one afterwards.
    public async Task ChangeBranchConfirmedAsync(CancellationToken cancellation = default)
    {
        Confirm = null;
        await ChangeBranchAsync(BranchText, cancellation);
        ShowConfiguredBranch();
    }

    // Aborts the running update and reads the state again.
    public async Task AbortAndReloadAsync(CancellationToken cancellation = default)
    {
        await AbortAsync(cancellation);
        await LoadAsync(cancellation);
    }

    // Asks core to start an update of one component. 'Check now' is its first step (the check phase fetches the branch), so there is no second button.
    public async Task<UpdateOutcome> StartAsync(string component, CancellationToken cancellation = default)
    {
        if (!CanStart) { return UpdateOutcome.Failed; }
        var which = component == "web" ? UpdateComponent.Web : component == "core" ? UpdateComponent.Core : UpdateComponent.Unspecified;
        if (which == UpdateComponent.Unspecified) { return UpdateOutcome.Failed; }
        Busy = true;
        Notice = null;
        Error = null;
        try
        {
            var reply = await _deploymentClient.StartUpdateAsync(_token, which, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    Notice = string.IsNullOrWhiteSpace(reply.Message) ? "The update has started." : reply.Message;
                    Running = true;
                    _sawRunning = true;
                    return UpdateOutcome.Ok;
                case AdminResult.Refused:
                case AdminResult.Invalid:
                    Notice = string.IsNullOrWhiteSpace(reply.Message) ? Messages.ModuleCoreRefused : reply.Message;
                    return UpdateOutcome.Failed;
                case AdminResult.AuditFailed:
                    Error = Messages.PlayerAuditFailed;
                    return UpdateOutcome.Failed;
                default:
                    Error = StartFailedText;
                    return UpdateOutcome.Failed;
            }
        }
        catch (CoreUnavailableException) { Error = Messages.Unavailable; }
        catch (CoreRefusedException) { Error = Messages.ModuleForbidden; }
        catch (Exception) { Error = StartFailedText; }
        finally { Busy = false; }
        return UpdateOutcome.Failed;
    }

    // Cancels the restart countdown. The new release stays built but not switched; the state becomes "cancelled" (the next poll shows it).
    public async Task<UpdateOutcome> AbortAsync(CancellationToken cancellation = default)
    {
        if (!CanAbort) { return UpdateOutcome.Failed; }
        Busy = true;
        Notice = null;
        Error = null;
        try
        {
            var reply = await _deploymentClient.AbortUpdateAsync(_token, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    Notice = string.IsNullOrWhiteSpace(reply.Message) ? "The restart is being cancelled." : reply.Message;
                    return UpdateOutcome.Ok;
                case AdminResult.Refused:
                    Notice = string.IsNullOrWhiteSpace(reply.Message) ? Messages.ModuleCoreRefused : reply.Message;
                    return UpdateOutcome.Failed;
                case AdminResult.AuditFailed:
                    Error = Messages.PlayerAuditFailed;
                    return UpdateOutcome.Failed;
                default:
                    Error = AbortFailedText;
                    return UpdateOutcome.Failed;
            }
        }
        catch (CoreUnavailableException) { Error = Messages.Unavailable; }
        catch (CoreRefusedException) { Error = Messages.ModuleForbidden; }
        catch (Exception) { Error = AbortFailedText; }
        finally { Busy = false; }
        return UpdateOutcome.Failed;
    }

    // ---- the Branch section ----

    // The sentence in the confirmation dialog, with the new branch in it.
    public static string BranchConfirmText(string branch) =>
        "Change the branch to " + branch + "? Nothing is built or restarted. Core, website and modules will show as out of date until you update each one.";

    // The same strict pattern core applies; checked here too so a bad name never leaves the page. Core checks it again and asks the remote.
    public static string? BranchProblem(string? branch)
    {
        var b = (branch ?? string.Empty).Trim();
        if (b.Length == 0) { return "Enter a branch name."; }
        if (b.Length > 100) { return "A branch name is at most 100 characters."; }
        if (b[0] == '-') { return "A branch name must not start with a dash."; }
        if (b.Contains("..")) { return "A branch name must not contain two dots in a row."; }
        foreach (var c in b)
        {
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '/' || c == '-';
            if (!ok) { return "A branch name may only use letters, digits and . _ / -"; }
        }
        return null;
    }

    // Changes the branch (nothing is built or restarted). On Ok the sections reload at once and show the new head.
    public async Task<UpdateOutcome> ChangeBranchAsync(string? branch, CancellationToken cancellation = default)
    {
        if (!CanChangeBranch) { return UpdateOutcome.Failed; }
        BranchError = null;
        BranchNotice = null;
        var problem = BranchProblem(branch);
        if (problem != null) { BranchError = problem; return UpdateOutcome.Failed; }
        var wanted = branch!.Trim();
        BranchBusy = true;
        try
        {
            var reply = await _deploymentClient.SetUpdateBranchAsync(_token, wanted, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    BranchNotice = "The branch is now " + (string.IsNullOrEmpty(reply.Branch) ? wanted : reply.Branch) + ". Nothing was built or restarted.";
                    await LoadAsync(cancellation);
                    return UpdateOutcome.Ok;
                case AdminResult.NoChange:
                    BranchNotice = string.IsNullOrWhiteSpace(reply.Message) ? "That is already the branch." : reply.Message;
                    return UpdateOutcome.Ok;
                case AdminResult.AuditFailed:
                    BranchError = Messages.PlayerAuditFailed;
                    return UpdateOutcome.Failed;
                default:    // Invalid, NotFound, Refused, Failed: core's fixed sentence says which
                    BranchError = string.IsNullOrWhiteSpace(reply.Message) ? BranchFailedText : reply.Message;
                    return UpdateOutcome.Failed;
            }
        }
        catch (CoreUnavailableException) { BranchError = Messages.Unavailable; }
        catch (CoreRefusedException) { BranchError = Messages.ModuleForbidden; }
        catch (Exception) { BranchError = BranchFailedText; }
        finally { BranchBusy = false; }
        return UpdateOutcome.Failed;
    }

    // ---- text the page shows ----

    public string ConfirmText(string component) => component == "web"
        ? "This builds the latest " + ConfiguredRef + " for the website and restarts it. This page will disconnect for a moment and come back by itself."
        : "This builds the latest " + ConfiguredRef + " (the game keeps running while it builds), then the game restarts after a " + CountdownSeconds + " second warning to everyone. "
          + PlayersText + " You can cancel the restart during the warning.";

    private string PlayersText => PlayersOnline switch
    {
        < 0 => "Players who are online will be disconnected after a save.",
        1 => "1 player is online and will be disconnected after a save.",
        var n => n + " players are online and will be disconnected after a save.",
    };

    public string LiveText => Status == null || string.IsNullOrEmpty(Status.LiveSha) ? "unknown" : (string.IsNullOrEmpty(Status.LiveRef) ? string.Empty : Status.LiveRef + " ") + Status.LiveSha;

    public static string ShortSha(string sha) => sha.Length > 10 ? sha.Substring(0, 10) : sha;

    public string LastResultText
    {
        get
        {
            if (Restarting) { return RestartingText; }
            var who = string.IsNullOrEmpty(Status?.Component) ? string.Empty : " (" + UpdateProgress.ComponentWord(Status!.Component) + ")";
            return LastState switch
            {
                "running" => "Running now" + who,
                "ok" => "Succeeded" + who + WhenText(),
                "failed" => "Failed" + who + WhenText(),
                "up_to_date" => (string.IsNullOrEmpty(Status?.ResultMessage) ? "Already up to date" : Status!.ResultMessage) + who + WhenText(),
                "cancelled" => "Cancelled" + who + WhenText(),
                "partial" => "Partly done" + who + WhenText(),
                _ => "No update has been run from this page yet",
            };
        }
    }

    private string WhenText()
    {
        var when = string.IsNullOrEmpty(Status?.FinishedAt) ? Status?.StartedAt : Status!.FinishedAt;
        return string.IsNullOrEmpty(when) ? string.Empty : " at " + when;
    }

    // The line under the last result for a finished operation: core's own sentence (cancelled, up to date, failure summary).
    public string ResultMessage => Status?.ResultMessage ?? string.Empty;

    public string RunningText => Restarting ? RestartingText : Running ? "An update is running. This page checks again every few seconds." : "Not running";

    // ---- the two sections ----

    public ComponentSection Section(string component)
    {
        var web = component == "web";
        var entry = Deployment?.Components.FirstOrDefault(c => c.Name == component);
        var head = Deployment?.HeadCommit ?? string.Empty;
        string Or(string value) => string.IsNullOrEmpty(value) ? "unknown" : ShortSha(value);
        var running = entry?.Running is { Present: true, Alive: true } r ? Or(r.Commit) : "not running";
        var deployed = entry?.Deployed is { Present: true } d ? Or(d.Commit) : "unknown";
        var state = entry?.State ?? "unknown";
        string behind;
        if (string.IsNullOrEmpty(head)) { behind = "unknown"; }
        else if (state == "up_to_date") { behind = "up to date"; }
        else if (entry == null || entry.CommitsBehind < 0) { behind = "behind by an unknown number of commits"; }
        else { behind = entry.CommitsBehind == 1 ? "1 commit behind" : entry.CommitsBehind + " commits behind"; }
        var fetched = string.IsNullOrEmpty(Deployment?.FetchedAt) ? "not fetched yet" : "fetched " + Deployment!.FetchedAt;
        if (!string.IsNullOrEmpty(Deployment?.RepoError)) { fetched += " (" + Deployment!.RepoError + ")"; }
        return new ComponentSection(
            component,
            web ? "Update Website" : "Update Core",
            web ? "Update Website" : "Update Core",
            ConfiguredRef,
            running, deployed, Or(head),
            Deployment?.HeadSubject ?? string.Empty,
            behind, fetched,
            StateWords(state), state,
            LastOperationText(component),
            state is "out_of_date" or "deployed_not_running");
    }

    public static string StateWords(string state) => state switch
    {
        "up_to_date" => "up to date",
        "out_of_date" => "out of date",
        "deployed_not_running" => "deployed, but the running process is older (a restart is needed)",
        "not_deployed" => "not deployed",
        "orphan" => "not in the branch any more",
        _ => "unknown",
    };

    // The newest operation entry that names this component, as one line. The operations record is newest first.
    public string LastOperationText(string component)
    {
        var op = Deployment?.Operations.FirstOrDefault(o => o.Component == component);
        if (op == null) { return "none recorded"; }
        var when = string.IsNullOrEmpty(op.FinishedAt) ? op.StartedAt : op.FinishedAt;
        var text = UpdateProgress.PhaseLabel(op.Kind) + ": " + op.State.Replace('_', ' ');
        if (!string.IsNullOrEmpty(op.Message)) { text += " - " + op.Message; }
        return string.IsNullOrEmpty(when) ? text : text + " (" + when + ")";
    }

    // Both sections are collapsible; the one that is out of date (or the one that is running now) starts open. With nothing out of date both start closed.
    public bool SectionOpenByDefault(string component) => Section(component).OutOfDate || (Running && Status?.Component == component);
}
