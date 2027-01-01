using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2027-01-01 #1: room features (specs/ROOM_FILES.md 4.4 and 4.6, specs/WORLD_CLOCK.md, specs/ROOM_LIGHT.md section 3). A feature is a described,
    // matchable thing in a room that is not an item (a table, a statue). The creator writes it in an area file; `import` stores it; players `look` at it and see its
    // room line in the room description. Everything goes through the real commands: a creator types `import t` / `export area t` (real ImportCommand and ExportCommand
    // over in-memory repositories and a temporary content directory), the live rooms are built from the stored documents the way the repository builds them, and real
    // Players type lines into Player.DataReceivedHandler. Cases are listed in docs/integration-tests/room-features.md (ids RF-nn are in the test comments).
    // No Mongo, no network.
    [Collection("World construction")]
    public class RoomFeaturesIntegrationTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "rf-" + Guid.NewGuid().ToString("N"));

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

        private sealed class SetClock : IClock
        {
            public DateTime Now { get; set; }
        }

        private sealed class TestWorld : World
        {
            public readonly SyncRoomRepo Rooms;
            public TestWorld(IClock clock, SyncRoomRepo rooms) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { Rooms = rooms; }
            public override Room GetRoom(string roomId) { return Rooms.Get(roomId); }
        }

        private class Person : Player
        {
            public readonly List<string> Heard = new List<string>();
            public Person(World world, CommandQueue queue) : base(world, queue, new FakePlayerRepo()) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
            public string All { get { return string.Join("\n", Heard); } }
        }

        private class Scene
        {
            public SetClock Clock;
            public TestWorld World;
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public FakeAreaRepository Areas = new FakeAreaRepository();
            public Person Cy, Ann;   // Cy is a creator, Ann is a plain player; both start in the hall once it exists
        }

        // Game hour h of day 1 (one game hour is 60 real seconds).
        private static DateTime Hour(int h) { return WorldClock.Epoch.AddSeconds(WorldClock.MinutesPerDay + h * WorldClock.MinutesPerHour); }

        private const string Area = @"
area:
  schema_version: 1
  prefix: t
  name: Test land
rooms:
  - key: hall
    short: a hall
    long: A plain hall.
    coords: {x: 0, y: 0, z: 0}
    exits:
      - {dir: north, to: study, reverse: south}
    features:
      - short: a heavy oak table
        long: The table is scarred by years of use.
        room_line: A heavy oak table stands against the far wall.
        handles: [table]
        adjectives: [oak, heavy]
        plurals: [tables]
      - short: a marble statue
        long: A statue of a forgotten king.
        nightDescription: A pale statue glimmers in the dark.
        handles: [statue]
      - short: a brass bell
        long: A small brass bell.
        room_line: A brass bell hangs by the door.
        handles: [bell]
  - key: study
    short: a study
    long: A study.
    coords: {x: 0, y: 1, z: 0}
    features:
      - short: a reading table
        long: A narrow table with a lamp.
        handles: [table]
