using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

public class SessionAuthenticationHandlerTests
{
    private static async Task<(AuthenticateResult Result, HttpContext Http)> Run(FakeSessionClient core, string? token)
    {
        var http = new DefaultHttpContext();
        if (token != null) { http.Request.Headers.Cookie = SessionAuthentication.CookieName + "=" + token; }
        var handler = new SessionAuthenticationHandler(new StaticOptions(), NullLoggerFactory.Instance, UrlEncoder.Default, core);
        await handler.InitializeAsync(new AuthenticationScheme(SessionAuthentication.Scheme, null, typeof(SessionAuthenticationHandler)), http);
        return (await handler.AuthenticateAsync(), http);
    }

    private sealed class StaticOptions : IOptionsMonitor<AuthenticationSchemeOptions>
    {
        public AuthenticationSchemeOptions CurrentValue { get; } = new();
        public AuthenticationSchemeOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<AuthenticationSchemeOptions, string?> listener) => null;
    }

    private static FakeSessionClient WithSession(AdminRole role)
    {
        var core = new FakeSessionClient();
        core.Sessions["token-1"] = new SessionInfoReply { PlayerName = "Ann", Role = role };
        return core;
    }

    [Theory]
    [InlineData(AdminRole.Player, "Player")]
    [InlineData(AdminRole.Creator, "Creator")]
    [InlineData(AdminRole.Admin, "Admin")]
    public async Task AKnownToken_BecomesTheSignedInUser_WithTheRoleCoreReports(AdminRole role, string expected)
    {
        var (result, _) = await Run(WithSession(role), "token-1");
        Assert.True(result.Succeeded);
        Assert.Equal("Ann", result.Principal!.FindFirstValue(ClaimTypes.Name));
        Assert.Equal(expected, result.Principal.FindFirstValue(ClaimTypes.Role));
    }

    [Fact]
    public async Task TheRole_IsReadFromCoreOnEveryRequest_SoADemotionAppliesAtOnce()
    {
        var core = WithSession(AdminRole.Admin);
        Assert.Equal("Admin", (await Run(core, "token-1")).Result.Principal!.FindFirstValue(ClaimTypes.Role));
        core.Sessions["token-1"] = new SessionInfoReply { PlayerName = "Ann", Role = AdminRole.Player };
        Assert.Equal("Player", (await Run(core, "token-1")).Result.Principal!.FindFirstValue(ClaimTypes.Role));
    }

    [Fact]
    public async Task NoCookie_IsAnonymous()
    {
        var (result, _) = await Run(WithSession(AdminRole.Admin), null);
        Assert.False(result.Succeeded);
        Assert.True(result.None);
    }

    [Fact]
    public async Task ATokenCoreNoLongerKnows_IsAnonymous_AndTheStaleCookieIsRemoved()
    {
        var core = WithSession(AdminRole.Admin);
        core.Sessions.Clear(); // revoked: retire, demote, logout elsewhere or a core restart
        var (result, http) = await Run(core, "token-1");
        Assert.False(result.Succeeded);
        Assert.Contains(SessionAuthentication.CookieName + "=;", http.Response.Headers.SetCookie.ToString());
    }

    [Fact]
    public async Task WhenCoreCannotBeAsked_TheRequestIsAnonymous_ButTheCookieIsKept()
    {
        var core = WithSession(AdminRole.Admin);
        core.Unavailable = true;
        var (result, http) = await Run(core, "token-1");
        Assert.False(result.Succeeded);
        Assert.False(http.Response.Headers.ContainsKey("Set-Cookie"));
    }

    [Fact]
    public async Task AGuessedTokenIsNotAUser()
    {
        var (result, _) = await Run(WithSession(AdminRole.Admin), "not-a-real-token");
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task PolicyCreatorOrAdmin_FollowsTheRoleFromCore()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(WebPolicies.Configure);
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
        var creator = (await Run(WithSession(AdminRole.Creator), "token-1")).Result.Principal!;
        var player = (await Run(WithSession(AdminRole.Player), "token-1")).Result.Principal!;
        Assert.True((await authorization.AuthorizeAsync(creator, WebPolicies.CreatorOrAdmin)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(player, WebPolicies.CreatorOrAdmin)).Succeeded);
    }
}

