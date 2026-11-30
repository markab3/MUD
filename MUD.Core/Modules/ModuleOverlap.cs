using System;
using System.Threading;
using MUD.Core.Deployment;

namespace MUD.Core.Modules
{
    /// <summary>
    /// The orderly replacement of a running module by a second process: the overlapping restart (MODULES 5.3a, same folder) and the hand-over
    /// to a new build (MODULES 5.3b, the current release's folder). The new instance (<see cref="StandbyInstance"/>) is started next to the
    /// running one, which keeps serving until the new one is Ready; then the game is pointed at the new one and the old one ends. A failure
    /// at any step before the switch ends the new instance and leaves the old one untouched. Owned by <see cref="ModuleSupervisor"/>,
    /// called by <see cref="ModuleLifecycle"/> (restart, stop, watch) and through the supervisor's admin API (hand-over). Supervisor thread only.
    /// </summary>
    internal sealed class ModuleOverlap
    {
        private readonly ModuleTable _table;
        private readonly ModuleRegistry _registry;
        private readonly ModuleSupervisorOptions _options;
        private readonly ModuleProcessLauncher _launcher;
        private readonly HandOverReservations _reservations;
        private readonly GameThreadBridge _gameThread;
        private readonly ModuleReadyAnnouncer _announcer;
        private readonly SupervisorThread _thread;
        private readonly Func<DateTime> _utcNow;
        private readonly Action<string> _log;
        private readonly ModuleLogs _logs;

        public ModuleOverlap(ModuleTable table, ModuleRegistry registry, ModuleSupervisorOptions options, ModuleProcessLauncher launcher,
            HandOverReservations reservations, GameThreadBridge gameThread, ModuleReadyAnnouncer announcer, SupervisorThread thread,
            Func<DateTime> utcNow, Action<string> log)
        {
            _table = table;
            _registry = registry;
            _logs = registry.Logs;
            _options = options;
            _launcher = launcher;
            _reservations = reservations;
            _gameThread = gameThread;
            _announcer = announcer;
            _thread = thread;
            _utcNow = utcNow;
            _log = log;
        }

        // ---- the overlapping restart (5.3a) ----

        /// <summary>
        /// `modules restart`: a Ready module is replaced by an overlap. Returns true when the request is dealt with here (started, refused or
        /// ignored); false when there is no live routing to protect and the caller does the plain stop-and-start.
        /// </summary>
        public bool TryRestart(ModuleRecord record)
        {
            string name = record.Name;
            bool overlap;
            lock (_table.Lock)
            {
                if (record.Handover != null || record.Plan != null)
                {
                    _logs.Report(name, "Module '" + name + "' is already being restarted or handed over; the second restart is ignored.");
                    return true;
                }
                overlap = record.State == ModuleState.Ready && record.Process != null;
                if (!overlap) { return false; }
                if (record.Problem != null || record.FolderMissing || record.Description == null)
                {
                    string why = record.Problem ?? "its folder is gone";
                    record.Detail = "restart failed: " + why;
                    _logs.Report(name, "Module '" + name + "' is not restarted: " + why + ". The running instance is kept.");
                    return true;
                }
                record.Handover = new StandbyInstance { StartedUtc = _utcNow() };
                record.Detail = "restart in progress";
                _registry.ExpectHandover(name);
            }
            Spawn(record);
            return true;
        }

        // ---- the hand-over to a new build (5.3b) ----

