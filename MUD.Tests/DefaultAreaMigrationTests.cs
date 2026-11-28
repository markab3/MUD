using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using MUD.Core.Areas;
using MUD.Core.Generation.Terrains;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // The default area and the consolidation of sample_area and sample_land into it. No database: an in-memory IMigrationStore
    // (MongoMigrationStore was NOT run here; no MongoDB in the sandbox). The fixture is shaped like the live database (card section D).
    public class DefaultAreaMigrationTests
    {
        private sealed class FakeMigrationStore : IMigrationStore
        {
            public Dictionary<string, Dictionary<string, BsonDocument>> Collections = new Dictionary<string, Dictionary<string, BsonDocument>>();
            public int Writes;

            public Dictionary<string, BsonDocument> Table(string name)
            {
                if (!Collections.TryGetValue(name, out var t)) { Collections[name] = t = new Dictionary<string, BsonDocument>(StringComparer.Ordinal); }
                return t;
            }

            public void Put(string collection, BsonDocument d) { Table(collection)[d["_id"].AsString] = d; }
            public IReadOnlyList<BsonDocument> Docs(string collection) { return Table(collection).Values.Select(d => (BsonDocument)d.DeepClone()).ToList(); }
            public bool Insert(string collection, BsonDocument d) { if (Table(collection).ContainsKey(d["_id"].AsString)) { return false; } Writes++; Table(collection)[d["_id"].AsString] = (BsonDocument)d.DeepClone(); return true; }
            public void Replace(string collection, BsonDocument d) { Writes++; Table(collection)[d["_id"].AsString] = (BsonDocument)d.DeepClone(); }
            public void Delete(string collection, BsonValue id) { Writes++; Table(collection).Remove(id.AsString); }
            public string Snapshot() { return string.Join("|", Collections.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key + ":" + string.Join(",", c.Value.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => d.Value.ToJson())))); }
        }

        private static BsonDocument Room(string id, string area, params (string dir, string to)[] exits)
        {
            return new BsonDocument
            {
                { "_id", id }, { "Area", area }, { "ShortDescription", "a room" },
                { "Exits", new BsonArray(exits.Select(e => new BsonDocument { { "Name", e.dir }, { "DestinationId", e.to } })) },
            };
        }

        private static BsonDocument Hall()
        {
            var hall = Room("sample_area.hall", "sample_area", ("north", "sample_area.study"), ("up", "sample_area.landing"), ("southeast", "sample_area.courtyard"), ("south", "sample_area.entry"));
            hall["behaviors"] = new BsonArray
            {
                new BsonDocument { { "hook", "command.entered" }, { "module", "core" }, { "type", "SecretExit" }, { "priority", 0 },
                    { "config", new BsonDocument { { "to", "sample_area.secret_vault" }, { "dir", "down" }, { "seconds", 30 }, { "also", new BsonArray { "sample_area.landing", "elsewhere.room", 7 } } } }, { "schemaVersion", 1 } },
                new BsonDocument { { "hook", "heartbeat" }, { "module", "core" }, { "type", "SecretExit" }, { "priority", 0 },
                    { "config", new BsonDocument { { "to", "sample_area.secret_vault" }, { "nested", new BsonDocument { { "room", "sample_land.x" } } } } }, { "schemaVersion", 1 } },
            };
            hall["search"] = new BsonDocument { { "entries", new BsonArray {
                new BsonDocument { { "id", "table_search" }, { "target", "table" }, { "reward", new BsonDocument { { "_id", "sample_area.red_robe#1" }, { "templateId", "sample_area.red_robe" }, { "templateVersion", 3 } } } },
                new BsonDocument { { "id", "sample_area.floor_search" }, { "target", "floor" } } } } };
            hall["Features"] = new BsonArray { new BsonDocument { { "_id", "f1" }, { "TemplateId", "sample_land.boulder" }, { "TemplateVersion", 1 } } };
            return hall;
        }

        private static BsonDocument Doc(string id, params (string name, BsonValue value)[] fields)
        {
            var d = new BsonDocument { { "_id", id } };
            foreach (var f in fields) { d[f.name] = f.value; }
            return d;
        }

        // The live shape: 6 sample_area rooms, 1 planar_centrum room pointing in, 1 player, 1 item template, 4 terrain types, 29 entries (13 + 4 + 12).
        private static FakeMigrationStore LiveShaped(FakeAreaStore areas)
        {
            var s = new FakeMigrationStore();
            s.Put("room", Hall());
            foreach (string r in new[] { "study", "landing", "secret_vault", "courtyard", "entry" }) { s.Put("room", Room("sample_area." + r, "sample_area", ("back", "sample_area.hall"))); }
            s.Put("room", Room("planar_centrum.core", "planar_centrum", ("gate", "sample_area.hall"), ("home", "planar_centrum.core")));
            s.Put("player", Doc("p1", ("PlayerName", "Mark"), ("CurrentLocationId", "sample_area.entry")));
            s.Put("player", Doc("p2", ("PlayerName", "Elsewhere"), ("CurrentLocationId", "planar_centrum.core")));
            s.Put("item_template", Doc("sample_area.red_robe", ("area", "sample_area"), ("short", "a red robe"), ("version", 3)));
            foreach (string t in new[] { "forest", "grass", "ocean", "river" }) { s.Put("terrain_type", Doc("sample_land." + t, ("area", "sample_land"), ("name", t))); }
            for (int i = 0; i < 13; i++) { s.Put("terrain_fragments", Doc("frag" + i, ("terrain", "sample_land." + new[] { "forest", "grass", "ocean", "river" }[i % 4]), ("slot", "short"))); }
            for (int i = 0; i < 4; i++) { s.Put("terrain_features", Doc("feat" + i, ("terrain", "sample_land.grass"), ("short", "x"))); }
            for (int i = 0; i < 12; i++) { s.Put("terrain_neighbor_phrases", Doc("phr" + i, ("terrain", "sample_land.grass"), ("neighborTerrain", "sample_land.river"), ("text", "t"))); }
            areas.With("sample_area", "Sample area").With("planar_centrum", "Planar centrum").With("sample_land", "Sample land");
            return s;
        }

        private static DefaultAreaMigrationResult Run(FakeMigrationStore s, FakeAreaStore a, List<string> log = null)
        {
            return DefaultAreaMigration.Run(s, a, line => (log ?? new List<string>()).Add(line));
        }

        [Fact]
        public void TheLiveShapedDatabaseIsMovedAndTheNumbersMatchTheCard()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            var log = new List<string>();

            var r = Run(s, areas, log);

            Assert.Equal((6, 1, 1, 0, 4, 29, 2, 0, true), (r.Rooms, r.Players, r.ItemTemplates, r.NpcTemplates, r.TerrainTypes, r.Entries, r.AreasRemoved, r.Collisions, r.DefaultCreated));
            Assert.Equal(1, r.RoomsRewritten);   // the planar_centrum room that pointed in
            Assert.Equal(new[] { "default.courtyard", "default.entry", "default.hall", "default.landing", "default.secret_vault", "default.study", "planar_centrum.core" }, s.Table("room").Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.All(s.Table("room").Values.Where(d => d["_id"].AsString.StartsWith("default.")), d => Assert.Equal("default", d["Area"].AsString));
            Assert.Contains("Default area migration: sample_area.hall -> default.hall", log);
            Assert.Contains("Default area migration: sample_area.secret_vault -> default.secret_vault", log);
            Assert.Contains("Default area migration: sample_land.grass -> default.grass", log);
            Assert.Contains("Default area migration: sample_area.red_robe -> default.red_robe", log);
            Assert.Equal(new[] { "default", "planar_centrum" }, areas.Items.Keys.OrderBy(k => k, StringComparer.Ordinal));
        }

        [Fact]
        public void ExitsAreRewrittenInMovedRooms_AndInRoomsOfOtherAreasThatPointIn()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            Run(s, areas);

            var hall = s.Table("room")["default.hall"];
            Assert.Equal(new[] { "default.study", "default.landing", "default.courtyard", "default.entry" }, hall["Exits"].AsBsonArray.Select(e => e["DestinationId"].AsString));
            Assert.Equal(new[] { "north", "up", "southeast", "south" }, hall["Exits"].AsBsonArray.Select(e => e["Name"].AsString));   // names untouched
            var other = s.Table("room")["planar_centrum.core"];
            Assert.Equal(new[] { "default.hall", "planar_centrum.core" }, other["Exits"].AsBsonArray.Select(e => e["DestinationId"].AsString));
            Assert.Equal("planar_centrum", other["Area"].AsString);
        }

        [Fact]
        public void PlayerLocationIsRewritten_AndAPlayerElsewhereIsNot()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            Run(s, areas);
            Assert.Equal("default.entry", s.Table("player")["p1"]["CurrentLocationId"].AsString);
            Assert.Equal("planar_centrum.core", s.Table("player")["p2"]["CurrentLocationId"].AsString);
            Assert.Equal("Mark", s.Table("player")["p1"]["PlayerName"].AsString);
        }

        [Fact]
        public void BehaviorConfigStringsAreRewrittenInsideTheDocument_StructureAndOtherValuesKept()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            Run(s, areas);
            var behaviors = s.Table("room")["default.hall"]["behaviors"].AsBsonArray;
            Assert.Equal(2, behaviors.Count);
            var entered = behaviors[0]["config"].AsBsonDocument;
            Assert.Equal("default.secret_vault", entered["to"].AsString);
            Assert.Equal(("down", 30), (entered["dir"].AsString, entered["seconds"].ToInt32()));
            Assert.Equal(new BsonArray { "default.landing", "elsewhere.room", 7 }, entered["also"].AsBsonArray);
            var heartbeat = behaviors[1]["config"].AsBsonDocument;
            Assert.Equal("default.secret_vault", heartbeat["to"].AsString);
            Assert.Equal("default.x", heartbeat["nested"]["room"].AsString);
            Assert.Equal(("command.entered", "heartbeat"), (behaviors[0]["hook"].AsString, behaviors[1]["hook"].AsString));   // only config is touched
        }

        [Fact]
        public void SearchEntryIdsAreNotKeys_RewardTemplateIdIsRewritten_TemplateVersionAndFeatureTemplateIdAreKept()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            Run(s, areas);
            var hall = s.Table("room")["default.hall"];
            var entries = hall["search"]["entries"].AsBsonArray;
            Assert.Equal("table_search", entries[0]["id"].AsString);
            Assert.Equal("sample_area.floor_search", entries[1]["id"].AsString);   // an id, not a room key field: left alone
            Assert.Equal("default.red_robe", entries[0]["reward"]["templateId"].AsString);
            Assert.Equal(3, entries[0]["reward"]["templateVersion"].ToInt32());
            Assert.Equal("sample_land.boulder", hall["Features"][0]["TemplateId"].AsString);   // a terrain feature template id: entry ids do not change
        }

        [Fact]
        public void ItemTemplateIsRekeyed_AndItsAreaMoves()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            Run(s, areas);
            Assert.Equal(new[] { "default.red_robe" }, s.Table("item_template").Keys);
            Assert.Equal(("default", "a red robe", 3), (s.Table("item_template")["default.red_robe"]["area"].AsString, s.Table("item_template")["default.red_robe"]["short"].AsString, s.Table("item_template")["default.red_robe"]["version"].ToInt32()));
        }

        [Fact]
        public void TerrainTypesAndEntriesAreRescoped_EntryIdsStay()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            Run(s, areas);
            Assert.Equal(new[] { "default.forest", "default.grass", "default.ocean", "default.river" }, s.Table("terrain_type").Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.All(s.Table("terrain_type").Values, d => Assert.Equal("default", d["area"].AsString));
            Assert.Equal(13, s.Table("terrain_fragments").Count);
            Assert.All(s.Table("terrain_fragments").Values, d => Assert.StartsWith("default.", d["terrain"].AsString));
            Assert.All(s.Table("terrain_features").Values, d => Assert.Equal("default.grass", d["terrain"].AsString));
            Assert.All(s.Table("terrain_neighbor_phrases").Values, d => Assert.Equal(("default.grass", "default.river"), (d["terrain"].AsString, d["neighborTerrain"].AsString)));
            Assert.Contains("frag0", s.Table("terrain_fragments").Keys);
            Assert.Contains("phr11", s.Table("terrain_neighbor_phrases").Keys);
        }

        [Fact]
        public void AreaRecords_DefaultCreatedWithItsName_SampleRecordsRemoved_OtherAreasKept()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            Run(s, areas);
            Assert.Equal(("Default", "The default area."), (areas.Items["default"].Name, areas.Items["default"].Description));
            Assert.False(areas.Items.ContainsKey("sample_area"));
            Assert.False(areas.Items.ContainsKey("sample_land"));
            Assert.Equal("Planar centrum", areas.Items["planar_centrum"].Name);
        }

        [Fact]
        public void AnEditedDefaultAreaRecordIsNeverOverwritten()
        {
            var areas = new FakeAreaStore().With("default", "My default", "mine");
            var s = LiveShaped(areas);
            var r = Run(s, areas);
            Assert.False(r.DefaultCreated);
            Assert.Equal(("My default", "mine"), (areas.Items["default"].Name, areas.Items["default"].Description));
        }

        [Fact]
        public void ASecondRunChangesNothing()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            Run(s, areas);
            string before = s.Snapshot();
            int writes = s.Writes;
            var log = new List<string>();
            var second = Run(s, areas, log);
            Assert.False(second.Changed);
            Assert.Equal(before, s.Snapshot());
            Assert.Equal(writes, s.Writes);
            Assert.Empty(log);
            Assert.Equal(new[] { "default", "planar_centrum" }, areas.Items.Keys.OrderBy(k => k, StringComparer.Ordinal));
        }

        [Fact]
        public void NothingOutsideTheTwoAreasIsTouched()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            s.Put("item_template", Doc("planar_centrum.coin", ("area", "planar_centrum")));
            s.Put("terrain_type", Doc("planar_centrum.dust", ("area", "planar_centrum")));
            s.Put("terrain_fragments", Doc("dust1", ("terrain", "planar_centrum.dust")));
            s.Put("room", Doc("sample_area_two.hall", ("Area", "sample_area_two")));   // a prefix that merely starts with the old name
            var beforeCentrum = s.Table("room")["planar_centrum.core"]["Exits"][1].AsBsonDocument.DeepClone();   // its own exit, not pointing in
            Run(s, areas);
            Assert.Contains("planar_centrum.coin", s.Table("item_template").Keys);
            Assert.Contains("planar_centrum.dust", s.Table("terrain_type").Keys);
            Assert.Equal("planar_centrum.dust", s.Table("terrain_fragments")["dust1"]["terrain"].AsString);
            Assert.Equal("sample_area_two", s.Table("room")["sample_area_two.hall"]["Area"].AsString);
            Assert.Equal(beforeCentrum, s.Table("room")["planar_centrum.core"]["Exits"][1]);
            Assert.True(areas.Items.ContainsKey("planar_centrum"));
        }

        [Fact]
        public void ARoomCollisionMovesNoRoomOfThatArea_LogsBothKeys_AndCarriesOnWithTheIndependentKinds()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            s.Put("room", Room("default.hall", "default"));   // the target of sample_area.hall exists already
            var log = new List<string>();
            var r = Run(s, areas, log);

            Assert.Equal(1, r.Collisions);
            Assert.Contains(log, l => l.Contains("ERROR collision (room): sample_area.hall -> default.hall") && l.Contains("already exists"));
            Assert.Equal(6, s.Table("room").Keys.Count(k => k.StartsWith("sample_area.")));   // none moved
            Assert.Equal(0, r.Rooms);
            Assert.Equal("sample_area.entry", s.Table("player")["p1"]["CurrentLocationId"].AsString);   // references to unmoved rooms stay
            Assert.Equal("sample_area.hall", s.Table("room")["planar_centrum.core"]["Exits"][0]["DestinationId"].AsString);
            // Item templates and terrain do not depend on the rooms: they moved.
            Assert.Equal(new[] { "default.red_robe" }, s.Table("item_template").Keys);
            Assert.Equal(4, s.Table("terrain_type").Keys.Count(k => k.StartsWith("default.")));
            // The record is kept while rooms still use it; sample_land has nothing left.
            Assert.True(areas.Items.ContainsKey("sample_area"));
            Assert.False(areas.Items.ContainsKey("sample_land"));
            Assert.Contains(log, l => l.Contains("area record 'sample_area' kept"));
        }

        [Fact]
        public void TwoSourceRoomsWithTheSameLocalKeyCollide_AndNeitherAreaMovesItsRooms()
        {
            var areas = new FakeAreaStore().With("sample_area").With("sample_land");
            var s = new FakeMigrationStore();
            s.Put("room", Room("sample_area.hall", "sample_area"));
            s.Put("room", Room("sample_land.hall", "sample_land"));
            s.Put("room", Room("sample_land.field", "sample_land", ("in", "sample_area.hall")));
            var log = new List<string>();
            var r = Run(s, areas, log);
            Assert.Equal(2, r.Collisions);
            Assert.Contains(log, l => l.Contains("ERROR collision (room): sample_area.hall -> default.hall") && l.Contains("sample_land.hall"));
            Assert.Equal(new[] { "sample_area.hall", "sample_land.field", "sample_land.hall" }, s.Table("room").Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.True(areas.Items.ContainsKey("sample_area") && areas.Items.ContainsKey("sample_land"));
        }

        [Fact]
        public void ATerrainTypeCollisionSkipsThatAreasTerrain_RoomsStillMove()
        {
            var areas = new FakeAreaStore();
            var s = LiveShaped(areas);
            s.Put("terrain_type", Doc("default.grass", ("area", "default")));
            var log = new List<string>();
            var r = Run(s, areas, log);

            Assert.Equal(1, r.Collisions);
            Assert.Contains(log, l => l.Contains("ERROR collision (terrain type): sample_land.grass -> default.grass"));
            Assert.Equal(4, s.Table("terrain_type").Keys.Count(k => k.StartsWith("sample_land.")));
            Assert.Equal(0, r.Entries);
            Assert.All(s.Table("terrain_fragments").Values, d => Assert.StartsWith("sample_land.", d["terrain"].AsString));
            Assert.Equal(6, r.Rooms);
            Assert.True(areas.Items.ContainsKey("sample_land"));
            Assert.False(areas.Items.ContainsKey("sample_area"));
        }

        [Fact]
        public void AFreshDatabaseOnlyEnsuresTheDefaultArea()
        {
            var areas = new FakeAreaStore();
            var s = new FakeMigrationStore();
            var r = Run(s, areas);
            Assert.True(r.DefaultCreated);
            Assert.Equal(0, s.Writes);
            Assert.Equal(new[] { "default" }, areas.Items.Keys);
        }

        [Fact]
        public void TheDefaultAreaIsCreatedOnce_NeverOverwritten()
        {
            var areas = new FakeAreaStore();
            Assert.True(DefaultArea.Ensure(areas));
            areas.Items["default"].Name = "Renamed";
            Assert.False(DefaultArea.Ensure(areas));
            Assert.Equal("Renamed", areas.Items["default"].Name);
            Assert.False(DefaultArea.Ensure(null));
        }

        [Fact]
        public void AMigrationThatFindsRoomsOnlyUnderTheAreaFieldMovesTheField()
        {
            var areas = new FakeAreaStore().With("sample_land");
            var s = new FakeMigrationStore();
            s.Put("room", Room("odd.key", "sample_land"));
            Run(s, areas);
            Assert.Equal("default", s.Table("room")["odd.key"]["Area"].AsString);
            Assert.False(areas.Items.ContainsKey("sample_land"));
        }

        [Fact]
        public void TheShippedAppsettingsStartRoomIsTheDefaultHall_AndTheShippedFileDefinesIt()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "MUD.sln"))) { dir = Path.GetDirectoryName(dir); }
            string settings = File.ReadAllText(Path.Combine(dir, "MUD.Main", "appsettings.json"));
            Assert.Contains("\"StartRoomKey\": \"default.hall\"", settings);
            Assert.False(File.Exists(Path.Combine(dir, "MUD.Main", "Content", "sample_area.yaml")));
            var parsed = MUD.Core.Import.AreaParser.Parse(File.ReadAllText(Path.Combine(dir, "MUD.Main", "Content", "default.yaml")));
            Assert.Empty(parsed.Errors);
            Assert.Equal(("default", "Default"), (parsed.Area.Prefix, parsed.Area.Name));
            Assert.Contains(parsed.Area.Rooms, r => r.FullKey == "default.hall");
        }

        [Fact]
        public void TheSampleLandMapHasPrefixDefault_AndSampleCityIsUntouched()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "MUD.sln"))) { dir = Path.GetDirectoryName(dir); }
            var maps = MapAreaReader.ReadDirectory(Path.Combine(dir, "MUD.Main", "Content"));
            Assert.Equal("default", maps.Single(m => m.Name == "Sample Land").Prefix);
            Assert.Equal("sample_city", maps.Single(m => m.Name == "Sample City" || m.Prefix == "sample_city").Prefix);
        }

        [Fact]
        public void TheLegacyLibraryMigrationPlacesEntriesUnderTheMapPrefixDefault()
        {
            var store = new FakeLibraryStore { Version = 1 };
            store.FragmentTable.Items["g"] = new DescriptionFragment { Id = "g", LegacyTerrains = new List<string> { "grass" }, Slot = "ground", Text = "Green." };
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "MUD.sln"))) { dir = Path.GetDirectoryName(dir); }
            var maps = MapAreaReader.ReadDirectory(Path.Combine(dir, "MUD.Main", "Content"));
            var areas = new FakeAreaStore();
            LibraryMigration.Run(store, areas, maps, _ => { });
            Assert.Equal("default.grass", store.FragmentTable.Items["g"].Terrain);
            Assert.True(areas.Items.ContainsKey("default"));
            Assert.False(areas.Items.ContainsKey("sample_land"));
        }
    }
}
