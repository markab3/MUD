using System;

namespace MUD.Core.Modules
{
    /// <summary>The new instance of an overlapping restart or a hand-over, from its spawn until it takes over or fails (MODULES 5.3a, 5.3b).</summary>
    internal sealed class StandbyInstance
    {
        public ModuleProcess Process;
        public int ProcessId { get { return Process == null ? 0 : Process.Id; } }
        public DateTime StartedUtc;
        public string ConnectionId;
        public bool Ready;
        public bool ConnectionLost;
        public string RefusalReason;
        // Module hand-over only (MODULES 5.3b):
        public bool IsHandOver;
        public string Directory;
        public string ExecutablePath;
        public ModuleDescription Description;
        public string OperationId;
        public OutputTail Tail;
    }
}
