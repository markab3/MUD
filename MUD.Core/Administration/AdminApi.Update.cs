using System;
using System.Collections.Generic;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Deployment;

namespace MUD.Core.Administration
{
    // The website's Update page (specs/DEPLOYMENT.md "Updating from the website"). Admin only on every call. A request names a component from a fixed
    // enum (StartUpdate) or a branch (SetUpdateBranch, checked against a strict pattern AND the remote) and nothing else: the script, the paths and the
    // counts come from core's configuration. The audit row is written before anything starts.
    public sealed partial class AdminApi
    {
        private UpdateManager _updates;
        private Func<int> _playersOnline;
        private IBranchInspector _branches;

        public const string BranchInvalidMessage = "A branch name may only use letters, digits and . _ / - , must not start with a dash, must not contain .. and is at most 100 characters.";
        public const string BranchNotFoundMessage = "That branch does not exist on the remote.";
        public const string BranchRemoteUnreachableMessage = "The remote could not be asked, so the branch was not changed.";
        public const string BranchBusyMessage = "An operation is running. Change the branch when it has finished.";
        public const string BranchWriteFailedMessage = "The branch could not be saved. Nothing was changed.";
        public const string BranchNoChangeMessage = "That is already the branch.";
        public const string ComponentMissingMessage = "Choose Update Core or Update Website.";

        /// <summary>Attaches the update support (null = updating is not configured). Called once by the host that builds the Admin service.</summary>
        public AdminApi WithUpdates(UpdateManager updates, Func<int> playersOnline)
        {
            _updates = updates;
            _playersOnline = playersOnline;
            return this;
        }

