using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MUD.Contracts
{
    /// <summary>
    /// What an executable writes about itself when it starts: <c>&lt;deploy root&gt;/running/&lt;component&gt;.json</c> (core, web, telnet) or
    /// <c>running/modules/&lt;name&gt;.json</c> (written by core for each module that reached Ready). It is the world's own record of what is running:
    /// the branch and commit are the executable's compiled-in <see cref="BuildStamp"/>, the release is the folder it was started from, the pid says
    /// whether it is still alive. Files are mode 600 and written by rename. Recording never stops a process from starting: every failure is swallowed.
    /// </summary>
    public sealed class RunningRecord
    {
        public const string DeployRootVariable = "MUD_DEPLOY_ROOT";
        private static readonly Regex Component = new Regex(@"^(core|web|telnet|modules/[a-z0-9_]{1,60})$", RegexOptions.CultureInvariant);

        public string Branch { get; set; } = string.Empty;
        public string Commit { get; set; } = string.Empty;
        public string Release { get; set; } = string.Empty;
        public int Pid { get; set; }
        public string StartedAt { get; set; } = string.Empty;

        /// <summary>The deploy root: MUD_DEPLOY_ROOT, else ~/.local/share/mud.</summary>
        public static string DefaultDeployRoot()
        {
            string fromEnvironment = Environment.GetEnvironmentVariable(DeployRootVariable);
            if (!string.IsNullOrWhiteSpace(fromEnvironment)) { return fromEnvironment.Trim(); }
            string home = Environment.GetEnvironmentVariable("HOME") ?? string.Empty;
            return home.Length == 0 ? string.Empty : home + "/.local/share/mud";
        }

        /// <summary>
        /// The release folder name an executable's files sit in: the path segment right under a folder named "releases"
        /// (".../releases/20261129-101500-abcdef0123/web/" gives "20261129-101500-abcdef0123"). Empty when the path is not inside a release.
        /// </summary>
        public static string ReleaseOf(string path)
        {
            if (string.IsNullOrEmpty(path)) { return string.Empty; }
            string[] parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i + 1 < parts.Length; i++)
            {
                if (parts[i] == "releases") { return parts[i + 1]; }
            }
            return string.Empty;
        }

        /// <summary>The path of a record file under the deploy root; null for a name that is not core, web, telnet or modules/&lt;name&gt;.</summary>
        public static string PathFor(string deployRoot, string component)
        {
            if (string.IsNullOrEmpty(deployRoot) || component == null || !Component.IsMatch(component)) { return null; }
            return Path.Combine(deployRoot, "running", component + ".json");
        }

        /// <summary>Writes the record (atomic, mode 600). Returns false on any failure; never throws.</summary>
        public static bool Write(string deployRoot, string component, RunningRecord record)
        {
            try
            {
                string path = PathFor(deployRoot, component);
                if (path == null || record == null) { return false; }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string json = JsonSerializer.Serialize(new
                {
                    component,
                    branch = record.Branch,
                    commit = record.Commit,
                    release = record.Release,
                    pid = record.Pid,
                    startedAt = record.StartedAt
                });
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, json + "\n", new UTF8Encoding(false));
                if (!OperatingSystem.IsWindows()) { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                File.Move(tmp, path, true);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// The record an executable writes about ITSELF: its compiled-in stamp, the release its files are in, this process and the time.
        /// <paramref name="deployRoot"/>, <paramref name="baseDirectory"/> and <paramref name="stamp"/> exist for tests.
        /// </summary>
        public static bool WriteSelf(string component, string deployRoot = null, string baseDirectory = null, BuildStamp stamp = null, int? pid = null, DateTime? now = null)
        {
            try
            {
                BuildStamp s = stamp ?? BuildStamp.Current;
                var record = new RunningRecord
                {
                    Branch = s.Branch,
                    Commit = s.Commit,
                    Release = ReleaseOf(baseDirectory ?? AppContext.BaseDirectory),
                    Pid = pid ?? Environment.ProcessId,
                    StartedAt = (now ?? DateTime.UtcNow).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture)
                };
                return Write(deployRoot ?? DefaultDeployRoot(), component, record);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException) { return false; }
        }
    }
}
