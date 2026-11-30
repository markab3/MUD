using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MUD.Core.Deployment
{
    /// <summary>The deployment status words of a module on the Modules page (specs/MODULES.md "Deployment status"). They refine <see cref="DeployState"/> with the folder check.</summary>
    public static class ModuleStatusCode
    {
        public const string UpToDate = "up_to_date";
        public const string OutOfDate = "out_of_date";
        public const string NotDeployed = "not_deployed";
        public const string WrongPlace = "wrong_place";
        public const string DeployedNotRunning = "deployed_not_running";
        public const string Orphan = "orphan";
        public const string Unknown = "unknown";
    }

    /// <summary>What the file system of the current release says about one module's folder. Read by <see cref="ModuleDeployment.Inspect"/>; tests build it by hand.</summary>
    public sealed class ModuleFolderFacts
    {
        /// <summary>modules/&lt;name&gt;/&lt;name&gt; exists, is a file and has an execute bit.</summary>
        public bool ExecutableOk;
        /// <summary>modules/&lt;name&gt; exists.</summary>
        public bool FolderExists;
        /// <summary>A folder under modules/ that is this module's under another spelling (modules/Desert, modules/MUD.Modules.Desert).</summary>
        public bool AlternateFolder;
    }

    public static class ModuleDeployment
    {
        public static readonly Regex Name = new Regex(@"^[a-z0-9_]{1,60}$", RegexOptions.CultureInvariant);

        /// <summary>The Update module button applies: the module is in the branch and its deployed build (or the process running it) is not the head's.</summary>
        public static bool UpdateNeeded(string status)
        {
            return status == ModuleStatusCode.OutOfDate || status == ModuleStatusCode.NotDeployed || status == ModuleStatusCode.DeployedNotRunning;
        }

        /// <summary>
        /// One status word per module. Order of the questions: not in the branch -> orphan; no data about the branch -> unknown; the manifest or the disk says
        /// there is a deployed copy but it is not at modules/&lt;name&gt;/&lt;name&gt; with an execute bit -> wrong place; then the derived state of
        /// <see cref="DeploymentStatusService"/>. With a stale repository (the last fetch failed) the last good head is still used; the page says so beside it.
        /// </summary>
        public static string Classify(ComponentStatus c, ModuleFolderFacts facts)
        {
            if (c.State == DeployState.Orphan) { return ModuleStatusCode.Orphan; }
            if (c.State == DeployState.Unknown) { return ModuleStatusCode.Unknown; }
            facts = facts ?? new ModuleFolderFacts();
            bool deployedCopy = c.Deployed != null || facts.FolderExists || facts.AlternateFolder;
            if (deployedCopy && !facts.ExecutableOk) { return ModuleStatusCode.WrongPlace; }
            switch (c.State)
            {
                case DeployState.NotDeployed: return ModuleStatusCode.NotDeployed;
                case DeployState.DeployedNotRunning: return ModuleStatusCode.DeployedNotRunning;
                case DeployState.OutOfDate: return ModuleStatusCode.OutOfDate;
                case DeployState.UpToDate: return ModuleStatusCode.UpToDate;
                default: return ModuleStatusCode.Unknown;
            }
        }

        /// <summary>Looks at the release folder `current` points at. Only a name that passes the pattern ever becomes part of a path.</summary>
        public static ModuleFolderFacts Inspect(string releaseFolder, string name, string projectDir)
        {
            var facts = new ModuleFolderFacts();
            if (string.IsNullOrEmpty(releaseFolder) || !Name.IsMatch(name ?? string.Empty)) { return facts; }
            try
            {
                string modules = Path.Combine(releaseFolder, "modules");
                string folder = Path.Combine(modules, name);
                facts.FolderExists = Directory.Exists(folder);
                string exe = Path.Combine(folder, name);
                if (File.Exists(exe))
                {
                    UnixFileMode mode = File.GetUnixFileMode(exe);
                    facts.ExecutableOk = (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
                }
                if (Directory.Exists(modules))
                {
                    string suffix = (projectDir ?? string.Empty).StartsWith("MUD.Modules.", StringComparison.Ordinal) ? projectDir.Substring("MUD.Modules.".Length) : string.Empty;
                    foreach (string dir in Directory.GetDirectories(modules))
                    {
                        string leaf = Path.GetFileName(dir);
                        if (string.Equals(leaf, name, StringComparison.Ordinal)) { continue; }
                        if (string.Equals(leaf, name, StringComparison.OrdinalIgnoreCase)
                            || (projectDir != null && projectDir.Length > 0 && string.Equals(leaf, projectDir, StringComparison.OrdinalIgnoreCase))
                            || (suffix.Length > 0 && string.Equals(leaf, suffix, StringComparison.OrdinalIgnoreCase)))
                        {
                            facts.AlternateFolder = true;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException) { }
            return facts;
        }
    }

    /// <summary>One module of a module update, as the page shows it.</summary>
    public sealed class ModuleUpdateEntry
    {
        public string Name = string.Empty;
        /// <summary>pending | built | running | ok | placed | failed | skipped</summary>
        public string State = "pending";
        public string Step = string.Empty;
        public string Message = string.Empty;
    }

    /// <summary>What a module update has done so far, read from the two files of the operation (never trusted: names, states and text are checked and capped).</summary>
    public sealed class ModuleUpdateProgress
    {
        public List<ModuleUpdateEntry> Entries = new List<ModuleUpdateEntry>();
        public string CurrentModule = string.Empty;
        public string CurrentStep = string.Empty;
        public bool HandOverDone;
    }

    /// <summary>
    /// The two small files of a module update, both in the deploy root, mode 600, both naming the unit of the operation they belong to (a file of another unit is ignored):
    /// <c>module-update.json</c> is written by scripts/update-run.sh (the modules of the operation and what the build and the placing did to each);
    /// <c>module-handover.json</c> is written by core's <see cref="ModuleUpdateDriver"/> (what the hand-over did to each running module). The status reply shows both merged.
    /// </summary>
    public static class ModuleUpdateFiles
    {
        public const string UpdateFileName = "module-update.json";
        public const string HandOverFileName = "module-handover.json";
        public const int MaxEntries = 50;
        private static readonly HashSet<string> States = new HashSet<string> { "pending", "built", "running", "ok", "placed", "failed", "skipped" };
        private static readonly HashSet<string> Steps = new HashSet<string> { "", "check", "build", "verify", "start-new", "switch", "stop-old", "health" };

        public static string UpdatePath(string deployRoot) { return Path.Combine(deployRoot, UpdateFileName); }
        public static string HandOverPath(string deployRoot) { return Path.Combine(deployRoot, HandOverFileName); }

        /// <summary>The merged progress of the operation run by <paramref name="unit"/>; empty when neither file belongs to it.</summary>
        public static ModuleUpdateProgress Read(string deployRoot, string unit)
        {
            var progress = new ModuleUpdateProgress();
            if (string.IsNullOrEmpty(deployRoot) || string.IsNullOrEmpty(unit)) { return progress; }
            JsonElement? update = Load(UpdatePath(deployRoot), unit);
            if (update != null) { progress.Entries = Entries(update.Value, "modules"); }
            JsonElement? hand = Load(HandOverPath(deployRoot), unit);
            if (hand != null)
            {
                progress.CurrentModule = Text(hand.Value, "current", 60);
                progress.CurrentStep = Step(Text(hand.Value, "step", 20));
                if (!Name.IsMatch(progress.CurrentModule)) { progress.CurrentModule = string.Empty; progress.CurrentStep = string.Empty; }
                progress.HandOverDone = hand.Value.TryGetProperty("done", out JsonElement d) && d.ValueKind == JsonValueKind.True;
                foreach (ModuleUpdateEntry h in Entries(hand.Value, "results"))
                {
                    ModuleUpdateEntry mine = progress.Entries.FirstOrDefault(e => e.Name == h.Name);
                    if (mine == null) { continue; }     // only names of this operation
                    mine.State = h.State; mine.Step = h.Step; mine.Message = h.Message;
                }
            }
            if (progress.CurrentModule.Length > 0)
            {
                ModuleUpdateEntry cur = progress.Entries.FirstOrDefault(e => e.Name == progress.CurrentModule);
                if (cur != null && cur.State != "ok" && cur.State != "placed" && cur.State != "failed") { cur.State = "running"; cur.Step = progress.CurrentStep; }
            }
            return progress;
        }

        private static readonly Regex Name = ModuleDeployment.Name;

        private static JsonElement? Load(string path, string unit)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > 128 * 1024) { return null; }
                JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path));
                JsonElement root = doc.RootElement.Clone();
                doc.Dispose();
                // The unit name is compared as it is (it is an identifier, and the text filter would hide it as token-looking); only free text is filtered.
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("unit", out JsonElement u) || u.ValueKind != JsonValueKind.String || u.GetString() != unit) { return null; }
                return root;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is InvalidOperationException) { return null; }
        }

        private static List<ModuleUpdateEntry> Entries(JsonElement root, string property)
        {
            var list = new List<ModuleUpdateEntry>();
            if (!root.TryGetProperty(property, out JsonElement array) || array.ValueKind != JsonValueKind.Array) { return list; }
            foreach (JsonElement item in array.EnumerateArray())
            {
                if (list.Count >= MaxEntries) { break; }
                if (item.ValueKind != JsonValueKind.Object) { continue; }
                string name = Text(item, "name", 60);
                string state = Text(item, "state", 20);
                if (!Name.IsMatch(name) || !States.Contains(state)) { continue; }
                list.Add(new ModuleUpdateEntry { Name = name, State = state, Step = Step(Text(item, "step", 20)), Message = Text(item, "message", 200) });
            }
            return list;
        }

        private static string Step(string step) { return Steps.Contains(step) ? step : string.Empty; }

        private static string Text(JsonElement root, string name, int max)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out JsonElement v) || v.ValueKind != JsonValueKind.String) { return string.Empty; }
            // The wrapper writes these from build output: the same filter as the log tail (control sequences, URIs, secrets) applies before text reaches the page.
            return ReleaseManifest.Clean(MUD.Core.Administration.UpdateManager.FilterLine(v.GetString()), max);
        }

        /// <summary>Writes module-handover.json (temp file, mode 600, rename). False when it could not be written.</summary>
        public static bool WriteHandOver(string deployRoot, string unit, bool done, string current, string step, IEnumerable<ModuleUpdateEntry> results)
        {
            try
            {
                Directory.CreateDirectory(deployRoot);
                string path = HandOverPath(deployRoot);
                string tmp = path + ".tmp";
                string json = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["unit"] = unit, ["done"] = done, ["current"] = current ?? string.Empty, ["step"] = step ?? string.Empty,
                    ["results"] = results.Select(r => new Dictionary<string, string> { ["name"] = r.Name, ["state"] = r.State, ["step"] = r.Step, ["message"] = r.Message }).ToList()
                });
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                try { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch (PlatformNotSupportedException) { }
                File.Move(tmp, path, true);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }
    }
}
