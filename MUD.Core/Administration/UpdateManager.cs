using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MUD.Core.Deployment;

namespace MUD.Core.Administration
{
    /// <summary>
    /// Settings of the website's Update page (WorldSettings section "Update"). Everything the update runs comes from here and never from a
    /// request: the website only asks core to start it. Disabled unless the host's own configuration enables it.
    /// </summary>
    public sealed class UpdateSettings
    {
        /// <summary>Whether the website may start an update on this host. Default false.</summary>
        public bool Enabled { get; set; }

        /// <summary>The repository checkout holding scripts/deploy.sh and scripts/update-run.sh. Default ~/Repos/MUD.</summary>
        public string RepoPath { get; set; }

        /// <summary>The ref to build and deploy (a branch name). Default hermes. Superseded by Branch when that is set; both are only the DEFAULT:
        /// a branch an admin set on the website (update-settings.json in the deploy root) wins.</summary>
        public string Ref { get; set; } = "hermes";

        /// <summary>The default branch (WorldSettings:Update:Branch). Empty means Ref.</summary>
        public string Branch { get; set; }

        /// <summary>Length of the restart countdown for Update Core, in seconds (WorldSettings:Update:CountdownSeconds). 0 = the default 30; clamped to 10..300.</summary>
        public int CountdownSeconds { get; set; }

        /// <summary>The deploy root (releases, current, update-status.json). Default ~/.local/share/mud.</summary>
        public string DeployRoot { get; set; }
    }

    /// <summary>The seam to the host: starts the transient unit, asks whether it still exists, asks the remote for the ref's head. Fakes in tests.</summary>
    public interface IUpdateRunner
    {
        /// <summary>Runs the argv (no shell) and returns true when it exited 0.</summary>
        bool Launch(IReadOnlyList<string> argv);

        /// <summary>True while the transient unit exists and is active or activating.</summary>
        bool UnitIsActive(string unit);

        /// <summary>The full sha the remote 'origin' holds for the ref in the repository, or null when it could not be read (at most 5 seconds).</summary>
        string RemoteHead(string repoPath, string gitRef);
    }

    /// <summary>The state file the wrapper writes (update-status.json), as read back. Never trusted: every field is length-capped and cleaned.</summary>
    public sealed class UpdateStatusFile
    {
        public string State = string.Empty;       // running | ok | failed | up_to_date | cancelled | partial (module updates: some hand-overs failed)
        public string Component = string.Empty;   // core | web | all (the older whole-release wrapper call) | module:<name> | modules:<a>,<b>
        public string Phase = string.Empty;       // check | build | countdown | cutover | health; module updates: check | build | verify | place | handover | health
        public string PhaseMessage = string.Empty;
        public string TargetCommit = string.Empty;
        public string CountdownEndsAt = string.Empty;
        public int CountdownSeconds;
        public string ResultMessage = string.Empty;
        public string Ref = string.Empty;
        public string StartedAt = string.Empty;
        public string FinishedAt = string.Empty;
        public string FromRelease = string.Empty;
        public string ToRelease = string.Empty;
        public int ExitCode = -1;
        public string LogPath = string.Empty;
        public string Unit = string.Empty;
        public List<string> Problems = new List<string>();
    }

    /// <summary>What GetUpdateStatus reports (before it is mapped to the contract).</summary>
    public sealed class UpdateReport
    {
        public bool Enabled;
        public bool Running;
        public string ConfiguredRef = string.Empty;
        public string LiveRef = string.Empty;
        public string LiveSha = string.Empty;
        public string LiveRelease = string.Empty;
        public UpdateStatusFile Last;              // null when there is no readable status file
        public List<string> LogTail = new List<string>();
        public string RemoteHead = string.Empty;
        public string Branch = string.Empty;
        public string BranchSource = string.Empty;
        public int CountdownSeconds;
        /// <summary>Module updates: what happened to each module so far (empty for any other operation).</summary>
        public ModuleUpdateProgress Modules = new ModuleUpdateProgress();
    }

