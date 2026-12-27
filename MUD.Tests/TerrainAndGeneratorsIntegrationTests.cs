using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Generation;
using MUD.Core.Generation.Terrains;
using MUD.Core.Import;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-27 #1: terrain and generators, the creator's workflow from an ASCII seed map to rooms a player walks
    // (genmap, import, regen, update; specs/TERRAIN_GENERATORS.md). The creator commands are the real classes built with their public
    // constructors over in-memory repositories (the world's discovery would build them over a Mongo that is not there); the terrain library is
    // seeded by the real LibrarySeed from the shipped terrain-library.yaml; the generated rooms are loaded as live Rooms of a real World and real
    // Players walk and look through Player.DataReceivedHandler. Cases are listed in docs/integration-tests/terrain-and-generators.md (ids TG-nn).
    // No Mongo, no network.
    [Collection("World construction")]
    public class TerrainAndGeneratorsIntegrationTests : IDisposable
    {
        private const string Land = "sample_land";
        private readonly string _dir;
        private readonly FakeClock _clock = new FakeClock();

        public TerrainAndGeneratorsIntegrationTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "tgint-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_dir, "maps"));
            File.WriteAllText(Path.Combine(_dir, "maps", Land + ".map.yaml"), File.ReadAllText(ShippedMap("sample_land")));
        }

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        private static string ShippedMap(string name)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "MUD.Main", "Content", "maps", name + ".map.yaml");
                if (File.Exists(candidate)) { return candidate; }
                dir = dir.Parent;
            }
            throw new FileNotFoundException(name + ".map.yaml not found above " + AppContext.BaseDirectory);
        }

        private sealed class TestWorld : World
        {
            public readonly SyncRoomRepo Rooms;
            public TestWorld(IClock clock, SyncRoomRepo rooms) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { Rooms = rooms; }
            public override Room GetRoom(string roomId) { return Rooms.Get(roomId); }
        }

        private class TgPerson : Player
        {
            public readonly List<string> Heard = new List<string>();
            public TgPerson(World world) : base(world, new CommandQueue(new FakeClock()), new FakePlayerRepo()) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
            public string All { get { return string.Join("\n", Heard); } }
        }

        private class RecordingAudit : IAuditRepository
        {
            public readonly List<MUD.Core.Administration.AuditRecord> Rows = new List<MUD.Core.Administration.AuditRecord>();
            public void Insert(IReadOnlyList<MUD.Core.Administration.AuditRecord> rows) { Rows.AddRange(rows); }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { foreach (var r in Rows.Where(r => ids.Contains(r.Id))) { r.Applied = applied; r.Rejected = !applied; } }
            public MUD.Core.Administration.AuditPage Query(string entity, string entityId, int page, int pageSize) { throw new NotSupportedException(); }
        }

        // The whole creator side: the library store seeded by the real seeder, the room store, and the four creator commands.
        private class Scene
        {
            public WorldSettings Settings;
            public FakeLibraryStore Library = new FakeLibraryStore();
            public FakeAreaRepository Areas = new FakeAreaRepository();
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public RecordingAudit Audit = new RecordingAudit();
            public TestWorld World;
            public TgPerson Cy;   // creator
            public TgPerson Ann;  // plain player
            public GenMapCommand GenMap;
            public ImportCommand Import;
            public RegenCommand Regen;
            public UpdateCommand Update;
        }

        private Scene NewScene(bool seedLibrary = true, bool addRock = true)
        {
            var s = new Scene { Settings = new WorldSettings { ContentDirectory = _dir } };
            if (seedLibrary)
            {
                var seeded = LibrarySeed.SeedIfFresh(s.Library, s.Areas, LibrarySeed.ReadEmbedded());
                Assert.Empty(seeded.Errors);
                Assert.True(seeded.Seeded);
                if (addRock)
                {
                    // A template that every grass room rolls (chance 1), so no case depends on a dice roll.
                    s.Library.FeatureTable.Items["rock"] = new FeatureTemplate
                    {
                        Id = "rock", Terrain = "default.grass", Short = "a grey rock", Long = "A grey rock, version 1.",
                        Handles = new List<string> { "rock" }, Weight = 1, Chance = 1.0, Version = 1,
                    };
                    s.Library.MetaTable.BumpVersion();
                }
            }
            var seedMaps = new FakeSeedMapRepository();
            var items = new FakeItemTemplateRepository();
            var npcs = new FakeNpcTemplateRepository();
            s.GenMap = new GenMapCommand(s.Settings, s.Library, seedMaps);
            s.Import = new ImportCommand(s.Rooms, s.Settings, s.Areas, items, npcs);
            s.Regen = new RegenCommand(s.Rooms, s.Settings, s.Audit, s.Library, seedMaps);
            s.Update = new UpdateCommand(s.Rooms, s.Settings, s.Audit, s.Library, seedMaps);
            s.World = new TestWorld(_clock, s.Rooms);
            s.Cy = Join(s, "Cy", null); s.Cy.Roles.Creator = true;
            s.Ann = Join(s, "Ann", null);
            return s;
        }

        private static TgPerson Join(Scene s, string name, Room room)
        {
            var p = new TgPerson(s.World) { Id = "p." + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            if (room != null) { Place(p, room); }
            return p;
        }

        private static void Place(TgPerson p, Room room)
        {
            room.EnterRoom(p, p.PlayerName + " is here to start");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.Heard.Clear();
        }

        private static void Run(ICommand command, TgPerson who, string line)
        {
            who.Heard.Clear();
            command.DoCommand(who, command.ParseCommand(who, (command.CommandKeywords[0] + " " + line).TrimEnd()));
        }

        private static void Type(TgPerson p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); }

        // genmap sample_land, then import default: the creator's whole first step.
        private static void GenerateAndImport(Scene s)
        {
            Run(s.GenMap, s.Cy, Land);
            Assert.Contains("wrote 48 rooms", s.Cy.All);
            Run(s.Import, s.Cy, "default");
            Assert.Contains("48", s.Cy.All);
        }

        // The stored rooms become live rooms of the world, as the repository's cache does at the first read.
        private static void LoadLive(Scene s)
        {
            foreach (var doc in s.Rooms.Stored.Values.ToList())
            {
                var id = doc["_id"].AsString;
                if (s.Rooms.Cache.ContainsKey(id)) { continue; }
                var live = new Room(s.Rooms) { Id = id };
                live.ApplyDefinition(MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Room>(doc));
                s.Rooms.Cache[id] = live;
            }
        }

        private static Room GrassRoom(Scene s, bool nextToRiver = false)
        {
            foreach (var doc in s.Rooms.Stored.Values.OrderBy(d => d["_id"].AsString, StringComparer.Ordinal))
            {
                if (doc["gen"]["terrain"].AsString != "grass") { continue; }
                var room = s.Rooms.Cache[doc["_id"].AsString];
                if (!nextToRiver || room.LongDescription.Contains("A river flows just")) { return room; }
            }
            throw new InvalidOperationException("no grass room found");
        }

        private string GeneratedFile { get { return Path.Combine(_dir, "default.yaml"); } }

        // ---------------------------------------------------------------- who may use the creator commands

        // TG-01
        [Theory]
        [InlineData("genmap sample_land")]
        [InlineData("import default")]
        [InlineData("regen here")]
        [InlineData("update here")]
        public void APlainPlayerIsRefusedEveryGenerationCommand_AndNothingIsWritten(string line)
        {
            var s = NewScene();
            var keyword = line.Split(' ')[0];
            ICommand command = keyword == "genmap" ? (ICommand)s.GenMap : keyword == "import" ? s.Import : keyword == "regen" ? (ICommand)s.Regen : s.Update;
            Run(command, s.Ann, line.Substring(keyword.Length).Trim());
            Assert.Equal("This is a creator only command. How did you get this?!", s.Ann.Heard.Single());
            Assert.False(File.Exists(GeneratedFile));
            Assert.Empty(s.Rooms.Stored);
            Assert.Empty(s.Audit.Rows);
        }

        // ---------------------------------------------------------------- genmap

        // TG-02
        [Fact]
        public void Genmap_DryRunReportsTheRoomCountAndWritesNothing()
        {
            var s = NewScene();
            Run(s.GenMap, s.Cy, Land + " dry");
            Assert.Equal(1, s.Cy.Heard.Count);
            Assert.Contains("would write 48 rooms", s.Cy.Heard[0]);
            Assert.Contains("(dry run)", s.Cy.Heard[0]);
            Assert.False(File.Exists(GeneratedFile));
        }

        // TG-03
        [Fact]
        public void Genmap_WritesTheAreaFileNamedByThePrefix_AndAnIdenticalSecondRunLeavesItAlone()
        {
            var s = NewScene();
            Run(s.GenMap, s.Cy, Land);
            Assert.Contains("wrote 48 rooms", s.Cy.All);
            Assert.Contains("Run 'import default' to load them.", s.Cy.All);
            Assert.True(File.Exists(GeneratedFile));
            var first = File.ReadAllText(GeneratedFile);
            var stamp = File.GetLastWriteTimeUtc(GeneratedFile);
            Run(s.GenMap, s.Cy, Land);
            Assert.Contains("unchanged (48 rooms)", s.Cy.All);
            Assert.Equal(first, File.ReadAllText(GeneratedFile));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(GeneratedFile));
            // The map's colours stay in the map: nothing of the legend colours is in the area file.
            Assert.DoesNotContain("#3A7BD5", first, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("color", first);
        }

        // TG-04
        [Fact]
        public void Genmap_TwoCreatorsWithTheSameMapSeedAndLibraryGetByteIdenticalFiles()
        {
            var s = NewScene();
            Run(s.GenMap, s.Cy, Land);
            var first = File.ReadAllText(GeneratedFile);
            File.Delete(GeneratedFile);
            var other = NewScene();
            Run(other.GenMap, other.Cy, Land);
            Assert.Equal(first, File.ReadAllText(GeneratedFile));
        }

        // TG-05
        [Theory]
        [InlineData("", "Syntax: genmap <map> [dry]")]
        [InlineData("a b c", "Syntax: genmap <map> [dry]")]
        [InlineData("sample_land wet", "Syntax: genmap <map> [dry]")]
        [InlineData("../sample_land", "Invalid map name. Use the file name without extension, e.g. 'sample_city'.")]
        [InlineData("Sample_Land", "Invalid map name. Use the file name without extension, e.g. 'sample_city'.")]
        public void Genmap_BadArguments_AreRefusedWithAMessage_AndWriteNothing(string args, string expected)
        {
            var s = NewScene();
            Run(s.GenMap, s.Cy, args);
            Assert.Equal(expected, s.Cy.Heard.Single());
            Assert.False(File.Exists(GeneratedFile));
        }

        // TG-06
        [Fact]
        public void Genmap_UnknownMap_SaysSo()
        {
            var s = NewScene();
            Run(s.GenMap, s.Cy, "nowhere");
            Assert.StartsWith("No such map file: ", s.Cy.Heard.Single());
            Assert.Contains("nowhere.map.yaml", s.Cy.Heard.Single());
        }

        // TG-07
        [Fact]
        public void Genmap_WithoutALibraryWritesNothing()
        {
            var s = NewScene(seedLibrary: false);
            Run(s.GenMap, s.Cy, Land);
            Assert.Equal("sample_land: the terrain library is not available, nothing written.", s.Cy.Heard.Single());
            Assert.False(File.Exists(GeneratedFile));
        }

        // TG-08
        [Fact]
        public void Genmap_AMapWithAnUnknownLegendTemplate_ReportsTheErrorAndWritesNothing()
        {
            File.WriteAllText(Path.Combine(_dir, "maps", "broken.map.yaml"),
                "generator:\n  prefix: broken\n  seed: \"s\"\ngrid:\n  - \"..\"\nlegend:\n  \".\": nosuchterrain\ntemplates:\n  grass: {}\n");
            var s = NewScene();
            Run(s.GenMap, s.Cy, "broken");
            Assert.Contains("broken: map has errors, nothing written.", s.Cy.All);
            Assert.Contains("  error: ", s.Cy.All);
            Assert.False(File.Exists(Path.Combine(_dir, "broken.yaml")));
        }

        // TG-09
        [Fact]
        public void Genmap_TheShippedSampleCityMap_GeneratesWithTheSeededLibrary_TerrainsWithoutLibraryContentFallBackToTheMapFile()
        {
            File.WriteAllText(Path.Combine(_dir, "maps", "sample_city.map.yaml"), File.ReadAllText(ShippedMap("sample_city")));
            var s = NewScene();
            Run(s.GenMap, s.Cy, "sample_city");
            Assert.Contains("wrote ", s.Cy.All);
            Assert.DoesNotContain("error", s.Cy.All);
            Assert.DoesNotContain("warning", s.Cy.All);
        }

        // ---------------------------------------------------------------- import and the live rooms

        // TG-10
        [Fact]
        public void Import_OfTheGeneratedFile_StoresEveryRoomWithItsProvenance_AndASecondImportChangesNothing()
        {
            var s = NewScene();
            GenerateAndImport(s);
            Assert.Equal(48, s.Rooms.Stored.Count);
            Assert.All(s.Rooms.Stored.Values, d =>
            {
                Assert.Equal(Land, d["gen"]["map"].AsString);
                Assert.Equal("default", d["Area"].AsString);
                Assert.Contains(d["gen"]["terrain"].AsString, new[] { "grass", "forest", "river", "ocean" });
                Assert.Equal("sample-land-1", d["gen"]["seed"].AsString);
            });
            Assert.Equal(new[] { "forest", "grass", "ocean", "river" }, s.Rooms.Stored.Values.Select(d => d["gen"]["terrain"].AsString).Distinct().OrderBy(t => t).ToArray());
            var before = string.Join("|", s.Rooms.Stored.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value.ToJson()));
            Run(s.Import, s.Cy, "default");
            var after = string.Join("|", s.Rooms.Stored.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value.ToJson()));
            Assert.Equal(before, after);
            Assert.Contains("0 inserted, 0 updated, 48 unchanged", s.Cy.All);
        }

        // TG-11
        [Fact]
        public void Import_ImportDefault_CreatesTheAreaRecordNamedByTheMapPrefix_IfTheSeedDidNotAlready()
        {
            var s = NewScene();
            Assert.NotNull(s.Areas.Get("default")); // made by the library seed (spec section 18)
            GenerateAndImport(s);
            Assert.NotNull(s.Areas.Get("default"));
        }

        // TG-12
        [Fact]
        public void TheStartupImport_ReadsTheGeneratedFileAsAPlainMerge_ItRestoresTheDescriptionButDoesNotRegenerateTheRoom()
        {
            // Spec 17: the startup ImportAll keeps the plain merge. Observed: the file's description overwrites a hand edit (plain overwrite of the
            // field, spec 3.6), a hand-added feature is dropped (a merge keeps file order), and gen provenance and items stay.
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            var room = GrassRoom(s);
            var generated = room.LongDescription;
            room.Items.Add(new InventoryItem { Id = "i.lamp", ShortDescription = "a brass lamp", LongDescription = "A lamp.", Handles = new List<string> { "lamp" }, Weight = 1 });
            s.Rooms.UpsertFields(room.Id, new BsonDocument {
                { "LongDescription", "Hand written text." },
                { "Features", new BsonArray(s.Rooms.Stored[room.Id]["Features"].AsBsonArray.Concat(new[] { new BsonDocument { { "_id", room.Id + "#shrine" }, { "ShortDescription", "a hand made shrine" }, { "LongDescription", "Added by hand." } } })) },
            }, new BsonDocument());
            var service = new AreaFileService(new AreaImporter(new RoomRepositoryImportStore(s.Rooms), s.Areas, new FakeItemTemplateRepository(), new FakeNpcTemplateRepository()), _dir);
            var lines = service.ImportAll();
            Assert.Contains(lines, l => l.StartsWith("default: Import complete: 0 inserted, 1 updated, 47 unchanged"));
            Assert.Equal(generated, room.LongDescription);
            Assert.DoesNotContain(room.Features, f => f.ShortDescription == "a hand made shrine");
            Assert.Contains(room.Items, i => i.ShortDescription == "a brass lamp");
            Assert.Equal(Land, s.Rooms.Stored[room.Id]["gen"]["map"].AsString);
        }

        // ---------------------------------------------------------------- what the player sees

        // TG-20
        [Fact]
        public void APlayerInAGeneratedRoom_SeesItsDescription_ItsExits_AndTheNeighbourPhraseOfAnAdjacentRiver()
        {
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            var room = GrassRoom(s, nextToRiver: true);
            var ann = Join(s, "Walker", room);
            Type(ann, "look");
            var text = ann.Heard.Single();
            Assert.StartsWith(room.ShortDescription + " (" + room.Id + ")", text);
            Assert.Contains(room.LongDescription, text);
            Assert.Contains("A river flows just ", text);
            Assert.Matches("There (is one obvious exit|are (two|three|four) obvious exits)", text);
        }

        // TG-21
        [Fact]
        public void APlayerCanWalkTheWholeGeneratedMap_EveryExitHasAWayBack_AndAllRoomsAreReached()
        {
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            var start = GrassRoom(s);
            var walker = Join(s, "Walker", start);
            var opposite = new Dictionary<string, string> { { "north", "south" }, { "south", "north" }, { "east", "west" }, { "west", "east" } };
            var seen = new HashSet<string> { start.Id };
            int steps = 0;
            void Explore(Room here)
            {
                foreach (var exit in here.Exits.Select(e => e.Name).ToList())
                {
                    Assert.True(opposite.ContainsKey(exit), "unexpected exit name " + exit + " in " + here.Id);
                    var target = s.Rooms.Get(here.Exits.First(e => e.Name == exit).DestinationId);
                    Assert.NotNull(target); // an exit never leads outside the map
                    Assert.Contains(target.Exits, e => e.Name == opposite[exit] && e.DestinationId == here.Id);
                    if (!seen.Add(target.Id)) { continue; }
                    Type(walker, exit); steps++;
                    Assert.Equal(target.Id, walker.CurrentLocationId);
                    Explore(target);
                    Type(walker, opposite[exit]); steps++;
                    Assert.Equal(here.Id, walker.CurrentLocationId);
                }
            }
            Explore(start);
            Assert.Equal(48, seen.Count);
            Assert.True(steps >= 94, "steps " + steps);
            Assert.Equal(start.Id, walker.CurrentLocationId);
        }

        // TG-22
        [Fact]
        public void LookAtAGeneratedFeature_ShowsItsLongDescription()
        {
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            var ann = Join(s, "Walker", GrassRoom(s));
            Type(ann, "look rock");
            Assert.Contains("A grey rock, version 1.", ann.All);
        }

        // ---------------------------------------------------------------- regen

        // TG-30
        [Fact]
        public void RegenHere_WipesHandEditsAndHandFeatures_KeepsExitsItemsAndPeople_AndAuditsTheRoom()
        {
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            var room = GrassRoom(s);
            string generated = room.LongDescription;
            int exits = room.Exits.Count;
            var ann = Join(s, "Walker", room);
            room.Items.Add(new InventoryItem { Id = "i.lamp", ShortDescription = "a brass lamp", LongDescription = "A lamp.", Handles = new List<string> { "lamp" }, Weight = 1 });
            // a creator's hand edit on the stored and live room
            s.Rooms.UpsertFields(room.Id, new BsonDocument {
                { "LongDescription", "Hand written text." },
                { "Features", new BsonArray(s.Rooms.Stored[room.Id]["Features"].AsBsonArray.Concat(new[] { new BsonDocument { { "_id", room.Id + "#shrine" }, { "ShortDescription", "a hand made shrine" }, { "LongDescription", "Added by hand." }, { "Handles", new BsonArray { "shrine" } } } })) },
            }, new BsonDocument());
            Assert.Equal("Hand written text.", room.LongDescription);
            Assert.Contains(room.Features, f => f.ShortDescription == "a hand made shrine");

            var cy = s.Cy; Place(cy, room);
            Run(s.Regen, cy, "here");
            Assert.Contains(room.Id + ": regenerated", cy.All);
            Assert.Contains("1 regenerated", cy.All);
            Assert.Equal(generated, room.LongDescription);
            Assert.DoesNotContain(room.Features, f => f.ShortDescription == "a hand made shrine");
            Assert.Contains(room.Features, f => f.ShortDescription == "a grey rock");
            Assert.Equal(exits, room.Exits.Count);
            Assert.Contains(room.Items, i => i.ShortDescription == "a brass lamp");
            Assert.Equal(room.Id, ann.CurrentLocationId);
            Assert.Single(s.Audit.Rows.Where(r => r.EntityId == room.Id));
            Assert.All(s.Audit.Rows, r => Assert.True(r.Applied));
            // The player sees the regenerated room, not the hand edit.
            Type(ann, "look");
            Assert.Contains(generated, ann.All);
            Assert.DoesNotContain("Hand written text.", ann.All);
        }

        // TG-31
        [Fact]
        public void RegenOfTheWholeMapWithTheStoredSeed_ChangesNothing_AndADryRunWithANewSeedChangesNothingEither()
        {
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            var before = string.Join("|", s.Rooms.Stored.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value.ToJson()));
            Run(s.Regen, s.Cy, "map " + Land);
            Assert.Contains("0 regenerated, 48 unchanged", s.Cy.All);
            Run(s.Regen, s.Cy, "map " + Land + " dry seed another");
            Assert.StartsWith("", s.Cy.All);
            Assert.Contains("Dry run: ", s.Cy.All);
            var after = string.Join("|", s.Rooms.Stored.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value.ToJson()));
            Assert.Equal(before, after);
            Assert.Empty(s.Audit.Rows);
        }

        // TG-32
        [Fact]
        public void RegenOfTheWholeMapWithANewSeed_RewritesRooms_RecordsTheNewSeed_AndAFollowingPlainMapRegenGoesBackToTheSeedOfTheMapFile()
        {
            // Observation TG-F1: the command help says "The stored seed is used unless you give 'seed <value>'", but a plain `regen map` takes the
            // seed of the map file (generator.seed), not the stored seed of the rooms, so it undoes the earlier new-seed regen of the whole map.
            // `regen <room>` does use the stored seed (TG-34). This test records the present behaviour.
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            var oldDescriptions = s.Rooms.Cache.ToDictionary(k => k.Key, k => k.Value.LongDescription);
            Run(s.Regen, s.Cy, "map " + Land + " seed another");
            Assert.Matches(@"[1-9]\d* regenerated", s.Cy.All);
            Assert.True(s.Rooms.Cache.Values.Count(r => r.LongDescription != oldDescriptions[r.Id]) > 10, "a new seed should rewrite most descriptions");
            Assert.All(s.Rooms.Stored.Values, d => Assert.Equal("another", d["gen"]["seed"].AsString));
            Run(s.Regen, s.Cy, "map " + Land);
            Assert.Contains("48 regenerated, 0 unchanged", s.Cy.All);
            Assert.All(s.Rooms.Stored.Values, d => Assert.Equal("sample-land-1", d["gen"]["seed"].AsString));
            Assert.Equal(oldDescriptions, s.Rooms.Cache.ToDictionary(k => k.Key, k => k.Value.LongDescription));
        }

        // TG-34
        [Fact]
        public void RegenHereWithANewSeed_StoresTheSeedInTheRoom_AndAFollowingPlainRegenHereKeepsItAndChangesNothing()
        {
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            // pick a room whose text really depends on the seed
            foreach (var room in s.Rooms.Cache.Values.OrderBy(r => r.Id, StringComparer.Ordinal))
            {
                var before = room.LongDescription;
                Place(s.Cy, room);
                Run(s.Regen, s.Cy, "here seed another");
                if (room.LongDescription == before) { continue; }
                Assert.Equal("another", s.Rooms.Stored[room.Id]["gen"]["seed"].AsString);
                var rewritten = room.LongDescription;
                Run(s.Regen, s.Cy, "here");
                Assert.Contains(room.Id + ": unchanged", s.Cy.All);
                Assert.Equal(rewritten, room.LongDescription);
                return;
            }
            Assert.True(false, "no room changed text with a new seed");
        }

        // TG-33
        [Fact]
        public void RegenOfAHandAuthoredRoom_AndOfAnUnknownMapOrArea_IsReportedAndChangesNothing()
        {
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            var hand = new Room(s.Rooms) { Id = "default.study", ShortDescription = "a study", LongDescription = "A study.", Area = "default" };
            s.Rooms.Insert(hand);
            Run(s.Regen, s.Cy, "default.study");
            Assert.Contains("default.study: not a generated room", s.Cy.All);
            Assert.Equal("A study.", s.Rooms.Get("default.study").LongDescription);
            Run(s.Regen, s.Cy, "map nowhere");
            Assert.Equal(new[] { "error: No such map: nowhere", "0 regenerated, 0 unchanged, 0 not owned, 0 not generated, 0 map not found, 0 error." }, s.Cy.Heard.ToArray()); // regen map goes to the service (observation TG-O1: update map says "No generated rooms found")
            Run(s.Regen, s.Cy, "area nowhere");
            Assert.Equal("No generated rooms found for area 'nowhere'.", s.Cy.Heard.Single());
            Assert.Empty(s.Audit.Rows);
        }

        // ---------------------------------------------------------------- update

        // TG-40
        [Fact]
        public void Update_ANewerTemplateRewritesTheReferencedFeature_TheHandFeatureAndTheDescriptionAreUntouched_AndThePlayerSeesIt()
        {
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            var room = GrassRoom(s);
            string description = room.LongDescription;
            s.Rooms.UpsertFields(room.Id, new BsonDocument {
                { "Features", new BsonArray(s.Rooms.Stored[room.Id]["Features"].AsBsonArray.Concat(new[] { new BsonDocument { { "_id", room.Id + "#shrine" }, { "ShortDescription", "a hand made shrine" }, { "LongDescription", "Added by hand." }, { "Handles", new BsonArray { "shrine" } } } })) },
            }, new BsonDocument());
            var ann = Join(s, "Walker", room);

            // an editor of the library changes the rock: new text and version 2
            var rock = s.Library.FeatureTable.Items["rock"];
            rock.Long = "A grey rock, version 2."; rock.Version = 2;
            s.Library.MetaTable.BumpVersion();

            Run(s.Update, s.Cy, room.Id + " dry");
            Assert.Contains("Dry run: ", s.Cy.All);
            Type(ann, "look rock");
            Assert.Contains("version 1.", ann.All); // a dry run changed nothing

            Run(s.Update, s.Cy, room.Id);
            Assert.Contains("a grey rock [rock]: updated v1->v2", s.Cy.All);
            Type(ann, "look rock");
            Assert.Contains("A grey rock, version 2.", ann.All);
            Assert.Equal(description, room.LongDescription);
            Assert.Contains(room.Features, f => f.ShortDescription == "a hand made shrine");
            Type(ann, "look shrine");
            Assert.Contains("Added by hand.", ann.All);

            Run(s.Update, s.Cy, room.Id);
            Assert.Contains("a grey rock [rock]: unchanged", s.Cy.All);
        }

        // TG-41
        [Fact]
        public void Update_ADeletedTemplateIsReportedAndTheFeatureStaysForThePlayer()
        {
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            var room = GrassRoom(s);
            var ann = Join(s, "Walker", room);
            s.Library.FeatureTable.Items.Remove("rock");
            s.Library.MetaTable.BumpVersion();
            Run(s.Update, s.Cy, room.Id);
            Assert.Contains("template deleted, left unchanged", s.Cy.All);
            Type(ann, "look rock");
            Assert.Contains("A grey rock, version 1.", ann.All);
        }

        // TG-42
        [Fact]
        public void Update_OnAHandAuthoredRoomOrAnUnknownMap_ChangesNothing()
        {
            var s = NewScene();
            GenerateAndImport(s);
            LoadLive(s);
            s.Rooms.Insert(new Room(s.Rooms) { Id = "default.study", ShortDescription = "a study", LongDescription = "A study.", Area = "default" });
            Run(s.Update, s.Cy, "default.study");
            Assert.Contains("default.study: not a generated room", s.Cy.All);
            Run(s.Update, s.Cy, "map nowhere");
            Assert.Equal("No generated rooms found for map 'nowhere'.", s.Cy.Heard.Single());
            Assert.Empty(s.Audit.Rows);
        }

        // ---------------------------------------------------------------- the library seed

        // TG-50
        [Fact]
        public void TheShippedLibrarySeed_CreatesTheDefaultAreaFourTerrainTypesAndTheDocumentedEntries_AndASecondStartDoesNotReseed()
        {
            var store = new FakeLibraryStore();
            var areas = new FakeAreaRepository();
            var first = LibrarySeed.SeedIfFresh(store, areas, LibrarySeed.ReadEmbedded());
            Assert.Empty(first.Errors);
            Assert.True(first.Seeded);
            Assert.True(first.AreaCreated);
            Assert.Equal(4, first.TerrainTypes);
            Assert.Equal(13, first.Fragments);
            Assert.Equal(4, first.Features);
            Assert.Equal(12, first.Phrases);
            Assert.Equal("Default", areas.Get("default").Name);
            Assert.Equal(new[] { "default.forest", "default.grass", "default.ocean", "default.river" }, store.TerrainTypeTable.Items.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            // an admin edit survives the next start
            store.FragmentTable.Items.Remove(store.FragmentTable.Items.Keys.First());
            var second = LibrarySeed.SeedIfFresh(store, areas, LibrarySeed.ReadEmbedded());
            Assert.True(second.AlreadySeeded);
            Assert.False(second.Seeded);
            Assert.Equal(12, store.FragmentTable.Items.Count);
        }

        // TG-51
        [Fact]
        public void EveryEntityOfTheShippedSeed_IsScopedToExactlyOneExistingTerrainType()
        {
            var s = NewScene(addRock: false);
            var types = new HashSet<string>(s.Library.TerrainTypeTable.Items.Keys);
            Assert.All(s.Library.FragmentTable.Items.Values, f => Assert.Contains(f.Terrain, types));
            Assert.All(s.Library.FeatureTable.Items.Values, f => Assert.Contains(f.Terrain, types));
            Assert.All(s.Library.PhraseTable.Items.Values, p => { Assert.Contains(p.Terrain, types); Assert.Contains(p.NeighborTerrain, types); Assert.Contains("{dir}", p.Text); });
        }
    }
}
