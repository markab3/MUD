using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Deployment;

namespace MUD.Core.Administration
{
    // Module updates from the Modules page (specs/ADMIN_API.md "Module updates", specs/DEPLOYMENT.md "Module updates"). Admin only on both calls, checked
    // on the calling thread and again on the game thread. A request carries a module NAME (checked against ^[a-z0-9_]{1,60}$ and against the module list of
    // the branch AFTER a fresh fetch) or nothing at all (update all: core works the targets out itself). The reservation, the audit row and only then the launch
    // follow StartUpdate exactly: one operation at a time (the Update page's lock), audit first, the same transient unit and wrapper.
    public sealed partial class AdminApi
    {
        public const string ModuleNameInvalidMessage = "That is not a module name.";
        public const string ModuleNotInBranchMessage = "That module is not in the branch.";
        public const string ModuleUpToDateMessage = "That module does not need updating.";
        public const string NothingToUpdateMessage = "All modules are up to date.";
        public const string FreshFetchFailedMessage = "The repository could not be fetched, so nothing was started.";
        public const string ModuleUpdateStartedMessage = "The module update has started. It checks the branch, builds, puts the new release in place and hands running modules over.";
        public const string ModulesUpdateStartedMessage = "The update of the modules has started. It builds them once, puts one new release in place and hands running modules over one at a time.";

        public StartUpdateReply StartModuleUpdate(ModuleRequest request)
        {
            Authorize(request.Token, AdminRole.Admin);
            string name = request.Name ?? string.Empty;
            if (!ModuleDeployment.Name.IsMatch(name)) { return UpdateReply(AdminResult.Invalid, ModuleNameInvalidMessage); }
            return StartModules(request.Token, name);
        }

        public StartUpdateReply StartModulesUpdateAll(TokenRequest request)
        {
            Authorize(request.Token, AdminRole.Admin);
            return StartModules(request.Token, null);
        }

        // name == null: update every module that needs it.
        private StartUpdateReply StartModules(string token, string name)
        {
            UpdateManager updates = _updates;
            DeploymentStatusService service = _deployment;
            if (updates == null || service == null || !updates.IsConfigured()) { return UpdateReply(AdminResult.Refused, UpdateManager.NotConfiguredMessage); }
            if (updates.IsBusy()) { return UpdateReply(AdminResult.Refused, UpdateManager.AlreadyRunningMessage); }

            // The fetch takes seconds: it happens here, off the game thread, before the audit. Targets come from this answer, never from the request.
            DeploymentStatus status;
            try { status = service.GetFresh(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Module update: the status could not be read (" + ex.GetType().Name + ").");
                return UpdateReply(AdminResult.Refused, FreshFetchFailedMessage);
            }
            if (status.HeadCommit.Length == 0 || status.Error.Length > 0) { return UpdateReply(AdminResult.Refused, FreshFetchFailedMessage); }

            List<ComponentStatus> modules = status.Components.Where(c => c.Kind == "module" && c.RepoPath.Length > 0).ToList();
            List<ComponentStatus> targets;
            if (name != null)
            {
                ComponentStatus one = modules.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
                if (one == null) { return UpdateReply(AdminResult.NotFound, ModuleNotInBranchMessage); }
                if (!one.UpdateNeeded) { return UpdateReply(AdminResult.NoChange, ModuleUpToDateMessage); }
                targets = new List<ComponentStatus> { one };
            }
            else
            {
                targets = modules.Where(c => c.UpdateNeeded).OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
                if (targets.Count == 0) { return UpdateReply(AdminResult.NoChange, NothingToUpdateMessage); }
            }
            List<string> names = targets.Select(c => c.Name).ToList();
            // Modules whose deployed build is already the head's (only the hand-over is missing) are not built again.
            List<string> handOverOnly = targets.Where(c => c.ModuleStatusCode == ModuleStatusCode.DeployedNotRunning).Select(c => c.Name).ToList();
            string component = UpdateManager.ModulesComponent(names);
            if (component == null) { return UpdateReply(AdminResult.Refused, ModuleNameInvalidMessage); }
            string head = Short(status.HeadCommit);

            List<AuditRecord> entries = null;
            StartUpdateReply early = null;
            Mutate(token, AdminRole.Admin, actor =>
            {
                switch (updates.Reserve())
                {
                    case StartUpdateResult.NotConfigured: early = UpdateReply(AdminResult.Refused, UpdateManager.NotConfiguredMessage); return 0;
                    case StartUpdateResult.AlreadyRunning: early = UpdateReply(AdminResult.Refused, UpdateManager.AlreadyRunningMessage); return 0;
                    case StartUpdateResult.RateLimited: early = UpdateReply(AdminResult.Refused, UpdateManager.RateLimitedMessage); return 0;
                }
                List<AuditRecord> rows = BuildEntries(actor, "deployment", "update", "update", new List<AuditChange>
                {
                    new AuditChange("update", BsonNull.Value, component + " at " + head + " on " + updates.Ref + " by " + actor.Player.PlayerName),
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
            try { started = updates.LaunchModules(names, handOverOnly); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Module update: launch failed (" + ex.GetType().Name + ").");
                updates.Release();
                started = false;
            }
            Finish(entries, started);
            if (!started) { return UpdateReply(AdminResult.Failed, UpdateManager.LaunchFailedMessage); }
            return UpdateReply(AdminResult.Ok, name == null ? ModulesUpdateStartedMessage : ModuleUpdateStartedMessage);
        }
    }
}
