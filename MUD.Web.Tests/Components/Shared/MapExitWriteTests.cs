using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Create room prefill and the exit writes from the map's expansion arrows (see MapArrowTests.cs for the arrow layout).
public class CreateRoomPrefillTests
{
    private static CreatorPresenter Make(FakeCore core, string token = "t") => new(new RoomCreationService(core.Area, core.Room), token);

    private static FakeCore CoreWithArea() => new FakeCore().AddArea("tower", "Tower");

    [Fact]
    public async Task Prefill_SetsAreaAndCoordinates_AndNothingElse()
    {
        var p = Make(CoreWithArea());
        await p.LoadAreasAsync();
        p.Prefill("tower", 4, -1, 2);
        Assert.Equal("tower", p.Form.Area);
        Assert.Equal((4, -1, 2), (p.Form.X!.Value, p.Form.Y!.Value, p.Form.Z!.Value));
        Assert.Equal("tower.", p.KeyPrefix);
        Assert.Null(p.Form.Key);
        Assert.Null(p.Form.Short);
        Assert.All(p.Form.Exits, e => Assert.True(e.IsEmpty)); // no exit is prefilled, nothing is linked back
    }

    [Fact]
    public async Task Prefill_IgnoresAnUnknownArea_AndLeavesAbsentCoordinatesBlank()
    {
        var p = Make(CoreWithArea());
        await p.LoadAreasAsync();
        p.Prefill("nope", null, 3, null);
        Assert.Null(p.Form.Area);
        Assert.Null(p.Form.X);
        Assert.Equal(3, p.Form.Y);
        Assert.Null(p.Form.Z);
    }

    [Fact]
    public async Task Prefill_WritesNothingToCore()
    {
        var core = CoreWithArea();
        var p = Make(core);
        await p.LoadAreasAsync();
        p.Prefill("tower", 1, 1, 0);
        Assert.Empty(core.Room.RoomCreates);
        Assert.Empty(core.Room.RoomUpdates);
    }

    [Fact]
    public void CreatorPage_ReadsTheQueryString()
    {
        var src = File.ReadAllText(Path.Combine(FindRoot(), "MUD.Web/Components/Pages/Creator.razor"));
        foreach (var name in new[] { "area", "x", "y", "z" }) { Assert.Contains($"SupplyParameterFromQuery(Name = \"{name}\")", src); }
        Assert.Contains("presenter.Prefill(Area, X, Y, Z)", src);
        Assert.Contains("Navigation.NavigateTo(_presenter.MapAfterCreate())", src);
        Assert.DoesNotContain("WebRoutes.RoomEdit(_presenter.CreatedKey", src);
    }

    private static string FindRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "MUD.sln")) && !Directory.Exists(Path.Combine(dir, "specs"))) { dir = Path.GetDirectoryName(dir); }
        return dir ?? throw new InvalidOperationException("repo root not found");
    }

    private static async Task<CreatorPresenter> Created(int? x, int? y, int? z)
    {
        var p = Make(CoreWithArea());
        await p.LoadAreasAsync();
        p.Form.Area = "tower"; p.Form.Key = "hall"; p.Form.Short = "Hall"; p.Form.Long = "Long.";
        p.Form.X = x; p.Form.Y = y; p.Form.Z = z;
        Assert.Equal(CreatorOutcome.Created, await p.CreateAsync());
        return p;
    }

    [Fact]
    public async Task AfterCreate_RedirectsToTheMapOfItsAreaAndLevel_CentredOnTheNewRoom()
    {
        var p = await Created(2, 3, 4);
        Assert.Equal("/creator/world?area=tower&z=4&center=tower.hall&created=1", p.MapAfterCreate());
    }

    [Fact]
    public async Task AfterCreate_PlacedWithoutZ_UsesLevelZero()
    {
        var p = await Created(2, 3, null);
        Assert.Equal("/creator/world?area=tower&z=0&center=tower.hall&created=1", p.MapAfterCreate());
    }

    [Fact]
    public async Task AfterCreate_UnplacedRoom_GoesToTheMapOfItsAreaWithoutALevel()
    {
        var p = await Created(null, null, null);
        Assert.Equal("/creator/world?area=tower&center=tower.hall&created=1", p.MapAfterCreate());
        var p2 = await Created(5, null, 2); // X without Y is not on the grid either
        Assert.DoesNotContain("z=", p2.MapAfterCreate());
    }

    [Fact]
    public void MapPage_ShowsTheCreatedNotice_WithAnEditLink_AndSaysWhenUnplaced()
    {
        var src = File.ReadAllText(Path.Combine(FindRoot(), "MUD.Web/Components/Pages/CreatorMap.razor"));
        Assert.Contains("Created @Center.", src);
        Assert.Contains("WebRoutes.RoomEdit(Center)", src);
        Assert.Contains("Edit room", src);
        Assert.Contains("not on the grid", src);
        Assert.Contains("SupplyParameterFromQuery(Name = \"center\")", src);
    }
}

