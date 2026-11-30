using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using MUD.Core.Behaviors;

namespace MUD.Core.Behaviors.Catalogue
{
    /// <summary>The size limits of behavior metadata (specs/BEHAVIOR_CATALOGUE.md). Metadata from a module that exceeds one is ignored whole.</summary>
    public static class BehaviorLimits
    {
        public const int NameMax = 64;
        public const int TitleMax = 80;
        public const int SummaryMax = 200;
        public const int DescriptionMax = 4000;
        public const int NoteMax = 300;
        public const int NotesMax = 1000;
        public const int SinceMax = 40;
        public const int FieldDescriptionMax = 200;
        public const int DefaultMax = 200;
        public const int ExampleMax = BehaviorRef.MaxConfigBytes;
        public const int MaxHooks = 6;
        public const int MaxAppliesTo = 4;
        public const int MaxConfigFields = 40;
        public const int MaxEnumValues = 50;
        public const int MaxBehaviorsPerModule = 50;
    }

    /// <summary>The entity kinds a behavior can be attached to.</summary>
    public static class BehaviorKinds
    {
        public const string Room = "room";
        public const string Item = "item";
        public const string Feature = "feature";
        public const string Living = "living";

        public static readonly IReadOnlyList<string> All = new[] { Room, Item, Feature, Living };
    }

    /// <summary>The config field types of a behavior schema.</summary>
    public static class BehaviorFieldTypes
    {
        public const string String = "string";
        public const string Integer = "integer";
        public const string Boolean = "boolean";
        public const string StringList = "stringlist";
        public const string Json = "json";

        public static readonly IReadOnlyList<string> All = new[] { String, Integer, Boolean, StringList, Json };
    }

    /// <summary>One hook a behavior responds to. Required: the behavior only works when it is attached under this hook too.</summary>
    public sealed class BehaviorHookInfo
    {
        public string Hook { get; set; } = string.Empty;
        public bool Required { get; set; }
        public string Note { get; set; } = string.Empty;
    }

    /// <summary>One config key of a behavior. Default is JSON text (for example 60, "press" or []), empty when there is none.</summary>
    public sealed class BehaviorConfigField
    {
        public string Name { get; set; } = string.Empty;
        public string Type { get; set; } = BehaviorFieldTypes.String;
        public bool Required { get; set; }
        public string Default { get; set; } = string.Empty;
        public long? Min { get; set; }
        public long? Max { get; set; }
        /// <summary>Allowed values of a string field (an enum); empty means any text.</summary>
        public List<string> Values { get; set; } = new List<string>();
        public string Description { get; set; } = string.Empty;
    }

    /// <summary>
    /// What one behavior is, in one definition for every source (core, modules). Authored by whoever provides the behavior; source, state and
    /// usage are derived by core and are not part of this class. A behavior from a module that sent no metadata has only Module and Type.
    /// </summary>
    public sealed class BehaviorInfo
    {
        public string Module { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        /// <summary>Plain paragraphs separated by newlines.</summary>
        public string Description { get; set; } = string.Empty;
        public List<BehaviorHookInfo> Hooks { get; set; } = new List<BehaviorHookInfo>();
        public List<string> AppliesTo { get; set; } = new List<string>();
        public List<BehaviorConfigField> Config { get; set; } = new List<BehaviorConfigField>();
        /// <summary>A valid config as JSON text; it passes the schema above.</summary>
        public string ExampleJson { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
        /// <summary>Optional: the version the behavior appeared in.</summary>
        public string Since { get; set; } = string.Empty;
        /// <summary>Optional: the file that declares the behavior, relative to the repository root with "/" separators (captured at build time, see MUD.Contracts.SourcePaths). Empty when the provider did not say.</summary>
        public string SourceFile { get; set; } = string.Empty;

        /// <summary>False for a behavior whose provider sent no metadata (a module that only lists type names).</summary>
        public bool HasMetadata { get { return !string.IsNullOrEmpty(Summary) || !string.IsNullOrEmpty(Description) || Hooks.Count > 0 || Config.Count > 0; } }

        public static BehaviorInfo Bare(string module, string type)
        {
            return new BehaviorInfo { Module = module ?? string.Empty, Type = type ?? string.Empty, Title = type ?? string.Empty };
        }
    }

    /// <summary>Checks of behavior metadata and of a config against its schema. No state; safe from any thread.</summary>
    public static class BehaviorSchema
    {
        /// <summary>Strings shown on the website carry no markup: control characters are dropped (a newline is kept when allowed) and angle brackets become typographic ones.</summary>
        public static string Clean(string text, bool allowNewlines = false)
        {
            if (string.IsNullOrEmpty(text)) { return string.Empty; }
            var builder = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == '\n' && allowNewlines) { builder.Append(c); }
                else if (c == '\r' || c == '\t') { builder.Append(c == '\t' ? ' ' : '\0'); }
                else if (char.IsControl(c)) { continue; }
                else if (c == '<') { builder.Append('\u2039'); }
                else if (c == '>') { builder.Append('\u203A'); }
                else { builder.Append(c); }
            }
            return builder.ToString().Replace("\0", string.Empty);
        }