        /// <summary>Phase 1, start-new (rule b): start the candidate from the new folder in standby. Supervisor thread.</summary>
        public void StartHandOver(string name)
        {
            ModuleRecord record;
            HandOverPlan plan;
            lock (_table.Lock)
            {
                if (!_table.TryGet(name, out record)) { return; }
                plan = record.Plan;
            }
            if (plan == null) { return; }

            string operation = OperationsWriter.Begin(_options.DeployRoot, "module:" + name, "handover", "start-new", plan.OldCommit, plan.NewCommit,
                "starting the new build next to the running one (" + plan.OldVersion + " -> " + plan.NewVersion + ")", _utcNow);
            string refusal = null;
            lock (_table.Lock)
            {
                if (record.State != ModuleState.Ready || record.Process == null || record.ProcessId != plan.OldProcessId || record.Handover != null) { refusal = "the running instance changed before the hand-over could start"; }
                else
                {
                    record.Handover = new StandbyInstance
                    {
                        StartedUtc = _utcNow(),
                        IsHandOver = true,
                        Directory = plan.NewDirectory,
                        ExecutablePath = plan.NewExecutable,
                        Description = plan.NewDescription,
                        OperationId = operation,
                        Tail = new OutputTail()
                    };
                    record.Detail = "hand-over in progress";
                    _registry.ExpectHandover(name, true);
                }
            }
            if (refusal != null)
            {
                _reservations.Release(record);
                OperationsWriter.Update(_options.DeployRoot, operation, null, "failed", refusal, null, _utcNow);
                _logs.Report(name, "Module '" + name + "' hand-over not started: " + refusal + ".");
                return;
            }
            _logs.Report(name, "Module '" + name + "' hand-over: starting " + plan.NewVersion + " from " + plan.NewDirectory + " (running: " + plan.OldVersion + ").");
            Spawn(record);
        }

