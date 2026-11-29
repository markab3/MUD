using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MUD.Core.Deployment
{
    /// <summary>
    /// Core's writer for operations.json (the same file and schema scripts/lib/ops.sh writes; see <see cref="OperationsRecord"/> for the reader). Used by the
    /// module hand-over, which core runs itself. Read-modify-write under an flock on operations.json.lock (the lock the scripts take), then an atomic rename,
    /// mode 600, the last 20 entries kept. Recording never fails the operation: every error is swallowed and reported as false / empty.
    /// </summary>
    public static class OperationsWriter
    {
        [DllImport("libc", SetLastError = true)]
        private static extern int flock(int fd, int operation);

        private const int LockExclusive = 2;
        private const int LockUnlock = 8;
        private static readonly Random Rng = new Random();

        /// <summary>Starts an entry (state running). Returns its id, or an empty string when it could not be written.</summary>
        public static string Begin(string deployRoot, string component, string kind, string phase, string fromCommit, string toCommit, string message, Func<DateTime> now = null)
        {
            DateTime at = (now ?? (() => DateTime.UtcNow))();
            string id;
            lock (Rng) { id = "op-" + at.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Rng.Next(1000, 99999); }
            bool ok = Modify(deployRoot, ops =>
            {
                ops.Add(new Dictionary<string, string>
                {
                    ["id"] = id, ["component"] = Clean(component, 60), ["kind"] = Clean(kind, 20), ["phase"] = Clean(phase, 40), ["state"] = "running",
                    ["startedAt"] = Stamp(at), ["finishedAt"] = string.Empty, ["fromCommit"] = Clean(fromCommit, 40), ["toCommit"] = Clean(toCommit, 40),
                    ["message"] = Clean(message, 200), ["logPath"] = string.Empty
                });
            });
            return ok ? id : string.Empty;
        }

        /// <summary>Moves an entry to a new phase and/or state. A state other than running sets finishedAt. Unknown id: nothing happens.</summary>
        public static bool Update(string deployRoot, string id, string phase, string state, string message, string toCommit = null, Func<DateTime> now = null)
        {
            if (string.IsNullOrEmpty(id)) { return false; }
            DateTime at = (now ?? (() => DateTime.UtcNow))();
            return Modify(deployRoot, ops =>
            {
                foreach (Dictionary<string, string> o in ops)
                {
                    if (!o.TryGetValue("id", out string have) || have != id) { continue; }
                    if (!string.IsNullOrEmpty(phase)) { o["phase"] = Clean(phase, 40); }
                    o["state"] = Clean(state, 20);
                    o["message"] = Clean(message, 200);
                    if (!string.IsNullOrEmpty(toCommit)) { o["toCommit"] = Clean(toCommit, 40); }
                    if (state != "running") { o["finishedAt"] = Stamp(at); }
                }
            });
        }

        /// <summary>Marks every entry of this kind that is still running as failed (a core that ended in the middle of its own operation left it so).</summary>
        public static bool FailRunning(string deployRoot, string kind, string message, Func<DateTime> now = null)
        {
            DateTime at = (now ?? (() => DateTime.UtcNow))();
            return Modify(deployRoot, ops =>
            {
                foreach (Dictionary<string, string> o in ops)
                {
                    if (o.TryGetValue("kind", out string k) && k == kind && o.TryGetValue("state", out string s) && s == "running")
                    {
                        o["state"] = "failed";
                        o["message"] = Clean(message, 200);
                        o["finishedAt"] = Stamp(at);
                    }
                }
            });
        }

        private static bool Modify(string deployRoot, Action<List<Dictionary<string, string>>> change)
        {
            if (string.IsNullOrEmpty(deployRoot) || OperatingSystem.IsWindows()) { return false; }
            try
            {
                Directory.CreateDirectory(deployRoot);
                string path = OperationsRecord.PathIn(deployRoot);
                using (var lockFile = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    try { File.SetUnixFileMode(path + ".lock", UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                    int fd = (int)lockFile.SafeFileHandle.DangerousGetHandle();
                    if (flock(fd, LockExclusive) != 0) { return false; }
                    try
                    {
                        List<Dictionary<string, string>> ops = ReadAll(path);
                        change(ops);
                        if (ops.Count > OperationsRecord.Keep) { ops = ops.Skip(ops.Count - OperationsRecord.Keep).ToList(); }
                        string tmp = path + ".tmp." + Environment.ProcessId;
                        string json = JsonSerializer.Serialize(new { schema = 1, operations = ops });
                        File.WriteAllText(tmp, json + "\n", new UTF8Encoding(false));
                        File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                        File.Move(tmp, path, true);
                        return true;
                    }
                    finally { flock(fd, LockUnlock); }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is NotSupportedException) { return false; }
        }

        private static List<Dictionary<string, string>> ReadAll(string path)
        {
            var list = new List<Dictionary<string, string>>();
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length > 256 * 1024) { return list; }
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path)))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("operations", out JsonElement ops) || ops.ValueKind != JsonValueKind.Array) { return list; }
                    foreach (JsonElement o in ops.EnumerateArray())
                    {
                        if (o.ValueKind != JsonValueKind.Object) { continue; }
                        var entry = new Dictionary<string, string>();
                        foreach (JsonProperty p in o.EnumerateObject())
                        {
                            if (p.Value.ValueKind == JsonValueKind.String) { entry[p.Name] = p.Value.GetString(); }
                        }
                        list.Add(entry);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { return new List<Dictionary<string, string>>(); }
            return list;
        }

        private static string Stamp(DateTime at) { return at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture); }

        private static string Clean(string text, int max) { return ReleaseManifest.Clean(text, max); }
    }
}
