using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-21 #1: move and look driven the way a player does it: a typed line goes into Player.DataReceivedHandler, is resolved by the
    // player's real command sources (room exit commands, default commands) and runs against a real World, real Rooms and real Players (Living.MoveToRoom,
    // Move, Room.Examine). Cases are listed in docs/integration-tests/move-and-look.md (ids ML-nn). No Mongo, no network.
    [Collection("World construction")]
    public class MoveAndLookIntegrationTests
    {
        private sealed class SetClock : IClock
        {
            public DateTime Now { get; set; }
        }

        // World whose GetRoom reads from a dictionary instead of Mongo.
        private sealed class TestWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        private class MovePlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public MovePlayer(World world) : base(world, new CommandQueue(new FakeClock()), new FakePlayerRepo()) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public TestWorld World;
            public SetClock Clock;
            public Room Hall, Cellar, Garden;
            public MovePlayer Ann, Bob, Cy;
        }

        // Game hour h of day 1 (one game hour is 60 real seconds).
        private static SetClock ClockAt(int hour)
        {
            return new SetClock { Now = WorldClock.Epoch.AddSeconds(WorldClock.MinutesPerDay + hour * WorldClock.MinutesPerHour) };
        }

        private static Room NewRoom(TestWorld world, string id, string shortDescription, string longDescription)
        {
            var room = new Room(new FakeRoomRepo()) { Id = id, ShortDescription = shortDescription, LongDescription = longDescription };
            world.Rooms[id] = room;
            return room;
        }

        private static MovePlayer Join(Scene s, string name, Room room)
        {
            var p = new MovePlayer(s.World) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        // Hall --north--> Cellar (and back south), Hall --east--> Garden. Ann and Bob in the hall, Cy in the cellar.
        private Scene NewScene(int hour = 12)
        {
            var s = new Scene { Clock = ClockAt(hour) };
            s.World = new TestWorld(s.Clock);
            s.Hall = NewRoom(s.World, "t.hall", "a hall", "A fine hall.");
            s.Cellar = NewRoom(s.World, "t.cellar", "a cellar", "A damp cellar.");
            s.Garden = NewRoom(s.World, "t.garden", "a garden", "A quiet garden.");
            s.Hall.Exits.Add(new Exit { Name = "north", DestinationId = "t.cellar" });
            s.Hall.Exits.Add(new Exit { Name = "east", DestinationId = "t.garden" });
            s.Cellar.Exits.Add(new Exit { Name = "south", DestinationId = "t.hall" });
            s.Ann = Join(s, "Ann", s.Hall); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Cellar);
            foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); }
            return s;
        }

        private static InventoryItem Thing(string name, string handle)
        {
            return new InventoryItem { Id = "i." + handle, ShortDescription = name, LongDescription = "Close up: " + name + ".", Handles = new List<string> { handle }, Weight = 1 };
        }

        private static void Type(MovePlayer p, string line) { p.DataReceivedHandler(null, line); }

        private const string TooDark = "It is too dark here and you are unable to see anything.";
        private const string TooBright = "It is too bright here and you are unable to see anything.";

        // ML-01
        [Fact]
        public void Look_ShowsNameAndId_Description_Exits_OtherPlayers_AndItems()
        {
            var s = NewScene();
            s.Hall.Items.Add(Thing("a brass lamp", "lamp"));
            Type(s.Ann, "look");
            string text = s.Ann.Heard.Single();
            Assert.StartsWith("a hall (t.hall)\r\nA fine hall.\r\n", text);
            Assert.Contains("There are two obvious exits: north and east", text);
            Assert.Contains("Bob is here.", text);
            Assert.DoesNotContain("Ann is here", text);
            Assert.Contains("a brass lamp", text);
            Assert.Empty(s.Bob.Heard); // looking is private
        }

        // ML-02
        [Theory]
        [InlineData("l")]
        [InlineData("look room")]
        [InlineData("look at room")]
        public void Look_Aliases_ShowTheSameRoom(string line)
        {
            var s = NewScene();
            Type(s.Ann, "look"); string expected = s.Ann.Heard.Single(); s.Ann.Heard.Clear();
            Type(s.Ann, line);
            Assert.Equal(expected, s.Ann.Heard.Single());
        }

        // ML-03
        [Fact]
        public void Look_ExitLine_HasOneNoneAndSeveralForms()
        {
            var s = NewScene();
            Type(s.Cy, "look");
            Assert.Contains("There is one obvious exit: south", s.Cy.Heard.Single());
            var lonely = NewRoom(s.World, "t.lonely", "a closet", "Tiny.");
            var dan = Join(s, "Dan", lonely); dan.Heard.Clear();
            Type(dan, "look");
            Assert.Contains("There are no obvious exits.", dan.Heard.Single());
        }

        // ML-04
        [Fact]
        public void Look_NothingAbove_NoOtherPlayersNoItems_ShowsNeitherLine()
        {
            var s = NewScene();
            Type(s.Cy, "look");
            string text = s.Cy.Heard.Single();
            Assert.DoesNotContain("is here", text);
            Assert.DoesNotContain("are here", text);
        }

        // ML-05
        [Fact]
        public void Move_ByExitName_MovesPlayer_ShowsNewRoom_TellsBothRooms()
        {
            var s = NewScene();
            Type(s.Ann, "north");
            Assert.Same(s.Cellar, s.Ann.CurrentLocation);
            Assert.Equal("t.cellar", s.Ann.CurrentLocationId);
            Assert.Contains(s.Ann, s.Cellar.Occupants);
            Assert.DoesNotContain(s.Ann, s.Hall.Occupants);
            Assert.StartsWith("a cellar (t.cellar)\r\nA damp cellar.", s.Ann.Heard.Single());
            Assert.Equal("Ann leaves.", s.Bob.Heard.Single());
            Assert.Equal("Ann arrives.", s.Cy.Heard.Single());
        }

        // ML-06
        [Theory]
        [InlineData("n")]
        [InlineData("north")]
        public void Move_DirectionAbbreviation_WorksLikeFullName(string line)
        {
            var s = NewScene();
            Type(s.Ann, line);
            Assert.Same(s.Cellar, s.Ann.CurrentLocation);
        }

        // ML-07
        [Fact]
        public void Move_NoSuchExit_IsNotARecognizedCommand_PlayerStays()
        {
            var s = NewScene();
            Type(s.Ann, "west");
            Assert.Equal("Command not recognized.", s.Ann.Heard.Single());
            Assert.Same(s.Hall, s.Ann.CurrentLocation);
            Assert.Empty(s.Bob.Heard);
        }

        // ML-08
        [Fact]
        public void Move_ExitToARoomThatDoesNotExist_SaysTheWayIsBlocked_PlayerStays()
        {
            var s = NewScene();
            s.Hall.Exits.Add(new Exit { Name = "south", DestinationId = "t.nowhere" });
            s.Hall.RebuildExitCommands();
            Type(s.Ann, "south");
            Assert.Equal("The way is blocked.", s.Ann.Heard.Single());
            Assert.Same(s.Hall, s.Ann.CurrentLocation);
            Assert.Contains(s.Ann, s.Hall.Occupants);
        }

        // ML-09
        [Fact]
        public void Move_AndBack_ReturnsToTheFirstRoom()
        {
            var s = NewScene();
            Type(s.Ann, "n"); s.Ann.Heard.Clear(); s.Bob.Heard.Clear(); s.Cy.Heard.Clear();
            Type(s.Ann, "s");
            Assert.Same(s.Hall, s.Ann.CurrentLocation);
            Assert.Contains("Bob is here.", s.Ann.Heard.Single());
            Assert.Equal("Ann leaves.", s.Cy.Heard.Single());
            Assert.Equal("Ann arrives.", s.Bob.Heard.Single());
        }

        // ML-10
        [Fact]
        public void Move_EndsHiding_AndOthersAreToldTheLeaveText()
        {
            var s = NewScene();
            Assert.True(s.Ann.Hide());
            Type(s.Ann, "north");
            Assert.False(s.Ann.IsHidden);
            Assert.Contains("Ann leaves.", s.Bob.Heard);
        }

        // ML-11
        [Fact]
        public void Look_DoesNotListAHiddenPlayer()
        {
            var s = NewScene();
            Assert.True(s.Bob.Hide());
            Type(s.Ann, "look");
            Assert.DoesNotContain("Bob", s.Ann.Heard.Single());
        }

        // ML-12
        [Fact]
        public void Look_AtAnItem_ShowsItsDescription_AtAPlayerShowsThePlayer()
        {
            var s = NewScene();
            s.Hall.Items.Add(Thing("a brass lamp", "lamp"));
            Type(s.Ann, "look lamp");
            Assert.Equal("Close up: a brass lamp.", s.Ann.Heard.Single());
            s.Ann.Heard.Clear();
            Type(s.Ann, "look at lamp");
            Assert.Equal("Close up: a brass lamp.", s.Ann.Heard.Single());
            s.Ann.Heard.Clear();
            Type(s.Ann, "look bob");
            Assert.Single(s.Ann.Heard);
            Assert.NotEmpty(s.Ann.Heard[0]);
        }

        // ML-13
        [Fact]
        public void Look_AtSomethingThatIsNotThere_IsRefused()
        {
            var s = NewScene();
            Type(s.Ann, "look dragon");
            Assert.Equal("There is no dragon to look at.", s.Ann.Heard.Single());
        }

        // ML-14
        [Fact]
        public void Look_WithNoRoom_SaysYouAreNowhere()
        {
            var s = NewScene();
            s.Ann.CurrentLocation = null; s.Ann.CurrentLocationId = null;
            Type(s.Ann, "look");
            Assert.Equal("You are nowhere, adrift in a sea of nothing!", s.Ann.Heard.Single());
        }

        // ML-15 (specs/ROOM_LIGHT.md section 3: only that sentence)
        [Theory]
        [InlineData(0, TooDark)]
        [InlineData(29, TooDark)]
        [InlineData(30, null)]
        [InlineData(210, null)]
        [InlineData(211, TooBright)]
        [InlineData(255, TooBright)]
        public void Look_LightLevel_Thresholds(int light, string onlyThisSentence)
        {
            var s = NewScene();
            s.Hall.Light = (byte)light;
            Type(s.Ann, "look");
            string text = s.Ann.Heard.Single();
            if (onlyThisSentence != null) { Assert.Equal(onlyThisSentence, text); }
            else { Assert.StartsWith("a hall (t.hall)", text); }
        }

        // ML-16
        [Fact]
        public void Move_IntoADarkRoom_ShowsOnlyTheSentence_ButStillMoves_AndOthersAreTold()
        {
            var s = NewScene();
            s.Cellar.Light = 5;
            s.Cellar.Items.Add(Thing("a brass lamp", "lamp"));
            Type(s.Ann, "north");
            Assert.Same(s.Cellar, s.Ann.CurrentLocation);
            Assert.Equal(TooDark, s.Ann.Heard.Single());
            Assert.Equal("Ann arrives.", s.Cy.Heard.Single());
        }

        // ML-17
        [Fact]
        public void Move_IntoABrightRoom_ShowsOnlyTheSentence()
        {
            var s = NewScene();
            s.Cellar.Light = 250;
            Type(s.Ann, "north");
            Assert.Equal(TooBright, s.Ann.Heard.Single());
        }

        // ML-18: only the room look is hidden; a thing looked at by name is not changed by the card
        [Fact]
        public void Look_AtAnItemByName_InADarkRoom_StillWorks()
        {
            var s = NewScene();
            s.Hall.Light = 0;
            s.Hall.Items.Add(Thing("a brass lamp", "lamp"));
            Type(s.Ann, "look lamp");
            Assert.Equal("Close up: a brass lamp.", s.Ann.Heard.Single());
        }

        // ML-19 (specs/WORLD_CLOCK.md, ROOM_LIGHT section 2)
        [Theory]
        [InlineData(12, true, false)]   // outside, day: seen
        [InlineData(23, true, true)]    // outside, night: 120 - 100 = 20, too dark
        [InlineData(23, false, false)]  // indoor ignores the clock
        [InlineData(3, true, true)]
        public void Look_OutsideRoomAtNight_IsTooDark_IndoorIsNot(int hour, bool outside, bool dark)
        {
            var s = NewScene(hour);
            s.Hall.Outside = outside;
            Type(s.Ann, "look");
            string text = s.Ann.Heard.Single();
            if (dark) { Assert.Equal(TooDark, text); } else { Assert.StartsWith("a hall (t.hall)", text); }
        }

        // ML-20 (specs/WORLD_CLOCK.md: night description)
        [Fact]
        public void Look_AtNight_UsesTheNightDescription_WhenTheRoomHasOne()
        {
            var s = NewScene(23);
            s.Hall.NightDescription = "A hall lit by candles.";
            Type(s.Ann, "look");
            Assert.Contains("A hall lit by candles.", s.Ann.Heard.Single());
            Assert.DoesNotContain("A fine hall.", s.Ann.Heard.Single());
        }

        // ML-21
        [Fact]
        public void Look_ByDay_UsesTheDayDescription_EvenWithANightDescription()
        {
            var s = NewScene(12);
            s.Hall.NightDescription = "A hall lit by candles.";
            Type(s.Ann, "look");
            Assert.Contains("A fine hall.", s.Ann.Heard.Single());
            Assert.DoesNotContain("candles", s.Ann.Heard.Single());
        }

        // ML-22 (specs/ROOM_LIGHT.md: immortals get no exception)
        [Fact]
        public void Look_InADarkRoom_AsACreator_IsAlsoTooDark()
        {
            var s = NewScene();
            s.Hall.Light = 0;
            s.Ann.Roles.Creator = true;
            Type(s.Ann, "look");
            Assert.Equal(TooDark, s.Ann.Heard.Single());
        }

        // ML-23: a temporary exit (secret exit behavior) is listed and walkable until it closes
        [Fact]
        public void TemporaryExit_IsListedAndWalkable_UntilItExpires()
        {
            var s = NewScene();
            Assert.True(s.Hall.OpenTemporaryExit(new Exit { Name = "up", DestinationId = "t.garden" }, s.Clock.Now.AddMinutes(1), null));
            Type(s.Ann, "look");
            Assert.Contains("up", s.Ann.Heard.Single());
            s.Ann.Heard.Clear();
            Type(s.Ann, "up");
            Assert.Same(s.Garden, s.Ann.CurrentLocation);
        }

        // ML-24 (COM-F1 shape: keyword typed with a capital; expected the same as lower case)
        [Theory]
        [InlineData("Look")]
        [InlineData("LOOK")]
        [InlineData("Look at lamp")]
        public void Look_MixedCaseKeyword_Works(string line)
        {
            var s = NewScene();
            s.Hall.Items.Add(Thing("a brass lamp", "lamp"));
            Type(s.Ann, line);
            Assert.Single(s.Ann.Heard);
        }

        // ML-25: an exit name typed with a capital walks (its parse handler ignores the text)
        [Theory]
        [InlineData("North")]
        [InlineData("N")]
        public void Move_ExitTypedWithACapital_Walks(string line)
        {
            var s = NewScene();
            Type(s.Ann, line);
            Assert.Same(s.Cellar, s.Ann.CurrentLocation);
        }
    }
}