public class MapExitWriteTests
{
    private static FakeCore Core() => new FakeCore()
        .AddRoom("a.o", "a", 0, 0, 0, ("north", "a.n"))
        .AddRoom("a.n", "a", 0, 1, 0, ("south", "a.o"))
        .AddRoom("a.e", "a", 1, 0, 0);

    private static CreatorMapPresenter Make(FakeCore core) => new(core.Area, core.Room, core.TerrainLibrary, "tok");
    private static MapExitAction Add(string owner = "a.o", string dir = "east", string to = "a.e") => new(false, owner, dir, to, "x");
    private static MapExitAction Remove(string owner = "a.o", string dir = "north", string to = "a.n") => new(true, owner, dir, to, "x");

    [Fact]
    public async Task Add_AddsExactlyOneExit_FromTheOwner_ThroughUpdateRoom_AndNeverTheReverse()
    {
        var core = Core();
        Assert.True(await Make(core).ApplyAsync(Add()));
        var sent = Assert.Single(core.Room.RoomUpdates);
        Assert.Equal("a.o", sent.Key);
        Assert.Equal(new[] { ("north", "a.n"), ("east", "a.e") }, sent.Exits.Select(e => (e.Name, e.To)));
        Assert.Empty(core.Room.RoomCreates);
        Assert.Empty(core.Room.Rooms["a.e"].Exits); // the room at the other end is not touched
        Assert.Equal(("south", "a.o"), Assert.Single(core.Room.Rooms["a.n"].Exits.Select(e => (e.Name, e.To))));
    }

    [Fact]
    public async Task Remove_RemovesExactlyOneExit_FromTheOwner_AndTouchesNoOtherRoom()
    {
        var core = Core();
        Assert.True(await Make(core).ApplyAsync(Remove()));
        var sent = Assert.Single(core.Room.RoomUpdates);
        Assert.Equal("a.o", sent.Key);
        Assert.Empty(sent.Exits);
        Assert.Empty(core.Room.Rooms["a.o"].Exits);
        Assert.Equal(("south", "a.o"), Assert.Single(core.Room.Rooms["a.n"].Exits.Select(e => (e.Name, e.To)))); // keeps its way back
    }

    [Fact]
    public async Task Remove_MatchesOnNameAndTarget_SoASecondExitToTheSameRoomStays()
    {
        var core = new FakeCore().AddRoom("a.o", "a", 0, 0, 0, ("north", "a.n"), ("door", "a.n"), ("east", "a.e")).AddRoom("a.n", "a", 0, 1, 0).AddRoom("a.e", "a", 1, 0, 0);
        Assert.True(await Make(core).ApplyAsync(Remove()));
        Assert.Equal(new[] { ("door", "a.n"), ("east", "a.e") }, core.Room.Rooms["a.o"].Exits.Select(e => (e.Name, e.To)));
    }

    [Fact]
    public async Task Remove_AShortStoredName_IsMatchedAsStored()
    {
        var core = new FakeCore().AddRoom("a.o", "a", 0, 0, 0, ("n", "a.n")).AddRoom("a.n", "a", 0, 1, 0);
        Assert.True(await Make(core).ApplyAsync(Remove(dir: "n")));
        Assert.Empty(core.Room.Rooms["a.o"].Exits);
    }

