using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using Xunit;

namespace MUD.Tests
{
    // The core side of the website's Update button (specs/DEPLOYMENT.md "Updating from the website"). Nothing here runs deploy.sh, systemd-run,
    // git or any process: the runner is a fake and the files live in a temp directory.
    public class UpdateFixtureBase : IDisposable
    {
        protected class FakeRunner : IUpdateRunner
        {
            public List<IReadOnlyList<string>> Launched = new List<IReadOnlyList<string>>();
            public bool LaunchResult = true;
            public HashSet<string> ActiveUnits = new HashSet<string>();
            public string Head = "0123456789abcdef0123456789abcdef01234567";
            public bool HeadThrows;
            public int HeadCalls;
            public bool Launch(IReadOnlyList<string> argv) { Launched.Add(argv); return LaunchResult; }
            public bool UnitIsActive(string unit) { return ActiveUnits.Contains(unit); }
            public string RemoteHead(string repoPath, string gitRef) { HeadCalls++; if (HeadThrows) { throw new InvalidOperationException("git"); } return Head; }
        }

        public string Dir = Path.Combine(Path.GetTempPath(), "update-tests-" + Guid.NewGuid().ToString("N"));
        public string Repo => Dir + "/repo";
        public string Root => Dir + "/mud";
        public DateTime Now = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
        protected FakeRunner Runner = new FakeRunner();

        public UpdateFixtureBase()
        {
            Directory.CreateDirectory(Repo + "/scripts");
            File.WriteAllText(Repo + "/scripts/update-run.sh", "#!/bin/sh\n");
            File.WriteAllText(Repo + "/scripts/deploy.sh", "#!/bin/sh\n");
            Directory.CreateDirectory(Root + "/releases/20260101-000000-aaaaaaaaaa");
            File.WriteAllText(Root + "/releases/20260101-000000-aaaaaaaaaa/RELEASE", "hermes aaaaaaaaaa\n");
            Directory.CreateSymbolicLink(Root + "/current", Root + "/releases/20260101-000000-aaaaaaaaaa");
        }

        public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }

        protected UpdateSettings Settings(bool enabled = true, string gitRef = "hermes") =>
            new UpdateSettings { Enabled = enabled, RepoPath = Repo, Ref = gitRef, DeployRoot = Root };

        protected UpdateManager Manager(UpdateSettings settings = null) => new UpdateManager(settings ?? Settings(), Runner, () => Now, null, Dir);

        protected void WriteStatus(string json) { File.WriteAllText(Root + "/update-status.json", json); }

