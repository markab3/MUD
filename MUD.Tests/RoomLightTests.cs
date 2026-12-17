using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Import;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Room light level (specs/ROOM_LIGHT.md): stored byte, effective light with the world clock, the one seeing check, YAML and Mongo.
    [Collection("World construction")]
    public class RoomLightTests
    {
        private sealed class SetClock : IClock
        {
            public DateTime Now { get; set; } = WorldClock.Epoch;
        }

        private class Hearer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public Hearer(World world, string name) : base(world, null, new FakePlayerRepo()) { Id = "p." + name; PlayerName = name; ShortDescription = name; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        // One game hour is 60 real seconds; day 1 hour h.
        private static World NewWorld(int hour)
        {
            var clock = new SetClock { Now = WorldClock.Epoch.AddSeconds(WorldClock.MinutesPerDay + hour * WorldClock.MinutesPerHour) };
            return new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock);
        }

        private static Room NewRoom(byte light, bool outside)
        {
            var room = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A fine hall.", Light = light, Outside = outside };
            room.Exits.Add(new Exit { Name = "north", DestinationId = "t.other" });
            room.Items.Add(new InventoryItem { ShortDescription = "a brass lamp" });
            return room;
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

        [Fact]
        public void ARoomIsAverageLitByDefault()
        {
            Assert.Equal(120, new Room(new FakeRoomRepo()).Light);
            Assert.Equal(120, Room.DefaultLight);
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(29, false)]
        [InlineData(30, true)]
        [InlineData(120, true)]
        [InlineData(210, true)]
        [InlineData(211, false)]
        [InlineData(255, false)]
        public void TheDescriptionIsShownOnlyFromThirtyToTwoHundredTen(int light, bool seen)
        {
            var world = NewWorld(12);
            var room = NewRoom((byte)light, false);
            var ann = Put(world, room, "ann");
            string text = room.Examine(ann);
            Assert.Equal(seen, text.Contains("A fine hall."));
            if (light < 30) { Assert.Equal("It is too dark here and you are unable to see anything.", text); }
            if (light > 210) { Assert.Equal("It is too bright here and you are unable to see anything.", text); }
        }

        [Fact]
        public void TooDarkOrTooBrightHidesTheExitsTheLivingsAndTheItemsToo()
        {
            var world = NewWorld(12);
            var room = NewRoom(10, false);
            var ann = Put(world, room, "ann");
            Put(world, room, "bob");
            Assert.Equal(Room.TooDarkMessage, room.Examine(ann));
            room.Light = 250;
            Assert.Equal(Room.TooBrightMessage, room.Examine(ann));
            room.Light = 120;
            string seen = room.Examine(ann);
            Assert.Contains("north", seen);
            Assert.Contains("bob", seen);
            Assert.Contains("a brass lamp", seen);
        }

        [Fact]
        public void AnOutsideRoomIsDarkerAtNightThanByDay_AndNotBelowZero()
        {
            var day = NewWorld(12).WorldClock;
            var night = NewWorld(22).WorldClock;
            Room outside = NewRoom(120, true);
            Assert.Equal(120, outside.EffectiveLight(day));
            Assert.Equal(20, outside.EffectiveLight(night));
            Assert.Equal(0, NewRoom(60, true).EffectiveLight(night));
        }

        [Fact]
        public void AnIndoorRoomIgnoresTheClock()
        {
            var night = NewWorld(22).WorldClock;
            Assert.Equal(120, NewRoom(120, false).EffectiveLight(night));
        }

        [Fact]
        public void AnOutsideRoomIsTooDarkToSeeAtNightButNotByDay_AndAnIndoorOneIsNot()
        {
            var dayWorld = NewWorld(12);
            var nightWorld = NewWorld(22);
            Room outside = NewRoom(120, true);
            Room indoor = NewRoom(120, false);
            Assert.Contains("A fine hall.", outside.Examine(Put(dayWorld, outside, "ann")));
            Assert.Equal(Room.TooDarkMessage, outside.Examine(Put(nightWorld, outside, "bob")));
            Assert.Contains("A fine hall.", indoor.Examine(Put(nightWorld, indoor, "cat")));
        }

        [Fact]
        public void TheLookCommandAndEnteringARoomShowTheSentence()
        {
            var world = NewWorld(12);
            var room = NewRoom(5, false);
            var ann = Put(world, room, "ann");
            var look = new LookCommand();
            look.DoCommand(ann, look.ParseCommand(ann, "look"));
            Assert.Equal(Room.TooDarkMessage, ann.Heard.Last());

            ann.Heard.Clear();
            room.Light = 255;
            ann.MoveToRoom(room, "leaves.", null);
            Assert.Equal(Room.TooBrightMessage, ann.Heard.Last());
        }

        // ---- stored and in files ----

        private const string Area = @"
area:
  schema_version: 1
  prefix: t
  name: Test
rooms:
  - key: cave
    short: a cave
    long: A cave.
    light: 10
  - key: hall
    short: a hall
    long: A hall.
";

        [Fact]
        public void TheImporterStoresTheLightOnlyWhenNot120_AndAFileWithoutItClearsIt()
        {
            var store = new FakeStore();
            var result = new AreaImporter(store).Import(Area);
            Assert.True(result.Success, string.Join("; ", result.Errors));
            Assert.Equal(10, store.Docs["t.cave"]["Light"].ToInt32());
            Assert.False(store.Docs["t.hall"].Contains("Light"));

            var again = new AreaImporter(store).Import(Area.Replace("    light: 10\n", "").Replace("    light: 10\r\n", ""));
            Assert.True(again.Success, string.Join("; ", again.Errors));
            Assert.Equal(120, store.Docs["t.cave"]["Light"].ToInt32());
        }

        [Fact]
        public void ALightOf120InTheFileIsStoredAsNothing()
        {
            var store = new FakeStore();
            Assert.True(new AreaImporter(store).Import(Area.Replace("light: 10", "light: 120")).Success);
            Assert.False(store.Docs["t.cave"].Contains("Light"));
        }

        [Theory]
        [InlineData("256")]
        [InlineData("-1")]
        [InlineData("1.5")]
        [InlineData("bright")]
        public void ALightOutsideZeroTo255OrNotWholeIsRefused(string value)
        {
            var result = new AreaImporter(new FakeStore()).Import(Area.Replace("light: 10", "light: " + value));
            Assert.False(result.Success);
            Assert.Contains(result.Errors, e => e.Contains("'light' must be a whole number from 0 to 255."));
        }

        [Fact]
        public void ExportThenImportKeepsTheLight_AndTheDefaultIsNotWritten()
        {
            var store = new FakeStore();
            var importer = new AreaImporter(store);
            Assert.True(importer.Import(Area).Success);
            var exported = new AreaExporter(store).ExportArea("t");
            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Contains("light: 10", exported.Yaml);
            Assert.Equal(1, exported.Yaml.Split("light:").Length - 1);
            var before = store.UpsertCount;
            var reimport = importer.Import(exported.Yaml);
            Assert.True(reimport.Success, string.Join("; ", reimport.Errors));
            Assert.Equal(before, store.UpsertCount);
        }

        [Fact]
        public void TheRoomIsStoredWithTheLightOnlyWhenNot120_AndOldRoomsLoadAs120()
        {
            Assert.False(new Room(new FakeRoomRepo()) { Id = "t.a" }.ToBsonDocument().Contains("Light"));
            var doc = new Room(new FakeRoomRepo()) { Id = "t.b", Light = 255 }.ToBsonDocument();
            Assert.Equal(255, doc["Light"].ToInt32());
            Assert.Equal(255, MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Room>(doc).Light);
            var old = new BsonDocument { { "_id", "t.old" }, { "ShortDescription", "o" }, { "LongDescription", "O." } };
            Assert.Equal(120, MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Room>(old).Light);
        }

        [Fact]
        public void ApplyDefinitionCopiesTheLightToTheLiveRoom()
        {
            var live = new Room(new FakeRoomRepo()) { Id = "t.a" };
            live.ApplyDefinition(new Room(new FakeRoomRepo()) { Id = "t.a", Light = 3 });
            Assert.Equal(3, live.Light);
        }
    }
}