public class SessionAccountServiceTests
{
    private static SessionAccountService For(string? name, string? role)
    {
        var http = new DefaultHttpContext();
        if (name != null)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, name), new Claim(ClaimTypes.Role, role!) }, "test"));
        }
        return new SessionAccountService(new HttpContextAccessor { HttpContext = http });
    }

    [Fact]
    public void TheSignedInPlayer_IsFoundByNameCaseInsensitively_WithTheRoleFromTheSession()
    {
        var account = For("Ann", "Creator").GetByName("  ANN ");
        Assert.NotNull(account);
        Assert.Equal("Ann", account!.PlayerName);
        Assert.Equal(AccountRole.Creator, account.Role);
        Assert.False(account.Retired);
    }

    [Fact]
    public void ADifferentName_IsNotFound() => Assert.Null(For("Ann", "Admin").GetByName("Bob"));

    [Fact]
    public void Anonymous_IsNotFound() => Assert.Null(For(null, null).GetByName("Ann"));

    [Fact]
    public void ARolelessOrUnknownRoleClaim_IsNotFound() => Assert.Null(For("Ann", "Wizard").GetByName("Ann"));

    [Fact]
    public void RoleMapping_CoversEveryContractRole()
    {
        Assert.Equal(AccountRole.Admin, SessionAuthentication.RoleFrom(AdminRole.Admin));
        Assert.Equal(AccountRole.Creator, SessionAuthentication.RoleFrom(AdminRole.Creator));
        Assert.Equal(AccountRole.Player, SessionAuthentication.RoleFrom(AdminRole.Player));
        Assert.Equal(AccountRole.Player, SessionAuthentication.RoleFrom(AdminRole.Unspecified));
    }
}

public class LoginThrottleTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void BlocksAfterMaxFailuresThenExpires()
    {
        var clock = new Clock();
        var t = new LoginThrottle(clock);
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            Assert.False(t.IsBlocked("1.1.1.1"));
            t.RecordFailure("1.1.1.1");
        }
        Assert.True(t.IsBlocked("1.1.1.1"));
        Assert.False(t.IsBlocked("2.2.2.2"));
        clock.Now += LoginThrottle.Window + TimeSpan.FromSeconds(1);
        Assert.False(t.IsBlocked("1.1.1.1"));
    }

    [Fact]
    public void ResetClears()
    {
        var t = new LoginThrottle();
        for (var i = 0; i < LoginThrottle.MaxFailures; i++) t.RecordFailure("x");
        t.Reset("x");
        Assert.False(t.IsBlocked("x"));
    }
}

public class CoreSocketTests
{
    [Fact]
    public void TheSocketIsFrontendsSock_InsideTheRunDirectory()
    {
        var saved = Environment.GetEnvironmentVariable(CoreSocket.RunDirectoryVariable);
        try
        {
            Environment.SetEnvironmentVariable(CoreSocket.RunDirectoryVariable, "/tmp/mud-run-test");
            Assert.Equal("/tmp/mud-run-test/frontends.sock", CoreSocket.ResolvePath());
        }
        finally { Environment.SetEnvironmentVariable(CoreSocket.RunDirectoryVariable, saved); }
    }
}

public class NoMongoForAccountsTests
{
    [Fact]
    public void TheAccountTypes_NoLongerReferenceMongo()
    {
        var web = typeof(IAccountService).Assembly;
        Assert.Null(web.GetType("MUD.Web.Services.MongoAccountStore"));
        Assert.Null(web.GetType("MUD.Web.Services.IAccountStore"));
        Assert.Null(web.GetType("MUD.Web.Services.AccountService"));
    }
}

// The real client over a real Unix socket against a small stand-in for core's Admin service (the real service is tested in MUD.Tests).
public class GrpcSessionAndRoomClientSocketTests : IDisposable
{
    private sealed class StandInAdmin : Admin.AdminBase
    {
        public override Task<WebAuthReply> WebAuthenticate(WebAuthRequest request, Grpc.Core.ServerCallContext context) =>
            Task.FromResult(request.Password == "right"
                ? new WebAuthReply { Result = AuthResult.AuthOk, Token = "tok", PlayerName = request.Name, Role = AdminRole.Creator }
                : new WebAuthReply { Result = AuthResult.AuthBadCredentials });

