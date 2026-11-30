using System.Net.Sockets;
using Grpc.Core;
using Grpc.Net.Client;
using MUD.Contracts;

namespace MUD.Web.Services;

// The web's whole view of core for accounts: the Admin service on frontends.sock (D22, D31). The web never reads the player
// collection for sign-in any more. Passwords are passed through and never logged.
public interface IAdminClient
{
    Task<WebAuthReply> WebAuthenticateAsync(string name, string password, string remoteKey, CancellationToken cancellation = default);

    // Always succeeds from the caller's point of view, also for a token that is already gone or when core is not reachable.
    Task LogoutAsync(string token, CancellationToken cancellation = default);

    // The player name and CURRENT role behind the token, or null when the token is unknown, revoked, or its player is retired or gone.
    // Throws CoreUnavailableException when core could not answer.
    Task<SessionInfoReply?> GetSessionAsync(string token, CancellationToken cancellation = default);

    Task<ChangePasswordReply> ChangePasswordAsync(string token, string currentPassword, string newPassword, string confirmPassword, CancellationToken cancellation = default);

    // The signed-in player's own record (any role); core picks the player from the token, so only the caller's own data comes back.
    // Throws CoreUnavailableException when core could not answer and CoreRefusedException when it refused the token.
    Task<OwnPlayerReply> GetOwnPlayerAsync(string token, CancellationToken cancellation = default);

    // Rooms (creator or admin). Core validates, audits and applies every edit; edits are last write wins (D30), so there is no revision.
    // Every room call throws CoreUnavailableException when core could not answer and CoreRefusedException when core refused the
    // token or the caller's current role.
    Task<IReadOnlyList<RoomDetail>> ListRoomsAsync(string token, CancellationToken cancellation = default);

    // Null when no room has this key.
    Task<RoomDetail?> GetRoomAsync(string token, string key, CancellationToken cancellation = default);

    Task<RoomEditReply> CreateRoomAsync(string token, RoomEditRequest request, CancellationToken cancellation = default);

    Task<RoomEditReply> UpdateRoomAsync(string token, RoomEditRequest request, CancellationToken cancellation = default);

    Task<RoomEditReply> DeleteRoomAsync(string token, string key, CancellationToken cancellation = default);

    Task<RoomEditReply> MoveRoomAsync(string token, string key, string newArea, string newLocalKey, CancellationToken cancellation = default);

    // Players (creator or admin). Core applies the rules, audits every changed field and updates the live player; edits are last
    // write wins (D30). Same exceptions as the room calls. The reply never carries a password.
    Task<ListPlayersReply> ListPlayersAsync(string token, string nameFilter, bool descending, int page, int pageSize, CancellationToken cancellation = default);

    // Null when no player has this name key.
    Task<PlayerDetail?> GetPlayerAsync(string token, string nameKey, CancellationToken cancellation = default);

    Task<UpdatePlayerReply> UpdatePlayerAsync(string token, UpdatePlayerRequest request, CancellationToken cancellation = default);

    // Modules. List is creator or admin; start, stop and restart are admin only. They only queue the request on core's supervisor
    // (the reply says so); the list shows the outcome. Same exceptions as the room calls.
    Task<IReadOnlyList<ModuleInfo>> ListModulesAsync(string token, CancellationToken cancellation = default);

    // The behavior catalogue (creator or admin, read-only): core and module behaviors with their metadata, state and usage, plus stored behaviors nothing provides.
    Task<ListBehaviorsReply> ListBehaviorsAsync(string token, CancellationToken cancellation = default);

    // Generated rooms (creator or admin; specs/TERRAIN_GENERATORS.md sections 9 and 10). Regen replaces description, ALL features and properties
    // with the generator's output; update rewrites only template-referenced features whose template is newer. Same exceptions as the room calls.
    Task<GenerationReply> RegenerateRoomsAsync(string token, string key, CancellationToken cancellation = default);

    Task<GenerationReply> UpdateRoomsAsync(string token, string key, CancellationToken cancellation = default);