    /// <summary>What the page may update. A fixed set: the request carries this and nothing else.</summary>
    public enum UpdateTarget { Core, Web }

    public enum AbortResult { Recorded, NothingToAbort, TooLate, Failed }

    public enum StartUpdateResult { Started, NotConfigured, AlreadyRunning, RateLimited, LaunchFailed }

    /// <summary>
    /// The core side of the website's Update button. It never runs a build itself: it checks the configuration, takes the in-process reservation,
    /// and (after the caller audited) starts scripts/update-run.sh in its OWN transient systemd user unit, so the unit survives the restarts the
    /// deploy causes (a child of core or the website dies with its unit's cgroup). The argv is built from configuration only and passed without a shell.
    /// The files (update-status.json, update-logs/, update.lock) are mode 600 in the owner's deploy root.
    /// </summary>
    public sealed class UpdateManager
    {
        public const string NotConfiguredMessage = "Updating from the website is not configured on this host.";
        public const string AlreadyRunningMessage = "An update is already running.";
        public const string RateLimitedMessage = "An update was started a moment ago. Wait two minutes before starting another.";
        public const string LaunchFailedMessage = "The update could not be started.";
        public const string StartedMessage = "The update has started. It checks the branch first, then builds, then restarts.";
        public const string AbortRecordedMessage = "The restart is being cancelled.";
        public const string NothingToAbortMessage = "There is no restart countdown to cancel.";
        public const string AbortTooLateMessage = "The restart is about to happen and can no longer be cancelled.";
        public const string AbortFailedMessage = "The restart could not be cancelled.";
        public const string AbortMarkerName = "update-abort";
        public const int MinCountdown = 10, MaxCountdown = 300, DefaultCountdown = 30;
        public static readonly TimeSpan AbortCutoff = TimeSpan.FromSeconds(2);
        public const string DidNotFinishProblem = "The update did not finish (its unit is gone or it ran too long).";
        public const string UnitPrefix = "planar-realms-update-";
        public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(60);
        public static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(2);
        public const int TailLines = 60;
        public const int MaxLineChars = 300;
        public const int MaxTailChars = 12000;
        public const int MaxProblems = 10;
        public const int MaxFieldChars = 200;
        public const int ReadTailBytes = 64 * 1024;

        private static readonly Regex GitRef = new Regex(@"^[A-Za-z0-9._/-]+$", RegexOptions.CultureInvariant);
        private static readonly Regex PathText = new Regex(@"^/[A-Za-z0-9._/@+~-]+$", RegexOptions.CultureInvariant);
        private static readonly Regex LogFileName = new Regex(@"^[A-Za-z0-9._-]{1,100}\.log$", RegexOptions.CultureInvariant);

