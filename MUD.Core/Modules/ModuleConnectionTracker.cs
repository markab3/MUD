using System;

namespace MUD.Core.Modules
{
    /// <summary>
    /// Turns what the module registry reports (Hello accepted, Ready, connection gone, Hello refused; any thread) into changes of the module's
    /// record: the main instance's state, or the standby instance's flags while an overlap runs. It starts nothing and ends nothing; the
    /// lifecycle and the overlap act on what it recorded at their next look. Owned by <see cref="ModuleSupervisor"/>, which subscribes it.
    /// </summary>
    internal sealed class ModuleConnectionTracker
    {
        private readonly ModuleTable _table;
        private readonly SupervisorThread _thread;
        private readonly ModuleReadyAnnouncer _announcer;

        public ModuleConnectionTracker(ModuleTable table, SupervisorThread thread, ModuleReadyAnnouncer announcer)
        {
            _table = table;
            _thread = thread;
            _announcer = announcer;
        }

        public void Subscribe(ModuleRegistry registry)
        {
            registry.Connected += onConnected;
            registry.Ready += onReady;
            registry.Disconnected += onDisconnected;
            registry.Refused += onRefused;
        }

        private void onConnected(ModuleConnection connection)
        {
            lock (_table.Lock)
            {
                ModuleRecord record;
                if (!_table.TryGet(connection.ModuleName, out record)) { return; }
                if (record.Handover != null && connection.IsPending) { record.Handover.ConnectionId = connection.ConnectionId; return; }
                if (record.State != ModuleState.Starting) { return; }
                record.State = ModuleState.Connected;
                record.ConnectionId = connection.ConnectionId;
            }
        }

        private void onReady(ModuleConnection connection)
        {
            string readyName = null, readyExecutable = null;
            MUD.Contracts.BuildStamp readyBuild = null;
            lock (_table.Lock)
            {
                ModuleRecord record;
                if (!_table.TryGet(connection.ModuleName, out record)) { return; }
                if (record.Handover != null && record.Handover.ConnectionId == connection.ConnectionId) { record.Handover.Ready = true; _thread.Wake(); return; }
                if (record.ConnectionId != connection.ConnectionId) { return; }
                record.State = ModuleState.Ready;
                record.Detail = "";
                readyName = record.Name;
                readyExecutable = record.ExecutablePath;
                readyBuild = record.Description == null ? MUD.Contracts.BuildStamp.Unstamped : record.Description.Build;
            }
            _announcer.Announce(readyName, readyExecutable, readyBuild);
        }

        private void onDisconnected(ModuleConnection connection)
        {
            if (_thread.StopRequested) { return; }
            lock (_table.Lock)
            {
                ModuleRecord record;
                if (!_table.TryGet(connection.ModuleName, out record)) { return; }
                if (record.Handover != null && record.Handover.ConnectionId == connection.ConnectionId) { record.Handover.ConnectionLost = true; _thread.Wake(); return; }
                if (record.ConnectionId != connection.ConnectionId) { return; }
                if (record.State == ModuleState.Stopping) { return; }
                record.ConnectionLost = true;
            }
            _thread.Wake();
        }

        private void onRefused(string moduleName, string reason)
        {
            lock (_table.Lock)
            {
                ModuleRecord record;
                if (!_table.TryGet(moduleName, out record)) { return; }
                if (record.Handover != null) { record.Handover.RefusalReason = reason; _thread.Wake(); return; }
                if (record.State != ModuleState.Starting) { return; }
                record.RefusalReason = reason;
            }
            _thread.Wake();
        }
    }
}
