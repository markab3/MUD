using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// GET /creator/seed-maps/download and the Download button on the seed map edit page (specs/WEB.md "Seed maps pages").
public class SeedMapDownloadTests
{
    private static IAuthorizationService Authorization()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(WebPolicies.Configure);
        return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
    }

    private static DefaultHttpContext Http(AdminRole? role)
    {
        var http = new DefaultHttpContext();
        if (role.HasValue)
        {
            http.User = SessionAuthentication.BuildPrincipal(new SessionInfoReply { PlayerName = "Ann", Role = role.Value }, "tok-1", "1.1.1.1");
            http.Request.Headers.Cookie = SessionAuthentication.CookieName + "=tok-1";
        }
        return http;
    }

    private static FakeCore Core() => new FakeCore().AddArea("a", "Alpha").AddSeedMap("ruins", "a", "generator:\n  prefix: a\n# text", 3, "web", 0);

    [Theory]
    [InlineData(AdminRole.Creator)]
    [InlineData(AdminRole.Admin)]
    public async Task CreatorAndAdmin_GetTheYaml_AsNameDotMapDotYaml_AndNoStore(AdminRole role)
    {
        var core = Core();
        var http = Http(role);
        var result = await SeedMapDownloadEndpoint.HandleAsync(http, core.SeedMap, Authorization(), "ruins");

        var file = Assert.IsType<FileContentHttpResult>(result);
        Assert.Equal("text/yaml; charset=utf-8", file.ContentType);
        Assert.Equal("ruins.map.yaml", file.FileDownloadName);
        Assert.Equal("generator:\n  prefix: a\n# text", System.Text.Encoding.UTF8.GetString(file.FileContents.ToArray()));
        Assert.Equal("no-store", http.Response.Headers.CacheControl.ToString());
        Assert.Equal(new[] { "GetSeedMap" }, core.SeedMap.SeedMapCalls);
    }

    [Fact]
    public async Task TheResponse_CarriesAnAttachmentContentDisposition()
    {
        var http = Http(AdminRole.Creator);
        http.RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider();
        http.Response.Body = new MemoryStream();
        var result = await SeedMapDownloadEndpoint.HandleAsync(http, Core().SeedMap, Authorization(), "ruins");
        await result.ExecuteAsync(http);
        var disposition = http.Response.Headers.ContentDisposition.ToString();
        Assert.StartsWith("attachment;", disposition);
        Assert.Contains("ruins.map.yaml", disposition);
    }

    [Fact]
    public async Task Anonymous_IsChallenged_APlayerGets403_AndCoreIsNeverCalled()
    {
        var core = Core();
        Assert.IsType<ChallengeHttpResult>(await SeedMapDownloadEndpoint.HandleAsync(Http(null), core.SeedMap, Authorization(), "ruins"));
        var player = await SeedMapDownloadEndpoint.HandleAsync(Http(AdminRole.Player), core.SeedMap, Authorization(), "ruins");
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<StatusCodeHttpResult>(player).StatusCode);
        Assert.Empty(core.SeedMap.SeedMapCalls);
    }

    [Fact]
    public async Task UnknownName_Is404_Unreachable_Is503_Refused_Is403()
    {
        Assert.IsType<NotFound>(await SeedMapDownloadEndpoint.HandleAsync(Http(AdminRole.Creator), Core().SeedMap, Authorization(), "nope"));
        var down = await SeedMapDownloadEndpoint.HandleAsync(Http(AdminRole.Creator), new FakeCore { Unavailable = true }.SeedMap, Authorization(), "ruins");
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, Assert.IsType<StatusCodeHttpResult>(down).StatusCode);
        var refused = await SeedMapDownloadEndpoint.HandleAsync(Http(AdminRole.Creator), new FakeCore { RefuseRoomCalls = true }.SeedMap, Authorization(), "ruins");
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<StatusCodeHttpResult>(refused).StatusCode);
    }

    [Fact]
    public void TheRoute_IsFixed()
    {
        Assert.Equal("/creator/seed-maps/download", WebRoutes.SeedMapDownload);
        Assert.Equal("/creator/seed-maps/download?name=ruins", WebRoutes.SeedMapDownloadFor("ruins"));
    }

    [Fact]
    public async Task TheEditPage_OfAnExistingMap_HasAFullWidthDownloadLink_OutsideThePinnedBar_AndANewMapHasNone()
    {
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), new() { ["Name"] = "ruins", ["Area"] = null });
        var html = await page.Html();
        Assert.Contains("<a class=\"mud-btn mud-btn-block\" id=\"sm-download\" href=\"/creator/seed-maps/download?name=ruins\" data-enhance-nav=\"false\">Download</a>", html);
        Assert.True(html.IndexOf("id=\"sm-download\"", StringComparison.Ordinal) < html.IndexOf("class=\"mud-pinbar\"", StringComparison.Ordinal));
        await using var fresh = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), new() { ["Name"] = null, ["Area"] = "a" });
        Assert.DoesNotContain("sm-download", await fresh.Html());
    }
}
