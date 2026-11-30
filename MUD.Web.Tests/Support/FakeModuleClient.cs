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

    // The module log: what a test puts here is what the fake answers, filtered by sinceId and maxLines like core does.
    public List<ModuleLogLine> LogLines { get; } = new();
    public ModuleLogReply? ModuleLogOverride { get; set; }
    public List<(string Name, long SinceId, int MaxLines)> ModuleLogCalls { get; } = new();

    public Task<ModuleLogReply> GetModuleLogAsync(string token, string name, long sinceId, int maxLines, CancellationToken cancellation = default)
    {
        CheckModuleCall(token);
        ModuleLogCalls.Add((name, sinceId, maxLines));
        if (ModuleLogOverride != null) { return Task.FromResult(ModuleLogOverride); }
        var after = LogLines.Where(l => l.Id > sinceId).ToList();
        var taken = after.Skip(Math.Max(0, after.Count - maxLines)).ToList();
        var reply = new ModuleLogReply { Result = AdminResult.Ok, HasOlder = taken.Count > 0 && LogLines.Any(l => l.Id < taken[0].Id) };
        reply.Lines.AddRange(taken);
        return Task.FromResult(reply);
    }

    public FakeModuleClient AddLog(long id, string source, string text)
    {
        LogLines.Add(new ModuleLogLine { Id = id, Time = "2026-11-30T12:00:00.000Z", Source = source, Text = text });
        return this;
    }
}
