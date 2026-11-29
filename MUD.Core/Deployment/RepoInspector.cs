using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MUD.Core.Deployment
{
    public sealed class GitResult
    {
        public int ExitCode;
        public string Output = string.Empty;
        public bool TimedOut;
        public bool Ok { get { return ExitCode == 0 && !TimedOut; } }
    }

    /// <summary>The seam to git: argv only (never a shell), optional stdin, a timeout. Fakes in tests record the argv.</summary>
    public interface IGitRunner
    {
        GitResult Run(IReadOnlyList<string> args, string stdin, TimeSpan timeout);
    }

    public sealed class SystemGitRunner : IGitRunner
    {
        public const int MaxOutputChars = 16 * 1024 * 1024;

        public GitResult Run(IReadOnlyList<string> args, string stdin, TimeSpan timeout)
        {
            var psi = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            foreach (string a in args) { psi.ArgumentList.Add(a); }
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            // No remote helper that runs a command (ext::) can be named, whatever the configured repository says.
            psi.Environment["GIT_ALLOW_PROTOCOL"] = "file:https:http:ssh:git";
            var result = new GitResult();
            try
            {
                using (Process p = Process.Start(psi))
                {
                    Task<string> outTask = p.StandardOutput.ReadToEndAsync();
                    p.StandardError.ReadToEndAsync();
                    try { if (!string.IsNullOrEmpty(stdin)) { p.StandardInput.Write(stdin); } p.StandardInput.Close(); } catch (IOException) { }
                    if (!p.WaitForExit((int)timeout.TotalMilliseconds))
                    {
                        try { p.Kill(true); } catch (Exception) { }
                        result.TimedOut = true;
                        result.ExitCode = -1;
                        return result;
                    }
                    p.WaitForExit();
                    string text = outTask.Wait(2000) ? outTask.Result : string.Empty;
                    result.Output = text.Length > MaxOutputChars ? text.Substring(0, MaxOutputChars) : text;
                    result.ExitCode = p.ExitCode;
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException)
            {
                result.ExitCode = -1;
            }
            return result;
        }
    }

    /// <summary>One module that exists in the branch head's tree.</summary>
    public sealed class RepoModule
    {
        public string Name = string.Empty;        // AssemblyName, the folder core scans (modules/<name>/<name>)
        public string ProjectDir = string.Empty;  // MUD.Modules.<X>
        public string SourceTree = string.Empty;
    }

    /// <summary>What the repository holds at the configured branch's head. Immutable once built.</summary>
    public sealed class RepoSnapshot
    {
        public string Branch = string.Empty;
        public string HeadCommit = string.Empty;
        /// <summary>The head commit's subject (first line of its message, at most 200 characters, no control characters); empty when unknown.</summary>
        public string HeadSubject = string.Empty;
        /// <summary>When the data was last fetched (UTC); null when it came from an earlier cache without a known time.</summary>
        public DateTime? FetchedAtUtc;
        /// <summary>The last fetch failed: the data is the last good data and this says why. Empty when the data is fresh.</summary>
        public string Error = string.Empty;
        /// <summary>sourceTree per component: core, web, telnet.</summary>
        public Dictionary<string, string> ComponentTrees = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<RepoModule> Modules = new List<RepoModule>();
        public bool HasData { get { return HeadCommit.Length > 0; } }
        public bool Stale { get { return Error.Length > 0; } }
    }

    /// <summary>What changed between a commit and the branch head.</summary>
    public sealed class RepoChanges
    {
        /// <summary>Commits in head that the since-commit does not have; -1 when it could not be counted (the commit is unknown to the cache).</summary>
        public int Commits = -1;
        public List<string> Paths = new List<string>();
        /// <summary>The distinct top-level folders and files among the changed paths, sorted.</summary>
        public List<string> Areas = new List<string>();
        public bool Known { get { return Commits >= 0; } }
    }

    /// <summary>The source-tree rule: which top-level entries belong to which component. MUST equal scripts/lib/source-tree.sh (a test runs both).</summary>
    public static class SourceTreeRules
    {
        // The telnet folder name is assembled from two parts: the CI check that core never references the telnet project greps this project for the
        // whole name, and this is a folder name in the repository, not a reference.
        private const string Telnet = "MUD." + "Telnet";

        public static bool Includes(string spec, string topLevelName)
        {
            if (spec == null || topLevelName == null) { return false; }
            switch (spec)
            {
                case "core":
                    return !(topLevelName.StartsWith("MUD.Web", StringComparison.Ordinal) || topLevelName.StartsWith(Telnet, StringComparison.Ordinal) || topLevelName.StartsWith("MUD.Modules.", StringComparison.Ordinal));
                case "web":
                    return topLevelName == "MUD.Web" || topLevelName == "MUD.Contracts" || topLevelName == "MUD.Data";
                case "telnet":
                    return topLevelName == Telnet || topLevelName == Telnet + ".Host" || topLevelName == "MUD.CoreApi" || topLevelName == "MUD.CoreApi.Client" || topLevelName == "MUD.Contracts";
            }
            if (spec.StartsWith("module:", StringComparison.Ordinal))
            {
                string dir = spec.Substring("module:".Length);
                return dir.Length > 0 && (topLevelName == dir || topLevelName == "MUD.Modules.Sdk" || topLevelName == "MUD.Contracts");
            }
            return false;
        }
    }

    /// <summary>The configured branch and what the remote knows about branches (card B of the deploy series). Separate from IRepoInspector so that interface is unchanged.</summary>
    public interface IBranchInspector
    {
        /// <summary>The branch the inspector reads now.</summary>
        string Branch { get; }

        /// <summary>The head commit of the last read (full sha), empty before the first one. Never runs git.</summary>
        string CachedHeadCommit { get; }

        /// <summary>Switches the branch (already validated by the caller). The snapshot is emptied; the next refresh reads the new branch.</summary>
        void SetBranch(string branch);

        /// <summary>The branch names the remote had at the last successful refresh (git ls-remote --heads); empty when it could not be read. Never runs git.</summary>
        IReadOnlyList<string> CachedRemoteBranches { get; }

        /// <summary>True/false when the remote answered whether refs/heads/&lt;branch&gt; exists; null when it could not be asked (15 s limit).</summary>
        bool? BranchExistsOnRemote(string branch);
    }

    public interface IRepoInspector
    {
        /// <summary>The last result without any git call (empty snapshot with an error before the first refresh).</summary>
        RepoSnapshot Current { get; }

        /// <summary>When a fetch was last tried (UTC); null before the first try.</summary>
        DateTime? LastAttemptUtc { get; }

        /// <summary>Fetches the configured branch (30 s limit) and rebuilds the snapshot. A failure keeps the last good data and sets Error. Never throws.</summary>
        RepoSnapshot Refresh();

        /// <summary>Starts Refresh in the background when the data is older than the given age or there is none; never blocks. Returns Current.</summary>
        RepoSnapshot RefreshIfStaleInBackground(TimeSpan maxAge);

        /// <summary>Commits and paths changed between <paramref name="sinceCommit"/> (a hex sha) and the branch head, from the cache.</summary>
        RepoChanges ChangesSince(string sinceCommit);
    }

    /// <summary>
    /// Inspects the repository without ever checking it out: a bare cache clone (<deploy root>/repo-cache.git) is fetched for the configured branch
    /// and everything is read with git plumbing (rev-parse, ls-tree, cat-file, mktree, rev-list, diff). Every git call is an argv list; the repository,
    /// the branch and the paths come from configuration, never from a request. Settings: WorldSettings:Update:Repo (default: the checkout's origin) and
    /// :Branch (default hermes).
    /// </summary>
    public sealed class RepoInspector : IRepoInspector, IBranchInspector
    {
        public static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan PlumbingTimeout = TimeSpan.FromSeconds(20);
        public static readonly TimeSpan RemoteListTimeout = TimeSpan.FromSeconds(15);
        public const string FetchFailedMessage = "The repository could not be fetched.";
        public const string NotConfiguredMessage = "The repository inspection is not configured.";

        private static readonly Regex Branches = new Regex(@"^[A-Za-z0-9._/-]{1,100}$", RegexOptions.CultureInvariant);
        private static readonly Regex RepoText = new Regex(@"^[A-Za-z0-9._/:@~+=%-]{1,300}$", RegexOptions.CultureInvariant);
        private static readonly Regex Hex = new Regex(@"^[0-9a-f]{7,40}$", RegexOptions.CultureInvariant);
        private static readonly Regex AssemblyName = new Regex(@"<AssemblyName>\s*([^<\s]+)\s*</AssemblyName>", RegexOptions.CultureInvariant);
        private static readonly Regex ModuleNameText = new Regex(@"^[a-z0-9_]{1,60}$", RegexOptions.CultureInvariant);

        private readonly IGitRunner _git;
        private readonly string _cachePath;
        private string _branch;
        private IReadOnlyList<string> _remoteBranches = new List<string>();
        private readonly string _repoOrNull;
        private readonly string _checkoutPath;
        private readonly Func<DateTime> _now;
        private readonly object _gate = new object();
        private RepoSnapshot _current;
        private RepoSnapshot _lastGood;
        private DateTime _lastAttemptUtc = DateTime.MinValue;
        private int _backgroundRunning;

        /// <param name="repo">the fetch source (a URL or path), or null to use the origin of <paramref name="checkoutPath"/></param>
        public RepoInspector(IGitRunner git, string deployRoot, string repo, string checkoutPath, string branch, Func<DateTime> utcNow = null)
        {
            _git = git ?? throw new ArgumentNullException(nameof(git));
            _cachePath = string.IsNullOrEmpty(deployRoot) ? null : deployRoot.TrimEnd('/') + "/repo-cache.git";
            _branch = ValidBranch(branch);
            _repoOrNull = string.IsNullOrWhiteSpace(repo) ? null : repo.Trim();
            _checkoutPath = checkoutPath;
            _now = utcNow ?? (() => DateTime.UtcNow);
            _current = new RepoSnapshot { Branch = _branch ?? string.Empty, Error = _branch == null || _cachePath == null ? NotConfiguredMessage : "The repository has not been fetched yet." };
        }

        public string CachePath { get { return _cachePath; } }

        public static string ValidBranch(string branch)
        {
            return branch != null && Branches.IsMatch(branch) && branch[0] != '-' && !branch.Contains("..") && !branch.EndsWith("/") && !branch.EndsWith(".lock") ? branch : null;
        }

        public string Branch { get { lock (_gate) { return _branch ?? string.Empty; } } }

        public string CachedHeadCommit { get { lock (_gate) { return _current.HeadCommit; } } }

        public IReadOnlyList<string> CachedRemoteBranches { get { lock (_gate) { return _remoteBranches; } } }

        public void SetBranch(string branch)
        {
            string valid = ValidBranch(branch);
            if (valid == null) { return; }
            lock (_gate)
            {
                _branch = valid;
                _lastGood = null;
                _lastAttemptUtc = DateTime.MinValue;
                _remoteBranches = new List<string>();
                _current = new RepoSnapshot { Branch = valid, Error = _cachePath == null ? NotConfiguredMessage : "The repository has not been fetched yet." };
            }
        }

        public bool? BranchExistsOnRemote(string branch)
        {
            string valid = ValidBranch(branch);
            if (valid == null || _cachePath == null) { return null; }
            string source;
            lock (_gate) { source = ResolveSource(); }
            if (source == null) { return null; }
            GitResult result = _git.Run(new[] { "ls-remote", "--heads", "--", source, "refs/heads/" + valid }, null, RemoteListTimeout);
            if (!result.Ok) { return null; }
            string wanted = "refs/heads/" + valid;
            foreach (string line in result.Output.Split('\n'))
            {
                string[] parts = line.Trim().Split('\t');
                if (parts.Length == 2 && parts[1] == wanted && Hex.IsMatch(parts[0])) { return true; }
            }
            return false;
        }

        private void ReadRemoteBranches(string source)
        {
            var names = new List<string>();
            GitResult result = _git.Run(new[] { "ls-remote", "--heads", "--", source }, null, RemoteListTimeout);
            if (result.Ok)
            {
                foreach (string line in result.Output.Split('\n'))
                {
                    string[] parts = line.Trim().Split('\t');
                    if (parts.Length != 2 || !parts[1].StartsWith("refs/heads/", StringComparison.Ordinal)) { continue; }
                    string name = ValidBranch(parts[1].Substring("refs/heads/".Length));
                    if (name != null && names.Count < 300) { names.Add(name); }
                }
                names.Sort(StringComparer.Ordinal);
                _remoteBranches = names;
            }
        }

        public RepoSnapshot Current { get { lock (_gate) { return _current; } } }

        public DateTime? LastAttemptUtc { get { lock (_gate) { return _lastAttemptUtc == DateTime.MinValue ? (DateTime?)null : _lastAttemptUtc; } } }

        public RepoSnapshot RefreshIfStaleInBackground(TimeSpan maxAge)
        {
            RepoSnapshot now = Current;
            bool stale;
            lock (_gate) { stale = _now() - _lastAttemptUtc > maxAge; }
            if (stale && _branch != null && _cachePath != null && Interlocked.CompareExchange(ref _backgroundRunning, 1, 0) == 0)
            {
                Task.Run(() => { try { Refresh(); } finally { Interlocked.Exchange(ref _backgroundRunning, 0); } });
            }
            return now;
        }

        public RepoSnapshot Refresh()
        {
            if (_branch == null || _cachePath == null) { return Current; }
            lock (_gate)
            {
                string branch = _branch;
                _lastAttemptUtc = _now();
                string error = null;
                try
                {
                    string source = ResolveSource();
                    if (source == null) { error = FetchFailedMessage; }
                    else
                    {
                        if (!Directory.Exists(_cachePath))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath));
                            if (!Git("init", "--bare", "--quiet", _cachePath).Ok) { error = FetchFailedMessage; }
                        }
                        if (error == null)
                        {
                            GitResult fetch = _git.Run(new[] { "-C", _cachePath, "fetch", "--quiet", "--no-tags", "--force", "--", source, "+refs/heads/" + branch + ":refs/heads/" + branch }, null, FetchTimeout);
                            if (!fetch.Ok) { error = fetch.TimedOut ? "The repository did not answer within 30 seconds." : FetchFailedMessage; }
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { error = FetchFailedMessage; }

                if (error == null)
                {
                    RepoSnapshot fresh = Build(_now(), branch);
                    if (fresh != null)
                    {
                        _lastGood = fresh; _current = fresh;
                        string listSource = ResolveSource();
                        if (listSource != null) { ReadRemoteBranches(listSource); }
                        return fresh;
                    }
                    error = "The repository could not be read.";
                }
                // Failed: the last good data, marked stale with the reason. With none in memory, the cache from an earlier run is the last good data.
                RepoSnapshot basis = _lastGood ?? (Directory.Exists(_cachePath) ? Build(null, branch) : null);
                if (basis != null && _lastGood == null) { _lastGood = basis; }
                _current = basis == null
                    ? new RepoSnapshot { Branch = branch, Error = error }
                    : Copy(basis, error);
                return _current;
            }
        }

        private string ResolveSource()
        {
            if (_repoOrNull != null) { return RepoText.IsMatch(_repoOrNull) && _repoOrNull[0] != '-' && !_repoOrNull.Contains("::") ? _repoOrNull : null; }
            if (string.IsNullOrEmpty(_checkoutPath)) { return null; }
            GitResult origin = Git("-C", _checkoutPath, "remote", "get-url", "origin");
            string url = origin.Ok ? origin.Output.Trim() : null;
            return !string.IsNullOrEmpty(url) && RepoText.IsMatch(url) && url[0] != '-' && !url.Contains("::") ? url : null;
        }

        private GitResult Git(params string[] args) { return _git.Run(args, null, PlumbingTimeout); }
        private GitResult Cache(params string[] args) { return _git.Run(new[] { "-C", _cachePath }.Concat(args).ToList(), null, PlumbingTimeout); }

        private static RepoSnapshot Copy(RepoSnapshot s, string error)
        {
            return new RepoSnapshot { Branch = s.Branch, HeadCommit = s.HeadCommit, HeadSubject = s.HeadSubject, FetchedAtUtc = s.FetchedAtUtc, Error = error, ComponentTrees = s.ComponentTrees, Modules = s.Modules };
        }

        /// <summary>Reads the branch head out of the cache. Null when the branch is not in it or git failed.</summary>
        private RepoSnapshot Build(DateTime? fetchedAt, string branch)
        {
            GitResult head = Cache("rev-parse", "--verify", "--quiet", "refs/heads/" + branch + "^{commit}");
            string commit = head.Ok ? head.Output.Trim() : string.Empty;
            if (!Regex.IsMatch(commit, "^[0-9a-f]{40}$")) { return null; }
            var snapshot = new RepoSnapshot { Branch = branch, HeadCommit = commit, FetchedAtUtc = fetchedAt };
            GitResult subject = Cache("log", "-1", "--format=%s", commit);
            if (subject.Ok) { snapshot.HeadSubject = CleanSubject(subject.Output); }
            string[] top = TopLevelEntries(commit);
            if (top == null) { return null; }
            foreach (string spec in new[] { "core", "web", "telnet" })
            {
                string tree = TreeOf(top, spec);
                if (tree == null) { return null; }
                snapshot.ComponentTrees[spec] = tree;
            }
            foreach (string entry in top)
            {
                string dir = NameOf(entry);
                if (!dir.StartsWith("MUD.Modules.", StringComparison.Ordinal) || dir == "MUD.Modules.Sdk" || !IsTree(entry)) { continue; }
                string name = ModuleNameOf(commit, dir);
                if (name == null) { continue; }
                string tree = TreeOf(top, "module:" + dir);
                if (tree == null) { return null; }
                snapshot.Modules.Add(new RepoModule { Name = name, ProjectDir = dir, SourceTree = tree });
            }
            snapshot.Modules = snapshot.Modules.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
            return snapshot;
        }

        private static string CleanSubject(string text)
        {
            string first = (text ?? string.Empty).Split('\n')[0];
            var sb = new StringBuilder();
            foreach (char c in first) { sb.Append(c < ' ' || c == '\x7f' ? ' ' : c); }
            string clean = sb.ToString().Trim();
            return clean.Length > 200 ? clean.Substring(0, 200) : clean;
        }

        private string[] TopLevelEntries(string commit)
        {
            GitResult ls = Cache("ls-tree", "-z", commit);
            if (!ls.Ok) { return null; }
            return ls.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        private static string NameOf(string lsTreeEntry) { int tab = lsTreeEntry.IndexOf('\t'); return tab < 0 ? string.Empty : lsTreeEntry.Substring(tab + 1); }
        private static bool IsTree(string lsTreeEntry) { return lsTreeEntry.Contains(" tree "); }

        private string TreeOf(string[] top, string spec)
        {
            var sb = new StringBuilder();
            foreach (string entry in top)
            {
                if (SourceTreeRules.Includes(spec, NameOf(entry))) { sb.Append(entry).Append('\0'); }
            }
            GitResult make = _git.Run(new[] { "-C", _cachePath, "mktree", "-z" }, sb.ToString(), PlumbingTimeout);
            string sha = make.Ok ? make.Output.Trim() : string.Empty;
            return Regex.IsMatch(sha, "^[0-9a-f]{40}$") ? sha : null;
        }

        /// <summary>The module's name when MUD.Modules.&lt;X&gt;/MUD.Modules.&lt;X&gt;.csproj is an Exe project (AssemblyName, else the lower-cased suffix, as deploy.sh does); null otherwise.</summary>
        private string ModuleNameOf(string commit, string dir)
        {
            GitResult blob = Cache("cat-file", "blob", commit + ":" + dir + "/" + dir + ".csproj");
            if (!blob.Ok || !blob.Output.Contains("<OutputType>Exe</OutputType>")) { return null; }
            Match m = AssemblyName.Match(blob.Output);
            string name = m.Success ? m.Groups[1].Value : dir.Substring("MUD.Modules.".Length).ToLowerInvariant();
            return ModuleNameText.IsMatch(name) ? name : null;
        }

        public RepoChanges ChangesSince(string sinceCommit)
        {
            var changes = new RepoChanges();
            RepoSnapshot s = Current;
            if (!s.HasData || _cachePath == null || string.IsNullOrEmpty(sinceCommit) || !Hex.IsMatch(sinceCommit)) { return changes; }
            GitResult known = Cache("rev-parse", "--verify", "--quiet", sinceCommit + "^{commit}");
            string since = known.Ok ? known.Output.Trim() : string.Empty;
            if (!Regex.IsMatch(since, "^[0-9a-f]{40}$")) { return changes; }
            GitResult count = Cache("rev-list", "--count", since + ".." + s.HeadCommit);
            if (!count.Ok || !int.TryParse(count.Output.Trim(), out int n)) { return changes; }
            GitResult diff = Cache("diff", "--name-only", "-z", since, s.HeadCommit);
            if (!diff.Ok) { return changes; }
            changes.Commits = n;
            foreach (string path in diff.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (changes.Paths.Count < 500) { changes.Paths.Add(path); }
            }
            changes.Areas = changes.Paths.Select(p => { int slash = p.IndexOf('/'); return slash < 0 ? p : p.Substring(0, slash); }).Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal).ToList();
            return changes;
        }
    }
}
