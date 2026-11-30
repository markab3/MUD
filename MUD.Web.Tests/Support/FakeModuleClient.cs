using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's module calls and per-module updates. It keeps the modules it is given; start, stop and restart record the call and answer with the reply a test sets.
public class FakeModuleClient : IModuleClient
{
    public bool Unavailable { get; set; }
    public bool RefuseBecauseSessionEnded { get; set; }

    public Dictionary<string, ModuleInfo> Modules { get; } = new();
    public bool RefuseModuleCalls { get; set; }
    public AdminResult ModuleActionResult { get; set; } = AdminResult.Ok;
    public string ModuleActionMessage { get; set; } = string.Empty;
    public List<string> ModuleStarts { get; } = new();
    public List<string> ModuleStops { get; } = new();
    public List<string> ModuleRestarts { get; } = new();
    public List<string> ModuleTokens { get; } = new();

    public FakeModuleClient AddModule(string name, ModuleRunState state = ModuleRunState.Stopped, bool required = false, string version = "1.0", string lastFailure = "")
    {
        Modules[name] = new ModuleInfo
        {
            Name = name, Version = version, State = state, Required = required, LastFailure = lastFailure,
            Running = state == ModuleRunState.Connected || state == ModuleRunState.Ready,
        };
        return this;
    }

    private void CheckModuleCall(string token)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        ModuleTokens.Add(token);
        if (RefuseModuleCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
    }

    public Task<IReadOnlyList<ModuleInfo>> ListModulesAsync(string token, CancellationToken cancellation = default)
    {
        CheckModuleCall(token);
        return Task.FromResult<IReadOnlyList<ModuleInfo>>(Modules.Values.OrderBy(m => m.Name, StringComparer.Ordinal).ToList());
    }

    public Task<ModuleActionReply> StartModuleAsync(string token, string name, CancellationToken cancellation = default)
    {
        CheckModuleCall(token);
        ModuleStarts.Add(name);
        return Task.FromResult(ModuleReply(name));
    }

    public Task<ModuleActionReply> StopModuleAsync(string token, string name, CancellationToken cancellation = default)
    {
        CheckModuleCall(token);
        ModuleStops.Add(name);
        return Task.FromResult(ModuleReply(name));
    }

    public Task<ModuleActionReply> RestartModuleAsync(string token, string name, CancellationToken cancellation = default)
    {
        CheckModuleCall(token);
        ModuleRestarts.Add(name);
        return Task.FromResult(ModuleReply(name));
    }

    // Module updates: the reply a test sets, and the calls the page made.
    public StartUpdateReply StartModuleUpdateResult { get; set; } = new StartUpdateReply { Result = AdminResult.Ok, Message = "The module update has started." };
    public List<(string Token, string Name)> StartModuleUpdateCalls { get; } = new();
    public List<string> StartModulesUpdateAllCalls { get; } = new();

    public Task<StartUpdateReply> StartModuleUpdateAsync(string token, string name, CancellationToken cancellation = default)
    {
        StartModuleUpdateCalls.Add((token, name));
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseModuleCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        return Task.FromResult(StartModuleUpdateResult);
    }

    public Task<StartUpdateReply> StartModulesUpdateAllAsync(string token, CancellationToken cancellation = default)
    {
        StartModulesUpdateAllCalls.Add(token);
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseModuleCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        return Task.FromResult(StartModuleUpdateResult);
    }

    private ModuleActionReply ModuleReply(string name)
    {
        var reply = new ModuleActionReply { Result = ModuleActionResult, Message = ModuleActionMessage };
        if (Modules.TryGetValue(name, out var module)) { reply.Module = module; }
        return reply;
    }
}
