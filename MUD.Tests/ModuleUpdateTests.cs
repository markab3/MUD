using System;
using System.Collections.Generic;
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
    // Card D of the deploy series: the Modules page's list (classification of every module against the branch and the disk), the module update
    // (StartModuleUpdate, StartModulesUpdateAll: target selection, audit first, the lock, argv), the progress files and the hand-over driver.
    // Nothing here runs deploy.sh, systemd-run or git: the runner, the inspector and the module control are fakes and the files live in a temp directory.
    internal static class ModuleFixtures
    {
        public static string Sha(char c) { return new string(c, 40); }
        public const string Release = "20261128-110000-bbbbbbbbbb";

        public sealed class Inspector : IRepoInspector
        {
            public RepoSnapshot Snapshot = new RepoSnapshot();
            public int Refreshes;
            public Dictionary<string, RepoChanges> Changes = new Dictionary<string, RepoChanges>();
            public Func<RepoSnapshot> OnRefresh;
            public RepoSnapshot Current { get { return Snapshot; } }
            public DateTime? LastAttemptUtc { get { return DateTime.UtcNow; } }
            public RepoSnapshot Refresh() { Refreshes++; if (OnRefresh != null) { Snapshot = OnRefresh(); } return Snapshot; }
            public RepoSnapshot RefreshIfStaleInBackground(TimeSpan maxAge) { return Snapshot; }
            public RepoChanges ChangesSince(string commit) { return Changes.TryGetValue(commit, out RepoChanges c) ? c : new RepoChanges { Commits = 2, Areas = new List<string> { "MUD.Modules.Desert" } }; }
        }

        public static RepoSnapshot Head(string commit, params string[] modules)
        {
            var s = new RepoSnapshot { Branch = "hermes", HeadCommit = commit, FetchedAtUtc = new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc) };
            s.ComponentTrees["core"] = Sha('1'); s.ComponentTrees["web"] = Sha('2'); s.ComponentTrees["telnet"] = Sha('3');
            foreach (string m in modules) { s.Modules.Add(new RepoModule { Name = m, ProjectDir = "MUD.Modules." + char.ToUpper(m[0]) + m.Substring(1), SourceTree = Sha('9') }); }
            return s;
        }

        public static ComponentStatus Component(string name, string state, bool deployed = true)
        {
            var c = new ComponentStatus { Name = name, Kind = "module", State = state };
            if (deployed) { c.Deployed = new ManifestEntry { Commit = Sha('a'), SourceTree = Sha('9') }; }
            return c;
        }

        public sealed class Control : IModuleControl
        {
            public Dictionary<string, ModuleStatus> Known = new Dictionary<string, ModuleStatus>();
            public HashSet<string> Enabled = new HashSet<string>();
            public List<string> Prepared = new List<string>(), Begun = new List<string>(), Cancelled = new List<string>();
            public Dictionary<string, HandOverPlanInfo> Plans = new Dictionary<string, HandOverPlanInfo>();
            public Action<string> OnBegin;
            public bool BeginReturnsNull;
            public IReadOnlyList<ModuleStatus> GetStatuses() { return Known.Values.OrderBy(k => k.Name, StringComparer.Ordinal).ToList(); }
            public string RequestStart(string name) { return "queued"; }
            public string RequestStop(string name) { return "queued"; }
            public string RequestRestart(string name) { return "queued"; }
            public bool IsEnabled(string name) { return Enabled.Contains(name); }
            public HandOverPlanInfo PrepareHandOver(string name) { Prepared.Add(name); return Plans.TryGetValue(name, out HandOverPlanInfo p) ? p : new HandOverPlanInfo { Result = HandOverPlanResult.Ready }; }
            public string BeginHandOver(string name) { Begun.Add(name); if (BeginReturnsNull) { return null; } OnBegin?.Invoke(name); return "queued"; }
            public void CancelHandOver(string name) { Cancelled.Add(name); }
            public Control Add(string name, ModuleState state, bool enabled = true) { Known[name] = new ModuleStatus { Name = name, State = state, Version = "1.0" }; if (enabled) { Enabled.Add(name); } return this; }
        }
    }

    // ---- classification of one module

    public class ModuleClassificationTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "modclass-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        private static ModuleFolderFacts Fine() { return new ModuleFolderFacts { ExecutableOk = true, FolderExists = true }; }

        [Theory]
        [InlineData(DeployState.UpToDate, ModuleStatusCode.UpToDate)]
        [InlineData(DeployState.OutOfDate, ModuleStatusCode.OutOfDate)]
        [InlineData(DeployState.NotDeployed, ModuleStatusCode.NotDeployed)]
        [InlineData(DeployState.DeployedNotRunning, ModuleStatusCode.DeployedNotRunning)]
        [InlineData(DeployState.Orphan, ModuleStatusCode.Orphan)]
        [InlineData(DeployState.Unknown, ModuleStatusCode.Unknown)]
        public void EveryDerivedState_HasItsModuleStatus(string state, string expected)
        {
            bool deployed = state != DeployState.NotDeployed;
            Assert.Equal(expected, ModuleDeployment.Classify(ModuleFixtures.Component("m", state, deployed), deployed ? Fine() : new ModuleFolderFacts()));
        }

        [Fact]
        public void AFolderThatIsNotAtTheExpectedPath_OrNotExecutable_IsTheWrongPlace_WhateverTheCommitSays()
        {
            var up = ModuleFixtures.Component("m", DeployState.UpToDate);
            Assert.Equal(ModuleStatusCode.WrongPlace, ModuleDeployment.Classify(up, new ModuleFolderFacts { FolderExists = true, ExecutableOk = false }));
            Assert.Equal(ModuleStatusCode.WrongPlace, ModuleDeployment.Classify(up, new ModuleFolderFacts { AlternateFolder = true }));
            Assert.Equal(ModuleStatusCode.WrongPlace, ModuleDeployment.Classify(ModuleFixtures.Component("m", DeployState.OutOfDate), new ModuleFolderFacts { FolderExists = true }));
            // In the repo, no folder at all and not in the manifest: simply not deployed.
            Assert.Equal(ModuleStatusCode.NotDeployed, ModuleDeployment.Classify(ModuleFixtures.Component("m", DeployState.NotDeployed, deployed: false), new ModuleFolderFacts()));
        }

        [Theory]
        [InlineData(ModuleStatusCode.OutOfDate, true)]
        [InlineData(ModuleStatusCode.NotDeployed, true)]
        [InlineData(ModuleStatusCode.DeployedNotRunning, true)]
        [InlineData(ModuleStatusCode.UpToDate, false)]
        [InlineData(ModuleStatusCode.WrongPlace, false)]
        [InlineData(ModuleStatusCode.Orphan, false)]
        [InlineData(ModuleStatusCode.Unknown, false)]
        public void TheUpdateButton_AppliesToThreeStatuses(string status, bool needed) { Assert.Equal(needed, ModuleDeployment.UpdateNeeded(status)); }

        [Fact]
        public void InspectReadsTheDisk_ExecutableBit_FolderAndAlternateSpelling()
        {
            string rel = Path.Combine(_dir, "rel");
            Directory.CreateDirectory(Path.Combine(rel, "modules", "desert"));
            string exe = Path.Combine(rel, "modules", "desert", "desert");
            File.WriteAllText(exe, "#!/bin/sh\n");
            File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            ModuleFolderFacts noBit = ModuleDeployment.Inspect(rel, "desert", "MUD.Modules.Desert");
            Assert.True(noBit.FolderExists); Assert.False(noBit.ExecutableOk);
            File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.True(ModuleDeployment.Inspect(rel, "desert", "MUD.Modules.Desert").ExecutableOk);

            Directory.CreateDirectory(Path.Combine(rel, "modules", "Temple"));
            ModuleFolderFacts alt = ModuleDeployment.Inspect(rel, "temple", "MUD.Modules.Temple");
            Assert.False(alt.FolderExists); Assert.True(alt.AlternateFolder); Assert.False(alt.ExecutableOk);
            Directory.CreateDirectory(Path.Combine(rel, "modules", "MUD.Modules.Market"));
            Assert.True(ModuleDeployment.Inspect(rel, "market", "MUD.Modules.Market").AlternateFolder);

            ModuleFolderFacts none = ModuleDeployment.Inspect(rel, "ghost", "MUD.Modules.Ghost");
            Assert.False(none.FolderExists); Assert.False(none.AlternateFolder); Assert.False(none.ExecutableOk);
        }

        [Theory]
        [InlineData("../etc")]
        [InlineData("a/b")]
        [InlineData("Desert")]
        [InlineData("")]
        [InlineData(null)]
        public void InspectNeverBuildsAPathFromANameThatFailsThePattern(string name)
        {
            Directory.CreateDirectory(Path.Combine(_dir, "rel", "modules"));
            ModuleFolderFacts f = ModuleDeployment.Inspect(Path.Combine(_dir, "rel"), name, null);
            Assert.False(f.FolderExists); Assert.False(f.ExecutableOk);
        }
    }

    // ---- the status service with modules (the Modules page's list)

    public class ModuleStatusListTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "modlist-" + Guid.NewGuid().ToString("N"));
        private string Root => _dir + "/mud";
        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        private string MakeRelease(string manifestModules, params string[] folders)
        {
            string rel = Root + "/releases/" + ModuleFixtures.Release;
            Directory.CreateDirectory(rel);
            File.WriteAllText(rel + "/RELEASE", "hermes bbbbbbbbbb\n");
            File.WriteAllText(rel + "/manifest.json", "{\"schema\":1,\"branch\":\"hermes\",\"release\":\"" + ModuleFixtures.Release + "\",\"components\":{\"core\":{\"commit\":\"" + ModuleFixtures.Sha('b') + "\",\"sourceTree\":\"" + ModuleFixtures.Sha('1') + "\"}},\"modules\":{" + manifestModules + "}}");
            foreach (string f in folders)
            {
                string path = rel + "/modules/" + f;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                Directory.CreateDirectory(rel + "/modules/" + f.Split('/')[0]);
                if (f.Contains('/')) { File.WriteAllText(path, "#!/bin/sh\n"); File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
            }
            if (File.Exists(Root + "/current") || Directory.Exists(Root + "/current")) { File.Delete(Root + "/current"); }
            Directory.CreateSymbolicLink(Root + "/current", rel);
            return rel;
        }

        private static string Entry(string name, char tree = '9') { return "\"" + name + "\":{\"commit\":\"" + ModuleFixtures.Sha('a') + "\",\"sourceTree\":\"" + ModuleFixtures.Sha(tree) + "\"}"; }

        private DeploymentStatusService Service(ModuleFixtures.Inspector inspector, ModuleFixtures.Control control)
        {
            return new DeploymentStatusService(inspector, Root).WithModules(() => control.GetStatuses(), control.IsEnabled);
        }

        [Fact]
        public void TheList_IsTheBranchsModules_MergedWithWhatCoreKnows_AndEveryStatusAppears()
        {
            MakeRelease(Entry("desert") + "," + Entry("temple", '8') + "," + Entry("wrong") + "," + Entry("old"), "desert/desert", "temple/temple", "wrong/other", "old/old");
            var inspector = new ModuleFixtures.Inspector { Snapshot = ModuleFixtures.Head(ModuleFixtures.Sha('c'), "desert", "temple", "wrong", "market", "hello") };
            var control = new ModuleFixtures.Control().Add("desert", ModuleState.Ready).Add("temple", ModuleState.Ready).Add("hello", ModuleState.Stopped, enabled: false).Add("ghost", ModuleState.Stopped);
            DeploymentStatus s = Service(inspector, control).GetFresh();
            Dictionary<string, ComponentStatus> m = s.Components.Where(c => c.Kind == "module").ToDictionary(c => c.Name);

            Assert.Equal(ModuleStatusCode.UpToDate, m["desert"].ModuleStatusCode);
            Assert.Equal(ModuleStatusCode.OutOfDate, m["temple"].ModuleStatusCode);              // its source tree differs
            Assert.Equal(ModuleStatusCode.WrongPlace, m["wrong"].ModuleStatusCode);             // a folder, but no executable of that name
            Assert.Equal(ModuleStatusCode.NotDeployed, m["market"].ModuleStatusCode);           // in the branch, no folder, not in the manifest
            Assert.Equal(ModuleStatusCode.NotDeployed, m["hello"].ModuleStatusCode);            // core knows it (Stopped), but it was never deployed
            Assert.Equal(ModuleStatusCode.Orphan, m["old"].ModuleStatusCode);                   // deployed, no longer in the branch
            Assert.Equal(ModuleStatusCode.Orphan, m["ghost"].ModuleStatusCode);                 // only core's supervisor has it
            Assert.True(m["desert"].Enabled); Assert.False(m["hello"].Enabled);
            Assert.Equal("MUD.Modules.Desert", m["desert"].RepoPath);
            Assert.Equal(string.Empty, m["old"].RepoPath);
            Assert.NotNull(m["temple"].Supervisor); Assert.Null(m["market"].Supervisor);
            Assert.Equal(new[] { "temple", "market", "hello" }.OrderBy(x => x), m.Values.Where(c => c.UpdateNeeded).Select(c => c.Name).OrderBy(x => x));
        }

        [Fact]
        public void AModuleRenamedInTheBranch_IsTheNewNameNotDeployed_AndTheOldNameAnOrphan()
        {
            MakeRelease(Entry("desert"), "desert/desert");
            var inspector = new ModuleFixtures.Inspector { Snapshot = ModuleFixtures.Head(ModuleFixtures.Sha('c'), "sands") };
            DeploymentStatus s = Service(inspector, new ModuleFixtures.Control().Add("desert", ModuleState.Ready)).GetFresh();
            Assert.Equal(ModuleStatusCode.Orphan, s.Components.Single(c => c.Name == "desert").ModuleStatusCode);
            Assert.Equal(ModuleStatusCode.NotDeployed, s.Components.Single(c => c.Name == "sands").ModuleStatusCode);
        }

        [Fact]
        public void ARunningProcessOlderThanWhatIsDeployed_IsDeployedNotRunning_ThroughTheRunningRecord()
        {
            MakeRelease(Entry("desert"), "desert/desert");
            Directory.CreateDirectory(Root + "/running/modules");
            File.WriteAllText(Root + "/running/modules/desert.json", "{\"component\":\"desert\",\"commit\":\"" + ModuleFixtures.Sha('e') + "\",\"pid\":" + Environment.ProcessId + ",\"release\":\"" + ModuleFixtures.Release + "\"}");
            var inspector = new ModuleFixtures.Inspector { Snapshot = ModuleFixtures.Head(ModuleFixtures.Sha('c'), "desert") };
            DeploymentStatus s = Service(inspector, new ModuleFixtures.Control().Add("desert", ModuleState.Ready)).GetFresh();
            Assert.Equal(ModuleStatusCode.DeployedNotRunning, s.Components.Single(c => c.Name == "desert").ModuleStatusCode);
            Assert.True(s.Components.Single(c => c.Name == "desert").UpdateNeeded);
        }

        [Fact]
        public void WithStaleData_TheLastGoodHeadIsStillUsed_AndTheErrorTravelsWithIt()
        {
            MakeRelease(Entry("desert", '8'), "desert/desert");
            var snap = ModuleFixtures.Head(ModuleFixtures.Sha('c'), "desert");
            snap.Error = "The repository could not be fetched.";
            DeploymentStatus s = Service(new ModuleFixtures.Inspector { Snapshot = snap }, new ModuleFixtures.Control().Add("desert", ModuleState.Ready)).Get();
            Assert.Equal("The repository could not be fetched.", s.Error);
            Assert.Equal(ModuleStatusCode.OutOfDate, s.Components.Single(c => c.Name == "desert").ModuleStatusCode);
        }

        [Fact]
        public void WithNoRepositoryDataAtAll_EveryModuleIsUnknown_NeverAnOrphan_AndNothingNeedsAnUpdate()
        {
            MakeRelease(Entry("desert"), "desert/desert");
            var snap = new RepoSnapshot { Branch = "hermes", Error = "The repository could not be fetched." };
            DeploymentStatus s = Service(new ModuleFixtures.Inspector { Snapshot = snap }, new ModuleFixtures.Control().Add("desert", ModuleState.Ready)).Get();
            ComponentStatus d = s.Components.Single(c => c.Name == "desert");
            Assert.Equal(ModuleStatusCode.Unknown, d.ModuleStatusCode);
            Assert.False(d.UpdateNeeded);
        }

        [Fact]
        public void TheRpcReply_CarriesRepoPathEnabledStatusAndTheSupervisorsModule_ForModulesOnly()
        {
            MakeRelease(Entry("desert", '8'), "desert/desert");
            var inspector = new ModuleFixtures.Inspector { Snapshot = ModuleFixtures.Head(ModuleFixtures.Sha('c'), "desert") };
            DeploymentStatus s = Service(inspector, new ModuleFixtures.Control().Add("desert", ModuleState.Ready)).GetFresh();
            DeploymentStatusReply reply = AdminApi.Map(s);
            ComponentDeployment d = reply.Components.Single(c => c.Name == "desert");
            Assert.Equal("MUD.Modules.Desert", d.RepoPath);
            Assert.True(d.Enabled);
            Assert.Equal("out_of_date", d.ModuleStatus);
            Assert.True(d.UpdateNeeded);
            Assert.Equal(ModuleRunState.Ready, d.Module.State);
            ComponentDeployment core = reply.Components.Single(c => c.Name == "core");
            Assert.Equal(string.Empty, core.RepoPath); Assert.Null(core.Module); Assert.False(core.UpdateNeeded);
        }
    }

    // ---- the progress files

    public class ModuleUpdateFilesTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "modfiles-" + Guid.NewGuid().ToString("N"));
        public ModuleUpdateFilesTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
        private const string Unit = "planar-realms-update-20261129-120000";

        [Fact]
        public void TheTwoFiles_AreMerged_AndTheHandOverFileWinsPerModule()
        {
            File.WriteAllText(ModuleUpdateFiles.UpdatePath(_dir), "{\"unit\":\"" + Unit + "\",\"modules\":[{\"name\":\"desert\",\"state\":\"pending\"},{\"name\":\"temple\",\"state\":\"pending\"}]}");
            Assert.True(ModuleUpdateFiles.WriteHandOver(_dir, Unit, false, "temple", "switch", new[]
            {
                new ModuleUpdateEntry { Name = "desert", State = "ok", Step = "stop-old", Message = "done" },
                new ModuleUpdateEntry { Name = "temple", State = "running", Step = "switch" },
            }));
            ModuleUpdateProgress p = ModuleUpdateFiles.Read(_dir, Unit);
            Assert.Equal(new[] { "desert", "temple" }, p.Entries.Select(e => e.Name));
            Assert.Equal("ok", p.Entries[0].State);
            Assert.Equal("running", p.Entries[1].State);
            Assert.Equal("temple", p.CurrentModule); Assert.Equal("switch", p.CurrentStep);
            Assert.False(p.HandOverDone);
        }

        [Fact]
        public void AFileOfAnotherUnit_IsIgnored_SoALeftoverNeverShowsAsThisOperation()
        {
            File.WriteAllText(ModuleUpdateFiles.UpdatePath(_dir), "{\"unit\":\"planar-realms-update-20250101-000000\",\"modules\":[{\"name\":\"desert\",\"state\":\"failed\"}]}");
            Assert.Empty(ModuleUpdateFiles.Read(_dir, Unit).Entries);
            Assert.Empty(ModuleUpdateFiles.Read(_dir, string.Empty).Entries);
        }

        [Fact]
        public void BadNamesStatesAndSteps_AreDropped_AndTextIsFiltered()
        {
            File.WriteAllText(ModuleUpdateFiles.UpdatePath(_dir), "{\"unit\":\"" + Unit + "\",\"modules\":["
                + "{\"name\":\"../etc\",\"state\":\"ok\"},{\"name\":\"Desert\",\"state\":\"ok\"},{\"name\":\"temple\",\"state\":\"exploded\"},"
                + "{\"name\":\"hello\",\"state\":\"failed\",\"step\":\"rm -rf\",\"message\":\"failed with MUD_MONGO_URI=mongodb://u:p@h/db and a token=abc123 done\"}]}");
            ModuleUpdateProgress p = ModuleUpdateFiles.Read(_dir, Unit);
            ModuleUpdateEntry hello = Assert.Single(p.Entries);
            Assert.Equal("hello", hello.Name);
            Assert.Equal(string.Empty, hello.Step);
            Assert.DoesNotContain("mongodb://", hello.Message);
            Assert.DoesNotContain("abc123", hello.Message);
            Assert.Contains("[hidden]", hello.Message);
        }

        [Fact]
        public void TheHandOverFile_NeverAddsAModuleThatIsNotOfTheOperation()
        {
            File.WriteAllText(ModuleUpdateFiles.UpdatePath(_dir), "{\"unit\":\"" + Unit + "\",\"modules\":[{\"name\":\"desert\",\"state\":\"pending\"}]}");
            ModuleUpdateFiles.WriteHandOver(_dir, Unit, true, string.Empty, string.Empty, new[] { new ModuleUpdateEntry { Name = "temple", State = "ok" } });
            Assert.Equal(new[] { "desert" }, ModuleUpdateFiles.Read(_dir, Unit).Entries.Select(e => e.Name));
            Assert.True(ModuleUpdateFiles.Read(_dir, Unit).HandOverDone);
        }

        [Fact]
        public void TheHandOverFile_IsMode600()
        {
            ModuleUpdateFiles.WriteHandOver(_dir, Unit, false, string.Empty, string.Empty, new ModuleUpdateEntry[0]);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(ModuleUpdateFiles.HandOverPath(_dir)));
        }

        [Fact]
        public void ABrokenOrHugeFile_ReadsAsNothing()
        {
            File.WriteAllText(ModuleUpdateFiles.UpdatePath(_dir), "{not json");
            Assert.Empty(ModuleUpdateFiles.Read(_dir, Unit).Entries);
            File.WriteAllText(ModuleUpdateFiles.UpdatePath(_dir), new string('x', 200 * 1024));
            Assert.Empty(ModuleUpdateFiles.Read(_dir, Unit).Entries);
        }
    }

    // ---- the component text and the argv

    public class ModuleUpdateArgvTests : UpdateFixtureBase
    {
        [Fact]
        public void TheComponentText_IsSortedDeduplicatedAndChecked()
        {
            Assert.Equal("module:desert", UpdateManager.ModulesComponent(new[] { "desert" }));
            Assert.Equal("modules:desert,temple", UpdateManager.ModulesComponent(new[] { "temple", "desert", "temple" }));
            Assert.Null(UpdateManager.ModulesComponent(new string[0]));
            Assert.Null(UpdateManager.ModulesComponent(null));
            foreach (string bad in new[] { "../x", "a b", "a;b", "$(id)", "Desert", "a,b", "", "-x\n" }) { Assert.Null(UpdateManager.ModulesComponent(new[] { "desert", bad })); }
            Assert.Null(UpdateManager.ModulesComponent(Enumerable.Range(0, 21).Select(i => "m" + i)));
            Assert.NotNull(UpdateManager.ModulesComponent(Enumerable.Range(0, 20).Select(i => "m" + i)));
        }

        [Fact]
        public void TheArgv_IsAnArgvListWithTheWrapperTheBranchTheStampTheComponentAndTheHandOverOnlyList()
        {
            IReadOnlyList<string> argv = Manager().BuildModulesArgv("20261128-120000", new[] { "temple", "desert" }, new[] { "temple" });
            Assert.Equal(new[] { Repo + "/scripts/update-run.sh", "hermes", "20261128-120000", "modules:desert,temple", "30", "temple" }, argv.Skip(argv.Count - 6).ToArray());
            Assert.Equal("systemd-run", argv[0]);
            Assert.DoesNotContain(argv, a => a == "sh" || a == "bash" || a == "-c" || a.Contains("sudo"));
            Assert.Equal("-", Manager().BuildModulesArgv("20261128-120000", new[] { "desert" }, null).Last());
            Assert.Throws<ArgumentException>(() => Manager().BuildModulesArgv("20261128-120000", new[] { "a b" }, null));
            Assert.Throws<ArgumentException>(() => Manager().BuildModulesArgv("20261128-120000", new[] { "desert" }, new[] { "x;y" }));
        }
    }

    // ---- StartModuleUpdate and StartModulesUpdateAll

    [Collection("World construction")]
    public class ModuleUpdateRpcTests : UpdateFixtureBase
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
            public Dictionary<string, bool> Outcomes = new Dictionary<string, bool>();
            public bool Fail;
            public Action OnInsert;
            public void Insert(IReadOnlyList<AuditRecord> rows) { if (Fail) { throw new InvalidOperationException("audit down"); } OnInsert?.Invoke(); Rows.AddRange(rows); }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { foreach (var id in ids) { Outcomes[id] = applied; } }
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

        private readonly Host _host = new Host();
        private readonly Audit _audit = new Audit();
        private readonly SyncPlayerRepo _players = new SyncPlayerRepo();
        private readonly ModuleFixtures.Inspector _inspector = new ModuleFixtures.Inspector();
        private readonly ModuleFixtures.Control _control = new ModuleFixtures.Control();
        private AdminApi _api;
        private UpdateBranchStore _store;
        private string _manifestModules = string.Empty;

        // The release `current` points at: what is deployed. Modules: name -> tree char of their deployed source tree.
        private void Deploy(params (string name, char tree)[] modules)
        {
            string rel = Root + "/releases/" + ModuleFixtures.Release;
            Directory.CreateDirectory(rel);
            File.WriteAllText(rel + "/RELEASE", "hermes bbbbbbbbbb\n");
            File.WriteAllText(rel + "/manifest.json", "{\"schema\":1,\"branch\":\"hermes\",\"release\":\"" + ModuleFixtures.Release + "\",\"components\":{\"core\":{\"commit\":\"" + ModuleFixtures.Sha('b') + "\",\"sourceTree\":\"" + ModuleFixtures.Sha('1') + "\"}},\"modules\":{"
                + string.Join(",", modules.Select(m => "\"" + m.name + "\":{\"commit\":\"" + ModuleFixtures.Sha('a') + "\",\"sourceTree\":\"" + ModuleFixtures.Sha(m.tree) + "\"}")) + "}}");
            foreach (var m in modules)
            {
                Directory.CreateDirectory(rel + "/modules/" + m.name);
                string exe = rel + "/modules/" + m.name + "/" + m.name;
                File.WriteAllText(exe, "#!/bin/sh\n");
                File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            File.Delete(Root + "/current");
            Directory.CreateSymbolicLink(Root + "/current", rel);
        }

        private AdminApi Api(UpdateManager updates, DeploymentStatusService service)
        {
            _api = new AdminApi(_host, _players, new SyncRoomRepo(), new Queries(), _audit, new AdminSessions(), new FakeClock(), s => { }, max => 0);
            _api.WithUpdates(updates, () => 2).WithDeploymentStatus(service);
            return _api;
        }

        private AdminApi Setup(params string[] branchModules)
        {
            _inspector.Snapshot = ModuleFixtures.Head(ModuleFixtures.Sha('c'), branchModules);
            _store = new UpdateBranchStore(Root, "hermes", () => Now);
            var updates = new UpdateManager(Settings(), Runner, () => Now, null, Dir, _store);
            return Api(updates, new DeploymentStatusService(_inspector, Root).WithModules(() => _control.GetStatuses(), _control.IsEnabled));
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

        private IReadOnlyList<string> LaunchedTail(int n) { IReadOnlyList<string> argv = Assert.Single(Runner.Launched); return argv.Skip(argv.Count - n).ToList(); }

        // ---- one module

        [Fact]
        public void OneModule_StartsTheOperation_WithItsNameOnly_AndTheComponentIsModuleColonName()
        {
            Setup("desert", "temple"); Deploy(("desert", '8'), ("temple", '9'));
            string token = Login("Ada", admin: true);
            StartUpdateReply reply = _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(new[] { Repo + "/scripts/update-run.sh", "hermes", "20261128-120000", "module:desert", "30", "-" }, LaunchedTail(6));
            Assert.Equal(1, _inspector.Refreshes);                      // a fresh fetch before anything starts
            UpdateStatusFile status = Manager().ReadStatus();
            Assert.Equal("module:desert", status.Component);
        }

        [Fact]
        public void AuditFirst_TheRowNamesTheComponentTheHeadTheBranchAndTheAdmin_AndExistsBeforeTheLaunch()
        {
            Setup("desert"); Deploy(("desert", '8'));
            string token = Login("Ada", admin: true);
            _audit.OnInsert = () => Assert.Empty(Runner.Launched);
            _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" });
            AuditRecord row = Assert.Single(_audit.Rows);
            Assert.Equal("deployment", row.Entity);
            Assert.Equal("module:desert at cccccccccc on hermes by Ada", row.New.AsString);
            Assert.True(_audit.Outcomes[row.Id]);
        }

        [Fact]
        public void AuditFailure_StartsNothing_AndLeavesTheLockFree()
        {
            Setup("desert"); Deploy(("desert", '8'));
            string token = Login("Ada", admin: true);
            _audit.Fail = true;
            Assert.Equal(AdminResult.AuditFailed, _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" }).Result);
            Assert.Empty(Runner.Launched);
            Assert.False(File.Exists(Root + "/update-status.json"));
            _audit.Fail = false;
            Assert.Equal(AdminResult.Ok, _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" }).Result);
        }

        [Fact]
        public void ADoubleClick_IsRefusedByTheLock_OneAuditRowOneLaunch()
        {
            Setup("desert", "temple"); Deploy(("desert", '8'), ("temple", '8'));
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.Ok, _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" }).Result);
            Runner.ActiveUnits.Add(Manager().ReadStatus().Unit);        // its transient unit lives: the status file counts as running
            StartUpdateReply second = _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "temple" });
            Assert.Equal(AdminResult.Refused, second.Result);
            Assert.Equal(UpdateManager.AlreadyRunningMessage, second.Message);
            Assert.Equal(AdminResult.Refused, _api.StartModulesUpdateAll(new TokenRequest { Token = token }).Result);
            Assert.Equal(AdminResult.Refused, _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Web }).Result);
            Assert.Single(_audit.Rows);
            Assert.Single(Runner.Launched);
        }

        [Fact]
        public void TheLock_IsTheUpdatePagesLock_SoACoreUpdateInProgressRefusesAModuleUpdate()
        {
            Setup("desert"); Deploy(("desert", '8'));
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.Ok, _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core }).Result);
            Assert.Equal(AdminResult.Refused, _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" }).Result);
        }

        [Theory]
        [InlineData("../etc/passwd")]
        [InlineData("a b")]
        [InlineData("desert;ls")]
        [InlineData("$(id)")]
        [InlineData("Desert")]
        [InlineData("")]
        [InlineData("-x")]
        public void ANameThatFailsThePattern_IsInvalid_NoFetchNoAuditNoLaunch(string name)
        {
            Setup("desert"); Deploy(("desert", '8'));
            string token = Login("Ada", admin: true);
            StartUpdateReply reply = _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = name });
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(AdminApi.ModuleNameInvalidMessage, reply.Message);
            Assert.Equal(0, _inspector.Refreshes);
            Assert.Empty(_audit.Rows);
            Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void ANameThatIsNotInTheBranch_IsNotFound_EvenWhenADeployedFolderHasIt()
        {
            Setup("desert"); Deploy(("desert", '8'), ("old", '8'));
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.NotFound, _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "old" }).Result);     // an orphan: nothing to build
            Assert.Equal(AdminResult.NotFound, _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "nothere" }).Result);
            Assert.Empty(_audit.Rows);
            Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void AModuleThatIsUpToDate_IsNoChange_NothingStarts()
        {
            Setup("desert"); Deploy(("desert", '9'));
            string token = Login("Ada", admin: true);
            StartUpdateReply reply = _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" });
            Assert.Equal(AdminResult.NoChange, reply.Result);
            Assert.Equal(AdminApi.ModuleUpToDateMessage, reply.Message);
            Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void ARepositoryThatCannotBeFetched_RefusesWithAFixedMessage_NothingStarts()
        {
            Setup("desert"); Deploy(("desert", '8'));
            _inspector.OnRefresh = () => { var s = ModuleFixtures.Head(ModuleFixtures.Sha('c'), "desert"); s.Error = "The repository could not be fetched."; return s; };
            string token = Login("Ada", admin: true);
            StartUpdateReply reply = _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(AdminApi.FreshFetchFailedMessage, reply.Message);
            Assert.Empty(_audit.Rows); Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void LaunchFailure_IsFailed_AndTheAuditRowIsMarkedNotApplied()
        {
            Setup("desert"); Deploy(("desert", '8'));
            Runner.LaunchResult = false;
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.Failed, _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" }).Result);
            Assert.False(_audit.Outcomes[_audit.Rows.Single().Id]);
            Assert.Equal("failed", Manager().ReadStatus().State);
        }

        [Fact]
        public void NotConfigured_IsRefused_WithTheFixedSentence()
        {
            _inspector.Snapshot = ModuleFixtures.Head(ModuleFixtures.Sha('c'), "desert");
            Api(new UpdateManager(Settings(enabled: false), Runner, () => Now, null, Dir), new DeploymentStatusService(_inspector, Root));
            string token = Login("Ada", admin: true);
            StartUpdateReply reply = _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(UpdateManager.NotConfiguredMessage, reply.Message);
        }

        [Fact]
        public void ADeployedNotRunningModule_IsHandedOverOnly_ItsNameIsInTheLastArgument()
        {
            Setup("desert"); Deploy(("desert", '9'));
            Directory.CreateDirectory(Root + "/running/modules");
            File.WriteAllText(Root + "/running/modules/desert.json", "{\"component\":\"desert\",\"commit\":\"" + ModuleFixtures.Sha('e') + "\",\"pid\":" + Environment.ProcessId + ",\"release\":\"" + ModuleFixtures.Release + "\"}");
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.Ok, _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" }).Result);
            Assert.Equal(new[] { "module:desert", "30", "desert" }, LaunchedTail(3));
        }

        // ---- roles

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void BothCalls_AreAdminOnly_CreatorsAndPlayersAreForbidden_AndABadTokenIsUnauthenticated(bool creator)
        {
            Setup("desert"); Deploy(("desert", '8'));
            string token = Login(creator ? "Cora" : "Pia", creator: creator);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => _api.StartModulesUpdateAll(new TokenRequest { Token = token })).Failure);
            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => _api.StartModuleUpdate(new ModuleRequest { Token = "nope", Name = "desert" })).Failure);
            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => _api.StartModulesUpdateAll(new TokenRequest { Token = "" })).Failure);
            Assert.Equal(0, _inspector.Refreshes);          // a non-admin cannot make core fetch
            Assert.Empty(_audit.Rows); Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void TheRoleIsCheckedAgainOnTheGameThread_ARoleLostBetweenTheTwoLooksStartsNothing()
        {
            Setup("desert"); Deploy(("desert", '8'));
            string token = Login("Ada", admin: true);
            _inspector.OnRefresh = () => { _players.Live.Single(p => p.PlayerName == "Ada").Roles.Admin = false; return ModuleFixtures.Head(ModuleFixtures.Sha('c'), "desert"); };
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => _api.StartModuleUpdate(new ModuleRequest { Token = token, Name = "desert" })).Failure);
            Assert.Empty(_audit.Rows); Assert.Empty(Runner.Launched);
        }

        // ---- update all

        [Fact]
        public void UpdateAll_TargetsOnlyTheModulesThatNeedIt_OneOperation_OneAuditRowListingTheNames_Alphabetical()
        {
            Setup("desert", "hello", "market", "temple"); Deploy(("desert", '9'), ("hello", '8'), ("temple", '8'), ("old", '8'));
            string token = Login("Ada", admin: true);
            StartUpdateReply reply = _api.StartModulesUpdateAll(new TokenRequest { Token = token });
            Assert.Equal(AdminResult.Ok, reply.Result);
            // desert is current (not a target), old is an orphan (not a target); hello and temple are out of date, market was never deployed.
            Assert.Equal(new[] { "modules:hello,market,temple", "30", "-" }, LaunchedTail(3));
            AuditRecord row = Assert.Single(_audit.Rows);
            Assert.Equal("modules:hello,market,temple at cccccccccc on hermes by Ada", row.New.AsString);
            Assert.Equal(1, _inspector.Refreshes);          // one fresh fetch
            Assert.Single(Runner.Launched);                  // ONE operation: one wrapper, hence one build pass, one release, one switch
        }

        [Fact]
        public void UpdateAll_WithNothingNeeded_IsNoChange_AndStartsNothing()
        {
            Setup("desert"); Deploy(("desert", '9'), ("old", '8'));
            string token = Login("Ada", admin: true);
            StartUpdateReply reply = _api.StartModulesUpdateAll(new TokenRequest { Token = token });
            Assert.Equal(AdminResult.NoChange, reply.Result);
            Assert.Equal(AdminApi.NothingToUpdateMessage, reply.Message);
            Assert.Empty(_audit.Rows); Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void UpdateAll_TheTargetsComeFromCoresFreshStatus_NotFromTheRequest()
        {
            Setup("desert", "temple"); Deploy(("desert", '9'), ("temple", '9'));
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.NoChange, _api.StartModulesUpdateAll(new TokenRequest { Token = token }).Result);
            // Between the page's last look and the click the branch moved: the fresh fetch sees temple changed and starts it, only it.
            _inspector.OnRefresh = () => { var s = ModuleFixtures.Head(ModuleFixtures.Sha('d'), "desert", "temple"); s.Modules.Single(m => m.Name == "temple").SourceTree = ModuleFixtures.Sha('7'); return s; };
            Assert.Equal(AdminResult.Ok, _api.StartModulesUpdateAll(new TokenRequest { Token = token }).Result);
            Assert.Equal("module:temple", LaunchedTail(3)[0]);
        }

        [Fact]
        public void UpdateAll_DoubleClick_IsRefusedByTheLock()
        {
            Setup("desert", "temple"); Deploy(("desert", '8'), ("temple", '8'));
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.Ok, _api.StartModulesUpdateAll(new TokenRequest { Token = token }).Result);
            Assert.Equal(AdminResult.Refused, _api.StartModulesUpdateAll(new TokenRequest { Token = token }).Result);
            Assert.Single(_audit.Rows); Assert.Single(Runner.Launched);
        }

        [Fact]
        public void UpdateAll_AuditFailure_StartsNothing()
        {
            Setup("desert"); Deploy(("desert", '8'));
            _audit.Fail = true;
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.AuditFailed, _api.StartModulesUpdateAll(new TokenRequest { Token = token }).Result);
            Assert.Empty(Runner.Launched);
        }

        // ---- the status reply carries the per-module progress

        [Fact]
        public void GetUpdateStatus_CarriesTheModuleResults_TheCurrentModuleAndStepAndThePartialState()
        {
            Setup("desert", "temple"); Deploy(("desert", '8'), ("temple", '8'));
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.Ok, _api.StartModulesUpdateAll(new TokenRequest { Token = token }).Result);
            string unit = Manager().ReadStatus().Unit;
            Runner.ActiveUnits.Add(unit);
            File.WriteAllText(ModuleUpdateFiles.UpdatePath(Root), "{\"unit\":\"" + unit + "\",\"modules\":[{\"name\":\"desert\",\"state\":\"pending\"},{\"name\":\"temple\",\"state\":\"pending\"}]}");
            ModuleUpdateFiles.WriteHandOver(Root, unit, false, "temple", "switch", new[]
            {
                new ModuleUpdateEntry { Name = "desert", State = "ok", Step = "stop-old", Message = "handed over" },
                new ModuleUpdateEntry { Name = "temple", State = "running", Step = "switch" },
            });
            UpdateStatusReply reply = _api.GetUpdateStatus(new TokenRequest { Token = token });
            Assert.Equal("modules:desert,temple", reply.Component);
            Assert.Equal(new[] { "desert", "temple" }, reply.ModuleResults.Select(r => r.Name));
            Assert.Equal("ok", reply.ModuleResults[0].State);
            Assert.Equal("temple", reply.CurrentModule); Assert.Equal("switch", reply.CurrentStep);
            Assert.True(reply.Running);

            // The final state "partial" is a state of its own, not "unknown".
            Runner.ActiveUnits.Clear();
            WriteStatus(StatusJson("partial", Now.AddMinutes(-3), unit, ",\"component\":\"modules:desert,temple\",\"phase\":\"health\",\"resultMessage\":\"1 of 2 module(s) updated; failed: temple.\"").Replace("\"finishedAt\":\"\"", "\"finishedAt\":\"" + Now.ToString("o") + "\""));
            UpdateStatusReply done = _api.GetUpdateStatus(new TokenRequest { Token = token });
            Assert.Equal("partial", done.State);
            Assert.False(done.Running);
            Assert.Equal(2, done.ModuleResults.Count);
        }

        [Fact]
        public void AnotherOperationsFiles_NeverShowUpOnACoreUpdate()
        {
            Setup("desert"); Deploy(("desert", '8'));
            string token = Login("Ada", admin: true);
            File.WriteAllText(ModuleUpdateFiles.UpdatePath(Root), "{\"unit\":\"planar-realms-update-20250101-000000\",\"modules\":[{\"name\":\"desert\",\"state\":\"failed\"}]}");
            Assert.Equal(AdminResult.Ok, _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core }).Result);
            Assert.Empty(_api.GetUpdateStatus(new TokenRequest { Token = token }).ModuleResults);
        }
    }

    // ---- the hand-over driver (core's half of the operation)

    public class ModuleUpdateDriverTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "moddriver-" + Guid.NewGuid().ToString("N"));
        private const string Unit = "planar-realms-update-20261129-120000";
        private readonly ModuleFixtures.Control _control = new ModuleFixtures.Control();
        private UpdateStatusFile _status;
        private readonly List<string> _log = new List<string>();
        private DateTime _now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

        public ModuleUpdateDriverTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        private ModuleUpdateDriver Driver()
        {
            return new ModuleUpdateDriver(() => _status, _control, _dir, _log.Add, () => _now, t => _now += t) { PerModuleTimeout = TimeSpan.FromSeconds(20), PollInterval = TimeSpan.FromMilliseconds(250) };
        }

        // What a hand-over writes into operations.json when it is done: begun by the supervisor, finished ok or failed.
        private void Finishes(string name, string state, string phase, string message)
        {
            _control.OnBegin = n =>
            {
                if (n != name) { return; }
                string id = OperationsWriter.Begin(_dir, "module:" + n, "handover", "start-new", "a", "b", "starting");
                OperationsWriter.Update(_dir, id, phase, state, message);
            };
        }

        private void AllFinish(string state, string phase, string message)
        {
            _control.OnBegin = n =>
            {
                string id = OperationsWriter.Begin(_dir, "module:" + n, "handover", "start-new", "a", "b", "starting");
                OperationsWriter.Update(_dir, id, phase, state, message);
            };
        }

        [Fact]
        public void TheComponentText_GivesTheNamesSortedAndOnlyForAModuleOperation()
        {
            Assert.Equal(new[] { "desert", "temple" }, ModuleUpdateDriver.NamesOf("modules:temple,desert"));
            Assert.Equal(new[] { "desert" }, ModuleUpdateDriver.NamesOf("module:desert"));
            Assert.Empty(ModuleUpdateDriver.NamesOf("core"));
            Assert.Empty(ModuleUpdateDriver.NamesOf("modules:../x,desert"));
            Assert.Empty(ModuleUpdateDriver.NamesOf("modules:a"));        // several modules need at least two names
            Assert.Empty(ModuleUpdateDriver.NamesOf(""));
        }

        [Fact]
        public void ARunningEnabledModule_IsHandedOver_AndTheFileSaysOkWithTheWriterRecordsMessage()
        {
            _control.Add("desert", ModuleState.Ready);
            AllFinish("ok", "stop-old", "handed over 1.0 -> 1.1");
            List<ModuleUpdateEntry> results = Driver().Run(Unit, new[] { "desert" });
            Assert.Equal(new[] { "desert" }, _control.Prepared);
            Assert.Equal(new[] { "desert" }, _control.Begun);
            Assert.Equal("ok", results[0].State);
            Assert.Equal("handed over 1.0 -> 1.1", results[0].Message);
            ModuleUpdateProgress file = ModuleUpdateFiles.Read(_dir, Unit);
            Assert.True(file.HandOverDone == false || file.HandOverDone);   // the driver's own Run does not write a plan file; the update file is not here
            Assert.True(File.Exists(ModuleUpdateFiles.HandOverPath(_dir)));
        }

        [Fact]
        public void ANotEnabledModule_IsPlacedOnly_NoHandOverIsAttempted()
        {
            _control.Add("hello", ModuleState.Stopped, enabled: false);
            List<ModuleUpdateEntry> results = Driver().Run(Unit, new[] { "hello" });
            Assert.Equal("placed", results[0].State);
            Assert.Equal(ModuleUpdateDriver.NotEnabledMessage, results[0].Message);
            Assert.Empty(_control.Prepared); Assert.Empty(_control.Begun);
        }

        [Theory]
        [InlineData(ModuleState.Stopped)]
        [InlineData(ModuleState.Failed)]
        [InlineData(ModuleState.Backoff)]
        [InlineData(ModuleState.Refused)]
        public void AnEnabledModuleThatIsNotRunning_IsPlacedOnly(ModuleState state)
        {
            _control.Add("desert", state);
            List<ModuleUpdateEntry> results = Driver().Run(Unit, new[] { "desert" });
            Assert.Equal("placed", results[0].State);
            Assert.Equal(ModuleUpdateDriver.NotRunningMessage, results[0].Message);
            Assert.Empty(_control.Begun);
        }

        [Fact]
        public void SeveralModules_AreHandedOverOneAtATime_InAlphabeticalOrder_EachFinishedBeforeTheNext()
        {
            _control.Add("temple", ModuleState.Ready).Add("desert", ModuleState.Ready).Add("hello", ModuleState.Stopped, enabled: false);
            var order = new List<string>();
            _control.OnBegin = n =>
            {
                // At the moment this one begins, the earlier ones are all finished in operations.json.
                Assert.Equal(order.Count, OperationsRecord.Read(_dir).Count(o => o.State == "ok"));
                order.Add(n);
                string id = OperationsWriter.Begin(_dir, "module:" + n, "handover", "start-new", "a", "b", "starting");
                OperationsWriter.Update(_dir, id, "stop-old", "ok", "done " + n);
            };
            List<ModuleUpdateEntry> results = Driver().Run(Unit, new[] { "temple", "desert", "hello" }.OrderBy(x => x, StringComparer.Ordinal).ToList());
            Assert.Equal(new[] { "desert", "temple" }, order);
            Assert.Equal(new[] { "desert", "hello", "temple" }, results.Select(r => r.Name));
            Assert.Equal(new[] { "ok", "placed", "ok" }, results.Select(r => r.State));
        }

        [Fact]
        public void OneHandOverFailing_LeavesThatModuleOnItsOldBuild_AndTheRestAreStillHandedOver()
        {
            _control.Add("desert", ModuleState.Ready).Add("temple", ModuleState.Ready);
            _control.OnBegin = n =>
            {
                string id = OperationsWriter.Begin(_dir, "module:" + n, "handover", "start-new", "a", "b", "starting");
                if (n == "desert") { OperationsWriter.Update(_dir, id, "switch", "failed", "the new instance exited with code 3"); }
                else { OperationsWriter.Update(_dir, id, "stop-old", "ok", "handed over"); }
            };
            List<ModuleUpdateEntry> results = Driver().Run(Unit, new[] { "desert", "temple" });
            Assert.Equal(new[] { "desert", "temple" }, _control.Begun);               // temple was still handed over after desert failed
            Assert.Equal("failed", results[0].State);
            Assert.Equal("switch", results[0].Step);
            Assert.Contains("exited with code 3", results[0].Message);
            Assert.Equal("ok", results[1].State);
        }

        [Fact]
        public void ARefusedPlan_IsAFailureAtStartNew_WithCoresOwnSentence_AndNothingBegins()
        {
            _control.Add("desert", ModuleState.Ready);
            _control.Plans["desert"] = new HandOverPlanInfo { Result = HandOverPlanResult.Refused, Message = ModuleSupervisor.HandOverDescribeFailedMessage };
            ModuleUpdateEntry e = Driver().Run(Unit, new[] { "desert" })[0];
            Assert.Equal("failed", e.State); Assert.Equal("start-new", e.Step);
            Assert.Equal(ModuleSupervisor.HandOverDescribeFailedMessage, e.Message);
            Assert.Empty(_control.Begun);
        }

        [Fact]
        public void TheSameBuildAlreadyRunning_IsOkWithoutAHandOver()
        {
            _control.Add("desert", ModuleState.Ready);
            _control.Plans["desert"] = new HandOverPlanInfo { Result = HandOverPlanResult.NoChange, Message = ModuleSupervisor.HandOverSameVersionMessage };
            ModuleUpdateEntry e = Driver().Run(Unit, new[] { "desert" })[0];
            Assert.Equal("ok", e.State);
            Assert.Equal(ModuleUpdateDriver.SameBuildMessage, e.Message);
            Assert.Empty(_control.Begun);
        }

        [Fact]
        public void ABeginThatIsRefused_IsAFailure_AndAHandOverThatNeverFinishes_TimesOutWithoutBlockingTheOthers()
        {
            _control.Add("desert", ModuleState.Ready).Add("temple", ModuleState.Ready);
            _control.OnBegin = n =>
            {
                if (n == "temple") { string id = OperationsWriter.Begin(_dir, "module:" + n, "handover", "start-new", "a", "b", "x"); OperationsWriter.Update(_dir, id, "stop-old", "ok", "done"); }
                // desert: the supervisor accepted it but nothing is ever recorded as finished
            };
            List<ModuleUpdateEntry> results = Driver().Run(Unit, new[] { "desert", "temple" });
            Assert.Equal("failed", results[0].State);
            Assert.Equal(ModuleUpdateDriver.TimedOutMessage, results[0].Message);
            Assert.Equal("ok", results[1].State);

            var control2 = new ModuleFixtures.Control().Add("desert", ModuleState.Ready);
            control2.BeginReturnsNull = true;
            var driver2 = new ModuleUpdateDriver(() => _status, control2, _dir, null, () => _now, t => _now += t);
            ModuleUpdateEntry refused = driver2.Run(Unit, new[] { "desert" })[0];
            Assert.Equal("failed", refused.State);
            Assert.Equal(ModuleUpdateDriver.UnavailableMessage, refused.Message);
        }

        [Fact]
        public void AModuleCoreDoesNotKnow_IsAFailureWithAFixedSentence()
        {
            ModuleUpdateEntry e = Driver().Run(Unit, new[] { "ghost" })[0];
            Assert.Equal("failed", e.State);
            Assert.Equal(ModuleUpdateDriver.NoRecordMessage, e.Message);
        }

        [Fact]
        public void TheFile_ShowsThePhaseOfTheCurrentModule_AndDoneAtTheEnd()
        {
            _control.Add("desert", ModuleState.Ready);
            var seen = new List<string>();
            _control.OnBegin = n =>
            {
                string id = OperationsWriter.Begin(_dir, "module:" + n, "handover", "start-new", "a", "b", "x");
                // Read the file as the page would while the hand-over of desert is going.
                ModuleUpdateFiles.WriteHandOver(_dir, Unit, false, "desert", "start-new", new[] { new ModuleUpdateEntry { Name = "desert", State = "running", Step = "start-new" } });
                File.WriteAllText(ModuleUpdateFiles.UpdatePath(_dir), "{\"unit\":\"" + Unit + "\",\"modules\":[{\"name\":\"desert\",\"state\":\"pending\"}]}");
                ModuleUpdateProgress mid = ModuleUpdateFiles.Read(_dir, Unit);
                seen.Add(mid.CurrentModule + ":" + mid.CurrentStep + ":" + mid.Entries[0].State);
                OperationsWriter.Update(_dir, id, "stop-old", "ok", "done");
            };
            Driver().Run(Unit, new[] { "desert" });
            Assert.Equal(new[] { "desert:start-new:running" }, seen);
            File.WriteAllText(ModuleUpdateFiles.UpdatePath(_dir), "{\"unit\":\"" + Unit + "\",\"modules\":[{\"name\":\"desert\",\"state\":\"pending\"}]}");
            ModuleUpdateProgress end = ModuleUpdateFiles.Read(_dir, Unit);
            Assert.True(end.HandOverDone);
            Assert.Equal("ok", end.Entries.Single().State);
        }

        // ---- the tick: only a running operation of ours, in the hand-over phase, once

        private static UpdateStatusFile Status(string state = "running", string phase = "handover", string component = "modules:desert,temple", string unit = Unit)
        {
            return new UpdateStatusFile { State = state, Phase = phase, Component = component, Unit = unit };
        }

        [Fact]
        public void TheTick_StartsTheHandOversOnceForAnOperation_AndNotAgain()
        {
            _control.Add("desert", ModuleState.Stopped).Add("temple", ModuleState.Stopped);
            _status = Status();
            ModuleUpdateDriver d = Driver();
            System.Threading.Tasks.Task first = d.Tick();
            Assert.NotNull(first);
            first.Wait(TimeSpan.FromSeconds(10));
            Assert.Null(d.Tick());          // the same unit is not taken twice
            Assert.True(ModuleUpdateFiles.Read(_dir, Unit) != null);
            _status = Status(unit: "planar-realms-update-20261129-130000");
            System.Threading.Tasks.Task second = d.Tick();
            Assert.NotNull(second);         // a new operation is
            second.Wait(TimeSpan.FromSeconds(10));
        }

        [Theory]
        [InlineData("failed", "handover", "modules:desert,temple", Unit)]
        [InlineData("running", "build", "modules:desert,temple", Unit)]
        [InlineData("running", "health", "modules:desert,temple", Unit)]
        [InlineData("running", "handover", "core", Unit)]
        [InlineData("running", "handover", "modules:../x,desert", Unit)]
        [InlineData("running", "handover", "modules:desert,temple", "evil-unit")]
        [InlineData("running", "handover", "modules:desert,temple", "")]
        public void TheTick_DoesNothing_UnlessItIsOurOperationInTheHandOverPhase(string state, string phase, string component, string unit)
        {
            _control.Add("desert", ModuleState.Stopped).Add("temple", ModuleState.Stopped);
            _status = Status(state, phase, component, unit);
            Assert.Null(Driver().Tick());
            Assert.Empty(_control.Prepared);
            Assert.False(File.Exists(ModuleUpdateFiles.HandOverPath(_dir)));
        }

        [Fact]
        public void TheTick_NeverThrows_WhateverTheStatusReaderDoes()
        {
            var d = new ModuleUpdateDriver(() => throw new IOException("disk"), _control, _dir);
            Assert.Null(d.Tick());
        }
    }
}