        /// <summary>Structure problems that make metadata unusable: unknown hooks, kinds or field types, bad names, an example that is not valid for the schema, over-long text. Empty when sound. A missing title or summary is NOT a structure problem (see CompletenessProblems).</summary>
        public static List<string> StructureProblems(BehaviorInfo info)
        {
            var problems = new List<string>();
            if (info == null) { problems.Add("no metadata"); return problems; }
            CheckName("module", info.Module, problems);
            CheckName("type", info.Type, problems);
            foreach (string text in new[] { info.Title, info.Summary, info.Description, info.Notes, info.Since }.Concat(info.Hooks.Select(h => h.Note)).Concat(info.Config.Select(f => f.Description)).Concat(info.Config.Select(f => f.Default)))
            {
                if (text != null && (text.Contains('<') || text.Contains('>'))) { problems.Add("text must not contain < or >"); break; }
            }
            CheckLength("title", info.Title, BehaviorLimits.TitleMax, problems);
            CheckLength("summary", info.Summary, BehaviorLimits.SummaryMax, problems);
            if ((info.Summary ?? string.Empty).Contains('\n')) { problems.Add("summary must be one line"); }
            CheckLength("description", info.Description, BehaviorLimits.DescriptionMax, problems);
            CheckLength("notes", info.Notes, BehaviorLimits.NotesMax, problems);
            CheckLength("since", info.Since, BehaviorLimits.SinceMax, problems);

            if (info.Hooks.Count > BehaviorLimits.MaxHooks) { problems.Add("too many hooks"); }
            var seenHooks = new HashSet<string>(StringComparer.Ordinal);
            foreach (BehaviorHookInfo hook in info.Hooks)
            {
                if (!BehaviorHooks.IsKnown(hook.Hook)) { problems.Add("unknown hook"); continue; }
                if (!seenHooks.Add(hook.Hook)) { problems.Add("hook listed twice: " + hook.Hook); }
                CheckLength("hook note", hook.Note, BehaviorLimits.NoteMax, problems);
            }

            if (info.AppliesTo.Count > BehaviorLimits.MaxAppliesTo) { problems.Add("too many applies_to entries"); }
            foreach (string kind in info.AppliesTo)
            {
                if (!BehaviorKinds.All.Contains(kind, StringComparer.Ordinal)) { problems.Add("unknown applies_to kind"); }
            }

            if (info.Config.Count > BehaviorLimits.MaxConfigFields) { problems.Add("too many config fields"); }
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (BehaviorConfigField field in info.Config)
            {
                CheckName("config field name", field.Name, problems);
                if (!seenFields.Add(field.Name ?? string.Empty)) { problems.Add("config field listed twice: " + field.Name); }
                if (!BehaviorFieldTypes.All.Contains(field.Type, StringComparer.Ordinal)) { problems.Add("unknown config field type for " + field.Name); continue; }
                CheckLength("config field description", field.Description, BehaviorLimits.FieldDescriptionMax, problems);
                CheckLength("config field default", field.Default, BehaviorLimits.DefaultMax, problems);
                if ((field.Min != null || field.Max != null) && field.Type != BehaviorFieldTypes.Integer) { problems.Add("min and max are only for integer fields (" + field.Name + ")"); }
                if (field.Min != null && field.Max != null && field.Min > field.Max) { problems.Add("min is above max for " + field.Name); }
                if (field.Values.Count > 0 && field.Type != BehaviorFieldTypes.String) { problems.Add("values are only for string fields (" + field.Name + ")"); }
                if (field.Values.Count > BehaviorLimits.MaxEnumValues) { problems.Add("too many values for " + field.Name); }
                if (field.Default.Length > 0)
                {
                    List<string> defaultProblems = ValueProblems(field, field.Default);
                    foreach (string p in defaultProblems) { problems.Add("default of " + field.Name + ": " + p); }
                }
            }

            if (problems.Count == 0 && !string.IsNullOrEmpty(info.ExampleJson))
            {
                if (info.ExampleJson.Length > BehaviorLimits.ExampleMax) { problems.Add("example is too long"); }
                else
                {
                    foreach (string p in ConfigProblems(info, info.ExampleJson, allowExtraKeys: false)) { problems.Add("example: " + p); }
                }
            }
            return problems;
        }

