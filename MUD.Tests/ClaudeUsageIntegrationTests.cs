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
    // Integration pass "Claude usage" (docs/integration-tests/claude-usage.md, cases CU-xx). The admin's whole path on the core side, with nothing faked on it: a real
    // file that a stand-in for the cron job appends to, the real FileUsageLog, the real AdminApi with a real login token and the real role check, the reply as the
    // website receives it. The expected results come from specs/ADMIN_API.md "Claude usage"; the existing UsageLogTests are unit level (parts one at a time).
    [Collection("World construction")]
    public class ClaudeUsageIntegrationTests : IDisposable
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

        private class Person : Player
        {
            public Person(string name, IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "usage-it-" + Guid.NewGuid().ToString("N"));
        private readonly string _path;
        private readonly Audit _audit = new Audit();
        private readonly SyncPlayerRepo _players = new SyncPlayerRepo();
        private readonly List<string> _log = new List<string>();
        private readonly AdminApi _api;
        private readonly string _admin;

        public ClaudeUsageIntegrationTests()
        {
            Directory.CreateDirectory(_dir);
            _path = Path.Combine(_dir, "usage.jsonl");
            _api = new AdminApi(new Host(), _players, new SyncRoomRepo(), _audit, new AdminSessions(), new FakeClock(), _log.Add, max => 0).WithUsageLog(new FileUsageLog(_path));
            _admin = Login("Ada", admin: true);
        }

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        private string Login(string name, bool creator = false, bool admin = false)
        {
            var person = new Person(name, _players);
            person.Roles.Creator = creator || admin;
            person.Roles.Admin = admin;
            _players.Live.Add(person);
            _players.Stored[person.Id] = person.ToBsonDocument();
            return _api.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
        }

        private static double NowTs() { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0; }

        private static string Num(double value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }

        // One line as the cron job writes it.
        private static string Sample(double ts, double session, double week, string resets = null, int? queue = null)
        {
            string line = "{\"ts\": " + Num(ts) + ", \"pct\": {\"session\": " + Num(session) + ", \"weekly_all\": " + Num(week) + "}";
            if (resets != null) { line += ", \"resets\": " + resets; }
            if (queue != null) { line += ", \"queue\": " + queue.Value; }
            return line + "}\n";
        }

        private void Append(string text) { File.AppendAllText(_path, text); }

        private ClaudeUsageReply Ask(UsageRange range = UsageRange.Last24Hours, string token = null)
        {
            return _api.GetClaudeUsage(new GetClaudeUsageRequest { Token = token ?? _admin, Range = range });
        }

        [Fact]
        public void CU01_AdminReadsARealLog_LatestSeriesResetsAndQueue()
        {
            double now = NowTs();
            Append(Sample(now - 3600, 10, 60));
            Append(Sample(now - 1800, 20, 61, "{\"session\": \"2099-01-01T00:00:00+00:00\"}", 3));
            Append(Sample(now - 120, 30, 62));
            ClaudeUsageReply reply = Ask();
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.True(reply.Configured);
            Assert.Equal(3, reply.SampleCount);
            Assert.Equal(now - 120, reply.LatestTs, 2);
            Assert.InRange(reply.LatestAgeSeconds, 115, 140);
            Assert.Equal(new[] { "session=30", "weekly_all=62" }, reply.Latest.OrderBy(l => l.Kind).Select(l => l.Kind + "=" + l.Percent).ToArray());
            // reset and queue come from the newest sample that has one, not the newest sample
            Assert.Equal(DateTimeOffset.Parse("2099-01-01T00:00:00+00:00").ToUnixTimeSeconds(), reply.Latest.Single(l => l.Kind == "session").ResetTs);
            Assert.Equal(0, reply.Latest.Single(l => l.Kind == "weekly_all").ResetTs);
            Assert.True(reply.QueueKnown);
            Assert.Equal(3, reply.QueueItems);
            ClaudeUsageSeries session = reply.Series.Single(s => s.Kind == "session");
            Assert.Equal(10, session.Min); Assert.Equal(30, session.Max); Assert.Equal(30, session.Current);
            Assert.Equal(new[] { 10.0, 20.0, 30.0 }, session.Points.Select(p => p.Percent).ToArray());
            Assert.Equal(now - 3600, reply.FirstTs, 2);
            Assert.Equal(now - 120, reply.LastTs, 2);
        }

        [Fact]
        public void CU02_TheJobAppendsBetweenTwoReads_TheSecondReadSeesTheNewSample_NothingIsCached()
        {
            double now = NowTs();
            Append(Sample(now - 400, 5, 50));
            Assert.Equal(5, Ask().Latest.Single(l => l.Kind == "session").Percent);
            Append(Sample(now - 200, 9, 51));
            ClaudeUsageReply again = Ask();
            Assert.Equal(2, again.SampleCount);
            Assert.Equal(9, again.Latest.Single(l => l.Kind == "session").Percent);
        }

        [Fact]
        public void CU03_ALineHalfWrittenWhileReading_IsSkipped_AndCountsOnceTheJobFinishesIt()
        {
            double now = NowTs();
            Append(Sample(now - 400, 5, 50));
            string next = Sample(now - 200, 9, 51);
            Append(next.Substring(0, next.Length / 2));
            ClaudeUsageReply half = Ask();
            Assert.Equal(AdminResult.Ok, half.Result);
            Assert.Equal(1, half.SampleCount);
            Append(next.Substring(next.Length / 2));
            Assert.Equal(2, Ask().SampleCount);
        }

        [Fact]
        public void CU04_TheJobHoldsTheFileOpenForWriting_TheReadStillWorks()
        {
            double now = NowTs();
            using (var writer = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(Sample(now - 100, 7, 70));
                writer.Write(bytes, 0, bytes.Length);
                writer.Flush();
                ClaudeUsageReply reply = Ask();
                Assert.Equal(AdminResult.Ok, reply.Result);
                Assert.Equal(1, reply.SampleCount);
            }
        }

        [Fact]
        public void CU05_TheRanges_AreCountedBackFromNow_AndLatestComesFromTheWholeLog()
        {
            double now = NowTs();
            Append(Sample(now - 20 * 86400, 1, 10));
            Append(Sample(now - 3 * 86400, 2, 20));
            Append(Sample(now - 3600, 3, 30));
            Assert.Equal(1, Ask(UsageRange.Last24Hours).SampleCount);
            Assert.Equal(2, Ask(UsageRange.Last7Days).SampleCount);
            Assert.Equal(3, Ask(UsageRange.Last30Days).SampleCount);

            // only old samples: the range is empty, the latest row still shows the newest sample with its age
            File.WriteAllText(_path, Sample(now - 5 * 86400, 42, 84));
            ClaudeUsageReply old = Ask(UsageRange.Last24Hours);
            Assert.Equal(0, old.SampleCount);
            Assert.Empty(old.Series);
            Assert.Equal(0, old.FirstTs);
            Assert.Equal(42, old.Latest.Single(l => l.Kind == "session").Percent);
            Assert.InRange(old.LatestAgeSeconds, 5 * 86400 - 20, 5 * 86400 + 60);
        }

        [Fact]
        public void CU06_AMonthOfSamples_GivesAtMost200PointsPerKind_AndKeepsThePeak()
        {
            double now = NowTs();
            var text = new StringBuilder();
            int count = 14400;   // 30 days at one sample every 3 minutes
            for (int i = 0; i < count; i++) { text.Append(Sample(now - (count - i) * 180.0 + 90, i == 7000 ? 99 : 10 + (i % 7), 50)); }
            File.WriteAllText(_path, text.ToString());
            ClaudeUsageReply reply = Ask(UsageRange.Last30Days);
            Assert.Equal(count, reply.SampleCount);
            ClaudeUsageSeries session = reply.Series.Single(s => s.Kind == "session");
            Assert.InRange(session.Points.Count, 100, 200);
            Assert.Equal(99, session.Max);
            Assert.Contains(session.Points, p => p.Percent == 99);
            Assert.Equal(10, session.Min);
            Assert.True(session.Points.Zip(session.Points.Skip(1), (a, b) => a.Ts <= b.Ts).All(ok => ok));
        }

        [Fact]
        public void CU07_AValueOver100_IsNotClamped_ANegativeOneIsKept()
        {
            Append(Sample(NowTs() - 60, 103.5, 0));
            ClaudeUsageReply reply = Ask();
            Assert.Equal(103.5, reply.Latest.Single(l => l.Kind == "session").Percent);
            Assert.Equal(103.5, reply.Series.Single(s => s.Kind == "session").Max);
        }

        [Fact]
        public void CU08_MixedGarbageAndLimitKinds_AreTolerated()
        {
            double now = NowTs();
            string text = "\uFEFF" + Sample(now - 500, 1, 2).TrimEnd('\n') + "\r\n"            // a byte order mark and a CRLF line end
                + "{\"ts\": " + Num(now - 400) + ", \"pct\": {\"session\": 5, \"weekly_opus\": 12.5, \"note\": \"x\"}}\n"   // an extra kind, a text value
                + "Traceback (most recent call last):\n"
                + "{\"ts\": " + Num(now - 300) + ", \"pct\": {\"session\": 6}, \"resets\": \"never\", \"queue\": -4}\n"
                + "{\"ts\": " + Num(now - 200) + ", \"pct\": {\"session\": 7}, \"resets\": {\"session\": \"not a date\"}, \"queue\": 2.5}\n";
            File.WriteAllText(_path, text);
            ClaudeUsageReply reply = Ask();
            Assert.Equal(AdminResult.Ok, reply.Result);
            // the first line starts with a byte order mark and is skipped (CU16); the other three are kept, the Traceback line is not a sample
            Assert.Equal(3, reply.SampleCount);
            Assert.Contains(reply.Series, s => s.Kind == "weekly_opus" && s.Max == 12.5);
            Assert.DoesNotContain(reply.Series, s => s.Kind == "note");
            Assert.False(reply.QueueKnown);
            Assert.All(reply.Latest, l => Assert.Equal(0, l.ResetTs));
        }

        [Fact]
        public void CU09_ALogOfSeveralMegabytes_IsReadFromTheTailOnly()
        {
            double now = NowTs();
            var text = new StringBuilder();
            // about 6 MB: the old part (30 days old) must fall outside the bounded read, the recent part must be read
            string old = Sample(now - 40 * 86400, 1, 1);
            int oldLines = (int)(2.5 * 1024 * 1024 / old.Length);
            for (int i = 0; i < oldLines; i++) { text.Append(old); }
            string recent = Sample(now - 600, 2, 2);
            int recentLines = (int)(3.6 * 1024 * 1024 / recent.Length);
            for (int i = 0; i < recentLines; i++) { text.Append(recent); }
            File.WriteAllText(_path, text.ToString());
            Assert.True(new FileInfo(_path).Length > FileUsageLog.MaxBytes);
            ClaudeUsageReply reply = Ask(UsageRange.Last30Days);
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.True(reply.SampleCount <= FileUsageLog.MaxLines);
            Assert.Equal(2, reply.Latest.Single(l => l.Kind == "session").Percent);
        }

        [Fact]
        public void CU10_NoFileYet_IsConfiguredAndEmpty_AnEmptyFileToo()
        {
            ClaudeUsageReply missing = Ask();
            Assert.Equal(AdminResult.Ok, missing.Result);
            Assert.True(missing.Configured);
            Assert.Empty(missing.Latest);
            Assert.False(missing.QueueKnown);
            File.WriteAllText(_path, string.Empty);
            ClaudeUsageReply empty = Ask();
            Assert.True(empty.Configured);
            Assert.Equal(0, empty.SampleCount);
        }

        [Fact]
        public void CU11_TheLogPathIsADirectory_ThePlayerSeesOnlyTheFixedMessage_NoPathLeaks()
        {
            Directory.CreateDirectory(Path.Combine(_dir, "asdir"));
            var api = new AdminApi(new Host(), _players, new SyncRoomRepo(), _audit, new AdminSessions(), new FakeClock(), _log.Add, max => 0).WithUsageLog(new FileUsageLog(Path.Combine(_dir, "asdir")));
            string token = api.WebAuthenticate(new WebAuthRequest { Name = "Ada", Password = "secret1", RemoteKey = "k" }).Token;
            ClaudeUsageReply reply = api.GetClaudeUsage(new GetClaudeUsageRequest { Token = token });
            Assert.Equal(AdminResult.Failed, reply.Result);
            Assert.Equal(AdminApi.UsageUnavailableMessage, reply.Message);
            Assert.DoesNotContain(_dir, reply.Message);
            Assert.DoesNotContain(_log, l => l.Contains(_dir));
        }

        [Fact]
        public void CU12_CreatorPlayerAndBadToken_AreRefused_AndNothingIsAudited()
        {
            Append(Sample(NowTs() - 60, 5, 5));
            var creator = Assert.Throws<AdminCallException>(() => Ask(token: Login("Cree", creator: true)));
            Assert.Equal(AdminFailure.Forbidden, creator.Failure);
            var player = Assert.Throws<AdminCallException>(() => Ask(token: Login("Pia")));
            Assert.Equal(AdminFailure.Forbidden, player.Failure);
            var bad = Assert.Throws<AdminCallException>(() => Ask(token: "nope"));
            Assert.Equal(AdminFailure.Unauthenticated, bad.Failure);
            Assert.Equal(AdminResult.Ok, Ask().Result);   // the admin still reads, several times
            Assert.Equal(AdminResult.Ok, Ask(UsageRange.Last7Days).Result);
            Assert.Empty(_audit.Rows);
        }

        [Fact]
        public void CU13_TheCallNeverWritesTheFile()
        {
            Append(Sample(NowTs() - 60, 5, 5));
            byte[] before = File.ReadAllBytes(_path);
            DateTime stamp = File.GetLastWriteTimeUtc(_path);
            Ask(); Ask(UsageRange.Last30Days);
            Assert.Equal(before, File.ReadAllBytes(_path));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(_path));
            Assert.Equal(new[] { "usage.jsonl" }, Directory.GetFiles(_dir).Select(Path.GetFileName).ToArray());
        }

        [Fact]
        public void CU15_ASampleStampedInTheFuture_IsTheLatest_TheAgeIsZero_ObservationCU_O1()
        {
            // Observation CU-O1, not a finding: the spec says the age is never negative and samples are sorted by time; it does not say what a sample stamped
            // ahead of core's clock (clock skew on the host that writes the log) does. Observed: it sorts last, so it is the "latest" (age 0, so no stale notice)
            // and hides the real newest sample until core's clock passes its time. This pins what is observed today, so a change is noticed.
            double now = NowTs();
            File.WriteAllText(_path, Sample(now - 500, 1, 2) + Sample(now + 365 * 86400, 77, 78) + Sample(now - 100, 3, 3));
            ClaudeUsageReply reply = Ask();
            Assert.Equal(3, reply.SampleCount);
            Assert.Equal(0, reply.LatestAgeSeconds);
            Assert.Equal(77, reply.Latest.Single(l => l.Kind == "session").Percent);
            Assert.Equal(77, reply.Series.Single(s => s.Kind == "session").Current);
        }

        [Fact]
        public void CU16_AFileThatStartsWithAByteOrderMark_LosesOnlyItsFirstLine_ObservationCU_O2()
        {
            double now = NowTs();
            File.WriteAllText(_path, "\uFEFF" + Sample(now - 500, 1, 2) + Sample(now - 100, 3, 3));
            Assert.Equal(1, Ask().SampleCount);
        }

        [Fact]
        public void CU14_NoLogAttached_IsNotConfigured_AndNothingElseIsInTheReply()
        {
            var api = new AdminApi(new Host(), _players, new SyncRoomRepo(), _audit, new AdminSessions(), new FakeClock(), _log.Add, max => 0);
            string token = api.WebAuthenticate(new WebAuthRequest { Name = "Ada", Password = "secret1", RemoteKey = "k" }).Token;
            ClaudeUsageReply reply = api.GetClaudeUsage(new GetClaudeUsageRequest { Token = token });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.False(reply.Configured);
            Assert.Empty(reply.Latest);
            Assert.Empty(reply.Series);
            Assert.Equal(0, reply.SampleCount);
        }
    }
}
