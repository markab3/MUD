using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.Deployment;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using Xunit;

namespace MUD.Tests
{
    // Card B of the deploy series: the restart countdown (announced with a fake clock), the abort, StartUpdate by component, the branch setting and
    // SetUpdateBranch. Nothing here runs deploy.sh, systemd-run or a real git: runners are fakes and files live in a temp directory.
    public class CountdownAnnouncerTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

        private class Fixture
        {
            public DateTime Now = T0;
            public CountdownView View;
            public List<string> Said = new List<string>();
            public CountdownAnnouncer Announcer;
            public Fixture() { Announcer = new CountdownAnnouncer(() => View, s => Said.Add(s), () => Now); }
            public void Counting(int seconds, int left, string started = "s1")
            {
                View = new CountdownView { State = "running", Phase = "countdown", StartedAt = started, Seconds = seconds, EndsAtUtc = Now.AddSeconds(left) };
            }
        }

        [Fact]
        public void TheStepsForThirtySeconds_AreThe20_10_5_4_3_2_1()
        {
            Assert.Equal(new[] { 20, 10, 5, 4, 3, 2, 1 }, CountdownAnnouncer.StepsFor(30).ToArray());
        }

        [Fact]
        public void OtherLengths_ScaleTheSteps_AndNeverExceedTheLength()
        {
            Assert.Equal(new[] { 40, 20, 10, 8, 6, 4, 2 }, CountdownAnnouncer.StepsFor(60).ToArray());
            IReadOnlyList<int> ten = CountdownAnnouncer.StepsFor(10);
            Assert.All(ten, s => Assert.InRange(s, 1, 9));
            Assert.Equal(ten.OrderByDescending(x => x).ToArray(), ten.ToArray());
            Assert.Equal(ten.Distinct().Count(), ten.Count);
            Assert.All(CountdownAnnouncer.StepsFor(300), s => Assert.InRange(s, 1, 299));
        }

        [Fact]
        public void TheFirstTick_SaysTheWholeLength_ThenEachStepOnce_WithAFakeClock()
        {
            var f = new Fixture();
            f.Counting(30, 30);
            for (int second = 0; second <= 31; second++)
            {
                f.Now = T0.AddSeconds(second);
                f.Announcer.Tick();
            }
            Assert.Equal(new[]
            {
                "The game will restart for an update in 30 seconds.",
                "The game will restart for an update in 20 seconds.",
                "The game will restart for an update in 10 seconds.",
                "The game will restart for an update in 5 seconds.",
                "The game will restart for an update in 4 seconds.",
                "The game will restart for an update in 3 seconds.",
                "The game will restart for an update in 2 seconds.",
                "The game will restart for an update in 1 second.",
            }, f.Said.ToArray());
        }

        [Fact]
        public void TheTiming_EachStepIsSaidWhenThatManySecondsAreLeft_NotBefore()
        {
            var f = new Fixture();
            f.Counting(30, 30);
            f.Announcer.Tick();
            Assert.Single(f.Said);
            f.Now = T0.AddSeconds(9); f.Announcer.Tick();                  // 21 left: not yet
            Assert.Single(f.Said);
            f.Now = T0.AddSeconds(10); f.Announcer.Tick();                 // 20 left
            Assert.Equal(2, f.Said.Count);
            Assert.EndsWith("in 20 seconds.", f.Said[1]);
            f.Now = T0.AddSeconds(10.5); f.Announcer.Tick();               // the same step again: nothing
            Assert.Equal(2, f.Said.Count);
        }

        [Fact]
        public void ASlowTick_SaysTheClosestStepOnly_NeverALateEarlierOne()
        {
            var f = new Fixture();
            f.Counting(30, 30);
            f.Announcer.Tick();
            f.Now = T0.AddSeconds(26); f.Announcer.Tick();                 // 4 left: 20, 10 and 5 were missed
            Assert.Equal(2, f.Said.Count);
            Assert.EndsWith("in 4 seconds.", f.Said[1]);
            f.Now = T0.AddSeconds(26.2); f.Announcer.Tick();
            Assert.Equal(2, f.Said.Count);
        }