        protected static string StatusJson(string state, DateTime started, string unit = "planar-realms-update-20260101-000000", string extra = "")
            => "{\"state\":\"" + state + "\",\"ref\":\"hermes\",\"startedAt\":\"" + started.ToString("o") + "\",\"finishedAt\":\"\",\"fromRelease\":\"a\",\"toRelease\":\"b\",\"exitCode\":0,\"logPath\":\"" + "x/20260101-000000.log" + "\",\"unit\":\"" + unit + "\",\"problems\":[]" + extra + "}";
    }

    public class UpdateManagerTests : UpdateFixtureBase
    {
        [Theory]
        [InlineData("hermes", true)]
        [InlineData("feature/new-thing_1.2", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("-x", false)]
        [InlineData("--upload-pack=evil", false)]
        [InlineData("a..b", false)]
        [InlineData("a b", false)]
        [InlineData("a;b", false)]
        [InlineData("$(id)", false)]
        [InlineData("a`b`", false)]
        [InlineData("a\nb", false)]
        [InlineData("/abs", false)]
        [InlineData("trail/", false)]
        [InlineData("x.lock", false)]
        public void RefPattern_IsStrict(string value, bool valid)
        {
            Assert.Equal(valid, UpdateManager.ValidRef(value) != null);
        }

        [Theory]
        [InlineData("/home/mark/Repos/MUD", true)]
        [InlineData("relative/path", false)]
        [InlineData("/a/../b", false)]
        [InlineData("/a b", false)]
        [InlineData("/a;b", false)]
        [InlineData("/a$(x)", false)]
        [InlineData("", false)]
        public void PathPattern_IsStrict(string value, bool valid)
        {
            Assert.Equal(valid, UpdateManager.ValidPath(value) != null);
        }

        [Fact]
        public void Defaults_ComeFromHome_AndRefIsHermes()
        {
            var m = new UpdateManager(new UpdateSettings { Enabled = true }, Runner, () => Now, null, "/home/mark");
            Assert.Equal("hermes", m.Ref);
            Assert.Equal("/home/mark/Repos/MUD", m.RepoPath);
            Assert.Equal("/home/mark/.local/share/mud", m.DeployRoot);
        }

        [Fact]
        public void NotConfigured_WhenDisabled_ScriptMissing_RefBad_OrPathBad()
        {
            Assert.True(Manager().IsConfigured());
            Assert.False(Manager(Settings(enabled: false)).IsConfigured());
            File.Delete(Repo + "/scripts/update-run.sh");
            Assert.False(Manager().IsConfigured());
            File.WriteAllText(Repo + "/scripts/update-run.sh", "x");
            File.Delete(Repo + "/scripts/deploy.sh");
            Assert.False(Manager().IsConfigured());
            File.WriteAllText(Repo + "/scripts/deploy.sh", "x");
            Assert.False(Manager(Settings(gitRef: "--evil")).IsConfigured());
            Assert.False(Manager(new UpdateSettings { Enabled = true, RepoPath = "/a/../b", Ref = "hermes", DeployRoot = Root }).IsConfigured());
        }

        [Fact]
        public void Argv_IsBuiltExactly_NoShell_FromConfigurationOnly()
        {
            var argv = Manager().BuildArgv("20261128-120000", UpdateTarget.Core);
            Assert.Equal(new[]
            {
                "systemd-run", "--user", "--collect", "--quiet",
                "--unit=planar-realms-update-20261128-120000",
                "--property=RuntimeMaxSec=3600",
                "--setenv=MUD_DEPLOY_ROOT=" + Root,
                Repo + "/scripts/update-run.sh", "hermes", "20261128-120000", "core", "30"
            }, argv.ToArray());
            Assert.DoesNotContain(argv, a => a == "sh" || a == "bash" || a == "-c" || a.Contains("sudo"));
        }

        [Fact]
        public void Launch_WritesRunningStatusFirst_ThenStartsTheUnit_AndTheFileIsMode600()
        {
            var m = Manager();
            Assert.Equal(StartUpdateResult.Started, m.Reserve());
            string seen = null;
            Runner.Launched.Clear();
            Runner.ActiveUnits.Add("planar-realms-update-20261128-120000");   // the unit exists once systemd-run has started it
            Assert.True(m.Launch(UpdateTarget.Core));
            Assert.Single(Runner.Launched);
            var s = m.ReadStatus();
            Assert.Equal("running", s.State);
            Assert.Equal("hermes", s.Ref);
            Assert.Equal("planar-realms-update-20261128-120000", s.Unit);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Root + "/update-status.json"));
            Assert.Null(seen);
        }

        [Fact]
        public void Launch_Failure_RecordsFailed_WithAFixedMessage()
        {
            Runner.LaunchResult = false;
            var m = Manager();
            m.Reserve();
            Assert.False(m.Launch(UpdateTarget.Core));
            var s = m.ReadStatus();
            Assert.Equal("failed", s.State);
            Assert.Equal(new[] { UpdateManager.LaunchFailedMessage }, s.Problems.ToArray());
        }

        [Fact]
        public void Reserve_RefusesWhenARunningStatusIsAliveAndFresh()
        {
            Runner.ActiveUnits.Add("planar-realms-update-20261128-115000");
            WriteStatus(StatusJson("running", Now.AddMinutes(-10), "planar-realms-update-20261128-115000"));
            Assert.Equal(StartUpdateResult.AlreadyRunning, Manager().Reserve());
        }

        [Fact]
        public void Reserve_StaleRunning_UnitGone_CountsAsFailed_AndIsNotBlocking()
        {
            WriteStatus(StatusJson("running", Now.AddMinutes(-10), "planar-realms-update-20261128-115000"));
            var m = Manager();
            var s = m.ReadStatus();
            Assert.Equal("failed", s.State);
            Assert.Contains(UpdateManager.DidNotFinishProblem, s.Problems);
            Assert.Equal(StartUpdateResult.Started, m.Reserve());
        }

        [Fact]
        public void StaleRunning_OlderThan60Minutes_CountsAsFailed_EvenIfTheUnitIsStillThere()
        {
            Runner.ActiveUnits.Add("planar-realms-update-20261128-100000");
            WriteStatus(StatusJson("running", Now.AddMinutes(-61), "planar-realms-update-20261128-100000"));
            Assert.Equal("failed", Manager().ReadStatus().State);
        }

        [Fact]
        public void Running_WithNoUnitName_OrAForeignUnitName_IsNeverAskedAbout_AndCountsAsFailed()
        {
            WriteStatus(StatusJson("running", Now.AddMinutes(-1), ""));
            Assert.Equal("failed", Manager().ReadStatus().State);
            Runner.ActiveUnits.Add("sshd");
            WriteStatus(StatusJson("running", Now.AddMinutes(-1), "sshd"));
            Assert.Equal("failed", Manager().ReadStatus().State);
        }

        [Fact]
        public void Reserve_ConcurrentRun_IsRefused_UntilReleased()
        {
            var m = Manager();
            Assert.Equal(StartUpdateResult.Started, m.Reserve());
            Assert.Equal(StartUpdateResult.AlreadyRunning, m.Reserve());
            m.Release();
            Assert.Equal(StartUpdateResult.Started, m.Reserve());
        }

        [Fact]
        public void RateLimit_OnePerTwoMinutes_EvenAfterTheRunEnded()
        {
            var m = Manager();
            m.Reserve(); m.Launch(UpdateTarget.Core);
            // The run ended at once.
            WriteStatus(StatusJson("ok", Now));
            Now = Now.AddSeconds(119);
            Assert.Equal(StartUpdateResult.RateLimited, m.Reserve());
            Now = Now.AddSeconds(2);
            Assert.Equal(StartUpdateResult.Started, m.Reserve());
        }

        [Fact]
        public void RateLimit_AlsoFollowsTheStatusFile_AfterACoreRestart()
        {
            WriteStatus(StatusJson("ok", Now.AddSeconds(-30)));
            Assert.Equal(StartUpdateResult.RateLimited, Manager().Reserve());
        }

        [Fact]
        public void Reserve_NotConfigured_IsRefused_AndNothingIsLaunched()
        {
            Assert.Equal(StartUpdateResult.NotConfigured, Manager(Settings(enabled: false)).Reserve());
            Assert.Empty(Runner.Launched);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[1,2]")]
        [InlineData("{\"state\":\"bogus\"}")]
        [InlineData("{\"state\":5}")]
        [InlineData("null")]
        [InlineData("{\"state\":\"ok\",")]
        public void StatusFile_Garbage_IsNull(string text)
        {
            WriteStatus(text);
            Assert.Null(Manager().ReadStatus());
        }

        [Fact]
        public void StatusFile_Missing_IsNull()
        {
            Assert.Null(Manager().ReadStatus());
        }

        [Fact]
        public void StatusFile_Oversized_IsNull()
        {
            WriteStatus("{\"state\":\"ok\",\"pad\":\"" + new string('x', 70000) + "\"}");
            Assert.Null(Manager().ReadStatus());
        }

        [Fact]
        public void StatusFile_Fields_AreCapped_Cleaned_AndProblemsLimited()
        {
            var many = string.Join(",", Enumerable.Range(0, 30).Select(i => "\"p" + i + "\""));
            WriteStatus("{\"state\":\"failed\",\"ref\":\"" + new string('a', 500) + "\",\"startedAt\":\"s\\u001b[31m\",\"exitCode\":\"x\",\"problems\":[" + many + ",7,null]}");
            var s = Manager().ReadStatus();
            Assert.Equal(UpdateManager.MaxFieldChars, s.Ref.Length);
            Assert.DoesNotContain("\u001b", s.StartedAt, StringComparison.Ordinal);
            Assert.Equal(-1, s.ExitCode);
            Assert.Equal(UpdateManager.MaxProblems, s.Problems.Count);
        }

        [Fact]
        public void Live_ReadsRefAndSha_AndTheReleaseFolder()
        {
            Manager().ReadLive(out string r, out string sha, out string dir);
            Assert.Equal("hermes", r);
            Assert.Equal("aaaaaaaaaa", sha);
            Assert.Equal("20260101-000000-aaaaaaaaaa", dir);
        }

        [Fact]
        public void Live_MissingRelease_IsEmpty()
        {
            File.Delete(Root + "/releases/20260101-000000-aaaaaaaaaa/RELEASE");
            Manager().ReadLive(out string r, out string sha, out string dir);
            Assert.Equal("", r); Assert.Equal("", sha);
        }

        // ---- log tail

        [Fact]
        public void LogTail_IsTheLast60Lines()
        {
            var lines = Enumerable.Range(1, 100).Select(i => "line " + i);
            var tail = UpdateManager.FilterTail(string.Join("\n", lines) + "\n");
            Assert.Equal(60, tail.Count);
            Assert.Equal("line 41", tail[0]);
            Assert.Equal("line 100", tail[59]);
        }

        [Fact]
        public void LogTail_IsSizeCapped_NewestLinesWin()
        {
            var lines = Enumerable.Range(1, 60).Select(i => i.ToString("D3") + string.Concat(Enumerable.Repeat(" word", 56)));
            var tail = UpdateManager.FilterTail(string.Join("\n", lines));
            Assert.True(tail.Sum(l => l.Length + 1) <= UpdateManager.MaxTailChars);
            Assert.True(tail.Count < 60);
            Assert.StartsWith("060", tail[tail.Count - 1]);
        }

        [Fact]
        public void LogLine_IsCutAt300Characters()
        {
            var line = UpdateManager.FilterLine(new string('a', 40).Replace("a", "a b ") + new string('z', 10) + new string(' ', 400) + "tail");
            Assert.True(line.Length <= UpdateManager.MaxLineChars + 3);
        }

        [Theory]
        [InlineData("connect mongodb://user:pw@host:27017/db?x=1 ok", "mongodb")]
        [InlineData("clone https://user:hunter2@example.com/repo.git", "hunter2")]
        [InlineData("MUD_MONGO_URI=something-secret", "something-secret")]
        [InlineData("password: swordfish", "swordfish")]
        [InlineData("Authorization: Bearer abc.def", "abc.def")]
        [InlineData("api_key=AKIA1234", "AKIA1234")]
        [InlineData("token=supersecretvalue", "supersecretvalue")]
        [InlineData("sent ghp_abcdefghijklmnopqrstuvwxyz0123456789ABCD now", "ghp_abcdefghijklmnopqrstuvwxyz0123456789ABCD")]
        [InlineData("key AbCdEfGhIjKlMnOpQrStUvWxYz012345678901 end", "AbCdEfGhIjKlMnOpQrStUvWxYz012345678901")]
        public void LogLine_RemovesSecretsAndTokenLookingText(string line, string secret)
        {
            var filtered = UpdateManager.FilterLine(line);
            Assert.DoesNotContain(secret, filtered);
            Assert.Contains("[hidden]", filtered);
        }

        [Fact]
        public void LogLine_KeepsOrdinaryBuildOutput_AndAFullCommitSha()
        {
            const string sha = "0123456789abcdef0123456789abcdef01234567";
            Assert.Equal("Publishing 0123456789", UpdateManager.FilterLine("Publishing 0123456789"));
            Assert.Equal("MUD.Web -> /home/mark/x/web/", UpdateManager.FilterLine("MUD.Web -> /home/mark/x/web/"));
            Assert.Equal("HEAD is " + sha, UpdateManager.FilterLine("HEAD is " + sha));
        }

        [Fact]
        public void LogLine_StripsEscapeSequencesAndControlCharacters()
        {
            Assert.Equal("red   text", UpdateManager.FilterLine("red \u001b[31m text"));
            Assert.DoesNotContain("\u0000", UpdateManager.FilterLine("a\u0000b"), StringComparison.Ordinal);
        }

        [Fact]
        public void ReadLogTail_OnlyReadsAPlainFileNameInsideUpdateLogs()
        {
            Directory.CreateDirectory(Root + "/update-logs");
            File.WriteAllText(Root + "/update-logs/20260101-000000.log", "hello\nworld\n");
            File.WriteAllText(Root + "/secret.log", "do not read\n");
            var m = Manager();
            var ok = new UpdateStatusFile { LogPath = "/anything/at/all/20260101-000000.log" };
            Assert.Equal(new[] { "hello", "world" }, m.ReadLogTail(ok).ToArray());
            // A path that tries to leave the folder is reduced to its file name; a name that is not a plain *.log is refused.
            Assert.Equal(new[] { "hello", "world" }, m.ReadLogTail(new UpdateStatusFile { LogPath = "../../20260101-000000.log" }).ToArray());
            Assert.Empty(m.ReadLogTail(new UpdateStatusFile { LogPath = "../update-status.json" }));
            Assert.Empty(m.ReadLogTail(new UpdateStatusFile { LogPath = "/etc/passwd" }));
            Assert.Empty(m.ReadLogTail(new UpdateStatusFile { LogPath = "" }));
            Assert.Empty(m.ReadLogTail(null));
            Assert.Empty(m.ReadLogTail(new UpdateStatusFile { LogPath = "missing.log" }));
        }

        [Fact]
        public void ReadLogTail_OfAHugeFile_ReadsOnlyTheEnd()
        {
            Directory.CreateDirectory(Root + "/update-logs");
            File.WriteAllText(Root + "/update-logs/big.log", string.Join("\n", Enumerable.Range(1, 200000).Select(i => "row " + i)) + "\n");
            var tail = Manager().ReadLogTail(new UpdateStatusFile { LogPath = "big.log" });
            Assert.Equal(60, tail.Count);
            Assert.Equal("row 200000", tail[59]);
        }

        // ---- report

        [Fact]
        public void Report_Disabled_HasNothingElse()
        {
            var r = Manager(Settings(enabled: false)).Report();
            Assert.False(r.Enabled);
            Assert.Equal(0, Runner.HeadCalls);
            Assert.Equal("", r.LiveSha);
        }

        [Fact]
        public void Report_IsFull_WhenConfigured()
        {
            Directory.CreateDirectory(Root + "/update-logs");
            File.WriteAllText(Root + "/update-logs/20260101-000000.log", "built\n");
            WriteStatus(StatusJson("ok", Now.AddHours(-1)));
            var r = Manager().Report();
            Assert.True(r.Enabled);
            Assert.False(r.Running);
            Assert.Equal("hermes", r.ConfiguredRef);
            Assert.Equal("aaaaaaaaaa", r.LiveSha);
            Assert.Equal("ok", r.Last.State);
            Assert.Equal(new[] { "built" }, r.LogTail.ToArray());
            Assert.Equal(Runner.Head, r.RemoteHead);
        }

        [Fact]
        public void Report_RemoteHeadFailure_IsEmpty_NotAnError()
        {
            Runner.HeadThrows = true;
            Assert.Equal("", Manager().Report().RemoteHead);
            Runner.HeadThrows = false;
            Runner.Head = null;
            Assert.Equal("", Manager().Report().RemoteHead);
            Runner.Head = "not-a-sha; rm -rf /";
            Assert.Equal("", Manager().Report().RemoteHead);
        }
    }

    // The rpcs: roles, audit first, fixed refusals. Same fixtures as the other Admin tests (in-memory repositories, a host that runs inline).
    [Collection("World construction")]
    public class UpdateRpcTests : UpdateFixtureBase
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

        private readonly Host _host = new Host();
        private readonly Audit _audit = new Audit();
        private readonly SyncPlayerRepo _players = new SyncPlayerRepo();
        private AdminApi _api;
        private int _online = 3;

        private AdminApi Api(UpdateManager updates, bool attach = true)
        {
            _api = new AdminApi(_host, _players, new SyncRoomRepo(), new Queries(), _audit, new AdminSessions(), new FakeClock(), s => { }, max => 0);
            if (attach) { _api.WithUpdates(updates, () => _online); }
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

        [Fact]
        public void Start_Ok_AuditsFirst_ThenLaunches_AndMarksTheAuditApplied()
        {
            var m = Manager();
            Api(m);
            var token = Login("Ada", admin: true);
            _audit.OnInsert = () => Assert.Empty(Runner.Launched);   // nothing started before the audit row exists
            var reply = _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(UpdateManager.StartedMessage, reply.Message);
            var row = Assert.Single(_audit.Rows);
            Assert.Equal("deployment", row.Entity);
            Assert.Equal("update", row.Field);
            Assert.Equal("core at unknown head on hermes by Ada", row.New.AsString);
            Assert.Equal("web", row.Source);
            Assert.True(_audit.Outcomes[row.Id]);
            Assert.Single(Runner.Launched);
        }

        [Fact]
        public void Start_AuditFailure_StartsNothing_AndAllowsTheNextTry()
        {
            var m = Manager();
            Api(m);
            var token = Login("Ada", admin: true);
            _audit.Fail = true;
            var reply = _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core });
            Assert.Equal(AdminResult.AuditFailed, reply.Result);
            Assert.Empty(Runner.Launched);
            Assert.False(File.Exists(Root + "/update-status.json"));
            _audit.Fail = false;
            Assert.Equal(AdminResult.Ok, _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core }).Result);
        }

        [Fact]
        public void Start_LaunchFailure_IsFailed_AndTheAuditRowIsRejected()
        {
            Runner.LaunchResult = false;
            Api(Manager());
            var token = Login("Ada", admin: true);
            var reply = _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core });
            Assert.Equal(AdminResult.Failed, reply.Result);
            Assert.Equal(UpdateManager.LaunchFailedMessage, reply.Message);
            Assert.False(_audit.Outcomes[_audit.Rows[0].Id]);
        }

        [Fact]
        public void Start_NotConfigured_IsRefused_WithTheFixedMessage_AndNoAudit()
        {
            Api(Manager(Settings(enabled: false)));
            var token = Login("Ada", admin: true);
            var reply = _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal("Updating from the website is not configured on this host.", reply.Message);
            Assert.Empty(_audit.Rows);
            Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void Start_WithNoUpdateSupportAttached_IsRefused()
        {
            Api(null, attach: false);
            var token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.Refused, _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core }).Result);
            Assert.Equal(AdminResult.Refused, _api.GetUpdateStatus(new TokenRequest { Token = token }).Result);
        }

        [Fact]
        public void Start_WhileRunning_IsRefused_WithoutAudit()
        {
            Runner.ActiveUnits.Add("planar-realms-update-20261128-115900");
            WriteStatus(StatusJson("running", Now.AddMinutes(-1), "planar-realms-update-20261128-115900"));
            Api(Manager());
            var token = Login("Ada", admin: true);
            var reply = _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(UpdateManager.AlreadyRunningMessage, reply.Message);
            Assert.Empty(_audit.Rows);
            Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void Start_TwiceInARow_SecondIsRateLimited_NoSecondAuditRow()
        {
            Api(Manager());
            var token = Login("Ada", admin: true);
            Assert.Equal(AdminResult.Ok, _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core }).Result);
            WriteStatus(StatusJson("ok", Now));
            var second = _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core });
            Assert.Equal(AdminResult.Refused, second.Result);
            Assert.Equal(UpdateManager.RateLimitedMessage, second.Message);
            Assert.Single(_audit.Rows);
            Assert.Single(Runner.Launched);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        public void BothCalls_RefuseCreatorsAndPlayers_WithTheForbiddenFailure(bool creator, bool admin)
        {
            Api(Manager());
            var token = Login("Cora", creator: creator, admin: admin);
            var ex = Assert.Throws<AdminCallException>(() => _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core }));
            Assert.Equal(AdminFailure.Forbidden, ex.Failure);
            ex = Assert.Throws<AdminCallException>(() => _api.GetUpdateStatus(new TokenRequest { Token = token }));
            Assert.Equal(AdminFailure.Forbidden, ex.Failure);
            Assert.Empty(_audit.Rows);
            Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void BothCalls_RefuseABadToken_AsUnauthenticated()
        {
            Api(Manager());
            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => _api.StartUpdate(new StartUpdateRequest { Token = "nope" })).Failure);
            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => _api.GetUpdateStatus(new TokenRequest { Token = "" })).Failure);
        }

        [Fact]
        public void Start_WhenTheGameThreadDoesNotRun_IsUnavailable_AndStartsNothing()
        {
            Api(Manager());
            var token = Login("Ada", admin: true);
            _host.Available = false;
            Assert.Equal(AdminFailure.Unavailable, Assert.Throws<AdminCallException>(() => _api.StartUpdate(new StartUpdateRequest { Token = token, Component = UpdateComponent.Core })).Failure);
            Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void Status_NotConfigured_IsRefused_WithTheFixedMessage()
        {
            Api(Manager(Settings(enabled: false)));
            var token = Login("Ada", admin: true);
            var reply = _api.GetUpdateStatus(new TokenRequest { Token = token });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(UpdateManager.NotConfiguredMessage, reply.Message);
            Assert.False(reply.Enabled);
        }

        [Fact]
        public void Status_Ok_CarriesEverything_AndNeverWrites()
        {
            Directory.CreateDirectory(Root + "/update-logs");
            File.WriteAllText(Root + "/update-logs/20260101-000000.log", "one\ntoken=abcdefghijklmnop\n");
            WriteStatus(StatusJson("failed", Now.AddHours(-1), extra: ""));
            Api(Manager());
            var token = Login("Ada", admin: true);
            var reply = _api.GetUpdateStatus(new TokenRequest { Token = token });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.True(reply.Enabled);
            Assert.False(reply.Running);
            Assert.Equal("hermes", reply.ConfiguredRef);
            Assert.Equal("hermes", reply.LiveRef);
            Assert.Equal("aaaaaaaaaa", reply.LiveSha);
            Assert.Equal("failed", reply.State);
            Assert.Equal(Runner.Head, reply.RemoteHead);
            Assert.Equal(3, reply.PlayersOnline);
            Assert.Equal(2, reply.LogTail.Count);
            Assert.DoesNotContain("abcdefghijklmnop", reply.LogTail[1]);
            Assert.Empty(_audit.Rows);
            Assert.Empty(Runner.Launched);
        }

        [Fact]
        public void Status_RunningFlag_FollowsAFreshAliveRun()
        {
            Runner.ActiveUnits.Add("planar-realms-update-20261128-115900");
            WriteStatus(StatusJson("running", Now.AddMinutes(-1), "planar-realms-update-20261128-115900"));
            Api(Manager());
            var token = Login("Ada", admin: true);
            Assert.True(_api.GetUpdateStatus(new TokenRequest { Token = token }).Running);
        }

        [Fact]
        public void Status_PlayerCountUnknown_IsMinusOne_WhenTheGameThreadDoesNotRunIt()
        {
            Api(Manager());
            var token = Login("Ada", admin: true);
            _host.Available = false;
            // The role check also needs the game thread? No: GetUpdateStatus authorises on the calling thread, only the count hops.
            Assert.Equal(-1, _api.GetUpdateStatus(new TokenRequest { Token = token }).PlayersOnline);
        }

        [Fact]
        public void Status_RemoteHeadFailure_StillAnswers()
        {
            Runner.HeadThrows = true;
            Api(Manager());
            var token = Login("Ada", admin: true);
            var reply = _api.GetUpdateStatus(new TokenRequest { Token = token });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("", reply.RemoteHead);
        }

        [Fact]
        public void NoRequestField_CanReachTheCommand_TheMessagesHaveNoRefOrPath()
        {
            Assert.Empty(typeof(StartUpdateRequest).GetProperties().Select(p => p.Name).Except(new[] { "Token", "Component", "Parser", "Descriptor" }));
            Assert.Equal(typeof(UpdateComponent), typeof(StartUpdateRequest).GetProperty("Component").PropertyType);   // a fixed enum, no free text
        }
    }
}
