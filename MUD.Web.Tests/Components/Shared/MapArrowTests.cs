using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Expansion arrows on the room map: arrow set, black/gray, the x rule, offsets, Create room prefill, redirect after create, level switching, wiring.
public class MapArrowLayoutTests
{
    private static RoomRecord Room(string key, int? x, int? y, int? z = 0, string area = "a", params (string Name, string To)[] exits) =>
        new(key, area, "short " + key, x, y, z, exits.Select(e => new RoomExitRecord(e.Name, e.To)).ToList());

    private static RoomMap Build(int z, params RoomRecord[] rooms) => new RoomMapLayout().Build(rooms, "a", z);

    private static MapArrow Arrow(RoomMap m, string room, string dir) => m.Arrows.Single(a => a.RoomKey == room && a.Direction == dir);

    [Fact]
    public void EveryRoom_HasTheEightCompassArrowsPlusUpAndDown()
    {
        var map = Build(0, Room("a.o", 0, 0));
        Assert.Equal(10, map.Arrows.Count);
        Assert.Equal(new[] { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest", "up", "down" }, map.Arrows.Select(a => a.Direction));
        Assert.Equal(8, map.Arrows.Count(a => a.Kind == MapArrowKind.Add));
        Assert.Equal(2, map.Arrows.Count(a => a.Kind == MapArrowKind.Level));
    }

    [Fact]
    public void ArrowsArePerRoom()
    {
        var map = Build(0, Room("a.o", 0, 0), Room("a.p", 5, 5));
        Assert.Equal(20, map.Arrows.Count);
        Assert.Equal(10, map.Arrows.Count(a => a.RoomKey == "a.p"));
    }

    [Theory]
    [InlineData("north", 0, 1)] [InlineData("northeast", 1, 1)] [InlineData("east", 1, 0)] [InlineData("southeast", 1, -1)]
    [InlineData("south", 0, -1)] [InlineData("southwest", -1, -1)] [InlineData("west", -1, 0)] [InlineData("northwest", -1, 1)]
    public void GrayArrow_OffsetsTheCoordinates_NorthIsPlusY_SameZ(string dir, int dx, int dy)
    {
        var map = Build(3, Room("a.o", 10, 20, 3));
        var a = Arrow(map, "a.o", dir);
        Assert.Equal(MapArrowKind.Add, a.Kind);
        Assert.False(a.Black);
        Assert.Equal((10 + dx, 20 + dy, 3), (a.CreateX!.Value, a.CreateY!.Value, a.CreateZ!.Value));
        Assert.Equal($"/creator?area=a&x={10 + dx}&y={20 + dy}&z=3", a.Href);
        Assert.Equal("Add room " + dir + " of short a.o", a.Label);
        // The arrow sits on the screen side of its direction (east is right, north is up).
        var rect = map.Rects.Single();
        if (dx != 0) { Assert.Equal(dx, Math.Sign(a.X - (rect.X + rect.W / 2))); }
        if (dy != 0) { Assert.Equal(-dy, Math.Sign(a.Y - (rect.Y + rect.H / 2))); }
    }

    [Fact]
    public void CompassArrowsLeaveRoomForTheLine_AndSitOutsideTheSquare()
    {
        var map = Build(0, Room("a.o", 0, 0));
        var rect = map.Rects.Single();
        foreach (var a in map.Arrows.Where(a => a.Kind == MapArrowKind.Add))
        {
            var inside = a.X > rect.X && a.X < rect.X + rect.W && a.Y > rect.Y && a.Y < rect.Y + rect.H;
            Assert.False(inside, a.Direction);
        }
        // The middle of each side stays free for the line or stub that leaves there: the side arrows are shifted along the edge.
        Assert.NotEqual(rect.X + rect.W / 2, Arrow(map, "a.o", "north").X);
        Assert.NotEqual(rect.X + rect.W / 2, Arrow(map, "a.o", "south").X);
        Assert.NotEqual(rect.Y + rect.H / 2, Arrow(map, "a.o", "east").Y);
        Assert.NotEqual(rect.Y + rect.H / 2, Arrow(map, "a.o", "west").Y);
    }

    [Fact]
    public void ExitToADrawnLine_HasNoGoArrow_StubExitsKeepTheirs_OtherDirectionsStayGray()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("north", "a.n"), ("e", "gone.room")), Room("a.n", 0, 1));
        Assert.Single(map.Lines);
        Assert.DoesNotContain(map.Arrows, a => a.RoomKey == "a.o" && a.Direction == "north"); // the line's arrowheads are the only arrows
        Assert.Equal(MapArrowKind.Link, Arrow(map, "a.n", "south").Kind); // no exit back: the gray arrow offers it (the plain line end does too)
        var e = Arrow(map, "a.o", "east"); // short name works as well as the full word; a missing target is a stub
        Assert.Equal((MapArrowKind.Go, true), (e.Kind, e.Black));
        Assert.Equal("Go to gone.room (east)", e.Label);
        Assert.Null(e.Href); // the target room does not exist: nothing to follow
        Assert.Equal(MapArrowKind.Add, Arrow(map, "a.o", "south").Kind);
        Assert.False(Arrow(map, "a.o", "south").Black);
    }

    [Fact]
    public void TwoWayAndOneWayLines_DrawNoGoArrowOnEitherRoom()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("east", "a.e")), Room("a.e", 1, 0, 0, "a", ("west", "a.o")), Room("a.n", 0, 1, 0, "a", ("south", "a.o")));
        Assert.DoesNotContain(map.Arrows, a => a.Kind == MapArrowKind.Go);
        Assert.Equal(2, map.Lines.Count);
    }

    [Fact]
    public void MismatchLine_AlsoDrawsNoGoArrow()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("north", "a.e")), Room("a.e", 1, 0));
        Assert.True(map.Lines.Single().Warning);
        Assert.DoesNotContain(map.Arrows, a => a.RoomKey == "a.o" && a.Direction == "north");
    }

    [Fact]
    public void StubTargets_OffGridOtherLevelOtherAreaMissing_KeepTheBlackGoArrow()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("north", "a.up"), ("east", "b.far"), ("south", "gone.room"), ("west", "a.u")),
            Room("a.up", 0, 1, 2), Room("b.far", 9, 9, 0, "b"), Room("a.u", null, null, null));
        Assert.Equal(4, map.Stubs.Count);
        Assert.Empty(map.Lines);
        foreach (var d in new[] { "north", "east", "south", "west" }) { Assert.Equal(MapArrowKind.Go, Arrow(map, "a.o", d).Kind); }
    }

    [Fact]
    public void BlackArrow_ToAnUnplacedRoom_GoesToItsEditPage()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("north", "a.u")), Room("a.u", null, null, null));
        Assert.Equal("/creator/rooms/a.u", Arrow(map, "a.o", "north").Href);
    }

    [Fact]
    public void BlackArrow_GoesToTheMapOfItsLevel_WhenTheTargetIsElsewhere()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("north", "a.up"), ("east", "b.far")),
            Room("a.up", 0, 1, 2), Room("b.far", 9, 9, 4, "b"));
        Assert.Equal("/creator/world?area=a&z=2&center=a.up", Arrow(map, "a.o", "north").Href);
        Assert.Equal("/creator/world?area=b&z=4&center=b.far", Arrow(map, "a.o", "east").Href);
    }

    // Gray arrow next to an existing room: link, not create.
    [Fact]
    public void GrayArrow_NextToAPlacedRoomOfTheSameAreaAndLevel_IsALink_OneDirection()
    {
        var map = Build(0, Room("a.o", 0, 0), Room("a.e", 1, 0), Room("a.ne", 1, 1));
        var x = Arrow(map, "a.o", "east");
        Assert.Equal((MapArrowKind.Link, false, "a.e"), (x.Kind, x.Black, x.TargetKey));
        Assert.Null(x.Href);
        Assert.Equal("Link east to short a.e", x.Label);
        Assert.Equal(new MapExitAction(false, "a.o", "east", "a.e", x.Label), x.Action);
        Assert.Equal("a.ne", Arrow(map, "a.o", "northeast").TargetKey);
        Assert.Equal(MapArrowKind.Add, Arrow(map, "a.o", "west").Kind);
        Assert.Equal("Add room west of short a.o", Arrow(map, "a.o", "west").Label);
        Assert.Null(Arrow(map, "a.o", "west").Action);
        Assert.Equal("a.o", Arrow(map, "a.e", "west").TargetKey); // both ends offer their own direction
    }

    [Theory]
    [InlineData("north", 0, 1)] [InlineData("northeast", 1, 1)] [InlineData("east", 1, 0)] [InlineData("southeast", 1, -1)]
    [InlineData("south", 0, -1)] [InlineData("southwest", -1, -1)] [InlineData("west", -1, 0)] [InlineData("northwest", -1, 1)]
    public void LinkAction_UsesTheArrowDirection_AndTheRoomAtThoseCoordinates_InAll8Directions(string dir, int dx, int dy)
    {
        var map = Build(1, Room("a.o", 5, 5, 1), Room("a.t", 5 + dx, 5 + dy, 1), Room("a.other", 5 + dx, 5 + dy, 2));
        var act = Arrow(map, "a.o", dir).Action!;
        Assert.Equal(new MapExitAction(false, "a.o", dir, "a.t", "Link " + dir + " to short a.t"), act);
    }

    [Fact]
    public void GrayArrow_NotALink_ForARoomOfAnotherAreaOrLevelAtTheAdjacentCoordinates_ItStillCreates()
    {
        var map = Build(0, Room("a.o", 0, 0), Room("a.up", 1, 0, 1), Room("b.x", 0, 1, 0, "b"));
        var e = Arrow(map, "a.o", "east");
        Assert.Equal((MapArrowKind.Add, "/creator?area=a&x=1&y=0&z=0"), (e.Kind, e.Href));
        Assert.Equal(MapArrowKind.Add, Arrow(map, "a.o", "north").Kind);
    }

    [Fact]
    public void RoomElsewhereWithAOneWayExitHere_OffersNothingOnThisSide()
    {
        // b.far is off the grid: its exit into a.o is a stub on b.far's own map; a.o gets no x any more, only the plain gray arrow.
        var map = Build(0, Room("a.o", 0, 0), Room("b.far", 9, 9, 0, "b", ("east", "a.o")));
        Assert.Equal(MapArrowKind.Add, Arrow(map, "a.o", "west").Kind);
        Assert.DoesNotContain(map.Arrows, a => a.Kind == MapArrowKind.Link);
    }

    [Fact]
    public void LinkArrow_OnceLinked_BecomesALineEnd_AndTheArrowDisappears()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("east", "a.e")), Room("a.e", 1, 0));
        Assert.DoesNotContain(map.Arrows, a => a.RoomKey == "a.o" && a.Direction == "east");
        Assert.Equal(MapArrowKind.Link, Arrow(map, "a.e", "west").Kind); // the way back is still missing: gray arrow and plain line end both offer it
    }

    // Line ends.
    private static MapExitAction[] EndActions(RoomMap m) => m.Lines.Single().Ends.Select(e => e.Action).ToArray();

    [Fact]
    public void TwoWayLine_BothEndsRemove_TheExitLeadingToTheRoomAtThatEnd()
    {
        var map = Build(0, Room("a.study", 0, 1, 0, "a", ("south", "a.hall")), Room("a.hall", 0, 0, 0, "a", ("north", "a.study")));
        var line = map.Lines.Single();
        Assert.True(line.ArrowStart && line.ArrowEnd);
        // Both ends remove: the zone at each room removes the exit that leads to that room.
        Assert.Equal(new[]
        {
            new MapExitAction(true, "a.study", "south", "a.hall", "Remove exit south from short a.study to short a.hall"),
            new MapExitAction(true, "a.hall", "north", "a.study", "Remove exit north from short a.hall to short a.study"),
        }.OrderBy(a => a.TargetKey), EndActions(map).OrderBy(a => a.TargetKey));
    }

    [Fact]
    public void TwoWayLine_ReversedExitOrder_GivesTheSameActions_AtTheSameEnds()
    {
        var a = Build(0, Room("a.study", 0, 1, 0, "a", ("south", "a.hall")), Room("a.hall", 0, 0, 0, "a", ("north", "a.study")));
        var b = Build(0, Room("a.hall", 0, 0, 0, "a", ("north", "a.study")), Room("a.study", 0, 1, 0, "a", ("south", "a.hall")));
        // Whichever room the line is drawn from, the zone at the study removes hall -> study and the zone at the hall removes study -> hall.
        foreach (var m in new[] { a, b })
        {
            var line = m.Lines.Single();
            var study = m.Rects.Single(r => r.Key == "a.study");
            var atStudy = line.Ends.Single(e => Math.Abs(e.Zone[0].Y - study.Y) < 1 || Math.Abs(e.Zone[0].Y - (study.Y + study.H)) < 1).Action;
            Assert.Equal(("a.hall", "north", "a.study", true), (atStudy.OwnerKey, atStudy.Direction, atStudy.TargetKey, atStudy.Remove));
            var other = line.Ends.Single(e => e.Action != atStudy).Action;
            Assert.Equal(("a.study", "south", "a.hall", true), (other.OwnerKey, other.Direction, other.TargetKey, other.Remove));
        }
    }

    [Fact]
    public void OneWayLine_ArrowheadEndRemoves_PlainEndAdds_TheOppositeDirection_FromTheOtherRoom()
    {
        var map = Build(0, Room("a.study", 0, 1), Room("a.hall", 0, 0, 0, "a", ("north", "a.study")));
        var line = map.Lines.Single();
        Assert.False(line.ArrowStart);
        Assert.True(line.ArrowEnd);
        // Line drawn from the hall (start) to the study (end, arrowhead): the arrowhead end removes hall -> study, the plain end adds study -> hall.
        Assert.Equal(new[]
        {
            new MapExitAction(false, "a.study", "south", "a.hall", "Add exit south from short a.study to short a.hall"),
            new MapExitAction(true, "a.hall", "north", "a.study", "Remove exit north from short a.hall to short a.study"),
        }, EndActions(map));
    }

    [Fact]
    public void OneWayLine_OtherOrientation_AddNameIsTheOppositeOfTheExistingDirection()
    {
        var map = Build(0, Room("a.study", 0, 1, 0, "a", ("south", "a.hall")), Room("a.hall", 0, 0));
        Assert.Equal(new[]
        {
            new MapExitAction(false, "a.hall", "north", "a.study", "Add exit north from short a.hall to short a.study"),
            new MapExitAction(true, "a.study", "south", "a.hall", "Remove exit south from short a.study to short a.hall"),
        }, EndActions(map));
    }

    [Theory]
    [InlineData("north", 0, 1, "south")] [InlineData("northeast", 1, 1, "southwest")] [InlineData("east", 1, 0, "west")] [InlineData("southeast", 1, -1, "northwest")]
    [InlineData("south", 0, -1, "north")] [InlineData("southwest", -1, -1, "northeast")] [InlineData("west", -1, 0, "east")] [InlineData("northwest", -1, 1, "southeast")]
    public void OneWayLine_AddedExitName_IsTheFullWordOpposite_InAll8Directions(string dir, int dx, int dy, string opposite)
    {
        // Short aliases in the data still produce full-word names for the exit that gets added.
        var short1 = new Dictionary<string, string> { ["north"] = "n", ["east"] = "e", ["south"] = "s", ["west"] = "w", ["northeast"] = "ne", ["northwest"] = "nw", ["southeast"] = "se", ["southwest"] = "sw" };
        var map = Build(0, Room("a.o", 0, 0, 0, "a", (short1[dir], "a.t")), Room("a.t", dx, dy));
        var add = map.Lines.Single().Ends.Select(e => e.Action).Single(a => !a.Remove);
        Assert.Equal(("a.t", opposite, "a.o"), (add.OwnerKey, add.Direction, add.TargetKey));
        var remove = map.Lines.Single().Ends.Select(e => e.Action).Single(a => a.Remove);
        Assert.Equal(("a.o", short1[dir], "a.t"), (remove.OwnerKey, remove.Direction, remove.TargetKey)); // removal matches the stored name
    }

    [Fact]
    public void MismatchLine_HasNoEndZones()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("north", "a.e")), Room("a.e", 1, 0));
        Assert.True(map.Lines.Single().Warning);
        Assert.Empty(map.Lines.Single().Ends);
    }

    [Fact]
    public void EndZones_AreTheTwoHalvesOfTheLine_SplitAtTheMidpoint_AndNeverOverlap()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("east", "a.e")), Room("a.e", 1, 0));
        var line = map.Lines.Single();
        var (z0, z1) = (line.Ends[0].Zone, line.Ends[1].Zone);
        Assert.Equal(line.Points[0], z0[0]);
        Assert.Equal(line.Points[1], z1[0]);
        Assert.Equal(z0[1], z1[1]); // they meet at the midpoint
        Assert.Equal((line.Points[0].X + line.Points[1].X) / 2, z0[1].X, 6);
    }

    [Fact]
    public void RemovingBothEnds_LeavesNoLine_AndGrayArrowsReturnOnBothRooms()
    {
        var map = Build(0, Room("a.o", 0, 0), Room("a.e", 1, 0));
        Assert.Empty(map.Lines);
        Assert.Equal(MapArrowKind.Link, Arrow(map, "a.o", "east").Kind);
        Assert.Equal(MapArrowKind.Link, Arrow(map, "a.e", "west").Kind);
    }

    // Sizes and drawing.
    [Fact]
    public void GrayAndBlackArrows_AreAsBigAsTheLineArrowhead()
    {
        // The marker is viewBox 10 scaled to markerWidth stroke widths of the line; the arrows are the same size in SVG units.
        Assert.Equal(RoomMapLayout.ArrowSize, RoomMapLayout.ArrowSize / RoomMapLayout.LineStroke * RoomMapLayout.LineStroke);
        var xs = System.Text.RegularExpressions.Regex.Matches(RoomMapLayout.ArrowPath, @"-?\d+(\.\d+)?,-?\d+(\.\d+)?")
            .Select(m => m.Value.Split(',').Select(double.Parse).ToArray()).ToList();
        Assert.Equal(RoomMapLayout.ArrowSize, xs.Max(p => p[0]) - xs.Min(p => p[0]));
        Assert.Equal(RoomMapLayout.ArrowSize, xs.Max(p => p[1]) - xs.Min(p => p[1]));
    }

    [Theory]
    [InlineData("north", -90)] [InlineData("northeast", -45)] [InlineData("east", 0)] [InlineData("southeast", 45)]
    [InlineData("south", 90)] [InlineData("southwest", 135)] [InlineData("west", 180)] [InlineData("northwest", -135)]
    public void CompassArrows_AreRotatedTriangles_OneAnglePerDirection(string dir, double angle)
    {
        Assert.Equal(angle, Arrow(Build(0, Room("a.o", 0, 0)), "a.o", dir).Angle);
    }

    [Fact]
    public void CompassArrows_StayOutsideTheirOwnBox_AndClearOfNeighbours190Apart()
    {
        // Neighbours at the pitch: every arrow's triangle stays inside the gap, off the room squares, in all 8 directions.
        var rooms = new List<RoomRecord>();
        for (var x = -1; x <= 1; x++) { for (var y = -1; y <= 1; y++) { rooms.Add(Room("a." + (x + 1) + (y + 1), x, y)); } }
        var map = Build(0, rooms.ToArray());
        var half = RoomMapLayout.ArrowSize / 2 * 1.42;
        foreach (var a in map.Arrows.Where(a => a.Kind == MapArrowKind.Link || a.Kind == MapArrowKind.Add || a.Kind == MapArrowKind.Go))
        {
            foreach (var r in map.Rects)
            {
                var overlaps = a.X + half > r.X && a.X - half < r.X + r.W && a.Y + half > r.Y && a.Y - half < r.Y + r.H;
                Assert.False(overlaps, a.RoomKey + " " + a.Direction + " covers " + r.Key);
            }
        }
    }

    [Fact]
    public void CompassArrows_NeverSitOnTheMiddleOfASide_WhereTheLineAndItsEndZonesRun()
    {
        var map = Build(0, Room("a.o", 0, 0));
        var r = map.Rects.Single();
        foreach (var d in new[] { "north", "south" }) { Assert.True(Math.Abs(Arrow(map, "a.o", d).X - (r.X + r.W / 2)) >= RoomMapLayout.ArrowSize); }
        foreach (var d in new[] { "east", "west" }) { Assert.True(Math.Abs(Arrow(map, "a.o", d).Y - (r.Y + r.H / 2)) >= RoomMapLayout.ArrowSize); }
    }

    // Up and down.
    [Fact]
    public void UpDown_GrayArrows_SwitchToTheNextLevelOfTheSameArea_AndNeverCreate()
    {
        var map = Build(2, Room("a.o", 4, 7, 2));
        var up = Arrow(map, "a.o", "up");
        var down = Arrow(map, "a.o", "down");
        Assert.Equal((MapArrowKind.Level, false), (up.Kind, up.Black));
        Assert.Equal("/creator/world?area=a&z=3&gx=4&gy=7", up.Href);
        Assert.Equal("/creator/world?area=a&z=1&gx=4&gy=7", down.Href);
        Assert.DoesNotContain("/creator?", up.Href);
        Assert.Null(up.TargetKey);
    }

    [Fact]
    public void UpDown_BlackArrows_SwitchToTheLevelAndAreaOfTheTarget()
    {
        var map = Build(0, Room("a.o", 4, 7, 0, "a", ("up", "b.roof"), ("down", "a.cellar")),
            Room("b.roof", 4, 7, 5, "b"), Room("a.cellar", 0, 0, -3));
        var up = Arrow(map, "a.o", "up");
        var down = Arrow(map, "a.o", "down");
        Assert.True(up.Black); Assert.True(down.Black);
        Assert.Equal("/creator/world?area=b&z=5&gx=4&gy=7", up.Href);
        Assert.Equal("/creator/world?area=a&z=-3&gx=4&gy=7", down.Href);
    }

    [Fact]
    public void UpDown_BlackArrow_WithAMissingTarget_StillOnlySwitchesLevel()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("up", "gone.room")));
        var up = Arrow(map, "a.o", "up");
        Assert.True(up.Black);
        Assert.Equal("/creator/world?area=a&z=1&gx=0&gy=0", up.Href);
    }

    [Fact]
    public void UpDown_AreInsideTheBox_UpTopLeft_DownBottomRight()
    {
        var map = Build(0, Room("a.o", 0, 0));
        var r = map.Rects.Single();
        var up = Arrow(map, "a.o", "up");
        var down = Arrow(map, "a.o", "down");
        Assert.True(up.X > r.X && up.X < r.X + r.W / 2 && up.Y > r.Y && up.Y < r.Y + r.H / 2);
        Assert.True(down.X > r.X + r.W / 2 && down.X < r.X + r.W && down.Y > r.Y + r.H / 2 && down.Y < r.Y + r.H);
    }

    [Fact]
    public void Ghost_ShownAtTheOriginXY_WhenTheLevelHasNoRoomThere_WithAPrefilledLink()
    {
        var map = new RoomMapLayout().Build(new[] { Room("a.o", 0, 0, 0), Room("a.p", 3, 2, 1) }, "a", 1, (0, 0));
        Assert.NotNull(map.Ghost);
        Assert.Equal((0, 0, 1), (map.Ghost!.GridX, map.Ghost.GridY, map.Ghost.Z));
        Assert.Equal("/creator?area=a&x=0&y=0&z=1", map.Ghost.CreateHref);
        Assert.Equal("No room here", RoomMapLayout.GhostText);
        Assert.Equal("Create room here", RoomMapLayout.GhostLink);
        // The ghost is not a stored room: it has no rect and no arrows, but the canvas includes it.
        Assert.DoesNotContain(map.Rects, r => r.GridX == 0 && r.GridY == 0);
        Assert.DoesNotContain(map.Arrows, a => a.RoomKey == "a.o");
        var p = map.Rects.Single();
        Assert.True(map.Ghost.X < p.X && map.Width >= p.X + p.W);
    }

    [Fact]
    public void Ghost_OnAnEmptyLevel_IsTheOnlyThingDrawn()
    {
        var map = new RoomMapLayout().Build(new[] { Room("a.o", 5, 6, 0) }, "a", 1, (5, 6));
        Assert.Empty(map.Rects);
        Assert.Equal("/creator?area=a&x=5&y=6&z=1", map.Ghost!.CreateHref);
        Assert.True(map.Width >= RoomMapLayout.Size);
        Assert.True(map.Height >= RoomMapLayout.Size);
        Assert.True(map.ShowMap);
    }

    [Fact]
    public void ShowMap_IsFalse_OnlyWhenNoRoomsAndNoGhost()
    {
        Assert.False(new RoomMapLayout().Build(new[] { Room("a.o", 5, 6, 0) }, "a", 1).ShowMap);
        Assert.True(new RoomMapLayout().Build(new[] { Room("a.o", 5, 6, 0) }, "a", 0).ShowMap);
    }

    [Fact]
    public void NoGhost_WhenTheLevelHasARoomAtThatXY_OrNoOriginIsGiven()
    {
        var rooms = new[] { Room("a.o", 0, 0, 0), Room("a.p", 0, 0, 1) };
        Assert.Null(new RoomMapLayout().Build(rooms, "a", 1, (0, 0)).Ghost);
        Assert.Null(new RoomMapLayout().Build(rooms, "a", 1).Ghost);
    }

    [Fact]
    public void ArrowAreaIsEscapedInTheCreateLink()
    {
        var map = new RoomMapLayout().Build(new[] { new RoomRecord("a b&c.o", "a b&c", "s", 0, 0, 0, Array.Empty<RoomExitRecord>()) }, "a b&c", 0);
        Assert.Equal("/creator?area=a%20b%26c&x=0&y=1&z=0", Arrow(map, "a b&c.o", "north").Href);
        Assert.DoesNotContain("exit", Arrow(map, "a b&c.o", "north").Href!);
    }

    [Fact]
    public void ExistingLayoutIsUnchanged_ArrowsDoNotAddLinesStubsOrRects()
    {
        var map = Build(0, Room("a.o", 0, 0, 0, "a", ("north", "a.n")), Room("a.n", 0, 1));
        Assert.Equal(2, map.Rects.Count);
        Assert.Single(map.Lines);
        Assert.Empty(map.Stubs);
    }
}

public class MapRoutesTests
{
    [Fact]
    public void CreatorAt_CarriesAreaAndCoordinatesOnly()
    {
        Assert.Equal("/creator?area=t&x=1&y=-2&z=0", WebRoutes.CreatorAt("t", 1, -2, 0));
        Assert.Equal("/creator", WebRoutes.CreatorAt(null, null, null, null));
        Assert.Equal("/creator?area=a%2Fb", WebRoutes.CreatorAt("a/b", null, null, null));
    }

    [Fact]
    public void MapFor_AddsCentreGhostAndCreatedOnlyWhenGiven()
    {
        Assert.Equal("/creator/world?area=a&z=1", WebRoutes.WorldFor("a", 1));
        Assert.Equal("/creator/world?area=a", WebRoutes.WorldFor("a", null));
        Assert.Equal("/creator/world?area=a&z=1&gx=2&gy=3&center=a.k%20x&created=1", WebRoutes.WorldFor("a", 1, 2, 3, "a.k x", true));
    }
}