        /// <summary>
        /// Phases 2 and 3 (rules c, d): the candidate is Ready. Point the game at it on the game thread, then end the old instance. Supervisor thread.
        /// A failure before the switch leaves the old instance serving.
        /// </summary>
        private void CompleteHandOver(ModuleRecord record, StandbyInstance handover)
        {
            string name = record.Name;
            HandOverPlan plan;
            lock (_table.Lock) { plan = record.Plan; }
            RecordOperation(handover.OperationId, "switch", "running", "the new build is Ready; pointing the game at it");

            ModuleConnection fresh = _registry.Find(handover.ConnectionId);
            ModuleConnection previous = null;
            Func<ModuleConnection, bool> switchRouting = candidate =>
            {
                // On the game thread: no event is being dispatched. One registry step makes the candidate the module's routing entry.
                lock (_table.Lock)
                {
                    if (record.Handover != handover || record.Process == null || record.Process.HasExited) { return false; }
                }
                ModuleConnection old;
                if (!_registry.SwitchTo(candidate, out old)) { return false; }
                previous = old;
                return true;
            };

            bool switched;
            Func<Func<bool>, bool> run = _gameThread.Runner;
            try { switched = run != null && fresh != null && run(() => switchRouting(fresh)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _logs.Report(name, "Module '" + name + "' hand-over: the switch failed (" + ex.GetType().Name + ")."); switched = false; }
            if (!switched)
            {
                Fail(record, "the game could not be pointed at the new instance (the game thread did not run the switch, or the new connection was gone)");
                return;
            }

            // The game now routes to the new instance. Make the supervisor's record say so before anything else can look at it.
            ModuleProcess oldProcess;
            int oldProcessId;
            lock (_table.Lock)
            {
                oldProcess = record.Process;
                oldProcessId = record.ProcessId;
                record.Process = handover.Process;
                record.ConnectionId = handover.ConnectionId;
                record.StartedUtc = handover.StartedUtc;
                record.ConnectionLost = false;
                record.Directory = handover.Directory;
                record.ExecutablePath = handover.ExecutablePath;
                record.Description = handover.Description;
                record.LastGoodDescription = handover.Description;
                record.Problem = null;
                record.FolderMissing = false;
                record.PinnedFolder = true;
                try { record.ExecutableModifiedUtc = System.IO.File.GetLastWriteTimeUtc(handover.ExecutablePath); } catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { }
                record.Detail = "";
                record.Handover = null;
            }
            _registry.EndHandover(name);
            _logs.Report(name, "Module '" + name + "' hand-over: process " + handover.ProcessId + " is Ready and now receives the module's events; the old process " + oldProcessId + " gets " + _options.HandOverDrain.TotalMilliseconds + " ms to answer what it was given, then ends.");
            _announcer.Announce(name, handover.ExecutablePath, handover.Description.Build);

            RecordOperation(handover.OperationId, "stop-old", "running", "pointed at the new build; ending the old process " + oldProcessId);
            // In-flight work of the old instance: Before deliveries it was already given are answered through its still-open connection
            // (a verdict is accepted from any open connection; one that arrives after the chain deadline counts as a miss, D16/D60). The drain is
            // longer than that deadline. Deliveries queued to it before the switch are still written to its stream; nothing is queued to it after.
            DateTime drainEnds = _utcNow() + _options.HandOverDrain;
            while (_utcNow() < drainEnds && !_thread.StopRequested) { Thread.Sleep(10); }
            _launcher.EndDetached(name, oldProcess);
            if (previous != null) { _registry.Disconnect(previous, "replaced by a hand-over"); }
            _reservations.Release(record);
            RecordOperation(handover.OperationId, "stop-old", "ok", "handed over " + (plan == null ? "" : plan.OldVersion + " -> " + plan.NewVersion), plan == null ? null : plan.NewCommit);
            _logs.Report(name, "Module '" + name + "' handed over" + (plan == null ? "" : " (" + plan.OldVersion + " -> " + plan.NewVersion + ")") + ".");
        }

        // ---- both ----

        private void Spawn(ModuleRecord record)
        {
            ModuleProcess process;
            try
            {
                StandbyInstance pending;
                lock (_table.Lock) { pending = record.Handover; }
                process = pending != null && pending.IsHandOver
                    ? _launcher.Launch(record.Name, pending.ExecutablePath, pending.Directory, pending.Description, record.ProcessId, pending.Tail)
                    : _launcher.Launch(record.Name, record.ExecutablePath, record.Directory, record.Description, record.ProcessId, null);
            }
            catch (Exception ex)
            {
                Fail(record, "the new process could not be started: " + ex.Message);
                return;
            }
            lock (_table.Lock)
            {
                if (record.Handover == null) { process.Kill(); return; }
                record.Handover.Process = process;
            }
            _logs.Report(record.Name, "Module '" + record.Name + "' " + (IsHandOverOf(record) ? "hand-over" : "restart") + ": new instance started as process " + process.Id + "; the running instance (process " + record.ProcessId + ") keeps serving until it is Ready.");
        }

        /// <summary>
        /// Runs at the start of every watch pass for a record. If the running instance ended during the overlap, the overlap is abandoned
        /// (the normal crash handling of this pass takes over); otherwise the new instance is checked.
        /// </summary>
        public void Watch(ModuleRecord record)
        {
            ModuleProcess running;
            bool oldLost;
            lock (_table.Lock)
            {
                if (record.Handover == null) { return; }
                running = record.Process;
                oldLost = record.ConnectionLost || record.RefusalReason != null;
            }
            if (running == null || running.HasExited || oldLost)
            {
                Fail(record, "the running instance ended during the " + (IsHandOverOf(record) ? "hand-over" : "restart"));
                return;
            }
            Tick(record, _utcNow());
        }

        /// <summary>One look at a restart in progress. Runs on the supervisor thread. Returns true when the overlap has ended (done or failed).</summary>
        private bool Tick(ModuleRecord record, DateTime now)
        {
            StandbyInstance handover;
            lock (_table.Lock) { handover = record.Handover; }
            if (handover == null) { return false; }
            if (handover.Process == null) { return false; }   // the spawn call has not returned yet

            string failure = null;
            bool ready;
            lock (_table.Lock)
            {
                ready = handover.Ready;
                if (handover.RefusalReason != null) { failure = "core refused the new instance: " + handover.RefusalReason; }
                else if (handover.Process.HasExited) { failure = "the new process exited (" + handover.Process.ExitDescription() + ")" + TailSuffix(handover); }
                else if (handover.ConnectionLost) { failure = "the new instance lost its connection to core"; }
                else if (!ready && now - handover.StartedUtc >= _options.StartupTimeout) { failure = "the new instance was not Ready within the start-up timeout of " + _options.StartupTimeout.TotalSeconds + " s" + TailSuffix(handover); }
            }
            if (failure != null) { Fail(record, failure); return true; }
            if (!ready) { return false; }
            if (handover.IsHandOver) { CompleteHandOver(record, handover); return true; }

            ModuleConnection fresh = _registry.Find(handover.ConnectionId);
            ModuleConnection previous;
            if (!_registry.Promote(fresh, out previous))
            {
                Fail(record, "the new instance's connection was gone when it was to take over");
                return true;
            }

            ModuleProcess oldProcess;
            int oldProcessId;
            lock (_table.Lock)
            {
                oldProcess = record.Process;
                oldProcessId = record.ProcessId;
                record.Process = handover.Process;
                record.ConnectionId = handover.ConnectionId;
                record.StartedUtc = handover.StartedUtc;
                record.ConnectionLost = false;
                record.Detail = "";
                record.Handover = null;
            }
            _registry.EndHandover(record.Name);
            _logs.Report(record.Name, "Module '" + record.Name + "' restart: process " + handover.ProcessId + " is Ready and now receives the module's events; ending the old process " + oldProcessId + ".");
            _launcher.EndDetached(record.Name, oldProcess);
            if (previous != null) { _registry.Disconnect(previous, "replaced by a restart"); }
            _logs.Report(record.Name, "Module '" + record.Name + "' restarted.");
            return true;
        }

        /// <summary>Gives up an overlap in progress: ends the new instance and leaves the running one untouched. <paramref name="report"/> false: cancelled, not failed.</summary>
        public void Fail(ModuleRecord record, string reason, bool report = true)
        {
            StandbyInstance handover;
            lock (_table.Lock)
            {
                handover = record.Handover;
                if (handover == null) { return; }
                record.Handover = null;
                if (handover.IsHandOver) { _reservations.Release(record); }
                if (report) { record.Detail = (handover.IsHandOver ? "hand-over failed: " : "restart failed: ") + reason; }
            }
            if (handover.IsHandOver) { RecordOperation(handover.OperationId, null, report ? "failed" : "cancelled", report ? reason : "cancelled by an admin stop or core stopping"); }
            _registry.EndHandover(record.Name);
            // The old instance is already authenticated, so dropping the token entry of the new spawn only closes the door on it.
            _registry.Tokens.Revoke(record.Name);
            if (handover.ConnectionId != null) { _registry.Disconnect(_registry.Find(handover.ConnectionId), "restart failed"); }
            if (handover.Process != null) { _launcher.EndDetached(record.Name, handover.Process); }
            string what = handover.IsHandOver ? "hand-over" : "restart";
            _logs.Report(record.Name, report
                ? "Module '" + record.Name + "' " + what + " failed: " + reason + ". The running instance was not touched."
                : "Module '" + record.Name + "' " + what + " cancelled.");
        }

        private bool IsHandOverOf(ModuleRecord record)
        {
            lock (_table.Lock) { return record.Handover != null && record.Handover.IsHandOver; }
        }

        private void RecordOperation(string id, string phase, string state, string message, string toCommit = null)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(_options.DeployRoot)) { return; }
            OperationsWriter.Update(_options.DeployRoot, id, phase, state, message, toCommit, _utcNow);
        }

        private static string TailSuffix(StandbyInstance handover)
        {
            if (handover == null || handover.Tail == null) { return string.Empty; }
            string text = handover.Tail.Text();
            return text.Length == 0 ? " (the new process printed nothing)" : " (its last output: " + text + ")";
        }
    }
}