    // Legend colours by map and terrain, for the map view only. Empty when there are none.
    Task<IReadOnlyList<TerrainColor>> ListTerrainColorsAsync(string token, CancellationToken cancellation = default);

    // Seed maps (creator or admin; specs/ADMIN_API.md "Seed maps"). Same exceptions as the room calls. List takes an optional area (null or empty =
    // all) and carries no yaml. Get returns null for an unknown name and carries the yaml and the keys of the generated rooms. Create, update and delete
    // answer in the reply's result (Ok, NoChange, Invalid, NotFound, AlreadyExists, Refused, AuditFailed, Failed); Invalid carries the generator's
    // messages verbatim. Validate is read-only. RegenerateMap regenerates every generated room of the map (dryRun reports without writing).
    Task<IReadOnlyList<SeedMapRecord>> ListSeedMapsAsync(string token, string? area = null, CancellationToken cancellation = default);

    Task<GetSeedMapReply?> GetSeedMapAsync(string token, string name, CancellationToken cancellation = default);

    Task<SeedMapEditReply> CreateSeedMapAsync(string token, string name, string yaml, CancellationToken cancellation = default);

    Task<SeedMapEditReply> UpdateSeedMapAsync(string token, string name, string yaml, CancellationToken cancellation = default);

    Task<SeedMapEditReply> DeleteSeedMapAsync(string token, string name, CancellationToken cancellation = default);

    Task<ValidateSeedMapReply> ValidateSeedMapAsync(string token, string? name, string? area, string yaml, CancellationToken cancellation = default);

    Task<GenerationReply> RegenerateMapAsync(string token, string map, bool dryRun, CancellationToken cancellation = default);

    // One area as an area file (read-only, creator or admin). Found is false for an unknown or empty area; Errors holds the exporter's refusal (Yaml is then empty).
    Task<ExportAreaReply> ExportAreaAsync(string token, string area, CancellationToken cancellation = default);

    Task<ModuleActionReply> StartModuleAsync(string token, string name, CancellationToken cancellation = default);

    Task<ModuleActionReply> StopModuleAsync(string token, string name, CancellationToken cancellation = default);

    // Restart is admin only; core starts the new instance before it ends the old one, and restarting a stopped module starts it.
    // Every module, required ones included, can be started, stopped and restarted.
    Task<ModuleActionReply> RestartModuleAsync(string token, string name, CancellationToken cancellation = default);

    // Module updates (admin only; specs/ADMIN_API.md "Module updates"). StartModuleUpdate carries a module name and nothing else; StartModulesUpdateAll
    // carries nothing: core works out the targets itself. Same replies and exceptions as StartUpdateAsync.
    Task<StartUpdateReply> StartModuleUpdateAsync(string token, string name, CancellationToken cancellation = default);

    Task<StartUpdateReply> StartModulesUpdateAllAsync(string token, CancellationToken cancellation = default);

    // Update page (admin only; specs/DEPLOYMENT.md "Updating from the website"). Nothing here names a path, command or ref: core takes them from its
    // own configuration. Both answer Refused with a fixed message when updating is not configured on the host. Same exceptions as the room calls;
    // while core restarts during an update these throw CoreUnavailableException.
    Task<UpdateStatusReply> GetUpdateStatusAsync(string token, CancellationToken cancellation = default);

    // Deployment status (creator or admin, read-only; specs/ADMIN_API.md "Deployment status"): what runs, what is deployed and what the branch holds.
    Task<DeploymentStatusReply> GetDeploymentStatusAsync(string token, CancellationToken cancellation = default);

    // Update Core / Update Website (admin only). The request carries the component and nothing else; the branch is core's. A countdown can be aborted
    // (AbortUpdateAsync) and the branch changed (SetUpdateBranchAsync, which builds and restarts nothing). Same exceptions as the room calls.
    Task<StartUpdateReply> StartUpdateAsync(string token, UpdateComponent component, CancellationToken cancellation = default);

    Task<AbortUpdateReply> AbortUpdateAsync(string token, CancellationToken cancellation = default);

    Task<SetUpdateBranchReply> SetUpdateBranchAsync(string token, string branch, CancellationToken cancellation = default);

