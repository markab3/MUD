using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Line ends on the rendered room map, and level switching (see MapArrowTests.cs for the arrow layout).
public class MapLineEndRenderTests
{
    private sealed class NoJs : Microsoft.JSInterop.IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new Microsoft.JSInterop.JSDisconnectedException("test");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new Microsoft.JSInterop.JSDisconnectedException("test");
    }

    private static async Task<string> Render(RoomMap map, bool busy)
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, new AssetVersions(new Microsoft.Extensions.FileProviders.NullFileProvider()));
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<Microsoft.JSInterop.IJSRuntime>(services, new NoJs());
        await using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        await using var renderer = new Microsoft.AspNetCore.Components.Web.HtmlRenderer(provider, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<MUD.Web.Components.Shared.RoomMap>(Microsoft.AspNetCore.Components.ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Map"] = map, ["Busy"] = busy, ["FillFor"] = (Func<MapRect, string>)(_ => "#eee"),
            }));
            return root.ToHtmlString();
        });
    }

    private static RoomRecord Room(string key, int x, int y, params (string, string)[] exits) =>
        new(key, "a", "short " + key, x, y, 0, exits.Select(e => new RoomExitRecord(e.Item1, e.Item2)).ToList());

    [Fact]
    public async Task EachLineEnd_IsAFocusableButton_WithAnAriaLabel_AndTheArrowsAreSvgPathsNotText()
    {
        var map = new RoomMapLayout().Build(new[] { Room("a.study", 0, 1, ("south", "a.hall")), Room("a.hall", 0, 0, ("north", "a.study")), Room("a.far", 5, 5) }, "a", 0);
        var html = await Render(map, false);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "class=\"mud-lineend\"").Count);
        Assert.Contains("role=\"button\" tabindex=\"0\"", html);
        Assert.Contains("aria-label=\"Remove exit south from short a.study to short a.hall\"", html);
        Assert.Contains("aria-label=\"Remove exit north from short a.hall to short a.study\"", html);
        Assert.Contains("markerWidth=\"8\" markerHeight=\"8\"", html);
        var arrowTags = System.Text.RegularExpressions.Regex.Matches(html, "class=\"mud-arrow [^\"]*\"").Count;
        Assert.Equal(map.Arrows.Count, arrowTags);
        Assert.Equal(map.Arrows.Count, System.Text.RegularExpressions.Regex.Matches(html, "<path d=\"" + System.Text.RegularExpressions.Regex.Escape(RoomMapLayout.ArrowPath) + "\"").Count);
    }

    [Fact]
    public async Task WhileBusy_ZonesAndArrowsAreDisabled()
    {
        var map = new RoomMapLayout().Build(new[] { Room("a.o", 0, 0, ("east", "a.e")), Room("a.e", 1, 0) }, "a", 0);
        var idle = await Render(map, false);
        var busy = await Render(map, true);
        Assert.DoesNotContain("mud-busy", idle);
        Assert.Contains("class=\"mud-lineend mud-busy\"", busy);
        Assert.Contains("aria-disabled=\"true\"", busy);
        Assert.DoesNotContain("tabindex=\"0\" aria-label=\"Remove", busy);
        Assert.Equal(map.Arrows.Count, System.Text.RegularExpressions.Regex.Matches(busy, "class=\"mud-arrow [^\"]*mud-busy[^\"]*\"").Count);
    }

    [Fact]
    public async Task MismatchLine_RendersNoZones()
    {
        var map = new RoomMapLayout().Build(new[] { Room("a.o", 0, 0, ("north", "a.e")), Room("a.e", 1, 0) }, "a", 0);
        Assert.DoesNotContain("mud-lineend", await Render(map, false));
    }

    [Fact]
    public async Task LinkArrow_IsAButton_AndCreateArrow_IsALink()
    {
        var map = new RoomMapLayout().Build(new[] { Room("a.o", 0, 0), Room("a.e", 1, 0) }, "a", 0);
        var html = await Render(map, false);
        Assert.Contains("aria-label=\"Link east to short a.e\"", html);
        Assert.Contains("aria-label=\"Add room north of short a.o\"", html);
        Assert.Matches("<a class=\"mud-arrow mud-arrow-gray\"[^>]*href=\"/creator\\?area=a&amp;x=0&amp;y=1&amp;z=0\"", html);
    }
}

public class MapLevelPresenterTests
{
    [Fact]
    public async Task ALevelReachedByAnArrow_IsInTheDropdown_EvenWithNoRooms_AndShowsTheGhost()
    {
        var core = new FakeCore().AddRoom("a.o", "a", 3, 4, 0);
        var p = new CreatorMapPresenter(core.Area, core.Room, core.TerrainLibrary, "t");
        await p.LoadAsync("a", 1, default, 3, 4);
        Assert.Equal(new[] { 0, 1 }, p.Levels);
        Assert.Equal(1, p.Z);
        Assert.Empty(p.Map!.Rects);
        Assert.Equal("/creator?area=a&x=3&y=4&z=1", p.Map.Ghost!.CreateHref);
    }

    [Fact]
    public async Task ALevelThatHasARoomThere_HasNoGhost_AndNoDuplicateLevel()
    {
        var core = new FakeCore().AddRoom("a.o", "a", 3, 4, 0).AddRoom("a.p", "a", 3, 4, 1);
        var p = new CreatorMapPresenter(core.Area, core.Room, core.TerrainLibrary, "t");
        await p.LoadAsync("a", 1, default, 3, 4);
        Assert.Equal(new[] { 0, 1 }, p.Levels);
        Assert.Null(p.Map!.Ghost);
    }

    [Fact]
    public async Task WithoutAnOrigin_TheLevelListIsAsBefore_AndThereIsNoGhost()
    {
        var core = new FakeCore().AddRoom("a.o", "a", 3, 4, 0);
        var p = new CreatorMapPresenter(core.Area, core.Room, core.TerrainLibrary, "t");
        await p.LoadAsync("a", 1);
        Assert.Equal(new[] { 0 }, p.Levels);
        Assert.Null(p.Map!.Ghost);
    }

    [Fact]
    public async Task SwitchingToTheLevelOfAnotherAreaFromABlackUpArrow_LoadsThatAreaAndLevel()
    {
        var core = new FakeCore().AddRoom("a.o", "a", 0, 0, 0, ("up", "b.roof")).AddRoom("b.roof", "b", 7, 7, 5);
        var first = new CreatorMapPresenter(core.Area, core.Room, core.TerrainLibrary, "t");
        await first.LoadAsync("a", 0);
        var href = first.Map!.Arrows.Single(a => a.RoomKey == "a.o" && a.Direction == "up").Href!;
        Assert.Equal("/creator/world?area=b&z=5&gx=0&gy=0", href);
        var second = new CreatorMapPresenter(core.Area, core.Room, core.TerrainLibrary, "t");
        await second.LoadAsync("b", 5, default, 0, 0);
        Assert.Equal("b", second.Area);
        Assert.Equal(new[] { "b.roof" }, second.Map!.Rects.Select(r => r.Key));
        Assert.NotNull(second.Map.Ghost); // b.roof is at 7,7 and nothing at 0,0
    }

    [Fact]
    public async Task ClickingAnArrowNeverWrites()
    {
        var core = new FakeCore().AddRoom("a.o", "a", 0, 0, 0);
        var p = new CreatorMapPresenter(core.Area, core.Room, core.TerrainLibrary, "t");
        await p.LoadAsync("a", 1, default, 0, 0);
        Assert.Empty(core.Room.RoomCreates);
        Assert.Empty(core.Room.RoomUpdates);
    }
}