        // What is removed from log lines before they reach the page (the log is build output, but nothing sensitive may leave the host).
        private static readonly Regex MongoUri = new Regex(@"mongodb(\+srv)?://\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex UrlUserInfo = new Regex(@"(?<=://)[^/\s:@]+:[^/\s@]+@", RegexOptions.CultureInvariant);
        private static readonly Regex Assignment = new Regex(@"(?i)\b([A-Za-z0-9_.-]*(token|secret|passw(or)?d|passwd|api[_-]?key|authorization|bearer|credential|mongo)[A-Za-z0-9_.-]*)\s*[=:]\s*(?:(?:bearer|basic)\s+)?\S+", RegexOptions.CultureInvariant);
        private static readonly Regex LongToken = new Regex(@"(?<![A-Za-z0-9_\-])[A-Za-z0-9_\-+/=]{32,}(?![A-Za-z0-9_\-])", RegexOptions.CultureInvariant);
        private static readonly Regex Escape = new Regex(@"\x1B\[[0-9;?]*[ -/]*[@-~]|[\x00-\x08\x0B-\x1F\x7F]", RegexOptions.CultureInvariant);
        private static readonly Regex FullSha = new Regex(@"^[0-9a-f]{40}$", RegexOptions.CultureInvariant);

        private readonly UpdateSettings _settings;
        private readonly IUpdateRunner _runner;
        private readonly Func<DateTime> _now;
        private readonly Action<string> _log;
        private readonly string _home;
        private readonly UpdateBranchStore _branchStore;
        private readonly object _gate = new object();
        private DateTime? _reservedAt;
        private bool _reserved;

        public UpdateManager(UpdateSettings settings, IUpdateRunner runner, Func<DateTime> utcNow = null, Action<string> log = null, string home = null, UpdateBranchStore branchStore = null)
        {
            _branchStore = branchStore;
            _settings = settings ?? new UpdateSettings();
            _runner = runner ?? throw new ArgumentNullException(nameof(runner));
            _now = utcNow ?? (() => DateTime.UtcNow);
            _log = log ?? (_ => { });
            _home = home ?? Environment.GetEnvironmentVariable("HOME") ?? string.Empty;
        }

        // ------------------------------------------------------------------ configuration

        /// <summary>The configured ref when it passes the strict pattern, else null. No leading dash, no "..", only A-Za-z0-9._/-.</summary>
        public static string ValidRef(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 100) { return null; }
            if (!GitRef.IsMatch(value) || value[0] == '-' || value.Contains("..") || value.StartsWith("/") || value.EndsWith("/") || value.EndsWith(".lock")) { return null; }
            return value;
        }

        /// <summary>An absolute path made of safe characters only, else null.</summary>
        public static string ValidPath(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 300) { return null; }
            if (!PathText.IsMatch(value) || value.Contains("..") || value.Contains("//")) { return null; }
            return value;
        }

        /// <summary>The effective branch: the one set on the website when there is one, else the configured default. Null when it does not pass the pattern.</summary>
        public string Ref
        {
            get
            {
                if (_branchStore != null) { return ValidRef(_branchStore.Effective().Branch); }
                string configured = string.IsNullOrWhiteSpace(_settings.Branch) ? _settings.Ref : _settings.Branch;
                return ValidRef(string.IsNullOrWhiteSpace(configured) ? "hermes" : configured.Trim());
            }
        }

        /// <summary>"config default" or "set on the website".</summary>
        public string BranchSource { get { return _branchStore == null ? EffectiveBranch.ConfigSource : _branchStore.Effective().Source; } }

        /// <summary>The restart countdown length: the configured value (0 = 30) held to 10..300 seconds.</summary>
        public int CountdownSeconds
        {
            get
            {
                int n = _settings.CountdownSeconds <= 0 ? DefaultCountdown : _settings.CountdownSeconds;
                return Math.Max(MinCountdown, Math.Min(MaxCountdown, n));
            }
        }

        public UpdateBranchStore BranchStore { get { return _branchStore; } }

        public string AbortMarkerPath { get { return DeployRoot == null ? null : DeployRoot + "/" + AbortMarkerName; } }

        public static string ComponentName(UpdateTarget target) { return target == UpdateTarget.Core ? "core" : "web"; }
        public string RepoPath { get { return ValidPath(string.IsNullOrWhiteSpace(_settings.RepoPath) ? _home + "/Repos/MUD" : _settings.RepoPath.Trim()); } }
        public string DeployRoot { get { return ValidPath(string.IsNullOrWhiteSpace(_settings.DeployRoot) ? _home + "/.local/share/mud" : _settings.DeployRoot.Trim()); } }
        public string WrapperScript { get { return RepoPath == null ? null : RepoPath + "/scripts/update-run.sh"; } }
        public string StatusPath { get { return DeployRoot == null ? null : DeployRoot + "/update-status.json"; } }
        public string LogDirectory { get { return DeployRoot == null ? null : DeployRoot + "/update-logs"; } }

        /// <summary>Enabled, the ref and paths pass validation, and both scripts exist. Anything else is "not configured".</summary>
        public bool IsConfigured()
        {
            if (!_settings.Enabled) { return false; }
            if (Ref == null || RepoPath == null || DeployRoot == null) { return false; }
            try { return File.Exists(WrapperScript) && File.Exists(RepoPath + "/scripts/deploy.sh"); }
            catch (Exception) { return false; }
        }

