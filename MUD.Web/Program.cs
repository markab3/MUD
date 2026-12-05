using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.SignalR;
using Microsoft.FluentUI.AspNetCore.Components;
using MUD.Contracts;
using MUD.Web.Services;

var builder = WebApplication.CreateBuilder(args);

var url = Environment.GetEnvironmentVariable("MUD_WEB_URL");
builder.WebHost.UseUrls(string.IsNullOrWhiteSpace(url) ? "http://127.0.0.1:5080" : url);

// Accounts and sign-in go through core's Admin service on frontends.sock (D22, D31). The cookie holds only the session token.
// One interface per area (WEB_BLAZOR.md 4.1b); every page and service injects only the ones it uses. All twelve share one channel.
builder.Services.AddSingleton(_ =>
{
    var socketPath = Environment.GetEnvironmentVariable("MUD_FRONTENDS_SOCKET");
    if (string.IsNullOrWhiteSpace(socketPath)) { socketPath = CoreSocket.ResolvePath(); }
    return new Admin.AdminClient(CoreSocket.OpenChannel(socketPath));
});
builder.Services.AddSingleton<ISessionClient, GrpcSessionClient>();
builder.Services.AddSingleton<IRoomClient, GrpcRoomClient>();
builder.Services.AddSingleton<IPlayerClient, GrpcPlayerClient>();
builder.Services.AddSingleton<IModuleClient, GrpcModuleClient>();
builder.Services.AddSingleton<IBehaviorClient, GrpcBehaviorClient>();
builder.Services.AddSingleton<ICommandClient, GrpcCommandClient>();
builder.Services.AddSingleton<IGenerationClient, GrpcGenerationClient>();
builder.Services.AddSingleton<ISeedMapClient, GrpcSeedMapClient>();
builder.Services.AddSingleton<IWoundTypeClient, GrpcWoundTypeClient>();
builder.Services.AddSingleton<IDeploymentClient, GrpcDeploymentClient>();
builder.Services.AddSingleton<IUsageClient, GrpcUsageClient>();
builder.Services.AddSingleton<ITerrainLibraryClient, GrpcTerrainLibraryClient>();
builder.Services.AddSingleton<IAreaClient, GrpcAreaClient>();
builder.Services.AddSingleton<IItemTemplateClient, GrpcItemTemplateClient>();
builder.Services.AddSingleton<INpcTemplateClient, GrpcNpcTemplateClient>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IAccountService, SessionAccountService>();
// Still used by the password page until core throttles password changes as well.
builder.Services.AddSingleton<LoginThrottle>();

builder.Services.AddAuthentication(SessionAuthentication.Scheme)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthentication.Scheme, _ => { });

builder.Services.AddAuthorization(WebPolicies.Configure);
// Rooms and the room map go through core's Admin service too; core validates, audits and applies room edits.
builder.Services.AddSingleton<IRoomCreationService, RoomCreationService>();
// The player pages go through the Admin service as well; core applies the rules and writes the audit rows (D34).

// Blazor Server with Fluent UI (WEB_BLAZOR.md) is the only UI. Interactive server only.
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddFluentUIComponents();
builder.Services.AddStaticAssetCompression();
builder.Services.AddSingleton(sp => new AssetVersions(sp.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider));
builder.Services.AddScoped<NoticeService>();
builder.Services.AddScoped<CoreStatus>();
// The admin-only banner under the top bar reads the update status through this (one per circuit); only an admin's circuit ever starts it.
builder.Services.AddScoped<UpdateStatusService>();
builder.Services.AddScoped<DraftStore>();
builder.Services.AddScoped<AreaNavService>();
builder.Services.AddScoped<RoomDirectory>();
builder.Services.AddScoped<AuthenticationStateProvider, SessionAuthenticationStateProvider>();
builder.Services.Configure<CircuitOptions>(o =>
{
    // Mobile connections drop (screen lock, network change): keep a disconnected circuit long enough to be resumed (6.1).
    o.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(20);
    o.DisconnectedCircuitMaxRetained = 50;
});
builder.Services.Configure<HubOptions>(o =>
{
    o.ClientTimeoutInterval = TimeSpan.FromSeconds(60);
    o.KeepAliveInterval = TimeSpan.FromSeconds(15);
});

builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(ProxyHeaders.Configure);

var app = builder.Build();
// First: the proxy's X-Forwarded-* (loopback peer only) must be applied before anything reads IsHttps, the host or the remote address.
app.UseForwardedHeaders();
ProxyHeaders.UsePathOnlyRedirects(app);
// Before static files so blazor.web.js and the Fluent UI css/js are compressed; see CompressionSetup for what is excluded and why.
app.UseResponseCompression();
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = AssetVersions.PrepareResponse });
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
LogoutEndpoint.Map(app);
MapExportEndpoint.Map(app);
SeedMapDownloadEndpoint.Map(app);
LegacyRedirects.Map(app);
app.MapRazorComponents<MUD.Web.Components.App>().AddInteractiveServerRenderMode();
// What this website is, for the deployment status: its compiled-in build stamp and the release folder it runs from (specs/DEPLOYMENT.md "Deploy records").
app.Lifetime.ApplicationStarted.Register(() => MUD.Contracts.RunningRecord.WriteSelf("web"));
app.Run();
return 0;

public static class WebPolicies
{
    public const string CreatorOrAdmin = "CreatorOrAdmin";
    public const string AdminOnly = "AdminOnly";

    public static void Configure(Microsoft.AspNetCore.Authorization.AuthorizationOptions o)
    {
        o.AddPolicy(CreatorOrAdmin, p => p
            .RequireAuthenticatedUser()
            .RequireClaim(ClaimTypes.Role, nameof(AccountRole.Creator), nameof(AccountRole.Admin)));
        o.AddPolicy(AdminOnly, p => p
            .RequireAuthenticatedUser()
            .RequireClaim(ClaimTypes.Role, nameof(AccountRole.Admin)));
    }
}
