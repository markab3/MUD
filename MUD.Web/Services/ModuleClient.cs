using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// Modules: the list, start/stop/restart and the per-module updates.
public interface IModuleClient
{
    // Modules. List is creator or admin; start, stop and restart are admin only. They only queue the request on core's supervisor
    // (the reply says so); the list shows the outcome. Same exceptions as the room calls.
    Task<IReadOnlyList<ModuleInfo>> ListModulesAsync(string token, CancellationToken cancellation = default);

    Task<ModuleActionReply> StartModuleAsync(string token, string name, CancellationToken cancellation = default);

    Task<ModuleActionReply> StopModuleAsync(string token, string name, CancellationToken cancellation = default);

    // Restart is admin only; core starts the new instance before it ends the old one, and restarting a stopped module starts it.
    // Every module, required ones included, can be started, stopped and restarted.
    Task<ModuleActionReply> RestartModuleAsync(string token, string name, CancellationToken cancellation = default);

    // Module updates (admin only; specs/ADMIN_API.md "Module updates"). StartModuleUpdate carries a module name and nothing else; StartModulesUpdateAll
    // carries nothing: core works out the targets itself. Same replies and exceptions as StartUpdateAsync.
    Task<StartUpdateReply> StartModuleUpdateAsync(string token, string name, CancellationToken cancellation = default);

    Task<StartUpdateReply> StartModulesUpdateAllAsync(string token, CancellationToken cancellation = default);

    // The in-memory log of one module (creator or admin, read-only). sinceId 0 = the newest maxLines lines; otherwise only lines after that id.
    Task<ModuleLogReply> GetModuleLogAsync(string token, string name, long sinceId, int maxLines, CancellationToken cancellation = default);
}

public sealed class GrpcModuleClient : GrpcCoreClient, IModuleClient
{
    public GrpcModuleClient(Admin.AdminClient client) : base(client) { }

    public async Task<IReadOnlyList<ModuleInfo>> ListModulesAsync(string token, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.ListModulesAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
        return reply.Modules.ToList();
    }

    public Task<ModuleActionReply> StartModuleAsync(string token, string name, CancellationToken cancellation = default) =>
        Call(() => _client.StartModuleAsync(new ModuleRequest { Token = token ?? string.Empty, Name = name ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public Task<ModuleActionReply> StopModuleAsync(string token, string name, CancellationToken cancellation = default) =>
        Call(() => _client.StopModuleAsync(new ModuleRequest { Token = token ?? string.Empty, Name = name ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public Task<ModuleActionReply> RestartModuleAsync(string token, string name, CancellationToken cancellation = default) =>
        Call(() => _client.RestartModuleAsync(new ModuleRequest { Token = token ?? string.Empty, Name = name ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    // A module update may wait for a fresh fetch of the repository (up to 30 s) before it answers.
    public Task<StartUpdateReply> StartModuleUpdateAsync(string token, string name, CancellationToken cancellation = default) =>
        Call(() => _client.StartModuleUpdateAsync(new ModuleRequest { Token = token ?? string.Empty, Name = name ?? string.Empty }, deadline: DateTime.UtcNow + TimeSpan.FromSeconds(45), cancellationToken: cancellation));

    public Task<StartUpdateReply> StartModulesUpdateAllAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.StartModulesUpdateAllAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + TimeSpan.FromSeconds(45), cancellationToken: cancellation));

    public Task<ModuleLogReply> GetModuleLogAsync(string token, string name, long sinceId, int maxLines, CancellationToken cancellation = default) =>
        Call(() => _client.GetModuleLogAsync(new ModuleLogRequest { Token = token ?? string.Empty, Name = name ?? string.Empty, SinceId = sinceId, MaxLines = maxLines }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
}
