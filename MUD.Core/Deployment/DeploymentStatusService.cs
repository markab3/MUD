using System;
using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Deployment
{
    public static class DeployState
    {
        public const string UpToDate = "up_to_date";
        public const string OutOfDate = "out_of_date";
        public const string DeployedNotRunning = "deployed_not_running";
        public const string NotDeployed = "not_deployed";
        public const string Orphan = "orphan";
        public const string Unknown = "unknown";
    }

    public sealed class ComponentStatus
    {
        public string Name = string.Empty;          // core, web, telnet, or the module's name
        public string Kind = string.Empty;          // core | web | telnet | module
        public string State = DeployState.Unknown;
        public RunningEntry Running;                // null: no running record (or its process is gone, see Running.Alive)
        public ManifestEntry Deployed;              // null: not in the manifest of `current`
        public string DeployedBranch = string.Empty;
        public string DeployedRelease = string.Empty;
        public string HeadCommit = string.Empty;    // the branch head (same for every component)
        public string HeadSourceTree = string.Empty;
        public int CommitsBehind = -1;              // commits between the deployed commit and the head; -1 unknown
        public List<string> ChangedAreas = new List<string>();
        /// <summary>Informational: some commit behind changed a path this component is built from (even when its source tree is equal, which cannot happen).</summary>
        public bool TouchesOwnPaths;
    }

    public sealed class DeploymentStatus
    {
        public string Branch = string.Empty;
        public string CurrentRelease = string.Empty;
        public string HeadCommit = string.Empty;
        public string HeadSubject = string.Empty;
        public string BranchSource = string.Empty;
        public string FetchedAt = string.Empty;
        public string Error = string.Empty;
        public List<ComponentStatus> Components = new List<ComponentStatus>();
        public List<OperationEntry> Operations = new List<OperationEntry>();
    }

    /// <summary>
    /// Puts the three records side by side per component: what RUNS (running/*.json), what is DEPLOYED (the manifest of `current`) and what the
    /// branch HEAD holds (the repository inspector), and derives one state from them. Read-only: nothing here writes, fetches on a request thread
    /// more than the first time, or takes input from a request.
    /// </summary>
    public sealed class DeploymentStatusService
    {
        public static readonly TimeSpan RefreshAfter = TimeSpan.FromSeconds(60);

        private readonly IRepoInspector _inspector;
        private readonly string _deployRoot;
        private readonly Func<int, bool> _pidAlive;
        private Func<string> _branchSource;

        public DeploymentStatusService(IRepoInspector inspector, string deployRoot, Func<int, bool> pidAlive = null)
        {
            _inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
            _deployRoot = deployRoot;
            _pidAlive = pidAlive;
        }

        /// <summary>Where the effective branch comes from ("config default" / "set on the website"), shown with the branch.</summary>
        public DeploymentStatusService WithBranchSource(Func<string> branchSource) { _branchSource = branchSource; return this; }

        public DeploymentStatus Get()
        {
            RepoSnapshot head = _inspector.LastAttemptUtc == null ? _inspector.Refresh() : _inspector.RefreshIfStaleInBackground(RefreshAfter);
            return Build(head, ReleaseManifest.ReadCurrent(_deployRoot), RunningRecords.ReadAll(_deployRoot, _pidAlive), OperationsRecord.Read(_deployRoot));
        }

        /// <summary>The pure part: no files, no git beyond ChangesSince on the inspector.</summary>
        public DeploymentStatus Build(RepoSnapshot head, ReleaseManifest deployed, Dictionary<string, RunningEntry> running, List<OperationEntry> operations)
        {
            var status = new DeploymentStatus
            {
                Branch = head.Branch,
                CurrentRelease = deployed == null ? string.Empty : deployed.Release,
                HeadCommit = head.HeadCommit,
                HeadSubject = head.HeadSubject,
                BranchSource = _branchSource == null ? string.Empty : _branchSource(),
                FetchedAt = head.FetchedAtUtc.HasValue ? head.FetchedAtUtc.Value.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) : string.Empty,
                Error = head.Error,
                Operations = operations ?? new List<OperationEntry>()
            };
            running = running ?? new Dictionary<string, RunningEntry>();

            foreach (string name in new[] { "core", "web", "telnet" })
            {
                ManifestEntry entry = null;
                if (deployed != null) { deployed.Components.TryGetValue(name, out entry); }
                running.TryGetValue(name, out RunningEntry run);
                string headTree = head.ComponentTrees.TryGetValue(name, out string t) ? t : string.Empty;
                status.Components.Add(Make(name, name, entry, deployed, run, head, headTree, inRepo: true, compareByTree: name == "telnet", spec: name));
            }

            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (RepoModule m in head.Modules) { names.Add(m.Name); }
            if (deployed != null) { foreach (string n in deployed.Modules.Keys) { names.Add(n); } }
            foreach (string key in running.Keys) { if (key.StartsWith("modules/", StringComparison.Ordinal)) { names.Add(key.Substring("modules/".Length)); } }
            foreach (string name in names)
            {
                RepoModule repoModule = head.Modules.FirstOrDefault(m => m.Name == name);
                ManifestEntry entry = null;
                if (deployed != null) { deployed.Modules.TryGetValue(name, out entry); }
                running.TryGetValue("modules/" + name, out RunningEntry run);
                // The orphan test needs the repo's answer; with no data at all the state is unknown, not orphan.
                bool inRepo = repoModule != null || !head.HasData;
                status.Components.Add(Make(name, "module", entry, deployed, run, head, repoModule == null ? string.Empty : repoModule.SourceTree, inRepo, compareByTree: true,
                    spec: repoModule == null ? null : "module:" + repoModule.ProjectDir));
            }
            return status;
        }

        private ComponentStatus Make(string name, string kind, ManifestEntry entry, ReleaseManifest manifest, RunningEntry run, RepoSnapshot head, string headTree, bool inRepo, bool compareByTree, string spec)
        {
            var c = new ComponentStatus
            {
                Name = name, Kind = kind, Deployed = entry, Running = run,
                DeployedBranch = entry == null || manifest == null ? string.Empty : manifest.Branch,
                DeployedRelease = entry == null || manifest == null ? string.Empty : manifest.Release,
                HeadCommit = head.HeadCommit, HeadSourceTree = headTree
            };

            if (entry != null && entry.Commit.Length > 0 && head.HasData)
            {
                RepoChanges changes = _inspector.ChangesSince(entry.Commit);
                if (changes.Known)
                {
                    c.CommitsBehind = changes.Commits;
                    c.ChangedAreas = changes.Areas;
                    if (spec != null) { c.TouchesOwnPaths = changes.Areas.Any(a => SourceTreeRules.Includes(spec, a)); }
                }
            }

            if (!head.HasData && entry == null && run == null) { c.State = DeployState.Unknown; return c; }
            if (head.HasData && !inRepo) { c.State = DeployState.Orphan; return c; }
            if (entry == null) { c.State = head.HasData ? DeployState.NotDeployed : DeployState.Unknown; return c; }

            // Running differs from deployed: the world still runs the older build until the process is restarted.
            if (run != null && run.Alive && run.Commit.Length > 0 && !SameCommit(run.Commit, entry.Commit)) { c.State = DeployState.DeployedNotRunning; return c; }
            if (!head.HasData) { c.State = DeployState.Unknown; return c; }

            bool same = compareByTree
                ? entry.SourceTree.Length > 0 && entry.SourceTree == headTree
                : SameCommit(entry.Commit, head.HeadCommit);
            c.State = same ? DeployState.UpToDate : DeployState.OutOfDate;
            return c;
        }

        /// <summary>Equal full shas, or one is the abbreviation (at least 7 hex) of the other (releases made by the old script only know the short sha).</summary>
        public static bool SameCommit(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) { return false; }
            string shorter = a.Length <= b.Length ? a : b, longer = a.Length <= b.Length ? b : a;
            return shorter.Length >= 7 && longer.StartsWith(shorter, StringComparison.Ordinal);
        }
    }
}
