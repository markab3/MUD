using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MUD.Contracts;

namespace MUD.Core.Deployment
{
    /// <summary>One component's entry in a release manifest.</summary>
    public sealed class ManifestEntry
    {
        public string Commit = string.Empty;
        public string SourceTree = string.Empty;
        /// <summary>True when the release was made by the old script: the commit is only the short sha from RELEASE and there is no source tree.</summary>
        public bool Legacy;
    }

    /// <summary>
    /// <release>/manifest.json (schema 1, written by scripts/deploy.sh), as read back. Never trusted: text is cleaned and capped. A release made by
    /// the old script has no manifest; it is described from its RELEASE file and its folders, flagged Legacy (the same rule as scripts/lib/manifest.py).
    /// </summary>
    public sealed class ReleaseManifest
    {
        public string Release = string.Empty;
        public string Branch = string.Empty;
        public string BuiltAt = string.Empty;
        public string Built = string.Empty;
        public bool Legacy;
        public Dictionary<string, ManifestEntry> Components = new Dictionary<string, ManifestEntry>(StringComparer.Ordinal);
        public Dictionary<string, ManifestEntry> Modules = new Dictionary<string, ManifestEntry>(StringComparer.Ordinal);

        private static readonly Regex ModuleName = new Regex(@"^[a-z0-9_]{1,60}$", RegexOptions.CultureInvariant);
        private static readonly Regex ReleaseId = new Regex(@"^[0-9]{8}-[0-9]{6}-[0-9a-f]{10}$", RegexOptions.CultureInvariant);

        /// <summary>The release folder's name under releases/ when it looks like one of ours, else empty.</summary>
        public static string SafeReleaseName(string name) { return name != null && ReleaseId.IsMatch(name) ? name : string.Empty; }