        [Fact]
        public void ACountdownOfTenSeconds_ScalesAndNeverRepeats()
        {
            var f = new Fixture();
            f.Counting(10, 10);
            for (int second = 0; second <= 11; second++) { f.Now = T0.AddSeconds(second); f.Announcer.Tick(); }
            Assert.Equal("The game will restart for an update in 10 seconds.", f.Said[0]);
            Assert.Equal(f.Said.Count, f.Said.Distinct().Count());
            Assert.EndsWith("in 1 second.", f.Said.Last());
        }

        [Fact]
        public void ANewOperation_StartsAFreshCountdown()
        {
            var f = new Fixture();
            f.Counting(30, 30, "first"); f.Announcer.Tick();
            f.View = new CountdownView { State = "ok" }; f.Announcer.Tick();
            f.Now = T0.AddMinutes(5);
            f.Counting(30, 30, "second"); f.Announcer.Tick();
            Assert.Equal(2, f.Said.Count(s => s.EndsWith("in 30 seconds.")));
        }

        [Fact]
        public void Cancelled_IsAnnouncedOnce_AndOnlyAfterACountdownWasSeen()
        {
            var f = new Fixture();
            f.View = new CountdownView { State = "cancelled" };
            f.Announcer.Tick();
            Assert.Empty(f.Said);                                          // a leftover cancelled state from before the start says nothing
            f.Counting(30, 30); f.Announcer.Tick();
            f.View = new CountdownView { State = "cancelled" };
            f.Announcer.Tick(); f.Announcer.Tick();
            Assert.Equal(2, f.Said.Count);
            Assert.Equal(CountdownAnnouncer.CancelledMessage, f.Said[1]);
        }

