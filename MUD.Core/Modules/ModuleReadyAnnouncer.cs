using System;

namespace MUD.Core.Modules
{
    /// <summary>
    /// Tells the host a module became Ready, with its name, the executable it was started from and the build stamp its --describe reported
    /// (Unstamped when it reported none). The host uses it to write running/modules/&lt;name&gt;.json. Called outside the supervisor's lock;
    /// errors are logged and swallowed.
    /// </summary>
    internal sealed class ModuleReadyAnnouncer
    {
        private readonly Action<string> _log;

        public ModuleReadyAnnouncer(Action<string> log)
        {
            _log = log;
        }

        public Action<string, string, MUD.Contracts.BuildStamp> Hook { get; set; }

        public void Announce(string name, string executablePath, MUD.Contracts.BuildStamp build)
        {
            Action<string, string, MUD.Contracts.BuildStamp> hook = Hook;
            if (hook != null)
            {
                try { hook(name, executablePath, build); }
                catch (Exception ex) { _log("Could not record the running module '" + name + "': " + ex.GetType().Name); }
            }
        }
    }
}
