using System;
using System.Collections.Generic;
using System.Text.Json;

namespace MUD.Core.Behaviors.Catalogue
{
    /// <summary>
    /// Reads the optional "behaviors" array of a module's --describe document into BehaviorInfo (specs/BEHAVIOR_CATALOGUE.md). Each entry is judged alone:
    /// an entry that is malformed, oversize or whose example does not pass its own schema is skipped and named in the warnings; the rest are kept.
    /// Never throws for bad input.
    ///
    ///   { "type": "DesertStormRoom", "title": "...", "summary": "...", "description": "...", "since": "1.0.0",
    ///     "source_file": "MUD.Modules.Desert/Behaviors/DesertStormRoomBehavior.cs",
    ///     "hooks": [ { "hook": "heartbeat", "required": true, "note": "..." } ],
    ///     "applies_to": [ "room" ],
    ///     "config": [ { "name": "step_s", "type": "integer", "required": false, "default": 10, "min": 1, "max": 600, "values": [], "description": "..." } ],
    ///     "example": { "step_s": 10 }, "notes": "..." }
    /// </summary>
    public static class BehaviorDescriptionParser
    {
        public static List<BehaviorInfo> Parse(string moduleName, JsonElement behaviors, List<string> warnings)
        {
            var result = new List<BehaviorInfo>();
            if (behaviors.ValueKind != JsonValueKind.Array)
            {
                warnings.Add("\"behaviors\" must be a list; the metadata is ignored.");
                return result;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int index = 0;
            foreach (JsonElement entry in behaviors.EnumerateArray())
            {
                index++;
                if (index > BehaviorLimits.MaxBehaviorsPerModule)
                {
                    warnings.Add("more than " + BehaviorLimits.MaxBehaviorsPerModule + " behavior metadata entries; the rest are ignored.");
                    break;
                }
                BehaviorInfo info = ParseOne(moduleName, entry, index, out string problem);
                if (info == null) { warnings.Add(problem); continue; }
                if (!seen.Add(info.Type)) { warnings.Add("behavior metadata for '" + info.Type + "' is listed twice; the second is ignored."); continue; }
                result.Add(info);
            }
            return result;
        }

        private static BehaviorInfo ParseOne(string moduleName, JsonElement entry, int index, out string problem)
        {
            problem = null;
            string label = "behavior metadata entry " + index;
            if (entry.ValueKind != JsonValueKind.Object) { problem = label + " is not an object; ignored."; return null; }
            try
            {
                var info = new BehaviorInfo { Module = moduleName };
                info.Type = Text(entry, "type") ?? string.Empty;
                if (info.Type.Length == 0) { problem = label + " has no type; ignored."; return null; }
                label = "behavior metadata for '" + Trim(info.Type) + "'";
                info.Title = Text(entry, "title") ?? info.Type;
                info.Summary = Text(entry, "summary") ?? string.Empty;
                info.Description = Text(entry, "description") ?? string.Empty;
                info.Notes = Text(entry, "notes") ?? string.Empty;
                info.Since = Text(entry, "since") ?? string.Empty;
                string sourceFile = Text(entry, "source_file");
                if (!string.IsNullOrEmpty(sourceFile) && MUD.Contracts.SourcePaths.IsSafeRelative(sourceFile)) { info.SourceFile = sourceFile; }   // optional and additive; a path that is not a plain relative one is dropped, the entry stays

                if (entry.TryGetProperty("hooks", out JsonElement hooks) && hooks.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement hook in hooks.EnumerateArray())
                    {
                        if (hook.ValueKind == JsonValueKind.String) { info.Hooks.Add(new BehaviorHookInfo { Hook = hook.GetString() }); }
                        else if (hook.ValueKind == JsonValueKind.Object)
                        {
                            info.Hooks.Add(new BehaviorHookInfo { Hook = Text(hook, "hook") ?? string.Empty, Required = Bool(hook, "required"), Note = Text(hook, "note") ?? string.Empty });
                        }
                        else { problem = label + " has a hook that is not an object; ignored."; return null; }
                    }
                }
                if (entry.TryGetProperty("applies_to", out JsonElement kinds) && kinds.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement kind in kinds.EnumerateArray())
                    {
                        if (kind.ValueKind != JsonValueKind.String) { problem = label + " has an applies_to entry that is not text; ignored."; return null; }
                        info.AppliesTo.Add(kind.GetString());
                    }
                }
                if (entry.TryGetProperty("config", out JsonElement config) && config.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement field in config.EnumerateArray())
                    {
                        if (field.ValueKind != JsonValueKind.Object) { problem = label + " has a config field that is not an object; ignored."; return null; }
                        var parsed = new BehaviorConfigField
                        {
                            Name = Text(field, "name") ?? string.Empty,
                            Type = Text(field, "type") ?? BehaviorFieldTypes.String,
                            Required = Bool(field, "required"),
                            Description = Text(field, "description") ?? string.Empty,
                        };
                        if (field.TryGetProperty("default", out JsonElement def) && def.ValueKind != JsonValueKind.Null) { parsed.Default = def.GetRawText(); }
                        if (field.TryGetProperty("min", out JsonElement min) && min.ValueKind == JsonValueKind.Number && min.TryGetInt64(out long minValue)) { parsed.Min = minValue; }
                        if (field.TryGetProperty("max", out JsonElement max) && max.ValueKind == JsonValueKind.Number && max.TryGetInt64(out long maxValue)) { parsed.Max = maxValue; }
                        if (field.TryGetProperty("values", out JsonElement values) && values.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement value in values.EnumerateArray())
                            {
                                if (value.ValueKind == JsonValueKind.String) { parsed.Values.Add(value.GetString()); }
                            }
                        }
                        info.Config.Add(parsed);
                    }
                }
                if (entry.TryGetProperty("example", out JsonElement example) && example.ValueKind != JsonValueKind.Null)
                {
                    if (example.ValueKind != JsonValueKind.Object) { problem = label + " has an example that is not a JSON object; ignored."; return null; }
                    info.ExampleJson = example.GetRawText();
                }

