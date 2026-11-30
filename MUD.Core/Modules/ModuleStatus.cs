using System;
using System.Collections.Generic;

namespace MUD.Core.Modules
{
    /// <summary>Where a supervised module is in its life (MODULES section 3).</summary>
    public enum ModuleState
    {
        /// <summary>Known, not running, and no start is wanted (never started, stopped by an admin, or its folder is gone).</summary>
        Stopped,
        /// <summary>The process was spawned; no Hello has been accepted yet.</summary>
        Starting,
        /// <summary>Hello was accepted; the module has not called Ready.</summary>
        Connected,
        /// <summary>The module called Ready.</summary>
        Ready,
        /// <summary>The module ended unexpectedly; it is started again when the wait is over.</summary>
        Backoff,
        /// <summary>Too many crashes in the crash-loop window; not started again until an admin runs `modules start`.</summary>
        Failed,
        /// <summary>Core refused the module's Hello because of a contract mismatch or a required capability the grants file does not allow.</summary>
        Refused,
        /// <summary>An admin stop or a restart is in progress.</summary>
        Stopping
    }

    /// <summary>A copy of one module's state, for the `modules list` command and for tests.</summary>
    public sealed class ModuleStatus
    {
        public string Name { get; internal set; }
        public ModuleState State { get; internal set; }
        public string Problem { get; internal set; }
        public string Version { get; internal set; }
        public bool Required { get; internal set; }
        public uint ContractVersion { get; internal set; }
        public string ExecutablePath { get; internal set; }
        public int ProcessId { get; internal set; }
        public bool FolderMissing { get; internal set; }
        public int CrashesInWindow { get; internal set; }
        public DateTime? NextStartUtc { get; internal set; }
        public string Detail { get; internal set; }
        public string RefusalReason { get; internal set; }
        public IReadOnlyList<string> BehaviorTypes { get; internal set; }
        /// <summary>False until the module has been started once in this core run (the Behaviors catalogue says "not started").</summary>
        public bool EverStarted { get; internal set; }
        /// <summary>The behavior metadata from the last successful --describe (kept while the module is stopped or its folder is gone). Null when the module was never described: its behavior names are unknown.</summary>
        public IReadOnlyList<MUD.Core.Behaviors.Catalogue.BehaviorInfo> Catalogue { get; internal set; }
    }
}
