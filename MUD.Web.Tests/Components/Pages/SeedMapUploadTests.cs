using System.Net;
using System.Text;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using Xunit;

namespace MUD.Web.Tests;

// Upload of a .map.yaml file on the seed map list (specs/WEB.md "Seed maps pages"): checked with ValidateSeedMap for the page's area, created with CreateSeedMap, then opened.
public class SeedMapUploadTests
{
    private const string Yaml = "generator:\n  prefix: a\n";

    private static FakeCore Core() => new FakeCore().AddArea("a", "Alpha").AddArea("b", "Beta");

    private static MemoryStream Text(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task Page_HasAFullWidthUploadButtonWithAFileInput()
    {
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(Core(), new() { ["Area"] = "a" });
        var html = await page.Html();
        Assert.Contains("mud-btn mud-btn-block mud-upload", html);
        Assert.Contains("type=\"file\"", html);
        Assert.Contains("id=\"sm-upload\"", html);
    }

    [Fact]
    public async Task Upload_ChecksForTheAreaThenCreatesFromTheFileName_AndReturnsTheEditUrl()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(core, new() { ["Area"] = "a" });
        var p = page.Presenter<SeedMapListPresenter>();
        var url = await p.UploadAsync("harbour.map.yaml", Yaml.Length, Text(Yaml));

        Assert.Equal("/creator/seed-maps/edit?name=harbour&area=a", url);
        var check = core.SeedMap.ValidateCalls.Single();
        Assert.Equal(("harbour", "a", Yaml), (check.Name, check.Area, check.Yaml));
        Assert.Equal(("harbour", Yaml), core.SeedMap.SeedMapSaves.Single());
        Assert.Null(p.UploadError);
    }

    [Fact]
    public async Task Upload_ATooLargeFile_SaysSo_AndCallsNothing()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(core, new() { ["Area"] = "a" });
        var p = page.Presenter<SeedMapListPresenter>();
        Assert.Null(await p.UploadAsync("big.map.yaml", 200 * 1024 + 1, Stream.Null));
        Assert.Equal("That file is larger than 200 KB.", p.UploadError);
        Assert.DoesNotContain(core.SeedMap.SeedMapCalls, c => c != "ListSeedMaps");
    }

    [Fact]
    public async Task Upload_AFileNotNamedMapYaml_SaysSo_AndCallsNothing()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(core, new() { ["Area"] = "a" });
        var p = page.Presenter<SeedMapListPresenter>();
        Assert.Null(await p.UploadAsync("harbour.yaml", 5, Text("x")));
        Assert.Equal(SeedMapListPresenter.UploadNotMapError, p.UploadError);
        Assert.DoesNotContain(core.SeedMap.SeedMapCalls, c => c != "ListSeedMaps");
    }

    [Fact]
    public async Task Upload_ATextThatIsNotUtf8_SaysSo_AndCallsNothing()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(core, new() { ["Area"] = "a" });
        var p = page.Presenter<SeedMapListPresenter>();
        Assert.Null(await p.UploadAsync("odd.map.yaml", 3, new MemoryStream(new byte[] { 0xFF, 0xFE, 0xFD })));
        Assert.Equal(SeedMapListPresenter.UploadUnreadableError, p.UploadError);
        Assert.DoesNotContain(core.SeedMap.SeedMapCalls, c => c != "ListSeedMaps");
    }

    [Fact]
    public async Task Upload_AGeneratorPrefixThatIsNotTheArea_ShowsTheCheckProblemsInline_AndSavesNothing()
    {
        var core = Core();
        const string message = "The generator prefix 'b' does not match the area 'a'. A seed map belongs to the area named by its generator prefix.";
        core.SeedMap.ValidateResult = new ValidateSeedMapReply { Valid = false, Prefix = "b", Problems = { new SeedMapProblem { Message = message, Line = 0 } } };
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(core, new() { ["Area"] = "a" });
        var p = page.Presenter<SeedMapListPresenter>();
        await page.Run(() => p.UploadAsync("harbour.map.yaml", 20, Text("generator:\n  prefix: b\n")));
        await page.Invoke("StateHasChanged");

        Assert.Empty(core.SeedMap.SeedMapSaves);
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("id=\"sm-upload-problems\"", html);
        Assert.Contains(message, html);
    }

    [Fact]
    public async Task Upload_ANameTakenAlready_ShowsTheSentenceInline()
    {
        var core = Core();
        core.SeedMap.SeedMapResult = AdminResult.AlreadyExists;
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(core, new() { ["Area"] = "a" });
        var p = page.Presenter<SeedMapListPresenter>();
        await page.Run(() => p.UploadAsync("harbour.map.yaml", 20, Text(Yaml)));
        await page.Invoke("StateHasChanged");

        Assert.Equal(SeedMapEditPresenter.ExistsError, p.UploadError);
        Assert.Contains("id=\"sm-upload-error\"", await page.Html());
    }

    [Fact]
    public async Task Upload_CoreUnavailable_SaysSo()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(core, new() { ["Area"] = "a" });
        var p = page.Presenter<SeedMapListPresenter>();
        core.SeedMap.Unavailable = true;
        Assert.Null(await p.UploadAsync("harbour.map.yaml", 20, Text(Yaml)));
        Assert.Equal(SeedMapListPresenter.UnavailableError, p.UploadError);
    }
}
