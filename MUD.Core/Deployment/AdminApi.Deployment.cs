using System;
using MUD.Contracts;
using MUD.Core.Deployment;

namespace MUD.Core.Administration
{
    // GetDeploymentStatus (specs/ADMIN_API.md "Deployment status"): what runs, what is deployed and what the configured branch holds. Creator or
    // admin like ListModules, read-only, nothing audited, nothing in the request. The git work happens in the repository inspector, never on the game thread.
    public sealed partial class AdminApi
    {
        private DeploymentStatusService _deployment;

        /// <summary>Attaches the deployment status support (null = the reply has no data). Called once by the host that builds the Admin service.</summary>
        public AdminApi WithDeploymentStatus(DeploymentStatusService deployment)
        {
            _deployment = deployment;
            return this;
        }

        public const string DeploymentUnavailableMessage = "Deployment status is not available on this host.";

        public DeploymentStatusReply GetDeploymentStatus(TokenRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            DeploymentStatusService service = _deployment;
            if (service == null) { return new DeploymentStatusReply { Result = AdminResult.Refused, Message = DeploymentUnavailableMessage }; }
            DeploymentStatus status;
            try { status = service.Get(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Deployment status failed (" + ex.GetType().Name + ").");
                return new DeploymentStatusReply { Result = AdminResult.Failed, Message = DeploymentUnavailableMessage };
            }
            return Map(status);
        }

        public static DeploymentStatusReply Map(DeploymentStatus status)
        {
            var reply = new DeploymentStatusReply
            {
                Result = AdminResult.Ok,
                Branch = status.Branch, HeadCommit = status.HeadCommit, HeadSubject = status.HeadSubject, BranchSource = status.BranchSource, FetchedAt = status.FetchedAt, RepoError = status.Error, CurrentRelease = status.CurrentRelease
            };
            foreach (ComponentStatus c in status.Components)
            {
                var item = new ComponentDeployment
                {
                    Name = c.Name, Kind = c.Kind, State = c.State, HeadSourceTree = c.HeadSourceTree, CommitsBehind = c.CommitsBehind, TouchesOwnPaths = c.TouchesOwnPaths,
                    Running = new RunningInfo(),
                    Deployed = new DeployedInfo()
                };
                if (c.Running != null)
                {
                    item.Running = new RunningInfo { Present = true, Alive = c.Running.Alive, Branch = c.Running.Branch, Commit = c.Running.Commit, Release = c.Running.Release, StartedAt = c.Running.StartedAt, Pid = c.Running.Pid };
                }
                if (c.Deployed != null)
                {
                    item.Deployed = new DeployedInfo { Present = true, Branch = c.DeployedBranch, Commit = c.Deployed.Commit, SourceTree = c.Deployed.SourceTree, Release = c.DeployedRelease, Legacy = c.Deployed.Legacy };
                }
                if (c.Kind == "module")
                {
                    item.RepoPath = c.RepoPath; item.Enabled = c.Enabled; item.ModuleStatus = c.ModuleStatusCode; item.UpdateNeeded = c.UpdateNeeded;
                    if (c.Supervisor != null) { item.Module = ModuleInfoFrom(c.Supervisor); }
                }
                item.ChangedAreas.AddRange(c.ChangedAreas);
                reply.Components.Add(item);
            }
            foreach (OperationEntry o in status.Operations)
            {
                reply.Operations.Add(new OperationInfo
                {
                    Id = o.Id, Component = o.Component, Kind = o.Kind, Phase = o.Phase, State = o.State, StartedAt = o.StartedAt, FinishedAt = o.FinishedAt,
                    FromCommit = o.FromCommit, ToCommit = o.ToCommit, Message = o.Message, LogPath = o.LogPath
                });
            }
            return reply;
        }
    }
}