    // Terrain library (creator or admin; specs/TERRAIN_GENERATORS.md section 6). Same exceptions as the room calls. Get returns null when
    // no entity has the id. Create/update/delete answer in the reply's result (Ok, NoChange, Invalid, NotFound, AlreadyExists, Refused,
    // AuditFailed, Failed). Every entity is scoped to exactly one terrain type (terrain). The list calls take optional terrain and area filters
    // (null or empty = all). A feature template's version is set by core.
    Task<IReadOnlyList<FragmentRecord>> ListFragmentsAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default);

    Task<FragmentRecord?> GetFragmentAsync(string token, string id, CancellationToken cancellation = default);

    Task<LibraryEditReply> CreateFragmentAsync(string token, FragmentRecord fragment, CancellationToken cancellation = default);

    Task<LibraryEditReply> UpdateFragmentAsync(string token, FragmentRecord fragment, CancellationToken cancellation = default);

    Task<LibraryEditReply> DeleteFragmentAsync(string token, string id, CancellationToken cancellation = default);

    Task<IReadOnlyList<FeatureTemplateRecord>> ListFeatureTemplatesAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default);

    Task<FeatureTemplateRecord?> GetFeatureTemplateAsync(string token, string id, CancellationToken cancellation = default);

    Task<LibraryEditReply> CreateFeatureTemplateAsync(string token, FeatureTemplateRecord template, CancellationToken cancellation = default);

    Task<LibraryEditReply> UpdateFeatureTemplateAsync(string token, FeatureTemplateRecord template, CancellationToken cancellation = default);

    Task<LibraryEditReply> DeleteFeatureTemplateAsync(string token, string id, CancellationToken cancellation = default);

    Task<IReadOnlyList<NeighborPhraseRecord>> ListNeighborPhrasesAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default);

    Task<NeighborPhraseRecord?> GetNeighborPhraseAsync(string token, string id, CancellationToken cancellation = default);

    Task<LibraryEditReply> CreateNeighborPhraseAsync(string token, NeighborPhraseRecord phrase, CancellationToken cancellation = default);

    Task<LibraryEditReply> UpdateNeighborPhraseAsync(string token, NeighborPhraseRecord phrase, CancellationToken cancellation = default);

    Task<LibraryEditReply> DeleteNeighborPhraseAsync(string token, string id, CancellationToken cancellation = default);

    // Terrain types (creator or admin; specs/ADMIN_API.md "Terrain types"). Same exceptions as the room calls. List takes an optional area
    // (null or empty = all). Get returns null for an unknown id. Create, update and delete answer in the reply's result (Ok, NoChange, Invalid,
    // NotFound, AlreadyExists, Refused, AuditFailed, Failed). Delete is Refused while library entries still use the terrain type (the message
    // names the counts). The id (<area>.<local>) never changes; update changes name and description only.
    Task<IReadOnlyList<TerrainTypeRecord>> ListTerrainTypesAsync(string token, string? area = null, CancellationToken cancellation = default);

    Task<TerrainTypeRecord?> GetTerrainTypeAsync(string token, string id, CancellationToken cancellation = default);

    Task<TerrainTypeEditReply> CreateTerrainTypeAsync(string token, TerrainTypeRecord terrainType, CancellationToken cancellation = default);

    Task<TerrainTypeEditReply> UpdateTerrainTypeAsync(string token, TerrainTypeRecord terrainType, CancellationToken cancellation = default);

    Task<TerrainTypeEditReply> DeleteTerrainTypeAsync(string token, string id, CancellationToken cancellation = default);

    // Areas (creator or admin; specs/ADMIN_API.md "Areas"). Same exceptions as the room calls. Get returns null for an unknown id. Create,
    // update and delete answer in the reply's result (Ok, NoChange, Invalid, NotFound, AlreadyExists, Refused, AuditFailed, Failed). Delete is
    // Refused while rooms still use the area (the message names the count). The id (prefix) never changes; update changes name and description only.
    Task<IReadOnlyList<AreaRecord>> ListAreasAsync(string token, CancellationToken cancellation = default);

    Task<AreaRecord?> GetAreaAsync(string token, string id, CancellationToken cancellation = default);

    Task<AreaEditReply> CreateAreaAsync(string token, AreaRecord area, CancellationToken cancellation = default);

    Task<AreaEditReply> UpdateAreaAsync(string token, AreaRecord area, CancellationToken cancellation = default);

    Task<AreaEditReply> DeleteAreaAsync(string token, string id, CancellationToken cancellation = default);

    // Item templates (creator or admin; specs/ADMIN_API.md "Item templates"). Same exceptions as the room calls. List takes an optional area
    // (null or empty = all). Get returns null for an unknown id. Create, update and delete answer in the reply's result (Ok, NoChange, Invalid,
    // NotFound, AlreadyExists, Refused, AuditFailed, Failed). The id never changes; core owns the version.
    Task<IReadOnlyList<ItemTemplateRecord>> ListItemTemplatesAsync(string token, string? area = null, CancellationToken cancellation = default);

    Task<ItemTemplateRecord?> GetItemTemplateAsync(string token, string id, CancellationToken cancellation = default);

    Task<ItemTemplateEditReply> CreateItemTemplateAsync(string token, ItemTemplateRecord template, CancellationToken cancellation = default);

    Task<ItemTemplateEditReply> UpdateItemTemplateAsync(string token, ItemTemplateRecord template, CancellationToken cancellation = default);

    Task<ItemTemplateEditReply> DeleteItemTemplateAsync(string token, string id, CancellationToken cancellation = default);

    // The stored search rewards that were copied from a template, with the version copied and whether it is behind the template's current
    // version (read-only; creator or admin). Empty for an unknown id.
    Task<ListItemTemplateReferencesReply> ListItemTemplateReferencesAsync(string token, string id, CancellationToken cancellation = default);

    // NPC templates (specs/NPC_TEMPLATES.md; creator or admin). A data library only. The page is read-only for now, but the whole surface is here.
    // Write calls answer through the reply's Result (Ok, NoChange, Invalid, NotFound, AlreadyExists, Refused, AuditFailed, Failed).
    Task<IReadOnlyList<NpcTemplateRecord>> ListNpcTemplatesAsync(string token, string? area = null, CancellationToken cancellation = default);

    Task<NpcTemplateRecord?> GetNpcTemplateAsync(string token, string id, CancellationToken cancellation = default);

    Task<NpcTemplateEditReply> CreateNpcTemplateAsync(string token, NpcTemplateRecord template, CancellationToken cancellation = default);

    Task<NpcTemplateEditReply> UpdateNpcTemplateAsync(string token, NpcTemplateRecord template, CancellationToken cancellation = default);

    Task<NpcTemplateEditReply> DeleteNpcTemplateAsync(string token, string id, CancellationToken cancellation = default);
}