        /// <summary>The argv for the transient unit. Pure: configuration, the stamp and the fixed component only. No shell string, nothing from a request.</summary>
        public IReadOnlyList<string> BuildArgv(string stamp, UpdateTarget target)
        {
            return Argv(stamp, ComponentName(target), CountdownSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), null);
        }

        private IReadOnlyList<string> Argv(string stamp, string component, string countdown, string handOverOnly)
        {
            string unit = UnitPrefix + stamp;
            var argv = new List<string>
            {
                "systemd-run", "--user", "--collect", "--quiet",
                "--unit=" + unit,
                "--property=RuntimeMaxSec=3600",
                "--setenv=MUD_DEPLOY_ROOT=" + DeployRoot,
                WrapperScript, Ref, stamp, component, countdown
            };
            if (handOverOnly != null) { argv.Add(handOverOnly); }
            return argv;
        }

        /// <summary>The most modules one operation takes (deploy.sh accepts the same number).</summary>
        public const int MaxModulesPerOperation = 20;

        /// <summary>
        /// The component text of a module operation: <c>module:&lt;name&gt;</c> for one, <c>modules:&lt;a&gt;,&lt;b&gt;</c> for several (sorted, no duplicates). Null when the
        /// list is empty, too long or a name does not pass ^[a-z0-9_]{1,60}$: nothing from a request reaches a command line without passing here.
        /// </summary>
        public static string ModulesComponent(IEnumerable<string> names)
        {
            if (names == null) { return null; }
            List<string> sorted = names.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (sorted.Count == 0 || sorted.Count > MaxModulesPerOperation || sorted.Any(n => n == null || !ModuleDeployment.Name.IsMatch(n))) { return null; }
            return sorted.Count == 1 ? "module:" + sorted[0] : "modules:" + string.Join(",", sorted);
        }

