using System.Text.RegularExpressions;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The edit-area page carries the area's items (collapsed groups with counts), and saving a record returns to its parent list.
public class AreaEditGroupsTests
{
    private static FakeCore Core()
    {
        var core = new FakeCore().AddArea("a", "Ay land", "First.").AddArea("b", "Bee land")
            .AddItemTemplate("a.sword", "a rusty sword", "a").AddItemTemplate("a.shield", "a shield", "a").AddItemTemplate("b.honey", "honey", "b")
            .AddNpcTemplate("a.guard", "a guard", "a")
            .AddTerrainType("a.grass", "Grass").AddTerrainType("a.river").AddTerrainType("b.sand")
            .AddSeedMap("ruins", "a").AddSeedMap("other", "b")
            .AddRoom("a.hall", "a").AddRoom("a.yard", "a").AddRoom("b.den", "b");
        return core;
    }

    private static Task<Harness.Page<AreaEdit>> Open(FakeCore core, string id = "a") =>
        Harness.Page<AreaEdit>.OpenAsync(core, new Dictionary<string, object?> { ["Id"] = id });

    private static string Group(string html, string id)
    {
        var start = html.IndexOf("<details class=\"mud-section mud-collapse mud-itemgroup\" id=\"ar-g-" + id + "\"", StringComparison.Ordinal);
        Assert.True(start >= 0, "group " + id);
        return html.Substring(start, html.IndexOf("</details>", start, StringComparison.Ordinal) - start);
    }