        /// <summary>The manifest of the release <c>current</c> points at; null when there is no current release.</summary>
        public static ReleaseManifest ReadCurrent(string deployRoot)
        {
            if (string.IsNullOrEmpty(deployRoot)) { return null; }
            try
            {
                var link = new DirectoryInfo(Path.Combine(deployRoot, "current"));
                FileSystemInfo target = link.ResolveLinkTarget(true);
                if (target == null || !Directory.Exists(target.FullName)) { return null; }
                return ReadFolder(target.FullName);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        /// <summary>The release folder <c>current</c> points at (its real path); null when there is no current release or it cannot be read.</summary>
        public static string CurrentReleaseFolder(string deployRoot)
        {
            if (string.IsNullOrEmpty(deployRoot)) { return null; }
            try
            {
                FileSystemInfo target = new DirectoryInfo(Path.Combine(deployRoot, "current")).ResolveLinkTarget(true);
                return target != null && Directory.Exists(target.FullName) ? target.FullName : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        /// <summary>The manifest of releases/&lt;name&gt;; null when the name is not a release id or the folder is missing.</summary>
        public static ReleaseManifest ReadRelease(string deployRoot, string releaseName)
        {
            if (string.IsNullOrEmpty(deployRoot) || SafeReleaseName(releaseName).Length == 0) { return null; }
            string folder = Path.Combine(deployRoot, "releases", releaseName);
            return Directory.Exists(folder) ? ReadFolder(folder) : null;
        }

        public static ReleaseManifest ReadFolder(string folder)
        {
            var manifest = new ReleaseManifest { Release = Path.GetFileName(folder.TrimEnd('/', '\\')) };
            string path = Path.Combine(folder, "manifest.json");
            try
            {
                FileInfo info = new FileInfo(path);
                if (info.Exists && info.Length <= 256 * 1024)
                {
                    using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path)))
                    {
                        if (Parse(doc.RootElement, manifest)) { return manifest; }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { }
            return DescribeLegacy(folder, manifest);
        }

        private static bool Parse(JsonElement root, ReleaseManifest manifest)
        {
            if (root.ValueKind != JsonValueKind.Object) { return false; }
            if (!root.TryGetProperty("schema", out JsonElement schema) || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int v) || v != 1) { return false; }
            manifest.Branch = Text(root, "branch", 100);
            manifest.BuiltAt = Text(root, "builtAt", 40);
            manifest.Built = Text(root, "built", 80);
            ReadEntries(root, "components", manifest.Components, false);
            ReadEntries(root, "modules", manifest.Modules, true);
            return true;
        }

        private static void ReadEntries(JsonElement root, string property, Dictionary<string, ManifestEntry> into, bool moduleNames)
        {
            if (!root.TryGetProperty(property, out JsonElement group) || group.ValueKind != JsonValueKind.Object) { return; }
            foreach (JsonProperty p in group.EnumerateObject())
            {
                if (into.Count >= 200 || p.Value.ValueKind != JsonValueKind.Object) { continue; }
                if (moduleNames ? !ModuleName.IsMatch(p.Name) : !(p.Name == "core" || p.Name == "web" || p.Name == "telnet")) { continue; }
                bool legacy = p.Value.TryGetProperty("legacy", out JsonElement l) && l.ValueKind == JsonValueKind.True;
                into[p.Name] = new ManifestEntry { Commit = Text(p.Value, "commit", 40), SourceTree = Text(p.Value, "sourceTree", 40), Legacy = legacy };
            }
        }

        private static ReleaseManifest DescribeLegacy(string folder, ReleaseManifest manifest)
        {
            manifest.Legacy = true;
            string shortSha = string.Empty;
            try
            {
                string[] parts = File.ReadAllText(Path.Combine(folder, "RELEASE")).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) { manifest.Branch = Clean(parts[0], 100); shortSha = Clean(parts[1], 40); }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            Func<ManifestEntry> entry = () => new ManifestEntry { Commit = shortSha, SourceTree = string.Empty, Legacy = true };
            if (File.Exists(Path.Combine(folder, "MUD.Main.dll")) || File.Exists(Path.Combine(folder, "MUD.Main"))) { manifest.Components["core"] = entry(); }
            if (Directory.Exists(Path.Combine(folder, "web"))) { manifest.Components["web"] = entry(); }
            if (Directory.Exists(Path.Combine(folder, "telnet"))) { manifest.Components["telnet"] = entry(); }
            string modules = Path.Combine(folder, "modules");
            if (Directory.Exists(modules))
            {
                foreach (string dir in Directory.GetDirectories(modules).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal))
                {
                    if (ModuleName.IsMatch(dir) && manifest.Modules.Count < 200) { manifest.Modules[dir] = entry(); }
                }
            }
            return manifest;
        }

        private static string Text(JsonElement root, string name, int max)
        {
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? Clean(v.GetString(), max) : string.Empty;
        }

        internal static string Clean(string text, int max)
        {
            if (text == null) { return string.Empty; }
            var sb = new StringBuilder();
            foreach (char c in text) { sb.Append(c < ' ' || c == '\u007f' ? ' ' : c); }
            string t = sb.ToString().Trim();
            return t.Length > max ? t.Substring(0, max) : t;
        }
    }

    /// <summary>A running/*.json record as read back (see <see cref="RunningRecord"/>, which writes it).</summary>
    public sealed class RunningEntry
    {
        public string Component = string.Empty;
        public string Branch = string.Empty;
        public string Commit = string.Empty;
        public string Release = string.Empty;
        public int Pid;
        public string StartedAt = string.Empty;
        /// <summary>The process still exists (Linux /proc). A record whose process is gone is a leftover of a crash or a stop.</summary>
        public bool Alive;
    }

    public static class RunningRecords
    {
        /// <summary>Reads running/core.json, web.json, telnet.json and running/modules/&lt;name&gt;.json. Unreadable or odd files are skipped.</summary>
        public static Dictionary<string, RunningEntry> ReadAll(string deployRoot, Func<int, bool> pidAlive = null)
        {
            var result = new Dictionary<string, RunningEntry>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(deployRoot)) { return result; }
            pidAlive = pidAlive ?? DefaultPidAlive;
            foreach (string name in new[] { "core", "web", "telnet" }) { Add(result, name, Path.Combine(deployRoot, "running", name + ".json"), pidAlive); }
            string dir = Path.Combine(deployRoot, "running", "modules");
            try
            {
                if (Directory.Exists(dir))
                {
                    foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal).Take(200))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (Regex.IsMatch(name, @"^[a-z0-9_]{1,60}$")) { Add(result, "modules/" + name, file, pidAlive); }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            return result;
        }

        private static void Add(Dictionary<string, RunningEntry> into, string key, string path, Func<int, bool> pidAlive)
        {
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length > 16 * 1024) { return; }
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path)))
                {
                    JsonElement r = doc.RootElement;
                    if (r.ValueKind != JsonValueKind.Object) { return; }
                    var e = new RunningEntry { Component = key };
                    e.Branch = Get(r, "branch", 100); e.Commit = Get(r, "commit", 40); e.StartedAt = Get(r, "startedAt", 40);
                    e.Release = ReleaseManifest.SafeReleaseName(Get(r, "release", 100));
                    if (r.TryGetProperty("pid", out JsonElement pid) && pid.ValueKind == JsonValueKind.Number && pid.TryGetInt32(out int p)) { e.Pid = p; }
                    e.Alive = e.Pid > 0 && pidAlive(e.Pid);
                    into[key] = e;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { }
        }

        private static string Get(JsonElement r, string name, int max)
        {
            return r.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? ReleaseManifest.Clean(v.GetString(), max) : string.Empty;
        }

        private static bool DefaultPidAlive(int pid)
        {
            try { return Directory.Exists("/proc/" + pid.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// Core calls this when a module became Ready: writes running/modules/&lt;name&gt;.json with the release folder the module was started from
        /// and its commit (the module's own build stamp from --describe, else the manifest of that release). Never throws.
        /// </summary>
        public static bool RecordModule(string deployRoot, string name, string executablePath, BuildStamp build, int pid, DateTime? now = null)
        {
            try
            {
                if (string.IsNullOrEmpty(deployRoot) || name == null || !Regex.IsMatch(name, @"^[a-z0-9_]{1,60}$")) { return false; }
                string release = RunningRecord.ReleaseOf(executablePath);
                string commit = build != null && build.IsStamped ? build.Commit : string.Empty;
                string branch = build != null && build.IsStamped ? build.Branch : string.Empty;
                if (commit.Length == 0)
                {
                    ReleaseManifest manifest = ReleaseManifest.ReadRelease(deployRoot, release);
                    if (manifest != null && manifest.Modules.TryGetValue(name, out ManifestEntry entry)) { commit = entry.Commit; branch = manifest.Branch; }
                }
                return RunningRecord.Write(deployRoot, "modules/" + name, new RunningRecord
                {
                    Branch = branch,
                    Commit = commit,
                    Release = release,
                    Pid = pid,
                    StartedAt = (now ?? DateTime.UtcNow).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture)
                });
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException) { return false; }
        }
    }

    /// <summary>One entry of operations.json (the operations record written by scripts/lib/ops.sh; core only reads it).</summary>
    public sealed class OperationEntry
    {
        public string Id = string.Empty, Component = string.Empty, Kind = string.Empty, Phase = string.Empty, State = string.Empty;
        public string StartedAt = string.Empty, FinishedAt = string.Empty, FromCommit = string.Empty, ToCommit = string.Empty, Message = string.Empty, LogPath = string.Empty;
    }

    public static class OperationsRecord
    {
        public const int Keep = 20;
        private static readonly HashSet<string> Kinds = new HashSet<string> { "check", "build", "countdown", "cutover", "handover", "health" };
        private static readonly HashSet<string> States = new HashSet<string> { "running", "ok", "failed", "up_to_date", "cancelled" };

        public static string PathIn(string deployRoot) { return Path.Combine(deployRoot, "operations.json"); }

        /// <summary>The recorded operations, newest first. Empty when the file is missing or not understood. Values outside the vocabulary are dropped.</summary>
        public static List<OperationEntry> Read(string deployRoot)
        {
            var list = new List<OperationEntry>();
            if (string.IsNullOrEmpty(deployRoot)) { return list; }
            try
            {
                FileInfo info = new FileInfo(PathIn(deployRoot));
                if (!info.Exists || info.Length > 256 * 1024) { return list; }
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(info.FullName)))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("operations", out JsonElement ops) || ops.ValueKind != JsonValueKind.Array) { return list; }
                    foreach (JsonElement o in ops.EnumerateArray())
                    {
                        if (o.ValueKind != JsonValueKind.Object) { continue; }
                        var e = new OperationEntry
                        {
                            Id = Get(o, "id", 60), Component = Get(o, "component", 60), Kind = Get(o, "kind", 20), Phase = Get(o, "phase", 40), State = Get(o, "state", 20),
                            StartedAt = Get(o, "startedAt", 40), FinishedAt = Get(o, "finishedAt", 40), FromCommit = Get(o, "fromCommit", 40), ToCommit = Get(o, "toCommit", 40),
                            Message = Get(o, "message", 200), LogPath = Get(o, "logPath", 300)
                        };
                        if (!Kinds.Contains(e.Kind) || !States.Contains(e.State)) { continue; }
                        list.Add(e);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { return new List<OperationEntry>(); }
            list = list.Skip(Math.Max(0, list.Count - Keep)).ToList();
            list.Reverse();
            return list;
        }

        private static string Get(JsonElement o, string name, int max)
        {
            return o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? ReleaseManifest.Clean(v.GetString(), max) : string.Empty;
        }
    }
}
