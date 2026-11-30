using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's deployment status and Update page calls. Tests set the replies, or queue replies and failures in UpdateScript / DeploymentScript.
public class FakeDeploymentClient : IDeploymentClient
{
    public bool Unavailable { get; set; }
    public bool RefuseBecauseSessionEnded { get; set; }
    public bool RefuseModuleCalls { get; set; }

    public UpdateStatusReply UpdateStatus { get; set; } = new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, ConfiguredRef = "hermes", PlayersOnline = 0 };
    public Queue<object> UpdateScript { get; } = new();   // UpdateStatusReply, or an Exception to throw
    public StartUpdateReply StartUpdateResult { get; set; } = new StartUpdateReply { Result = AdminResult.Ok, Message = "The update has started." };
    public List<string> UpdateStatusCalls { get; } = new();
    public List<(string Token, UpdateComponent Component)> StartUpdateCalls { get; } = new();
    public AbortUpdateReply AbortUpdateResult { get; set; } = new AbortUpdateReply { Result = AdminResult.Ok, Message = "The restart is being cancelled." };
    public List<string> AbortUpdateCalls { get; } = new();
    public SetUpdateBranchReply SetBranchResult { get; set; } = new SetUpdateBranchReply { Result = AdminResult.Ok, Branch = "hermes", BranchSource = "set on the website" };
    public List<(string Token, string Branch)> SetBranchCalls { get; } = new();

    public DeploymentStatusReply DeploymentStatus { get; set; } = new DeploymentStatusReply { Result = AdminResult.Ok };
    public Queue<object> DeploymentScript { get; } = new();   // DeploymentStatusReply, or an Exception to throw (one per call, then the last repeats)
    public int DeploymentCalls { get; private set; }
    public Task<DeploymentStatusReply> GetDeploymentStatusAsync(string token, CancellationToken cancellation = default)
    {
        DeploymentCalls++;
        if (DeploymentScript.Count > 0)
        {
            var next = DeploymentScript.Count > 1 ? DeploymentScript.Dequeue() : DeploymentScript.Peek();
            if (next is Exception ex) { throw ex; }
            return Task.FromResult((DeploymentStatusReply)next);
        }
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseModuleCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        return Task.FromResult(DeploymentStatus);
    }

    public Task<UpdateStatusReply> GetUpdateStatusAsync(string token, CancellationToken cancellation = default)
    {
        UpdateStatusCalls.Add(token);
        if (UpdateScript.Count > 0)
        {
            var next = UpdateScript.Count > 1 ? UpdateScript.Dequeue() : UpdateScript.Peek();
            if (next is Exception ex) { throw ex; }
            return Task.FromResult((UpdateStatusReply)next);
        }
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseModuleCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        return Task.FromResult(UpdateStatus);
    }

    public Task<AbortUpdateReply> AbortUpdateAsync(string token, CancellationToken cancellation = default)
    {
        AbortUpdateCalls.Add(token);
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseModuleCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        return Task.FromResult(AbortUpdateResult);
    }

    public Task<SetUpdateBranchReply> SetUpdateBranchAsync(string token, string branch, CancellationToken cancellation = default)
    {
        SetBranchCalls.Add((token, branch));
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseModuleCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        return Task.FromResult(SetBranchResult);
    }

    public Task<StartUpdateReply> StartUpdateAsync(string token, UpdateComponent component, CancellationToken cancellation = default)
    {
        StartUpdateCalls.Add((token, component));
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseModuleCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        return Task.FromResult(StartUpdateResult);
    }
}