        /// <summary>The argv of a module update. <paramref name="handOverOnly"/> names the modules whose deployed build is already the head's (only the hand-over is missing); "-" when none.</summary>
        public IReadOnlyList<string> BuildModulesArgv(string stamp, IEnumerable<string> names, IEnumerable<string> handOverOnly)
        {
            string component = ModulesComponent(names);
            if (component == null) { throw new ArgumentException("module names", nameof(names)); }
            List<string> skip = (handOverOnly ?? Enumerable.Empty<string>()).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (skip.Any(n => !ModuleDeployment.Name.IsMatch(n))) { throw new ArgumentException("module names", nameof(handOverOnly)); }
            return Argv(stamp, component, CountdownSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), skip.Count == 0 ? "-" : string.Join(",", skip));
        }

        public static string StampOf(DateTime utc) { return utc.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture); }

        // ------------------------------------------------------------------ status

        /// <summary>The status file as written by core or the wrapper; null when missing or not understood. A "running" state that is stale counts as failed.</summary>
        public UpdateStatusFile ReadStatus()
        {
            string path = StatusPath;
            if (path == null) { return null; }
            UpdateStatusFile status;
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length > 64 * 1024) { return null; }
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path)))
                {
                    status = Parse(doc.RootElement);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is InvalidOperationException) { return null; }
            if (status == null) { return null; }
            if (status.State == "running" && IsStale(status))
            {
                status.State = "failed";
                if (status.FinishedAt.Length == 0) { status.FinishedAt = _now().ToString("o"); }
                if (!status.Problems.Contains(DidNotFinishProblem)) { status.Problems.Add(DidNotFinishProblem); }
            }
            return status;
        }

        private bool IsStale(UpdateStatusFile status)
        {
            DateTime started;
            if (!DateTime.TryParse(status.StartedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out started)) { return true; }
            if (_now() - started > StaleAfter) { return true; }
            // A unit name that is not one of ours is never asked about; no name at all cannot be proven alive.
            if (status.Unit.Length == 0 || !status.Unit.StartsWith(UnitPrefix, StringComparison.Ordinal)) { return true; }
            bool active;
            try { active = _runner.UnitIsActive(status.Unit); } catch (Exception) { active = false; }
            return !active;
        }

        private static string Text(JsonElement root, string name)
        {
            JsonElement v;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out v) || v.ValueKind != JsonValueKind.String) { return string.Empty; }
            return Clean(v.GetString(), MaxFieldChars);
        }

        private static UpdateStatusFile Parse(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) { return null; }
            var s = new UpdateStatusFile
            {
                State = Text(root, "state"),
                Ref = Text(root, "ref"),
                StartedAt = Text(root, "startedAt"),
                FinishedAt = Text(root, "finishedAt"),
                FromRelease = Text(root, "fromRelease"),
                ToRelease = Text(root, "toRelease"),
                LogPath = Text(root, "logPath"),
                Unit = Text(root, "unit")
            };
            if (s.State != "running" && s.State != "ok" && s.State != "failed" && s.State != "up_to_date" && s.State != "cancelled" && s.State != "partial") { return null; }
            s.Component = Text(root, "component");
            s.Phase = Text(root, "phase");
            s.PhaseMessage = Text(root, "phaseMessage");
            s.TargetCommit = Text(root, "targetCommit");
            s.CountdownEndsAt = Text(root, "countdownEndsAt");
            s.ResultMessage = Text(root, "resultMessage");
            JsonElement seconds;
            if (root.TryGetProperty("countdownSeconds", out seconds) && seconds.ValueKind == JsonValueKind.Number && seconds.TryGetInt32(out int cs)) { s.CountdownSeconds = Math.Max(0, Math.Min(MaxCountdown, cs)); }
            JsonElement code;
            if (root.TryGetProperty("exitCode", out code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out int c)) { s.ExitCode = c; }
            JsonElement problems;
            if (root.TryGetProperty("problems", out problems) && problems.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement p in problems.EnumerateArray())
                {
                    if (s.Problems.Count >= MaxProblems) { break; }
                    if (p.ValueKind == JsonValueKind.String) { string t = Clean(p.GetString(), MaxFieldChars); if (t.Length > 0) { s.Problems.Add(t); } }
                }
            }
            return s;
        }

        private static string Clean(string text, int max)
        {
            if (text == null) { return string.Empty; }
            string t = Escape.Replace(text, " ").Trim();
            return t.Length > max ? t.Substring(0, max) : t;
        }

        /// <summary>The live release from current/RELEASE ("hermes <sha10>"): ref, sha and the folder name. Empty strings when unreadable.</summary>
        public void ReadLive(out string liveRef, out string liveSha, out string releaseDir)
        {
            liveRef = liveSha = releaseDir = string.Empty;
            string root = DeployRoot;
            if (root == null) { return; }
            try
            {
                string text = File.ReadAllText(root + "/current/RELEASE");
                string[] parts = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) { liveRef = Clean(parts[0], 100); liveSha = Clean(parts[1], 40); }
                string target = new DirectoryInfo(root + "/current").ResolveLinkTarget(true)?.Name;
                releaseDir = Clean(target ?? string.Empty, MaxFieldChars);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        /// <summary>The last 60 lines of the update log, capped in size and filtered. Only a plain file name inside update-logs/ is ever read.</summary>
        public List<string> ReadLogTail(UpdateStatusFile status)
        {
            var lines = new List<string>();
            string dir = LogDirectory;
            if (dir == null || status == null || status.LogPath.Length == 0) { return lines; }
            string name = Path.GetFileName(status.LogPath);
            if (!LogFileName.IsMatch(name)) { return lines; }
            try
            {
                string path = dir + "/" + name;
                var info = new FileInfo(path);
                if (!info.Exists) { return lines; }
                string text;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long start = Math.Max(0, fs.Length - ReadTailBytes);
                    fs.Seek(start, SeekOrigin.Begin);
                    var buffer = new byte[fs.Length - start];
                    int read = 0;
                    while (read < buffer.Length) { int n = fs.Read(buffer, read, buffer.Length - read); if (n <= 0) { break; } read += n; }
                    text = Encoding.UTF8.GetString(buffer, 0, read);
                    if (start > 0) { int nl = text.IndexOf('\n'); text = nl >= 0 ? text.Substring(nl + 1) : string.Empty; }
                }
                return FilterTail(text);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return lines; }
        }

        /// <summary>The last TailLines lines of the text, each cleaned and shortened, the whole within MaxTailChars (the newest lines win).</summary>
        public static List<string> FilterTail(string text)
        {
            string[] all = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var kept = new List<string>();
            int total = 0;
            for (int i = all.Length - 1; i >= 0 && kept.Count < TailLines; i--)
            {
                if (i == all.Length - 1 && all[i].Length == 0) { continue; }
                string line = FilterLine(all[i]);
                if (total + line.Length > MaxTailChars) { break; }
                total += line.Length + 1;
                kept.Add(line);
            }
            kept.Reverse();
            return kept;
        }

        /// <summary>
        /// Control and escape sequences are removed; a MongoDB URI, user:password@ in a URL, a name=value or name: value whose name mentions
        /// token, secret, password, api key, authorization, bearer, credential or mongo, and any other run of 32 or more letters, digits and
        /// _-+/= characters (token-looking text) is replaced by [hidden]. A full 40 character commit sha is kept. Lines are cut at 300 characters.
        /// </summary>
        public static string FilterLine(string line)
        {
            string t = Escape.Replace(line ?? string.Empty, " ");
            t = MongoUri.Replace(t, "[hidden]");
            t = UrlUserInfo.Replace(t, "[hidden]@");
            t = Assignment.Replace(t, m => m.Groups[1].Value + "=[hidden]");
            t = LongToken.Replace(t, m => FullSha.IsMatch(m.Value) ? m.Value : "[hidden]");
            return t.Length > MaxLineChars ? t.Substring(0, MaxLineChars) + "..." : t;
        }

        /// <summary>Everything the page shows. Never throws; the remote head is optional and empty on any failure.</summary>
        public UpdateReport Report(bool withRemote = true)
        {
            var report = new UpdateReport { Enabled = IsConfigured(), ConfiguredRef = Ref ?? string.Empty, Branch = Ref ?? string.Empty, BranchSource = BranchSource, CountdownSeconds = CountdownSeconds };
            if (!report.Enabled) { return report; }
            string liveRef, liveSha, release;
            ReadLive(out liveRef, out liveSha, out release);
            report.LiveRef = liveRef; report.LiveSha = liveSha; report.LiveRelease = release;
            report.Last = ReadStatus();
            report.Running = report.Last != null && report.Last.State == "running";
            report.LogTail = ReadLogTail(report.Last);
            if (report.Last != null && DeployRoot != null && report.Last.Unit.StartsWith(UnitPrefix, StringComparison.Ordinal) && ModuleUpdateDriver.NamesOf(report.Last.Component).Count > 0)
            {
                report.Modules = ModuleUpdateFiles.Read(DeployRoot, report.Last.Unit);
            }
            if (withRemote)
            {
                try
                {
                    string head = _runner.RemoteHead(RepoPath, Ref);
                    if (head != null && FullSha.IsMatch(head.Trim())) { report.RemoteHead = head.Trim(); }
                }
                catch (Exception) { }
            }
            return report;
        }

        // ------------------------------------------------------------------ starting

        /// <summary>
        /// Step 1 (before the audit): not configured, already running, or started less than two minutes ago are refused here. On Started the caller
        /// owns the reservation and MUST call Launch or Release.
        /// </summary>
        public StartUpdateResult Reserve()
        {
            if (!IsConfigured()) { return StartUpdateResult.NotConfigured; }
            lock (_gate)
            {
                DateTime now = _now();
                if (_reserved) { return StartUpdateResult.AlreadyRunning; }
                UpdateStatusFile last = ReadStatus();
                if (last != null && last.State == "running") { return StartUpdateResult.AlreadyRunning; }
                DateTime started;
                bool fileRecent = last != null && DateTime.TryParse(last.StartedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out started) && now - started < MinimumGap && now >= started;
                if (fileRecent || (_reservedAt.HasValue && now - _reservedAt.Value < MinimumGap && now >= _reservedAt.Value)) { return StartUpdateResult.RateLimited; }
                _reserved = true;
                return StartUpdateResult.Started;
            }
        }

        /// <summary>The audit could not be written (or the call stopped): give the reservation back; nothing was started.</summary>
        public void Release()
        {
            lock (_gate) { _reserved = false; }
        }

        /// <summary>Step 2 (after the audit row is written): records "running", then starts the unit. False when it could not be started (the status then says failed).</summary>
        public bool Launch(UpdateTarget target)
        {
            return LaunchComponent(ComponentName(target), stamp => BuildArgv(stamp, target));
        }

        /// <summary>Step 2 for a module update (after the audit row): starts update-run.sh for the named modules. Same reservation, status file and unit as <see cref="Launch(UpdateTarget)"/>.</summary>
        public bool LaunchModules(IReadOnlyList<string> names, IReadOnlyList<string> handOverOnly)
        {
            string component = ModulesComponent(names);
            if (component == null) { Release(); return false; }
            return LaunchComponent(component, stamp => BuildModulesArgv(stamp, names, handOverOnly));
        }

        private bool LaunchComponent(string component, Func<string, IReadOnlyList<string>> argvFor)
        {
            lock (_gate)
            {
                try
                {
                    DateTime now = _now();
                    string stamp = StampOf(now);
                    string unit = UnitPrefix + stamp;
                    WriteStatus(new UpdateStatusFile { State = "running", Ref = Ref, StartedAt = now.ToString("o"), Unit = unit, LogPath = LogDirectory + "/" + stamp + ".log", Component = component, Phase = "check", PhaseMessage = "checking the branch..." });
                    _reservedAt = now;
                    if (_runner.Launch(argvFor(stamp))) { return true; }
                    WriteStatus(new UpdateStatusFile { State = "failed", Ref = Ref, StartedAt = now.ToString("o"), FinishedAt = _now().ToString("o"), Unit = unit, Component = component, Problems = new List<string> { LaunchFailedMessage } });
                    _log("Update: the transient unit could not be started.");
                    return false;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
                {
                    _log("Update: launch failed (" + ex.GetType().Name + ").");
                    return false;
                }
                finally { _reserved = false; }
            }
        }

        /// <summary>True while an operation runs (the status file says so and its unit lives) or one is being started or a setting is being changed.</summary>
        public bool IsBusy()
        {
            lock (_gate)
            {
                if (_reserved) { return true; }
                UpdateStatusFile last = ReadStatus();
                return last != null && last.State == "running";
            }
        }

        /// <summary>Takes the one-operation lock for a setting change (no rate limit). False when an operation runs or another change is under way.</summary>
        public bool TryHold()
        {
            lock (_gate)
            {
                if (_reserved) { return false; }
                UpdateStatusFile last = ReadStatus();
                if (last != null && last.State == "running") { return false; }
                _reserved = true;
                return true;
            }
        }

        /// <summary>The countdown as the wrapper recorded it; null when there is no readable status.</summary>
        public CountdownView ReadCountdown()
        {
            UpdateStatusFile s = ReadStatus();
            if (s == null) { return null; }
            var view = new CountdownView { State = s.State, Phase = s.Phase, StartedAt = s.StartedAt, Seconds = s.CountdownSeconds };
            DateTime ends;
            if (s.CountdownEndsAt.Length > 0 && DateTime.TryParse(s.CountdownEndsAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out ends)) { view.EndsAtUtc = ends; }
            return view;
        }

        /// <summary>Whether a restart countdown runs that can still be aborted (at least AbortCutoff left).</summary>
        public bool CanAbort()
        {
            CountdownView v = ReadCountdown();
            return v != null && v.State == "running" && v.Phase == "countdown" && v.EndsAtUtc.HasValue && v.EndsAtUtc.Value - _now() > AbortCutoff;
        }

        /// <summary>Step 1 of an abort (before the audit): is there a countdown to cancel and is there time.</summary>
        public AbortResult CheckAbort()
        {
            CountdownView v = ReadCountdown();
            if (v == null || v.State != "running" || v.Phase != "countdown" || !v.EndsAtUtc.HasValue) { return AbortResult.NothingToAbort; }
            return v.EndsAtUtc.Value - _now() > AbortCutoff ? AbortResult.Recorded : AbortResult.TooLate;
        }

        /// <summary>Step 2 (after the audit): writes the marker the wrapper looks for during the countdown. It names the unit of the running operation, so a leftover marker never cancels a later one.</summary>
        public bool WriteAbortMarker()
        {
            try
            {
                UpdateStatusFile s = ReadStatus();
                string path = AbortMarkerPath;
                if (s == null || path == null || s.Unit.Length == 0) { return false; }
                Directory.CreateDirectory(DeployRoot);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, s.Unit + "\n", new UTF8Encoding(false));
                try { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch (PlatformNotSupportedException) { }
                File.Move(tmp, path, true);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        private void WriteStatus(UpdateStatusFile s)
        {
            string root = DeployRoot;
            Directory.CreateDirectory(root);
            string path = StatusPath;
            string tmp = path + ".tmp";
            string json = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["state"] = s.State, ["ref"] = s.Ref, ["startedAt"] = s.StartedAt, ["finishedAt"] = s.FinishedAt,
                ["fromRelease"] = s.FromRelease, ["toRelease"] = s.ToRelease, ["exitCode"] = s.ExitCode < 0 ? (object)null : s.ExitCode,
                ["logPath"] = s.LogPath, ["unit"] = s.Unit, ["problems"] = s.Problems,
                ["component"] = s.Component, ["phase"] = s.Phase, ["phaseMessage"] = s.PhaseMessage, ["targetCommit"] = s.TargetCommit,
                ["countdownEndsAt"] = s.CountdownEndsAt, ["countdownSeconds"] = s.CountdownSeconds, ["resultMessage"] = s.ResultMessage
            });
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            try { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch (PlatformNotSupportedException) { }
            File.Move(tmp, path, true);
        }
    }

    /// <summary>The real host seam: systemd-run, systemctl --user and git, all by argv (never a shell), with a short timeout.</summary>
    public sealed class SystemUpdateRunner : IUpdateRunner
    {
        private static ProcessStartInfo Start(string file, IEnumerable<string> args)
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true };
            foreach (string a in args) { psi.ArgumentList.Add(a); }
            // XDG_RUNTIME_DIR (and so the user bus) is inherited from the unit core runs in; verified in specs/DEPLOYMENT.md.
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            return psi;
        }

        private static bool Run(ProcessStartInfo psi, TimeSpan timeout, out string output)
        {
            output = string.Empty;
            using (Process p = Process.Start(psi))
            {
                p.StandardInput.Close();
                var outTask = p.StandardOutput.ReadToEndAsync();
                p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit((int)timeout.TotalMilliseconds))
                {
                    try { p.Kill(true); } catch (Exception) { }
                    return false;
                }
                output = outTask.Wait(1000) ? outTask.Result : string.Empty;
                return p.ExitCode == 0;
            }
        }

        public bool Launch(IReadOnlyList<string> argv)
        {
            if (argv == null || argv.Count == 0) { return false; }
            string ignored;
            return Run(Start(argv[0], argv.Skip(1)), TimeSpan.FromSeconds(15), out ignored);
        }

        public bool UnitIsActive(string unit)
        {
            string output;
            Run(Start("systemctl", new[] { "--user", "is-active", unit + ".service" }), TimeSpan.FromSeconds(5), out output);
            string state = output.Trim();
            return state == "active" || state == "activating";
        }

        public string RemoteHead(string repoPath, string gitRef)
        {
            string output;
            if (!Run(Start("git", new[] { "-C", repoPath, "ls-remote", "origin", gitRef }), TimeSpan.FromSeconds(5), out output)) { return null; }
            string first = output.Split('\n').FirstOrDefault(l => l.Length > 0);
            if (first == null) { return null; }
            string sha = first.Split('\t', ' ')[0];
            return sha;
        }
    }
}