        public override Task<SessionInfoReply> GetSession(TokenRequest request, Grpc.Core.ServerCallContext context) =>
            request.Token == "tok"
                ? Task.FromResult(new SessionInfoReply { PlayerName = "Ann", Role = AdminRole.Creator })
                : throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unauthenticated, "no"));

        public override Task<Ack> Logout(TokenRequest request, Grpc.Core.ServerCallContext context) => Task.FromResult(new Ack());

        public override Task<ChangePasswordReply> ChangePassword(ChangePasswordRequest request, Grpc.Core.ServerCallContext context) =>
            Task.FromResult(new ChangePasswordReply { Outcome = PasswordChangeOutcome.Changed });

        private static void RequireToken(string token)
        {
            if (token == "stale") { throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unauthenticated, "no")); }
            if (token == "low") { throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.PermissionDenied, "no")); }
            if (token == "busy") { throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable, "no")); }
        }

        public override Task<ListRoomsReply> ListRooms(TokenRequest request, Grpc.Core.ServerCallContext context)
        {
            RequireToken(request.Token);
            var reply = new ListRoomsReply();
            reply.Rooms.Add(new RoomDetail { Key = "t.hall", Area = "t", X = 0 });
            return Task.FromResult(reply);
        }

        public override Task<GetRoomReply> GetRoom(GetRoomRequest request, Grpc.Core.ServerCallContext context)
        {
            RequireToken(request.Token);
            return Task.FromResult(request.Key == "t.hall"
                ? new GetRoomReply { Found = true, Room = HallWithBehaviors() }
                : new GetRoomReply { Found = false });
        }

        private static RoomDetail HallWithBehaviors()
        {
            var hall = new RoomDetail { Key = "t.hall", Area = "t" };
            hall.Behaviors.Add(new RoomBehavior { Hook = "room.entered", Module = "m", Type = "T", Priority = 2, ConfigJson = "{\"a\":1}" });
            hall.Searches.Add(new RoomSearchEntry { Id = "table", Target = "table", RefreshMs = 500, RewardShort = "a coin" });
            return hall;
        }

        public override Task<RoomEditReply> CreateRoom(RoomEditRequest request, Grpc.Core.ServerCallContext context)
        {
            RequireToken(request.Token);
            return Task.FromResult(new RoomEditReply { Result = AdminResult.Ok, Room = new RoomDetail { Key = request.Key } });
        }

        public override Task<RoomEditReply> UpdateRoom(RoomEditRequest request, Grpc.Core.ServerCallContext context)
        {
            RequireToken(request.Token);
            return Task.FromResult(new RoomEditReply { Result = AdminResult.NoChange });
        }

        public override Task<RoomEditReply> DeleteRoom(DeleteRoomRequest request, Grpc.Core.ServerCallContext context)
        {
            RequireToken(request.Token);
            return Task.FromResult(new RoomEditReply { Result = AdminResult.Refused, Message = "fixed" });
        }
    }

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wc" + Guid.NewGuid().ToString("N").Substring(0, 8));
    private WebApplication? _app;

    private async Task<Admin.AdminClient> Start()
    {
        Directory.CreateDirectory(_directory);
        var socket = Path.Combine(_directory, "f.sock");
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.ListenUnixSocket(socket, o => o.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2));
        builder.Services.AddGrpc();
        _app = builder.Build();
        _app.MapGrpcService<StandInAdmin>();
        await _app.StartAsync();
        return new Admin.AdminClient(CoreSocket.OpenChannel(socket));
    }

    public void Dispose()
    {
        _app?.StopAsync().GetAwaiter().GetResult();
        try { Directory.Delete(_directory, true); } catch (Exception) { }
    }

    [Fact]
    public async Task SignIn_SessionLookup_AndLogout_WorkOverTheSocket()
    {
        var client = new GrpcSessionClient(await Start());
        var reply = await client.WebAuthenticateAsync("Ann", "right", "1.2.3.4");
        Assert.Equal(AuthResult.AuthOk, reply.Result);
        Assert.Equal("tok", reply.Token);
        Assert.Equal(AdminRole.Creator, (await client.GetSessionAsync("tok"))!.Role);
        Assert.Equal(AuthResult.AuthBadCredentials, (await client.WebAuthenticateAsync("Ann", "wrong", "1.2.3.4")).Result);
        await client.LogoutAsync("tok");
        Assert.Equal(PasswordChangeOutcome.Changed, (await client.ChangePasswordAsync("tok", "a", "b", "b")).Outcome);
    }

    [Fact]
    public async Task RoomCalls_WorkOverTheSocket_AndCarryTheTokenAndKey()
    {
        var client = new GrpcRoomClient(await Start());
        var rooms = await client.ListRoomsAsync("tok");
        Assert.Equal("t.hall", Assert.Single(rooms).Key);
        var hall = (await client.GetRoomAsync("tok", "t.hall"))!;
        Assert.Equal("t.hall", hall.Key);
        Assert.Equal(("room.entered", "m", "T", 2, "{\"a\":1}"), (hall.Behaviors[0].Hook, hall.Behaviors[0].Module, hall.Behaviors[0].Type, hall.Behaviors[0].Priority, hall.Behaviors[0].ConfigJson));
        Assert.Equal(("table", "table", 500, "a coin"), (hall.Searches[0].Id, hall.Searches[0].Target, hall.Searches[0].RefreshMs, hall.Searches[0].RewardShort));
        Assert.Null(await client.GetRoomAsync("tok", "t.nope"));
        var created = await client.CreateRoomAsync("tok", new RoomEditRequest { Key = "t.new" });
        Assert.Equal((AdminResult.Ok, "t.new"), (created.Result, created.Room.Key));
        Assert.Equal(AdminResult.NoChange, (await client.UpdateRoomAsync("tok", new RoomEditRequest { Key = "t.hall" })).Result);
        var deleted = await client.DeleteRoomAsync("tok", "t.hall");
        Assert.Equal((AdminResult.Refused, "fixed"), (deleted.Result, deleted.Message));
    }

    [Fact]
    public async Task RoomCalls_MapCoresStatusesOntoTheTwoExceptions()
    {
        var client = new GrpcRoomClient(await Start());
        var ended = await Assert.ThrowsAsync<CoreRefusedException>(() => client.ListRoomsAsync("stale"));
        Assert.True(ended.SessionEnded);
        var tooLow = await Assert.ThrowsAsync<CoreRefusedException>(() => client.GetRoomAsync("low", "t.hall"));
        Assert.False(tooLow.SessionEnded);
        await Assert.ThrowsAsync<CoreUnavailableException>(() => client.CreateRoomAsync("busy", new RoomEditRequest { Key = "t.x" }));
        await Assert.ThrowsAsync<CoreUnavailableException>(() => client.DeleteRoomAsync("busy", "t.x"));
    }

    [Fact]
    public async Task RoomCalls_WhenNothingListens_ReportCoreUnavailable()
    {
        Directory.CreateDirectory(_directory);
        var client = new GrpcRoomClient(new Admin.AdminClient(CoreSocket.OpenChannel(Path.Combine(_directory, "none.sock"))));
        await Assert.ThrowsAsync<CoreUnavailableException>(() => client.ListRoomsAsync("tok"));
    }

    [Fact]
    public async Task AnUnauthenticatedStatus_IsNoSession_NotAnError()
    {
        var client = new GrpcSessionClient(await Start());
        Assert.Null(await client.GetSessionAsync("stale"));
        Assert.Null(await client.GetSessionAsync(""));
    }

    [Fact]
    public async Task WhenNothingListens_TheCallsReportCoreUnavailable_AndLogoutIsQuiet()
    {
        Directory.CreateDirectory(_directory);
        var client = new GrpcSessionClient(new Admin.AdminClient(CoreSocket.OpenChannel(Path.Combine(_directory, "none.sock"))));
        await Assert.ThrowsAsync<CoreUnavailableException>(() => client.WebAuthenticateAsync("Ann", "x", "k"));
        await Assert.ThrowsAsync<CoreUnavailableException>(() => client.GetSessionAsync("tok"));
        await client.LogoutAsync("tok");
    }
}