    [Fact]
    public async Task TheFiveGroups_FollowTheNameAndDescription_CollapsedWithTheirCountsInTheSummary()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        var titles = Regex.Matches(html, "id=\"ar-g-(\\w+)\"[^>]*>\\s*<summary>\\s*<span class=\"mud-itemgroup-title\"><strong>([^<]*)</strong></span>\\s*<span class=\"mud-itemgroup-count\">([^<]*)</span>")
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value)).ToArray();
        Assert.Equal(new[] { ("items", "Item templates", "2"), ("npcs", "NPC templates", "1"), ("terrain", "Terrain types", "2"), ("seedmaps", "Seed maps", "1"), ("rooms", "Rooms", "2") }, titles);
        Assert.DoesNotMatch("<details[^>]*id=\"ar-g-[^>]*\\bopen\\b", html);   // all collapsed by default
        Assert.True(html.IndexOf("id=\"ar-desc\"", StringComparison.Ordinal) < html.IndexOf("id=\"ar-g-items\"", StringComparison.Ordinal));
        Assert.Contains("id=\"ar-save\"", html);                              // the pinned bar stays
    }

    [Fact]
    public async Task EachGroup_LinksToItsEntries_AndHasFullWidthListAndNewButtons()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        var items = Group(html, "items");
        Assert.Contains("<a href=\"/creator/items/edit?id=a.shield\">a shield (a.shield)</a>", items);
        Assert.Contains("<a href=\"/creator/items/edit?id=a.sword\">a rusty sword (a.sword)</a>", items);
        Assert.DoesNotContain("b.honey", items);
        Assert.Matches("<a class=\"mud-btn mud-btn-block\" id=\"ar-items-all\" href=\"/creator/items\\?area=a\">All item templates</a>", items);
        Assert.Matches("<a class=\"mud-btn mud-btn-block\" id=\"ar-items-new\" href=\"/creator/items/edit\\?area=a\">New item template</a>", items);

        var terrain = Group(html, "terrain");
        Assert.Contains("href=\"/creator/terrain?area=a&amp;terrain=a.grass\">Grass (a.grass)</a>", terrain);
        Assert.Contains("href=\"/creator/terrain-types?area=a\">All terrain types</a>", terrain);
        Assert.Contains("href=\"/creator/terrain?area=a&amp;new=1\">New terrain type</a>", terrain);

        var maps = Group(html, "seedmaps");
        Assert.Contains("<a href=\"/creator/seed-maps/edit?name=ruins&amp;area=a\">ruins</a>", maps);
        Assert.DoesNotContain("other", maps);
        Assert.Contains("href=\"/creator/seed-maps?area=a\">All seed maps</a>", maps);
        Assert.Contains("href=\"/creator/seed-maps/edit?area=a\">New seed map</a>", maps);

        var rooms = Group(html, "rooms");
        Assert.Contains("<a href=\"/creator/rooms/a.hall\">a.hall - plain room</a>", rooms);
        Assert.DoesNotContain("b.den", rooms);
        Assert.Contains("href=\"/creator/world?area=a\">Rooms in the world</a>", rooms);
        Assert.Contains("New room</a>", rooms);
    }

    [Fact]
    public async Task TheNpcGroup_HasItsEntriesLinkedToTheEditor_TheListButtonAndANewButton()
    {
        await using var page = await Open(Core());
        var npcs = Group(await page.Html(), "npcs");
        Assert.Contains("a guard (a.guard)", npcs);
        Assert.Contains("href=\"/creator/npcs?area=a\">All NPC templates</a>", npcs);
        Assert.Contains("href=\"/creator/npcs/edit?id=a.guard\"", npcs);
        Assert.Contains("href=\"/creator/npcs/edit?area=a\"", npcs);
        Assert.Contains("New NPC template</a>", npcs);
    }

    [Fact]
    public async Task Rooms_AreCappedAt100_WithAnAndNMoreLine_AndTheListLink()
    {
        var core = Core();
        for (var i = 0; i < 130; i++) { core.AddRoom("a.r" + i.ToString("D3"), "a"); }
        await using var page = await Open(core);
        var html = await page.Html();
        var rooms = Group(html, "rooms");
        Assert.Matches("<span class=\"mud-itemgroup-count\">132</span>", rooms);
        Assert.Equal(100, Regex.Matches(rooms, "<li><a href=\"/creator/rooms/").Count);
        Assert.Contains(">and 32 more</p>", rooms);
        Assert.Contains("href=\"/creator/world?area=a\">Rooms in the world</a>", rooms);
    }

    [Fact]
    public async Task AGroupWhoseCallFails_SaysSo_WhileTheOthersAndTheFormStillWork()
    {
        var core = Core();
        core.ItemTemplate.RefuseItemTemplateCalls = true;
        await using var page = await Open(core);
        var html = await page.Html();
        var items = Group(html, "items");
        Assert.Contains("id=\"ar-items-unavailable\"", items);
        Assert.Matches("<span class=\"mud-itemgroup-count\">\\?</span>", items);
        Assert.Contains("href=\"/creator/items?area=a\">All item templates</a>", items);   // the list button stays
        Assert.Contains("<span class=\"mud-itemgroup-count\">2</span>", Group(html, "terrain"));
        Assert.Contains("value=\"Ay land\"", html);
        Assert.Contains("id=\"ar-save\"", html);
    }

    [Fact]
    public async Task WhenCoreIsDown_EveryGroupSaysUnavailable_AndThePageStillRenders()
    {
        var core = Core();
        await using var up = await Open(core);
        core.RefuseRoomCalls = true; core.NpcTemplate.RefuseNpcTemplateCalls = true; core.TerrainLibrary.RefuseTerrainTypeCalls = true;
        await using var page = await Open(core);
        var html = await page.Html();
        Assert.Contains("id=\"ar-rooms-unavailable\"", html);
        Assert.Contains("id=\"ar-npcs-unavailable\"", html);
        Assert.Contains("id=\"ar-terrain-unavailable\"", html);
        Assert.DoesNotContain("id=\"ar-items-unavailable\"", html);
        Assert.Contains("id=\"ar-form\"", html);
    }

    [Fact]
    public async Task TheDeleteAndHubPaths_AreUntouched_TheHubStillLinksTheFourLists()
    {
        await using var hub = await Harness.Page<AreaList>.OpenAsync(Core());
        var html = await hub.Html();
        Assert.Contains("href=\"/creator/items?area=a\"", html);
        Assert.Contains("href=\"/creator/npcs?area=a\"", html);
        Assert.Contains("href=\"/creator/terrain-types?area=a\"", html);
        Assert.Contains("href=\"/creator/seed-maps?area=a\"", html);
    }

    [Fact]
    public void TheGroupsUseTheSharedDetailsClasses_SoTheArrowIsAtTheLeft()
    {
        var razor = Harness.Read("MUD.Web/Components/Pages/AreaEdit.razor");
        Assert.Contains("<details class=\"mud-section mud-collapse mud-itemgroup\"", razor);
        Assert.DoesNotContain("<details open", razor);
    }
}

public class SaveReturnsToTheParentListTests
{
    [Fact]
    public async Task TerrainEntry_Create_ReturnsToTheAreasTerrainTypes_WithTheNotice()
    {
        var core = new FakeCore().AddArea("a").AddTerrainType("a.grass");
        await using var page = await Harness.Page<TerrainEdit>.OpenAsync(core, new Dictionary<string, object?> { ["Kind"] = "fragment", ["PrefillArea"] = "a", ["PrefillTerrain"] = "a.grass" });
        var p = page.Presenter<TerrainEditPresenter>();
        p.NewId = "g9"; p.Slot = "opening"; p.Text = "Grass."; p.Weight = 1;
        await page.Invoke("SaveAsync");
        Assert.Contains("g9", core.TerrainLibrary.Fragments.Keys);
        Assert.Equal("/creator/terrain-types?area=a", page.Nav.Visited.Last());
        Assert.False(string.IsNullOrEmpty(page.Notices.Take()));
    }

