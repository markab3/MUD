using System;
using System.Collections.Generic;
using MUD.Core.Modules;

namespace MUD.Core.Administration
{
    /// <summary>
    /// What the Admin service needs from the module supervisor. The supervisor is the only owner of module state and logic; this is a
    /// seam so tests can supply a fake and so the Admin service can be built before the supervisor exists.
    /// </summary>
    public interface IModuleControl
    {
        /// <summary>The state of every module core knows, or null when the supervisor is not running.</summary>
        IReadOnlyList<ModuleStatus> GetStatuses();

        /// <summary>Queues a start on the supervisor thread (it clears Failed, Refused and the crash history). Null when the supervisor is not running.</summary>
        string RequestStart(string name);

        /// <summary>Queues a stop on the supervisor thread. Null when the supervisor is not running.</summary>
        string RequestStop(string name);

        /// <summary>Queues a restart on the supervisor thread (overlapping for a Ready module, plain stop and start otherwise). Null when the supervisor is not running.</summary>
        string RequestRestart(string name);

        /// <summary>
        /// Module hand-over (MODULES 5.3b), step 1: checks the current release's build of the module and reserves the one hand-over slot. Blocks until the
        /// supervisor has answered (it runs the new build's --describe). Null when the supervisor is not running. A host without hand-over answers null.
        /// </summary>
        HandOverPlanInfo PrepareHandOver(string name) { return null; }

        /// <summary>Hand-over step 2, after the audit row exists: starts the reserved hand-over. Null when there is no reservation.</summary>
        string BeginHandOver(string name) { return null; }

        /// <summary>Gives up a reservation (the audit row could not be written).</summary>
        void CancelHandOver(string name) { }

        /// <summary>True when the module is in ModuleHost:EnabledModules (core starts it by itself); a host with no list enables every module found.</summary>
        bool IsEnabled(string name) { return true; }

        /// <summary>The in-memory log of a module the supervisor knows, or null for an unknown name (or a host with no module logs).</summary>
        ModuleLog GetLog(string name) { return null; }
    }

    /// <summary>The real thing: the World's supervisor, looked up on each call because it is attached after the Admin service is built.</summary>
    public sealed class SupervisorModuleControl : IModuleControl
    {
        private readonly Func<ModuleSupervisor> _supervisor;

        public SupervisorModuleControl(Func<ModuleSupervisor> supervisor)
        {
            _supervisor = supervisor ?? throw new ArgumentNullException(nameof(supervisor));
        }

        public IReadOnlyList<ModuleStatus> GetStatuses() { return _supervisor()?.GetStatuses(); }

        public string RequestStart(string name) { return _supervisor()?.RequestStart(name); }

        public string RequestStop(string name) { return _supervisor()?.RequestStop(name); }

        public string RequestRestart(string name) { return _supervisor()?.RequestRestart(name); }

        public HandOverPlanInfo PrepareHandOver(string name) { return _supervisor()?.PrepareHandOver(name); }

        public string BeginHandOver(string name) { return _supervisor()?.BeginHandOver(name); }

        public void CancelHandOver(string name) { _supervisor()?.CancelHandOver(name); }

        public bool IsEnabled(string name) { ModuleSupervisor s = _supervisor(); return s == null || s.IsEnabled(name); }

        public ModuleLog GetLog(string name) { return _supervisor()?.GetLog(name); }
    }
}
