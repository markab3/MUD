using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Events;
using MUD.Core.GameObjects;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-23 #3: day, night and light the way a player meets them. Typed lines go into Player.DataReceivedHandler of real Players in
    // real Rooms of a real World (a World subclass that reads rooms from a dictionary); the world's real heartbeat (World.doHeartbeat, which polls the
    // WorldClock, announces the sun and raises world.sun) is driven by stepping a settable clock in two second beats. Cases are listed in
    // docs/integration-tests/day-night-and-light.md (ids DN-nn). No Mongo, no network, no sleeping.
    [Collection("World construction")]
    public class DayNightLightIntegrationTests
    {
        private sealed class SetClock : IClock
        {
            public DateTime Now { get; set; }
        }

        private sealed class TestWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        private sealed class Observed : IEventObserver
        {
            public readonly List<GameEvent> Events = new List<GameEvent>();
            public void Observe(GameEvent gameEvent) { Events.Add(gameEvent); }
        }

        private class DnPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public DnPlayer(World world) : base(world, new CommandQueue(new FakeClock()), new FakePlayerRepo()) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public TestWorld World;
            public SetClock Clock;
            public Room Street, Lane, Hall;
            public DnPlayer Ann, Bob, Cy;
        }

        private const string TooDark = "It is too dark here and you are unable to see anything.";

        // Real time of game hour h and game minute m of game day d (one game hour is 60 real seconds).
        private static DateTime Real(int day, int hour, int minute = 0)
        {
            return WorldClock.Epoch.AddSeconds(day * WorldClock.MinutesPerDay + hour * WorldClock.MinutesPerHour + minute);
        }

        private static Room NewRoom(TestWorld world, string id, string shortDescription, string longDescription, bool outside)
        {
            var room = new Room(new FakeRoomRepo()) { Id = id, ShortDescription = shortDescription, LongDescription = longDescription, Outside = outside };
            world.Rooms[id] = room;
            return room;
        }

        private static DnPlayer Join(Scene s, string name, Room room)
        {
            var p = new DnPlayer(s.World) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        // Street (outside) --north--> Hall (indoors) and back south; Lane (outside) is a second outside room. Ann in the street, Bob in the hall, Cy in the lane.
        private Scene NewScene(int day = 1, int hour = 12, int minute = 0)
        {
            var s = new Scene { Clock = new SetClock { Now = Real(day, hour, minute) } };
            s.World = new TestWorld(s.Clock);
            s.Street = NewRoom(s.World, "t.street", "a street", "A sunny street.", true);
            s.Lane = NewRoom(s.World, "t.lane", "a lane", "A sunny lane.", true);
            s.Hall = NewRoom(s.World, "t.hall", "a hall", "A fine hall.", false);
            s.Street.Exits.Add(new Exit { Name = "north", DestinationId = "t.hall" });
            s.Hall.Exits.Add(new Exit { Name = "south", DestinationId = "t.street" });
            s.Ann = Join(s, "Ann", s.Street); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Lane);
            foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); }
            return s;
        }

        private static void Type(DnPlayer p, string line) { p.DataReceivedHandler(null, line); }

        // One heartbeat of the world, as the game loop does it.
        private static void Beat(World world)
        {
            typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(world, new object[] { null });
        }

        // The first beat (remembers the time, announces nothing), then a beat at the given time.
        private static void BeatAcross(Scene s, DateTime before, DateTime after)
        {
            s.Clock.Now = before; Beat(s.World);
            s.Clock.Now = after; Beat(s.World);
        }

        private static string Said(DnPlayer p, string line)
        {
            p.Heard.Clear();
            Type(p, line);
            return p.Heard.Single();
        }

        // DN-01
        [Theory]
        [InlineData(0, "It is 0:00 in the game, and it is night.")]
        [InlineData(5, "It is 5:00 in the game, and it is night.")]
        [InlineData(6, "It is 6:00 in the game, and it is day.")]
        [InlineData(12, "It is 12:00 in the game, and it is day.")]
        [InlineData(17, "It is 17:00 in the game, and it is day.")]
        [InlineData(18, "It is 18:00 in the game, and it is night.")]
        [InlineData(23, "It is 23:00 in the game, and it is night.")]
        public void Time_TypedByAPlayer_SaysTheHourAndDayOrNight(int hour, string expected)
        {
            var s = NewScene(1, hour, 30);
            Assert.Equal(expected, Said(s.Ann, "time"));
            Assert.Equal(expected, Said(s.Bob, "time")); // indoors too
            Assert.Empty(s.Cy.Heard); // private
        }

        // DN-02
        [Fact]
        public void Time_FollowsTheRealClock_AndTheKeywordTakesCapitals()
        {
            var s = NewScene(1, 17, 59);
            Assert.Equal("It is 17:00 in the game, and it is day.", Said(s.Ann, "time"));
            s.Clock.Now = Real(1, 18, 0);
            Assert.Equal("It is 18:00 in the game, and it is night.", Said(s.Ann, "Time"));
            s.Clock.Now = Real(2, 6, 0);
            Assert.Equal("It is 6:00 in the game, and it is day.", Said(s.Ann, "TIME"));
        }

        // DN-03
        [Fact]
        public void Sunset_ToldToPlayersInOutsideRooms_NotIndoors_AndOnlyOnce()
        {
            var s = NewScene();
            BeatAcross(s, Real(1, 17, 59), Real(1, 18, 1));
            Assert.Equal(new[] { Room.DefaultSunsetMessage }, s.Ann.Heard);
            Assert.Equal(new[] { Room.DefaultSunsetMessage }, s.Cy.Heard);
            Assert.Empty(s.Bob.Heard);
            Beat(s.World); Beat(s.World);
            Assert.Single(s.Ann.Heard);
        }

        // DN-04
        [Fact]
        public void Sunrise_ToldToPlayersInOutsideRooms_NotIndoors()
        {
            var s = NewScene();
            BeatAcross(s, Real(1, 5, 59), Real(1, 6, 1));
            Assert.Equal(new[] { Room.DefaultSunriseMessage }, s.Ann.Heard);
            Assert.Equal(new[] { Room.DefaultSunriseMessage }, s.Cy.Heard);
            Assert.Empty(s.Bob.Heard);
        }

        // DN-05
        [Fact]
        public void Sun_OwnMessagesReplaceTheDefault_PerRoom_AndEmptyMeansTheDefault()
        {
            var s = NewScene();
            s.Street.SunsetMessage = "Gold light fades from the street."; s.Street.SunriseMessage = "Cocks crow over the street.";
            s.Lane.SunsetMessage = ""; s.Lane.SunriseMessage = "";
            BeatAcross(s, Real(1, 17, 59), Real(1, 18, 1));
            s.Clock.Now = Real(2, 5, 59); Beat(s.World); // 4 h later: a gap, nothing announced, only remembered
            s.Clock.Now = Real(2, 6, 1); Beat(s.World);
            Assert.Equal(new[] { "Gold light fades from the street.", "Cocks crow over the street." }, s.Ann.Heard);
            Assert.Equal(new[] { Room.DefaultSunsetMessage, Room.DefaultSunriseMessage }, s.Cy.Heard);
        }

        // DN-06
        [Fact]
        public void TwoGameDays_OfTwoSecondBeats_GiveEachOutsidePlayerTheMessagesInOrder_AndTheEventsMatch()
        {
            var s = NewScene(1, 12, 0);
            var observed = new Observed();
            s.World.Events.AddObserver(observed);
            DateTime start = s.Clock.Now;
            Beat(s.World);
            for (int i = 1; i <= 1440; i++) // 48 game hours in 2 s beats: 2 sunsets (hour 18 and 42) and 2 sunrises (30 and 54)
            {
                s.Clock.Now = start.AddSeconds(2 * i);
                Beat(s.World);
                s.World.Events.Pump();
            }
            Assert.Equal(new[] { Room.DefaultSunsetMessage, Room.DefaultSunriseMessage, Room.DefaultSunsetMessage, Room.DefaultSunriseMessage }, s.Ann.Heard);
            Assert.Equal(s.Ann.Heard, s.Cy.Heard);
            Assert.Empty(s.Bob.Heard);
            var raised = observed.Events.Where(e => e.Name == EventNames.SunCrossing).Select(e => (string)e.Payload["crossing"]).ToArray();
            Assert.Equal(new[] { "sunset", "sunrise", "sunset", "sunrise" }, raised);
        }

        // DN-07
        [Fact]
        public void TheFirstBeat_RemembersTheTimeOnly_EvenJustAfterTheBoundary()
        {
            var s = NewScene(1, 18, 0);
            Beat(s.World);
            Assert.Empty(s.Ann.Heard);
            Assert.Equal("It is 18:00 in the game, and it is night.", Said(s.Ann, "time"));
        }

        // DN-08
        [Fact]
        public void AStallOverOneGameHour_AnnouncesNothing_AndTheNextCrossingIsAnnouncedAsUsual()
        {
            var s = NewScene();
            BeatAcross(s, Real(1, 17, 30), Real(1, 19, 0)); // sunset inside the gap
            Assert.Empty(s.Ann.Heard);
            Assert.Equal("It is 19:00 in the game, and it is night.", Said(s.Ann, "time"));
            s.Ann.Heard.Clear();
            s.Clock.Now = Real(1, 19, 0).AddSeconds(2); Beat(s.World);
            s.Clock.Now = Real(2, 5, 59); Beat(s.World); // second gap
            s.Clock.Now = Real(2, 6, 1); Beat(s.World);
            Assert.Equal(new[] { Room.DefaultSunriseMessage }, s.Ann.Heard);
        }

        // DN-09
        [Fact]
        public void TheClockGoingBack_AnnouncesNothing()
        {
            var s = NewScene();
            BeatAcross(s, Real(1, 18, 30), Real(1, 17, 50));
            Assert.Empty(s.Ann.Heard);
            Assert.Equal("It is 17:00 in the game, and it is day.", Said(s.Ann, "time"));
        }

        // DN-10
        [Fact]
        public void APlayerWhoWalksIndoorsBeforeSunset_IsNotTold_AndOneWhoWalksOutIsToldAtTheNextCrossing()
        {
            var s = NewScene();
            s.Clock.Now = Real(1, 17, 59); Beat(s.World);
            Type(s.Ann, "north"); // street -> hall
            Type(s.Bob, "south"); // hall -> street
            Assert.Same(s.Hall, s.Ann.CurrentLocation);
            Assert.Same(s.Street, s.Bob.CurrentLocation);
            s.Ann.Heard.Clear(); s.Bob.Heard.Clear();
            s.Clock.Now = Real(1, 18, 1); Beat(s.World);
            Assert.Empty(s.Ann.Heard);
            Assert.Equal(new[] { Room.DefaultSunsetMessage }, s.Bob.Heard);
        }

        // DN-11
        [Fact]
        public void AnOutsideRoom_GoesDarkAtSunset_AndBrightAgainAtSunrise_ForALookTypedByThePlayer()
        {
            var s = NewScene();
            BeatAcross(s, Real(1, 17, 58), Real(1, 17, 59));
            Assert.StartsWith("a street (t.street)\r\nA sunny street.", Said(s.Ann, "look"));
            s.Clock.Now = Real(1, 18, 1); Beat(s.World);
            s.Ann.Heard.Clear();
            Assert.Equal(TooDark, Said(s.Ann, "look")); // light 120 - 100 = 20 at night
            BeatAcross(s, Real(2, 5, 58), Real(2, 5, 59));
            Assert.Equal(TooDark, Said(s.Ann, "look"));
            s.Clock.Now = Real(2, 6, 1); Beat(s.World);
            Assert.StartsWith("a street (t.street)\r\nA sunny street.", Said(s.Ann, "look"));
        }

        // DN-12
        [Fact]
        public void AnIndoorRoom_IsNotDarkenedByNight_AndShowsItsNightDescription()
        {
            var s = NewScene(1, 23, 0);
            s.Hall.NightDescription = "A hall lit only by embers.";
            string text = Said(s.Bob, "look");
            Assert.Contains("A hall lit only by embers.", text);
            Assert.DoesNotContain("A fine hall.", text);
            s.Clock.Now = Real(2, 9, 0);
            text = Said(s.Bob, "look");
            Assert.Contains("A fine hall.", text);
            Assert.DoesNotContain("embers", text);
        }

        // DN-13
        [Fact]
        public void WalkingOutIntoTheNightStreet_ShowsOnlyTheTooDarkSentence_AndTheNightDescriptionWhenLightAllowsIt()
        {
            var s = NewScene(1, 22, 0);
            Type(s.Bob, "south");
            Assert.Same(s.Street, s.Bob.CurrentLocation);
            Assert.Equal(TooDark, s.Bob.Heard.Single());
            // a lit outside room at night: light 200 drops to 100, so the night description is shown
            s.Lane.Light = 200; s.Lane.NightDescription = "A lane under the moon.";
            string text = Said(s.Cy, "look");
            Assert.Contains("A lane under the moon.", text);
            Assert.DoesNotContain("A sunny lane.", text);
        }

        // DN-14
        [Fact]
        public void AFeature_LooksDifferentAtNight_ByTypedLook_AndTheRoomLineDoesNot()
        {
            var s = NewScene(1, 12, 0);
            s.Hall.Features.Add(new Feature { ShortDescription = "a window", Handles = new List<string> { "window" }, LongDescription = "A bright window.", NightDescription = "A black window.", RoomLine = "A window." });
            Assert.Equal("A bright window.", Said(s.Bob, "look window"));
            s.Clock.Now = Real(1, 23, 0);
            Assert.Equal("A black window.", Said(s.Bob, "look window"));
            Assert.Contains("A window.", Said(s.Bob, "look")); // the room line is unchanged
            s.Clock.Now = Real(2, 7, 0);
            Assert.Equal("A bright window.", Said(s.Bob, "look at window"));
        }

        // DN-15
        [Fact]
        public void LookingAtAFeature_InADarkOutsideRoom_AtNight_IsNotHiddenByTheLight()
        {
            var s = NewScene(1, 23, 0);
            s.Street.Features.Add(new Feature { ShortDescription = "a well", Handles = new List<string> { "well" }, LongDescription = "A stone well.", NightDescription = "A dark stone well.", RoomLine = "A well." });
            Assert.Equal(TooDark, Said(s.Ann, "look"));
            Assert.Equal("A dark stone well.", Said(s.Ann, "look well")); // ROOM_LIGHT section 3: looking at a thing by name is not changed
        }

        // DN-16
        [Fact]
        public void ARoomWithNoNightDescription_ShowsTheDayDescriptionAtNight()
        {
            var s = NewScene(1, 23, 0);
            Assert.Contains("A fine hall.", Said(s.Bob, "look"));
        }

        // DN-17
        [Fact]
        public void APlayerWithNoLocation_DoesNotStopTheOthersBeingToldAtSunset()
        {
            var s = NewScene();
            var lost = Join(s, "Lost", s.Street);
            lost.CurrentLocation = null; lost.CurrentLocationId = null;
            foreach (var p in new[] { lost, s.Ann, s.Cy }) { p.Heard.Clear(); }
            BeatAcross(s, Real(1, 17, 59), Real(1, 18, 1));
            Assert.Empty(lost.Heard);
            Assert.Equal(new[] { Room.DefaultSunsetMessage }, s.Ann.Heard);
            Assert.Equal(new[] { Room.DefaultSunsetMessage }, s.Cy.Heard);
        }

        // DN-18
        [Fact]
        public void TheGameTime_DoesNotDependOnTheKindOfTheRealClock_LocalAndUtcAgree()
        {
            var utc = Real(3, 18, 30);
            var s = NewScene();
            s.Clock.Now = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            string asUtc = Said(s.Ann, "time");
            s.Clock.Now = DateTime.SpecifyKind(utc.ToLocalTime(), DateTimeKind.Local);
            string asLocal = Said(s.Ann, "time");
            Assert.Equal("It is 18:00 in the game, and it is night.", asUtc);
            Assert.Equal(asUtc, asLocal);
        }

        // DN-19
        [Fact]
        public void TwoWorldsOnTheSameRealTime_AgreeOnTheGameTime_AsAfterARestart()
        {
            var a = NewScene(5, 9, 0);
            var b = NewScene(5, 9, 0);
            Assert.Equal(Said(a.Ann, "time"), Said(b.Ann, "time"));
        }

        // DN-20
        [Fact]
        public void ASunEvent_HasNoParties_AndRaisesNothingWhenNoCrossingHappens()
        {
            var s = NewScene();
            var observed = new Observed();
            s.World.Events.AddObserver(observed);
            BeatAcross(s, Real(1, 10, 0), Real(1, 10, 30));
            s.World.Events.Pump();
            Assert.Empty(observed.Events.Where(e => e.Name == EventNames.SunCrossing));
            s.Clock.Now = Real(1, 17, 59); Beat(s.World);
            s.Clock.Now = Real(1, 18, 1); Beat(s.World);
            s.World.Events.Pump();
            var raised = Assert.Single(observed.Events.Where(e => e.Name == EventNames.SunCrossing));
            Assert.Equal("sunset", raised.Payload["crossing"]);
            Assert.Empty(raised.Parties);
        }
    }
}