        /// <summary>The inspector the branch change tells about the new branch and asks about the remote's branches.</summary>
        public AdminApi WithBranchInspector(IBranchInspector branches)
        {
            _branches = branches;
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
                PlayersOnline = OnlineCount(),
                Branch = report.Branch,
                BranchSource = report.BranchSource,
                ConfiguredCountdownSeconds = report.CountdownSeconds
            };
            IBranchInspector branches = _branches;
            if (branches != null) { reply.RemoteBranches.AddRange(branches.CachedRemoteBranches); }
            if (report.Last != null)
            {
                reply.State = report.Last.State;
                reply.StartedAt = report.Last.StartedAt;
                reply.FinishedAt = report.Last.FinishedAt;
                reply.FromRelease = report.Last.FromRelease;
                reply.ToRelease = report.Last.ToRelease;
                reply.ExitCode = report.Last.ExitCode;
                reply.Problems.AddRange(report.Last.Problems);
                reply.Component = report.Last.Component;
                reply.Phase = report.Last.Phase;
                reply.PhaseMessage = report.Last.PhaseMessage;
                reply.TargetCommit = report.Last.TargetCommit;
                reply.CountdownEndsAt = report.Last.CountdownEndsAt;
                reply.CountdownSeconds = report.Last.CountdownSeconds;
                reply.ResultMessage = report.Last.ResultMessage;
                reply.CanAbort = updates.CanAbort();
                foreach (ModuleUpdateEntry m in report.Modules.Entries)
                {
                    reply.ModuleResults.Add(new ModuleUpdateResult { Name = m.Name, State = m.State, Step = m.Step, Message = m.Message });
                }
                reply.CurrentModule = report.Modules.CurrentModule;
                reply.CurrentStep = report.Modules.CurrentStep;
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
            UpdateTarget target = UpdateTarget.Core;
            bool targetKnown = request.Component == UpdateComponent.Core || request.Component == UpdateComponent.Web;
            if (targetKnown) { target = request.Component == UpdateComponent.Web ? UpdateTarget.Web : UpdateTarget.Core; }

            // Role check, reservation and audit run together on the game thread like every admin write. Launching does not.
            Mutate(request.Token, AdminRole.Admin, actor =>
            {
                if (!targetKnown) { early = UpdateReply(AdminResult.Invalid, ComponentMissingMessage); return 0; }
                if (updates == null) { early = UpdateReply(AdminResult.Refused, UpdateManager.NotConfiguredMessage); return 0; }
                switch (updates.Reserve())
                {
                    case StartUpdateResult.NotConfigured: early = UpdateReply(AdminResult.Refused, UpdateManager.NotConfiguredMessage); return 0;
                    case StartUpdateResult.AlreadyRunning: early = UpdateReply(AdminResult.Refused, UpdateManager.AlreadyRunningMessage); return 0;
                    case StartUpdateResult.RateLimited: early = UpdateReply(AdminResult.Refused, UpdateManager.RateLimitedMessage); return 0;
                }
                string head = Short(_branches == null ? string.Empty : _branches.CachedHeadCommit);
                List<AuditRecord> rows = BuildEntries(actor, "deployment", "update", "update", new List<AuditChange>
                {
                    new AuditChange("update", BsonNull.Value, UpdateManager.ComponentName(target) + " at " + (head.Length == 0 ? "unknown head" : head) + " on " + updates.Ref + " by " + actor.Player.PlayerName),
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
            try { started = updates.Launch(target); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Update: launch failed (" + ex.GetType().Name + ").");
                started = false;
            }
            Finish(entries, started);
            return started ? UpdateReply(AdminResult.Ok, UpdateManager.StartedMessage) : UpdateReply(AdminResult.Failed, UpdateManager.LaunchFailedMessage);
        }

        public AbortUpdateReply AbortUpdate(TokenRequest request)
        {
            UpdateManager updates = _updates;
            List<AuditRecord> entries = null;
            AbortUpdateReply early = null;
            Mutate(request.Token, AdminRole.Admin, actor =>
            {
                if (updates == null || !updates.IsConfigured()) { early = AbortReply(AdminResult.Refused, UpdateManager.NotConfiguredMessage); return 0; }
                switch (updates.CheckAbort())
                {
                    case AbortResult.NothingToAbort: early = AbortReply(AdminResult.Refused, UpdateManager.NothingToAbortMessage); return 0;
                    case AbortResult.TooLate: early = AbortReply(AdminResult.Refused, UpdateManager.AbortTooLateMessage); return 0;
                }
                List<AuditRecord> rows = BuildEntries(actor, "deployment", "update", "update", new List<AuditChange>
                {
                    new AuditChange("update-abort", BsonNull.Value, "restart cancelled by " + actor.Player.PlayerName),
                });
                if (!TryAudit(rows)) { early = AbortReply(AdminResult.AuditFailed, null); return 0; }
                entries = rows;
                return 0;
            });
            if (early != null) { return early; }
            bool written;
            try { written = updates.WriteAbortMarker(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { written = false; }
            Finish(entries, written);
            return written ? AbortReply(AdminResult.Ok, UpdateManager.AbortRecordedMessage) : AbortReply(AdminResult.Failed, UpdateManager.AbortFailedMessage);
        }

        public SetUpdateBranchReply SetUpdateBranch(SetUpdateBranchRequest request)
        {
            // Role first, on the calling thread: a non-admin learns nothing about the remote.
            Authorize(request.Token, AdminRole.Admin);
            UpdateManager updates = _updates;
            IBranchInspector inspector = _branches;
            UpdateBranchStore store = updates == null ? null : updates.BranchStore;
            if (updates == null || store == null || inspector == null || !updates.IsConfigured()) { return BranchReply(AdminResult.Refused, UpdateManager.NotConfiguredMessage, updates); }
            string branch = (request.Branch ?? string.Empty).Trim();
            if (RepoInspector.ValidBranch(branch) == null) { return BranchReply(AdminResult.Invalid, BranchInvalidMessage, updates); }
            if (string.Equals(branch, updates.Ref, StringComparison.Ordinal)) { return BranchReply(AdminResult.NoChange, BranchNoChangeMessage, updates); }
            if (updates.IsBusy()) { return BranchReply(AdminResult.Refused, BranchBusyMessage, updates); }

            // Asking the remote can take seconds: it happens off the game thread, before the audit.
            bool? exists;
            try { exists = inspector.BranchExistsOnRemote(branch); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exists = null; }
            if (exists == null) { return BranchReply(AdminResult.Failed, BranchRemoteUnreachableMessage, updates); }
            if (exists == false) { return BranchReply(AdminResult.NotFound, BranchNotFoundMessage, updates); }

            List<AuditRecord> entries = null;
            SetUpdateBranchReply early = null;
            string actorName = string.Empty;
            string old = updates.Ref ?? string.Empty;
            Mutate(request.Token, AdminRole.Admin, actor =>
            {
                actorName = actor.Player.PlayerName;
                if (!updates.TryHold()) { early = BranchReply(AdminResult.Refused, BranchBusyMessage, updates); return 0; }
                List<AuditRecord> rows = BuildEntries(actor, "deployment", "update", "update", new List<AuditChange>
                {
                    new AuditChange("branch", old, branch),
                });
                if (!TryAudit(rows)) { updates.Release(); early = BranchReply(AdminResult.AuditFailed, null, updates); return 0; }
                entries = rows;
                return 0;
            });
            if (early != null) { return early; }

            bool written = false;
            try
            {
                written = store.Write(branch, actorName);
                if (written) { inspector.SetBranch(branch); }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { written = false; }
            finally { updates.Release(); }
            Finish(entries, written);
            return written ? BranchReply(AdminResult.Ok, string.Empty, updates) : BranchReply(AdminResult.Failed, BranchWriteFailedMessage, updates);
        }

        private static string Short(string sha) { return string.IsNullOrEmpty(sha) ? string.Empty : (sha.Length > 10 ? sha.Substring(0, 10) : sha); }

        private static StartUpdateReply UpdateReply(AdminResult result, string message)
        {
            return new StartUpdateReply { Result = result, Message = message ?? string.Empty };
        }

        private static AbortUpdateReply AbortReply(AdminResult result, string message)
        {
            return new AbortUpdateReply { Result = result, Message = message ?? string.Empty };
        }

        private static SetUpdateBranchReply BranchReply(AdminResult result, string message, UpdateManager updates)
        {
            return new SetUpdateBranchReply { Result = result, Message = message ?? string.Empty, Branch = updates == null ? string.Empty : updates.Ref ?? string.Empty, BranchSource = updates == null ? string.Empty : updates.BranchSource };
        }
    }
}
