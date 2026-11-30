using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Behaviors;
using MUD.Core.Modules;
using MUD.Core.Behaviors.Catalogue;

namespace MUD.Core.Administration
{
    // The behavior catalogue (specs/BEHAVIOR_CATALOGUE.md). Read-only, creator or admin, no audit. Core's own behaviors come from the in-process
    // registry, module behaviors from the supervisor's last successful --describe per module, and every stored (module, type) that neither
    // provides is listed as dormant. Usage is a scan of the stored rooms and item templates through the existing seams (never live objects).
    public sealed partial class AdminApi
    {
        /// <summary>At most this many room keys and item template ids are returned per behavior; the totals are exact.</summary>
        public const int MaxBehaviorUsageKeys = 50;

        public ListBehaviorsReply ListBehaviors(TokenRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            var reply = new ListBehaviorsReply();

            // ---- usage: (module, type) -> rooms and item templates that carry it ----
            var rooms = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            var templates = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            var names = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.Ordinal);
            try
            {
                foreach (BsonDocument room in _rooms.ListBehaviors())
                {
                    string key = room.TryGetValue("_id", out BsonValue id) && id.IsString ? id.AsString : null;
                    if (key == null || !room.TryGetValue("behaviors", out BsonValue list) || !list.IsBsonArray) { continue; }
                    foreach (BsonValue element in list.AsBsonArray)
                    {
                        if (!element.IsBsonDocument) { continue; }
                        Note(rooms, names, element.AsBsonDocument, key);
                    }
                }
                if (_itemTemplates != null)
                {
                    foreach (MUD.Core.ItemTemplates.ItemTemplate template in _itemTemplates.List(null))
                    {
                        foreach (MUD.Core.Behaviors.BehaviorRef entry in template.Behaviors ?? new List<MUD.Core.Behaviors.BehaviorRef>())
                        {
                            if (entry == null || string.IsNullOrEmpty(entry.Module) || string.IsNullOrEmpty(entry.Type)) { continue; }
                            string composite = Pair(entry.Module, entry.Type);
                            names[composite] = new KeyValuePair<string, string>(entry.Module, entry.Type);
                            if (!templates.TryGetValue(composite, out SortedSet<string> set)) { templates[composite] = set = new SortedSet<string>(StringComparer.Ordinal); }
                            set.Add(template.Id ?? string.Empty);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Behavior usage scan failed (" + ex.GetType().Name + ").");
                rooms.Clear();
                templates.Clear();
                names.Clear();
                reply.UsageUnavailable = true;
            }

            var provided = new HashSet<string>(StringComparer.Ordinal);

            // ---- core ----
            reply.Sources.Add(new BehaviorSourceInfo { Source = "core", Label = "Built into the game", State = BehaviorSourceState.Available, Described = true });
            foreach (BehaviorInfo info in InProcessBehaviorRegistry.Shared.Catalogue())
            {
                provided.Add(Pair(info.Module, info.Type));
                reply.Behaviors.Add(ToEntry(info, "core", BehaviorSourceState.Available, UsageOf(info.Module, info.Type, rooms, templates)));
            }

            // ---- modules ----
            IReadOnlyList<ModuleStatus> statuses = _modules == null ? null : _modules.GetStatuses();
            foreach (ModuleStatus status in statuses ?? new ModuleStatus[0])
            {
                BehaviorSourceState state = ModuleSourceState(status);
                string source = "module:" + status.Name;
                reply.Sources.Add(new BehaviorSourceInfo
                {
                    Source = Cap(source, BehaviorLimits.NameMax + 7),
                    Label = Cap(status.Name, BehaviorLimits.NameMax),
                    State = state,
                    Version = Cap(status.Version, BehaviorLimits.SinceMax),
                    Described = status.Catalogue != null
                });
                foreach (BehaviorInfo info in status.Catalogue ?? new BehaviorInfo[0])
                {
                    // A (module, type) core ships wins: the module cannot shadow it (the registry resolves core first).
                    if (!provided.Add(Pair(info.Module, info.Type))) { continue; }
                    reply.Behaviors.Add(ToEntry(info, source, state, UsageOf(info.Module, info.Type, rooms, templates)));
                }
            }

            // ---- dormant: stored, and nothing provides it ----
            foreach (KeyValuePair<string, KeyValuePair<string, string>> stored in names.OrderBy(n => n.Value.Key, StringComparer.Ordinal).ThenBy(n => n.Value.Value, StringComparer.Ordinal))
            {
                if (provided.Contains(stored.Key)) { continue; }
                string module = BehaviorSchema.Clean(Cap(stored.Value.Key, BehaviorLimits.NameMax));
                string type = BehaviorSchema.Clean(Cap(stored.Value.Value, BehaviorLimits.NameMax));
                BehaviorInfo bare = BehaviorInfo.Bare(module, type);
                reply.Behaviors.Add(ToEntry(bare, "dormant", BehaviorSourceState.Dormant, UsageOf(stored.Value.Key, stored.Value.Value, rooms, templates)));
            }
            return reply;
        }

        private static void Note(Dictionary<string, SortedSet<string>> rooms, Dictionary<string, KeyValuePair<string, string>> names, BsonDocument entry, string roomKey)
        {
            string module = entry.TryGetValue("module", out BsonValue m) && m.IsString ? m.AsString : null;
            string type = entry.TryGetValue("type", out BsonValue t) && t.IsString ? t.AsString : null;
            if (string.IsNullOrEmpty(module) || string.IsNullOrEmpty(type)) { return; }
            string composite = Pair(module, type);
            names[composite] = new KeyValuePair<string, string>(module, type);
            if (!rooms.TryGetValue(composite, out SortedSet<string> set)) { rooms[composite] = set = new SortedSet<string>(StringComparer.Ordinal); }
            set.Add(roomKey);
        }

        private static string Pair(string module, string type) { return module + "\n" + type; }

        private static string Cap(string text, int max)
        {
            if (text == null) { return string.Empty; }
            return text.Length > max ? text.Substring(0, max) : text;
        }

        private static BehaviorUsage UsageOf(string module, string type, Dictionary<string, SortedSet<string>> rooms, Dictionary<string, SortedSet<string>> templates)
        {
            var usage = new BehaviorUsage();
            string composite = Pair(module, type);
            if (rooms.TryGetValue(composite, out SortedSet<string> r))
            {
                usage.RoomCount = r.Count;
                usage.RoomKeys.AddRange(r.Take(MaxBehaviorUsageKeys).Select(k => Cap(k, 200)));
            }
            if (templates.TryGetValue(composite, out SortedSet<string> t))
            {
                usage.ItemTemplateCount = t.Count;
                usage.ItemTemplateIds.AddRange(t.Take(MaxBehaviorUsageKeys).Select(k => Cap(k, 200)));
            }
            return usage;
        }

        public static BehaviorSourceState ModuleSourceState(ModuleStatus status)
        {
            if (status.FolderMissing) { return BehaviorSourceState.FolderMissing; }
            switch (status.State)
            {
                case ModuleState.Ready:
                case ModuleState.Connected:
                    return BehaviorSourceState.Running;
                case ModuleState.Stopped:
                    return status.EverStarted ? BehaviorSourceState.Stopped : BehaviorSourceState.NotStarted;
                default:
                    return BehaviorSourceState.Unavailable;
            }
        }

        private static BehaviorEntry ToEntry(BehaviorInfo info, string source, BehaviorSourceState state, BehaviorUsage usage)
        {
            var entry = new BehaviorEntry
            {
                Module = info.Module ?? string.Empty,
                Type = info.Type ?? string.Empty,
                Title = Cap(string.IsNullOrEmpty(info.Title) ? info.Type : info.Title, BehaviorLimits.TitleMax),
                Summary = Cap(info.Summary, BehaviorLimits.SummaryMax),
                Description = Cap(info.Description, BehaviorLimits.DescriptionMax),
                ExampleJson = Cap(info.ExampleJson, BehaviorLimits.ExampleMax),
                Notes = Cap(info.Notes, BehaviorLimits.NotesMax),
                Since = Cap(info.Since, BehaviorLimits.SinceMax),
                SourceFile = Cap(info.SourceFile, SourcePaths.MaxLength),
                HasMetadata = info.HasMetadata,
                Source = source,
                State = state,
                Usage = usage
            };
            foreach (MUD.Core.Behaviors.Catalogue.BehaviorHookInfo hook in info.Hooks)
            {
                entry.Hooks.Add(new MUD.Contracts.BehaviorHookInfo { Hook = hook.Hook ?? string.Empty, Required = hook.Required, Note = Cap(hook.Note, BehaviorLimits.NoteMax) });
            }
            entry.AppliesTo.AddRange(info.AppliesTo);
            foreach (MUD.Core.Behaviors.Catalogue.BehaviorConfigField field in info.Config)
            {
                var wire = new MUD.Contracts.BehaviorConfigField
                {
                    Name = field.Name ?? string.Empty,
                    Type = field.Type ?? string.Empty,
                    Required = field.Required,
                    DefaultJson = Cap(field.Default, BehaviorLimits.DefaultMax),
                    Description = Cap(field.Description, BehaviorLimits.FieldDescriptionMax)
                };
                if (field.Min != null) { wire.HasMin = true; wire.Min = field.Min.Value; }
                if (field.Max != null) { wire.HasMax = true; wire.Max = field.Max.Value; }
                wire.Values.AddRange(field.Values.Select(v => Cap(v, BehaviorLimits.NameMax)));
                entry.Config.Add(wire);
            }
            return entry;
        }
    }
}
