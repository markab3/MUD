using System.Net;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using Xunit;

namespace MUD.Web.Tests;

// The grid painter of the seed map edit page (specs/WEB.md "Seed maps pages"): the grid is core's reading of the text (ValidateSeedMap), painting rewrites
// the grid block of the text, and nothing is saved by painting.
public class SeedMapPainterTests
{
    private const string Yaml = "# note\ngenerator:\n  prefix: a\n\ngrid:\n  - \"#..\"\n  - \".#.\"\n\nlegend:\n  \".\": {template: grass, color: \"#228B22\"}\n  \"#\": {template: wall}\n";

    private static FakeCore Core()
    {
        var core = new FakeCore().AddArea("a", "Alpha").AddSeedMap("ruins", "a", Yaml);
        core.SeedMap.ValidateResult = new ValidateSeedMapReply { Valid = true, Prefix = "a", Preview = "#..\n.#." };
        core.SeedMap.ValidateResult.Legend.Add(new SeedMapLegendEntry { Glyph = ".", Terrain = "grass", Color = "#228B22" });
        core.SeedMap.ValidateResult.Legend.Add(new SeedMapLegendEntry { Glyph = "#", Terrain = "wall", Color = "" });
        return core;
    }

    private static Dictionary<string, object?> Q(string name) => new() { ["Name"] = name, ["Area"] = null };

    [Fact]
    public async Task Page_ShowsTheGridAsColouredCells_AndAPaletteFromTheLegend()
    {
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), Q("ruins"));
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("id=\"sm-paint\"", html);
        Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(html, "role=\"gridcell\"").Count);
        Assert.Contains("data-r=\"0\" data-c=\"1\" data-g=\".\" style=\"background-color:#228B22\"", html);
        Assert.Contains("data-r=\"0\" data-c=\"0\" data-g=\"#\"", html);
        Assert.Contains("id=\"sm-palette\"", html);
        Assert.Contains("data-glyph=\".\"", html);
        Assert.Contains("id=\"sm-erase\"", html);
        Assert.Contains("--mud-cols:3", html);
        Assert.Contains("data-glyph=\".\" data-color=\"#228B22\"", html);   // the first terrain is selected
    }

    [Fact]
    public async Task Paint_ChangesTheCells_AndRewritesOnlyTheGridBlockOfTheText()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        var p = page.Presenter<SeedMapEditPresenter>();
        await page.Invoke("PaintCellsAsync", "#", new[] { 0, 1, 1, 2 });   // what the browser reports when the pointer lifts
        Assert.Equal("# note\ngenerator:\n  prefix: a\n\ngrid:\n  - \"##.\"\n  - \".##\"\n\nlegend:\n  \".\": {template: grass, color: \"#228B22\"}\n  \"#\": {template: wall}\n", p.FormYaml);
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("data-r=\"1\" data-c=\"2\" data-g=\"#\"", html);
        Assert.DoesNotContain(core.SeedMap.SeedMapCalls, c => c.StartsWith("UpdateSeedMap") || c.StartsWith("CreateSeedMap"));
    }

    [Fact]
    public async Task Paint_WithTheEraser_WritesASpace_AndACellOutsideTheGridIsIgnored()
    {
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), Q("ruins"));
        var p = page.Presenter<SeedMapEditPresenter>();
        p.Paint(" ", new[] { 0, 0, 9, 9, -1, 0 });
        Assert.Contains("  - \" ..\"\n", p.FormYaml);
        Assert.Contains("  - \".#.\"\n", p.FormYaml);
    }

    [Fact]
    public async Task EditingTheText_ThenLoadGrid_ShowsTheNewGrid()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        core.SeedMap.ValidateResult = new ValidateSeedMapReply { Valid = true, Prefix = "a", Preview = "..\n..\n.." };
        core.SeedMap.ValidateResult.Legend.Add(new SeedMapLegendEntry { Glyph = ".", Terrain = "grass", Color = "#228B22" });
        await page.Invoke("ReloadGridAsync");
        var html = await page.Html();
        Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(html, "role=\"gridcell\"").Count);
        Assert.Contains("data-r=\"2\" data-c=\"1\"", html);
        Assert.DoesNotContain("data-g=\"#\" ", html.Substring(html.IndexOf("id=\"sm-paint\"", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ATextWithNoGrid_SaysSo_AndCoreDown_ShowsAFixedError()
    {
        var core = Core();
        core.SeedMap.ValidateResult = new ValidateSeedMapReply { Valid = false, Prefix = "a", Preview = "" };
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        Assert.Contains("id=\"sm-paint-empty\"", await page.Html());

        var down = Core();
        await using var page2 = await Harness.Page<SeedMapEdit>.OpenAsync(down, Q("ruins"));
        down.SeedMap.Unavailable = true;
        await page2.Invoke("ReloadGridAsync");
        Assert.Contains(SeedMapEditPresenter.UnavailableError, await page2.Html());
    }

    [Fact]
    public async Task LargeCellsAndDragPaints_AreTogglesOfTheGridBox()
    {
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), Q("ruins"));
        var p = page.Presenter<SeedMapEditPresenter>();
        var html = await page.Html();
        Assert.Contains("id=\"sm-big\"", html);
        Assert.Contains("id=\"sm-dragpaints\"", html);
        Assert.DoesNotContain("mud-paintgrid-big", html);
        p.BigCells = true; p.DragPaints = true;
        await page.Invoke("ReloadGridAsync");
        html = await page.Html();
        Assert.Contains("mud-paintgrid mud-paintgrid-big mud-paintgrid-drag", html);
        Assert.Contains("data-drag=\"1\"", html);
    }

    [Fact]
    public void Grid_WriteInto_KeepsCrLfAndEscapes_AndNeedsAGridLine()
    {
        var grid = new SeedMapGrid("ab", new List<SeedMapLegendEntry>());
        Assert.Equal("generator:\r\n  prefix: a\r\ngrid:\r\n  - \"ab\"\r\nlegend:\r\n", grid.WriteInto("generator:\r\n  prefix: a\r\ngrid:\r\n  - \"..\"\r\nlegend:\r\n"));
        grid.Paint('"', 0, 0);
        Assert.Contains("  - \"\\\"b\"", grid.WriteInto("grid: |\n  ab\n"));
        Assert.Null(grid.WriteInto("generator:\n  prefix: a\n"));
    }

    [Fact]
    public void Css_CellsAreAtLeast28px_LargeIs44px_AndTheBoxScrollsItself()
    {
        var css = File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "wwwroot", "css", "mobile.css"));
        Assert.Contains(".mud-paintgrid { --mud-cell: 28px;", css);
        Assert.Contains(".mud-paintgrid-big { --mud-cell: 44px; }", css);
        Assert.Contains("overflow: auto; box-sizing: border-box", css.Substring(css.IndexOf(".mud-paintgrid {", StringComparison.Ordinal)));
    }
}