                Cleaned(info);   // markup is neutralised first, so it is never a reason to drop the entry
                List<string> problems = BehaviorSchema.StructureProblems(info);
                if (problems.Count > 0)
                {
                    problem = label + " ignored: " + Trim(string.Join("; ", problems));
                    return null;
                }
                return info;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is FormatException)
            {
                problem = label + " ignored: it could not be read.";
                return null;
            }
        }

        // Text shown on the website carries no markup (specs/ADMIN_API.md): cleaned once, here, for every module source.
        private static BehaviorInfo Cleaned(BehaviorInfo info)
        {
            info.Title = BehaviorSchema.Clean(info.Title);
            info.Summary = BehaviorSchema.Clean(info.Summary);
            info.Description = BehaviorSchema.Clean(info.Description, allowNewlines: true);
            info.Notes = BehaviorSchema.Clean(info.Notes, allowNewlines: true);
            info.Since = BehaviorSchema.Clean(info.Since);
            foreach (BehaviorHookInfo hook in info.Hooks) { hook.Note = BehaviorSchema.Clean(hook.Note); }
            foreach (BehaviorConfigField field in info.Config)
            {
                field.Description = BehaviorSchema.Clean(field.Description);
                field.Default = BehaviorSchema.Clean(field.Default);
                for (int i = 0; i < field.Values.Count; i++) { field.Values[i] = BehaviorSchema.Clean(field.Values[i]); }
            }
            return info;
        }

        private static string Text(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        private static bool Bool(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
        }

        private static string Trim(string text)
        {
            if (text == null) { return string.Empty; }
            string clean = BehaviorSchema.Clean(text);
            return clean.Length > 120 ? clean.Substring(0, 120) + "..." : clean;
        }
    }
}
