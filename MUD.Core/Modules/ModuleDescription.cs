using System;
using System.Collections.Generic;
using System.Text.Json;

namespace MUD.Core.Modules
{
    /// <summary>
    /// What a module executable prints for `--describe` (owner decision D67): one JSON document with the module name, module
    /// version, contract version, the executable's own arguments, the behavior types it provides and whether it is required.
    /// The property names below were chosen by card P4-3 and are flagged in its pull request; the C# module library (P4-5) must print them.
    ///
    ///   { "name": "desert", "version": "1.0.0", "contract_version": 1, "arguments": ["--quiet"],
    ///     "behavior_types": ["DesertStorm"], "required": false }
    ///
    /// `arguments` and `behavior_types` may be left out. `required` defaults to false (D67 working default 1). The description grants
    /// nothing (D67); capabilities are requested in the manifest at connect time and decided by the grants file.
    /// </summary>
    public sealed class ModuleDescription
    {
        public string Name { get; private set; }
        public string Version { get; private set; }
        public uint ContractVersion { get; private set; }
        public IReadOnlyList<string> Arguments { get; private set; }
        public IReadOnlyList<string> BehaviorTypes { get; private set; }
        public bool Required { get; private set; }

        /// <summary>The optional "build" entry (branch and full commit stamped in by deploy.sh); Unstamped when absent or not understood.</summary>
        public MUD.Contracts.BuildStamp Build { get; private set; } = MUD.Contracts.BuildStamp.Unstamped;

        /// <summary>
        /// The optional "behaviors" array: one BehaviorInfo per behavior type that sent metadata (specs/BEHAVIOR_CATALOGUE.md). It adds to BehaviorTypes and
        /// never replaces it: the list of names stays the list of behavior_types. Empty when the module sent none. Never null.
        /// </summary>
        public IReadOnlyList<MUD.Core.Behaviors.Catalogue.BehaviorInfo> Behaviors { get; private set; } = new MUD.Core.Behaviors.Catalogue.BehaviorInfo[0];

        /// <summary>Why parts of the optional metadata were ignored (one line each); empty when nothing was. Metadata problems never make the description unusable.</summary>
        public IReadOnlyList<string> MetadataWarnings { get; private set; } = new string[0];

        /// <summary>
        /// The metadata of every behavior type this module names: the entry the module sent, or a bare entry (type name only) when it sent none.
        /// Metadata for a type the module does not list in behavior_types is dropped (the list of names wins).
        /// </summary>
        public IReadOnlyList<MUD.Core.Behaviors.Catalogue.BehaviorInfo> CatalogueEntries()
        {
            var list = new List<MUD.Core.Behaviors.Catalogue.BehaviorInfo>();
            foreach (string type in BehaviorTypes)
            {
                MUD.Core.Behaviors.Catalogue.BehaviorInfo found = null;
                foreach (MUD.Core.Behaviors.Catalogue.BehaviorInfo info in Behaviors)
                {
                    if (string.Equals(info.Type, type, StringComparison.Ordinal)) { found = info; break; }
                }
                list.Add(found ?? MUD.Core.Behaviors.Catalogue.BehaviorInfo.Bare(Name, type));
            }
            return list;
        }

        /// <summary>Parses the output of `--describe`. Returns null and says why when the document is not usable.</summary>
        public static ModuleDescription Parse(string json, out string problem)
        {
            problem = null;
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json ?? string.Empty);
            }
            catch (JsonException ex)
            {
                problem = "the --describe output is not valid JSON: " + ex.Message;
                return null;
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    problem = "the --describe output must be one JSON object.";
                    return null;
                }

                var description = new ModuleDescription();
                JsonElement value;

                if (!root.TryGetProperty("name", out value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
                {
                    problem = "the --describe output has no \"name\" text.";
                    return null;
                }
                description.Name = value.GetString();

                description.Version = root.TryGetProperty("version", out value) && value.ValueKind == JsonValueKind.String ? value.GetString() : "";

                if (!root.TryGetProperty("contract_version", out value) || value.ValueKind != JsonValueKind.Number || !value.TryGetUInt32(out uint contractVersion))
                {
                    problem = "the --describe output has no \"contract_version\" whole number.";
                    return null;
                }
                description.ContractVersion = contractVersion;

                if (!ReadTextList(root, "arguments", out IReadOnlyList<string> arguments, out problem)) { return null; }
                description.Arguments = arguments;
                if (!ReadTextList(root, "behavior_types", out IReadOnlyList<string> behaviorTypes, out problem)) { return null; }
                description.BehaviorTypes = behaviorTypes;

                if (root.TryGetProperty("required", out value))
                {
                    if (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False)
                    {
                        problem = "\"required\" in the --describe output must be true or false.";
                        return null;
                    }
                    description.Required = value.GetBoolean();
                }

                if (root.TryGetProperty("build", out value) && value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("branch", out JsonElement buildBranch) && buildBranch.ValueKind == JsonValueKind.String
                    && value.TryGetProperty("commit", out JsonElement buildCommit) && buildCommit.ValueKind == JsonValueKind.String)
                {
                    description.Build = MUD.Contracts.BuildStamp.Parse(buildBranch.GetString() + "+" + buildCommit.GetString());
                }

                // The optional behavior metadata (additive, same contract version): anything wrong with it is dropped and reported, never fatal.
                var warnings = new List<string>();
                if (root.TryGetProperty("behaviors", out value) && value.ValueKind != JsonValueKind.Null)
                {
                    var kept = new List<MUD.Core.Behaviors.Catalogue.BehaviorInfo>();
                    foreach (MUD.Core.Behaviors.Catalogue.BehaviorInfo info in MUD.Core.Behaviors.Catalogue.BehaviorDescriptionParser.Parse(description.Name, value, warnings))
                    {
                        if (System.Linq.Enumerable.Contains(description.BehaviorTypes, info.Type)) { kept.Add(info); }
                        else { warnings.Add("behavior metadata for '" + info.Type + "' ignored: the type is not in behavior_types."); }
                    }
                    description.Behaviors = kept;
                }
                description.MetadataWarnings = warnings;
                return description;
            }
        }

        private static bool ReadTextList(JsonElement root, string name, out IReadOnlyList<string> list, out string problem)
        {
            problem = null;
            var items = new List<string>();
            list = items;
            JsonElement value;
            if (!root.TryGetProperty(name, out value) || value.ValueKind == JsonValueKind.Null) { return true; }
            if (value.ValueKind != JsonValueKind.Array)
            {
                problem = "\"" + name + "\" in the --describe output must be a list of text.";
                return false;
            }
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    problem = "\"" + name + "\" in the --describe output must be a list of text.";
                    return false;
                }
                items.Add(item.GetString());
            }
            return true;
        }
    }
}
