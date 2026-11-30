using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The creator (new room) and room map presenters, ported from the Razor page models (WEB_BLAZOR.md 4.1).
public class CreatorPresenterTests
{
    private static (CreatorPresenter P, FakeRoomClient Core) Make(FakeRoomClient core, string token = "token-1", FakeAreaClient? areas = null) =>
        (new CreatorPresenter(new RoomCreationService(areas ?? new FakeAreaClient(), core), token), core);

    private static void Fill(CreatorPresenter p)
    {
        p.Form.Key = "new"; p.Form.Short = "a room"; p.Form.Long = "Long."; p.Form.Area = "t";
    }

    [Fact]
    public async Task Created_ReportsTheKey_AndSendsTheCircuitToken()
    {
        var (p, core) = Make(new FakeRoomClient(), "abc");
        Fill(p);
        Assert.Equal(CreatorOutcome.Created, await p.CreateAsync());
        Assert.Equal("t.new", p.CreatedKey);
        Assert.Equal("/creator/rooms/t.new", WebRoutes.RoomEdit(p.CreatedKey!));
        Assert.Equal(new[] { "abc" }, core.RoomTokens.Distinct());
    }

    [Fact]
    public async Task Areas_AreTheAreaRecords_Sorted()
    {
        // The dropdown is fed by the area records, not derived from rooms: an area with no rooms is offered, a room area with no record is not.
        var areas = new FakeAreaClient().AddArea("b", "Bee").AddArea("a", "Ay").AddArea("empty", "Nothing here yet");
        var core = new FakeRoomClient();
        core.Rooms["z.one"] = new RoomDetail { Key = "z.one", Area = "z" };
        var (p, _) = Make(core, areas: areas);
        await p.LoadAreasAsync();
        Assert.Equal(new[] { "a", "b", "empty" }, p.Areas.Select(a => a.Id));
    }

    [Fact]
    public async Task Areas_CoreUnavailable_StillWorksWithNoSuggestions()
    {
        var (p, _) = Make(new FakeRoomClient(), areas: new FakeAreaClient { Unavailable = true });
        await p.LoadAreasAsync();
        Assert.Empty(p.Areas);
    }

    [Fact]
    public async Task KeyExists_ShowsFixedError()
    {
        var (p, _) = Make(new FakeRoomClient { RoomEditResult = AdminResult.AlreadyExists });
        Fill(p);
        Assert.Equal(CreatorOutcome.Failed, await p.CreateAsync());
        Assert.Equal(Messages.RoomKeyExists, p.Error);
    }

    [Fact]
    public async Task CoreUnavailable_ShowsFixedError()
    {
        var (p, _) = Make(new FakeRoomClient { Unavailable = true });
        Fill(p);
        await p.CreateAsync();
        Assert.Equal(Messages.Unavailable, p.Error);
    }

    [Fact]
    public async Task RefusedSession_ShowsForbidden()
    {
        var (p, _) = Make(new FakeRoomClient { RefuseRoomCalls = true });
        Fill(p);
        await p.CreateAsync();
        Assert.Equal(Messages.RoomCreateForbidden, p.Error);
    }

    [Fact]
    public async Task Failed_ShowsTheFixedFailureMessage()
    {
        var (p, _) = Make(new FakeRoomClient { RoomEditResult = AdminResult.Failed });
        Fill(p);
        await p.CreateAsync();
        Assert.Equal(Messages.RoomCreateFailed, p.Error);
    }

    [Fact]
    public async Task CoreFieldErrors_AreAttachedToTheirFields_AndInputIsKept()
    {
        var core = new FakeRoomClient { RoomEditResult = AdminResult.Invalid };
        core.RoomEditErrors.Add(new FieldError { Field = "Short", Message = "Short is too long." });
        core.RoomEditErrors.Add(new FieldError { Field = "Exits[1].To", Message = "Bad target." });
        core.RoomEditErrors.Add(new FieldError { Field = "Whatever", Message = "Summary only." });
        var (p, _) = Make(core);
        Fill(p);
        await p.CreateAsync();
        Assert.Equal(new[] { "Short is too long." }, p.ErrorsFor("Short"));
        Assert.Equal(new[] { "Bad target." }, p.ErrorsFor("Exits[1].To"));
        Assert.Equal(new[] { "Summary only." }, p.ErrorsFor(string.Empty));
        Assert.Equal("a room", p.Form.Short);
    }

