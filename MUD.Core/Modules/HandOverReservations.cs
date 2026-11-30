using System;

namespace MUD.Core.Modules
{
    /// <summary>
    /// The one hand-over slot (MODULES 5.3b): at most one module is being handed over at a time. <see cref="HandOverPlanner"/> reserves it after
    /// its checks, the admin begins or cancels the reservation, and <see cref="ModuleOverlap"/> releases it when the hand-over ends. A reservation
    /// nobody begins (the request thread died between the check and the audit row) is dropped after <see cref="Life"/>. Guarded by
    /// <see cref="ModuleTable.Lock"/>; owned by <see cref="ModuleSupervisor"/>.
    /// </summary>
    internal sealed class HandOverReservations
    {
        /// <summary>How long a reservation made by the pre-check waits for BeginHandOver (the audit row is written in between) before it is dropped.</summary>
        private static readonly TimeSpan Life = TimeSpan.FromSeconds(60);

        private readonly ModuleTable _table;
        private readonly Func<DateTime> _utcNow;
        private readonly Action<string> _log;
        private readonly ModuleLogs _logs;
        private string _active;   // the module of the hand-over in progress; guarded by the table lock

        public HandOverReservations(ModuleTable table, Func<DateTime> utcNow, ModuleLogs logs, Action<string> log)
        {
            _table = table;
            _utcNow = utcNow;
            _log = log;
            _logs = logs;
        }

        /// <summary>True when a hand-over is reserved or running for any module, or the module already has a plan or an overlap. Call under the table lock.</summary>
        public bool IsBusy(ModuleRecord record)
        {
            return _active != null || record.Plan != null || record.Handover != null;
        }

        /// <summary>Reserves the slot for the module. Call under the table lock, after <see cref="IsBusy"/> said no.</summary>
        public void Reserve(ModuleRecord record, HandOverPlan plan)
        {
            record.Plan = plan;
            _active = record.Name;
        }

        /// <summary>Marks the reservation begun. False when the module has no reservation or it was already begun.</summary>
        public bool TryBegin(string name)
        {
            lock (_table.Lock)
            {
                ModuleRecord record;
                if (string.IsNullOrEmpty(name) || !_table.TryGet(name, out record) || record.Plan == null || record.Plan.Begun) { return false; }
                record.Plan.Begun = true;
                return true;
            }
        }

        /// <summary>Gives up a reservation that was not begun (the audit row could not be written).</summary>
        public void Cancel(string name)
        {
            lock (_table.Lock)
            {
                ModuleRecord record;
                if (string.IsNullOrEmpty(name) || !_table.TryGet(name, out record) || record.Plan == null || record.Plan.Begun) { return; }
                Release(record);
            }
        }

        public void Release(ModuleRecord record)
        {
            lock (_table.Lock)
            {
                record.Plan = null;
                if (string.Equals(_active, record.Name, StringComparison.Ordinal)) { _active = null; }
            }
        }

        /// <summary>Drops reservations nobody began.</summary>
        public void ExpireUnused()
        {
            lock (_table.Lock)
            {
                DateTime now = _utcNow();
                foreach (ModuleRecord record in _table.Snapshot())
                {
                    if (record.Plan != null && !record.Plan.Begun && now - record.Plan.ReservedUtc > Life)
                    {
                        _logs.Report(record.Name, "Module '" + record.Name + "' hand-over reservation expired unused.");
                        Release(record);
                    }
                }
            }
        }
    }
}
