using System;

namespace MUD.Core.Modules
{
    /// <summary>A hand-over the pre-check reserved for one module: the validated new build and the running one it replaces.</summary>
    internal sealed class HandOverPlan
    {
        public string NewDirectory;
        public string NewExecutable;
        public string NewRelease;
        public ModuleDescription NewDescription;
        public string OldVersion;
        public string NewVersion;
        public string OldCommit;
        public string NewCommit;
        public int OldProcessId;
        public DateTime ReservedUtc;
        public bool Begun;
    }
}
