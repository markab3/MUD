using System.Net;
using System.Text.RegularExpressions;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Seed maps website pages (specs/WEB.md "Seed maps"): the client calls, the list page, the one edit page for new and existing maps, Check/preview,
// regenerate (dry run first, then confirm) and delete. Rendered with HtmlRenderer over FakeCore.
public class SeedMapWebTests
{
    private static FakeCore Core() => new FakeCore().AddArea("a", "Alpha").AddArea("b", "Beta")
        .AddSeedMap("ruins", "a", "generator:\n  prefix: a\n", 3, "web", 2).AddSeedMap("coast", "a", "generator:\n  prefix: a\n", 1, "file").AddSeedMap("elsewhere", "b");

    private static Dictionary<string, object?> Q(string? name = null, string? area = null) => new() { ["Name"] = name, ["Area"] = area };

    // ---- list

    [Fact]
    public async Task List_ShowsOnlyTheAreasMaps_WithNameVersionSourceGridGeneratedCountAndLegendSwatches_OpenAndNew()
    {
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(Core(), new() { ["Area"] = "a" });
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("Area: <strong>Alpha</strong>", html);
        Assert.Contains("href=\"/creator/areas\">All areas</a>", html);   // the back link
        Assert.Contains("2 seed maps", html);
        Assert.Contains("<strong class=\"mud-card-title\">ruins</strong>", html);
        Assert.Contains("<strong class=\"mud-card-title\">coast</strong>", html);
        Assert.DoesNotContain("elsewhere", html);
        Assert.Contains("<dt>Version</dt><dd>3</dd>", html);
        Assert.Contains("file (not edited yet)", html);
        Assert.Contains("3 x 3 (9 rooms)", html);
        Assert.Contains("<dt>Generated rooms</dt><dd>2</dd>", html);
        Assert.Contains("style=\"background-color:#228B22\"", html);
        Assert.Contains("grass", html);
        Assert.Contains("href=\"/creator/seed-maps/edit?name=ruins&area=a\">Open ruins</a>", html);
        Assert.Contains("<a class=\"mud-btn mud-btn-primary mud-btn-block\" id=\"sm-new\" href=\"/creator/seed-maps/edit?area=a\">New seed map</a>", html);
        Assert.DoesNotContain("placeholder", html);
    }

    [Fact]
    public async Task List_AnEmptyArea_SaysSo_AndStillOffersNew()
    {
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(Core(), new() { ["Area"] = "b" });
        // b has one map; make an area with none
        var core = Core().AddArea("c", "Gamma");
        await using var empty = await Harness.Page<SeedMapList>.OpenAsync(core, new() { ["Area"] = "c" });
        var html = await empty.Html();
        Assert.Contains("There are no seed maps in this area yet.", html);
        Assert.Contains("id=\"sm-new\"", html);
        Assert.Contains("0 seed maps", html);
    }

