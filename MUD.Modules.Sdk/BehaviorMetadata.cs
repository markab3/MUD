using System;
using System.Collections.Generic;
using System.Text.Json;

namespace MUD.Modules.Sdk
{
    /// <summary>
    /// What a module says about one behavior type, printed in the optional "behaviors" array of --describe (specs/BEHAVIOR_CATALOGUE.md). Core shows it on the
    /// Behaviors page and the future editor builds its form from it. It grants and changes nothing at run time. Declared next to the behavior:
    ///
    ///   .Behavior("MyTrap", new[] { "living.enter" }, handler,
    ///       BehaviorMetadata.For("My trap", "Drops a walker into a pit.")
    ///           .Describe("Longer plain text.\nA second paragraph.")
    ///           .Hook("living.enter", required: true, note: "Checked before the move.")
    ///           .AppliesTo("room")
    ///           .Text("pit_room", "The room the walker falls to.", required: true)
    ///           .Integer("rearm_after_s", "Seconds until it rearms.", defaultValue: 600, min: 1)
    ///           .Example("{\"pit_room\":\"temple.pit\"}"))
    ///
    /// Core ignores (and logs) metadata that is malformed, too long or whose example does not pass its own fields; the module still loads.
    /// </summary>
    public sealed class BehaviorMetadata
    {
        private readonly List<Dictionary<string, object>> _hooks = new List<Dictionary<string, object>>();
        private readonly List<string> _appliesTo = new List<string>();
        private readonly List<Dictionary<string, object>> _config = new List<Dictionary<string, object>>();

        private BehaviorMetadata(string title, string summary)
        {
            Title = title ?? string.Empty;
            Summary = summary ?? string.Empty;
        }

        public string Title { get; }
        public string Summary { get; }
        public string Description { get; private set; } = string.Empty;
        public string Notes { get; private set; } = string.Empty;
        public string Since { get; private set; } = string.Empty;
        public string ExampleJson { get; private set; } = string.Empty;

        /// <summary>Starts the metadata: the display name and one line saying what the behavior does.</summary>
        public static BehaviorMetadata For(string title, string summary)
        {
            return new BehaviorMetadata(title, summary);
        }

        /// <summary>Plain paragraphs separated by newlines.</summary>
        public BehaviorMetadata Describe(string description) { Description = description ?? string.Empty; return this; }

        public BehaviorMetadata WithNotes(string notes) { Notes = notes ?? string.Empty; return this; }

        public BehaviorMetadata SinceVersion(string since) { Since = since ?? string.Empty; return this; }

        /// <summary>A hook the behavior responds to. required: the behavior only works when an entry is attached under this hook as well.</summary>
        public BehaviorMetadata Hook(string hook, bool required = false, string note = "")
        {
            _hooks.Add(new Dictionary<string, object> { { "hook", hook }, { "required", required }, { "note", note ?? string.Empty } });
            return this;
        }

        /// <summary>The kinds it can be attached to: room, item, feature, living.</summary>
        public BehaviorMetadata AppliesTo(params string[] kinds) { _appliesTo.AddRange(kinds); return this; }

        public BehaviorMetadata Text(string name, string description, bool required = false, string defaultValue = null, params string[] values)
        {
            return Field(name, "string", description, required, defaultValue == null ? null : (object)defaultValue, null, null, values);
        }

        public BehaviorMetadata Integer(string name, string description, bool required = false, long? defaultValue = null, long? min = null, long? max = null)
        {
            return Field(name, "integer", description, required, defaultValue, min, max, null);
        }

        public BehaviorMetadata Boolean(string name, string description, bool required = false, bool? defaultValue = null)
        {
            return Field(name, "boolean", description, required, defaultValue, null, null, null);
        }

        public BehaviorMetadata TextList(string name, string description, bool required = false)
        {
            return Field(name, "stringlist", description, required, null, null, null, null);
        }

        public BehaviorMetadata JsonValue(string name, string description, bool required = false)
        {
            return Field(name, "json", description, required, null, null, null, null);
        }

        /// <summary>A valid config as JSON text (a JSON object). It must pass the fields declared above.</summary>
        public BehaviorMetadata Example(string json) { ExampleJson = json ?? string.Empty; return this; }

        private BehaviorMetadata Field(string name, string type, string description, bool required, object defaultValue, long? min, long? max, string[] values)
        {
            var field = new Dictionary<string, object>
            {
                { "name", name }, { "type", type }, { "required", required }, { "description", description ?? string.Empty }
            };
            if (defaultValue != null) { field["default"] = defaultValue; }
            if (min != null) { field["min"] = min.Value; }
            if (max != null) { field["max"] = max.Value; }
            if (values != null && values.Length > 0) { field["values"] = values; }
            _config.Add(field);
            return this;
        }

        /// <summary>The JSON object for one entry of the "behaviors" array of --describe.</summary>
        internal Dictionary<string, object> ToDescribeEntry(string type, string sourceFile = "")
        {
            var entry = new Dictionary<string, object>
            {
                { "type", type }, { "title", Title }, { "summary", Summary }, { "description", Description },
                { "hooks", _hooks }, { "applies_to", _appliesTo }, { "config", _config }, { "notes", Notes }
            };
            if (Since.Length > 0) { entry["since"] = Since; }
            if (!string.IsNullOrEmpty(sourceFile)) { entry["source_file"] = sourceFile; }
            if (ExampleJson.Length > 0)
            {
                try { entry["example"] = JsonDocument.Parse(ExampleJson).RootElement.Clone(); }
                catch (JsonException) { throw new ArgumentException("The example of '" + type + "' is not valid JSON."); }
            }
            return entry;
        }
    }
}