    [Fact]
    public async Task FormAnnotations_AreCheckedBeforeCoreIsAsked()
    {
        var (p, core) = Make(new FakeRoomClient());
        p.Form.Key = "Bad Key"; p.Form.Short = "s"; p.Form.Long = "l"; p.Form.Area = "t";
        Assert.Equal(CreatorOutcome.Failed, await p.CreateAsync());
        Assert.NotEmpty(p.ErrorsFor("Key"));
        Assert.Empty(core.RoomCreates);

        // As with MVC model validation, the cross-field rules (IValidatableObject) run once the property rules pass.
        p.Form.Key = "ok";
        p.Form.Exits[0].Dir = "north"; // target missing
        Assert.Equal(CreatorOutcome.Failed, await p.CreateAsync());
        Assert.Empty(p.ErrorsFor("Key"));
        Assert.NotEmpty(p.ErrorsFor("Exits[0].To"));
        Assert.Empty(core.RoomCreates);
    }

    [Fact]
    public void TheForm_StartsWithFourEmptyExitRows()
    {
        var (p, _) = Make(new FakeRoomClient());
        Assert.Equal(RoomForm.ExitRows, p.Form.Exits.Count);
        Assert.All(p.Form.Exits, e => Assert.True(e.IsEmpty));
        Assert.Null(p.Form.X); // blank is unplaced, never 0
    }
}

public class CreatorMapPresenterTests
{
    private static FakeRoomClient Core(params RoomRecord[] rooms)
    {
        var core = new FakeRoomClient();
        foreach (var r in rooms) { core.AddRoom(r.Key, r.Area ?? string.Empty, r.X, r.Y, r.Z); }
        return core;
    }

    private static RoomRecord R(string key, string area, int? x, int? y, int? z) =>
        new(key, area, "s " + key, x, y, z, Array.Empty<RoomExitRecord>());

    [Fact]
    public async Task DefaultsToFirstAreaAndLevelZero()
    {
        var core = Core(R("b.x", "b", 0, 0, 0), R("a.x", "a", 0, 0, 0), R("a.y", "a", 0, 0, 2));
        var p = new CreatorMapPresenter(new FakeAreaClient(), core, new FakeTerrainLibraryClient(), "abc");
        Assert.Equal(MapOutcome.Ok, await p.LoadAsync(null, null));
        Assert.Equal(new[] { "abc" }, core.RoomTokens);
        Assert.Equal(new[] { "a", "b" }, p.Areas);
        Assert.Equal("a", p.Area);
        Assert.Equal(0, p.Z);
        Assert.Equal(new[] { 0, 2 }, p.Levels);
        Assert.Equal(new[] { "a.x" }, p.Map!.Rects.Select(r => r.Key));
    }

    [Fact]
    public async Task TheLevelSelector_ShowsTheChosenLevel()
    {
        var p = new CreatorMapPresenter(new FakeAreaClient(), Core(R("a.x", "a", 0, 0, 0), R("a.y", "a", 0, 0, 2)), new FakeTerrainLibraryClient(), "t");
        await p.LoadAsync("a", 2);
        Assert.Equal(2, p.Z);
        Assert.Equal(new[] { "a.y" }, p.Map!.Rects.Select(r => r.Key));
    }

    [Fact]
    public async Task UnknownAreaFallsBackToFirst()
    {
        var p = new CreatorMapPresenter(new FakeAreaClient(), Core(R("a.x", "a", 0, 0, 0)), new FakeTerrainLibraryClient(), "t");
        await p.LoadAsync("nope", 0);
        Assert.Equal("a", p.Area);
    }

    [Fact]
    public async Task NoRooms_RendersNothing()
    {
        var p = new CreatorMapPresenter(new FakeAreaClient(), Core(), new FakeTerrainLibraryClient(), "t");
        Assert.Equal(MapOutcome.Ok, await p.LoadAsync(null, null));
        Assert.Empty(p.Areas);
        Assert.Null(p.Map);
        Assert.Null(p.Error);
    }

    [Fact]
    public async Task UnplacedRoom_IsListedAsUnplaced_NotDrawnAtZero()
    {
        var p = new CreatorMapPresenter(new FakeAreaClient(), Core(R("a.x", "a", 0, 0, 0), R("a.u", "a", null, null, null)), new FakeTerrainLibraryClient(), "t");
        await p.LoadAsync(null, null);
        Assert.Equal(new[] { "a.x" }, p.Map!.Rects.Select(r => r.Key));
        Assert.Equal(new[] { "a.u" }, p.Map.Unplaced.Select(u => u.Key));
    }

    [Fact]
    public async Task WhenCoreIsUnavailable_ShowsAFixedMessage_AndNoMap()
    {
        var p = new CreatorMapPresenter(new FakeAreaClient(), new FakeRoomClient { Unavailable = true }, new FakeTerrainLibraryClient(), "t");
        Assert.Equal(MapOutcome.Unavailable, await p.LoadAsync(null, null));
        Assert.Equal(Messages.Unavailable, p.Error);
        Assert.Null(p.Map);
    }