// Core refused the session token (SessionEnded: unknown, revoked, or its player is retired) or the caller's current role is too low.
public class CoreRefusedException : Exception
{
    public CoreRefusedException(bool sessionEnded) : base("Core refused the request.") { SessionEnded = sessionEnded; }

    public bool SessionEnded { get; }
}

// Core did not answer (not running, restarting, game thread busy). The message is fixed and carries no request values.
public class CoreUnavailableException : Exception
{
    public CoreUnavailableException() : base("Core is not reachable.") { }
}

// Where frontends.sock is. Same rule as core's RunDirectory.ResolvePath (CORE_API 7.3): MUD_RUN_DIRECTORY, else
// $XDG_RUNTIME_DIR/mud, else ~/.local/share/mud/run. The web does not reference MUD.Core, so the rule is repeated here.
public static class CoreSocket
{
    public const string RunDirectoryVariable = "MUD_RUN_DIRECTORY";
    public const string FrontEndsSocketName = "frontends.sock";

    public static string ResolvePath()
    {
        var overridePath = Environment.GetEnvironmentVariable(RunDirectoryVariable);
        var directory = !string.IsNullOrWhiteSpace(overridePath)
            ? overridePath
            : !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"))
                ? Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!, "mud")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "mud", "run");
        return Path.Combine(Path.GetFullPath(directory), FrontEndsSocketName);
    }

    public static GrpcChannel OpenChannel(string socketPath)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellation) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellation);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        return GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
    }
}

