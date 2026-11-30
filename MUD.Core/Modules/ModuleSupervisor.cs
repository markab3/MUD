using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MUD.Core.Modules
{
    /// <summary>
    /// Core's child-process supervisor for modules (owner decisions D20, D21, D67, D68, D69, D70), reduced to the coordinator: it builds the
    /// parts, owns their lifetime and is the one door the admin commands, the host and the start-up gate use. The parts are
    /// <see cref="ModuleScanner"/> (finding and describing module folders, D67), <see cref="ModuleTable"/> (the state of every module),
    /// <see cref="ModuleLifecycle"/> (start, stop, watch, restart policy), <see cref="ModuleProcessLauncher"/> (the process itself and the
    /// stale-process check, D68), <see cref="ModuleOverlap"/> and <see cref="HandOverPlanner"/> (the orderly hand-over between two processes),
    /// <see cref="ModuleConnectionTracker"/> (what the registry reports) and <see cref="RequiredModuleGate"/> (D21, D70).
    ///
    /// All process work (describe, spawn, terminate) happens on the supervisor's own thread, never on the game thread: the admin
    /// command only queues a request and returns. There is no development token and no hand-run module (D69).
    /// </summary>
    public sealed class ModuleSupervisor : IDisposable
    {
        private readonly ModuleRegistry _registry;
        private readonly ModuleSupervisorOptions _options;
        private readonly Action<string> _log;
        private readonly ModuleTable _table;
        private readonly SupervisorThread _thread;
        private readonly GameThreadBridge _gameThread = new GameThreadBridge();
        private readonly ModuleReadyAnnouncer _announcer;
        private readonly ModuleScanner _scanner;
        private readonly HandOverReservations _reservations;
        private readonly HandOverPlanner _planner;
        private readonly ModuleOverlap _overlap;
        private readonly ModuleLifecycle _lifecycle;
        private readonly RequiredModuleGate _gate;
        private readonly Func<DateTime> _utcNow;

        public ModuleSupervisor(ModuleRegistry registry, ModuleSupervisorOptions options, string modulesSocketPath, Action<string> log = null, Func<DateTime> utcNow = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            if (modulesSocketPath == null) { throw new ArgumentNullException(nameof(modulesSocketPath)); }
            _log = log ?? Console.WriteLine;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);

            _table = new ModuleTable();
            _thread = new SupervisorThread(_options.TickInterval, Tick, _log);
            _announcer = new ModuleReadyAnnouncer(_log);
            var describer = new ModuleDescriber(_options, _log);
            var launcher = new ModuleProcessLauncher(_table, _registry, _options, modulesSocketPath, _log);
            _reservations = new HandOverReservations(_table, _utcNow, _registry.Logs, _log);
            _scanner = new ModuleScanner(_table, _options, describer, _registry.Logs, _log);
            _planner = new HandOverPlanner(_table, _options, describer, _reservations, _gameThread, _utcNow, _registry.Logs, _log);
            _overlap = new ModuleOverlap(_table, _registry, _options, launcher, _reservations, _gameThread, _announcer, _thread, _utcNow, _log);
            _lifecycle = new ModuleLifecycle(_table, _registry, _options, launcher, _overlap, new RestartPolicy(_options), _utcNow, _log);
            _gate = new RequiredModuleGate(_table, _options, _utcNow);
            new ModuleConnectionTracker(_table, _thread, _announcer).Subscribe(_registry);
        }

        public ModuleRegistry Registry { get { return _registry; } }

        public ModuleSupervisorOptions Options { get { return _options; } }

        /// <summary>
        /// Called (outside the supervisor's lock, errors swallowed) when a module became Ready, with its name, the executable it was started from and
        /// the build stamp its --describe reported (Unstamped when it reported none). The host uses it to write running/modules/&lt;name&gt;.json.
        /// </summary>
        public Action<string, string, MUD.Contracts.BuildStamp> ModuleBecameReady
        {
            get { return _announcer.Hook; }
            set { _announcer.Hook = value; }
        }

        /// <summary>Set by the host: runs work on the game thread and waits (World.TryRunOnGameThread). True only when it ran and returned true. Without it there is no hand-over.</summary>
        public Func<Func<bool>, bool> GameThreadRunner
        {
            get { return _gameThread.Runner; }
            set { _gameThread.Runner = value; }
        }

        // ---- starting and stopping the supervisor ----

        /// <summary>
        /// Starts the supervisor thread. It scans the modules directory and starts every valid module (D67: every module always runs;
        /// non-required modules start in the background and nothing waits for them).
        /// </summary>
        public void Start()
        {
            if (_thread.IsRunning) { throw new InvalidOperationException("The module supervisor is already running."); }
            if (!string.IsNullOrEmpty(_options.DeployRoot)) { MUD.Core.Deployment.OperationsWriter.FailRunning(_options.DeployRoot, "handover", "core was restarted while the hand-over ran"); }
            _thread.Enqueue(() => { _scanner.Scan(); _lifecycle.StartAllEligible(); });
            _thread.Start();
        }

        /// <summary>Stops watching, then ends every module process (terminate signal, grace period, kill). Safe to call twice.</summary>
        public void Stop()
        {
            _thread.Stop();
            _lifecycle.StopAll();
        }

        public void Dispose()
        {
            Stop();
        }

        /// <summary>One watch pass over every module.</summary>
        private void Tick()
        {
            _reservations.ExpireUnused();
            foreach (ModuleRecord record in _table.Snapshot())
            {
                if (_thread.StopRequested) { return; }
                _overlap.Watch(record);
                _lifecycle.Watch(record);
            }
        }

        // ---- the admin API (returns at once; the work happens on the supervisor thread) ----

        /// <summary>Queues a scan of the modules directory. Running modules are never touched (D67).</summary>
        public string RequestRescan()
        {
            _thread.Enqueue(() => { _scanner.Scan(); });
            return "Rescan requested. Use `modules list` to see the result.";
        }

        /// <summary>Queues a start. Clears Failed, Refused and the crash history (MODULES section 3).</summary>
        public string RequestStart(string name)
        {
            string problem = CheckName(name);
            if (problem != null) { return problem; }
            _thread.Enqueue(() => { _lifecycle.StartByAdmin(name); });
            return "Start of '" + name + "' requested.";
        }

        public string RequestStop(string name)
        {
            string problem = CheckName(name);
            if (problem != null) { return problem; }
            _thread.Enqueue(() => { _lifecycle.StopByAdmin(name, false); });
            return "Stop of '" + name + "' requested.";
        }

        public string RequestRestart(string name)
        {
            string problem = CheckName(name);
            if (problem != null) { return problem; }
            _thread.Enqueue(() => { _lifecycle.RestartByAdmin(name); });
            return "Restart of '" + name + "' requested.";
        }

        /// <summary>
        /// After a grants reload: asks for an orderly restart (the same as `modules restart`, not a hand-over: the build is the same, the module must
        /// reconnect to get its new grants) of every running module whose grants changed. A module that is not running is left alone, and one that is
        /// mid hand-over, mid update or mid restart is skipped. Answers what was done for each changed module, in the order given.
        /// </summary>
        public IReadOnlyList<GrantRestart> RestartForGrantChanges(IReadOnlyList<ModuleGrantChange> changes)
        {
            var updating = new HashSet<string>(StringComparer.Ordinal);
            foreach (MUD.Core.Deployment.OperationEntry operation in MUD.Core.Deployment.OperationsRecord.Read(_options.DeployRoot))
            {
                if (operation.State != "running") { continue; }
                foreach (string name in MUD.Core.Deployment.ModuleUpdateDriver.NamesOf(operation.Component)) { updating.Add(name); }
            }
            var result = new List<GrantRestart>();
            foreach (ModuleGrantChange change in changes)
            {
                GrantRestartAction action;
                ModuleRecord record;
                lock (_table.Lock)
                {
                    if (!_table.TryGet(change.Module, out record) || (record.State != ModuleState.Connected && record.State != ModuleState.Ready)) { action = GrantRestartAction.NotRunning; }
                    else if (record.Handover != null || record.Plan != null || updating.Contains(change.Module)) { action = GrantRestartAction.Busy; }
                    else { action = GrantRestartAction.Restarting; }
                }
                if (action == GrantRestartAction.Restarting) { RequestRestart(change.Module); }
                result.Add(new GrantRestart(change, action));
            }
            return result;
        }

        private string CheckName(string name)
        {
            if (_table.Contains(name)) { return null; }
            return "No module named '" + name + "'. Use `modules rescan`, then `modules list`.";
        }

        /// <summary>The state of every module core knows, by name.</summary>
        public IReadOnlyList<ModuleStatus> GetStatuses()
        {
            return _table.Statuses(_utcNow(), _options.CrashLoopWindow);
        }

        /// <summary>The in-memory log of a module the supervisor knows (its directory scan found it), or null for an unknown name.</summary>
        public ModuleLog GetLog(string name)
        {
            return _table.Contains(name) ? _registry.Logs.For(name) : null;
        }

        /// <summary>True when the module is in ModuleHost:EnabledModules; with no list every module found is enabled.</summary>
        public bool IsEnabled(string name)
        {
            return _options.IsEnabled(name);
        }

        // ---- the required gate (D21, D70) ----

        /// <summary>
        /// Blocks until every module whose `--describe` says required is Ready. Returns null when they all are (also when there are none).
        /// Returns a clear error message when a required module is invalid, Failed, Refused, or is not Ready within the start-up timeout
        /// counted from its first start (D70: per required module). The caller then exits with that message and stops the supervisor.
        /// Call after <see cref="Start"/>; the telnet front end is started only after this returns null.
        /// </summary>
        public string WaitForRequiredModules(CancellationToken cancel = default(CancellationToken))
        {
            return _gate.Wait(cancel);
        }

        /// <summary>True when the first scan is done and every required module is Ready (a failed gate also answers false). Does not wait.</summary>
        public bool IsRequiredGateOpen()
        {
            return _gate.IsOpen();
        }

        // ---- the hand-over to a new build (MODULES 5.3b) ----

        /// <summary>
        /// Runs the checks of the hand-over's rule (a), on the supervisor thread (it runs the new build's `--describe`), and reserves the one hand-over slot.
        /// Blocks the calling thread (the admin handler thread, never the game thread) until the supervisor has answered. Null when the supervisor is not running.
        /// </summary>
        public HandOverPlanInfo PrepareHandOver(string name)
        {
            if (!_thread.IsRunning) { return null; }
            var done = new TaskCompletionSource<HandOverPlanInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            _thread.Enqueue(() =>
            {
                try { done.TrySetResult(_planner.Prepare(name)); }
                catch (Exception ex)
                {
                    _registry.Logs.Report(name, "Hand-over check of '" + name + "' failed: " + ex.GetType().Name);
                    done.TrySetResult(new HandOverPlanInfo(HandOverPlanResult.Refused, HandOverPlanner.DescribeFailedMessage));
                }
            });
            if (!done.Task.Wait(_options.DescribeTimeout + TimeSpan.FromSeconds(20))) { return new HandOverPlanInfo(HandOverPlanResult.Unavailable, HandOverPlanner.BusyMessage); }
            return done.Task.Result;
        }

        /// <summary>Queues the hand-over the pre-check reserved (the caller has written the audit row first). Null when there is no reservation or the supervisor is not running.</summary>
        public string BeginHandOver(string name)
        {
            if (!_thread.IsRunning || !_reservations.TryBegin(name)) { return null; }
            _thread.Enqueue(() => { _overlap.StartHandOver(name); });
            return "Hand-over of '" + name + "' requested.";
        }

        /// <summary>Gives up a reservation that was not begun (the audit row could not be written).</summary>
        public void CancelHandOver(string name)
        {
            _reservations.Cancel(name);
        }
    }
}