        /// <summary>What a behavior defined in core must also have: title, summary, description, at least one hook and one entity kind, an example. Empty when complete.</summary>
        public static List<string> CompletenessProblems(BehaviorInfo info)
        {
            List<string> problems = StructureProblems(info);
            if (info == null) { return problems; }
            if (string.IsNullOrWhiteSpace(info.Title)) { problems.Add("title is missing"); }
            if (string.IsNullOrWhiteSpace(info.Summary)) { problems.Add("summary is missing"); }
            if (string.IsNullOrWhiteSpace(info.Description)) { problems.Add("description is missing"); }
            if (info.Hooks.Count == 0) { problems.Add("hooks are missing"); }
            if (info.AppliesTo.Count == 0) { problems.Add("applies_to is missing"); }
            if (string.IsNullOrWhiteSpace(info.ExampleJson)) { problems.Add("example is missing"); }
            foreach (BehaviorConfigField field in info.Config)
            {
                if (string.IsNullOrWhiteSpace(field.Description)) { problems.Add("config field " + field.Name + " has no description"); }
            }
            return problems;
        }

        /// <summary>
        /// Checks a config (JSON text) against the schema: it must be an object, every required field present, each value of its type and within min, max or the allowed values.
        /// Keys the schema does not name are problems unless allowExtraKeys. Empty when valid. The website editor decides the strictness (an open question of the card).
        /// </summary>
        public static List<string> ConfigProblems(BehaviorInfo info, string configJson, bool allowExtraKeys)
        {
            var problems = new List<string>();
            JsonDocument document;
            try { document = JsonDocument.Parse(string.IsNullOrWhiteSpace(configJson) ? "{}" : configJson); }
            catch (JsonException) { problems.Add("not valid JSON"); return problems; }
            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) { problems.Add("must be a JSON object"); return problems; }
                var present = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in root.EnumerateObject())
                {
                    present.Add(property.Name);
                    BehaviorConfigField field = info.Config.FirstOrDefault(f => string.Equals(f.Name, property.Name, StringComparison.Ordinal));
                    if (field == null)
                    {
                        if (!allowExtraKeys) { problems.Add("unknown key " + property.Name); }
                        continue;
                    }
                    foreach (string p in ValueProblems(field, property.Value)) { problems.Add(field.Name + ": " + p); }
                }
                foreach (BehaviorConfigField field in info.Config)
                {
                    if (field.Required && !present.Contains(field.Name)) { problems.Add("missing required key " + field.Name); }
                }
            }
            return problems;
        }

        private static List<string> ValueProblems(BehaviorConfigField field, string valueJson)
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(valueJson)) { return ValueProblems(field, document.RootElement); }
            }
            catch (JsonException) { return new List<string> { "not valid JSON" }; }
        }

        private static List<string> ValueProblems(BehaviorConfigField field, JsonElement value)
        {
            var problems = new List<string>();
            switch (field.Type)
            {
                case BehaviorFieldTypes.String:
                    if (value.ValueKind != JsonValueKind.String) { problems.Add("must be text"); }
                    else if (field.Values.Count > 0 && !field.Values.Contains(value.GetString(), StringComparer.Ordinal)) { problems.Add("must be one of " + string.Join(", ", field.Values)); }
                    break;
                case BehaviorFieldTypes.Integer:
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long number)) { problems.Add("must be a whole number"); }
                    else
                    {
                        if (field.Min != null && number < field.Min) { problems.Add("must be at least " + field.Min); }
                        if (field.Max != null && number > field.Max) { problems.Add("must be at most " + field.Max); }
                    }
                    break;
                case BehaviorFieldTypes.Boolean:
                    if (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False) { problems.Add("must be true or false"); }
                    break;
                case BehaviorFieldTypes.StringList:
                    if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String)) { problems.Add("must be a list of text"); }
                    break;
                case BehaviorFieldTypes.Json:
                    break;
            }
            return problems;
        }

        private static void CheckName(string what, string value, List<string> problems)
        {
            if (string.IsNullOrEmpty(value)) { problems.Add(what + " is missing"); return; }
            if (value.Length > BehaviorLimits.NameMax) { problems.Add(what + " is too long"); }
            foreach (char c in value)
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '<' || c == '>') { problems.Add(what + " has a character that is not allowed"); return; }
            }
        }

        private static void CheckLength(string what, string value, int max, List<string> problems)
        {
            if (value != null && value.Length > max) { problems.Add(what + " is longer than " + max + " characters"); }
        }
    }
}