";

        private Scene NewScene(int hour = 12, string yaml = Area)
        {
            var s = new Scene { Clock = new SetClock { Now = Hour(hour) } };
            s.World = new TestWorld(s.Clock, s.Rooms);
            Directory.CreateDirectory(_dir);
            var settings = new WorldSettings { ContentDirectory = _dir };
            var queue = (CommandQueue)typeof(World).GetField("_commandQueue", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(s.World);
            s.World.CreatorCommands.Commands["import"] = new ImportCommand(s.Rooms, settings, s.Areas, new FakeItemTemplateRepository(), new FakeNpcTemplateRepository());
            s.World.CreatorCommands.Commands["export"] = new ExportCommand(s.Rooms, settings, s.Areas, new FakeNpcTemplateRepository());
            File.WriteAllText(Path.Combine(_dir, "t.yaml"), yaml);
            // The creator and the player wait in a lobby outside the area; the import makes the hall and the study.
            var lobby = new Room(s.Rooms) { Id = "x.lobby", ShortDescription = "a lobby", LongDescription = "A lobby." };
            s.Rooms.Insert(lobby);
            s.Cy = Join(s, queue, "Cy", lobby, true);
            s.Ann = Join(s, queue, "Ann", lobby, false);
            return s;
        }

        private static Person Join(Scene s, CommandQueue queue, string name, Room room, bool creator)
        {
            var p = new Person(s.World, queue) { Id = "p." + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            p.Roles.Creator = creator;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            room.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            return p;
        }

        private static string Type(Person p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); return p.All; }

        // The live room the repository would hand out for a stored document (the importer stores documents; a room is loaded when someone first needs it).
        private static Room Load(Scene s, string id)
        {
            Room room = BsonSerializer.Deserialize<Room>(s.Rooms.Stored[id]);
            s.Rooms.Cache[id] = room;
            room.RebuildExitCommands();
            return room;
        }

        private static void ImportAndStand(Scene s)
        {
            string report = Type(s.Cy, "import t");
            Assert.StartsWith("t: Import complete: 2 inserted", report);
            Room hall = Load(s, "t.hall"); Load(s, "t.study");
            Move(s.Cy, hall); Move(s.Ann, hall);
            s.Cy.Heard.Clear(); s.Ann.Heard.Clear();
        }

        private static void Move(Person p, Room to)
        {
            p.CurrentLocation.ExitRoom(p, "");
            to.EnterRoom(p, "");
            p.CurrentLocation = to; p.CurrentLocationId = to.Id;
        }

        private static string FirstLine(string text) { return text.Split('\n')[0].TrimEnd('\r'); }

        // ---------------------------------------------------------------- the file becomes features a player can see

        // RF-01
        [Fact]
        public void Import_StoresTheFeatures_InFileOrder_WithTheirTextAndNouns()
        {
            var s = NewScene();
            Assert.StartsWith("t: Import complete: 2 inserted", Type(s.Cy, "import t"));
            var stored = s.Rooms.Stored["t.hall"]["Features"].AsBsonArray;
            Assert.Equal(new[] { "a heavy oak table", "a marble statue", "a brass bell" }, stored.Select(f => f["ShortDescription"].AsString).ToArray());
            var table = stored[0].AsBsonDocument;
            Assert.Equal("The table is scarred by years of use.", table["LongDescription"].AsString);
            Assert.Equal("A heavy oak table stands against the far wall.", table["RoomLine"].AsString);
            Assert.Equal(new[] { "table" }, table["Handles"].AsBsonArray.Select(v => v.AsString).ToArray());
            Assert.Equal(new[] { "oak", "heavy" }, table["Adjectives"].AsBsonArray.Select(v => v.AsString).ToArray());
            Assert.Equal(new[] { "tables" }, table["Plurals"].AsBsonArray.Select(v => v.AsString).ToArray());
            Assert.True(stored[1]["RoomLine"].IsBsonNull);
            Assert.Equal("A pale statue glimmers in the dark.", stored[1]["NightDescription"].AsString);
        }

        // RF-02
        [Fact]
        public void LookAtAFeature_ByHandleAdjectiveOrPlural_ShowsItsLongText_AndOthersHearNothing()
        {
            var s = NewScene();
            ImportAndStand(s);
            foreach (string line in new[] { "look table", "look at table", "l table", "examine table", "exa oak table", "look heavy table", "look tables", "look TABLE" })
            {
                Assert.Equal("The table is scarred by years of use.", Type(s.Ann, line));
            }
            Assert.Equal("A statue of a forgotten king.", Type(s.Ann, "look statue"));
            Assert.Empty(s.Cy.Heard);
        }

        // RF-03
        [Fact]
        public void TheRoomDescription_AppendsTheRoomLines_AfterTheLongText_InFeatureOrder_SeparatedBySpaces_AndSkipsFeaturesWithNone()
        {
            var s = NewScene();
            ImportAndStand(s);
            string text = Type(s.Ann, "look");
            Assert.Equal("a hall (t.hall)", FirstLine(text));
            Assert.Contains("\nA plain hall. A heavy oak table stands against the far wall. A brass bell hangs by the door.\r\n", text);
            Assert.DoesNotContain("statue", text);          // no room_line: the statue adds nothing to the room text
            Assert.DoesNotContain("scarred", text);          // the long text is only for look <feature>
        }

        // RF-04
        [Fact]
        public void LookAtAFeatureThatIsNotInTheRoom_SaysThereIsNoSuchThing_AndTheSameWordInAnotherRoomFindsItsOwnFeature()
        {
            var s = NewScene();
            ImportAndStand(s);
            Assert.Equal("There is no dragon to look at.", Type(s.Ann, "look dragon"));
            Type(s.Ann, "north");
            Assert.Equal("There is no statue to look at.", Type(s.Ann, "look statue"));
            Assert.Equal("A narrow table with a lamp.", Type(s.Ann, "look table"));   // the study's own table, not the hall's
        }

        // RF-05
        [Fact]
        public void AFeatureAndAnItemWithTheSameHandle_BothAreShownByLook_FeatureAfterTheItem()
        {
            var s = NewScene();
            ImportAndStand(s);
            s.World.Rooms.Get("t.hall").Items.Add(new InventoryItem { Id = "i.table", ShortDescription = "a toy table", LongDescription = "A tiny toy table.", Handles = new List<string> { "table" }, Weight = 1 });
            Assert.Equal("A tiny toy table.\r\nThe table is scarred by years of use.", Type(s.Ann, "look table"));
        }

        // RF-06
        [Fact]
        public void AFeatureIsNotAnItem_GetAndTakeFindNothing_AndTheFeatureStaysInTheRoom()
        {
            var s = NewScene();
            ImportAndStand(s);
            string said = Type(s.Ann, "get table");
            Assert.Equal("You can't get any table.", said);
            Assert.Empty(s.Ann.Inventory);
            Assert.Equal(3, s.World.Rooms.Get("t.hall").Features.Count);
            Assert.Equal("The table is scarred by years of use.", Type(s.Ann, "look table"));
            Assert.Empty(s.Cy.Heard);
        }

        // ---------------------------------------------------------------- night, light

        // RF-10
        [Fact]
        public void ANightDescription_ReplacesTheLongText_OnlyAtNight_AndAFeatureWithNoneKeepsItsLongText()
        {
            var s = NewScene(12);
            ImportAndStand(s);
            Assert.Equal("A statue of a forgotten king.", Type(s.Ann, "look statue"));
            s.Clock.Now = Hour(22);
            Assert.Equal("A pale statue glimmers in the dark.", Type(s.Ann, "look statue"));
            Assert.Equal("The table is scarred by years of use.", Type(s.Ann, "look table"));
            s.Clock.Now = Hour(5);
            Assert.Equal("A pale statue glimmers in the dark.", Type(s.Ann, "look statue"));
            s.Clock.Now = Hour(7);
            Assert.Equal("A statue of a forgotten king.", Type(s.Ann, "look statue"));
        }

        // RF-11
        [Fact]
        public void TheRoomLine_IsTheSameByDayAndByNight()
        {
            var s = NewScene(12);
            ImportAndStand(s);
            string day = Type(s.Ann, "look");
            s.Clock.Now = Hour(22);
            string night = Type(s.Ann, "look");
            Assert.Contains("A heavy oak table stands against the far wall.", night);
            Assert.Contains("A brass bell hangs by the door.", night);
            Assert.Equal(day, night);   // the hall has no night description and a light of 120 (indoor)
        }

        // RF-12
        [Theory]
        [InlineData(0)]
        [InlineData(250)]
        public void InARoomThatIsTooDarkOrTooBright_TheRoomShowsNoFeatureLines_ButLookAtAFeatureByNameStillWorks(int light)
        {
            var s = NewScene();
            ImportAndStand(s);
            s.World.Rooms.Get("t.hall").Light = (byte)light;
            string room = Type(s.Ann, "look");
            Assert.DoesNotContain("table", room);
            Assert.DoesNotContain("bell", room);
            Assert.Equal("The table is scarred by years of use.", Type(s.Ann, "look table"));   // ROOM_LIGHT 3: a thing named is shown as before
        }

        // ---------------------------------------------------------------- re-import: the file is the definition

        // RF-20
        [Fact]
        public void ReImport_ReplacesTheLongAndRoomLine_ClearsARoomLineTheFileOmits_AndTheLiveRoomTakesIt()
        {
            var s = NewScene();
            ImportAndStand(s);
            string changed = Area
                .Replace("The table is scarred by years of use.", "The table is new and shiny.")
                .Replace("        room_line: A heavy oak table stands against the far wall.\n", "")
                .Replace("A brass bell hangs by the door.", "A brass bell hangs above the door.");
            File.WriteAllText(Path.Combine(_dir, "t.yaml"), changed);
            string report = Type(s.Cy, "import t");
            Assert.StartsWith("t: Import complete: 0 inserted, 1 updated, 1 unchanged", report);
            Assert.Equal("The table is new and shiny.", Type(s.Ann, "look table"));
            string room = Type(s.Ann, "look");
            Assert.Contains("A plain hall. A brass bell hangs above the door.\r\n", room);
            Assert.DoesNotContain("oak table stands", room);
            Assert.True(s.Rooms.Stored["t.hall"]["Features"].AsBsonArray[0]["RoomLine"].IsBsonNull);
        }

        // RF-21
        [Fact]
        public void ReImport_RemovesAFeatureThatLeftTheFile_AddsANewOne_AndKeepsTheOthers()
        {
            var s = NewScene();
            ImportAndStand(s);
            string changed = Area.Replace(@"      - short: a brass bell
        long: A small brass bell.
        room_line: A brass bell hangs by the door.
        handles: [bell]
", @"      - short: a stone font
        long: A font of grey stone.
        room_line: A stone font stands in the corner.
        handles: [font]
");
            Assert.NotEqual(Area, changed);
            File.WriteAllText(Path.Combine(_dir, "t.yaml"), changed);
            Assert.StartsWith("t: Import complete: 0 inserted, 1 updated, 1 unchanged", Type(s.Cy, "import t"));
            Assert.Equal("There is no bell to look at.", Type(s.Ann, "look bell"));
            Assert.Equal("A font of grey stone.", Type(s.Ann, "look font"));
            Assert.Equal("The table is scarred by years of use.", Type(s.Ann, "look table"));
            Assert.Contains("A stone font stands in the corner.", Type(s.Ann, "look"));
            Assert.Equal(3, s.Rooms.Stored["t.hall"]["Features"].AsBsonArray.Count);
        }

        // RF-22
        [Fact]
        public void ReImport_OfTheSameFile_WritesNothing_AndFeatureOrderIsKept()
        {
            var s = NewScene();
            ImportAndStand(s);
            int upserts = s.Rooms.Upserts;
            var before = s.Rooms.Stored["t.hall"].DeepClone();
            Assert.Equal("t: Import complete: 0 inserted, 0 updated, 2 unchanged, 0 orphaned.", Type(s.Cy, "import t"));
            Assert.Equal(upserts, s.Rooms.Upserts);
            Assert.Equal(before, s.Rooms.Stored["t.hall"]);
        }

        // ---------------------------------------------------------------- export and the round trip

        // RF-30
        [Fact]
        public void Export_WritesRoomLineAndNightDescriptionOnlyWhenSet_AndImportExportImportIsStable()
        {
            var s = NewScene();
            ImportAndStand(s);
            File.Delete(Path.Combine(_dir, "t.yaml"));
            Assert.Equal("Exported 2 room(s) to " + Path.Combine(_dir, "t.yaml"), Type(s.Cy, "export area t"));
            string yaml = File.ReadAllText(Path.Combine(_dir, "t.yaml"));
            Assert.Equal(2, yaml.Split(new[] { "room_line:" }, StringSplitOptions.None).Length - 1);   // table and bell, not the statue or the study table
            Assert.Equal(1, yaml.Split(new[] { "nightDescription:" }, StringSplitOptions.None).Length - 1);
            Assert.Contains("A pale statue glimmers in the dark.", yaml);
            var before = s.Rooms.Stored.ToDictionary(p => p.Key, p => p.Value.DeepClone());

            var s2 = NewScene(12, yaml);
            Assert.StartsWith("t: Import complete: 2 inserted", Type(s2.Cy, "import t"));
            foreach (string id in new[] { "t.hall", "t.study" })
            {
                Assert.Equal(before[id]["Features"], s2.Rooms.Stored[id]["Features"]);
            }
            File.Delete(Path.Combine(_dir, "t.yaml"));
            Type(s2.Cy, "export area t");
            Assert.Equal(yaml, File.ReadAllText(Path.Combine(_dir, "t.yaml")));   // export after import gives the same text
        }

        // RF-31
        [Fact]
        public void AFeatureSurvivesTheStoredDocument_AndTheNounsStillMatchAfterTheRoomIsLoadedAgain()
        {
            var s = NewScene();
            ImportAndStand(s);
            Room again = BsonSerializer.Deserialize<Room>(s.Rooms.Stored["t.hall"]);
            Assert.Equal(3, again.Features.Count);
            Assert.Equal("a heavy oak table", again.Features[0].ShortDescription);
            Assert.Equal("A pale statue glimmers in the dark.", again.Features[1].NightDescription);
            // the room as the world keeps it (Room.Save writes the whole room): the same features come back
            BsonDocument written = s.World.Rooms.Get("t.hall").ToBsonDocument();
            Assert.Equal(s.Rooms.Stored["t.hall"]["Features"], written["Features"]);
        }

        // ---------------------------------------------------------------- refusals at import

        // RF-40
        [Fact]
        public void Import_RefusesAFeatureWithNoLongText_NoShort_OrAnUnknownKey_AndWritesNothing()
        {
            foreach (string broken in new[] {
                Area.Replace("        long: A small brass bell.\n", ""),
                Area.Replace("      - short: a brass bell\n", "      - long: A bell.\n        handles: [bell]\n      - short: a brass bell\n"),
                Area.Replace("        handles: [bell]\n", "        handles: [bell]\n        colour: brass\n") })
            {
                var s = NewScene(12, broken);
                string report = Type(s.Cy, "import t");
                Assert.StartsWith("t: Import failed with ", report);
                Assert.Contains("error", report);
                Assert.Empty(s.Rooms.Stored.Keys.Where(k => k.StartsWith("t.")));
                Assert.Empty(s.Areas.Items);
                Dispose();
            }
        }

        // RF-41
        [Fact]
        public void Import_RefusesTwoFeaturesOfOneRoomWithTheSameShort_AndSaysWhichRoom()
        {
            var s = NewScene(12, Area.Replace("short: a brass bell", "short: a heavy oak table"));
            string report = Type(s.Cy, "import t");
            Assert.StartsWith("t: Import failed with ", report);
            Assert.Contains("hall", report);
            Assert.Empty(s.Rooms.Stored.Keys.Where(k => k.StartsWith("t.")));
        }

        // RF-42
        [Fact]
        public void TheDeprecatedDetailKey_StillImports_AsTheLongText_AndWinsOverLong_WithAWarningOnlyWhenBothAreGiven()
        {
            var alone = NewScene(12, Area.Replace("        long: A small brass bell.\n", "        detail: A small brass bell, very old.\n"));
            string report = Type(alone.Cy, "import t");
            Assert.StartsWith("t: Import complete: 2 inserted", report);
            Assert.DoesNotContain("detail merged", report);
            Move(alone.Ann, Load(alone, "t.hall")); alone.Ann.Heard.Clear();
            Assert.Equal("A small brass bell, very old.", Type(alone.Ann, "look bell"));
            Dispose();

            var both = NewScene(12, Area.Replace("        long: A small brass bell.\n", "        long: A small brass bell.\n        detail: A small brass bell, very old.\n"));
            report = Type(both.Cy, "import t");
            Assert.StartsWith("t: Import complete: 2 inserted", report);
            Assert.Contains("feature a brass bell: detail merged into long; remove detail", report);
            Move(both.Ann, Load(both, "t.hall")); both.Ann.Heard.Clear();
            Assert.Equal("A small brass bell, very old.", Type(both.Ann, "look bell"));
        }
    }
}
