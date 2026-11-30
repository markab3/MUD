using System;
using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Modules
{
    /// <summary>
    /// Starting, stopping and watching the process of each module, and what follows when one ends without an admin asking: restart after a
    /// wait, or Failed (<see cref="RestartPolicy"/>). The decisions about one module's life live here; building and ending the process is
    /// <see cref="ModuleProcessLauncher"/>, the replacement by a second process is <see cref="ModuleOverlap"/>. Owned by
    /// <see cref="ModuleSupervisor"/>; every method runs on the supervisor thread.
    /// </summary>
    internal sealed class ModuleLifecycle
    {
        private readonly ModuleTable _table;
        private readonly ModuleRegistry _registry;
        private readonly ModuleSupervisorOptions _options;
        private readonly ModuleProcessLauncher _launcher;
        private readonly ModuleOverlap _overlap;
        private readonly RestartPolicy _policy;
        private readonly Func<DateTime> _utcNow;
        private readonly Action<string> _log;
        private readonly ModuleLogs _logs;

        public ModuleLifecycle(ModuleTable table, ModuleRegistry registry, ModuleSupervisorOptions options, ModuleProcessLauncher launcher,
            ModuleOverlap overlap, RestartPolicy policy, Func<DateTime> utcNow, Action<string> log)
        {
            _table = table;
            _registry = registry;
            _logs = registry.Logs;
            _options = options;
            _launcher = launcher;
            _overlap = overlap;
            _policy = policy;
            _utcNow = utcNow;
            _log = log;
        }

        public void StartAllEligible()
        {
            List<string> names;
            lock (_table.Lock) { names = _table.Snapshot().Where(r => r.State == ModuleState.Stopped && r.Problem == null && !r.FolderMissing).Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal).ToList(); }
            foreach (string name in names)
            {
                if (!_options.IsEnabled(name))
                {
                    _logs.Report(name, "Module '" + name + "' is found but not in ModuleHost:EnabledModules; it is not started (`modules start " + name + "` starts it).");
                    continue;
                }
                StartModule(name);
            }
        }

        public void StartByAdmin(string name)
        {
            lock (_table.Lock)
            {
                ModuleRecord record;
                if (!_table.TryGet(name, out record)) { return; }
                if (record.State == ModuleState.Starting || record.State == ModuleState.Connected || record.State == ModuleState.Ready || record.State == ModuleState.Stopping)
                {
                    _logs.Report(name, "Module '" + name + "' is already " + record.State + "; start ignored.");
                    return;
                }
                record.Crashes.Clear();
                record.FirstStartUtc = null;
                record.RefusalReason = null;
            }
            StartModule(name);
        }

        /// <summary>
        /// `modules restart` (MODULES 5.3a). A Ready module is replaced by an overlap: the new instance starts first and the old one ends only
        /// after the new one is Ready. In every other state there is no live routing to protect, so it is the plain stop-and-start.
        /// </summary>
        public void RestartByAdmin(string name)
        {
            ModuleRecord record;
            if (!_table.TryGet(name, out record)) { return; }
            if (!_overlap.TryRestart(record)) { StopByAdmin(name, true); }
        }

        public void StopByAdmin(string name, bool restart)
        {
            ModuleRecord record;
            if (!_table.TryGet(name, out record)) { return; }
            _overlap.Fail(record, "cancelled by an admin stop", false);
            lock (_table.Lock)
            {
                if (record.Process == null)
                {
                    // Nothing runs: a stop only cancels a pending restart; a restart is a plain start.
                    if (record.State == ModuleState.Backoff || record.State == ModuleState.Failed || record.State == ModuleState.Refused) { record.State = ModuleState.Stopped; record.NextStartUtc = null; }
                }
                else
                {
                    record.State = ModuleState.Stopping;
                    record.RestartAfterStop = restart;
                }
            }
            if (record.Process != null)
            {
                _launcher.End(record);
                lock (_table.Lock) { record.State = ModuleState.Stopped; record.RestartAfterStop = false; }
                _logs.Report(name, "Module '" + name + "' stopped.");
            }
            if (restart) { StartByAdmin(name); }
        }

        /// <summary>Starts one module: stale-process check (D68), new token (D17), spawn with the token in the environment.</summary>
        private void StartModule(string name)
        {
            ModuleRecord record;
            lock (_table.Lock)
            {
                if (!_table.TryGet(name, out record)) { return; }
                if (record.Problem != null || record.FolderMissing || record.Description == null)
                {
                    _logs.Report(name, "Module '" + name + "' is not started: " + (record.Problem ?? "its folder is gone") + ".");
                    return;
                }
                if (!record.FirstStartUtc.HasValue) { record.FirstStartUtc = _utcNow(); }
                record.State = ModuleState.Starting;
                record.StartedUtc = _utcNow();
                record.ConnectionId = null;
                record.ConnectionLost = false;
                record.Detail = "";
            }

            ModuleProcess process;
            try { process = _launcher.Launch(name, record.ExecutablePath, record.Directory, record.Description, 0, null); }
            catch (Exception ex)
            {
                _logs.Report(name, "Module '" + name + "' could not be started: " + ex.Message);
                OnProcessEnded(record, "could not be started: " + ex.Message);
                return;
            }

            lock (_table.Lock) { record.Process = process; }
            _logs.Report(name, "Module '" + name + "' started as process " + process.Id + ".");
        }

        /// <summary>Ends every module process on core stop: terminate signals first so the grace periods run side by side, then wait for each.</summary>
        public void StopAll()
        {
            foreach (ModuleRecord pending in _table.Snapshot().Where(r => r.Handover != null)) { _overlap.Fail(pending, "core is stopping", false); }
            List<ModuleRecord> running;
            lock (_table.Lock) { running = _table.Snapshot().Where(r => r.Process != null).ToList(); }
            if (running.Count == 0) { return; }
            foreach (ModuleRecord record in running)
            {
                lock (_table.Lock) { record.State = ModuleState.Stopping; }
                ModuleProcessSupport.SendTerminate(record.ProcessId);
            }
            foreach (ModuleRecord record in running)
            {
                _launcher.End(record);
                lock (_table.Lock) { record.State = ModuleState.Stopped; }
            }
            _log("All module processes stopped.");
        }

        // ---- the watch ----

        /// <summary>One look at one module: has it been refused, exited, lost its connection, timed out or hung, or is its backoff over?</summary>
        public void Watch(ModuleRecord record)
        {
            ModuleState state;
            ModuleProcess process;
            bool lost;
            DateTime startedUtc;
            string refusal;
            lock (_table.Lock) { state = record.State; process = record.Process; lost = record.ConnectionLost; startedUtc = record.StartedUtc; refusal = record.RefusalReason; }
            DateTime now = _utcNow();

            switch (state)
            {
                case ModuleState.Starting:
                case ModuleState.Connected:
                case ModuleState.Ready:
                    if (refusal != null)
                    {
                        _launcher.End(record);
                        lock (_table.Lock) { record.State = ModuleState.Refused; }
                        _logs.Report(record.Name, "Module '" + record.Name + "' was refused and is not restarted: " + refusal);
                    }
                    else if (process != null && process.HasExited)
                    {
                        string code = process.ExitDescription();
                        _launcher.End(record);
                        OnProcessEnded(record, "the process exited (" + code + ")");
                    }
                    else if (lost)
                    {
                        _launcher.End(record);
                        OnProcessEnded(record, "the connection to core was lost");
                    }
                    else if (state != ModuleState.Ready && now - startedUtc >= _options.StartupTimeout)
                    {
                        _launcher.End(record);
                        OnProcessEnded(record, "it was not Ready within the start-up timeout of " + Format(_options.StartupTimeout));
                    }
                    else if (state == ModuleState.Ready && IsHung(record, now))
                    {
                        _launcher.End(record);
                        OnProcessEnded(record, "it stopped answering Ping for " + Format(_options.PingTimeout));
                    }
                    break;

                case ModuleState.Backoff:
                    DateTime? next;
                    lock (_table.Lock) { next = record.NextStartUtc; }
                    if (next.HasValue && now >= next.Value) { StartModule(record.Name); }
                    break;
            }
        }

        private bool IsHung(ModuleRecord record, DateTime now)
        {
            ModuleConnection connection = _registry.FindByModule(record.Name);
            if (connection == null) { return false; }
            return now - connection.LastPingUtc >= _options.PingTimeout;
        }

        /// <summary>The module ended without an admin asking (crash, lost connection, hung, start-up timeout): backoff or Failed.</summary>
        private void OnProcessEnded(ModuleRecord record, string reason)
        {
            lock (_table.Lock)
            {
                DateTime now = _utcNow();
                record.Process = null;
                record.ConnectionId = null;
                record.ConnectionLost = false;
                _registry.Tokens.Revoke(record.Name);
                RestartPolicy.Decision decision = _policy.OnCrash(record.Crashes, now);
                record.Detail = reason;
                if (decision.Failed)
                {
                    record.State = ModuleState.Failed;
                    record.NextStartUtc = null;
                    _logs.Report(record.Name, "Module '" + record.Name + "' ended (" + reason + ") and has now crashed " + decision.Crashes + " times within " + Format(_options.CrashLoopWindow)
                        + ": marked failed. It is not restarted until an admin runs `modules start " + record.Name + "`.");
                    return;
                }
                record.State = ModuleState.Backoff;
                record.NextStartUtc = now + decision.Delay;
                _logs.Report(record.Name, "Module '" + record.Name + "' ended (" + reason + "). Restart " + decision.Crashes + " of " + (_options.CrashLoopMaxCrashes - 1) + " allowed in " + Format(_options.CrashLoopWindow) + ", in " + Format(decision.Delay) + ".");
            }
        }

        private static string Format(TimeSpan span) { return span.TotalSeconds + " s"; }
    }
}