    [Fact]
    public async Task Ok_SendsTheWholeForm_SoCoreDiffsOnlyTheExit()
    {
        foreach (var action in new[] { Add(), Remove() })
        {
            var core = Core();
            core.Room.Rooms["a.o"].ShortDescription = "Hall";
            core.Room.Rooms["a.o"].LongDescription = "A hall.";
            core.Room.Rooms["a.o"].Features.Add(new RoomFeature { Short = "lamp", Long = "A lamp." });
            Assert.True(await Make(core).ApplyAsync(action));
            var sent = core.Room.RoomUpdates.Single();
            Assert.Equal("Hall", sent.ShortDescription);
            Assert.Equal("A hall.", sent.LongDescription);
            Assert.Equal("a", sent.Area);
            Assert.Equal((0, 0, 0), (sent.X, sent.Y, sent.Z));
            Assert.True(sent.FeaturesPresent);
            Assert.Equal("lamp", Assert.Single(sent.Features).Short);
        }
    }

    [Fact]
    public async Task Add_WritesTheFullWordDirectionName_EvenForAShortName()
    {
        var core = Core();
        await Make(core).ApplyAsync(Add(dir: "e"));
        Assert.Equal("east", core.Room.RoomUpdates.Single().Exits.Last().Name);
    }

    [Fact]
    public async Task Ok_UsesTheFreshRoom_NotTheMap_AndTheCircuitToken()
    {
        var core = Core();
        core.Room.Rooms["a.o"].ShortDescription = "Changed since the map was drawn";
        await Make(core).ApplyAsync(Add());
        Assert.Equal("Changed since the map was drawn", core.Room.RoomUpdates.Single().ShortDescription);
        Assert.All(core.Room.RoomTokens, t => Assert.Equal("tok", t));
        Assert.NotEmpty(core.Room.RoomTokens);
    }

    [Fact]
    public async Task Ok_SetsTheFixedNotice_ForAddAndRemove()
    {
        var p = Make(Core());
        Assert.True(await p.ApplyAsync(Remove()));
        Assert.Equal("Removed exit north from a.o to a.n", p.WireNotice);
        Assert.Null(p.WireError);
        Assert.True(await p.ApplyAsync(Add()));
        Assert.Equal("Added exit east from a.o to a.e", p.WireNotice);
    }

    [Fact]
    public async Task Remove_TheExitChangedMeanwhile_IsRefusedWithoutWriting()
    {
        var core = Core();
        core.Room.Rooms["a.o"].Exits.Clear(); // somebody removed it already
        var p = Make(core);
        Assert.False(await p.ApplyAsync(Remove()));
        Assert.Equal(Messages.MapExitChanged, p.WireError);
        Assert.Empty(core.Room.RoomUpdates);
    }

    [Fact]
    public async Task Remove_TheExitNowPointsElsewhere_IsRefusedWithoutWriting()
    {
        var core = Core();
        core.Room.Rooms["a.o"].Exits[0].To = "a.e";
        var p = Make(core);
        Assert.False(await p.ApplyAsync(Remove()));
        Assert.Equal(Messages.MapExitChanged, p.WireError);
        Assert.Empty(core.Room.RoomUpdates);
    }

    [Fact]
    public async Task Add_TheDirectionIsNoLongerFree_IsRefusedWithoutOverwriting_EvenUnderAShortAlias()
    {
        var core = Core();
        core.AddRoom("a.o", "a", 0, 0, 0, ("north", "a.n"), ("e", "a.other"));
        var p = Make(core);
        Assert.False(await p.ApplyAsync(Add()));
        Assert.Equal(Messages.MapDirectionTaken, p.WireError);
        Assert.Empty(core.Room.RoomUpdates);
        Assert.Equal(new[] { ("north", "a.n"), ("e", "a.other") }, core.Room.Rooms["a.o"].Exits.Select(e => (e.Name, e.To)));
    }

    [Fact]
    public async Task TheRoomIsGone_IsRefusedWithoutWriting()
    {
        var core = Core();
        core.Room.Rooms.Remove("a.o");
        var p = Make(core);
        Assert.False(await p.ApplyAsync(Add()));
        Assert.Equal(Messages.MapExitChanged, p.WireError);
        Assert.False(await p.ApplyAsync(Remove()));
        Assert.Empty(core.Room.RoomUpdates);
    }

