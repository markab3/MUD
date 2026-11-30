using System;
using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Modules
{
    /// <summary>
    /// The registry of module state: one <see cref="ModuleRecord"/> per module folder core knows, and the one lock that guards all of them
    /// (the supervisor thread, the connection events and the admin readers share it). Owned by <see cref="ModuleSupervisor"/>, which hands
    /// it to every part that reads or changes a record. It answers the admin API's question (<see cref="Statuses"/>) and nothing else.
    /// </summary>
    internal sealed class ModuleTable
    {
        private readonly Dictionary<string, ModuleRecord> _records = new Dictionary<string, ModuleRecord>(StringComparer.Ordinal);

        /// <summary>Guards every record and the table. Re-entrant: a part that already holds it may call another that takes it.</summary>
        public readonly object Lock = new object();

        /// <summary>True once the first scan finished: before that nothing is known, so nothing can be declared ready.</summary>
        public bool Scanned;

        public bool TryGet(string name, out ModuleRecord record)
        {
            lock (Lock) { return _records.TryGetValue(name, out record); }
        }

        /// <summary>The record of the module, created when it is new.</summary>
        public ModuleRecord GetOrAdd(string name, out bool isNew)
        {
            lock (Lock)
            {
                ModuleRecord record;
                isNew = !_records.TryGetValue(name, out record);
                if (isNew)
                {
                    record = new ModuleRecord { Name = name };
                    _records[name] = record;
                }
                return record;
            }
        }

        public bool Contains(string name)
        {
            lock (Lock) { return !string.IsNullOrEmpty(name) && _records.ContainsKey(name); }
        }

        public List<ModuleRecord> Snapshot()
        {
            lock (Lock) { return _records.Values.ToList(); }
        }

        public List<ModuleRecord> InNameOrder()
        {
            lock (Lock) { return _records.Values.OrderBy(r => r.Name, StringComparer.Ordinal).ToList(); }
        }

        /// <summary>The state of every module core knows, by name.</summary>
        public IReadOnlyList<ModuleStatus> Statuses(DateTime now, TimeSpan crashLoopWindow)
        {
            lock (Lock)
            {
                return _records.Values.OrderBy(r => r.Name, StringComparer.Ordinal).Select(r => new ModuleStatus
                {
                    Name = r.Name,
                    State = r.State,
                    Problem = r.Problem,
                    Version = r.Description == null ? "" : r.Description.Version,
                    Required = r.Description != null && r.Description.Required,
                    ContractVersion = r.Description == null ? 0 : r.Description.ContractVersion,
                    ExecutablePath = r.ExecutablePath,
                    ProcessId = r.State == ModuleState.Stopped || r.State == ModuleState.Backoff || r.State == ModuleState.Failed ? 0 : r.ProcessId,
                    FolderMissing = r.FolderMissing,
                    CrashesInWindow = r.Crashes.CountWithin(now, crashLoopWindow),
                    NextStartUtc = r.State == ModuleState.Backoff ? r.NextStartUtc : null,
                    Detail = r.Detail,
                    EverStarted = r.StartedUtc != default(DateTime),
                    RefusalReason = r.RefusalReason,
                    BehaviorTypes = r.Description == null ? new string[0] : r.Description.BehaviorTypes,
                    Catalogue = (r.Description ?? r.LastGoodDescription)?.CatalogueEntries()
                }).ToList();
            }
        }
    }
}