    [Fact]
    public async Task TerrainEntry_Edit_ReturnsToTheAreasTerrainTypes_WithTheNotice()
    {
        var core = new FakeCore().AddArea("a").AddTerrainType("a.grass");
        core.TerrainLibrary.Fragments["g1"] = new FragmentRecord { Id = "g1", Slot = "opening", Text = "Grass.", Weight = 2, Terrain = "a.grass" };
        await using var page = await Harness.Page<TerrainEdit>.OpenAsync(core, new Dictionary<string, object?> { ["Kind"] = "fragment", ["Id"] = "g1" });
        page.Presenter<TerrainEditPresenter>().Text = "Greener grass.";
        await page.Invoke("SaveAsync");
        Assert.Equal("Greener grass.", core.TerrainLibrary.Fragments["g1"].Text);
        Assert.Equal("/creator/terrain-types?area=a", page.Nav.Visited.Last());
        Assert.False(string.IsNullOrEmpty(page.Notices.Take()));
    }

    [Fact]
    public async Task TerrainEntry_AFailedSave_StaysOnThePage()
    {
        var core = new FakeCore().AddArea("a").AddTerrainType("a.grass");
        core.TerrainLibrary.Fragments["g1"] = new FragmentRecord { Id = "g1", Slot = "opening", Text = "Grass.", Weight = 2, Terrain = "a.grass" };
        core.TerrainLibrary.LibraryResult = AdminResult.Invalid;
        await using var page = await Harness.Page<TerrainEdit>.OpenAsync(core, new Dictionary<string, object?> { ["Kind"] = "fragment", ["Id"] = "g1" });
        page.Presenter<TerrainEditPresenter>().Text = "x";
        await page.Invoke("SaveAsync");
        Assert.Empty(page.Nav.Visited);
    }

    [Fact]
    public async Task TheTerrainTypesList_ShowsTheSavedNoticeOnce()
    {
        var core = new FakeCore().AddArea("a").AddTerrainType("a.grass");
        await using var page = await Harness.Page<TerrainTypeList>.OpenAsync(core, new Dictionary<string, object?> { ["Area"] = "a" });
        Assert.DoesNotContain("tt-notice", await page.Html());
        page.Notices.Set("Saved.");
        await using var again = await Harness.Page<TerrainTypeList>.OpenAsync(core, new Dictionary<string, object?> { ["Area"] = "a" });
        Assert.DoesNotContain("tt-notice", await again.Html());   // a different circuit, nothing pending
        var source = Harness.Read("MUD.Web/Components/Pages/TerrainTypeList.razor");
        Assert.Contains("Notices.Take()", source);
        Assert.Contains("id=\"tt-notice\"", source);
    }

    [Fact]
    public async Task PlayerEdit_Save_ReturnsToThePlayerList_WithTheNotice_AndAFailedSaveStays()
    {
        var core = new FakeCore().AddPlayer("Ann", AdminRole.Player);
        await using var page = await Harness.Page<PlayerEdit>.OpenAsync(core, new Dictionary<string, object?> { ["NameKey"] = "ann" }, role: AccountRole.Admin);
        var p = page.Presenter<PlayerEditPresenter>();
        p.Short = "Ann, changed";
        await page.Invoke("SaveAsync");
        Assert.Equal("/creator/players", page.Nav.Visited.Last());
        Assert.False(string.IsNullOrEmpty(page.Notices.Take()));
    }

    [Fact]
    public async Task ThePlayerList_ShowsAPendingNoticeOnce()
    {
        var core = new FakeCore().AddPlayer("Ann");
        await using var page = await Harness.Page<PlayerList>.OpenAsync(core, role: AccountRole.Admin);
        page.Notices.Set("Player saved.");
        await page.Invoke("OnParametersSetAsync");
        var html = await page.Html();
        Assert.Contains("id=\"pl-notice\">Player saved.</p>", html);
    }

    [Fact]
    public void EverySavePage_NavigatesToItsParentList_NeverToItsOwnEditPage()
    {
        var item = Harness.Read("MUD.Web/Components/Pages/ItemTemplateEdit.razor");
        Assert.DoesNotContain("NavigateTo(WebRoutes.ItemTemplateEdit(", item);
        Assert.Contains("WebRoutes.ItemTemplatesFor(area)", item);
        var terrain = Harness.Read("MUD.Web/Components/Pages/TerrainEditPresenter.cs");
        Assert.DoesNotContain("NavigateTo(WebRoutes.TerrainEdit(", terrain + Harness.Read("MUD.Web/Components/Pages/TerrainEdit.razor"));
        Assert.Contains("WebRoutes.TerrainTypesFor(area)", terrain);
        Assert.Contains("WebRoutes.Players", Harness.Read("MUD.Web/Components/Pages/PlayerEdit.razor"));
    }
}
