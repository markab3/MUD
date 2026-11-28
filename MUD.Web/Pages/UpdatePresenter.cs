using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Pages;

public enum UpdateOutcome { Ok, Failed }

// The Update page logic (admin only; specs/DEPLOYMENT.md "Updating from the website"). Plain logic over IAdminClient so it can be tested with a fake client.
// Core does the work: this only asks for the status and for an update to start. It cannot name a path, command or ref (the request has no such field).
//
// The restarts an update causes drop the browser's circuit, and core itself is gone for a while. The presenter therefore keeps no promise that the
// old circuit survives: every poll asks core again, and the state is rebuilt from what core reads out of the status file. After an update was running
// (or was just started) an unreachable core is "Restarting", a normal state, not an error; when core answers again the final result is shown.
public sealed class UpdatePresenter
{
    public const string RestartingText = "Restarting... waiting for the game to come back";
    public const string SessionEndedText = "The game restarted and ended your session. Sign in again to see the result of the update.";
    public const string StartFailedText = "The update could not be started. Please try again later.";
    public const string NotConfiguredText = "Updating from the website is not configured on this host.";
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    private readonly IAdminClient _core;
    private readonly string _token;
    private bool _sawRunning;

    public UpdatePresenter(IAdminClient core, string token)
    {
        _core = core;
        _token = token;
    }

    // The last good answer from core, or null before the first one.
    public UpdateStatusReply? Status { get; private set; }
    public bool Loaded => Status != null;
    public bool NotConfigured { get; private set; }
    public bool Running { get; private set; }
    // True while core cannot be reached after an update was running or was started: the game is restarting.
    public bool Restarting { get; private set; }
    public bool SessionEnded { get; private set; }
    public string? Error { get; private set; }
    public string? Notice { get; private set; }
    public bool Busy { get; private set; }

    // The page keeps polling (about every 3 seconds) while this is true.
    public bool ShouldPoll => Running || Restarting;

    // The button: enabled only when updating is configured, nothing is running and core is reachable.
    public bool CanStart => Loaded && !NotConfigured && !Running && !Restarting && !Busy && !SessionEnded;

    public string ConfiguredRef => string.IsNullOrEmpty(Status?.ConfiguredRef) ? "hermes" : Status!.ConfiguredRef;
    public int PlayersOnline => Status?.PlayersOnline ?? -1;
    public IReadOnlyList<string> LogLines => Status?.LogTail ?? (IReadOnlyList<string>)Array.Empty<string>();
    public IReadOnlyList<string> Problems => Status?.Problems ?? (IReadOnlyList<string>)Array.Empty<string>();

    // "ok", "failed", "running" or "" (no update recorded).
    public string LastState => Status?.State ?? string.Empty;

    public async Task<UpdateOutcome> LoadAsync(CancellationToken cancellation = default)
    {
        UpdateStatusReply reply;
        try
        {
            reply = await _core.GetUpdateStatusAsync(_token, cancellation);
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
        else if (_sawRunning && (reply.State == "ok" || reply.State == "failed")) { _sawRunning = false; }
        return UpdateOutcome.Ok;
    }

    // Asks core to start an update. On Ok the page switches to polling at once; the real state comes from the next poll.
    public async Task<UpdateOutcome> StartAsync(CancellationToken cancellation = default)
    {
        if (!CanStart) { return UpdateOutcome.Failed; }
        Busy = true;
        Notice = null;
        Error = null;
        try
        {
            var reply = await _core.StartUpdateAsync(_token, cancellation);
            switch (reply.Result)
            {
                case AdminResult.Ok:
                    Notice = string.IsNullOrWhiteSpace(reply.Message) ? "The update has started." : reply.Message;
                    Running = true;
                    _sawRunning = true;
                    return UpdateOutcome.Ok;
                case AdminResult.Refused:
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

    // One poll step for the timer: asks core again and reports whether polling should go on.
    public async Task<bool> PollAsync(CancellationToken cancellation = default)
    {
        await LoadAsync(cancellation);
        return ShouldPoll;
    }

    // ---- text the page shows

    public string ConfirmText =>
        "This builds the latest " + ConfiguredRef + " and restarts the game, the website and telnet. "
        + PlayersText + " It takes several minutes and this page will disconnect while it restarts.";

    private string PlayersText => PlayersOnline switch
    {
        < 0 => "Players who are online will be disconnected after a save.",
        1 => "1 player is online and will be disconnected after a save.",
        var n => n + " players are online and will be disconnected after a save.",
    };

    public string LiveText => Status == null || string.IsNullOrEmpty(Status.LiveSha) ? "unknown" : (string.IsNullOrEmpty(Status.LiveRef) ? string.Empty : Status.LiveRef + " ") + Status.LiveSha;

    public string RemoteText => string.IsNullOrEmpty(Status?.RemoteHead) ? "unknown" : ShortSha(Status!.RemoteHead);

    public static string ShortSha(string sha) => sha.Length > 10 ? sha.Substring(0, 10) : sha;

    // "up to date" when the remote head is the live release; "a newer commit is available" when both are known and differ; empty when either is unknown.
    // (The number of commits behind is not cheap: it needs the history of both, so only the two short shas are shown.)
    public string ComparisonText
    {
        get
        {
            var live = Status?.LiveSha ?? string.Empty;
            var remote = Status?.RemoteHead ?? string.Empty;
            if (live.Length == 0 || remote.Length == 0) { return string.Empty; }
            return remote.StartsWith(live, StringComparison.OrdinalIgnoreCase) ? "up to date" : "a newer commit is available";
        }
    }

    public string LastResultText
    {
        get
        {
            if (Restarting) { return RestartingText; }
            return LastState switch
            {
                "running" => "Running now",
                "ok" => "Succeeded" + WhenText(),
                "failed" => "Failed" + WhenText(),
                _ => "No update has been run from this page yet",
            };
        }
    }

    private string WhenText()
    {
        var when = string.IsNullOrEmpty(Status?.FinishedAt) ? Status?.StartedAt : Status!.FinishedAt;
        return string.IsNullOrEmpty(when) ? string.Empty : " at " + when;
    }

    public string RunningText => Restarting ? RestartingText : Running ? "An update is running. This page checks again every few seconds." : "Not running";
}
