using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Components;
using MUD.Core.GameObjects;
using MUD.Core.Generation.Terrains;
using MUD.Core.Modules;
using MUD.Core.Repositories;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Skills;
using MUD.Data;

namespace MUD.Core.Administration
{
    // Listing and controlling modules (start, stop, restart, hand-over).
    public sealed partial class AdminApi
    {
        public const string ModuleNotFoundMessage = "No module with that name is known to core.";
        public const string ModulesUnavailableMessage = "The module supervisor is not running.";
        public const string ModuleAlreadyRunningMessage = "The module is already running or starting; nothing was changed.";
        public const string ModuleAlreadyStoppedMessage = "The module is already stopped; nothing was changed.";
        public const string ModuleAlreadyStoppingMessage = "The module is already stopping; nothing was changed.";
        public const string ModuleStartQueuedMessage = "Start requested. The module changes state shortly; refresh the list to see it.";
        public const string ModuleStopQueuedMessage = "Stop requested. The module changes state shortly; refresh the list to see it.";
        public const string ModuleRestartQueuedMessage = "Restart requested. The module changes state shortly; refresh the list to see it.";

        /// <summary>Every module the supervisor knows (directory discovery, D67), running or not. Creator or admin.</summary>
        public ListModulesReply ListModules(TokenRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            var reply = new ListModulesReply();
            IReadOnlyList<ModuleStatus> statuses = _modules == null ? null : _modules.GetStatuses();
            if (statuses != null) { reply.Modules.AddRange(statuses.Select(ModuleInfoFrom)); }
            return reply;
        }

        public ModuleActionReply StartModule(ModuleRequest request)
        {
            return ControlModule(request, "start");
        }

        public ModuleActionReply StopModule(ModuleRequest request)
        {
            return ControlModule(request, "stop");
        }

        public ModuleActionReply RestartModule(ModuleRequest request)
        {
            return ControlModule(request, "restart");
        }

        // Admin only (a stopped module changes the whole game). The role check and the request both run on the game thread; the supervisor
        // itself only queues the work for its own thread, where the process work happens. Audit first: no row, no request.
        private ModuleActionReply ControlModule(ModuleRequest request, string action)
        {
            string name = request.Name ?? string.Empty;
            return Mutate(request.Token, AdminRole.Admin, actor =>
            {
                if (_modules == null) { return ModuleReply(AdminResult.Refused, ModulesUnavailableMessage, null); }
                IReadOnlyList<ModuleStatus> all = _modules.GetStatuses();
                if (all == null) { return ModuleReply(AdminResult.Refused, ModulesUnavailableMessage, null); }
                ModuleStatus status = all.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                if (status == null) { return ModuleReply(AdminResult.NotFound, ModuleNotFoundMessage, null); }

                bool starting = action == "start";
                bool restarting = action == "restart";
                // Restart of a stopped module is a start (the supervisor does the same), so it gets the start's checks and is audited as one.
                if (restarting && status.State == ModuleState.Stopped) { starting = true; action = "start"; restarting = false; }
                if (restarting)
                {
                    if (status.State == ModuleState.Stopping) { return ModuleReply(AdminResult.Refused, ModuleAlreadyStoppingMessage, status); }
                    // A restart ends in a start when the module is not Ready, so a module that cannot start is refused here too.
                    if (!string.IsNullOrEmpty(status.Problem) || status.FolderMissing) { return ModuleReply(AdminResult.Refused, "The module cannot be restarted: " + (status.Problem ?? "its folder is gone") + ".", status); }
                }
                else if (starting)
                {
                    if (status.State == ModuleState.Starting || status.State == ModuleState.Connected || status.State == ModuleState.Ready) { return ModuleReply(AdminResult.NoChange, ModuleAlreadyRunningMessage, status); }
                    if (status.State == ModuleState.Stopping) { return ModuleReply(AdminResult.Refused, ModuleAlreadyStoppingMessage, status); }
                    // The supervisor logs and ignores a start for a module it cannot start (no executable, bad --describe, contract mismatch).
                    if (!string.IsNullOrEmpty(status.Problem) || status.FolderMissing) { return ModuleReply(AdminResult.Refused, "The module cannot be started: " + (status.Problem ?? "its folder is gone") + ".", status); }
                }
                else
                {
                    if (status.State == ModuleState.Stopped) { return ModuleReply(AdminResult.NoChange, ModuleAlreadyStoppedMessage, status); }
                    if (status.State == ModuleState.Stopping) { return ModuleReply(AdminResult.NoChange, ModuleAlreadyStoppingMessage, status); }
                }

                List<AuditRecord> entries = BuildEntries(actor, "module", status.Name, status.Name, new List<FieldChange>
                {
                    new FieldChange("Action", BsonNull.Value, action),
                });
                if (!TryAudit(entries)) { return ModuleReply(AdminResult.AuditFailed, null, status); }

                string answer = restarting ? _modules.RequestRestart(status.Name) : starting ? _modules.RequestStart(status.Name) : _modules.RequestStop(status.Name);
                bool queued = answer != null;
                Finish(entries, queued);
                if (!queued) { return ModuleReply(AdminResult.Refused, ModulesUnavailableMessage, status); }
                return ModuleReply(AdminResult.Ok, restarting ? ModuleRestartQueuedMessage : starting ? ModuleStartQueuedMessage : ModuleStopQueuedMessage, status);
            });
        }

