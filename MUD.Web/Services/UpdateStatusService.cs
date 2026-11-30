using MUD.Contracts;
using MUD.Web.Components.Shared;

namespace MUD.Web.Services;

// The one place the admin chrome learns that an update operation is running (scoped: one per browser circuit). It asks core for the update status
// (the same read the Update page uses; admin only in core), every 3 seconds while something runs and every 30 seconds otherwise, and tells the banner
// under the top bar. Only an admin's circuit ever starts it (the layout starts it for admins only); core refuses everyone else anyway.
//
// When core cannot be reached in the middle of an operation that is the restart, not an error: the banner says "restarting... waiting for the game"
// and the polling goes on until core answers and the final state is known. A service that never saw an operation running treats an unreachable core
// as nothing to show (no banner), because the chrome must not shout about a game that is simply down.
public sealed class UpdateStatusService : IDisposable
{
    public static readonly TimeSpan RunningInterval = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(30);

    private readonly IDeploymentClient _deploymentClient;
    private readonly Func<DateTime> _now;
    private CancellationTokenSource? _loop;
    private string _token = string.Empty;
    private bool _sawRunning;

    public UpdateStatusService(IDeploymentClient deploymentClient, Func<DateTime>? utcNow = null)
    {
        _deploymentClient = deploymentClient;
        _now = utcNow ?? (() => DateTime.UtcNow);
    }

    public UpdateStatusReply? Status { get; private set; }
    public bool Restarting { get; private set; }
    public bool Active => _loop != null;

    // Raised after every read that changed what the banner would say.
    public event Action? Changed;

    // True while an operation runs or the game is restarting under one.
    public bool OperationRunning => Restarting || (Status is { Running: true, State: "running" });

    // The banner line, or null when there is nothing to show.
    public string? BannerText => UpdateProgress.BannerText(Status, Restarting, _now());

    public TimeSpan NextInterval => OperationRunning ? RunningInterval : IdleInterval;

    // One read. Returns the delay before the next one.
    public async Task<TimeSpan> RefreshAsync(CancellationToken cancellation = default)
    {
        try
        {
            var reply = await _deploymentClient.GetUpdateStatusAsync(_token, cancellation);
            Restarting = false;
            Status = reply.Result == AdminResult.Ok && reply.Enabled ? reply : null;
            if (Status is { Running: true, State: "running" }) { _sawRunning = true; }
            else { _sawRunning = false; }
        }
        catch (CoreUnavailableException)
        {
            Restarting = _sawRunning;           // an operation was running: this is its restart
        }
        catch (CoreRefusedException)
        {
            // Not an admin, or the session ended (core restarted and forgot it): nothing to show, and nothing more to ask.
            Status = null; Restarting = false; _sawRunning = false;
            StopLoop();
        }
        catch (Exception)
        {
            Restarting = _sawRunning;
        }
        Changed?.Invoke();      // the countdown text changes every second even when the reply did not, so the banner redraws on every read
        return NextInterval;
    }

    // Starts reading for this admin token (idempotent). The loop ends with Dispose or when core refuses the token.
    public void Start(string token)
    {
        if (string.IsNullOrEmpty(token) || _loop != null) { return; }
        _token = token;
        var source = new CancellationTokenSource();
        _loop = source;
        _ = RunAsync(source.Token);
    }

    // The Update page just started an operation: look again at once and keep looking quickly.
    public async Task NudgeAsync() { if (_loop != null) { await RefreshAsync(); } }

    private async Task RunAsync(CancellationToken cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var delay = await RefreshAsync(cancellation);
                await Task.Delay(delay, cancellation);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private void StopLoop()
    {
        _loop?.Cancel();
        _loop = null;
    }

    public void Dispose() => StopLoop();
}
