using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Events;
using MUD.Core.GameObjects;
using MUD.Core.Import;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // The world clock (specs/WORLD_CLOCK.md): game time from the real clock, sunrise and sunset crossings on the heartbeat, who is told,
    // night descriptions on look, and the room flag and descriptions through area files. Fakes only, no Mongo, no sleeping.
    [Collection("World construction")]
    public class WorldClockTests
    {
        // A clock the test sets, in UTC so the result does not depend on the machine's time zone.
        private sealed class SetClock : IClock
        {
            public DateTime Now { get; set; } = WorldClock.Epoch;
        }

        // One game hour is 60 real seconds.
        private static DateTime Real(int day, int hour, int minute = 0)
        {
            return WorldClock.Epoch.AddSeconds(day * WorldClock.MinutesPerDay + hour * WorldClock.MinutesPerHour + minute);
        }

        private class Hearer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public Hearer(World world, string name) : base(world, null, new FakePlayerRepo()) { Id = "p." + name; PlayerName = name; ShortDescription = name; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        // ---- the clock ----

        [Fact]
        public void ADayIsTwentyFourRealMinutesAndAnHourIsOne()
        {
            Assert.Equal(1440, WorldClock.MinutesPerDay);
            var clock = new SetClock { Now = Real(0, 0) };
            var world = new WorldClock(clock);
            clock.Now = Real(0, 0).AddMinutes(1);
            Assert.Equal(1, world.Now.Hour);
            clock.Now = Real(0, 0).AddMinutes(24);
            Assert.Equal(0, world.Now.Hour);
            Assert.Equal(0, world.Now.Minute);
        }

        [Fact]
        public void AGameMinuteIsOneRealSecond()
        {
            var clock = new SetClock { Now = Real(0, 5, 59) };
            var world = new WorldClock(clock);
            Assert.Equal(5, world.Now.Hour);
            Assert.Equal(59, world.Now.Minute);
            clock.Now = clock.Now.AddSeconds(1);
            Assert.Equal(6, world.Now.Hour);
            Assert.Equal(0, world.Now.Minute);
        }

        [Fact]
        public void TheEpochIsHourZero_AndTheHourNeverLeavesZeroToTwentyThree()
        {
            var clock = new SetClock { Now = WorldClock.Epoch };
            var world = new WorldClock(clock);
            Assert.Equal(0, world.Now.Hour);
            Assert.Equal(0, world.Now.Minute);
            for (int second = 0; second < 3 * WorldClock.MinutesPerDay; second += 7)
            {
                clock.Now = WorldClock.Epoch.AddSeconds(second);
                Assert.InRange(world.Now.Hour, 0, 23);
                Assert.InRange(world.Now.Minute, 0, 59);
            }
        }

        [Fact]
        public void TwoClocksOnTheSameRealTimeAgree_SoARestartKeepsTheGameTime()
        {
            var clock = new SetClock { Now = Real(12345, 17, 42) };
            var before = new WorldClock(clock).Now;
            var afterRestart = new WorldClock(clock).Now;
            Assert.Equal(17, before.Hour);
            Assert.Equal(42, before.Minute);
            Assert.Equal(before.Hour, afterRestart.Hour);
            Assert.Equal(before.Minute, afterRestart.Minute);
        }

        [Fact]
        public void AFakeClockMovesTheGameTime()
        {
            var clock = new SetClock { Now = Real(3, 10) };
            var world = new WorldClock(clock);
            Assert.Equal(10, world.Now.Hour);
            clock.Now = Real(3, 23, 30);
            Assert.Equal(23, world.Now.Hour);
            Assert.Equal(30, world.Now.Minute);
        }

        [Theory]
        [InlineData(0, true)]
        [InlineData(5, true)]
        [InlineData(6, false)]
        [InlineData(12, false)]
        [InlineData(17, false)]
        [InlineData(18, true)]
        [InlineData(23, true)]
        public void NightRunsFromSunsetToSunrise(int hour, bool night)
        {
            var world = new WorldClock(new SetClock { Now = Real(1, hour) });
            Assert.Equal(night, world.IsNight);
        }

        [Fact]
        public void SunriseIsHourSixAndSunsetIsHourEighteen()
        {
            Assert.Equal(6, WorldClock.SunriseHour);
            Assert.Equal(18, WorldClock.SunsetHour);
        }

        [Fact]
        public void ForTimeOfDayGivesTheNightTextAtNightOnlyWhenThereIsOne()
        {
            var clock = new SetClock { Now = Real(0, 20) };
            var world = new WorldClock(clock);
            Assert.Equal("night", world.ForTimeOfDay("day", "night"));
            Assert.Equal("day", world.ForTimeOfDay("day", null));
            Assert.Equal("day", world.ForTimeOfDay("day", ""));
            clock.Now = Real(0, 9);
            Assert.Equal("day", world.ForTimeOfDay("day", "night"));
        }

        // ---- crossings ----

        [Fact]
        public void ASunsetIsReportedOnceWhenTheHeartbeatCrossesHourEighteen()
        {
            var clock = new SetClock { Now = Real(2, 17, 59) };
            var world = new WorldClock(clock);
            Assert.Null(world.Poll()); // the first poll only remembers the time
            clock.Now = Real(2, 18, 1);
            Assert.Equal(SunCrossing.Sunset, world.Poll());
            clock.Now = Real(2, 18, 3);
            Assert.Null(world.Poll());
        }

        [Fact]
        public void ASunriseIsReportedOnceWhenTheHeartbeatCrossesHourSix()
        {
            var clock = new SetClock { Now = Real(2, 5, 59) };
            var world = new WorldClock(clock);
            world.Poll();
            clock.Now = Real(2, 6, 1);
            Assert.Equal(SunCrossing.Sunrise, world.Poll());
            clock.Now = Real(2, 6, 3);
            Assert.Null(world.Poll());
        }

        [Fact]
        public void NothingIsReportedBetweenTheCrossings()
        {
            var clock = new SetClock { Now = Real(0, 8) };
            var world = new WorldClock(clock);
            world.Poll();
            for (int i = 0; i < 100; i++)
            {
                clock.Now = clock.Now.AddSeconds(2);
                Assert.Null(world.Poll());
            }
        }

        [Fact]
        public void AGapOverTheLimitAnnouncesNothing_NotEvenTheCrossingInsideIt()
        {
            var clock = new SetClock { Now = Real(2, 17, 0) };
            var world = new WorldClock(clock);
            world.Poll();
            clock.Now = Real(2, 19, 0); // two game hours later: the heartbeat was stalled across sunset
            Assert.Null(world.Poll());
            clock.Now = Real(2, 19, 0).AddSeconds(2);
            Assert.Null(world.Poll());
        }

        [Fact]
        public void AfterAGapTheNextCrossingIsAnnouncedAsUsual()
        {
            var clock = new SetClock { Now = Real(2, 10) };
            var world = new WorldClock(clock);
            world.Poll();
            clock.Now = Real(2, 15); // gap
            Assert.Null(world.Poll());
            clock.Now = Real(2, 17, 59);
            world.Poll();
            clock.Now = Real(2, 18, 1);
            Assert.Equal(SunCrossing.Sunset, world.Poll());
        }

        [Fact]
        public void TheClockGoingBackAnnouncesNothing()
        {
            var clock = new SetClock { Now = Real(2, 18, 30) };
            var world = new WorldClock(clock);
            world.Poll();
            clock.Now = Real(2, 17, 30);
            Assert.Null(world.Poll());
        }

        [Fact]
        public void EveryDayHasItsOwnSunriseAndSunset()
        {
            var clock = new SetClock { Now = Real(0, 17, 59) };
            var world = new WorldClock(clock);
            world.Poll();
            var seen = new List<SunCrossing>();
            for (int step = 0; step < 3 * WorldClock.MinutesPerDay; step += 2)
            {
                clock.Now = clock.Now.AddSeconds(2);
                var crossing = world.Poll();
                if (crossing.HasValue) { seen.Add(crossing.Value); }
            }
            Assert.Equal(new[] { SunCrossing.Sunset, SunCrossing.Sunrise, SunCrossing.Sunset, SunCrossing.Sunrise, SunCrossing.Sunset, SunCrossing.Sunrise },
                seen.Take(6).ToArray());
        }

        // ---- who is told, on the world's heartbeat ----

        private sealed class Observed : IEventObserver
        {
            public readonly List<GameEvent> Events = new List<GameEvent>();
            public void Observe(GameEvent gameEvent) { Events.Add(gameEvent); }
        }

        private static void Beat(World world)
        {
            typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(world, new object[] { null });
        }

        private static Room NewRoom(string id, bool outside, string sunset = null, string sunrise = null)
        {
            return new Room(new FakeRoomRepo()) { Id = id, ShortDescription = id, LongDescription = "Long " + id, Outside = outside, SunsetMessage = sunset, SunriseMessage = sunrise };
        }

        private static Hearer Put(World world, Room room, string name)
        {
            var player = new Hearer(world, name);
            world.Players.Add(player);
            room.EnterRoom(player, "x");
            player.CurrentLocation = room;
            player.CurrentLocationId = room.Id;
            player.Heard.Clear();
            return player;
        }

        private static (World World, SetClock Clock) NewWorld(int day, int hour, int minute)
        {
            var clock = new SetClock { Now = Real(day, hour, minute) };
            return (new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock), clock);
        }

        [Fact]
        public void AtSunsetPlayersInOutsideRoomsAreToldTheDefaultText_AndIndoorPlayersAreNot()
        {
            var (world, clock) = NewWorld(1, 17, 59);
            var street = NewRoom("t.street", true);
            var cellar = NewRoom("t.cellar", false);
            var outdoors = Put(world, street, "ann");
            var indoors = Put(world, cellar, "bob");
            Beat(world);
            clock.Now = Real(1, 18, 1);
            Beat(world);

            Assert.Equal(new[] { "The sun slips below the horizon as the day ends." }, outdoors.Heard);
            Assert.Empty(indoors.Heard);
            Beat(world);
            Assert.Single(outdoors.Heard); // once per crossing
        }

        [Fact]
        public void AtSunrisePlayersOutsideAreToldTheDefaultText()
        {
            var (world, clock) = NewWorld(1, 5, 59);
            var outdoors = Put(world, NewRoom("t.street", true), "ann");
            Beat(world);
            clock.Now = Real(1, 6, 1);
            Beat(world);
            Assert.Equal(new[] { "The sun rises to the east and begins a new day." }, outdoors.Heard);
        }

        [Fact]
        public void ARoomsOwnSunsetAndSunriseTextsReplaceTheDefaults_AndEmptyMeansTheDefault()
        {
            var (world, clock) = NewWorld(1, 17, 59);
            var own = Put(world, NewRoom("t.glade", true, "Gold light fades from the glade.", "Birds greet the dawn."), "ann");
            var empty = Put(world, NewRoom("t.field", true, "", ""), "bob");
            Beat(world);
            clock.Now = Real(1, 18, 1);
            Beat(world);
            clock.Now = Real(2, 5, 59);
            Beat(world); // a gap: nothing announced, the time is only remembered
            clock.Now = Real(2, 6, 1);
            Beat(world);

            Assert.Equal(new[] { "Gold light fades from the glade.", "Birds greet the dawn." }, own.Heard);
            Assert.Equal(new[] { Room.DefaultSunsetMessage, Room.DefaultSunriseMessage }, empty.Heard);
        }

        [Fact]
        public void AGapOverTheLimitOnTheHeartbeatTellsNobody()
        {
            var (world, clock) = NewWorld(1, 17, 0);
            var outdoors = Put(world, NewRoom("t.street", true), "ann");
            Beat(world);
            clock.Now = Real(1, 19, 0);
            Beat(world);
            Assert.Empty(outdoors.Heard);
        }

        [Fact]
        public void ACrossingIsRaisedAsAWorldSunEventWithNoParties()
        {
            var (world, clock) = NewWorld(1, 17, 59);
            var observed = new Observed();
            world.Events.AddObserver(observed);
            Beat(world);
            clock.Now = Real(1, 18, 1);
            Beat(world);
            world.Events.Pump();

            var raised = Assert.Single(observed.Events.Where(e => e.Name == EventNames.SunCrossing));
            Assert.Equal("sunset", raised.Payload["crossing"]);
            Assert.Empty(raised.Parties);
        }

        // ---- look at night ----

        private static Room Hall(string night, string featureNight)
        {
            var room = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A sunlit hall.", NightDescription = night };
            room.Features.Add(new Feature { ShortDescription = "a window", Handles = new List<string> { "window" }, LongDescription = "A bright window.", NightDescription = featureNight, RoomLine = "A window." });
            return room;
        }

        [Fact]
        public void LookingAtARoomByDayUsesTheLongDescription()
        {
            var (world, _) = NewWorld(1, 12, 0);
            var room = Hall("A dark hall.", null);
            var ann = Put(world, room, "ann");
            Assert.Contains("A sunlit hall.", room.Examine(ann));
            Assert.DoesNotContain("A dark hall.", room.Examine(ann));
        }

        [Fact]
        public void LookingAtARoomAtNightUsesTheNightDescriptionWhenItHasOne()
        {
            var (world, _) = NewWorld(1, 22, 0);
            var room = Hall("A dark hall.", null);
            var ann = Put(world, room, "ann");
            Assert.Contains("A dark hall.", room.Examine(ann));
            Assert.DoesNotContain("A sunlit hall.", room.Examine(ann));
            Assert.Contains("A window.", room.Examine(ann)); // the feature room line stays
        }

        [Fact]
        public void LookingAtARoomAtNightWithoutANightDescriptionUsesTheLongDescription()
        {
            var (world, _) = NewWorld(1, 22, 0);
            foreach (var none in new string[] { null, "" })
            {
                var room = Hall(none, null);
                var ann = Put(world, room, "ann");
                Assert.Contains("A sunlit hall.", room.Examine(ann));
            }
        }

        [Fact]
        public void TheNightDescriptionOfAnIndoorRoomIsUsedToo()
        {
            var (world, _) = NewWorld(1, 22, 0);
            var room = Hall("A dark hall.", null);
            Assert.False(room.Outside);
            Assert.Contains("A dark hall.", room.Examine(Put(world, room, "ann")));
        }

        [Fact]
        public void LookingAtAFeatureAtNightUsesItsNightDescriptionWhenItHasOne()
        {
            var (world, clock) = NewWorld(1, 12, 0);
            var room = Hall(null, "A black window.");
            var ann = Put(world, room, "ann");
            var window = room.Features.Single();
            Assert.Equal("A bright window.", window.Examine(ann));
            clock.Now = Real(1, 23, 0);
            Assert.Equal("A black window.", window.Examine(ann));
        }

        [Fact]
        public void LookingAtAFeatureAtNightWithoutANightDescriptionUsesItsLongDescription()
        {
            var (world, _) = NewWorld(1, 23, 0);
            var room = Hall(null, null);
            var window = room.Features.Single();
            Assert.Equal("A bright window.", window.Examine(Put(world, room, "ann")));
        }

        [Fact]
        public void TheLookCommandShowsTheNightDescriptionForARoomAndAFeature()
        {
            var (world, _) = NewWorld(1, 23, 0);
            var room = Hall("A dark hall.", "A black window.");
            var ann = Put(world, room, "ann");
            var look = new LookCommand();
            look.DoCommand(ann, look.ParseCommand(ann, "look"));
            Assert.Contains("A dark hall.", ann.Heard.Last());
            ann.Heard.Clear();
            look.DoCommand(ann, look.ParseCommand(ann, "look window"));
            Assert.Equal("A black window.", ann.Heard.Last());
        }

        // ---- the time command ----

        [Theory]
        [InlineData(9, "It is 9:00 in the game, and it is day.")]
        [InlineData(21, "It is 21:00 in the game, and it is night.")]
        public void TheTimeCommandSaysTheHourAndDayOrNight(int hour, string expected)
        {
            var (world, _) = NewWorld(1, hour, 0);
            var ann = Put(world, NewRoom("t.street", true), "ann");
            var time = new TimeCommand(world);
            time.DoCommand(ann, time.ParseCommand(ann, "time"));
            Assert.Equal(expected, ann.Heard.Single());
        }

        // ---- the flag and descriptions in area files ----

        private const string Area = @"
area:
  schema_version: 1
  prefix: t
  name: Test
rooms:
  - key: glade
    short: a glade
    long: A sunny glade.
    nightDescription: A moonlit glade.
    outside: true
    sunsetMessage: Gold light fades.
    sunriseMessage: Birds greet the dawn.
    features:
      - short: a pond
        long: A bright pond.
        nightDescription: A black pond.
        handles: [pond]
  - key: cellar
    short: a cellar
    long: A cellar.
    features:
      - short: a barrel
        long: A barrel.
        handles: [barrel]
";

        [Fact]
        public void TheImporterStoresTheFlagTheNightTextsAndTheMessages_AndOmitsWhatIsUnset()
        {
            var store = new FakeStore();
            var result = new AreaImporter(store).Import(Area);
            Assert.True(result.Success, string.Join("; ", result.Errors));

            var glade = store.Docs["t.glade"];
            Assert.True(glade["Outside"].AsBoolean);
            Assert.Equal("A moonlit glade.", glade["NightDescription"].AsString);
            Assert.Equal("Gold light fades.", glade["SunsetMessage"].AsString);
            Assert.Equal("Birds greet the dawn.", glade["SunriseMessage"].AsString);
            Assert.Equal("A black pond.", glade["Features"][0]["NightDescription"].AsString);

            var cellar = store.Docs["t.cellar"];
            Assert.False(cellar.Contains("Outside"));
            Assert.False(cellar.Contains("NightDescription"));
            Assert.False(cellar.Contains("SunsetMessage"));
            Assert.False(cellar.Contains("SunriseMessage"));
        }

        [Fact]
        public void ImportingAgainWithoutTheKeysClearsTheStoredValues()
        {
            var store = new FakeStore();
            new AreaImporter(store).Import(Area);
            var plain = Area.Replace("    nightDescription: A moonlit glade.\n", "").Replace("    outside: true\n", "")
                .Replace("    sunsetMessage: Gold light fades.\n", "").Replace("    sunriseMessage: Birds greet the dawn.\n", "");
            var result = new AreaImporter(store).Import(plain);
            Assert.True(result.Success, string.Join("; ", result.Errors));
            var glade = store.Docs["t.glade"];
            Assert.False(glade["Outside"].AsBoolean);
            Assert.True(glade["NightDescription"].IsBsonNull);
            Assert.True(glade["SunsetMessage"].IsBsonNull);
        }

        [Fact]
        public void ANightDescriptionFollowsTheLongDescriptionRules()
        {
            var tooLong = Area.Replace("A moonlit glade.", new string('x', RoomRules.MaxLong + 1));
            var result = new AreaImporter(new FakeStore()).Import(tooLong);
            Assert.False(result.Success);
            Assert.Contains(result.Errors, e => e.Contains("night long description must be at most"));
        }

        [Fact]
        public void OutsideMustBeTrueOrFalse()
        {
            var result = new AreaImporter(new FakeStore()).Import(Area.Replace("outside: true", "outside: maybe"));
            Assert.False(result.Success);
            Assert.Contains(result.Errors, e => e.Contains("'outside' must be true or false"));
        }

        [Fact]
        public void ExportThenImportKeepsTheFlagTheNightTextsAndTheMessages()
        {
            var store = new FakeStore();
            var importer = new AreaImporter(store);
            Assert.True(importer.Import(Area).Success);

            var exported = new AreaExporter(store).ExportArea("t");
            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Contains("outside: true", exported.Yaml);
            Assert.Contains("nightDescription: \"A moonlit glade.\"", exported.Yaml);
            Assert.Contains("sunsetMessage: \"Gold light fades.\"", exported.Yaml);

            var before = store.UpsertCount;
            var reimport = importer.Import(exported.Yaml);
            Assert.True(reimport.Success, string.Join("; ", reimport.Errors));
            Assert.Equal(2, reimport.Count(ImportAction.Unchanged));
            Assert.Equal(before, store.UpsertCount);

            // The room that has none of them gets none of the keys in the file.
            int cellarAt = exported.Yaml.IndexOf("key: cellar", StringComparison.Ordinal);
            int gladeAt = exported.Yaml.IndexOf("key: glade", StringComparison.Ordinal);
            var cellarYaml = exported.Yaml.Substring(cellarAt, gladeAt - cellarAt);
            Assert.DoesNotContain("outside", cellarYaml);
            Assert.DoesNotContain("nightDescription", cellarYaml);
        }

        // ---- stored with the room in Mongo ----

        [Fact]
        public void TheRoomIsStoredWithTheFlagOnlyWhenTrue_AndWithTheTextsOnlyWhenSet()
        {
            var plain = new Room(new FakeRoomRepo()) { Id = "t.a", ShortDescription = "a", LongDescription = "A." };
            var doc = plain.ToBsonDocument();
            Assert.False(doc.Contains("Outside"));
            Assert.False(doc.Contains("NightDescription"));
            Assert.False(doc.Contains("SunsetMessage"));
            Assert.False(doc.Contains("SunriseMessage"));

            var set = new Room(new FakeRoomRepo()) { Id = "t.b", ShortDescription = "b", LongDescription = "B.", Outside = true, NightDescription = "Dark.", SunsetMessage = "s", SunriseMessage = "r" };
            doc = set.ToBsonDocument();
            Assert.True(doc["Outside"].AsBoolean);
            Assert.Equal("Dark.", doc["NightDescription"].AsString);

            var back = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Room>(doc);
            Assert.True(back.Outside);
            Assert.Equal("Dark.", back.NightDescription);
            Assert.Equal("s", back.SunsetMessage);
            Assert.Equal("r", back.SunriseMessage);
        }

        [Fact]
        public void AFeatureKeepsItsNightDescriptionInMongo_AndAStoredRoomWithoutTheFieldsLoadsFine()
        {
            var room = Hall("Dark.", "Black.");
            var back = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Room>(room.ToBsonDocument());
            Assert.Equal("Black.", back.Features.Single().NightDescription);

            var old = new BsonDocument { { "_id", "t.old" }, { "ShortDescription", "o" }, { "LongDescription", "O." } };
            var loaded = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Room>(old);
            Assert.False(loaded.Outside);
            Assert.Null(loaded.NightDescription);
        }

        [Fact]
        public void ApplyDefinitionCopiesTheNewFieldsToTheLiveRoom()
        {
            var live = new Room(new FakeRoomRepo()) { Id = "t.a" };
            live.ApplyDefinition(new Room(new FakeRoomRepo()) { Id = "t.a", Outside = true, NightDescription = "Dark.", SunsetMessage = "s", SunriseMessage = "r" });
            Assert.True(live.Outside);
            Assert.Equal("Dark.", live.NightDescription);
            Assert.Equal("s", live.SunsetMessage);
            Assert.Equal("r", live.SunriseMessage);
        }
    }
}
