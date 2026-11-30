using System;
using System.Threading;

namespace MUD.Core.Modules
{
    /// <summary>
    /// The required gate (D21, D70): are the modules whose `--describe` says required all Ready, and if not, is the start-up already lost.
    /// It only reads the table. Owned by <see cref="ModuleSupervisor"/>; called by the start-up code through it.
    /// </summary>
    internal sealed class RequiredModuleGate
    {
        private readonly ModuleTable _table;
        private readonly ModuleSupervisorOptions _options;
        private readonly Func<DateTime> _utcNow;

        public RequiredModuleGate(ModuleTable table, ModuleSupervisorOptions options, Func<DateTime> utcNow)
        {
            _table = table;
            _options = options;
            _utcNow = utcNow;
        }

        /// <summary>
        /// Blocks until every module whose `--describe` says required is Ready. Returns null when they all are (also when there are none).
        /// Returns a clear error message when a required module is invalid, Failed, Refused, or is not Ready within the start-up timeout
        /// counted from its first start (D70: per required module).
        /// </summary>
        public string Wait(CancellationToken cancel)
        {
            while (!cancel.IsCancellationRequested)
            {
                string error;
                bool done = Check(out error);
                if (error != null) { return error; }
                if (done) { return null; }
                cancel.WaitHandle.WaitOne(50);
            }
            return "Waiting for the required modules was cancelled.";
        }

        /// <summary>True when the first scan is done and every required module is Ready (a failed gate also answers false). Does not wait.</summary>
        public bool IsOpen()
        {
            string error;
            return Check(out error);
        }

        /// <summary>One look at the gate. Returns true when nothing required is outstanding; <paramref name="error"/> is set when the gate has failed.</summary>
        public bool Check(out string error)
        {
            error = null;
            bool allReady = true;
            lock (_table.Lock)
            {
                // The first scan has not run yet: nothing is known, so nothing can be declared ready.
                if (!_table.Scanned) { return false; }
                DateTime now = _utcNow();
                foreach (ModuleRecord record in _table.InNameOrder())
                {
                    if (record.Description == null || !record.Description.Required) { continue; }
                    if (record.State == ModuleState.Ready) { continue; }
                    allReady = false;
                    string why = null;
                    if (record.Problem != null) { why = record.Problem; }
                    else if (record.State == ModuleState.Failed) { why = "it crashed " + _options.CrashLoopMaxCrashes + " times within " + _options.CrashLoopWindow.TotalSeconds + " s and was marked failed" + Suffix(record.Detail); }
                    else if (record.State == ModuleState.Refused) { why = "core refused it: " + record.RefusalReason; }
                    else if (record.FirstStartUtc.HasValue && now - record.FirstStartUtc.Value >= _options.StartupTimeout)
                    {
                        why = "it was not Ready within the start-up timeout of " + _options.StartupTimeout.TotalSeconds + " s (state: " + record.State + ")" + Suffix(record.Detail);
                    }
                    if (why != null)
                    {
                        error = "Required module '" + record.Name + "' is not ready: " + why + ". Core cannot open the game without it and is exiting. "
                            + "Fix the module, or remove its folder from " + _options.ModulesDirectory + ".";
                        return false;
                    }
                }
            }
            return allReady;
        }

        private static string Suffix(string detail) { return string.IsNullOrEmpty(detail) ? "" : " (" + detail + ")"; }
    }
}
