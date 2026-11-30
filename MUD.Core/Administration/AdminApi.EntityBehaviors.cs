using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Behaviors;
using BehaviorRef = MUD.Core.Behaviors.BehaviorRef;
using MUD.Core.ItemTemplates;
using MUD.Core.Modules;
using MUD.Core.Behaviors.Catalogue;

namespace MUD.Core.Administration
{
    // Editing the behavior list of a room or an item template from the website (specs/BEHAVIOR_CATALOGUE.md "The editor", specs/ADMIN_API.md).
    // The checks live in BehaviorValidator; this file only feeds it the catalogue, turns the sent entries into BehaviorRef and writes the audit rows.
    public sealed partial class AdminApi
    {
        /// <summary>The most behavior entries one room may carry through the website.</summary>
        public const int MaxRoomBehaviors = 64;

        private Func<string, string, BehaviorInfo> BehaviorLookup()
        {
            var map = new Dictionary<string, BehaviorInfo>(StringComparer.Ordinal);
            foreach (BehaviorInfo info in InProcessBehaviorRegistry.Shared.Catalogue()) { map[Pair(info.Module, info.Type)] = info; }
            IReadOnlyList<ModuleStatus> statuses = _modules == null ? null : _modules.GetStatuses();
            foreach (ModuleStatus status in statuses ?? new ModuleStatus[0])
            {
                foreach (BehaviorInfo info in status.Catalogue ?? new BehaviorInfo[0])
                {
                    // Core wins over a module that names the same pair, as in ListBehaviors.
                    string key = Pair(info.Module, info.Type);
                    if (!map.ContainsKey(key)) { map[key] = info; }
                }
            }
            return (module, type) => map.TryGetValue(Pair(module ?? string.Empty, type ?? string.Empty), out BehaviorInfo found) ? found : null;
        }

        // Parses the sent entries (structure: hook, names, JSON, size) and then checks them against the catalogue. Errors are added to the list
        // (field "Behaviors" for a parse problem as before, "Behaviors[i]..." for a catalogue problem); returns the parsed entries or null when any entry is bad.
        private List<BehaviorRef> CheckSentBehaviors(string kind, IList<RoomBehavior> sent, IReadOnlyList<BehaviorRef> stored, int max, List<FieldError> errors, List<string> warnings)
        {
            var parsed = new List<BehaviorRef>();
            if (sent.Count > max)
            {
                errors.Add(AdminPlayerValidator.Error("Behaviors", "At most " + max + " behaviors are allowed."));
                return null;
            }
            bool broken = false;
            int number = 0;
            foreach (RoomBehavior b in sent)
            {
                number++;
                string problem = ItemTemplateRules.ParseBehavior(b.Hook, b.Module, b.Type, b.Priority, b.ConfigJson, out BehaviorRef entry);
                if (problem != null) { errors.Add(AdminPlayerValidator.Error("Behaviors", "Behavior " + number + ": " + problem)); broken = true; }
                else { parsed.Add(entry); }
            }
            if (broken) { return null; }
            BehaviorCheck check = BehaviorValidator.Check(kind, stored, parsed, BehaviorLookup());
            foreach (BehaviorProblem p in check.Problems) { errors.Add(AdminPlayerValidator.Error(p.Field, p.Message)); }
            warnings.AddRange(check.Warnings);
            return check.Problems.Count > 0 ? null : parsed;
        }

        // One audit row per entry that was added, removed or changed (config or priority), matched by (hook, module, type). Old and new are the entry
        // as a small document with the config as JSON text. Rows follow the sent order, removals follow after.
        private static List<AuditChange> BehaviorAuditRows(IReadOnlyList<BehaviorRef> stored, IReadOnlyList<BehaviorRef> wanted)
        {
            var rows = new List<AuditChange>();
            var remaining = (stored ?? new List<BehaviorRef>()).Where(s => s != null).ToList();
            foreach (BehaviorRef entry in wanted)
            {
                BehaviorRef before = remaining.FirstOrDefault(s => s.HasSameBinding(entry.Hook, entry.Module, entry.Type));
                if (before == null) { rows.Add(new AuditChange("behaviors", BsonNull.Value, EntryDocument(entry))); continue; }
                remaining.Remove(before);
                if (!BehaviorValidator.SameEntry(before, entry)) { rows.Add(new AuditChange("behaviors", EntryDocument(before), EntryDocument(entry))); }
            }
            foreach (BehaviorRef gone in remaining) { rows.Add(new AuditChange("behaviors", EntryDocument(gone), BsonNull.Value)); }
            return rows;
        }

        private static BsonDocument EntryDocument(BehaviorRef entry)
        {
            return new BsonDocument
            {
                { "hook", entry.Hook }, { "module", entry.Module }, { "type", entry.Type }, { "priority", entry.Priority },
                { "config_json", CompactJson(entry.Config) },
            };
        }

        private static BsonArray EntryArray(IEnumerable<BehaviorRef> entries)
        {
            return new BsonArray(entries.Select(e => (BsonValue)e.ToBsonDocument()));
        }
    }
}
