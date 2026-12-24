using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Areas;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-24 #3: area import and export (specs/ROOM_FILES.md; HelpText of the creator commands `import` and `export`).
    // A typed line goes into Player.DataReceivedHandler of a real creator Player in a real Room of a real World. The world's creator command source gets
    // the real ImportCommand and ExportCommand, built (as the DI container builds them) on in-memory repositories (SyncRoomRepo with a live room cache,
    // FakeAreaRepository, ...) and a content directory under a temporary path. No Mongo, no network.
    // Cases are listed in docs/integration-tests/area-import-export.md (ids IE-nn are in the test comments).
    [Collection("World construction")]
    public class AreaImportExportIntegrationTests : IDisposable
    {
        private readonly FakeClock _clock = new FakeClock();
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "ie-" + Guid.NewGuid().ToString("N"));

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

        private sealed class TestWorld : World
        {
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
        }

        private class Talker : Player
        {
            public readonly List<string> Heard = new List<string>();
            public Talker(World world, CommandQueue queue) : base(world, queue, new FakePlayerRepo()) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public TestWorld World;
            public SyncRoomRepo Rooms;
            public FakeAreaRepository Areas;
            public FakeNpcTemplateRepository Npcs;
            public Talker Ann, Bob;   // Ann is a creator, Bob is not
            public string Dir;
        }

        private const string Area = @"
area:
  schema_version: 1
  prefix: t
  name: Test land
  description: A small test area.
rooms:
  - key: hall
    short: a hall
    long: |
      A plain hall.
    coords: {x: 0, y: 0, z: 0}
    exits:
      - {dir: north, to: study, reverse: south}
    features:
      - short: a table
        long: A table.
        handles: [table]
  - key: study
    short: a study
    long: A study.
    coords: {x: 0, y: 1, z: 0}