public sealed class GrpcAdminClient : IAdminClient
{
    private static readonly TimeSpan CallDeadline = TimeSpan.FromSeconds(10);

    private readonly Admin.AdminClient _client;

    public GrpcAdminClient(Admin.AdminClient client) { _client = client; }

    public async Task<WebAuthReply> WebAuthenticateAsync(string name, string password, string remoteKey, CancellationToken cancellation = default)
    {
        try
        {
            return await _client.WebAuthenticateAsync(
                new WebAuthRequest { Name = name ?? string.Empty, Password = password ?? string.Empty, RemoteKey = remoteKey ?? string.Empty },
                deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation);
        }
        catch (RpcException)
        {
            throw new CoreUnavailableException();
        }
    }

    public async Task LogoutAsync(string token, CancellationToken cancellation = default)
    {
        if (string.IsNullOrEmpty(token)) { return; }
        try { await _client.LogoutAsync(new TokenRequest { Token = token }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation); }
        catch (RpcException) { /* Logout always succeeds for the user; a session core cannot be told about ends when core restarts. */ }
    }

    public async Task<SessionInfoReply?> GetSessionAsync(string token, CancellationToken cancellation = default)
    {
        if (string.IsNullOrEmpty(token)) { return null; }
        try
        {
            return await _client.GetSessionAsync(new TokenRequest { Token = token }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation);
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied)
        {
            return null;
        }
        catch (RpcException)
        {
            throw new CoreUnavailableException();
        }
    }

    public async Task<ChangePasswordReply> ChangePasswordAsync(string token, string currentPassword, string newPassword, string confirmPassword, CancellationToken cancellation = default)
    {
        try
        {
            return await _client.ChangePasswordAsync(
                new ChangePasswordRequest
                {
                    Token = token ?? string.Empty,
                    CurrentPassword = currentPassword ?? string.Empty,
                    NewPassword = newPassword ?? string.Empty,
                    ConfirmPassword = confirmPassword ?? string.Empty,
                },
                deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation);
        }
        catch (RpcException)
        {
            throw new CoreUnavailableException();
        }
    }

    public Task<OwnPlayerReply> GetOwnPlayerAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.GetOwnPlayerAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public async Task<IReadOnlyList<RoomDetail>> ListRoomsAsync(string token, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.ListRoomsAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
        return reply.Rooms.ToList();
    }

