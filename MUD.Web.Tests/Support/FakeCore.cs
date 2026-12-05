using Microsoft.Extensions.DependencyInjection;
using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// What stands in for core when a whole page is rendered: one fake per interface of the web's view of core, each reachable by name
// (core.Area, core.Room, ...). It implements no client interface itself. A page test seeds the fakes its page uses and passes this
// to the page harness, which registers each fake under the interface it fakes. Tests of a presenter or a service that takes one
// interface build and pass that one fake (new FakeAreaClient()) and do not use this.
// The write-only switches below say "core is down / refuses / crashes" for every fake that has the switch; the Add* methods are
// seeding shortcuts that forward to the fake that owns the record.
public sealed class FakeCore
{
    public FakeSessionClient Session { get; } = new();
    public FakeRoomClient Room { get; } = new();
    public FakePlayerClient Player { get; } = new();
    public FakeModuleClient Module { get; } = new();
    public FakeBehaviorClient Behavior { get; } = new();
    public FakeCommandClient Command { get; } = new();
    public FakeGenerationClient Generation { get; } = new();
    public FakeSeedMapClient SeedMap { get; } = new();
    public FakeWoundTypeClient WoundType { get; } = new();
    public FakeDeploymentClient Deployment { get; } = new();
    public FakeUsageClient Usage { get; } = new();
    public FakeTerrainLibraryClient TerrainLibrary { get; } = new();
    public FakeAreaClient Area { get; } = new();
    public FakeItemTemplateClient ItemTemplate { get; } = new();
    public FakeNpcTemplateClient NpcTemplate { get; } = new();

    // Core could not answer any call.
    public bool Unavailable
    {
        set
        {
            Usage.Unavailable = Session.Unavailable = Room.Unavailable = Player.Unavailable = Module.Unavailable = Behavior.Unavailable = Command.Unavailable = Generation.Unavailable = value;
            SeedMap.Unavailable = WoundType.Unavailable = Deployment.Unavailable = TerrainLibrary.Unavailable = Area.Unavailable = ItemTemplate.Unavailable = NpcTemplate.Unavailable = value;
        }
    }

    // Any other failure on the area, item template and NPC template calls.
    public bool Crash { set { Area.Crash = ItemTemplate.Crash = NpcTemplate.Crash = value; } }

    // Core refused the room, generation and seed map calls (what the old shared fake's RefuseRoomCalls did).
    public bool RefuseRoomCalls { set { Room.RefuseRoomCalls = Generation.RefuseRoomCalls = SeedMap.RefuseRoomCalls = WoundType.RefuseWoundTypeCalls = value; } }

    // Core refused the module, behavior and deployment calls.
    public bool RefuseModuleCalls { set { Module.RefuseModuleCalls = Behavior.RefuseModuleCalls = Command.RefuseModuleCalls = Deployment.RefuseModuleCalls = value; } }

    // Whether a refusal says the session ended.
    public bool RefuseBecauseSessionEnded
    {
        set { Room.RefuseBecauseSessionEnded = Player.RefuseBecauseSessionEnded = Module.RefuseBecauseSessionEnded = Behavior.RefuseBecauseSessionEnded = Command.RefuseBecauseSessionEnded = Generation.RefuseBecauseSessionEnded = SeedMap.RefuseBecauseSessionEnded = Deployment.RefuseBecauseSessionEnded = value; }
    }

    public FakeCore AddArea(string id, string name = "", string description = "", int rooms = 0) { Area.AddArea(id, name, description, rooms); return this; }

    public FakeCore AddRoom(string key, string area = "t", int? x = 0, int? y = 0, int? z = 0, params (string Dir, string To)[] exits) { Room.AddRoom(key, area, x, y, z, exits); return this; }

    public FakeCore AddPlayer(string name, AdminRole role = AdminRole.Player, bool retired = false) { Player.AddPlayer(name, role, retired); return this; }

    public FakeCore AddItemTemplate(string id, string shortText = "", string area = "") { ItemTemplate.AddItemTemplate(id, shortText, area); return this; }

    public FakeCore AddNpcTemplate(string id, string shortText = "", string area = "") { NpcTemplate.AddNpcTemplate(id, shortText, area); return this; }

    public FakeCore AddTerrainType(string id, string name = "", string description = "") { TerrainLibrary.AddTerrainType(id, name, description); return this; }

    public FakeCore AddSeedMap(string name, string area, string yaml = "generator:\n  prefix: a\n", int version = 1, string source = "web", int generated = 0)
    {
        SeedMap.AddSeedMap(name, area, yaml, version, source, generated);
        return this;
    }

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<ISessionClient>(Session);
        services.AddSingleton<IRoomClient>(Room);
        services.AddSingleton<IPlayerClient>(Player);
        services.AddSingleton<IModuleClient>(Module);
        services.AddSingleton<IBehaviorClient>(Behavior);
        services.AddSingleton<ICommandClient>(Command);
        services.AddSingleton<IGenerationClient>(Generation);
        services.AddSingleton<ISeedMapClient>(SeedMap);
        services.AddSingleton<IWoundTypeClient>(WoundType);
        services.AddSingleton<IDeploymentClient>(Deployment);
        services.AddSingleton<IUsageClient>(Usage);
        services.AddSingleton<ITerrainLibraryClient>(TerrainLibrary);
        services.AddSingleton<IAreaClient>(Area);
        services.AddSingleton<IItemTemplateClient>(ItemTemplate);
        services.AddSingleton<INpcTemplateClient>(NpcTemplate);
    }
}
