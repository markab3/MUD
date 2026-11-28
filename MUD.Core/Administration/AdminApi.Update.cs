using System;
using System.Collections.Generic;
using MongoDB.Bson;
using MUD.Contracts;

namespace MUD.Core.Administration
{
    // The website's Update page (specs/DEPLOYMENT.md "Updating from the website"). Admin only on both calls. The request names nothing: the ref,
    // the script and the paths come from core's configuration (UpdateManager). The audit row is written before anything starts.
    public sealed partial class AdminApi
    {
        private UpdateManager _updates;
        private Func<int> _playersOnline;

        /// <summary>Attaches the update support (null = updating is not configured). Called once by the host that builds the Admin service.</summary>
        public AdminApi WithUpdates(UpdateManager updates, Func<int> playersOnline)
        {
            _updates = updates;
            _playersOnline = playersOnline;
            return this;
        }

        public UpdateStatusReply GetUpdateStatus(TokenRequest request)
        {
            Authorize(request.Token, AdminRole.Admin);
            UpdateManager updates = _updates;
            if (updates == null || !updates.IsConfigured())
            {
                return new UpdateStatusReply { Result = AdminResult.Refused, Message = UpdateManager.NotConfiguredMessage, PlayersOnline = -1 };
            }
            UpdateReport report = updates.Report();
            var reply = new UpdateStatusReply
            {
                Result = AdminResult.Ok,
                Enabled = true,
                Running = report.Running,
                ConfiguredRef = report.ConfiguredRef,
                LiveRef = report.LiveRef,
                LiveSha = report.LiveSha,
                LiveRelease = report.LiveRelease,
                RemoteHead = report.RemoteHead,
                PlayersOnline = OnlineCount()
            };
            if (report.Last != null)
            {
                reply.State = report.Last.State;
                reply.StartedAt = report.Last.StartedAt;
                reply.FinishedAt = report.Last.FinishedAt;
                reply.FromRelease = report.Last.FromRelease;
                reply.ToRelease = report.Last.ToRelease;
                reply.ExitCode = report.Last.ExitCode;
                reply.Problems.AddRange(report.Last.Problems);
            }
            reply.LogTail.AddRange(report.LogTail);
            return reply;
        }

        // Best effort and read-only: the count is taken on the game thread; -1 when it could not be.
        private int OnlineCount()
        {
            Func<int> count = _playersOnline;
            if (count == null) { return -1; }
            try
            {
                int n;
                return _host.TryRunOnGameThread(count, out n) ? n : -1;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return -1; }
        }

        public StartUpdateReply StartUpdate(StartUpdateRequest request)
        {
            UpdateManager updates = _updates;
            List<AuditRecord> entries = null;
            StartUpdateReply early = null;

            // Role check, reservation and audit run together on the game thread like every admin write. Launching does not.
            Mutate(request.Token, AdminRole.Admin, actor =>
            {
                if (updates == null) { early = UpdateReply(AdminResult.Refused, UpdateManager.NotConfiguredMessage); return 0; }
                switch (updates.Reserve())
                {
                    case StartUpdateResult.NotConfigured: early = UpdateReply(AdminResult.Refused, UpdateManager.NotConfiguredMessage); return 0;
                    case StartUpdateResult.AlreadyRunning: early = UpdateReply(AdminResult.Refused, UpdateManager.AlreadyRunningMessage); return 0;
                    case StartUpdateResult.RateLimited: early = UpdateReply(AdminResult.Refused, UpdateManager.RateLimitedMessage); return 0;
                }
                List<AuditRecord> rows = BuildEntries(actor, "deployment", "update", "update", new List<AuditChange>
                {
                    new AuditChange("update", BsonNull.Value, updates.Ref + " by " + actor.Player.PlayerName),
                });
                if (!TryAudit(rows))
                {
                    updates.Release();      // nothing starts
                    early = UpdateReply(AdminResult.AuditFailed, null);
                    return 0;
                }
                entries = rows;
                return 0;
            });

            if (early != null) { return early; }

            bool started;
            try { started = updates.Launch(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Update: launch failed (" + ex.GetType().Name + ").");
                started = false;
            }
            Finish(entries, started);
            return started ? UpdateReply(AdminResult.Ok, UpdateManager.StartedMessage) : UpdateReply(AdminResult.Failed, UpdateManager.LaunchFailedMessage);
        }

        private static StartUpdateReply UpdateReply(AdminResult result, string message)
        {
            return new StartUpdateReply { Result = result, Message = message ?? string.Empty };
        }
    }
}