";

        private Scene NewScene(bool contentDirectory = true)
        {
            var s = new Scene { World = new TestWorld(_clock), Rooms = new SyncRoomRepo(), Areas = new FakeAreaRepository(), Npcs = new FakeNpcTemplateRepository() };
            s.Dir = contentDirectory ? _dir : null;
            if (contentDirectory) { Directory.CreateDirectory(_dir); }
            var settings = new WorldSettings { ContentDirectory = s.Dir };
            var queue = (CommandQueue)typeof(World).GetField("_commandQueue", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(s.World);
            // The same commands the container makes, on the in-memory repositories. A live hall is cached, as it is when someone stands in it.
            var imp = new ImportCommand(s.Rooms, settings, s.Areas, new FakeItemTemplateRepository(), s.Npcs);
            var exp = new ExportCommand(s.Rooms, settings, s.Areas, s.Npcs);
            s.World.CreatorCommands.Commands["import"] = imp;
            s.World.CreatorCommands.Commands["export"] = exp;
            s.Ann = Join(s, "Ann", queue, true); s.Bob = Join(s, "Bob", queue, false);
            Clear(s);
            return s;
        }

        private static Talker Join(Scene s, string name, CommandQueue queue, bool creator)
        {
            var room = new Room(new FakeRoomRepo()) { Id = "x.lobby", ShortDescription = "a lobby", LongDescription = "A lobby." };
            var p = new Talker(s.World, queue) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            p.Roles.Creator = creator;
            room.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        private static void Clear(Scene s) { s.Ann.Heard.Clear(); s.Bob.Heard.Clear(); }

        private static List<string> Say(Talker p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); return p.Heard.ToList(); }

        private void WriteFile(string prefix, string yaml) { Directory.CreateDirectory(_dir); File.WriteAllText(Path.Combine(_dir, prefix + ".yaml"), yaml); }

        // ---- access and syntax ----

        // IE-01
        [Theory]
        [InlineData("import t")]
        [InlineData("export area t")]
        public void ANonCreator_CannotUseImportOrExport_AndNothingIsWritten(string line)
        {
            var s = NewScene();
            WriteFile("t", Area);
            var heard = Say(s.Bob, line);
            Assert.DoesNotContain(heard, h => h.Contains("Import complete") || h.Contains("Exported"));
            Assert.Empty(s.Rooms.Stored);
            Assert.Equal(Area, File.ReadAllText(Path.Combine(_dir, "t.yaml")));   // the file is as it was; nothing was written
        }

        // IE-02
        [Theory]
        [InlineData("import", "Syntax: import <area> [dry] [replace]")]
        [InlineData("import t fast", "Syntax: import <area> [dry] [replace]")]
        [InlineData("import t dry dry", "Syntax: import <area> [dry] [replace]")]
        [InlineData("import t dry replace dry", "Syntax: import <area> [dry] [replace]")]
        [InlineData("export", "Syntax: export area <prefix>  |  export room <full key>")]
        [InlineData("export area", "Syntax: export area <prefix>  |  export room <full key>")]
        [InlineData("export thing t", "Syntax: export area <prefix>  |  export room <full key>")]
        [InlineData("export area t extra", "Syntax: export area <prefix>  |  export room <full key>")]
        public void WrongSyntax_ShowsTheSyntaxLine_AndWritesNothing(string line, string expected)
        {
            var s = NewScene();
            WriteFile("t", Area);
            Assert.Equal(expected, Assert.Single(Say(s.Ann, line)));
            Assert.Empty(s.Rooms.Stored);
            Assert.Empty(s.Areas.Items);
        }

        // IE-03
        [Fact]
        public void Import_NameThatIsNotAPrefix_OrWithNoFile_OrWithNoContentDirectory_IsRefused()
        {
            var s = NewScene();
            Assert.Equal("Invalid area name. Use the area prefix, e.g. 'tower_of_aellioc'.", Assert.Single(Say(s.Ann, "import ../etc")));
            Assert.Equal("Invalid area name. Use the area prefix, e.g. 'tower_of_aellioc'.", Assert.Single(Say(s.Ann, "import T.x")));
            Assert.Equal("No such area file: " + Path.Combine(_dir, "nosuch.yaml"), Assert.Single(Say(s.Ann, "import nosuch")));
            var none = NewScene(false);
            Assert.Equal("No content directory is configured (WorldSettings:ContentDirectory).", Assert.Single(Say(none.Ann, "import t")));
            Assert.Equal("No content directory is configured (WorldSettings:ContentDirectory).", Assert.Single(Say(none.Ann, "export area t")));
            Assert.Empty(s.Rooms.Stored);
        }

        // ---- import ----

        // IE-04
        [Fact]
        public void Import_InsertsRooms_SynthesizesTheReverseExit_AndCreatesTheAreaRecord()
        {
            var s = NewScene();
            WriteFile("t", Area);
            var heard = Say(s.Ann, "import t");
            Assert.Equal("t: Import complete: 2 inserted, 0 updated, 0 unchanged, 0 orphaned.", heard[0]);
            Assert.Contains("  created the area record for 't'.", heard);
            Assert.Contains("  insert t.hall", heard);
            Assert.Contains("  insert t.study", heard);
            Assert.Equal(new[] { "t.hall", "t.study" }, s.Rooms.Stored.Keys.OrderBy(k => k).ToArray());
            BsonDocument hall = s.Rooms.Stored["t.hall"], study = s.Rooms.Stored["t.study"];
            Assert.Equal("t", hall["Area"].AsString);
            Assert.Equal("a hall", hall["ShortDescription"].AsString);
            Assert.Equal("t.study", hall["Exits"].AsBsonArray.Single()["DestinationId"].AsString);
            Assert.Equal("north", hall["Exits"].AsBsonArray.Single()["Name"].AsString);
            Assert.Equal("south", study["Exits"].AsBsonArray.Single()["Name"].AsString);   // the reverse exit
            Assert.Equal("t.hall", study["Exits"].AsBsonArray.Single()["DestinationId"].AsString);
            Assert.Empty(hall["Items"].AsBsonArray);
            Area record = s.Areas.Get("t");
            Assert.Equal("Test land", record.Name);
            Assert.Equal("A small test area.", record.Description);
            Assert.Empty(s.Bob.Heard);
        }

        // IE-05
        [Fact]
        public void ImportDry_ReportsThePlan_AndWritesNothing_NoRoomsNoAreaRecord()
        {
            var s = NewScene();
            WriteFile("t", Area);
            var heard = Say(s.Ann, "import t dry");
            Assert.Equal("t: Dry run: 2 inserted, 0 updated, 0 unchanged, 0 orphaned.", heard[0]);
            Assert.Contains("  insert t.hall", heard);
            Assert.Empty(s.Rooms.Stored);
            Assert.Empty(s.Areas.Items);
            Assert.Equal(0, s.Rooms.Upserts);
        }

        // IE-06
        [Fact]
        public void ImportingTheSameFileAgain_ChangesNothing_AndWritesNothing()
        {
            var s = NewScene();
            WriteFile("t", Area);
            Say(s.Ann, "import t");
            int upserts = s.Rooms.Upserts;
            var snapshot = s.Rooms.Stored.ToDictionary(p => p.Key, p => p.Value.DeepClone());
            var heard = Say(s.Ann, "import t");
            Assert.Equal("t: Import complete: 0 inserted, 0 updated, 2 unchanged, 0 orphaned.", Assert.Single(heard));
            Assert.Equal(upserts, s.Rooms.Upserts);
            foreach (var p in snapshot) { Assert.Equal(p.Value, s.Rooms.Stored[p.Key]); }
        }

        // IE-07
        [Fact]
        public void ReImport_UpdatesDefinitionFields_ButKeepsItemsAndOtherState_AndRefreshesTheLiveRoom()
        {
            var s = NewScene();
            WriteFile("t", Area);
            Say(s.Ann, "import t");
            // State that is not in the file: an item on the floor and a field unknown to the importer. A live hall is cached.
            s.Rooms.Stored["t.hall"]["Items"] = new BsonArray { new BsonDocument { { "_id", "i1" }, { "ShortDescription", "a coin" } } };
            s.Rooms.Stored["t.hall"]["RuntimeNote"] = "kept";
            var live = new Room(s.Rooms) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A plain hall.\n" };
            s.Rooms.Cache["t.hall"] = live;
            WriteFile("t", Area.Replace("short: a hall", "short: a grand hall"));
            var heard = Say(s.Ann, "import t");
            Assert.Equal("t: Import complete: 0 inserted, 1 updated, 1 unchanged, 0 orphaned.", heard[0]);
            Assert.Contains(heard, h => h.StartsWith("  update t.hall (") && h.Contains("ShortDescription"));
            Assert.Equal("a grand hall", s.Rooms.Stored["t.hall"]["ShortDescription"].AsString);
            Assert.Equal("a coin", s.Rooms.Stored["t.hall"]["Items"].AsBsonArray.Single()["ShortDescription"].AsString);
            Assert.Equal("kept", s.Rooms.Stored["t.hall"]["RuntimeNote"].AsString);
            Assert.Equal("a grand hall", s.Rooms.Cache["t.hall"].ShortDescription);   // the live room took the new text
        }

        // IE-08
        [Fact]
        public void ImportOfAnInvalidFile_ReportsEveryError_AndWritesNothing()
        {
            var s = NewScene();
            WriteFile("t", Area.Replace("to: study", "to: nowhere").Replace("key: study", "key: hall"));
            var heard = Say(s.Ann, "import t");
            Assert.StartsWith("t: Import failed with ", heard[0]);
            Assert.EndsWith(" error(s); nothing was written.", heard[0]);
            Assert.True(heard.Count(h => h.StartsWith("  error: ")) >= 2, string.Join("\n", heard));
            Assert.Empty(s.Rooms.Stored);
            Assert.Empty(s.Areas.Items);
            WriteFile("bad", "this: is: not: valid: [yaml");
            var bad = Say(s.Ann, "import bad");
            Assert.Contains("Import failed", bad[0]);
            Assert.Empty(s.Rooms.Stored);
        }

        // IE-09
        [Fact]
        public void RoomsRemovedFromTheFile_AreReportedAsOrphans_AndKept()
        {
            var s = NewScene();
            WriteFile("t", Area);
            Say(s.Ann, "import t");
            WriteFile("t", Area.Substring(0, Area.IndexOf("  - key: study")).Replace("    exits:\n      - {dir: north, to: study, reverse: south}", "    exits: []"));
            var heard = Say(s.Ann, "import t");
            Assert.True(heard[0] == "t: Import complete: 0 inserted, 1 updated, 0 unchanged, 1 orphaned.", string.Join("\n", heard));   // the hall lost its exit; the study is not in the file
            Assert.Contains("  orphaned (kept): t.study", heard);
            Assert.True(s.Rooms.Stored.ContainsKey("t.study"));
        }

        // IE-10
        [Fact]
        public void AnExistingAreaRecord_IsNeverOverwrittenByTheFile()
        {
            var s = NewScene();
            s.Areas.With("t", "Edited on the web", "Edited description");
            WriteFile("t", Area);
            var heard = Say(s.Ann, "import t");
            Assert.DoesNotContain(heard, h => h.Contains("created the area record"));
            Assert.Equal("Edited on the web", s.Areas.Get("t").Name);
            Assert.Equal("Edited description", s.Areas.Get("t").Description);
        }

        // IE-11
        [Fact]
        public void Import_SkipsAStoredBehaviorEntry_AndReplaceFlagReplacesIt()
        {
            var s = NewScene();
            string withBehavior = Area.Replace("    features:\n      - short: a table", "    behaviors:\n      - hook: living.enter\n        module: temple\n        type: DesertTempleTrap\n        priority: 5\n        schema_version: 2\n        config:\n          damage: 3\n    features:\n      - short: a table");
            WriteFile("t", withBehavior);
            var first = Say(s.Ann, "import t");
            Assert.True(first[0].StartsWith("t: Import complete: 2 inserted"), string.Join("\n", first));
            WriteFile("t", withBehavior.Replace("damage: 3", "damage: 9"));
            var skipped = Say(s.Ann, "import t");
            Assert.True(skipped.Any(h => h.Contains("already exists; skipped.") && h.Contains("Use 'import <area> replace' to replace stored entries.")), string.Join("\n", skipped));
            string storedAfterSkip = s.Rooms.Stored["t.hall"]["behaviors"].ToJson();
            Assert.Contains("3", storedAfterSkip);
            Assert.DoesNotContain("9", storedAfterSkip);
            var replaced = Say(s.Ann, "import t replace");
            Assert.True(replaced.Any(h => h.Contains("behavior (") && h.Contains("replaced.")), string.Join("\n", replaced));
            Assert.Contains("9", s.Rooms.Stored["t.hall"]["behaviors"].ToJson());
        }

        // ---- export ----

        private void Build(Scene s, string yaml = null) { WriteFile("t", yaml ?? Area); Say(s.Ann, "import t"); File.Delete(Path.Combine(_dir, "t.yaml")); Clear(s); }

        // IE-12
        [Fact]
        public void ExportArea_WritesTheFileFromTheStore_WithTheAreaRecordHeader_AndNoState()
        {
            var s = NewScene();
            Build(s);
            s.Rooms.Stored["t.hall"]["Items"] = new BsonArray { new BsonDocument { { "_id", "i1" }, { "ShortDescription", "a floor coin" } } };
            var heard = Say(s.Ann, "export area t");
            string path = Path.Combine(_dir, "t.yaml");
            Assert.Equal("Exported 2 room(s) to " + path, Assert.Single(heard));
            string yaml = File.ReadAllText(path);
            Assert.Contains("prefix: t", yaml);
            Assert.Contains("Test land", yaml);
            Assert.Contains("A small test area.", yaml);
            Assert.Contains("key: hall", yaml);
            Assert.Contains("key: study", yaml);
            Assert.DoesNotContain("floor coin", yaml);
            // written without a byte order mark
            Assert.NotEqual(0xEF, File.ReadAllBytes(path)[0]);
        }

        // IE-13
        [Fact]
        public void ExportArea_NeverOverwritesAnExistingFile_AndRefusesAnUnknownOrInvalidArea()
        {
            var s = NewScene();
            Build(s);
            WriteFile("t", "keep me");
            var heard = Say(s.Ann, "export area t");
            Assert.Equal("Not overwriting existing file: " + Path.Combine(_dir, "t.yaml") + ". Move it aside and export again.", Assert.Single(heard));
            Assert.Equal("keep me", File.ReadAllText(Path.Combine(_dir, "t.yaml")));
            var none = Say(s.Ann, "export area nothing");
            Assert.Equal("Export failed; nothing was written.", none[0]);
            Assert.Equal("  error: No rooms belong to area 'nothing'.", none[1]);
            Assert.False(File.Exists(Path.Combine(_dir, "nothing.yaml")));
            var invalid = Say(s.Ann, "export area Bad.Name");
            Assert.Equal("Export failed; nothing was written.", invalid[0]);
            Assert.Contains("is not a valid area prefix", invalid[1]);
        }

        // IE-14
        [Fact]
        public void ExportRoom_ShowsOneRoomsYaml_AndWritesNoFile_AndRefusesAnUnknownRoom()
        {
            var s = NewScene();
            Build(s);
            var heard = Say(s.Ann, "export room t.hall");
            Assert.True(heard.Count > 3);
            string all = string.Join("\n", heard);
            Assert.Contains("key: hall", all);
            Assert.Contains("a hall", all);
            Assert.False(File.Exists(Path.Combine(_dir, "t.yaml")));
            var none = Say(s.Ann, "export room t.nothing");
            Assert.Equal("Export failed; nothing was written.", none[0]);
            Assert.StartsWith("  error: ", none[1]);
        }

        // ---- round trips ----

        // IE-15
        [Fact]
        public void ImportThenExportThenImportIntoAFreshStore_GivesTheSameRooms_AndNoChange()
        {
            var s = NewScene();
            string rich = Area.Replace("    coords: {x: 0, y: 0, z: 0}", "    coords: {x: 0, y: 0, z: 0}\n    light: 200\n    outside: true\n    nightDescription: A dark hall.\n    handles: [hall]\n    adjectives: [grand]");
            WriteFile("t", rich);
            var first = Say(s.Ann, "import t");
            Assert.True(first[0].StartsWith("t: Import complete: 2 inserted"), string.Join("\n", first));
            File.Delete(Path.Combine(_dir, "t.yaml"));
            Assert.Equal("Exported 2 room(s) to " + Path.Combine(_dir, "t.yaml"), Assert.Single(Say(s.Ann, "export area t")));
            // Import the exported file into a second, empty store and compare the stored rooms.
            var s2 = NewScene();
            var again = Say(s2.Ann, "import t");
            Assert.StartsWith("t: Import complete: 2 inserted", again[0]);
            foreach (var key in new[] { "t.hall", "t.study" })
            {
                foreach (var f in MUD.Core.Import.AreaImporter.DefinitionFields)
                {
                    Assert.True(s.Rooms.Stored[key].GetValue(f, BsonNull.Value).ToJson() == s2.Rooms.Stored[key].GetValue(f, BsonNull.Value).ToJson(), key + " field " + f);
                }
            }
            // And the exported file imports again with no change.
            Assert.Equal("t: Import complete: 0 inserted, 0 updated, 2 unchanged, 0 orphaned.", Assert.Single(Say(s2.Ann, "import t")));
        }

        // IE-16
        [Fact]
        public void ExportCarriesLightOutsideAndNightText_AndTheDefaultLightIsOmitted()
        {
            var s = NewScene();
            string rich = Area.Replace("    coords: {x: 0, y: 0, z: 0}", "    coords: {x: 0, y: 0, z: 0}\n    light: 200\n    outside: true\n    nightDescription: A dark hall.");
            Build(s, rich);
            Say(s.Ann, "export area t");
            string yaml = File.ReadAllText(Path.Combine(_dir, "t.yaml"));
            Assert.Contains("light: 200", yaml);
            Assert.Contains("outside: true", yaml);
            Assert.Contains("A dark hall.", yaml);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(yaml, "light:"));   // the study has the default 120, so no key
        }

        // IE-17
        [Fact]
        public void AShopRoom_ExportsItsTypeAndPrices_AndImportsBackUnchanged()
        {
            var s = NewScene();
            string shop = Area.Replace("    coords: {x: 0, y: 1, z: 0}", "    coords: {x: 0, y: 1, z: 0}\n    type: shop\n    shop: {sellPercent: 120, buyPercent: 40}");
            Build(s, shop);
            Assert.Contains("Shop", s.Rooms.GetRawDocument("t.study")["_t"].ToJson());   // stored with the shop class name
            Say(s.Ann, "export area t");
            string yaml = File.ReadAllText(Path.Combine(_dir, "t.yaml"));
            Assert.Contains("type: shop", yaml);
            Assert.Contains("sellPercent: 120", yaml);
            Assert.Contains("buyPercent: 40", yaml);
            Assert.Equal("t: Import complete: 0 inserted, 0 updated, 2 unchanged, 0 orphaned.", Assert.Single(Say(s.Ann, "import t")));
        }
    }
}
