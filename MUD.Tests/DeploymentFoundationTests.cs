using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.Deployment;
using MUD.Core.GameObjects;
using MUD.Core.Modules;
using MUD.Core.Repositories.Interfaces;
using Xunit;

namespace MUD.Tests
{
    // Card A of the deploy series: build stamp, running records, release manifest, operations record, repository inspector, derived states and the
    // read-only GetDeploymentStatus. Everything lives in temp directories; git runs only against repositories these tests build. Nothing touches
    // ~/.local/share/mud, systemd or the network.
    public abstract class DeployTempBase : IDisposable
    {
        public string Dir = Path.Combine(Path.GetTempPath(), "deploy-foundation-" + Guid.NewGuid().ToString("N"));
        public string Root { get { return Dir + "/mud"; } }
        protected DeployTempBase() { Directory.CreateDirectory(Root); }
        public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }

        protected static string RunGit(string repo, params string[] args)
        {
            var psi = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string a in new[] { "-C", repo, "-c", "user.email=t@t", "-c", "user.name=t", "-c", "commit.gpgsign=false" }.Concat(args)) { psi.ArgumentList.Add(a); }
            using (Process p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit();
                Assert.True(p.ExitCode == 0, "git " + string.Join(" ", args) + " failed");
                return o.Trim();
            }
        }

        protected void Put(string repo, string path, string text)
        {
            string full = Path.Combine(repo, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, text);
        }

        /// <summary>A repository shaped like the real one: core, web, telnet folders, the SDK, contracts and two module projects.</summary>
        protected string MakeRepo(string name = "origin")
        {
            string repo = Dir + "/" + name;
            Directory.CreateDirectory(repo);
            RunGit(repo, "init", "-q", "-b", "hermes");
            foreach (string d in new[] { "MUD.Main", "MUD.Core", "MUD.Web", "MUD.Telnet", "MUD.Telnet.Host", "MUD.CoreApi", "MUD.Data", "MUD.Contracts", "MUD.Modules.Sdk", "scripts" }) { Put(repo, d + "/file.txt", d + " v1\n"); }
            AddModule(repo, "Alpha", "alpha", "Exe");
            AddModule(repo, "Beta", null, "Exe");           // no AssemblyName: the lower-cased suffix
            AddModule(repo, "Helper", null, "Library");     // not an Exe: not a module
            Put(repo, "README.md", "readme\n");
            RunGit(repo, "add", "-A"); RunGit(repo, "commit", "-q", "-m", "init");
            return repo;
        }

        protected void AddModule(string repo, string suffix, string assemblyName, string outputType)
        {
            string dir = "MUD.Modules." + suffix;
            Put(repo, dir + "/" + dir + ".csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>" + outputType + "</OutputType>" + (assemblyName == null ? "" : "<AssemblyName>" + assemblyName + "</AssemblyName>") + "</PropertyGroup></Project>\n");
            Put(repo, dir + "/Module.cs", "// " + suffix + "\n");
        }

        protected string Commit(string repo, string message) { RunGit(repo, "add", "-A"); RunGit(repo, "commit", "-q", "-m", message); return RunGit(repo, "rev-parse", "HEAD"); }

        protected RepoInspector Inspector(string repo, IGitRunner git = null, Func<DateTime> now = null) =>
            new RepoInspector(git ?? new SystemGitRunner(), Root, repo, null, "hermes", now);
    }

    public class BuildStampTests
    {
        private const string Sha = "0123456789abcdef0123456789abcdef01234567";

        [Fact]
        public void Parse_ReadsBranchAndFullCommit()
        {
            BuildStamp s = BuildStamp.Parse("hermes+" + Sha);
            Assert.True(s.IsStamped);
            Assert.Equal("hermes", s.Branch);
            Assert.Equal(Sha, s.Commit);
        }

        [Fact]
        public void Parse_AcceptsABranchWithSlashes()
        {
            Assert.Equal("feature/x-1", BuildStamp.Parse("feature/x-1+" + Sha).Branch);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("1.0.0")]
        [InlineData("+0123456789abcdef0123456789abcdef01234567")]
        [InlineData("hermes+abc")]
        [InlineData("hermes+0123456789ABCDEF0123456789abcdef01234567")]
        [InlineData("he rmes+0123456789abcdef0123456789abcdef01234567")]
        [InlineData("hermes+0123456789abcdef0123456789abcdef01234567x")]
        [InlineData("1.0.0+0123456789abcdef0123456789abcdef01234567")]   // the SDK's own default in a developer build
        public void Parse_AnythingElseIsUnstamped(string text)
        {
            BuildStamp s = BuildStamp.Parse(text);
            Assert.False(s.IsStamped);
            Assert.Equal(string.Empty, s.Branch);
            Assert.Equal(string.Empty, s.Commit);
        }

        [Fact]
        public void Current_IsUnstampedInATestBuild() { Assert.False(BuildStamp.Of(typeof(BuildStampTests).Assembly).IsStamped); }

        [Fact]
        public void ModuleDescription_ReadsTheBuildEntry_AndIgnoresABadOne()
        {
            string problem;
            ModuleDescription good = ModuleDescription.Parse("{\"name\":\"a\",\"version\":\"1\",\"contract_version\":1,\"build\":{\"branch\":\"hermes\",\"commit\":\"" + Sha + "\"}}", out problem);
            Assert.Equal(Sha, good.Build.Commit);
            ModuleDescription bad = ModuleDescription.Parse("{\"name\":\"a\",\"version\":\"1\",\"contract_version\":1,\"build\":{\"branch\":\"hermes\",\"commit\":\"zz\"}}", out problem);
            Assert.False(bad.Build.IsStamped);
            ModuleDescription none = ModuleDescription.Parse("{\"name\":\"a\",\"version\":\"1\",\"contract_version\":1}", out problem);
            Assert.False(none.Build.IsStamped);
            ModuleDescription odd = ModuleDescription.Parse("{\"name\":\"a\",\"version\":\"1\",\"contract_version\":1,\"build\":\"x\"}", out problem);
            Assert.NotNull(odd);
            Assert.False(odd.Build.IsStamped);
        }
    }

    public class RunningRecordTests : DeployTempBase
    {
        [Fact]
        public void ReleaseOf_FindsTheFolderUnderReleases()
        {
            Assert.Equal("20261129-101500-abcdef0123", RunningRecord.ReleaseOf("/home/u/.local/share/mud/releases/20261129-101500-abcdef0123/web/"));
            Assert.Equal("20261129-101500-abcdef0123", RunningRecord.ReleaseOf("/x/releases/20261129-101500-abcdef0123/modules/desert/desert"));
            Assert.Equal(string.Empty, RunningRecord.ReleaseOf("/home/u/Repos/MUD/MUD.Main/bin/Debug/net8.0/"));
            Assert.Equal(string.Empty, RunningRecord.ReleaseOf(null));
        }

        [Theory]
        [InlineData("core", true)]
        [InlineData("web", true)]
        [InlineData("telnet", true)]
        [InlineData("modules/desert", true)]
        [InlineData("modules/../x", false)]
        [InlineData("modules/Desert", false)]
        [InlineData("../core", false)]
        [InlineData("other", false)]
        [InlineData("", false)]
        public void PathFor_AcceptsOnlyTheFixedNames(string component, bool ok)
        {
            Assert.Equal(ok, RunningRecord.PathFor(Root, component) != null);
        }

        [Fact]
        public void WriteSelf_WritesTheRecord_Mode600_WithStampReleaseAndPid()
        {
            var stamp = new BuildStamp("hermes", "0123456789abcdef0123456789abcdef01234567");
            var when = new DateTime(2026, 11, 29, 10, 15, 0, DateTimeKind.Utc);
            Assert.True(RunningRecord.WriteSelf("web", Root, "/h/releases/20261129-101500-abcdef0123/web/", stamp, 4242, when));
            string path = Root + "/running/web.json";
            Assert.True(File.Exists(path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            var record = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)).RootElement;
            Assert.Equal("hermes", record.GetProperty("branch").GetString());
            Assert.Equal(stamp.Commit, record.GetProperty("commit").GetString());
            Assert.Equal("20261129-101500-abcdef0123", record.GetProperty("release").GetString());
            Assert.Equal(4242, record.GetProperty("pid").GetInt32());
            Assert.Equal("2026-11-29T10:15:00Z", record.GetProperty("startedAt").GetString());
            Assert.False(File.Exists(path + ".tmp"));
        }

        [Fact]
        public void WriteSelf_NeverThrows_OnABadRootOrName()
        {
            File.WriteAllText(Dir + "/a-file", "x");
            Assert.False(RunningRecord.WriteSelf("web", Dir + "/a-file/sub", "/h/releases/r/", BuildStamp.Unstamped));
            Assert.False(RunningRecord.WriteSelf("../evil", Root, "/h/releases/r/", BuildStamp.Unstamped));
        }

        [Fact]
        public void RecordModule_UsesTheModulesOwnStamp_ElseTheManifestOfItsRelease()
        {
            string rel = "20261129-101500-abcdef0123";
            Directory.CreateDirectory(Root + "/releases/" + rel);
            File.WriteAllText(Root + "/releases/" + rel + "/manifest.json",
                "{\"schema\":1,\"branch\":\"hermes\",\"builtAt\":\"x\",\"components\":{},\"modules\":{\"alpha\":{\"commit\":\"" + new string('a', 40) + "\",\"sourceTree\":\"" + new string('b', 40) + "\"}}}");
            string exe = Root + "/releases/" + rel + "/modules/alpha/alpha";
            Assert.True(RunningRecords.RecordModule(Root, "alpha", exe, BuildStamp.Unstamped, 77));
            RunningEntry fromManifest = RunningRecords.ReadAll(Root, pid => true)["modules/alpha"];
            Assert.Equal(new string('a', 40), fromManifest.Commit);
            Assert.Equal(rel, fromManifest.Release);
            Assert.Equal(77, fromManifest.Pid);
            Assert.True(RunningRecords.RecordModule(Root, "alpha", exe, new BuildStamp("hermes", new string('c', 40)), 78));
            Assert.Equal(new string('c', 40), RunningRecords.ReadAll(Root, pid => true)["modules/alpha"].Commit);
            Assert.False(RunningRecords.RecordModule(Root, "../x", exe, BuildStamp.Unstamped, 1));
        }

        [Fact]
        public void ReadAll_SkipsBrokenFiles_AndReportsADeadProcess()
        {
            Directory.CreateDirectory(Root + "/running/modules");
            File.WriteAllText(Root + "/running/core.json", "{\"branch\":\"hermes\",\"commit\":\"" + new string('a', 40) + "\",\"release\":\"20261129-101500-abcdef0123\",\"pid\":5,\"startedAt\":\"t\"}");
            File.WriteAllText(Root + "/running/web.json", "not json");
            File.WriteAllText(Root + "/running/telnet.json", "{\"release\":\"../../etc\",\"pid\":6}");
            File.WriteAllText(Root + "/running/modules/Bad Name.json", "{}");
            var all = RunningRecords.ReadAll(Root, pid => pid == 5);
            Assert.True(all["core"].Alive);
            Assert.False(all.ContainsKey("web"));
            Assert.False(all["telnet"].Alive);
            Assert.Equal(string.Empty, all["telnet"].Release);   // not a release id: dropped, never used as a path
            Assert.Single(all.Keys.Where(k => k.StartsWith("modules/")).DefaultIfEmpty("none"), "none");
        }
    }

    public class ReleaseManifestTests : DeployTempBase
    {
        private string Release(string id) { Directory.CreateDirectory(Root + "/releases/" + id); return Root + "/releases/" + id; }

        [Fact]
        public void ReadFolder_ReadsSchema1()
        {
            string dir = Release("20261129-101500-abcdef0123");
            File.WriteAllText(dir + "/manifest.json", "{\"schema\":1,\"branch\":\"hermes\",\"builtAt\":\"2026-11-29T10:15:00Z\",\"built\":\"web\",\"components\":{\"core\":{\"commit\":\"" + new string('a', 40) + "\",\"sourceTree\":\"" + new string('b', 40) + "\"},\"evil\":{\"commit\":\"x\"}},\"modules\":{\"desert\":{\"commit\":\"" + new string('c', 40) + "\",\"sourceTree\":\"" + new string('d', 40) + "\"},\"Bad Name\":{\"commit\":\"x\"}}}");
            ReleaseManifest m = ReleaseManifest.ReadFolder(dir);
            Assert.False(m.Legacy);
            Assert.Equal("hermes", m.Branch);
            Assert.Equal("web", m.Built);
            Assert.Equal("20261129-101500-abcdef0123", m.Release);
            Assert.Equal(new string('a', 40), m.Components["core"].Commit);
            Assert.False(m.Components.ContainsKey("evil"));
            Assert.Single(m.Modules);
            Assert.Equal(new string('d', 40), m.Modules["desert"].SourceTree);
        }

        [Fact]
        public void ReadFolder_ARelease_FromTheOldScript_IsDescribedFromReleaseAndFolders()
        {
            string dir = Release("20261101-000000-aaaaaaaaaa");
            File.WriteAllText(dir + "/RELEASE", "hermes aaaaaaaaaa\n");
            File.WriteAllText(dir + "/MUD.Main.dll", "");
            Directory.CreateDirectory(dir + "/web"); Directory.CreateDirectory(dir + "/telnet"); Directory.CreateDirectory(dir + "/modules/desert");
            ReleaseManifest m = ReleaseManifest.ReadFolder(dir);
            Assert.True(m.Legacy);
            Assert.Equal("hermes", m.Branch);
            Assert.True(m.Components["core"].Legacy);
            Assert.Equal("aaaaaaaaaa", m.Components["web"].Commit);
            Assert.Equal(string.Empty, m.Components["core"].SourceTree);
            Assert.True(m.Modules.ContainsKey("desert"));
        }

        [Fact]
        public void ReadFolder_AnUnknownSchema_IsTreatedAsLegacy()
        {
            string dir = Release("20261101-000000-aaaaaaaaaa");
            File.WriteAllText(dir + "/manifest.json", "{\"schema\":2,\"components\":{\"core\":{\"commit\":\"" + new string('a', 40) + "\"}}}");
            File.WriteAllText(dir + "/RELEASE", "hermes aaaaaaaaaa\n");
            Assert.True(ReleaseManifest.ReadFolder(dir).Legacy);
        }

        [Fact]
        public void ReadCurrent_FollowsTheSymlink_AndIsNullWithout()
        {
            Assert.Null(ReleaseManifest.ReadCurrent(Root));
            string dir = Release("20261129-101500-abcdef0123");
            File.WriteAllText(dir + "/manifest.json", "{\"schema\":1,\"branch\":\"hermes\",\"components\":{},\"modules\":{}}");
            Directory.CreateSymbolicLink(Root + "/current", dir);
            Assert.Equal("20261129-101500-abcdef0123", ReleaseManifest.ReadCurrent(Root).Release);
        }

        [Theory]
        [InlineData("../etc")]
        [InlineData("20261129-101500-ABCDEF0123")]
        [InlineData("")]
        public void ReadRelease_RefusesANameThatIsNotAReleaseId(string name) { Assert.Null(ReleaseManifest.ReadRelease(Root, name)); }
    }

    public class OperationsRecordTests : DeployTempBase
    {
        [Fact]
        public void Read_ReturnsNewestFirst_DropsUnknownVocabulary_AndCapsAt20()
        {
            var items = new List<string>();
            for (int i = 0; i < 25; i++) { items.Add("{\"id\":\"op" + i + "\",\"component\":\"core\",\"kind\":\"build\",\"phase\":\"p\",\"state\":\"ok\",\"startedAt\":\"s\",\"finishedAt\":\"f\",\"fromCommit\":\"\",\"toCommit\":\"\",\"message\":\"m\",\"logPath\":\"\"}"); }
            items.Add("{\"id\":\"bad\",\"kind\":\"format-disk\",\"state\":\"ok\"}");
            items.Add("{\"id\":\"bad2\",\"kind\":\"build\",\"state\":\"exploded\"}");
            File.WriteAllText(Root + "/operations.json", "{\"schema\":1,\"operations\":[" + string.Join(",", items) + "]}");
            List<OperationEntry> ops = OperationsRecord.Read(Root);
            Assert.Equal(20, ops.Count);
            Assert.Equal("op24", ops[0].Id);
            Assert.DoesNotContain(ops, o => o.Id.StartsWith("bad"));
        }

        [Fact]
        public void Read_MissingOrBrokenFile_IsEmpty()
        {
            Assert.Empty(OperationsRecord.Read(Root));
            File.WriteAllText(Root + "/operations.json", "{{{");
            Assert.Empty(OperationsRecord.Read(Root));
            File.WriteAllText(Root + "/operations.json", "[1,2]");
            Assert.Empty(OperationsRecord.Read(Root));
        }
    }

    public class RepoInspectorTests : DeployTempBase
    {
        private class RecordingGit : IGitRunner
        {
            public List<List<string>> Calls = new List<List<string>>();
            public Func<IReadOnlyList<string>, GitResult> Script;
            public GitResult Run(IReadOnlyList<string> args, string stdin, TimeSpan timeout)
            {
                Calls.Add(args.ToList());
                return Script != null ? Script(args) : new GitResult { ExitCode = 1 };
            }
        }

        private class FailingFetch : IGitRunner
        {
            private readonly IGitRunner _real = new SystemGitRunner();
            public bool Fail; public bool Timeout; public List<TimeSpan> Timeouts = new List<TimeSpan>();
            public GitResult Run(IReadOnlyList<string> args, string stdin, TimeSpan timeout)
            {
                if (args.Contains("fetch")) { Timeouts.Add(timeout); if (Timeout) { return new GitResult { ExitCode = -1, TimedOut = true }; } if (Fail) { return new GitResult { ExitCode = 128 }; } }
                return _real.Run(args, stdin, timeout);
            }
        }

        [Fact]
        public void Refresh_ListsTheModulesThatExistAtTheBranchHead_FromTheTreeNotAFolder()
        {
            string repo = MakeRepo();
            RepoInspector inspector = Inspector(repo);
            RepoSnapshot s = inspector.Refresh();
            Assert.False(s.Stale);
            Assert.Equal(RunGit(repo, "rev-parse", "HEAD"), s.HeadCommit);
            Assert.Equal(new[] { "alpha", "beta" }, s.Modules.Select(m => m.Name).ToArray());     // AssemblyName; suffix lower-cased; the Library and the SDK are not modules
            Assert.Equal("MUD.Modules.Beta", s.Modules.Single(m => m.Name == "beta").ProjectDir);
            Assert.True(Directory.Exists(Root + "/repo-cache.git"));
            Assert.False(Directory.Exists(Root + "/repo-cache.git/MUD.Core"));                    // a bare cache: nothing is ever checked out
            Assert.False(Directory.Exists(Root + "/MUD.Main"));
        }

        [Fact]
        public void SourceTrees_FollowTheRule_CoreExcludesWebTelnetAndModules()
        {
            string repo = MakeRepo();
            RepoInspector inspector = Inspector(repo);
            RepoSnapshot a = inspector.Refresh();
            // A web-only, telnet-only and module-only change leaves core's tree alone; a core change leaves the others alone.
            Put(repo, "MUD.Web/file.txt", "web v2\n"); Put(repo, "MUD.Telnet/file.txt", "telnet v2\n"); Put(repo, "MUD.Modules.Alpha/Module.cs", "// changed\n");
            Commit(repo, "web, telnet, alpha");
            RepoSnapshot b = inspector.Refresh();
            Assert.Equal(a.ComponentTrees["core"], b.ComponentTrees["core"]);
            Assert.NotEqual(a.ComponentTrees["web"], b.ComponentTrees["web"]);
            Assert.NotEqual(a.ComponentTrees["telnet"], b.ComponentTrees["telnet"]);
            Assert.NotEqual(a.Modules.Single(m => m.Name == "alpha").SourceTree, b.Modules.Single(m => m.Name == "alpha").SourceTree);
            Assert.Equal(a.Modules.Single(m => m.Name == "beta").SourceTree, b.Modules.Single(m => m.Name == "beta").SourceTree);
            Put(repo, "MUD.Core/file.txt", "core v2\n"); Commit(repo, "core");
            RepoSnapshot c = inspector.Refresh();
            Assert.NotEqual(b.ComponentTrees["core"], c.ComponentTrees["core"]);
            Assert.Equal(b.ComponentTrees["web"], c.ComponentTrees["web"]);
            Assert.Equal(b.Modules.Single(m => m.Name == "alpha").SourceTree, c.Modules.Single(m => m.Name == "alpha").SourceTree);
            // The shared folders reach every module (and web and telnet where they are listed).
            Put(repo, "MUD.Contracts/file.txt", "contracts v2\n"); Commit(repo, "contracts");
            RepoSnapshot d = inspector.Refresh();
            Assert.NotEqual(c.Modules.Single(m => m.Name == "beta").SourceTree, d.Modules.Single(m => m.Name == "beta").SourceTree);
            Assert.NotEqual(c.ComponentTrees["web"], d.ComponentTrees["web"]);
            Put(repo, "MUD.Modules.Sdk/file.txt", "sdk v2\n"); Commit(repo, "sdk");
            RepoSnapshot e = inspector.Refresh();
            Assert.NotEqual(d.Modules.Single(m => m.Name == "alpha").SourceTree, e.Modules.Single(m => m.Name == "alpha").SourceTree);
            Assert.Equal(d.ComponentTrees["web"], e.ComponentTrees["web"]);
        }

        [Fact]
        public void Refresh_TheCSharpRuleAndTheBashRuleGiveTheSameTrees()
        {
            string repo = MakeRepo();
            RepoSnapshot s = Inspector(repo).Refresh();
            string lib = FindScript("scripts/lib/source-tree.sh");
            foreach (var pair in new Dictionary<string, string> { { "core", s.ComponentTrees["core"] }, { "web", s.ComponentTrees["web"] }, { "telnet", s.ComponentTrees["telnet"] },
                { "module:MUD.Modules.Alpha", s.Modules.Single(m => m.Name == "alpha").SourceTree }, { "module:MUD.Modules.Beta", s.Modules.Single(m => m.Name == "beta").SourceTree } })
            {
                var psi = new ProcessStartInfo("bash") { UseShellExecute = false, RedirectStandardOutput = true };
                psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(". \"$1\"; source_tree \"$2\" HEAD \"$3\""); psi.ArgumentList.Add("x"); psi.ArgumentList.Add(lib); psi.ArgumentList.Add(repo); psi.ArgumentList.Add(pair.Key);
                using (Process p = Process.Start(psi)) { string o = p.StandardOutput.ReadToEnd().Trim(); p.WaitForExit(); Assert.Equal(pair.Value, o); }
            }
        }

        private static string FindScript(string relative)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, relative))) { dir = Path.GetDirectoryName(dir); }
            Assert.NotNull(dir);
            return Path.Combine(dir, relative);
        }

        [Fact]
        public void Refresh_AModuleAddedOrRemovedInTheBranch_IsSeenAtTheNextFetch()
        {
            string repo = MakeRepo();
            RepoInspector inspector = Inspector(repo);
            Assert.Equal(new[] { "alpha", "beta" }, inspector.Refresh().Modules.Select(m => m.Name).ToArray());
            AddModule(repo, "Gamma", "gamma", "Exe"); Commit(repo, "add gamma");
            Assert.Equal(new[] { "alpha", "beta", "gamma" }, inspector.Refresh().Modules.Select(m => m.Name).ToArray());
            RunGit(repo, "rm", "-r", "-q", "MUD.Modules.Beta"); Commit(repo, "remove beta");
            Assert.Equal(new[] { "alpha", "gamma" }, inspector.Refresh().Modules.Select(m => m.Name).ToArray());
        }

        [Fact]
        public void Refresh_AFetchFailure_KeepsTheLastGoodData_AndSaysWhy()
        {
            string repo = MakeRepo();
            var git = new FailingFetch();
            RepoInspector inspector = Inspector(repo, git);
            RepoSnapshot good = inspector.Refresh();
            git.Fail = true;
            RepoSnapshot stale = inspector.Refresh();
            Assert.True(stale.Stale);
            Assert.Equal(RepoInspector.FetchFailedMessage, stale.Error);
            Assert.Equal(good.HeadCommit, stale.HeadCommit);
            Assert.Equal(good.Modules.Select(m => m.Name), stale.Modules.Select(m => m.Name));
            Assert.Equal(good.ComponentTrees["core"], stale.ComponentTrees["core"]);
            git.Fail = false;
            Assert.False(inspector.Refresh().Stale);   // recovers
        }

        [Fact]
        public void Refresh_ATimeout_IsStaleWithItsOwnMessage_AndTheFetchGets30Seconds()
        {
            string repo = MakeRepo();
            var git = new FailingFetch();
            RepoInspector inspector = Inspector(repo, git);
            inspector.Refresh();
            git.Timeout = true;
            RepoSnapshot s = inspector.Refresh();
            Assert.Equal("The repository did not answer within 30 seconds.", s.Error);
            Assert.All(git.Timeouts, t => Assert.Equal(TimeSpan.FromSeconds(30), t));
        }

        [Fact]
        public void Refresh_AFetchFailureOnAFreshProcess_UsesTheCacheOfAnEarlierRun()
        {
            string repo = MakeRepo();
            Inspector(repo).Refresh();                       // an earlier run filled the cache
            var git = new FailingFetch { Fail = true };
            RepoSnapshot s = Inspector(repo, git).Refresh(); // a new process: no memory, the fetch fails
            Assert.True(s.Stale);
            Assert.True(s.HasData);
            Assert.Equal(new[] { "alpha", "beta" }, s.Modules.Select(m => m.Name).ToArray());
        }

        [Fact]
        public void Refresh_NothingEverFetched_IsAnEmptyStaleSnapshot()
        {
            var git = new FailingFetch { Fail = true };
            RepoSnapshot s = Inspector(Dir + "/missing", git).Refresh();
            Assert.False(s.HasData);
            Assert.True(s.Stale);
        }

        [Fact]
        public void Git_IsAlwaysCalledWithArgv_NothingShellLike_AndTheFetchNamesOnlyTheConfiguredBranch()
        {
            var git = new RecordingGit();
            // init succeeds (and makes the cache folder, as the real git would); everything else fails, which is enough to see the fetch argv.
            git.Script = a => { if (a.Contains("init")) { Directory.CreateDirectory(Root + "/repo-cache.git"); return new GitResult { ExitCode = 0 }; } return new GitResult { ExitCode = 1 }; };
            string source = "https://example.invalid/owner/MUD.git";
            var inspector = new RepoInspector(git, Root, source, null, "hermes");
            inspector.Refresh();
            Assert.NotEmpty(git.Calls);
            List<string> fetch = git.Calls.First(c => c.Contains("fetch"));
            Assert.Equal(new[] { "-C", Root + "/repo-cache.git", "fetch", "--quiet", "--no-tags", "--force", "--", source, "+refs/heads/hermes:refs/heads/hermes" }, fetch.ToArray());
            Assert.All(git.Calls, c => { Assert.NotEqual("sh", c[0]); Assert.DoesNotContain("-c", c); Assert.DoesNotContain(c, a => a.Contains("&&") || a.Contains(";") || a.Contains("`") || a.Contains("$(")); });
        }

        [Theory]
        [InlineData("--upload-pack=touch /tmp/x")]
        [InlineData("ext::sh -c touch% /tmp/x")]
        [InlineData("-oProxyCommand=x")]
        [InlineData("https://x/y z")]
        public void ARepositoryThatCouldBeAnOption_OrARemoteHelper_IsNeverFetched(string repo)
        {
            var git = new RecordingGit();
            RepoSnapshot s = new RepoInspector(git, Root, repo, null, "hermes").Refresh();
            Assert.DoesNotContain(git.Calls, c => c.Contains("fetch"));
            Assert.True(s.Stale);
        }

        [Theory]
        [InlineData("-x")]
        [InlineData("a..b")]
        [InlineData("a b")]
        [InlineData("x;y")]
        [InlineData("")]
        public void ABranchThatIsNotAPlainName_MakesTheInspectorInertNotDangerous(string branch)
        {
            var git = new RecordingGit();
            var inspector = new RepoInspector(git, Root, "/some/repo", null, branch);
            inspector.Refresh();
            Assert.Empty(git.Calls);
            Assert.Equal(RepoInspector.NotConfiguredMessage, inspector.Current.Error);
        }

        [Fact]
        public void TheRepositoryDefaultsToTheCheckoutsOrigin()
        {
            string origin = MakeRepo("origin");
            string checkout = Dir + "/checkout";
            Directory.CreateDirectory(checkout);
            RunGit(checkout, "init", "-q", "-b", "hermes"); RunGit(checkout, "remote", "add", "origin", origin);
            RepoSnapshot s = new RepoInspector(new SystemGitRunner(), Root, null, checkout, "hermes").Refresh();
            Assert.False(s.Stale);
            Assert.Equal(RunGit(origin, "rev-parse", "HEAD"), s.HeadCommit);
        }

        [Fact]
        public void ChangesSince_CountsCommitsAndNamesTheTopLevelAreas()
        {
            string repo = MakeRepo();
            string first = RunGit(repo, "rev-parse", "HEAD");
            RepoInspector inspector = Inspector(repo);
            inspector.Refresh();
            Put(repo, "MUD.Web/file.txt", "w2\n"); Commit(repo, "one");
            Put(repo, "MUD.Modules.Alpha/Module.cs", "// 2\n"); Put(repo, "README.md", "r2\n"); Commit(repo, "two");
            inspector.Refresh();
            RepoChanges c = inspector.ChangesSince(first);
            Assert.True(c.Known);
            Assert.Equal(2, c.Commits);
            Assert.Equal(new[] { "MUD.Modules.Alpha", "MUD.Web", "README.md" }, c.Areas.ToArray());
            Assert.Contains("MUD.Web/file.txt", c.Paths);
            Assert.Equal(0, inspector.ChangesSince(RunGit(repo, "rev-parse", "HEAD")).Commits);
        }

        [Theory]
        [InlineData("not-hex")]
        [InlineData("--output=/tmp/x")]
        [InlineData("deadbeefdeadbeefdeadbeefdeadbeefdeadbeef")]   // valid shape, unknown to the cache
        [InlineData("")]
        public void ChangesSince_AnUnknownOrOddCommit_IsUnknownNotAnError(string commit)
        {
            string repo = MakeRepo();
            RepoInspector inspector = Inspector(repo);
            inspector.Refresh();
            Assert.False(inspector.ChangesSince(commit).Known);
        }

        [Fact]
        public void ChangesSince_AcceptsTheShortShaOfAnOldScriptRelease()
        {
            string repo = MakeRepo();
            string first = RunGit(repo, "rev-parse", "HEAD");
            RepoInspector inspector = Inspector(repo);
            Put(repo, "MUD.Core/file.txt", "c2\n"); Commit(repo, "core");
            inspector.Refresh();
            Assert.Equal(1, inspector.ChangesSince(first.Substring(0, 10)).Commits);
        }

        [Fact]
        public void RefreshIfStaleInBackground_DoesNotBlock_AndRespectsTheAge()
        {
            string repo = MakeRepo();
            DateTime now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
            var git = new RecordingGit { Script = a => new SystemGitRunner().Run(a, null, TimeSpan.FromSeconds(30)) };
            var inspector = new RepoInspector(git, Root, repo, null, "hermes", () => now);
            inspector.Refresh();
            int calls = git.Calls.Count;
            inspector.RefreshIfStaleInBackground(TimeSpan.FromSeconds(60));
            System.Threading.Thread.Sleep(200);
            Assert.Equal(calls, git.Calls.Count);   // fresh: no new git call
            now = now.AddMinutes(5);
            inspector.RefreshIfStaleInBackground(TimeSpan.FromSeconds(60));
            for (int i = 0; i < 50 && git.Calls.Count == calls; i++) { System.Threading.Thread.Sleep(100); }
            Assert.True(git.Calls.Count > calls);
        }
    }

    public class DeploymentStatusServiceTests : DeployTempBase
    {
        private class FakeInspector : IRepoInspector
        {
            public RepoSnapshot Snapshot = new RepoSnapshot();
            public Dictionary<string, RepoChanges> Changes = new Dictionary<string, RepoChanges>();
            public RepoSnapshot Current { get { return Snapshot; } }
            public DateTime? LastAttemptUtc { get { return DateTime.UtcNow; } }
            public RepoSnapshot Refresh() { return Snapshot; }
            public RepoSnapshot RefreshIfStaleInBackground(TimeSpan maxAge) { return Snapshot; }
            public RepoChanges ChangesSince(string commit) { return Changes.TryGetValue(commit, out RepoChanges c) ? c : new RepoChanges(); }
        }

        private static string Sha(char c) { return new string(c, 40); }
        private const string Rel = "20261129-101500-abcdef0123";

        private static RepoSnapshot Head(string commit, params string[] modules)
        {
            var s = new RepoSnapshot { Branch = "hermes", HeadCommit = commit, FetchedAtUtc = new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc) };
            s.ComponentTrees["core"] = Sha('1'); s.ComponentTrees["web"] = Sha('2'); s.ComponentTrees["telnet"] = Sha('3');
            foreach (string m in modules) { s.Modules.Add(new RepoModule { Name = m, ProjectDir = "MUD.Modules." + char.ToUpper(m[0]) + m.Substring(1), SourceTree = Sha('9') }); }
            return s;
        }

        private static ReleaseManifest Manifest(string coreCommit, string webCommit, params (string name, string commit, string tree)[] modules)
        {
            var m = new ReleaseManifest { Release = Rel, Branch = "hermes" };
            m.Components["core"] = new ManifestEntry { Commit = coreCommit, SourceTree = Sha('1') };
            m.Components["web"] = new ManifestEntry { Commit = webCommit, SourceTree = Sha('2') };
            m.Components["telnet"] = new ManifestEntry { Commit = coreCommit, SourceTree = Sha('3') };
            foreach (var x in modules) { m.Modules[x.name] = new ManifestEntry { Commit = x.commit, SourceTree = x.tree }; }
            return m;
        }

        private static RunningEntry Run(string commit, bool alive = true) { return new RunningEntry { Commit = commit, Release = Rel, Pid = 5, Alive = alive, Branch = "hermes" }; }

        private DeploymentStatus Build(FakeInspector inspector, ReleaseManifest deployed, Dictionary<string, RunningEntry> running = null)
        {
            return new DeploymentStatusService(inspector, Root).Build(inspector.Snapshot, deployed, running ?? new Dictionary<string, RunningEntry>(), new List<OperationEntry>());
        }

        private static ComponentStatus Of(DeploymentStatus s, string name) { return s.Components.Single(c => c.Name == name); }

        [Fact]
        public void CoreAndWeb_AreComparedByCommit_TheOwnersSameCommit()
        {
            var inspector = new FakeInspector { Snapshot = Head(Sha('a')) };
            DeploymentStatus s = Build(inspector, Manifest(Sha('a'), Sha('b')));
            Assert.Equal(DeployState.UpToDate, Of(s, "core").State);
            Assert.Equal(DeployState.OutOfDate, Of(s, "web").State);       // a different commit, even though the tree may be equal
        }

        [Fact]
        public void AModule_IsComparedByItsSourceTree_SoAnUnrelatedCommitDoesNotCount()
        {
            var inspector = new FakeInspector { Snapshot = Head(Sha('a'), "alpha", "beta") };
            DeploymentStatus s = Build(inspector, Manifest(Sha('f'), Sha('f'), ("alpha", Sha('c'), Sha('9')), ("beta", Sha('c'), Sha('8'))));
            Assert.Equal(DeployState.UpToDate, Of(s, "alpha").State);      // other commit, same tree
            Assert.Equal(DeployState.OutOfDate, Of(s, "beta").State);      // tree differs
        }

        [Fact]
        public void ARunningProcessOlderThanWhatIsDeployed_NeedsARestart()
        {
            var inspector = new FakeInspector { Snapshot = Head(Sha('a')) };
            var running = new Dictionary<string, RunningEntry> { { "core", Run(Sha('e')) }, { "web", Run(Sha('b')) } };
            DeploymentStatus s = Build(inspector, Manifest(Sha('a'), Sha('b')), running);
            Assert.Equal(DeployState.DeployedNotRunning, Of(s, "core").State);
            Assert.Equal(DeployState.OutOfDate, Of(s, "web").State);       // running equals deployed; deployed is behind the head
        }

        [Fact]
        public void ADeadProcessRecord_DoesNotMakeAComponentNeedARestart()
        {
            var inspector = new FakeInspector { Snapshot = Head(Sha('a')) };
            var running = new Dictionary<string, RunningEntry> { { "core", Run(Sha('e'), alive: false) } };
            Assert.Equal(DeployState.UpToDate, Of(Build(inspector, Manifest(Sha('a'), Sha('b')), running), "core").State);
        }

        [Fact]
        public void AModuleInTheRepoThatIsNotDeployed_IsNotDeployed_AndOneDeployedButNotInTheRepoIsAnOrphan()
        {
            var inspector = new FakeInspector { Snapshot = Head(Sha('a'), "alpha", "gamma") };
            DeploymentStatus s = Build(inspector, Manifest(Sha('a'), Sha('a'), ("alpha", Sha('c'), Sha('9')), ("gone", Sha('c'), Sha('9'))));
            Assert.Equal(DeployState.UpToDate, Of(s, "alpha").State);
            Assert.Equal(DeployState.NotDeployed, Of(s, "gamma").State);
            Assert.Equal(DeployState.Orphan, Of(s, "gone").State);
            Assert.Equal(new[] { "core", "web", "telnet", "alpha", "gamma", "gone" }, s.Components.Select(c => c.Name).ToArray());
        }

        [Fact]
        public void AModuleKnownOnlyFromARunningRecord_IsListed()
        {
            var inspector = new FakeInspector { Snapshot = Head(Sha('a')) };
            var running = new Dictionary<string, RunningEntry> { { "modules/ghost", Run(Sha('c')) } };
            Assert.Equal(DeployState.Orphan, Of(Build(inspector, Manifest(Sha('a'), Sha('a')), running), "ghost").State);
        }

        [Fact]
        public void WhenTheRepoIsUnreachable_EverythingDeployedIsUnknown_NotOrphanOrOutOfDate()
        {
            var inspector = new FakeInspector { Snapshot = new RepoSnapshot { Branch = "hermes", Error = "The repository could not be fetched." } };
            DeploymentStatus s = Build(inspector, Manifest(Sha('a'), Sha('a'), ("alpha", Sha('c'), Sha('9'))));
            Assert.All(s.Components, c => Assert.Equal(DeployState.Unknown, c.State));
            Assert.Equal("The repository could not be fetched.", s.Error);
        }

        [Fact]
        public void AStaleRepo_StillComparesAgainstTheLastGoodHead_AndCarriesTheError()
        {
            RepoSnapshot head = Head(Sha('a'));
            head.Error = "The repository could not be fetched.";
            var inspector = new FakeInspector { Snapshot = head };
            DeploymentStatus s = Build(inspector, Manifest(Sha('a'), Sha('b')));
            Assert.Equal(DeployState.UpToDate, Of(s, "core").State);
            Assert.Equal("The repository could not be fetched.", s.Error);
            Assert.Equal(Sha('a'), s.HeadCommit);
        }

        [Fact]
        public void ALegacyRelease_ComparesTheShortShaByPrefix_AndAModuleWithoutATreeIsOutOfDate()
        {
            var inspector = new FakeInspector { Snapshot = Head(Sha('a') + "", "alpha") };
            inspector.Snapshot.HeadCommit = "aaaaaaaaaa" + new string('0', 30);
            var legacy = new ReleaseManifest { Release = Rel, Branch = "hermes", Legacy = true };
            legacy.Components["core"] = new ManifestEntry { Commit = "aaaaaaaaaa", Legacy = true };
            legacy.Modules["alpha"] = new ManifestEntry { Commit = "aaaaaaaaaa", Legacy = true };
            DeploymentStatus s = Build(inspector, legacy);
            Assert.Equal(DeployState.UpToDate, Of(s, "core").State);
            Assert.Equal(DeployState.OutOfDate, Of(s, "alpha").State);     // no source tree to compare: not claimed up to date
            Assert.Equal(DeployState.NotDeployed, Of(s, "web").State);
        }

        [Fact]
        public void NothingDeployedAndNoRepo_IsUnknown_NotAnException()
        {
            var inspector = new FakeInspector { Snapshot = new RepoSnapshot { Branch = "hermes", Error = "x" } };
            DeploymentStatus s = Build(inspector, null);
            Assert.All(s.Components, c => Assert.Equal(DeployState.Unknown, c.State));
        }

        [Fact]
        public void CommitsBehind_ChangedAreas_AndTheInformationalTouchFlag()
        {
            var inspector = new FakeInspector { Snapshot = Head(Sha('a'), "alpha") };
            inspector.Changes[Sha('c')] = new RepoChanges { Commits = 3, Areas = new List<string> { "MUD.Modules.Beta", "MUD.Web", "README.md" }, Paths = new List<string> { "x" } };
            DeploymentStatus s = Build(inspector, Manifest(Sha('c'), Sha('c'), ("alpha", Sha('c'), Sha('8'))));
            ComponentStatus core = Of(s, "core"), web = Of(s, "web"), alpha = Of(s, "alpha");
            Assert.Equal(3, core.CommitsBehind);
            Assert.Equal(new[] { "MUD.Modules.Beta", "MUD.Web", "README.md" }, core.ChangedAreas.ToArray());
            Assert.True(core.TouchesOwnPaths);          // README.md is core's
            Assert.True(web.TouchesOwnPaths);           // MUD.Web
            Assert.False(alpha.TouchesOwnPaths);        // only Beta and the web changed
            Assert.Equal(DeployState.OutOfDate, alpha.State);   // yet its tree differs: the state is the tree's verdict, the flag is information only
        }

        [Theory]
        [InlineData("aaaaaaa", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true)]
        [InlineData("aaaaaa", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)]   // under 7: never a match
        [InlineData("", "aaaaaaa", false)]
        [InlineData("aaaaaaab", "aaaaaaac", false)]
        public void SameCommit_MatchesEqualOrAbbreviated(string a, string b, bool expected) { Assert.Equal(expected, DeploymentStatusService.SameCommit(a, b)); }

        [Theory]
        [InlineData("core", "MUD.Core", true)]
        [InlineData("core", "scripts", true)]
        [InlineData("core", "MUD.Web", false)]
        [InlineData("core", "MUD.Web.Tests", false)]
        [InlineData("core", "MUD.Telnet.Host", false)]
        [InlineData("core", "MUD.Modules.Desert", false)]
        [InlineData("core", "MUD.Modules.Sdk", false)]
        [InlineData("web", "MUD.Web", true)]
        [InlineData("web", "MUD.Web.Tests", false)]
        [InlineData("telnet", "MUD.CoreApi.Client", true)]
        [InlineData("module:MUD.Modules.Desert", "MUD.Modules.Sdk", true)]
        [InlineData("module:MUD.Modules.Desert", "MUD.Contracts", true)]
        [InlineData("module:MUD.Modules.Desert", "MUD.Modules.Temple", false)]
        [InlineData("module:MUD.Modules.Desert", "MUD.Core", false)]
        [InlineData("module:", "MUD.Contracts", false)]
        [InlineData("other", "MUD.Core", false)]
        public void SourceTreeRule_DecidesWhichTopLevelEntriesBelong(string spec, string name, bool included) { Assert.Equal(included, SourceTreeRules.Includes(spec, name)); }
    }

    public class DeploymentStatusRpcTests : DeployTempBase
    {
        private class Host : IAdminHost
        {
            public string StartRoomKey { get { return "t.start"; } }
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { result = work(); return true; }
            public bool IsThrottled(string remoteKey) { return false; }
            public void RecordLoginOutcome(string remoteKey, bool success) { }
            public bool IsOnline(Player player) { return false; }
        }

        private class Audit : IAuditStore
        {
            public List<AuditRecord> Rows = new List<AuditRecord>();
            public void Insert(IReadOnlyList<AuditRecord> rows) { Rows.AddRange(rows); }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = Rows, Total = Rows.Count }; }
        }

        private class Queries : IAdminQueries
        {
            public List<BsonDocument> ListPlayers(string nameFilter, bool descending, int page, int pageSize, out int total) { total = 0; return new List<BsonDocument>(); }
            public BsonDocument FindPlayer(string nameKey) { return null; }
            public int CountAdmins() { return 0; }
            public List<BsonDocument> ListRooms() { return new List<BsonDocument>(); }
            public List<BsonDocument> RoomsWithTemplateReward(string templateId) { return new List<BsonDocument>(); }
            public List<string> RoomIdsWithExitTo(string key) { return new List<string>(); }
        }

        private class Person : Player
        {
            public Person(string name, IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        private class ThrowingInspector : IRepoInspector
        {
            public RepoSnapshot Current { get { throw new InvalidOperationException("boom"); } }
            public DateTime? LastAttemptUtc { get { return null; } }
            public RepoSnapshot Refresh() { throw new InvalidOperationException("boom"); }
            public RepoSnapshot RefreshIfStaleInBackground(TimeSpan maxAge) { throw new InvalidOperationException("boom"); }
            public RepoChanges ChangesSince(string commit) { return new RepoChanges(); }
        }

        private RepoInspector _inspectorUnderTest;
        private readonly Audit _audit = new Audit();
        private readonly SyncPlayerRepo _players = new SyncPlayerRepo();
        private AdminApi _api;

        private AdminApi Api(DeploymentStatusService service)
        {
            _api = new AdminApi(new Host(), _players, new SyncRoomRepo(), new Queries(), _audit, new AdminSessions(), new FakeClock(), s => { }, max => 0);
            if (service != null) { _api.WithDeploymentStatus(service); }
            return _api;
        }

        private string Login(string name, bool creator = false, bool admin = false)
        {
            var person = new Person(name, _players);
            person.Roles.Creator = creator || admin;
            person.Roles.Admin = admin;
            _players.Live.Add(person);
            _players.Stored[person.Id] = person.ToBsonDocument();
            return _api.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
        }

        /// <summary>A real repository, a real current release and real records: the whole read path with only the process list faked.</summary>
        private DeploymentStatusService RealService(out string repo, out string coreCommit)
        {
            repo = MakeRepo();
            coreCommit = RunGit(repo, "rev-parse", "HEAD");
            string rel = "20261129-101500-" + coreCommit.Substring(0, 10);
            string dir = Root + "/releases/" + rel;
            Directory.CreateDirectory(dir);
            var inspector = Inspector(repo);
            _inspectorUnderTest = inspector;
            RepoSnapshot head = inspector.Refresh();
            File.WriteAllText(dir + "/manifest.json", "{\"schema\":1,\"branch\":\"hermes\",\"builtAt\":\"x\",\"built\":\"all\",\"components\":{" +
                "\"core\":{\"commit\":\"" + coreCommit + "\",\"sourceTree\":\"" + head.ComponentTrees["core"] + "\"}," +
                "\"web\":{\"commit\":\"" + coreCommit + "\",\"sourceTree\":\"" + head.ComponentTrees["web"] + "\"}," +
                "\"telnet\":{\"commit\":\"" + coreCommit + "\",\"sourceTree\":\"" + head.ComponentTrees["telnet"] + "\"}}," +
                "\"modules\":{\"alpha\":{\"commit\":\"" + coreCommit + "\",\"sourceTree\":\"" + head.Modules.Single(m => m.Name == "alpha").SourceTree + "\"}}}");
            Directory.CreateSymbolicLink(Root + "/current", dir);
            RunningRecord.WriteSelf("core", Root, dir + "/", new BuildStamp("hermes", coreCommit), 4242);
            RunningRecords.RecordModule(Root, "alpha", dir + "/modules/alpha/alpha", new BuildStamp("hermes", coreCommit), 4343);
            File.WriteAllText(Root + "/operations.json", "{\"schema\":1,\"operations\":[{\"id\":\"op1\",\"component\":\"core\",\"kind\":\"build\",\"phase\":\"fetch\",\"state\":\"ok\",\"startedAt\":\"s\",\"finishedAt\":\"f\",\"fromCommit\":\"\",\"toCommit\":\"" + coreCommit + "\",\"message\":\"built\",\"logPath\":\"\"}]}");
            return new DeploymentStatusService(inspector, Root, pid => pid == 4242);
        }

        [Fact]
        public void Creator_AndAdmin_CanRead_APlayerCannot_AnUnknownTokenIsRejected()
        {
            Api(RealService(out _, out _));
            Assert.Equal(AdminResult.Ok, _api.GetDeploymentStatus(new TokenRequest { Token = Login("Cree", creator: true) }).Result);
            Assert.Equal(AdminResult.Ok, _api.GetDeploymentStatus(new TokenRequest { Token = Login("Ada", admin: true) }).Result);
            Assert.Throws<AdminCallException>(() => _api.GetDeploymentStatus(new TokenRequest { Token = Login("Pia") }));
            Assert.Throws<AdminCallException>(() => _api.GetDeploymentStatus(new TokenRequest { Token = "nope" }));
        }

        [Fact]
        public void TheReply_CarriesRunningDeployedHeadStateAndOperations_AndWritesNothing()
        {
            Api(RealService(out string repo, out string commit));
            string[] before = Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories).Where(f => !f.Contains("repo-cache.git")).OrderBy(f => f).ToArray();
            DeploymentStatusReply r = _api.GetDeploymentStatus(new TokenRequest { Token = Login("Ada", admin: true) });
            Assert.Equal("hermes", r.Branch);
            Assert.Equal(commit, r.HeadCommit);
            Assert.Equal(string.Empty, r.RepoError);
            Assert.Equal("20261129-101500-" + commit.Substring(0, 10), r.CurrentRelease);
            ComponentDeployment core = r.Components.Single(c => c.Name == "core");
            Assert.Equal("core", core.Kind);
            Assert.Equal(DeployState.UpToDate, core.State);
            Assert.True(core.Running.Present); Assert.True(core.Running.Alive); Assert.Equal(4242, core.Running.Pid); Assert.Equal(commit, core.Running.Commit);
            Assert.Equal(commit, core.Deployed.Commit); Assert.Equal(40, core.Deployed.SourceTree.Length);
            Assert.Equal(0, core.CommitsBehind);
            ComponentDeployment alpha = r.Components.Single(c => c.Name == "alpha");
            Assert.Equal("module", alpha.Kind); Assert.Equal(DeployState.UpToDate, alpha.State); Assert.True(alpha.Running.Present); Assert.False(alpha.Running.Alive);
            Assert.Equal(DeployState.NotDeployed, r.Components.Single(c => c.Name == "beta").State);
            Assert.False(r.Components.Single(c => c.Name == "beta").Deployed.Present);
            Assert.Equal(DeployState.UpToDate, r.Components.Single(c => c.Name == "telnet").State);
            Assert.Equal("op1", Assert.Single(r.Operations).Id);
            Assert.Empty(_audit.Rows);   // read-only: nothing audited
            string[] after = Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories).Where(f => !f.Contains("repo-cache.git")).OrderBy(f => f).ToArray();
            Assert.Equal(before, after);
        }

        [Fact]
        public void AStatusAfterANewCommitLands_ShowsOutOfDate_AndHowFarBehind()
        {
            DeploymentStatusService service = RealService(out string repo, out string commit);
            Api(service);
            Put(repo, "MUD.Core/file.txt", "core v2\n"); Put(repo, "MUD.Modules.Beta/Module.cs", "// 2\n"); Commit(repo, "core and beta");
            _inspectorUnderTest.Refresh();
            DeploymentStatusReply r = _api.GetDeploymentStatus(new TokenRequest { Token = Login("Ada", admin: true) });
            ComponentDeployment core = r.Components.Single(c => c.Name == "core");
            Assert.Equal(DeployState.OutOfDate, core.State);
            Assert.Equal(1, core.CommitsBehind);
            Assert.Contains("MUD.Core", core.ChangedAreas);
            Assert.True(core.TouchesOwnPaths);
            Assert.Equal(DeployState.UpToDate, r.Components.Single(c => c.Name == "alpha").State);     // alpha's own tree did not change
            Assert.False(r.Components.Single(c => c.Name == "alpha").TouchesOwnPaths);
            Assert.Equal(DeployState.OutOfDate, r.Components.Single(c => c.Name == "web").State);      // web is compared by commit: the head moved
            Assert.False(r.Components.Single(c => c.Name == "web").TouchesOwnPaths);
        }

        [Fact]
        public void NoStatusSupportOnTheHost_IsRefusedWithAFixedMessage()
        {
            Api(null);
            DeploymentStatusReply r = _api.GetDeploymentStatus(new TokenRequest { Token = Login("Ada", admin: true) });
            Assert.Equal(AdminResult.Refused, r.Result);
            Assert.Equal(AdminApi.DeploymentUnavailableMessage, r.Message);
        }

        [Fact]
        public void AnInspectorThatThrows_IsAFixedFailure_NotAnException_AndNothingLeaks()
        {
            Api(new DeploymentStatusService(new ThrowingInspector(), Root));
            DeploymentStatusReply r = _api.GetDeploymentStatus(new TokenRequest { Token = Login("Ada", admin: true) });
            Assert.Equal(AdminResult.Failed, r.Result);
            Assert.Equal(AdminApi.DeploymentUnavailableMessage, r.Message);
            Assert.DoesNotContain("boom", r.Message);
        }

        [Fact]
        public void AnUnreachableRepo_IsOkWithTheErrorAndUnknownStates()
        {
            var git = new RepoInspectorTests_Fail();
            var inspector = new RepoInspector(git, Root, "/nowhere/at/all", null, "hermes");
            Api(new DeploymentStatusService(inspector, Root));
            DeploymentStatusReply r = _api.GetDeploymentStatus(new TokenRequest { Token = Login("Ada", admin: true) });
            Assert.Equal(AdminResult.Ok, r.Result);
            Assert.False(string.IsNullOrEmpty(r.RepoError));
            Assert.All(r.Components, c => Assert.Equal(DeployState.Unknown, c.State));
        }

        private class RepoInspectorTests_Fail : IGitRunner
        {
            public GitResult Run(IReadOnlyList<string> args, string stdin, TimeSpan timeout) { return new GitResult { ExitCode = 128 }; }
        }
    }
}