        public const string ModuleHandOverQueuedMessage = "Hand-over requested. The new build starts next to the running one; follow the progress on the operations list.";

        /// <summary>
        /// Module hand-over (MODULES 5.3b). Admin only at the first look and again on the game thread. The request names the module and nothing else;
        /// core finds the new build in the release `current` points at. Order: check and reserve (supervisor thread, may run --describe, never on the game
        /// thread), then on the game thread the role again, the audit row, and only then the start. No row, no hand-over.
        /// </summary>
        public ModuleActionReply StartModuleHandOver(ModuleRequest request)
        {
            string name = request.Name ?? string.Empty;
            Authorize(request.Token, AdminRole.Admin);
            if (_modules == null) { return ModuleReply(AdminResult.Refused, ModulesUnavailableMessage, null); }
            IReadOnlyList<ModuleStatus> all = _modules.GetStatuses();
            if (all == null) { return ModuleReply(AdminResult.Refused, ModulesUnavailableMessage, null); }
            ModuleStatus status = all.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
            if (status == null) { return ModuleReply(AdminResult.NotFound, ModuleNotFoundMessage, null); }

            HandOverPlanInfo plan = _modules.PrepareHandOver(status.Name);
            if (plan == null) { return ModuleReply(AdminResult.Refused, ModulesUnavailableMessage, status); }
            if (plan.Result == HandOverPlanResult.NoChange) { return ModuleReply(AdminResult.NoChange, plan.Message, status); }
            if (plan.Result == HandOverPlanResult.NotFound) { return ModuleReply(AdminResult.NotFound, ModuleNotFoundMessage, null); }
            if (plan.Result != HandOverPlanResult.Ready) { return ModuleReply(AdminResult.Refused, plan.Message, status); }

            try
            {
                return Mutate(request.Token, AdminRole.Admin, actor =>
                {
                    List<AuditRecord> entries = BuildEntries(actor, "module", status.Name, status.Name, new List<FieldChange>
                    {
                        new FieldChange("handover", plan.OldVersion ?? string.Empty, plan.NewVersion ?? string.Empty),
                    });
                    if (!TryAudit(entries)) { _modules.CancelHandOver(status.Name); return ModuleReply(AdminResult.AuditFailed, null, status); }
                    string answer = _modules.BeginHandOver(status.Name);
                    bool queued = answer != null;
                    Finish(entries, queued);
                    if (!queued) { return ModuleReply(AdminResult.Refused, ModulesUnavailableMessage, status); }
                    return ModuleReply(AdminResult.Ok, ModuleHandOverQueuedMessage, status);
                });
            }
            catch (AdminCallException)
            {
                // The role changed or the game did not run the call: the reservation must not keep the one slot.
                _modules.CancelHandOver(status.Name);
                throw;
            }
        }

        private static ModuleActionReply ModuleReply(AdminResult result, string message, ModuleStatus status)
        {
            var reply = new ModuleActionReply { Result = result, Message = message ?? string.Empty };
            if (status != null) { reply.Module = ModuleInfoFrom(status); }
            return reply;
        }

        public static ModuleInfo ModuleInfoFrom(ModuleStatus status)
        {
            string failure = !string.IsNullOrEmpty(status.Problem) ? status.Problem
                : status.State == ModuleState.Refused && !string.IsNullOrEmpty(status.RefusalReason) ? "core refused it: " + status.RefusalReason
                : status.Detail;
            return new ModuleInfo
            {
                Name = status.Name ?? string.Empty,
                Version = status.Version ?? string.Empty,
                State = (ModuleRunState)((int)status.State + 1),
                Running = status.State == ModuleState.Connected || status.State == ModuleState.Ready,
                Required = status.Required,
                LastFailure = failure ?? string.Empty,
                FolderMissing = status.FolderMissing
            };
        }
    }
}