        [Fact]
        public void NoCountdown_NoMessage_AndAThrowingReaderOrBroadcastIsSwallowed()
        {
            var f = new Fixture();
            f.View = new CountdownView { State = "running", Phase = "build" };
            f.Announcer.Tick();
            Assert.Empty(f.Said);
            f.View = null; f.Announcer.Tick();
            new CountdownAnnouncer(() => throw new InvalidOperationException("x"), s => { }).Tick();
            var angry = new CountdownAnnouncer(() => new CountdownView { State = "running", Phase = "countdown", Seconds = 30, EndsAtUtc = T0.AddSeconds(30), StartedAt = "a" }, s => throw new InvalidOperationException("x"), () => T0);
            angry.Tick();
        }
    }

    public class UpdateBranchStoreTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "branch-store-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        private UpdateBranchStore Store(string def = "hermes") => new UpdateBranchStore(_dir, def, () => new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc));

        [Fact]
        public void WithNoFile_TheConfiguredDefaultApplies()
        {
            EffectiveBranch e = Store("feature/x").Effective();
            Assert.Equal("feature/x", e.Branch);
            Assert.Equal("config default", e.Source);
            Assert.Equal("hermes", Store(null).Effective().Branch);
            Assert.Equal("hermes", Store("--evil").Effective().Branch);   // a bad configured default falls back
        }

        [Fact]
        public void Written_PersistsAcrossANewStoreObject_TheCoreRestart()
        {
            Assert.True(Store().Write("release-1", "Ada"));
            EffectiveBranch e = Store().Effective();                         // a fresh object, as after a core restart
            Assert.Equal("release-1", e.Branch);
            Assert.Equal("set on the website", e.Source);
            Assert.Equal("Ada", e.ChangedBy);
            Assert.Equal("2026-11-29T12:00:00Z", e.ChangedAt);
        }

        [Fact]
        public void TheFile_IsAtomic_Mode600_AndHoldsBranchChangedAtChangedBy()
        {
            Store().Write("release-1", "Ada");
            string path = _dir + "/update-settings.json";
            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)))
            {
                Assert.Equal(new[] { "branch", "changedAt", "changedBy" }, doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray());
            }
        }

        [Theory]
        [InlineData("")]
        [InlineData("-x")]
        [InlineData("a..b")]
        [InlineData("a b")]
        [InlineData("a;b")]
        [InlineData("x.lock")]
        public void AnInvalidBranch_IsNeverWritten(string branch)
        {
            Assert.False(Store().Write(branch, "Ada"));
            Assert.False(File.Exists(_dir + "/update-settings.json"));
        }

        [Fact]
        public void AFileHoldingAnInvalidBranch_OrGarbage_IsIgnored_TheDefaultApplies()
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(_dir + "/update-settings.json", "{\"branch\":\"--upload-pack=x\",\"changedAt\":\"\",\"changedBy\":\"\"}");
            Assert.Equal("hermes", Store().Effective().Branch);
            File.WriteAllText(_dir + "/update-settings.json", "not json");
            Assert.Equal("config default", Store().Effective().Source);
            File.WriteAllText(_dir + "/update-settings.json", new string('x', 10000));
            Assert.Equal("hermes", Store().Effective().Branch);
        }

        [Fact]
        public void ChangedBy_HasNoControlCharacters()
        {
            Store().Write("b", "Ada\nBob\u0007");
            Assert.DoesNotContain("\n", Store().Effective().ChangedBy);
        }
    }

    [Collection("World construction")]
    public class UpdateComponentRpcTests : UpdateFixtureBase
    {
        private class Host : IAdminHost
        {
            public bool Available = true;
            public string StartRoomKey { get { return "t.start"; } }
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { if (!Available) { result = default(T); return false; } result = work(); return true; }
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

        private class FakeBranches : IBranchInspector
        {
            public string Branch { get; private set; } = "hermes";
            public string CachedHeadCommit { get; set; } = "0123456789abcdef0123456789abcdef01234567";
            public IReadOnlyList<string> CachedRemoteBranches { get; set; } = new List<string> { "hermes", "release-1" };
            public HashSet<string> OnRemote = new HashSet<string> { "hermes", "release-1" };
            public bool? Unreachable;
            public List<string> Asked = new List<string>();
            public Action OnAsk;
            public void SetBranch(string branch) { Branch = branch; }
            public bool? BranchExistsOnRemote(string branch) { Asked.Add(branch); OnAsk?.Invoke(); return Unreachable.HasValue ? (bool?)null : OnRemote.Contains(branch); }
        }

        private readonly Host _host = new Host();
        private readonly Audit _audit = new Audit();
        private readonly SyncPlayerRepo _players = new SyncPlayerRepo();
        private readonly FakeBranches _branches = new FakeBranches();
        private AdminApi _api;
        private UpdateBranchStore _store;

        private UpdateManager Updates(int countdown = 0)
        {
            _store = new UpdateBranchStore(Root, "hermes", () => Now);
            var settings = Settings(); settings.CountdownSeconds = countdown;
            return new UpdateManager(settings, Runner, () => Now, null, Dir, _store);
        }

        private AdminApi Api(UpdateManager updates)
        {
            _api = new AdminApi(_host, _players, new SyncRoomRepo(), new Queries(), _audit, new AdminSessions(), new FakeClock(), s => { }, max => 0);
            _api.WithUpdates(updates, () => 2).WithBranchInspector(_branches);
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

        // ---- StartUpdate by component

        [Theory]
        [InlineData(UpdateComponent.Core, "core")]
        [InlineData(UpdateComponent.Web, "web")]
        public void Start_TakesAComponent_TheArgvCarriesItAndTheBranchAndTheCountdown(UpdateComponent component, string word)
        {
            Api(Updates(countdown: 45));
            string token = Login("Ada", admin: true);
            var reply = _api.StartUpdate(new StartUpdateRequest { Token = token, Component = component });
            Assert.Equal(AdminResult.Ok, reply.Result);
            IReadOnlyList<string> argv = Assert.Single(Runner.Launched);
            Assert.Equal(new[] { Repo + "/scripts/update-run.sh", "hermes", "20261128-120000", word, "45" }, argv.Skip(argv.Count - 5).ToArray());
            Assert.DoesNotContain(argv, a => a == "sh" || a == "bash" || a == "-c" || a.Contains("sudo"));
        }

        [Fact]
        public void Start_WithNoComponent_IsInvalid_NoAudit_NothingStarts()
        {
            Api(Updates());
            string token = Login("Ada", admin: true);
            var reply = _api.StartUpdate(new StartUpdateRequest { Token = token });
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(AdminApi.ComponentMissingMessage, reply.Message);
            Assert.Empty(_audit.Rows);
            Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void Start_AuditsFirst_WithTheComponentTheTargetCommitAndTheBranch()
        {
            Api(Updates());
            string token = Login("Ada", admin: true);
            _audit.OnInsert = () => Assert.Empty(Runner.Launched);          // the row exists before anything starts
            _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Web });
            AuditRecord row = Assert.Single(_audit.Rows);
            Assert.Equal("deployment", row.Entity);
            Assert.Equal("update", row.Field);
            Assert.Equal("web at 0123456789 on hermes by Ada", row.New.AsString);
            Assert.True(_audit.Outcomes[row.Id]);
        }

        [Fact]
        public void Start_AuditFailure_StartsNothing_ThenTheLockIsFree()
        {
            Api(Updates());
            string token = Login("Ada", admin: true);
            _audit.Fail = true;
            Assert.Equal(AdminResult.AuditFailed, _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core }).Result);
            Assert.Empty(Runner.Launched);
            _audit.Fail = false;
            Assert.Equal(AdminResult.Ok, _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core }).Result);
        }

        [Fact]
        public void OneOperationAtATime_ASecondStartIsRefused_AndAMarkerOrBranchChangeIsToo()
        {
            Api(Updates());
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.Ok, _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core }).Result);
            var second = _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Web });
            Assert.Equal(AdminResult.Refused, second.Result);
            Assert.Single(_audit.Rows);
            Assert.Single(Runner.Launched);
            Runner.ActiveUnits.Add("planar-realms-update-20261128-120000");     // its unit lives: the status file counts as running
            Assert.Equal(AdminResult.Refused, _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "release-1" }).Result);
        }

        [Fact]
        public void BothNewCalls_AreAdminOnly_CreatorsAndPlayersAreForbidden_AndABadTokenIsUnauthenticated()
        {
            Api(Updates());
            foreach ((bool creator, string name) in new[] { (false, "Pia"), (true, "Cora") })
            {
                string token = Login(name, creator: creator);
                Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core })).Failure);
                Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => _api.AbortUpdate(new TokenRequest { Token = token })).Failure);
                Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "release-1" })).Failure);
            }
            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => _api.AbortUpdate(new TokenRequest { Token = "nope" })).Failure);
            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = "", Branch = "x" })).Failure);
            Assert.Empty(_audit.Rows);
            Assert.Empty(Runner.Launched);
            Assert.Empty(_branches.Asked);          // a non-admin cannot make core ask the remote
            Assert.False(File.Exists(Root + "/update-abort"));
        }

        // ---- abort

        private void CountdownRunning(int secondsLeft, string unit = "planar-realms-update-20261128-115900")
        {
            Runner.ActiveUnits.Add(unit);
            WriteStatus("{\"state\":\"running\",\"ref\":\"hermes\",\"startedAt\":\"" + Now.AddMinutes(-1).ToString("o") + "\",\"finishedAt\":\"\",\"fromRelease\":\"a\",\"toRelease\":\"b\",\"exitCode\":null,\"logPath\":\"x/20261128-115900.log\",\"unit\":\""
                + unit + "\",\"problems\":[],\"component\":\"core\",\"phase\":\"countdown\",\"phaseMessage\":\"restart in 30 s\",\"targetCommit\":\"" + new string('a', 40) + "\",\"countdownEndsAt\":\""
                + Now.AddSeconds(secondsLeft).ToString("yyyy-MM-ddTHH:mm:ssZ") + "\",\"countdownSeconds\":30,\"resultMessage\":\"\"}");
        }

        [Fact]
        public void Abort_DuringTheCountdown_AuditsFirst_ThenWritesTheMarkerNamingTheUnit()
        {
            CountdownRunning(20);
            Api(Updates());
            string token = Login("Ada", admin: true);
            _audit.OnInsert = () => Assert.False(File.Exists(Root + "/update-abort"));
            var reply = _api.AbortUpdate(new TokenRequest { Token = token });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("planar-realms-update-20261128-115900", File.ReadAllText(Root + "/update-abort").Trim());
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Root + "/update-abort"));
            AuditRecord row = Assert.Single(_audit.Rows);
            Assert.Equal("deployment", row.Entity);
            Assert.Equal("update-abort", row.Field);
            Assert.True(_audit.Outcomes[row.Id]);
        }

        [Fact]
        public void Abort_WithNoCountdown_IsRefused_NoAuditNoMarker()
        {
            Api(Updates());
            string token = Login("Ada", admin: true);
            var reply = _api.AbortUpdate(new TokenRequest { Token = token });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(UpdateManager.NothingToAbortMessage, reply.Message);
            Assert.Empty(_audit.Rows);
            Assert.False(File.Exists(Root + "/update-abort"));
        }

        [Fact]
        public void Abort_JustBeforeTheRestart_IsTooLate()
        {
            CountdownRunning(1);
            Api(Updates());
            string token = Login("Ada", admin: true);
            var reply = _api.AbortUpdate(new TokenRequest { Token = token });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(UpdateManager.AbortTooLateMessage, reply.Message);
            Assert.Empty(_audit.Rows);
        }

        [Fact]
        public void Abort_AuditFailure_WritesNoMarker()
        {
            CountdownRunning(20);
            Api(Updates());
            string token = Login("Ada", admin: true);
            _audit.Fail = true;
            Assert.Equal(AdminResult.AuditFailed, _api.AbortUpdate(new TokenRequest { Token = token }).Result);
            Assert.False(File.Exists(Root + "/update-abort"));
        }

        [Fact]
        public void TheStatus_ShowsThePhase_TheCountdown_AndCanAbort()
        {
            CountdownRunning(20);
            Api(Updates());
            string token = Login("Ada", admin: true);
            UpdateStatusReply reply = _api.GetUpdateStatus(new TokenRequest { Token = token });
            Assert.Equal("core", reply.Component);
            Assert.Equal("countdown", reply.Phase);
            Assert.Equal(30, reply.CountdownSeconds);
            Assert.NotEmpty(reply.CountdownEndsAt);
            Assert.True(reply.CanAbort);
            Assert.True(reply.Running);
            Assert.Equal("hermes", reply.Branch);
            Assert.Equal("config default", reply.BranchSource);
            Assert.Equal(new[] { "hermes", "release-1" }, reply.RemoteBranches.ToArray());
            Assert.Equal(30, reply.ConfiguredCountdownSeconds);
        }

        [Theory]
        [InlineData(0, 30)]
        [InlineData(5, 10)]
        [InlineData(10, 10)]
        [InlineData(45, 45)]
        [InlineData(300, 300)]
        [InlineData(9999, 300)]
        [InlineData(-3, 30)]
        public void TheCountdownLength_IsClampedTo10Through300_DefaultThirty(int configured, int expected)
        {
            Assert.Equal(expected, Updates(configured).CountdownSeconds);
        }

        [Theory]
        [InlineData("cancelled")]
        [InlineData("up_to_date")]
        public void TheNewFinalStates_AreReadBack(string state)
        {
            WriteStatus(StatusJson(state, Now.AddMinutes(-5)));
            Api(Updates());
            string token = Login("Ada", admin: true);
            UpdateStatusReply reply = _api.GetUpdateStatus(new TokenRequest { Token = token });
            Assert.Equal(state, reply.State);
            Assert.False(reply.Running);
            Assert.False(reply.CanAbort);
        }

        // ---- the branch

        [Fact]
        public void SetBranch_Ok_AuditsFirst_Persists_TellsTheInspector_AndBuildsAndRestartsNothing()
        {
            Api(Updates());
            string token = Login("Ada", admin: true);
            _audit.OnInsert = () => Assert.False(File.Exists(Root + "/update-settings.json"));
            var reply = _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "release-1" });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("release-1", reply.Branch);
            Assert.Equal("set on the website", reply.BranchSource);
            AuditRecord row = Assert.Single(_audit.Rows);
            Assert.Equal("deployment", row.Entity);
            Assert.Equal("branch", row.Field);
            Assert.Equal("hermes", row.Old.AsString);
            Assert.Equal("release-1", row.New.AsString);
            Assert.True(_audit.Outcomes[row.Id]);
            Assert.Equal("release-1", new UpdateBranchStore(Root, "hermes").Effective().Branch);     // survives a restart of core
            Assert.Equal("release-1", _branches.Branch);
            Assert.Empty(Runner.Launched);                                  // nothing was built or restarted
            Assert.False(File.Exists(Root + "/update-status.json"));        // and no operation record was begun
            Assert.False(File.Exists(Root + "/operations.json"));
        }

        [Fact]
        public void AfterTheChange_TheStatusAndTheNextUpdateUseTheNewBranch_ARestartedCoreToo()
        {
            UpdateManager updates = Updates();
            Api(updates);
            string token = Login("Ada", admin: true);
            _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "release-1" });
            Assert.Equal("release-1", _api.GetUpdateStatus(new TokenRequest { Token = token }).Branch);
            Assert.Equal("set on the website", _api.GetUpdateStatus(new TokenRequest { Token = token }).BranchSource);
            _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Web });
            Assert.Contains("release-1", Runner.Launched[0]);
            var restarted = new UpdateManager(Settings(), Runner, () => Now, null, Dir, new UpdateBranchStore(Root, "hermes"));
            Assert.Equal("release-1", restarted.Ref);
            Assert.Equal("set on the website", restarted.BranchSource);
        }

        [Theory]
        [InlineData("")]
        [InlineData("-x")]
        [InlineData("--upload-pack=evil")]
        [InlineData("a..b")]
        [InlineData("a b")]
        [InlineData("a;b")]
        [InlineData("$(id)")]
        [InlineData("a\nb")]
        public void SetBranch_AnInvalidName_IsInvalid_BeforeTheRemoteIsAsked_NoAudit_NoFile(string branch)
        {
            Api(Updates());
            string token = Login("Ada", admin: true);
            var reply = _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = branch });
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(AdminApi.BranchInvalidMessage, reply.Message);
            Assert.Empty(_branches.Asked);
            Assert.Empty(_audit.Rows);
            Assert.False(File.Exists(Root + "/update-settings.json"));
        }

        [Fact]
        public void SetBranch_TooLong_IsInvalid()
        {
            Api(Updates());
            string token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.Invalid, _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = new string('a', 101) }).Result);
            Assert.Equal(AdminResult.NoChange, _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "hermes" }).Result);
        }

        [Fact]
        public void SetBranch_ThatDoesNotExistOnTheRemote_IsNotFound_NothingChanges()
        {
            Api(Updates());
            string token = Login("Ada", admin: true);
            var reply = _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "nope" });
            Assert.Equal(AdminResult.NotFound, reply.Result);
            Assert.Equal(AdminApi.BranchNotFoundMessage, reply.Message);
            Assert.Empty(_audit.Rows);
            Assert.False(File.Exists(Root + "/update-settings.json"));
            Assert.Equal("hermes", _branches.Branch);
        }

        [Fact]
        public void SetBranch_WhenTheRemoteCannotBeAsked_FailsWithAFixedMessage_NothingChanges()
        {
            Api(Updates());
            string token = Login("Ada", admin: true);
            _branches.Unreachable = true;
            var reply = _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "release-1" });
            Assert.Equal(AdminResult.Failed, reply.Result);
            Assert.Equal(AdminApi.BranchRemoteUnreachableMessage, reply.Message);
            Assert.Empty(_audit.Rows);
        }

        [Fact]
        public void SetBranch_WhileAnOperationRuns_IsRefused_RemoteNotAsked()
        {
            CountdownRunning(20);
            Api(Updates());
            string token = Login("Ada", admin: true);
            var reply = _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "release-1" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(AdminApi.BranchBusyMessage, reply.Message);
            Assert.Empty(_branches.Asked);
            Assert.Empty(_audit.Rows);
        }

        [Fact]
        public void SetBranch_AnOperationThatStartsWhileTheRemoteIsAsked_IsStillRefused()
        {
            UpdateManager updates = Updates();
            Api(updates);
            string token = Login("Ada", admin: true);
            _branches.OnAsk = () => Assert.Equal(StartUpdateResult.Started, updates.Reserve());     // an update takes the reservation meanwhile
            var reply = _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "release-1" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Empty(_audit.Rows);
            Assert.False(File.Exists(Root + "/update-settings.json"));
        }

        [Fact]
        public void SetBranch_AuditFailure_ChangesNothing_AndFreesTheLock()
        {
            UpdateManager updates = Updates();
            Api(updates);
            string token = Login("Ada", admin: true);
            _audit.Fail = true;
            Assert.Equal(AdminResult.AuditFailed, _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "release-1" }).Result);
            Assert.False(File.Exists(Root + "/update-settings.json"));
            Assert.Equal("hermes", _branches.Branch);
            _audit.Fail = false;
            Assert.Equal(AdminResult.Ok, _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "release-1" }).Result);
        }

        [Fact]
        public void SetBranch_NotConfigured_IsRefused_WithTheFixedMessage()
        {
            Api(new UpdateManager(Settings(enabled: false), Runner, () => Now, null, Dir, new UpdateBranchStore(Root, "hermes")));
            string token = Login("Ada", admin: true);
            var reply = _api.SetUpdateBranch(new SetUpdateBranchRequest { Token = token, Branch = "release-1" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(UpdateManager.NotConfiguredMessage, reply.Message);
        }

        [Fact]
        public void NoRequestFieldReachesACommandLineOrPath_TheBranchIsOnlyEverTheStoredValue()
        {
            Assert.Equal(new[] { "Branch", "Token" }, typeof(SetUpdateBranchRequest).GetProperties().Select(p => p.Name).Except(new[] { "Parser", "Descriptor" }).OrderBy(n => n).ToArray());
            Api(Updates());
            string token = Login("Ada", admin: true);
            _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core });
            Assert.Equal("hermes", Runner.Launched[0][Runner.Launched[0].Count - 4]);   // the branch argument is core's effective branch
        }
    }

    public class RepoInspectorBranchTests : DeployTempBase
    {
        private string MakeRepo(string name)
        {
            string repo = Dir + "/" + name;
            Directory.CreateDirectory(repo);
            RunGit(repo, "init", "-q", "-b", "hermes");
            Put(repo, "MUD.Main/a.txt", "a");
            Put(repo, "MUD.Web/a.txt", "a");
            Put(repo, "MUD.Telnet/a.txt", "a");
            Put(repo, "MUD.Telnet.Host/a.txt", "a");
            Put(repo, "MUD.Core/a.txt", "a");
            RunGit(repo, "add", "-A"); RunGit(repo, "commit", "-q", "-m", "First line of the subject\n\nbody text\x01");
            RunGit(repo, "branch", "release-1");
            return repo;
        }

        [Fact]
        public void TheHeadSubject_IsTheFirstLineOnly_WithNoControlCharacters()
        {
            string repo = MakeRepo("origin");
            RepoInspector inspector = new RepoInspector(new SystemGitRunner(), Root, repo, null, "hermes");
            RepoSnapshot s = inspector.Refresh();
            Assert.Equal("First line of the subject", s.HeadSubject);
        }

        [Fact]
        public void RemoteBranches_AreListedAfterARefresh_SortedAndValid()
        {
            string repo = MakeRepo("origin");
            RepoInspector inspector = new RepoInspector(new SystemGitRunner(), Root, repo, null, "hermes");
            Assert.Empty(inspector.CachedRemoteBranches);
            inspector.Refresh();
            Assert.Equal(new[] { "hermes", "release-1" }, inspector.CachedRemoteBranches.ToArray());
        }

        [Fact]
        public void BranchExistsOnRemote_AnswersTrueFalse_AndNullWhenTheRemoteIsGone()
        {
            string repo = MakeRepo("origin");
            RepoInspector inspector = new RepoInspector(new SystemGitRunner(), Root, repo, null, "hermes");
            Assert.True(inspector.BranchExistsOnRemote("release-1"));
            Assert.False(inspector.BranchExistsOnRemote("nope"));
            Assert.False(inspector.BranchExistsOnRemote("release"));          // a prefix is not a match
            Assert.Null(inspector.BranchExistsOnRemote("-x"));
            Assert.Null(inspector.BranchExistsOnRemote("a..b"));
            Assert.Null(new RepoInspector(new SystemGitRunner(), Root, Dir + "/missing", null, "hermes").BranchExistsOnRemote("hermes"));
        }

        [Fact]
        public void SetBranch_SwitchesWhatTheNextRefreshReads()
        {
            string repo = MakeRepo("origin");
            RunGit(repo, "checkout", "-q", "release-1");
            Put(repo, "MUD.Web/b.txt", "b"); Commit(repo, "on release-1");
            RunGit(repo, "checkout", "-q", "hermes");
            RepoInspector inspector = new RepoInspector(new SystemGitRunner(), Root, repo, null, "hermes");
            RepoSnapshot first = inspector.Refresh();
            inspector.SetBranch("release-1");
            Assert.Equal("release-1", inspector.Branch);
            Assert.False(inspector.Current.HasData);                          // the old branch's data is gone, not shown under the new name
            RepoSnapshot second = inspector.Refresh();
            Assert.Equal("release-1", second.Branch);
            Assert.NotEqual(first.HeadCommit, second.HeadCommit);
            Assert.Equal("on release-1", second.HeadSubject);
            inspector.SetBranch("--evil");
            Assert.Equal("release-1", inspector.Branch);                      // an invalid name is ignored
        }

        protected string Commit(string repo, string message) { RunGit(repo, "add", "-A"); RunGit(repo, "commit", "-q", "-m", message); return RunGit(repo, "rev-parse", "HEAD"); }
    }
}
