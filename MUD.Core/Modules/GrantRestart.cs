namespace MUD.Core.Modules
{
    /// <summary>What the supervisor did about one module whose grants changed in a grants reload.</summary>
    public enum GrantRestartAction
    {
        /// <summary>The module was running (connected or ready); an orderly restart was requested so it reconnects with its new grants.</summary>
        Restarting,
        /// <summary>The module is not running (stopped, not enabled, starting, waiting to restart, failed, refused, or core knows no such module). Its next start uses the new grants.</summary>
        NotRunning,
        /// <summary>A hand-over, a module update or a restart is in progress for the module; it was left alone and the command has to be run again.</summary>
        Busy
    }

    /// <summary>One module's grant change together with what was done about it.</summary>
    public sealed class GrantRestart
    {
        public GrantRestart(ModuleGrantChange change, GrantRestartAction action)
        {
            Change = change;
            Action = action;
        }

        public ModuleGrantChange Change { get; }
        public GrantRestartAction Action { get; }
    }
}