    [Fact]
    public async Task List_ShowsTheNoticeOnceAfterASave()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(core, new() { ["Area"] = "a" });
        Assert.DoesNotContain("id=\"sm-notice\"", await page.Html());
        // set before the page opens, as the edit page does before it navigates
        var services = new NoticeService();
        services.Set("Seed map created.");
        Assert.Equal("Seed map created.", services.Take());
        Assert.Null(services.Take());
    }

    [Fact]
    public async Task List_AMissingOrUnknownArea_ShowsTheUnknownAreaNotice_NoNewButton()
    {
        foreach (var area in new string?[] { null, "", "nope" })
        {
            await using var page = await Harness.Page<SeedMapList>.OpenAsync(Core(), new() { ["Area"] = area });
            var html = WebUtility.HtmlDecode(await page.Html());
            Assert.Contains("Unknown area", html);
            Assert.DoesNotContain("id=\"sm-new\"", html);
        }
    }

    [Fact]
    public async Task List_CoreUnavailableOrRefused_ShowsAFixedErrorAndNoRows()
    {
        await using var down = await Harness.Page<SeedMapList>.OpenAsync(new FakeCore { Unavailable = true }, new() { ["Area"] = "a" });
        Assert.Contains(SeedMapListPresenter.UnavailableError, await down.Html());
        var refusing = Core();
        refusing.RefuseRoomCalls = true;
        await using var refused = await Harness.Page<SeedMapList>.OpenAsync(refusing, new() { ["Area"] = "a" });
        var html = await refused.Html();
        Assert.Contains(SeedMapListPresenter.ForbiddenError, html);
        Assert.DoesNotContain("mud-card-title", html);
    }

    [Fact]
    public void SafeColor_AcceptsOnlyARrggbb_SoNothingElseReachesAStyleAttribute()
    {
        Assert.Equal("#00FF00", SeedMapListPresenter.SafeColor("#00FF00"));
        Assert.Null(SeedMapListPresenter.SafeColor("red"));
        Assert.Null(SeedMapListPresenter.SafeColor("#00FF00;x:y"));
        Assert.Null(SeedMapListPresenter.SafeColor("\" onload=\""));
        Assert.Null(SeedMapListPresenter.SafeColor(null));
    }

    // ---- grid preview runs

    private static SeedMapLegendEntry Entry(string glyph, string color) => new() { Glyph = glyph, Terrain = "t", Color = color };

    [Fact]
    public void GridRun_CutsRunsOfIdenticalGlyphs_ColouredFromTheLegend()
    {
        var runs = GridRun.Of("..FF.", new[] { Entry(".", "#7bbf5a"), Entry("F", "#1f6f3a") });
        Assert.Equal(new[] { new GridRun("..", "#7bbf5a"), new GridRun("FF", "#1f6f3a"), new GridRun(".", "#7bbf5a") }, runs);
    }

    [Fact]
    public void GridRun_GlyphsWithoutALegendEntryOrColour_HaveNoColour()
    {
        var runs = GridRun.Of("a b?", new[] { Entry("a", "#112233"), Entry("b", "") });
        Assert.Equal(new[] { new GridRun("a", "#112233"), new GridRun(" ", null), new GridRun("b", null), new GridRun("?", null) }, runs);
    }

    [Fact]
    public void GridRun_AnUnsafeColourText_IsNeverUsed()
    {
        var runs = GridRun.Of("xyz", new[] { Entry("x", "red"), Entry("y", "#00FF00;x:y"), Entry("z", "\" onload=\"") });
        Assert.All(runs, r => Assert.Null(r.Color));
    }

    [Fact]
    public void GridRun_KeepsLineBreaksUncoloured_AndJoinsBackToTheExactGrid()
    {
        var grid = "##\n##\n.#\r\n";
        var runs = GridRun.Of(grid, new[] { Entry("#", "#445566"), Entry("\n", "#778899") });
        Assert.Equal(grid, string.Concat(runs.Select(r => r.Text)));
        Assert.All(runs.Where(r => r.Text.Contains('\n') || r.Text.Contains('\r')), r => Assert.Null(r.Color));
        Assert.Contains(new GridRun("##", "#445566"), runs);
    }

    [Fact]
    public void GridRun_EmptyGrid_HasNoRuns()
    {
        Assert.Empty(GridRun.Of(string.Empty, new[] { Entry(".", "#112233") }));
    }

    [Fact]
    public void GridRun_AGlyphTwiceInTheLegend_UsesTheFirstSafeColour()
    {
        Assert.Equal("#aaaaaa", GridRun.Of(".", new[] { Entry(".", "#aaaaaa"), Entry(".", "#bbbbbb") }).Single().Color);
        Assert.Equal("#bbbbbb", GridRun.Of(".", new[] { Entry(".", "bad"), Entry(".", "#bbbbbb") }).Single().Color);
    }

    [Fact]
    public async Task Check_ShowsTheGridInColour_WithTheSamePlainText()
    {
        var core = Core();
        core.SeedMap.ValidateResult = new ValidateSeedMapReply { Valid = true, RoomCount = 3, Prefix = "a", Preview = "#..\n.. " };
        core.SeedMap.ValidateResult.Legend.Add(new SeedMapLegendEntry { Glyph = ".", Terrain = "grass", Color = "#228B22" });
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("CheckAsync");
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("aria-label=\"Grid preview\">#<span style=\"color:#228B22\">..</span>\n<span style=\"color:#228B22\">..</span> </pre>", html);
    }

    // ---- edit: new from the template

    [Fact]
    public async Task EditNew_StartsFromATemplate_WithThisAreasPrefix_OneLegendEntry_AndAnEditableName()
    {
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), Q(null, "a"));
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("<h1>New seed map</h1>", html);
        Assert.Contains("Area: <strong>Alpha</strong>", html);
        Assert.Contains("prefix: a\n", html);
        Assert.Contains("legend:", html);
        Assert.Equal(1, Regex.Matches(html, "template: ground").Count);
        Assert.Matches("<input id=\"sm-name\" value=\"\"[^>]*maxlength=\"64\"", html);
        Assert.DoesNotContain("readonly", Regex.Match(html, "<input id=\"sm-name\"[^>]*>").Value);
        Assert.DoesNotContain("id=\"sm-delete\"", html);          // only an existing map can be deleted
        Assert.DoesNotContain("id=\"sm-regen\"", html);           // nor regenerated
        Assert.DoesNotContain("Generated rooms", html);
    }

    [Fact]
    public void Template_IsValidYamlForTheArea_AndTheNameSeedsTheSeed()
    {
        var text = SeedMapEditPresenter.Template("desert", "dunes");
        Assert.Contains("prefix: desert", text);
        Assert.Contains("seed: \"dunes-1\"", text);
        Assert.Contains("\"...\"", text);
        Assert.Contains("seed: \"new_map-1\"", SeedMapEditPresenter.Template("desert", ""));
    }

    [Fact]
    public async Task EditNew_TheTextareaIsMonospace_SpellcheckAndAutocorrectOff_NoWrap_AndSizedForTheText()
    {
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), Q(null, "a"));
        var tag = Regex.Match(await page.Html(), "<textarea[^>]*>").Value;
        Assert.Contains("id=\"sm-yaml\"", tag);
        Assert.Contains("mud-code", tag);
        Assert.Contains("spellcheck=\"false\"", tag);
        Assert.Contains("autocorrect=\"off\"", tag);
        Assert.Contains("autocapitalize=\"none\"", tag);
        Assert.Contains("wrap=\"off\"", tag);
        var rows = int.Parse(Regex.Match(tag, "rows=\"(\\d+)\"").Groups[1].Value);
        Assert.InRange(rows, 12, 40);
        var css = Harness.Read("MUD.Web/wwwroot/css/mobile.css");
        Assert.Contains(".mud-mapyaml { font-family: monospace; tab-size: 4; white-space: pre;", css);   // tabs and long lines kept, scroll inside the box
    }

    [Fact]
    public async Task EditNew_AnUnknownOrMissingArea_ShowsTheUnknownAreaNoticeAndNoForm()
    {
        foreach (var area in new string?[] { null, "nope" })
        {
            await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), Q(null, area));
            var html = WebUtility.HtmlDecode(await page.Html());
            Assert.Contains("Unknown area", html);
            Assert.DoesNotContain("id=\"sm-form\"", html);
            Assert.DoesNotContain("id=\"sm-save\"", html);
        }
    }

    // ---- edit: existing

    [Fact]
    public async Task EditExisting_ShowsTheNameReadOnly_TheStoredText_VersionAndSource_TheSectionsAndTheBackLink()
    {
        var core = Core();
        core.SeedMap.SeedMaps["ruins"].Yaml = "generator:\n  prefix: a\n# stored text";
        core.SeedMap.SeedMapGenerated["ruins"] = new() { "a.x00y00", "a.x01y00" };
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("<h1>Edit seed map</h1>", html);
        Assert.Contains("Area: <strong>Alpha</strong>", html);
        Assert.Matches("<input id=\"sm-name\" value=\"ruins\" readonly", html);
        Assert.Contains("Version 3, source web", html);
        Assert.Contains("# stored text", html);
        foreach (var heading in new[] { "Seed map", "Preview", "Generated rooms", "Delete" }) { Assert.Contains(">" + heading + "</h2>", html); }
        Assert.Contains("href=\"/creator/seed-maps?area=a\">Back to seed maps</a>", html);
        Assert.Contains("a.x00y00", html);
        Assert.Contains("2 rooms were generated from this seed map", html);
        Assert.Contains("id=\"sm-regen\"", html);
        Assert.Contains("id=\"sm-delete\"", html);
    }

    [Fact]
    public async Task EditExisting_AnUnknownName_ShowsTheGoneErrorAndABackLink()
    {
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), Q("ghost"));
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains(SeedMapEditPresenter.GoneError, html);
        Assert.Contains("id=\"sm-back\"", html);
        Assert.DoesNotContain("id=\"sm-form\"", html);
    }

    [Fact]
    public async Task Edit_TheSectionsAreCollapsibleDetails_SeedMapOpen_TheDeleteSectionIsDanger_AndThereIsNoCancelOnTheForm()
    {
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), Q("ruins"));
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Equal(5, Regex.Matches(html, "<details class=\"mud-section mud-collapse").Count);   // seed map, grid painter, preview, generated rooms, delete
        Assert.Matches("<details class=\"mud-section mud-collapse\" open>\\s*<summary><h2 id=\"sm-seed-h\">Seed map</h2>", html);
        Assert.Contains("mud-collapse mud-danger", html);
        Assert.DoesNotContain(">Cancel<", html);
        Assert.DoesNotContain("<select", html);
    }

    // ---- the pinned bar

    [Fact]
    public async Task Edit_HasOnePinnedSaveBarTargetingTheForm_LastOnThePage_NewSaysCreate_ExistingSaysSave()
    {
        await using var existing = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), Q("ruins"));
        var html = await existing.Html();
        Assert.Equal(1, Regex.Matches(html, "class=\"mud-pinbar\"").Count);
        Assert.Matches("<button type=\"submit\" form=\"sm-form\" class=\"mud-btn mud-btn-primary mud-btn-block mud-save\" id=\"sm-save\"[^>]*>Save seed map</button>", html);
        Assert.Contains("<form id=\"sm-form\"", html);
        Assert.True(html.IndexOf("class=\"mud-pinbar\"", StringComparison.Ordinal) > html.LastIndexOf("</form>", StringComparison.Ordinal));
        Assert.True(html.IndexOf("class=\"mud-pinbar\"", StringComparison.Ordinal) > html.IndexOf("id=\"sm-delete\"", StringComparison.Ordinal));
        await using var fresh = await Harness.Page<SeedMapEdit>.OpenAsync(Core(), Q(null, "a"));
        Assert.Contains(">Create seed map</button>", await fresh.Html());
    }

    [Fact]
    public void TheEditPageAndTheList_FollowTheUiGuidelines_InTheSources()
    {
        var edit = Harness.Read("MUD.Web/Components/Pages/SeedMapEdit.razor");
        Assert.Single(Regex.Matches(edit, "<PinnedSave\\b[^>]*>"));
        Assert.Contains("FormId=\"sm-form\"", edit);
        Assert.DoesNotContain("mud-sticky-actions", edit);
        Assert.Equal(0, Regex.Matches(edit, "<button\\b[^>]*>\\s*Cancel\\s*</button>").Count);
        foreach (var marker in new[] { "id=\"sm-back\"", "id=\"sm-check\"", "id=\"sm-regen\"", "id=\"sm-delete\"" })
        {
            var tag = Regex.Matches(edit, "<(?:a|button)\\b[^>]*>").Select(m => m.Value).First(t => t.Contains(marker));
            Assert.Contains("mud-btn-block", tag);
        }
        var list = Harness.Read("MUD.Web/Components/Pages/SeedMapList.razor");
        Assert.Contains("mud-btn mud-btn-primary mud-btn-block\" id=\"sm-new\"", list);
        var css = Harness.Read("MUD.Web/wwwroot/css/mobile.css");
        var block = css.Substring(css.IndexOf("/* Seed maps:", StringComparison.Ordinal));
        Assert.DoesNotMatch("#[0-9a-fA-F]{3,8}\\b", block);       // palette variables only
        Assert.DoesNotMatch("width:\\s*\\d+px", block);
    }

    // ---- check / preview

    [Fact]
    public async Task Check_RunsValidateWithoutSaving_ShowsTheValidResultTheGridAndTheLegendSwatches()
    {
        var core = Core();
        core.SeedMap.ValidateResult = new ValidateSeedMapReply { Valid = true, RoomCount = 7, Prefix = "a", Preview = "#.#\n...", Warnings = { "one terrain has two colours" } };
        core.SeedMap.ValidateResult.Legend.Add(new SeedMapLegendEntry { Glyph = ".", Terrain = "grass", Color = "#228B22" });
        core.SeedMap.ValidateResult.Legend.Add(new SeedMapLegendEntry { Glyph = "#", Terrain = "wall", Color = "" });
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        Assert.Contains("Not checked yet.", await page.Html());

        await page.Invoke("CheckAsync");
        var html = WebUtility.HtmlDecode(await page.Html());

        Assert.Equal(("ruins", "a"), (core.SeedMap.ValidateCalls.Last().Name, core.SeedMap.ValidateCalls.Last().Area));   // the page's own read of the grid came first
        Assert.Empty(core.SeedMap.SeedMapSaves);                       // nothing saved
        Assert.Contains("The map is valid: 7 rooms.", html);
        Assert.Contains("<pre class=\"mud-gridpreview\" id=\"sm-grid\"", html);
        var grid = Regex.Match(html, "<pre[^>]*id=\"sm-grid\"[^>]*>(.*?)</pre>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Equal("#<span style=\"color:#228B22\">.</span>#\n<span style=\"color:#228B22\">...</span>", grid);   // the legend colour on the dots only
        Assert.Equal("#.#\n...", Regex.Replace(grid, "<[^>]+>", string.Empty));                                      // the text is still the plain grid
        Assert.Contains("style=\"background-color:#228B22\"", html);
        Assert.Contains("mud-swatch-none", html);
        Assert.Contains("Note: one terrain has two colours", html);
        Assert.Matches("<details class=\"mud-section mud-collapse\" open>\\s*<summary><h2 id=\"sm-preview-h\">Preview", html);   // opens with a result
    }

    [Fact]
    public async Task Check_Errors_AreAListWithLineHints_TheGeneratorsMessagesVerbatim_AndTheGridStillShows()
    {
        var core = Core();
        core.SeedMap.ValidateResult = new ValidateSeedMapReply { Valid = false, Prefix = "a", Preview = "..x" };
        core.SeedMap.ValidateResult.Problems.Add(new SeedMapProblem { Message = "YAML syntax error at line 4: bad indent", Line = 4 });
        core.SeedMap.ValidateResult.Problems.Add(new SeedMapProblem { Message = "grid: glyph 'x' at column 2, row 0 is not in the legend.", Line = 0 });
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("CheckAsync");
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Matches("<ul role=\"alert\" class=\"mud-error\" id=\"sm-problems\">\\s*<li>Line 4: YAML syntax error at line 4: bad indent</li>\\s*<li>grid: glyph 'x' at column 2, row 0 is not in the legend.</li>", html);
        Assert.Contains("The map has 2 problems (listed above).", html);
        Assert.Contains("..x", html);
        Assert.Empty(core.SeedMap.SeedMapSaves);
    }

    [Fact]
    public async Task Check_ForANewMap_SendsTheTypedNameAndThePagesArea_AndShowsAPrefixMismatchBeforeSaving()
    {
        var core = Core();
        core.SeedMap.ValidateResult = new ValidateSeedMapReply { Valid = false, Prefix = "b" };
        core.SeedMap.ValidateResult.Problems.Add(new SeedMapProblem { Message = "The generator prefix 'b' does not match the area 'a'. A seed map belongs to the area named by its generator prefix." });
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q(null, "a"));
        var presenter = page.Presenter<SeedMapEditPresenter>();
        presenter.FormName = "coast2";
        presenter.FormYaml = SeedMapEditPresenter.Template("b", "coast2");

        await page.Invoke("SaveAsync");   // the pinned bar: check first, nothing written when it fails

        Assert.Equal(("coast2", "a"), (core.SeedMap.ValidateCalls.Last().Name, core.SeedMap.ValidateCalls.Last().Area));
        Assert.Empty(core.SeedMap.SeedMapSaves);
        Assert.Contains("does not match the area 'a'", WebUtility.HtmlDecode(await page.Html()));
        Assert.Empty(page.Nav.Visited);
    }

    [Fact]
    public async Task Check_CoreDown_ShowsAFixedError_NotTheExceptionText()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        core.Unavailable = true;
        await page.Invoke("CheckAsync");
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains(SeedMapEditPresenter.UnavailableError, html);
    }

    // ---- save

    [Fact]
    public async Task Save_NewMap_Creates_SetsTheNotice_AndReturnsToTheList()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q(null, "a"));
        var presenter = page.Presenter<SeedMapEditPresenter>();
        presenter.FormName = " harbour ";
        await page.Invoke("SaveAsync");

        Assert.Equal("harbour", core.SeedMap.SeedMapSaves.Single().Name);
        Assert.Contains("prefix: a", core.SeedMap.SeedMapSaves.Single().Yaml);
        Assert.Contains("CreateSeedMap:harbour", core.SeedMap.SeedMapCalls);
        Assert.Equal("Seed map created.", page.Notices.Take());
        Assert.Equal("/creator/seed-maps?area=a", page.Nav.Visited.Single());
    }

    [Fact]
    public async Task Save_ExistingMap_Updates_WithTheStoredNameNotTheTypedOne_AndReturnsToTheList()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        var presenter = page.Presenter<SeedMapEditPresenter>();
        presenter.FormName = "renamed";   // a rename is not an operation: ignored
        presenter.FormYaml = "generator:\n  prefix: a\n# edited";
        await page.Invoke("SaveAsync");

        Assert.Equal(("ruins", "generator:\n  prefix: a\n# edited"), core.SeedMap.SeedMapSaves.Single());
        Assert.Contains("UpdateSeedMap:ruins", core.SeedMap.SeedMapCalls);
        Assert.DoesNotContain(core.SeedMap.SeedMapCalls, c => c.StartsWith("CreateSeedMap"));
        Assert.Equal("Seed map saved.", page.Notices.Take());
        Assert.Equal(4, core.SeedMap.SeedMaps["ruins"].Version);
        Assert.Equal("/creator/seed-maps?area=a", page.Nav.Visited.Single());
    }

    [Fact]
    public async Task Save_NoChange_IsAnOkWithTheNothingChangedNotice()
    {
        var core = Core();
        core.SeedMap.SeedMapResult = AdminResult.NoChange;
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("SaveAsync");
        Assert.Equal("Nothing was changed.", page.Notices.Take());
        Assert.Single(page.Nav.Visited);
    }

    [Fact]
    public async Task Save_Invalid_ShowsCoresProblemsVerbatim_KeepsTheTypedText_AndStays()
    {
        var core = Core();
        core.SeedMap.SeedMapResult = AdminResult.Invalid;
        core.SeedMap.SeedMapProblems.Add(new SeedMapProblem { Message = "overrides[1]: unknown template 'x'.", Line = 0 });
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        page.Presenter<SeedMapEditPresenter>().FormYaml = "generator:\n  prefix: a\n# my work in progress";
        await page.Invoke("SaveAsync");
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("overrides[1]: unknown template 'x'.", html);
        Assert.Contains("# my work in progress", html);
        Assert.Empty(page.Nav.Visited);
        Assert.Null(page.Notices.Take());
    }

    [Theory]
    [InlineData(AdminResult.AlreadyExists, "A seed map with that name already exists.")]
    [InlineData(AdminResult.NotFound, "That seed map does not exist.")]
    [InlineData(AdminResult.Refused, "Seed maps are not available on the game right now.")]
    [InlineData(AdminResult.AuditFailed, "The change was not saved because it could not be recorded. Please try again later.")]
    [InlineData(AdminResult.Forbidden, "You are not allowed to do that.")]
    [InlineData(AdminResult.Failed, "The seed map request could not be completed. Please try again later.")]
    public async Task Save_EveryOtherResult_ShowsAFixedMessage_AndStays(AdminResult result, string expected)
    {
        var core = Core();
        core.SeedMap.SeedMapResult = result;
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("SaveAsync");
        Assert.Contains(expected, await page.Html());
        Assert.Empty(page.Nav.Visited);
    }

    [Fact]
    public async Task Save_Refused_WithCoresMessage_ShowsItVerbatim()
    {
        var core = Core();
        core.SeedMap.SeedMapResult = AdminResult.Refused;
        core.SeedMap.SeedMapMessage = "The terrain library is not available, so the map cannot be checked. Nothing was changed.";
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("SaveAsync");
        Assert.Contains("The terrain library is not available, so the map cannot be checked. Nothing was changed.", await page.Html());
    }

    [Fact]
    public async Task Save_CoreUnavailableOrSessionRefused_ShowsFixedErrors()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        core.RefuseRoomCalls = true;
        await page.Invoke("SaveAsync");
        Assert.Contains(SeedMapEditPresenter.ForbiddenError, await page.Html());
        core.RefuseRoomCalls = false;
        core.Unavailable = true;
        await page.Invoke("SaveAsync");
        Assert.Contains(SeedMapEditPresenter.UnavailableError, await page.Html());
    }

    // ---- regenerate rooms: dry run first, then confirm

    [Fact]
    public async Task Regenerate_RunsADryRunFirst_ShowsTheReport_AndNothingIsWrittenUntilConfirmed()
    {
        var core = Core();
        core.SeedMap.RegenMapResult.Rooms.Add(new RoomGenLine { Key = "a.x00y00", Outcome = RoomGenOutcome.RoomGenReplaced });
        core.SeedMap.RegenMapResult.Rooms.Add(new RoomGenLine { Key = "a.x01y00", Outcome = RoomGenOutcome.RoomGenUnchanged });
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));

        await page.Invoke("RegenDryRunAsync");
        var html = WebUtility.HtmlDecode(await page.Html());

        Assert.Equal(new[] { ("ruins", true) }, core.SeedMap.RegenMapCalls);
        Assert.Contains("Dry run: 2 rooms would be replaced, 1 unchanged.", html);
        Assert.Contains("a.x00y00: Replaced", html);
        Assert.Contains("role=\"alertdialog\" aria-label=\"Confirm regenerate\"", html);
        Assert.Contains("hand edits are lost", html);
        Assert.Contains(">Regenerate</button>", html);
        Assert.DoesNotContain("id=\"sm-regen\"", html);      // replaced by the confirmation

        await page.Invoke("ConfirmRegenAsync");
        html = WebUtility.HtmlDecode(await page.Html());
        Assert.Equal(new[] { ("ruins", true), ("ruins", false) }, core.SeedMap.RegenMapCalls);
        Assert.Contains("Regenerated: 2 rooms replaced, 1 unchanged.", html);
        Assert.DoesNotContain("role=\"alertdialog\" aria-label=\"Confirm regenerate\"", html);
        Assert.Contains("id=\"sm-regen\"", html);
    }

    [Fact]
    public async Task Regenerate_DismissingTheConfirmation_WritesNothing()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("RegenDryRunAsync");
        await page.Invoke("DismissRegen");
        Assert.Equal(new[] { ("ruins", true) }, core.SeedMap.RegenMapCalls);
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.DoesNotContain("alertdialog", html);
        Assert.Contains("id=\"sm-regen\"", html);
    }

    [Fact]
    public async Task Regenerate_AFailedDryRun_ShowsCoresFirstErrorAndOffersNoConfirmation()
    {
        var core = Core();
        core.SeedMap.RegenMapResult = new GenerationReply { Result = AdminResult.Invalid, Errors = { "grid: glyph 'x' at column 2, row 0 is not in the legend." } };
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("RegenDryRunAsync");
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("grid: glyph 'x' at column 2, row 0 is not in the legend.", html);
        Assert.DoesNotContain("alertdialog", html);
        Assert.Equal(new[] { ("ruins", true) }, core.SeedMap.RegenMapCalls);
    }

    [Theory]
    [InlineData(AdminResult.Refused, "The terrain library is not available.")]
    [InlineData(AdminResult.AuditFailed, "The change was not saved because it could not be recorded. Please try again later.")]
    [InlineData(AdminResult.Failed, "The seed map request could not be completed. Please try again later.")]
    public async Task Regenerate_OtherFailures_ShowAFixedOrCoreMessage(AdminResult result, string expected)
    {
        var core = Core();
        core.SeedMap.RegenMapResult = new GenerationReply { Result = result };
        if (result == AdminResult.Refused) { core.SeedMap.RegenMapResult.Errors.Add(expected); }
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("RegenDryRunAsync");
        Assert.Contains(expected, await page.Html());
    }

    // ---- delete

    [Fact]
    public async Task Delete_AsksWithAConfirmDialog_ThenDeletes_SetsTheNotice_AndReturnsToTheList()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("coast"));
        await page.Invoke("AskDelete");
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("role=\"alertdialog\" aria-label=\"Confirm delete\"", html);
        Assert.Contains("(coast)", html);
        Assert.DoesNotContain(core.SeedMap.SeedMapCalls, c => c.StartsWith("DeleteSeedMap"));

        await page.Invoke("ConfirmDeleteAsync");

        Assert.Contains("DeleteSeedMap:coast", core.SeedMap.SeedMapCalls);
        Assert.False(core.SeedMap.SeedMaps.ContainsKey("coast"));
        Assert.Equal("Seed map deleted.", page.Notices.Take());
        Assert.Equal("/creator/seed-maps?area=a", page.Nav.Visited.Single());
    }

    [Fact]
    public async Task Delete_CancellingTheDialog_DeletesNothing()
    {
        var core = Core();
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("coast"));
        await page.Invoke("AskDelete");
        await page.Invoke("CancelDelete");
        Assert.DoesNotContain("alertdialog", await page.Html());
        Assert.True(core.SeedMap.SeedMaps.ContainsKey("coast"));
    }

    [Fact]
    public async Task Delete_RefusedWhileGeneratedRoomsExist_ShowsCoresMessageVerbatim_AndStaysOnThePage()
    {
        var core = Core();
        core.SeedMap.SeedMapResult = AdminResult.Refused;
        core.SeedMap.SeedMapMessage = "2 generated rooms still exist from this seed map. Delete those rooms first. Nothing was changed.";
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("AskDelete");
        await page.Invoke("ConfirmDeleteAsync");
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("2 generated rooms still exist from this seed map. Delete those rooms first. Nothing was changed.", html);
        Assert.True(core.SeedMap.SeedMaps.ContainsKey("ruins"));
        Assert.Empty(page.Nav.Visited);
        Assert.DoesNotContain("alertdialog", html);
    }

    [Theory]
    [InlineData(AdminResult.AuditFailed, "The change was not saved because it could not be recorded. Please try again later.")]
    [InlineData(AdminResult.Failed, "The seed map request could not be completed. Please try again later.")]
    [InlineData(AdminResult.Forbidden, "You are not allowed to do that.")]
    public async Task Delete_OtherFailures_ShowAFixedMessage(AdminResult result, string expected)
    {
        var core = Core();
        core.SeedMap.SeedMapResult = result;
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("AskDelete");
        await page.Invoke("ConfirmDeleteAsync");
        Assert.Contains(expected, await page.Html());
        Assert.True(core.SeedMap.SeedMaps.ContainsKey("ruins"));
    }

    [Fact]
    public async Task Delete_NotFound_IsTreatedAsGone_WithTheNoticeOnTheList()
    {
        var core = Core();
        core.SeedMap.SeedMapResult = AdminResult.NotFound;
        await using var page = await Harness.Page<SeedMapEdit>.OpenAsync(core, Q("ruins"));
        await page.Invoke("AskDelete");
        await page.Invoke("ConfirmDeleteAsync");
        Assert.Equal(SeedMapEditPresenter.GoneError, page.Notices.Take());
        Assert.Single(page.Nav.Visited);
    }

    // ---- the old stub, the hub and the menu

    [Fact]
    public async Task TheOldStubNotice_IsGoneFromTheCodeAndThePage()
    {
        Assert.DoesNotContain("This page is a placeholder", Harness.Read("MUD.Web/Components/Pages/SeedMapList.razor"));
        Assert.DoesNotContain("not available yet", Harness.Read("MUD.Web/Components/Pages/SeedMapList.razor"));
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(Core(), new() { ["Area"] = "a" });
        Assert.DoesNotContain("placeholder", await page.Html());
        Assert.DoesNotContain("(soon)", Harness.Read("MUD.Web/Components/Pages/AreaList.razor"));
    }

    [Fact]
    public void TheSeedMapRoutes_AreBuiltFromTheConstants_AndTheEditPageKeepsTheAreaOpenInTheMenu()
    {
        Assert.Equal("/creator/seed-maps/edit?name=ruins&area=a%20b", WebRoutes.SeedMapEdit("ruins", "a b"));
        Assert.Equal("/creator/seed-maps/edit?name=ruins", WebRoutes.SeedMapEdit("ruins"));
        Assert.Equal("/creator/seed-maps/edit?area=a", WebRoutes.SeedMapEdit(null, "a"));
        Assert.Equal("/creator/seed-maps/edit", WebRoutes.SeedMapEdit());
        Assert.Equal(("a", "/creator/seed-maps/edit"), NavMenu.Locate("/creator/seed-maps/edit?name=ruins&area=a"));
        Assert.Equal(("a", "/creator/seed-maps/edit"), NavMenu.Locate("/creator/seed-maps/edit?area=a"));
    }

    [Fact]
    public async Task TheHub_ShowsTheSeedMapCountPerArea_AndAQuestionMarkWhenTheyCouldNotBeLoaded()
    {
        var core = Core();
        await using var page = await Harness.Page<AreaList>.OpenAsync(core);
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Equal(2, Regex.Matches(html, "href=\"/creator/seed-maps\\?area=a\">2 seed maps</a>").Count);
        Assert.Equal(2, Regex.Matches(html, "href=\"/creator/seed-maps\\?area=b\">1 seed map</a>").Count);
        var p = new AreaListPresenter(core.Area, core.ItemTemplate, core.NpcTemplate, core.SeedMap, core.TerrainLibrary, "t");
        await p.LoadAsync();
        Assert.Equal((2, 1, 0), (p.SeedMapsIn("a"), p.SeedMapsIn("b"), p.SeedMapsIn("nowhere")));
    }

    // ---- one source for colours and suggestions

    [Fact]
    public async Task TheTerrainPageSuggestions_ComeFromTheSeedMapsOfTheArea_ByTheMapsPrefix_NotTheFileName()
    {
        var core = new FakeCore().AddArea("a", "Alpha");
        // a seed map called "web_made" whose generator prefix is the area "a": the old rule (map name == area prefix) would miss it
        core.TerrainLibrary.TerrainColors.Add(new TerrainColor { Map = "web_made", Area = "a", Terrain = "swamp", Color = "#003300" });
        core.TerrainLibrary.TerrainColors.Add(new TerrainColor { Map = "a", Area = string.Empty, Terrain = "legacy", Color = "#112233" });   // an old core: falls back to the map name
        core.TerrainLibrary.TerrainColors.Add(new TerrainColor { Map = "elsewhere", Area = "b", Terrain = "dune", Color = "#ffff00" });
        var presenter = new TerrainListPresenter(core.Area, core.TerrainLibrary, "t");
        await presenter.LoadAsync("a", null, null, null, null);
        Assert.Equal(new[] { "legacy", "swamp" }, presenter.Suggestions);
    }

    // ---- the client

    [Fact]
    public async Task TheFakeAndTheContract_ListNeverCarriesYaml_GetDoes()
    {
        var core = Core();
        Assert.All(await core.SeedMap.ListSeedMapsAsync("t"), m => Assert.Equal(string.Empty, m.Yaml));
        Assert.NotEqual(string.Empty, (await core.SeedMap.GetSeedMapAsync("t", "ruins"))!.SeedMap.Yaml);
        Assert.Null(await core.SeedMap.GetSeedMapAsync("t", "ghost"));
    }
}
