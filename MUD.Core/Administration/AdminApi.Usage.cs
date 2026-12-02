using System;
using MUD.Contracts;
using MUD.Core.Usage;

namespace MUD.Core.Administration
{
    // GetClaudeUsage (specs/ADMIN_API.md "Claude usage"): the Claude plan usage history from the log the usage cron job writes. Admin only, read-only,
    // nothing audited (it changes nothing and reads nothing secret). The file is read on the calling thread, never on the game thread.
    public sealed partial class AdminApi
    {
        private IUsageLog _usageLog;

        /// <summary>Attaches the usage log (null = not configured). Called once by the host that builds the Admin service.</summary>
        public AdminApi WithUsageLog(IUsageLog usageLog)
        {
            _usageLog = usageLog;
            return this;
        }

        public const string UsageUnavailableMessage = "The usage log could not be read.";

        public ClaudeUsageReply GetClaudeUsage(GetClaudeUsageRequest request)
        {
            Authorize(request.Token, AdminRole.Admin);
            IUsageLog log = _usageLog;
            if (log == null) { return new ClaudeUsageReply { Result = AdminResult.Ok, Configured = false }; }
            TimeSpan window;
            switch (request.Range)
            {
                case UsageRange.Last7Days: window = TimeSpan.FromDays(7); break;
                case UsageRange.Last30Days: window = TimeSpan.FromDays(30); break;
                default: window = TimeSpan.FromHours(24); break;
            }
            double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            UsageReport report;
            try { report = log.Read(window, now); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Usage log read failed (" + ex.GetType().Name + ").");
                return new ClaudeUsageReply { Result = AdminResult.Failed, Message = UsageUnavailableMessage };
            }
            return Map(report);
        }

        public static ClaudeUsageReply Map(UsageReport report)
        {
            var reply = new ClaudeUsageReply
            {
                Result = AdminResult.Ok, Configured = report.Configured, LatestAgeSeconds = report.LatestAgeSeconds,
                FirstTs = report.FirstTs, LastTs = report.LastTs, SampleCount = report.SampleCount
            };
            if (report.Latest != null)
            {
                reply.LatestTs = report.Latest.Ts;
                foreach (var pair in report.Latest.Percents) { reply.Latest.Add(new ClaudeUsageLimit { Kind = pair.Key, Percent = pair.Value, ResetTs = report.LatestResets.TryGetValue(pair.Key, out double reset) ? reset : 0 }); }
            }
            reply.QueueKnown = report.QueueItems.HasValue;
            reply.QueueItems = report.QueueItems ?? 0;
            foreach (UsageSeries series in report.Series)
            {
                var item = new ClaudeUsageSeries { Kind = series.Kind, Min = series.Min, Max = series.Max, Current = series.Current };
                foreach (UsagePoint point in series.Points) { item.Points.Add(new ClaudeUsagePoint { Ts = point.Ts, Percent = point.Percent }); }
                reply.Series.Add(item);
            }
            return reply;
        }
    }
}