    [Fact]
    public async Task WhenCoreRefusesTheSession_IsDenied()
    {
        var p = new CreatorMapPresenter(new FakeAreaClient(), new FakeRoomClient { RefuseRoomCalls = true }, new FakeTerrainLibraryClient(), "t");
        Assert.Equal(MapOutcome.Denied, await p.LoadAsync(null, null));
    }

    [Fact]
    public void RoomLinks_PointAtTheBlazorEditPage()
    {
        Assert.Equal("/creator/rooms/castle.hall", WebRoutes.RoomEdit("castle.hall"));
        Assert.Equal("/creator/world?area=a%20b&z=2", WebRoutes.WorldFor("a b", 2));
    }

    private static (FakeRoomClient Rooms, FakeTerrainLibraryClient Terrain) Coloured()
    {
        var rooms = new FakeRoomClient().AddRoom("a.plain", "a", 0, 0, 0).AddRoom("a.g1", "a", 1, 0, 0).AddRoom("a.g2", "a", 2, 0, 0);
        rooms.Rooms["a.g1"].Gen = new RoomGen { Map = "a", Terrain = "forest" };
        rooms.Rooms["a.g2"].Gen = new RoomGen { Map = "a", Terrain = "swamp" };
        var terrain = new FakeTerrainLibraryClient();
        terrain.TerrainColors.Add(new TerrainColor { Map = "a", Terrain = "forest", Color = "#228B22" });
        return (rooms, terrain);
    }

    private static string Fill(CreatorMapPresenter p, string key) => p.FillFor(p.Map!.Rects.Single(r => r.Key == key));

    [Fact]
    public async Task GeneratedRoom_TakesTheLegendColourOfItsTerrain_AndUnknownTerrainGetsTheNeutralFallback_AndPlainRoomsKeepTheirFill()
    {
        var (rooms, terrain) = Coloured();
        var p = new CreatorMapPresenter(new FakeAreaClient(), rooms, terrain, "t");
        await p.LoadAsync("a", 0);
        Assert.Equal("#228B22", Fill(p, "a.g1"));
        Assert.Equal(CreatorMapPresenter.GeneratedFallbackFill, Fill(p, "a.g2"));
        Assert.Equal(CreatorMapPresenter.PlainFill, Fill(p, "a.plain"));
    }

    [Fact]
    public async Task ColourOfAnotherMapIsNotUsed()
    {
        var (rooms, terrain) = Coloured();
        terrain.TerrainColors.Clear();
        terrain.TerrainColors.Add(new TerrainColor { Map = "other", Terrain = "forest", Color = "#228B22" });
        var p = new CreatorMapPresenter(new FakeAreaClient(), rooms, terrain, "t");
        await p.LoadAsync("a", 0);
        Assert.Equal(CreatorMapPresenter.GeneratedFallbackFill, Fill(p, "a.g1"));
    }

    [Fact]
    public async Task BadColourText_IsIgnored()
    {
        var (rooms, terrain) = Coloured();
        terrain.TerrainColors.Clear();
        terrain.TerrainColors.Add(new TerrainColor { Map = "a", Terrain = "forest", Color = "red\" onload=\"x" });
        var p = new CreatorMapPresenter(new FakeAreaClient(), rooms, terrain, "t");
        await p.LoadAsync("a", 0);
        Assert.Equal(CreatorMapPresenter.GeneratedFallbackFill, Fill(p, "a.g1"));
    }

    [Fact]
    public async Task WhenColoursAreUnavailable_TheMapStillRenders_WithFallbacks()
    {
        var (rooms, terrain) = Coloured();
        terrain.ColorsUnavailable = true;
        var p = new CreatorMapPresenter(new FakeAreaClient(), rooms, terrain, "t");
        await p.LoadAsync("a", 0);
        Assert.Null(p.Error);
        Assert.Equal(CreatorMapPresenter.GeneratedFallbackFill, Fill(p, "a.g1"));
    }

    [Fact]
    public async Task WithoutGeneratedRooms_ColoursAreNotRequested()
    {
        var rooms = new FakeRoomClient().AddRoom("a.plain", "a", 0, 0, 0);
        var terrain = new FakeTerrainLibraryClient();
        var p = new CreatorMapPresenter(new FakeAreaClient(), rooms, terrain, "t");
        await p.LoadAsync("a", 0);
        Assert.Equal(0, terrain.ColorCalls);
        Assert.Equal(CreatorMapPresenter.PlainFill, Fill(p, "a.plain"));
    }
}
