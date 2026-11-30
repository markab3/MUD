using System;

namespace MUD.Core.Modules
{
    /// <summary>
    /// Everything core knows about one module folder: what it found (folder, executable, description), where the module is in its life,
    /// its process and connection, and its crash history. Guarded by <see cref="ModuleTable.Lock"/>. Created by <see cref="ModuleTable"/>,
    /// filled in by the scanner, moved through its states by the lifecycle, the connection tracker and the overlap.
    /// </summary>
    internal sealed class ModuleRecord
    {
        public string Name;
        public string Directory;
        public string ExecutablePath;
        public ModuleDescription Description;
        public ModuleDescription LastGoodDescription;  // the last --describe that parsed; survives a later failed describe
        public string Problem;
        public DateTime ExecutableModifiedUtc;     // the in-memory scan cache (D67)
        public bool FolderMissing;
        public ModuleState State = ModuleState.Stopped;
        public ModuleProcess Process;
        public int ProcessId { get { return Process == null ? 0 : Process.Id; } }
        public DateTime StartedUtc;
        public DateTime? FirstStartUtc;            // start of the D70 timeout for this module; cleared by an admin start
        public DateTime? NextStartUtc;
        public readonly CrashHistory Crashes = new CrashHistory();
        public string ConnectionId;
        public bool ConnectionLost;
        public string RefusalReason;
        public string Detail = "";
        public bool RestartAfterStop;
        public StandbyInstance Handover;           // set while an overlapping restart or a hand-over is in progress (MODULES 5.3a, 5.3b)
        public bool PinnedFolder;                  // the module runs from a folder core was handed over to: a rescan of the start-up modules directory must not move it back (5.3b)
        public HandOverPlan Plan;                  // a hand-over was reserved or queued and has not finished
    }
}
