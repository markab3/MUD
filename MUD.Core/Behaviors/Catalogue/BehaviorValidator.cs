using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MUD.Core.Behaviors;

namespace MUD.Core.Behaviors.Catalogue
{
    /// <summary>One refused behavior entry: its position in the sent list (0-based), the field the website marks, and a fixed sentence.</summary>
    public sealed class BehaviorProblem
    {
        public int Index { get; set; }
        /// <summary>"Behaviors[i]", "Behaviors[i].Hook", "Behaviors[i].Type" or "Behaviors[i].Config".</summary>
        public string Field { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }

    /// <summary>The outcome of checking a behavior list: problems refuse the whole save, warnings are only told to the caller.</summary>
    public sealed class BehaviorCheck
    {
        public List<BehaviorProblem> Problems { get; } = new List<BehaviorProblem>();
        public List<string> Warnings { get; } = new List<string>();
    }

    /// <summary>
    /// Checks the behavior entries the website sends for a room or an item template against the catalogue (specs/BEHAVIOR_CATALOGUE.md,
    /// "The editor"). One place for both entity kinds. An entry that is sent back exactly as stored is KEPT without any check (so a dormant entry,
    /// or one stored before the catalogue existed, never blocks a save). A new or changed entry must be in the catalogue, be allowed on the
    /// entity kind, use one of the hooks the behavior declares, and have a config that passes the schema with no unknown keys. Messages are fixed
    /// sentences; the only text taken from the input is a config key name (capped), which BehaviorSchema reports.
    /// </summary>
    public static class BehaviorValidator
    {
        /// <param name="kind">BehaviorKinds.Room or BehaviorKinds.Item.</param>
        /// <param name="stored">The entity's entries as stored (null: none).</param>
        /// <param name="sent">The entries the caller wants, in order. Each is already a parsed, structurally valid BehaviorRef.</param>
        /// <param name="lookup">(module, type) to the catalogue entry, or null when nothing provides it.</param>
        public static BehaviorCheck Check(string kind, IReadOnlyList<BehaviorRef> stored, IReadOnlyList<BehaviorRef> sent, Func<string, string, BehaviorInfo> lookup)
        {
            var result = new BehaviorCheck();
            stored = stored ?? new List<BehaviorRef>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var keptAsStored = new bool[sent.Count];
            string what = kind == BehaviorKinds.Room ? "a room" : "an item template";

            for (int i = 0; i < sent.Count; i++)
            {
                BehaviorRef entry = sent[i];
                string binding = entry.Hook + "\n" + entry.Module + "\n" + entry.Type;
                if (!seen.Add(binding))
                {
                    Problem(result, i, "Behaviors[" + i + "]", "the same hook, module and type appears twice (remove one).");
                    continue;
                }
                if (stored.Any(s => s != null && SameEntry(s, entry))) { keptAsStored[i] = true; continue; }

                BehaviorInfo info = lookup(entry.Module, entry.Type);
                if (info == null || !info.HasMetadata)
                {
                    Problem(result, i, "Behaviors[" + i + "]", "this behavior is not in the catalogue, so it can only be kept or removed, not added or changed.");
                    continue;
                }
                if (!info.AppliesTo.Contains(kind, StringComparer.Ordinal))
                {
                    Problem(result, i, "Behaviors[" + i + "].Type", "this behavior cannot be attached to " + what + ".");
                    continue;
                }
                if (!info.Hooks.Any(h => string.Equals(h.Hook, entry.Hook, StringComparison.Ordinal)))
                {
                    Problem(result, i, "Behaviors[" + i + "].Hook", "the hook is not one this behavior responds to (it responds to: " + string.Join(", ", info.Hooks.Select(h => h.Hook)) + ").");
                    continue;
                }
                foreach (string problem in BehaviorSchema.ConfigProblems(info, MongoDB.Bson.BsonExtensionMethods.ToJson(entry.Config, new JsonWriterSettings { OutputMode = JsonOutputMode.RelaxedExtendedJson }), allowExtraKeys: false))
                {
                    Problem(result, i, "Behaviors[" + i + "].Config", "config " + Cap(problem) + ".");
                }
            }

            // A behavior whose required hooks are not all attached: a warning, not a refusal (the second entry may be added next).
            var reported = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < sent.Count; i++)
            {
                BehaviorInfo info = lookup(sent[i].Module, sent[i].Type);
                if (info == null || !info.HasMetadata) { continue; }
                foreach (BehaviorHookInfo hook in info.Hooks.Where(h => h.Required))
                {
                    bool present = sent.Any(s => s.Module == sent[i].Module && s.Type == sent[i].Type && s.Hook == hook.Hook);
                    if (!present && reported.Add(sent[i].Module + "\n" + sent[i].Type + "\n" + hook.Hook))
                    {
                        result.Warnings.Add("Behavior " + (i + 1) + " (" + Cap(string.IsNullOrEmpty(info.Title) ? info.Type : info.Title) + ") also needs a " + hook.Hook + " entry; without it the behavior does not work fully.");
                    }
                }
            }
            return result;
        }

        /// <summary>Same binding, priority and config: the entry was sent back as stored.</summary>
        public static bool SameEntry(BehaviorRef a, BehaviorRef b)
        {
            return a.HasSameBinding(b.Hook, b.Module, b.Type) && a.Priority == b.Priority && SameValue(a.Config, b.Config);
        }

        // Equal by content; numbers are equal when their values are (a config that went through JSON text comes back as Int32 or Int64 where it may have been stored as another number type).
        private static bool SameValue(BsonValue a, BsonValue b)
        {
            if (a.IsBsonDocument && b.IsBsonDocument)
            {
                BsonDocument x = a.AsBsonDocument, y = b.AsBsonDocument;
                if (x.ElementCount != y.ElementCount) { return false; }
                foreach (BsonElement element in x)
                {
                    if (!y.TryGetValue(element.Name, out BsonValue other) || !SameValue(element.Value, other)) { return false; }
                }
                return true;
            }
            if (a.IsBsonArray && b.IsBsonArray)
            {
                BsonArray x = a.AsBsonArray, y = b.AsBsonArray;
                if (x.Count != y.Count) { return false; }
                for (int i = 0; i < x.Count; i++) { if (!SameValue(x[i], y[i])) { return false; } }
                return true;
            }
            if (a.IsNumeric && b.IsNumeric) { return a.ToDouble() == b.ToDouble(); }
            return a.Equals(b);
        }

        private static void Problem(BehaviorCheck result, int index, string field, string text)
        {
            result.Problems.Add(new BehaviorProblem { Index = index, Field = field, Message = "Behavior " + (index + 1) + ": " + text });
        }

        private static string Cap(string text)
        {
            return text != null && text.Length > 120 ? text.Substring(0, 120) : text;
        }
    }
}