    public async Task<RoomDetail?> GetRoomAsync(string token, string key, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetRoomAsync(new GetRoomRequest { Token = token ?? string.Empty, Key = key ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
        return reply.Found ? reply.Room : null;
    }

    public Task<RoomEditReply> CreateRoomAsync(string token, RoomEditRequest request, CancellationToken cancellation = default)
    {
        request.Token = token ?? string.Empty;
        return Call(() => _client.CreateRoomAsync(request, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
    }

    public Task<RoomEditReply> UpdateRoomAsync(string token, RoomEditRequest request, CancellationToken cancellation = default)
    {
        request.Token = token ?? string.Empty;
        return Call(() => _client.UpdateRoomAsync(request, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
    }

    public Task<RoomEditReply> DeleteRoomAsync(string token, string key, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteRoomAsync(new DeleteRoomRequest { Token = token ?? string.Empty, Key = key ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public Task<RoomEditReply> MoveRoomAsync(string token, string key, string newArea, string newLocalKey, CancellationToken cancellation = default) =>
        Call(() => _client.MoveRoomAsync(new MoveRoomRequest { Token = token ?? string.Empty, Key = key ?? string.Empty, NewArea = newArea ?? string.Empty, NewLocalKey = newLocalKey ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public Task<ListPlayersReply> ListPlayersAsync(string token, string nameFilter, bool descending, int page, int pageSize, CancellationToken cancellation = default) =>
        Call(() => _client.ListPlayersAsync(
            new ListPlayersRequest { Token = token ?? string.Empty, NameFilter = nameFilter ?? string.Empty, Descending = descending, Page = page, PageSize = pageSize },
            deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public async Task<PlayerDetail?> GetPlayerAsync(string token, string nameKey, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetPlayerAsync(new GetPlayerRequest { Token = token ?? string.Empty, NameKey = nameKey ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
        return reply.Found ? reply.Player : null;
    }

    public Task<UpdatePlayerReply> UpdatePlayerAsync(string token, UpdatePlayerRequest request, CancellationToken cancellation = default)
    {
        request.Token = token ?? string.Empty;
        return Call(() => _client.UpdatePlayerAsync(request, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
    }

    public Task<ListBehaviorsReply> ListBehaviorsAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.ListBehaviorsAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public async Task<IReadOnlyList<ModuleInfo>> ListModulesAsync(string token, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.ListModulesAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
        return reply.Modules.ToList();
    }

    public Task<GenerationReply> RegenerateRoomsAsync(string token, string key, CancellationToken cancellation = default) =>
        Call(() => _client.RegenerateRoomsAsync(new RegenerateRoomsRequest { Token = token ?? string.Empty, Keys = { key ?? string.Empty } }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<GenerationReply> UpdateRoomsAsync(string token, string key, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateRoomsAsync(new UpdateRoomsRequest { Token = token ?? string.Empty, Keys = { key ?? string.Empty } }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<ExportAreaReply> ExportAreaAsync(string token, string area, CancellationToken cancellation = default) =>
        Call(() => _client.ExportAreaAsync(new ExportAreaRequest { Token = token ?? string.Empty, Area = area ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public async Task<IReadOnlyList<TerrainColor>> ListTerrainColorsAsync(string token, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListTerrainColorsAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Colors.ToList();

    public async Task<IReadOnlyList<SeedMapRecord>> ListSeedMapsAsync(string token, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListSeedMapsAsync(new ListSeedMapsRequest { Token = token ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).SeedMaps.ToList();

    public async Task<GetSeedMapReply?> GetSeedMapAsync(string token, string name, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetSeedMapAsync(new SeedMapNameRequest { Token = token ?? string.Empty, Name = name ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply : null;
    }

    public Task<SeedMapEditReply> CreateSeedMapAsync(string token, string name, string yaml, CancellationToken cancellation = default) =>
        Call(() => _client.CreateSeedMapAsync(new SaveSeedMapRequest { Token = token ?? string.Empty, Name = name ?? string.Empty, Yaml = yaml ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<SeedMapEditReply> UpdateSeedMapAsync(string token, string name, string yaml, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateSeedMapAsync(new SaveSeedMapRequest { Token = token ?? string.Empty, Name = name ?? string.Empty, Yaml = yaml ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<SeedMapEditReply> DeleteSeedMapAsync(string token, string name, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteSeedMapAsync(new SeedMapNameRequest { Token = token ?? string.Empty, Name = name ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<ValidateSeedMapReply> ValidateSeedMapAsync(string token, string? name, string? area, string yaml, CancellationToken cancellation = default) =>
        Call(() => _client.ValidateSeedMapAsync(new ValidateSeedMapRequest { Token = token ?? string.Empty, Name = name ?? string.Empty, Area = area ?? string.Empty, Yaml = yaml ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<GenerationReply> RegenerateMapAsync(string token, string map, bool dryRun, CancellationToken cancellation = default) =>
        Call(() => _client.RegenerateMapAsync(new RegenerateMapRequest { Token = token ?? string.Empty, Map = map ?? string.Empty, DryRun = dryRun }, deadline: Deadline(), cancellationToken: cancellation));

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

    public Task<DeploymentStatusReply> GetDeploymentStatusAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.GetDeploymentStatusAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public Task<UpdateStatusReply> GetUpdateStatusAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.GetUpdateStatusAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    // The request carries the token only: no field can name a path, command or ref.
    public Task<StartUpdateReply> StartUpdateAsync(string token, UpdateComponent component, CancellationToken cancellation = default) =>
        Call(() => _client.StartUpdateAsync(new StartUpdateRequest { Token = token ?? string.Empty, Component = component }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    public Task<AbortUpdateReply> AbortUpdateAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.AbortUpdateAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));

    // Core asks the remote whether the branch exists (up to 15 s), so this call gets a longer deadline.
    public Task<SetUpdateBranchReply> SetUpdateBranchAsync(string token, string branch, CancellationToken cancellation = default) =>
        Call(() => _client.SetUpdateBranchAsync(new SetUpdateBranchRequest { Token = token ?? string.Empty, Branch = branch ?? string.Empty }, deadline: DateTime.UtcNow + TimeSpan.FromSeconds(30), cancellationToken: cancellation));

    private static DateTime Deadline() => DateTime.UtcNow + CallDeadline;

    public async Task<IReadOnlyList<FragmentRecord>> ListFragmentsAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListFragmentsAsync(new ListLibraryRequest { Token = token ?? string.Empty, Terrain = terrain ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Fragments.ToList();

    public async Task<FragmentRecord?> GetFragmentAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetFragmentAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Fragment : null;
    }

    public Task<LibraryEditReply> CreateFragmentAsync(string token, FragmentRecord fragment, CancellationToken cancellation = default) =>
        Call(() => _client.CreateFragmentAsync(new SaveFragmentRequest { Token = token ?? string.Empty, Fragment = fragment }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> UpdateFragmentAsync(string token, FragmentRecord fragment, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateFragmentAsync(new SaveFragmentRequest { Token = token ?? string.Empty, Fragment = fragment }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> DeleteFragmentAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteFragmentAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public async Task<IReadOnlyList<FeatureTemplateRecord>> ListFeatureTemplatesAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListFeatureTemplatesAsync(new ListLibraryRequest { Token = token ?? string.Empty, Terrain = terrain ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Templates.ToList();

    public async Task<FeatureTemplateRecord?> GetFeatureTemplateAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetFeatureTemplateAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Template : null;
    }

    public Task<LibraryEditReply> CreateFeatureTemplateAsync(string token, FeatureTemplateRecord template, CancellationToken cancellation = default) =>
        Call(() => _client.CreateFeatureTemplateAsync(new SaveFeatureTemplateRequest { Token = token ?? string.Empty, Template = template }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> UpdateFeatureTemplateAsync(string token, FeatureTemplateRecord template, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateFeatureTemplateAsync(new SaveFeatureTemplateRequest { Token = token ?? string.Empty, Template = template }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> DeleteFeatureTemplateAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteFeatureTemplateAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public async Task<IReadOnlyList<NeighborPhraseRecord>> ListNeighborPhrasesAsync(string token, string? terrain = null, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListNeighborPhrasesAsync(new ListLibraryRequest { Token = token ?? string.Empty, Terrain = terrain ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Phrases.ToList();

    public async Task<NeighborPhraseRecord?> GetNeighborPhraseAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetNeighborPhraseAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Phrase : null;
    }

    public Task<LibraryEditReply> CreateNeighborPhraseAsync(string token, NeighborPhraseRecord phrase, CancellationToken cancellation = default) =>
        Call(() => _client.CreateNeighborPhraseAsync(new SaveNeighborPhraseRequest { Token = token ?? string.Empty, Phrase = phrase }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> UpdateNeighborPhraseAsync(string token, NeighborPhraseRecord phrase, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateNeighborPhraseAsync(new SaveNeighborPhraseRequest { Token = token ?? string.Empty, Phrase = phrase }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<LibraryEditReply> DeleteNeighborPhraseAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteNeighborPhraseAsync(new LibraryIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public async Task<IReadOnlyList<TerrainTypeRecord>> ListTerrainTypesAsync(string token, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListTerrainTypesAsync(new ListTerrainTypesRequest { Token = token ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).TerrainTypes.ToList();

    public async Task<TerrainTypeRecord?> GetTerrainTypeAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetTerrainTypeAsync(new TerrainTypeIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.TerrainType : null;
    }

    public Task<TerrainTypeEditReply> CreateTerrainTypeAsync(string token, TerrainTypeRecord terrainType, CancellationToken cancellation = default) =>
        Call(() => _client.CreateTerrainTypeAsync(new SaveTerrainTypeRequest { Token = token ?? string.Empty, TerrainType = terrainType }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<TerrainTypeEditReply> UpdateTerrainTypeAsync(string token, TerrainTypeRecord terrainType, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateTerrainTypeAsync(new SaveTerrainTypeRequest { Token = token ?? string.Empty, TerrainType = terrainType }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<TerrainTypeEditReply> DeleteTerrainTypeAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteTerrainTypeAsync(new TerrainTypeIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public async Task<IReadOnlyList<AreaRecord>> ListAreasAsync(string token, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListAreasAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Areas.ToList();

    public async Task<AreaRecord?> GetAreaAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetAreaAsync(new AreaIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Area : null;
    }

    public Task<AreaEditReply> CreateAreaAsync(string token, AreaRecord area, CancellationToken cancellation = default) =>
        Call(() => _client.CreateAreaAsync(new SaveAreaRequest { Token = token ?? string.Empty, Area = area }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<AreaEditReply> UpdateAreaAsync(string token, AreaRecord area, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateAreaAsync(new SaveAreaRequest { Token = token ?? string.Empty, Area = area }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<AreaEditReply> DeleteAreaAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteAreaAsync(new AreaIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public async Task<IReadOnlyList<ItemTemplateRecord>> ListItemTemplatesAsync(string token, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListItemTemplatesAsync(new ListItemTemplatesRequest { Token = token ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Templates.ToList();

    public async Task<ItemTemplateRecord?> GetItemTemplateAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetItemTemplateAsync(new ItemTemplateIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Template : null;
    }

    public Task<ItemTemplateEditReply> CreateItemTemplateAsync(string token, ItemTemplateRecord template, CancellationToken cancellation = default) =>
        Call(() => _client.CreateItemTemplateAsync(new SaveItemTemplateRequest { Token = token ?? string.Empty, Template = template }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<ItemTemplateEditReply> UpdateItemTemplateAsync(string token, ItemTemplateRecord template, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateItemTemplateAsync(new SaveItemTemplateRequest { Token = token ?? string.Empty, Template = template }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<ItemTemplateEditReply> DeleteItemTemplateAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteItemTemplateAsync(new ItemTemplateIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<ListItemTemplateReferencesReply> ListItemTemplateReferencesAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.ListItemTemplateReferencesAsync(new ItemTemplateIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public async Task<IReadOnlyList<NpcTemplateRecord>> ListNpcTemplatesAsync(string token, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListNpcTemplatesAsync(new ListNpcTemplatesRequest { Token = token ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Templates.ToList();

    public async Task<NpcTemplateRecord?> GetNpcTemplateAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetNpcTemplateAsync(new NpcTemplateIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Template : null;
    }

    public Task<NpcTemplateEditReply> CreateNpcTemplateAsync(string token, NpcTemplateRecord template, CancellationToken cancellation = default) =>
        Call(() => _client.CreateNpcTemplateAsync(new SaveNpcTemplateRequest { Token = token ?? string.Empty, Template = template }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<NpcTemplateEditReply> UpdateNpcTemplateAsync(string token, NpcTemplateRecord template, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateNpcTemplateAsync(new SaveNpcTemplateRequest { Token = token ?? string.Empty, Template = template }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<NpcTemplateEditReply> DeleteNpcTemplateAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteNpcTemplateAsync(new NpcTemplateIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    // Unauthenticated and PermissionDenied are core's answers about the caller; any other failure means core could not answer.
    private static async Task<T> Call<T>(Func<Grpc.Core.AsyncUnaryCall<T>> call)
    {
        try
        {
            return await call();
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Unauthenticated)
        {
            throw new CoreRefusedException(sessionEnded: true);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.PermissionDenied)
        {
            throw new CoreRefusedException(sessionEnded: false);
        }
        catch (RpcException)
        {
            throw new CoreUnavailableException();
        }
    }
}