    [Theory]
    [InlineData(AdminResult.Refused)]
    [InlineData(AdminResult.NotFound)]
    [InlineData(AdminResult.NoChange)]
    public async Task CoreAnswers_RefusedNotFoundNoChange_ShowTheChangedMessage(AdminResult result)
    {
        foreach (var action in new[] { Add(), Remove() })
        {
            var core = Core();
            core.Room.RoomEditResult = result;
            var p = Make(core);
            Assert.False(await p.ApplyAsync(action));
            Assert.Equal(Messages.MapExitChanged, p.WireError);
        }
    }

    [Fact]
    public async Task CoreInvalid_ShowsAFixedMessage_NotCoresText()
    {
        var core = Core();
        core.Room.RoomEditResult = AdminResult.Invalid;
        core.Room.RoomEditErrors.Add(new FieldError { Field = "Exits[1].To", Message = "secret detail <b>" });
        var p = Make(core);
        Assert.False(await p.ApplyAsync(Add()));
        Assert.Equal(Messages.MapExitInvalid, p.WireError);
        Assert.DoesNotContain("secret", p.WireError);
    }

    [Fact]
    public async Task Unavailable_ShowsTheFixedMessage()
    {
        var core = Core();
        core.Unavailable = true;
        var p = Make(core);
        Assert.False(await p.ApplyAsync(Remove()));
        Assert.Equal(Messages.Unavailable, p.WireError);
    }

    [Fact]
    public async Task RoleRefused_Exception_ShowsTheForbiddenMessage()
    {
        var core = Core();
        core.RefuseRoomCalls = true;
        var p = Make(core);
        Assert.False(await p.ApplyAsync(Remove()));
        Assert.Equal(Messages.RoomForbidden, p.WireError);
        Assert.Empty(core.Room.RoomUpdates);
    }

    [Fact]
    public async Task RoleRefused_Reply_ShowsTheForbiddenMessage()
    {
        var core = Core();
        core.Room.RoomEditResult = AdminResult.Forbidden;
        var p = Make(core);
        Assert.False(await p.ApplyAsync(Add()));
        Assert.Equal(Messages.RoomForbidden, p.WireError);
    }

    [Fact]
    public async Task AuditFailed_AndAnyOtherAnswer_ShowTheirFixedMessages()
    {
        var core = Core();
        core.Room.RoomEditResult = AdminResult.AuditFailed;
        var p = Make(core);
        Assert.False(await p.ApplyAsync(Add()));
        Assert.Equal(Messages.RoomAuditFailed, p.WireError);
        core.Room.RoomEditResult = AdminResult.AlreadyExists;
        Assert.False(await p.ApplyAsync(Add()));
        Assert.Equal(Messages.RoomSaveFailed, p.WireError);
    }

    [Fact]
    public async Task BadInput_NotACompassDirectionToAdd_OrNoTarget_IsRefusedBeforeCallingCore()
    {
        var core = Core();
        var p = Make(core);
        Assert.False(await p.ApplyAsync(Add(dir: "up")));
        Assert.False(await p.ApplyAsync(Add(to: " ")));
        Assert.Equal(Messages.MapExitChanged, p.WireError);
        Assert.Empty(core.Room.RoomTokens);
    }

