using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Usage;
using Xunit;

namespace MUD.Tests
{
    // The Claude usage page's core side: reading the log the cron job appends to (tolerantly, bounded), the range and the buckets, and the admin-only rpc.
    // Every file lives in a temp directory; nothing outside it is read.
    public abstract class UsageTempBase : IDisposable
    {
        protected readonly string Dir = Path.Combine(Path.GetTempPath(), "usage-log-" + Guid.NewGuid().ToString("N"));
        protected const double Now = 1_800_000_000;

        protected UsageTempBase() { Directory.CreateDirectory(Dir); }

        public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }

        protected string File_(string name, string text)
        {
            string path = Path.Combine(Dir, name);
            File.WriteAllText(path, text);
            return path;
        }

        protected static string Line(double ts, double session, double? week = null)
        {
            string pct = "\"session\": " + session.ToString("0.0", CultureInfo.InvariantCulture);
            if (week.HasValue) { pct += ", \"weekly_all\": " + week.Value.ToString("0.0", CultureInfo.InvariantCulture); }
            return "{\"ts\": " + ts.ToString("0.0", CultureInfo.InvariantCulture) + ", \"pct\": {" + pct + "}}\n";
        }

        protected static UsageSeries Kind(UsageReport report, string kind) { return report.Series.Single(s => s.Kind == kind); }
    }

    public class UsageLogParsingTests : UsageTempBase
    {
        [Fact]
        public void NoPath_IsNotConfigured_AndAMissingFileIsConfiguredButEmpty()
        {
            Assert.False(new FileUsageLog(null).Read(TimeSpan.FromHours(24), Now).Configured);
            Assert.False(new FileUsageLog("  ").Read(TimeSpan.FromHours(24), Now).Configured);
            UsageReport missing = new FileUsageLog(Path.Combine(Dir, "nope.jsonl")).Read(TimeSpan.FromHours(24), Now);
            Assert.True(missing.Configured);
            Assert.Null(missing.Latest);
            Assert.Equal(0, missing.SampleCount);
            Assert.Empty(missing.Series);
        }

        [Fact]
        public void AnEmptyFile_HasNoSamples()
        {
            UsageReport report = new FileUsageLog(File_("empty.jsonl", string.Empty)).Read(TimeSpan.FromHours(24), Now);
            Assert.True(report.Configured);
            Assert.Null(report.Latest);
            Assert.Equal(0, report.SampleCount);
        }

        [Fact]
        public void GarbageLines_AndLinesWithoutTsOrNumbers_AreSkipped_TheGoodOnesStay()
        {
            string text = Line(Now - 300, 10, 50) + "not json at all\n" + "\n" + "[1,2,3]\n" + "{\"pct\": {\"session\": 5}}\n" +
                "{\"ts\": \"soon\", \"pct\": {\"session\": 5}}\n" + "{\"ts\": " + (Now - 200) + "}\n" + "{\"ts\": " + (Now - 190) + ", \"pct\": {}}\n" +
                "{\"ts\": " + (Now - 180) + ", \"pct\": {\"session\": \"high\", \"weekly_all\": null}}\n" + "{\"ts\": " + (Now - 170) + ", \"pct\": 7}\n" + Line(Now - 60, 12, 51);
            UsageReport report = new FileUsageLog(File_("garbage.jsonl", text)).Read(TimeSpan.FromHours(24), Now);
            Assert.Equal(2, report.SampleCount);
            Assert.Equal(Now - 60, report.Latest.Ts);
        }

        [Fact]
        public void APartialLastLine_IsIgnored_NeverThrows()
        {
            string text = Line(Now - 300, 10, 50) + Line(Now - 120, 11, 51) + "{\"ts\": " + (Now - 10) + ", \"pct\": {\"sess";
            UsageReport report = new FileUsageLog(File_("partial.jsonl", text)).Read(TimeSpan.FromHours(24), Now);
            Assert.Equal(2, report.SampleCount);
            Assert.Equal(Now - 120, report.Latest.Ts);
        }

        [Fact]
        public void ALineWithOneNumericKind_KeepsThatKind_AndExtraKindsBecomeTheirOwnSeries()
        {
            string text = "{\"ts\": " + (Now - 100) + ", \"pct\": {\"session\": 4, \"weekly_all\": \"x\", \"weekly_opus\": 31.5}}\n";
            UsageReport report = new FileUsageLog(File_("kinds.jsonl", text)).Read(TimeSpan.FromHours(24), Now);
            Assert.Equal(new[] { "session", "weekly_opus" }, report.Series.Select(s => s.Kind).ToArray());
            Assert.Equal(31.5, Kind(report, "weekly_opus").Current);
            Assert.Equal(2, report.Latest.Percents.Count);
        }

        [Fact]
        public void TimestampsOutOfOrder_AreSortedBeforeUse()
        {
            string text = Line(Now - 60, 30) + Line(Now - 3000, 10) + Line(Now - 1500, 20);
            UsageReport report = new FileUsageLog(File_("order.jsonl", text)).Read(TimeSpan.FromHours(24), Now);
            Assert.Equal(new[] { Now - 3000, Now - 1500, Now - 60 }, Kind(report, "session").Points.Select(p => p.Ts).ToArray());
            Assert.Equal(30, Kind(report, "session").Current);   // the newest by time, not the last line
            Assert.Equal(Now - 60, report.Latest.Ts);
        }

        [Fact]
        public void ALogThatIsBeingAppendedTo_CanBeReadWhileOpenForWriting()
        {
            string path = File_("open.jsonl", Line(Now - 60, 12));
            using (var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
            {
                writer.Write(Encoding.UTF8.GetBytes(Line(Now - 30, 13)));
                writer.Flush();
                Assert.Equal(2, new FileUsageLog(path).Read(TimeSpan.FromHours(24), Now).SampleCount);
            }
        }

        [Fact]
        public void AHugeFile_IsReadFromTheTail_AndBounded()
        {
            var text = new StringBuilder();
            int total = FileUsageLog.MaxLines + 5000;
            for (int i = 0; i < total; i++) { text.Append(Line(Now - (total - i) * 5.0, i % 100)); }
            UsageReport report = new FileUsageLog(File_("huge.jsonl", text.ToString())).Read(TimeSpan.FromDays(30), Now);
            Assert.True(report.SampleCount <= FileUsageLog.MaxLines);
            Assert.Equal(Now - 5.0, report.Latest.Ts);   // the newest line is always there
            Assert.True(Kind(report, "session").Points.Count <= UsageReport.MaxPoints);
        }

        [Fact]
        public void AFileLargerThanTheByteCap_StartsAtAWholeLine()
        {
            var text = new StringBuilder();
            string padded = "{\"ts\": 1, \"pct\": {\"session\": 1}, \"note\": \"" + new string('x', 1000) + "\"}\n";
            while (text.Length < FileUsageLog.MaxBytes + 10000) { text.Append(padded); }
            text.Append(Line(Now - 10, 77));
            UsageReport report = new FileUsageLog(File_("bytes.jsonl", text.ToString())).Read(TimeSpan.FromHours(24), Now);
            Assert.Equal(1, report.SampleCount);   // the padded lines have ts 1: far outside the range; the tail line parses
            Assert.Equal(77, report.Latest.Percents["session"]);
        }
    }

    public class UsageReportTests : UsageTempBase
    {
        private static UsageSample S(double ts, double session, double? week = null)
        {
            var values = new Dictionary<string, double> { ["session"] = session };
            if (week.HasValue) { values["weekly_all"] = week.Value; }
            return new UsageSample(ts, values);
        }

        [Fact]
        public void TheRange_KeepsOnlySamplesInsideTheWindow_ButLatestIsTheNewestOfTheWholeLog()
        {
            var samples = new[] { S(Now - 8 * 86400, 90), S(Now - 2 * 86400, 40), S(Now - 3600, 20) };
            UsageReport day = UsageReport.Build(samples, TimeSpan.FromHours(24), Now);
            Assert.Equal(1, day.SampleCount);
            UsageReport week = UsageReport.Build(samples, TimeSpan.FromDays(7), Now);
            Assert.Equal(2, week.SampleCount);
            Assert.Equal(Now - 2 * 86400, week.FirstTs);
            Assert.Equal(Now - 3600, week.LastTs);
            UsageReport month = UsageReport.Build(samples, TimeSpan.FromDays(30), Now);
            Assert.Equal(3, month.SampleCount);
            Assert.Equal(90, Kind(month, "session").Max);
            Assert.Equal(20, Kind(month, "session").Min);
        }

        [Fact]
        public void WhenTheRangeIsEmpty_TheLatestSampleAndItsAgeStillShow()
        {
            UsageReport report = UsageReport.Build(new[] { S(Now - 5 * 86400, 33, 66) }, TimeSpan.FromHours(24), Now);
            Assert.Equal(0, report.SampleCount);
            Assert.Empty(report.Series);
            Assert.Equal(66, report.Latest.Percents["weekly_all"]);
            Assert.Equal(5 * 86400, report.LatestAgeSeconds);
        }

        [Fact]
        public void Stats_AreOverEverySampleOfTheRange_NotOnlyTheKeptPoints()
        {
            var samples = new List<UsageSample>();
            for (int i = 0; i < 1000; i++) { samples.Add(S(Now - 86000 + i * 80, 10 + (i == 333 ? 70 : i % 7), 50)); }
            UsageReport report = UsageReport.Build(samples, TimeSpan.FromHours(24), Now);
            UsageSeries session = Kind(report, "session");
            Assert.Equal(80, session.Max);
            Assert.Equal(10, session.Min);
            Assert.Equal(10 + 999 % 7, session.Current);
            Assert.Equal(50, Kind(report, "weekly_all").Current);
            Assert.Equal(1000, report.SampleCount);
        }

        [Fact]
        public void DownSampling_CapsThePoints_KeepsThePeak_InTimeOrder()
        {
            var samples = new List<UsageSample>();
            for (int i = 0; i < 5000; i++) { samples.Add(S(Now - 30 * 86400 + 30 * 86400 / 5000.0 * i + 1, i == 2500 ? 99 : 5)); }
            UsageReport report = UsageReport.Build(samples, TimeSpan.FromDays(30), Now);
            IReadOnlyList<UsagePoint> points = Kind(report, "session").Points;
            Assert.True(points.Count <= UsageReport.MaxPoints);
            Assert.True(points.Count > 100);
            Assert.Contains(points, p => p.Percent == 99);
            Assert.Equal(points.OrderBy(p => p.Ts).Select(p => p.Ts), points.Select(p => p.Ts));
        }

        [Fact]
        public void FewSamples_AreAllKept_AsTheyAre()
        {
            UsageReport report = UsageReport.Build(new[] { S(Now - 3000, 3), S(Now - 2000, 5), S(Now - 1000, 4) }, TimeSpan.FromHours(24), Now);
            Assert.Equal(new[] { 3.0, 5.0, 4.0 }, Kind(report, "session").Points.Select(p => p.Percent).ToArray());
        }

        [Fact]
        public void AValueOver100_IsNotHidden_InTheNumbers()
        {
            UsageReport report = UsageReport.Build(new[] { S(Now - 600, 103.5), S(Now - 200, 90) }, TimeSpan.FromHours(24), Now);
            Assert.Equal(103.5, Kind(report, "session").Max);
            Assert.Equal(103.5, Kind(report, "session").Points[0].Percent);
        }

        [Fact]
        public void TheAge_IsSecondsSinceTheNewestSample_AndNeverNegative()
        {
            Assert.Equal(300, UsageReport.Build(new[] { S(Now - 300, 1) }, TimeSpan.FromHours(24), Now).LatestAgeSeconds);
            Assert.Equal(0, UsageReport.Build(new[] { S(Now + 50, 1) }, TimeSpan.FromHours(24), Now).LatestAgeSeconds);
            Assert.Equal(0, UsageReport.Build(Array.Empty<UsageSample>(), TimeSpan.FromHours(24), Now).LatestAgeSeconds);
        }

        [Fact]
        public void AKindThatAppearsOnlyInSomeSamples_HasItsOwnStats()
        {
            var a = new UsageSample(Now - 500, new Dictionary<string, double> { ["session"] = 1 });
            var b = new UsageSample(Now - 100, new Dictionary<string, double> { ["session"] = 2, ["weekly_opus"] = 40 });
            UsageReport report = UsageReport.Build(new[] { a, b }, TimeSpan.FromHours(24), Now);
            Assert.Single(Kind(report, "weekly_opus").Points);
            Assert.Equal(2, Kind(report, "session").Points.Count);
        }
    }

    [Collection("World construction")]
    public class ClaudeUsageRpcTests : UsageTempBase
    {
        private class Host : IAdminHost
        {
            public string StartRoomKey { get { return "t.start"; } }
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { result = work(); return true; }
            public bool IsThrottled(string remoteKey) { return false; }
            public void RecordLoginOutcome(string remoteKey, bool success) { }
            public bool IsOnline(Player player) { return false; }
        }

        private class Audit : IAuditRepository
        {
            public List<AuditRecord> Rows = new List<AuditRecord>();
            public void Insert(IReadOnlyList<AuditRecord> rows) { Rows.AddRange(rows); }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = Rows, Total = Rows.Count }; }
        }

        private class UsageLogPerson : Player
        {
            public UsageLogPerson(string name, IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        private class FakeUsageLog : IUsageLog
        {
            public TimeSpan? Window;
            public bool Throw;
            public UsageReport Report = UsageReport.Build(new[] { new UsageSample(1_700_000_000, new Dictionary<string, double> { ["session"] = 3, ["weekly_all"] = 67 }) }, TimeSpan.FromHours(24), 1_700_000_100);
            public UsageReport Read(TimeSpan window, double now) { Window = window; if (Throw) { throw new IOException("disk"); } return Report; }
        }

        private readonly Audit _audit = new Audit();
        private readonly SyncPlayerRepo _players = new SyncPlayerRepo();
        private readonly List<string> _log = new List<string>();
        private readonly AdminApi _api;

        public ClaudeUsageRpcTests()
        {
            _api = new AdminApi(new Host(), _players, new SyncRoomRepo(), _audit, new AdminSessions(), new FakeClock(), _log.Add, max => 0);
        }

        private string Login(string name, bool creator = false, bool admin = false)
        {
            var person = new UsageLogPerson(name, _players);
            person.Roles.Creator = creator || admin;
            person.Roles.Admin = admin;
            _players.Live.Add(person);
            _players.Stored[person.Id] = person.ToBsonDocument();
            return _api.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
        }

        [Fact]
        public void OnlyAnAdmin_CanRead_ACreatorAndAPlayerAreRefused_AndSoIsABadToken()
        {
            _api.WithUsageLog(new FakeUsageLog());
            var request = new GetClaudeUsageRequest { Token = Login("Ada", admin: true) };
            Assert.Equal(AdminResult.Ok, _api.GetClaudeUsage(request).Result);
            var creator = Assert.Throws<AdminCallException>(() => _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = Login("Cree", creator: true) }));
            Assert.Equal(AdminFailure.Forbidden, creator.Failure);
            var player = Assert.Throws<AdminCallException>(() => _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = Login("Pia") }));
            Assert.Equal(AdminFailure.Forbidden, player.Failure);
            var bad = Assert.Throws<AdminCallException>(() => _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = "nope" }));
            Assert.Equal(AdminFailure.Unauthenticated, bad.Failure);
        }

        [Fact]
        public void TheRefusalHappensBeforeTheFileIsTouched()
        {
            var log = new FakeUsageLog();
            _api.WithUsageLog(log);
            Assert.Throws<AdminCallException>(() => _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = Login("Cree", creator: true) }));
            Assert.Null(log.Window);
        }

        [Theory]
        [InlineData(UsageRange.Last24Hours, 24 * 3600)]
        [InlineData(UsageRange.Last7Days, 7 * 86400)]
        [InlineData(UsageRange.Last30Days, 30 * 86400)]
        public void TheRangeEnum_BecomesTheWindow_AndTheDefaultIs24Hours(UsageRange range, int seconds)
        {
            var log = new FakeUsageLog();
            _api.WithUsageLog(log);
            _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = Login("Ada", admin: true), Range = range });
            Assert.Equal(TimeSpan.FromSeconds(seconds), log.Window);
            Assert.Equal(UsageRange.Last24Hours, new GetClaudeUsageRequest().Range);
        }

        [Fact]
        public void TheReply_CarriesTheLatestSampleSeriesAndStats_AndAuditsAndWritesNothing()
        {
            var log = new FakeUsageLog();
            _api.WithUsageLog(log);
            ClaudeUsageReply reply = _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = Login("Ada", admin: true) });
            Assert.True(reply.Configured);
            Assert.Equal(1_700_000_000, reply.LatestTs);
            Assert.Equal(new[] { "session=3", "weekly_all=67" }, reply.Latest.OrderBy(l => l.Kind).Select(l => l.Kind + "=" + l.Percent).ToArray());
            Assert.Equal(100, reply.LatestAgeSeconds);
            Assert.Equal(1, reply.SampleCount);
            Assert.Equal(new[] { "session", "weekly_all" }, reply.Series.Select(s => s.Kind).ToArray());
            ClaudeUsageSeries week = reply.Series.Single(s => s.Kind == "weekly_all");
            Assert.Equal(67, week.Min); Assert.Equal(67, week.Max); Assert.Equal(67, week.Current);
            Assert.Equal(1_700_000_000, Assert.Single(week.Points).Ts);
            Assert.Empty(_audit.Rows);
        }

        [Fact]
        public void TheReply_CarriesTheResetTimePerKind_AndTheQueueCount()
        {
            var samples = new[]
            {
                new UsageSample(1_700_000_000, new Dictionary<string, double> { ["session"] = 3, ["weekly_all"] = 67 },
                    new Dictionary<string, double> { ["session"] = 1_700_010_000 }, 5),
                new UsageSample(1_700_000_050, new Dictionary<string, double> { ["session"] = 4, ["weekly_all"] = 67 })
            };
            _api.WithUsageLog(new FakeUsageLog { Report = UsageReport.Build(samples, TimeSpan.FromHours(24), 1_700_000_100) });
            ClaudeUsageReply reply = _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = Login("Ada", admin: true) });
            Assert.Equal(1_700_010_000, reply.Latest.Single(l => l.Kind == "session").ResetTs);
            Assert.Equal(0, reply.Latest.Single(l => l.Kind == "weekly_all").ResetTs);
            Assert.True(reply.QueueKnown);
            Assert.Equal(5, reply.QueueItems);
        }

        [Fact]
        public void TheReply_WithoutTheFields_IsUnknown_AndAnOldClientReadsTheOldFieldsUnchanged()
        {
            _api.WithUsageLog(new FakeUsageLog());   // the default sample has neither field
            ClaudeUsageReply reply = _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = Login("Ada", admin: true) });
            Assert.False(reply.QueueKnown);
            Assert.Equal(0, reply.QueueItems);
            Assert.All(reply.Latest, l => Assert.Equal(0, l.ResetTs));
            // New fields only: numbers 3, 11 and 12 are new, nothing that existed was renumbered.
            string proto = File.ReadAllText(Path.Combine(Root(), "contracts", "mud", "admin.proto"));
            Assert.Contains("double reset_ts = 3;", proto);
            Assert.Contains("int32 queue_items = 11;", proto);
            Assert.Contains("bool queue_known = 12;", proto);
            Assert.Contains("int32 sample_count = 10;", proto);
        }

        [Fact]
        public void NoUsageLogAttached_IsNotConfigured_AndAReadFailureIsAFixedMessage()
        {
            string token = Login("Ada", admin: true);
            ClaudeUsageReply none = _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = token });
            Assert.Equal(AdminResult.Ok, none.Result);
            Assert.False(none.Configured);
            _api.WithUsageLog(new FakeUsageLog { Throw = true });
            ClaudeUsageReply failed = _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = token });
            Assert.Equal(AdminResult.Failed, failed.Result);
            Assert.Equal(AdminApi.UsageUnavailableMessage, failed.Message);
            Assert.DoesNotContain("disk", failed.Message);
            Assert.DoesNotContain(_log, l => l.Contains("disk"));
        }

        [Fact]
        public void TheRealFileLog_ThroughTheRpc_ReadsATempFile()
        {
            string path = File_("rpc.jsonl", Line(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 120, 8, 61) + "garbage\n");
            _api.WithUsageLog(new FileUsageLog(path));
            ClaudeUsageReply reply = _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = Login("Ada", admin: true) });
            Assert.True(reply.Configured);
            Assert.Equal(1, reply.SampleCount);
            Assert.InRange(reply.LatestAgeSeconds, 100, 200);
        }

        // The five touch points of ADMIN_API.md: the proto, the AdminApi partial, the AdminService override, the host wiring, and the web client (tested in MUD.Web.Tests).
        [Fact]
        public void TheFourCoreTouchPoints_Exist()
        {
            string root = Root();
            string proto = File.ReadAllText(Path.Combine(root, "contracts", "mud", "admin.proto"));
            Assert.Contains("rpc GetClaudeUsage(GetClaudeUsageRequest) returns (ClaudeUsageReply);", proto);
            Assert.NotNull(typeof(AdminApi).GetMethod("GetClaudeUsage", new[] { typeof(GetClaudeUsageRequest) }));
            Assert.Equal(typeof(AdminService), typeof(AdminService).GetMethod("GetClaudeUsage")!.DeclaringType);
            Assert.Contains("WithUsageLog(new MUD.Core.Usage.FileUsageLog(config[\"WorldSettings:Usage:LogPath\"]))", File.ReadAllText(Path.Combine(root, "MUD.Main", "Program.cs")));
            Assert.Contains("\"LogPath\": \"\"", File.ReadAllText(Path.Combine(root, "MUD.Main", "appsettings.json")));
        }

        private static string Root()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
            Assert.NotNull(dir);
            return dir.FullName;
        }
    }

    // The two fields added later to each log line: resets (kind -> ISO 8601 UTC time) and queue (integer). Both are optional and never make a line invalid.
    public class UsageResetAndQueueTests : UsageTempBase
    {
        private const string Reset1 = "2026-12-02T16:40:00.050220+00:00";
        private const double Reset1Ts = 1796229600.05;   // 2026-12-02T16:40:00.05Z

        private static string Full(double ts, string resets, string queue)
        {
            return "{\"ts\": " + ts.ToString("0.0", CultureInfo.InvariantCulture) + ", \"pct\": {\"session\": 5.0, \"weekly_all\": 6.0}"
                + (resets == null ? "" : ", \"resets\": " + resets) + (queue == null ? "" : ", \"queue\": " + queue) + "}\n";
        }

        private static UsageSample Parse(string line)
        {
            Assert.True(UsageSample.TryParse(line, out UsageSample sample));
            return sample;
        }

        [Fact]
        public void ALineWithBothFields_ReadsThem_TimesAsUtcEpochSeconds()
        {
            UsageSample s = Parse(Full(100, "{\"session\": \"" + Reset1 + "\", \"weekly_all\": \"2026-12-08T07:00:00+00:00\"}", "3"));
            Assert.Equal(Reset1Ts, s.Resets["session"], 2);
            Assert.Equal(1796713200, s.Resets["weekly_all"]);
            Assert.Equal(3, s.Queue);
        }

        [Fact]
        public void AnOldLine_HasNeitherField_AndIsStillASample()
        {
            UsageSample s = Parse(Line(100, 5, 6).TrimEnd());
            Assert.Empty(s.Resets);
            Assert.Null(s.Queue);
        }

        [Fact]
        public void ATimeWithoutAnOffset_CountsAsUtc_AndATimeWithAnOffsetIsConverted()
        {
            Assert.Equal(1796229600, Parse(Full(1, "{\"session\": \"2026-12-02T16:40:00\"}", null)).Resets["session"]);
            Assert.Equal(1796229600, Parse(Full(1, "{\"session\": \"2026-12-02T11:40:00-05:00\"}", null)).Resets["session"]);
        }

        [Theory]
        [InlineData("{\"session\": \"not a date\"}")]
        [InlineData("{\"session\": \"\"}")]
        [InlineData("{\"session\": 5}")]
        [InlineData("{\"session\": null}")]
        [InlineData("{\"session\": {\"a\": 1}}")]
        [InlineData("\"soon\"")]
        [InlineData("[1, 2]")]
        [InlineData("null")]
        public void ABadResetTime_IsLeftOut_AndTheLineStaysASample(string resets)
        {
            UsageSample s = Parse(Full(100, resets, "1"));
            Assert.Empty(s.Resets);
            Assert.Equal(1, s.Queue);
            Assert.Equal(5, s.Percents["session"]);
        }

        [Fact]
        public void OneBadResetTime_DoesNotDropTheGoodOne()
        {
            UsageSample s = Parse(Full(100, "{\"session\": \"garbage\", \"weekly_all\": \"" + Reset1 + "\"}", null));
            Assert.False(s.Resets.ContainsKey("session"));
            Assert.Equal(Reset1Ts, s.Resets["weekly_all"], 2);
        }

        [Theory]
        [InlineData("0", 0)]
        [InlineData("12", 12)]
        public void AQueueCount_IsAWholeNumberOfZeroOrMore(string text, int expected) { Assert.Equal(expected, Parse(Full(100, null, text)).Queue); }

        [Theory]
        [InlineData("-1")]
        [InlineData("2.5")]
        [InlineData("\"3\"")]
        [InlineData("null")]
        [InlineData("true")]
        [InlineData("99999999999")]
        [InlineData("{}")]
        public void AMalformedQueue_IsNotKnown_AndTheLineStaysASample(string text) { Assert.Null(Parse(Full(100, null, text)).Queue); }

        [Fact]
        public void TheReport_TakesEachKindsReset_FromTheNewestSampleThatHasOne_AndTheQueueFromTheNewestThatHasIt()
        {
            var old = new UsageSample(Now - 900, new Dictionary<string, double> { ["session"] = 1, ["weekly_all"] = 2 },
                new Dictionary<string, double> { ["session"] = 1000, ["weekly_all"] = 5000 }, 7);
            var mid = new UsageSample(Now - 600, new Dictionary<string, double> { ["session"] = 1, ["weekly_all"] = 2 },
                new Dictionary<string, double> { ["session"] = 2000 }, null);
            var newest = new UsageSample(Now - 60, new Dictionary<string, double> { ["session"] = 1, ["weekly_all"] = 2 });   // an old-format line
            UsageReport report = UsageReport.Build(new[] { newest, old, mid }, TimeSpan.FromHours(24), Now);   // out of order on purpose
            Assert.Equal(2000, report.LatestResets["session"]);
            Assert.Equal(5000, report.LatestResets["weekly_all"]);
            Assert.Equal(7, report.QueueItems);
        }

        [Fact]
        public void TheReport_LooksBeyondTheRange_AndHasNothingWhenNoSampleCarriesTheFields()
        {
            var old = new UsageSample(Now - 3 * 86400, new Dictionary<string, double> { ["session"] = 1 }, new Dictionary<string, double> { ["session"] = 42 }, 4);
            var recent = new UsageSample(Now - 60, new Dictionary<string, double> { ["session"] = 1 });
            UsageReport report = UsageReport.Build(new[] { old, recent }, TimeSpan.FromHours(24), Now);
            Assert.Equal(1, report.SampleCount);
            Assert.Equal(42, report.LatestResets["session"]);
            Assert.Equal(4, report.QueueItems);
            UsageReport none = UsageReport.Build(new[] { recent }, TimeSpan.FromHours(24), Now);
            Assert.Empty(none.LatestResets);
            Assert.Null(none.QueueItems);
            Assert.Empty(UsageReport.Build(Array.Empty<UsageSample>(), TimeSpan.FromHours(24), Now).LatestResets);
        }

        [Fact]
        public void AQueueOfZeroInTheNewestSample_WinsOverAnOlderNonZeroCount()
        {
            var old = new UsageSample(Now - 600, new Dictionary<string, double> { ["session"] = 1 }, null, 9);
            var newest = new UsageSample(Now - 60, new Dictionary<string, double> { ["session"] = 1 }, null, 0);
            Assert.Equal(0, UsageReport.Build(new[] { old, newest }, TimeSpan.FromHours(24), Now).QueueItems);
        }

        [Fact]
        public void TheFileLog_ReadsTheFieldsFromAFileWithOldAndNewLines()
        {
            string text = Line(Now - 600, 1, 2) + Full(Now - 300, "{\"session\": \"" + Reset1 + "\"}", "2") + Full(Now - 120, "{\"session\": \"nope\"}", "\"x\"") + "{\"ts\": 1, \"pct\": {\"session\": 1}, \"queue\":";
            UsageReport report = new FileUsageLog(File_("fields.jsonl", text)).Read(TimeSpan.FromHours(24), Now);
            Assert.Equal(3, report.SampleCount);
            Assert.Equal(Reset1Ts, report.LatestResets["session"], 2);
            Assert.Equal(2, report.QueueItems);
            Assert.False(report.LatestResets.ContainsKey("weekly_all"));
        }
    }
}