    [Fact]
    public async Task TheStudyAndHallExample_EndsToggleTheLine_ThroughTheRealLayoutActions()
    {
        var core = new FakeCore().AddRoom("a.study", "a", 0, 1, 0, ("south", "a.hall")).AddRoom("a.hall", "a", 0, 0, 0, ("north", "a.study"));
        var first = Make(core);
        await first.LoadAsync("a", 0);
        var atStudy = first.Map!.Lines.Single().Ends.Single(e => e.Action.TargetKey == "a.study").Action; // the end at the study
        Assert.Equal(("a.hall", "north", "a.study", true), (atStudy.OwnerKey, atStudy.Direction, atStudy.TargetKey, atStudy.Remove));
        Assert.True(await Make(core).ApplyAsync(atStudy));
        Assert.Empty(core.Room.Rooms["a.hall"].Exits);
        Assert.Single(core.Room.Rooms["a.study"].Exits);

        var second = Make(core);
        await second.LoadAsync("a", 0);
        var line = second.Map!.Lines.Single();
        Assert.False(line.ArrowStart); // arrowhead only at the hall end now
        var plain = line.Ends.Select(e => e.Action).Single(a => !a.Remove);
        Assert.Equal(("a.hall", "north", "a.study"), (plain.OwnerKey, plain.Direction, plain.TargetKey));
        Assert.True(await Make(core).ApplyAsync(plain)); // restores hall -> study
        var third = Make(core);
        await third.LoadAsync("a", 0);
        Assert.True(third.Map!.Lines.Single().ArrowStart && third.Map.Lines.Single().ArrowEnd);

        // Both removed: the line is gone and the gray arrows are back on both rooms.
        foreach (var e in third.Map.Lines.Single().Ends.Select(e => e.Action).ToList()) { Assert.True(await Make(core).ApplyAsync(e)); }
        var fourth = Make(core);
        await fourth.LoadAsync("a", 0);
        Assert.Empty(fourth.Map!.Lines);
        Assert.Equal(MapArrowKind.Link, fourth.Map.Arrows.Single(a => a.RoomKey == "a.study" && a.Direction == "south").Kind);
        Assert.Equal(MapArrowKind.Link, fourth.Map.Arrows.Single(a => a.RoomKey == "a.hall" && a.Direction == "north").Kind);
    }

    [Fact]
    public async Task LinkArrow_AddsOneExit_ThenTheOtherEndIsAPlainLineEnd()
    {
        var core = new FakeCore().AddRoom("a.o", "a", 0, 0, 0).AddRoom("a.e", "a", 1, 0, 0);
        var first = Make(core);
        await first.LoadAsync("a", 0);
        var link = first.Map!.Arrows.Single(a => a.RoomKey == "a.o" && a.Direction == "east").Action!;
        Assert.True(await Make(core).ApplyAsync(link));
        Assert.Equal(("east", "a.e"), Assert.Single(core.Room.Rooms["a.o"].Exits.Select(e => (e.Name, e.To))));
        Assert.Empty(core.Room.Rooms["a.e"].Exits);
        var second = Make(core);
        await second.LoadAsync("a", 0);
        var line = second.Map!.Lines.Single();
        Assert.False(line.ArrowStart);
        Assert.Contains(line.Ends, e => !e.Action.Remove && e.Action.OwnerKey == "a.e" && e.Action.Direction == "west");
    }

    [Fact]
    public void CarryWire_KeepsTheAnswerOnTheRedrawnPresenter()
    {
        var p = Make(Core());
        p.CarryWire("n", "e");
        Assert.Equal(("n", "e"), (p.WireNotice, p.WireError));
    }

    [Fact]
    public void MapPage_StaysUnderCreatorOrAdmin()
    {
        var page = typeof(MUD.Web.Components.Pages.CreatorMap);
        var auth = page.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true).Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Single();
        Assert.Equal(WebPolicies.CreatorOrAdmin, auth.Policy);
    }

    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "MUD.sln"))) { dir = Path.GetDirectoryName(dir); }
        return dir ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public void Page_BlocksASecondClickWhileAWriteRuns_AndPassesBusyToTheMap()
    {
        var page = File.ReadAllText(Path.Combine(Root(), "MUD.Web/Components/Pages/CreatorMap.razor"));
        Assert.Contains("Busy=\"_busy\"", page);
        Assert.Contains("if (_presenter == null || _busy) { return; }", page);
        Assert.Contains("finally { _busy = false; }", page);
        var map = File.ReadAllText(Path.Combine(Root(), "MUD.Web/Components/Shared/RoomMap.razor"));
        Assert.Contains("Busy ? Task.CompletedTask", map);
        Assert.Contains("aria-disabled", map);
    }

    [Fact]
    public void Help_DescribesTheNewControls_AndNoLongerMentionsTheX()
    {
        var page = File.ReadAllText(Path.Combine(Root(), "MUD.Web/Components/Pages/CreatorMap.razor"));
        Assert.DoesNotContain("&times;", page);
        Assert.DoesNotContain("black x", page);
        foreach (var s in new[] { "Click an arrowhead to remove that exit", "click a plain end to add", "cannot be changed here", "edit page", "opens Create room", "switch the world to another level" })
        {
            Assert.Contains(s, page);
        }
    }
}
