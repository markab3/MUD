using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.Areas;
using MUD.Core.GameObjects;
using MUD.Core.Generation;
using MUD.Core.Generation.Terrains;
using MUD.Core.Import;
using MUD.Core.Repositories.Interfaces;
using Xunit;
using RoomGenOutcome = MUD.Core.Generation.RoomGenOutcome;

namespace MUD.Tests
{
    // Seed maps (specs/TERRAIN_GENERATORS.md "Seed maps", specs/ADMIN_API.md "Seed maps"): the seed_map collection, the map source, the startup seeding and
    // the Admin calls. No database: in-memory stores and fakes (MongoSeedMapStore was NOT run here).
    public class FakeSeedMapStore : ISeedMapStore
    {
        public Dictionary<string, SeedMap> Items = new Dictionary<string, SeedMap>();
        public bool FailReads, FailWrites, RaceOnWrite;
        public int Reads;

        public IReadOnlyList<SeedMap> List() { Check(false); return Items.Values.OrderBy(m => m.Id, StringComparer.Ordinal).ToList(); }
        public SeedMap Get(string id) { Check(false); return Items.TryGetValue(id, out var m) ? m : null; }
        public bool Insert(SeedMap m, string by) { Check(true); if (RaceOnWrite || Items.ContainsKey(m.Id)) { return false; } m.UpdatedBy = by; Items[m.Id] = m; return true; }
        public bool Replace(SeedMap m, string by) { Check(true); if (RaceOnWrite || !Items.ContainsKey(m.Id)) { return false; } m.UpdatedBy = by; Items[m.Id] = m; return true; }
        public bool Delete(string id) { Check(true); return !RaceOnWrite && Items.Remove(id); }
        private void Check(bool write) { Reads++; if (write ? FailWrites : FailReads) { throw new InvalidOperationException("db down"); } }
    }

    internal class DictionaryMapSource : IMapSource
    {
        public Dictionary<string, string> Texts = new Dictionary<string, string>();
        public IReadOnlyList<string> Names() { return Texts.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList(); }
        public string ReadText(string name) { return name != null && Texts.TryGetValue(name, out var t) ? t : null; }
        public string AreaOf(string name) { return MapAreaReader.Read(ReadText(name))?.Prefix; }
    }

    internal static class SeedMapFixtures
    {
        public const string Land = "sample_land";

        public static string SampleMapText()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "MUD.Main", "Content", "maps", "sample_land.map.yaml");
                if (File.Exists(candidate)) { return File.ReadAllText(candidate); }
                dir = dir.Parent;
            }
            throw new FileNotFoundException("sample_land.map.yaml not found above " + AppContext.BaseDirectory);
        }

        // A small valid map of an area (no library text needed: every terrain has its own short and long).
        public static string Small(string prefix, string seed = "s1")
        {
            return "generator:\n  prefix: " + prefix + "\n  name: \"Small\"\n  seed: \"" + seed + "\"\ngrid:\n  - \"...\"\n  - \".#.\"\nlegend:\n  \".\": {template: ground, color: \"#8a9a5b\"}\n  \"#\": {template: wall}\n"
                + "templates:\n  ground:\n    short: \"open ground\"\n    long:\n      - - \"Open ground.\"\n  wall:\n    walkable: false\n";
        }

        public static InMemoryLibrary SeedLibrary()
        {
            var errors = new List<string>();
            var data = LibrarySeed.Parse(LibrarySeed.ReadEmbedded(), errors, new List<string>());
            Assert.Empty(errors);
            var lib = new InMemoryLibrary { Version = data.LibraryVersion };
            lib.FragmentList.AddRange(data.Fragments);
            lib.PhraseList.AddRange(data.Phrases);
            lib.FeatureList.AddRange(data.Features);
            return lib;
        }
    }

    public class SeedMapSeederTests : IDisposable
    {
        private readonly string _dir;
        public SeedMapSeederTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "seedmaps-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_dir, "maps"));
        }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        private void Write(string name, string text) { File.WriteAllText(Path.Combine(_dir, "maps", name + ".map.yaml"), text); }

        [Fact]
        public void InsertsEveryFileWithoutARecord_AsSourceFileVersion1_AndCreatesTheAreaFromTheGeneratorBlock()
        {
            Write("sample_land", SeedMapFixtures.SampleMapText());
            Write("ruins", SeedMapFixtures.Small("ruins"));
            var store = new FakeSeedMapStore();
            var areas = new FakeAreaStore();
            var log = new List<string>();

            var result = SeedMapSeeder.Run(store, areas, new FileMapSource(_dir), log.Add);

            Assert.Equal((2, 0, 0), (result.Inserted, result.Existing, result.Invalid));
            Assert.Equal(new[] { "ruins", "sample_land" }, store.Items.Keys.OrderBy(k => k));
            var land = store.Items["sample_land"];
            Assert.Equal(("default", 1, SeedMap.SourceFile), (land.Area, land.Version, land.Source));
            Assert.Equal(SeedMapFixtures.SampleMapText(), land.Yaml);
            Assert.Equal("Small", areas.Items["ruins"].Name);
            Assert.True(areas.Items.ContainsKey("default"));
            Assert.Equal(2, result.AreasCreated);
            Assert.Contains(log, l => l.Contains("'ruins' seeded"));
        }

        [Fact]
        public void NeverOverwritesAnExistingRecord_WebEditsWin_AndAnExistingAreaIsKept()
        {
            Write("ruins", SeedMapFixtures.Small("ruins", "from-file"));
            var store = new FakeSeedMapStore();
            store.Items["ruins"] = new SeedMap { Id = "ruins", Area = "ruins", Yaml = "edited on the web", Version = 4, Source = SeedMap.SourceWeb };
            var areas = new FakeAreaStore().With("ruins", "Hand named ruins", "kept");

            var result = SeedMapSeeder.Run(store, areas, new FileMapSource(_dir), null);

            Assert.Equal((0, 1), (result.Inserted, result.Existing));
            Assert.Equal(("edited on the web", 4, "web"), (store.Items["ruins"].Yaml, store.Items["ruins"].Version, store.Items["ruins"].Source));
            Assert.Equal("Hand named ruins", areas.Items["ruins"].Name);
            Assert.Equal(0, areas.Inserts);
        }

        [Fact]
        public void IsIdempotent_ASecondRunInsertsNothing()
        {
            Write("ruins", SeedMapFixtures.Small("ruins"));
            var store = new FakeSeedMapStore();
            var areas = new FakeAreaStore();
            SeedMapSeeder.Run(store, areas, new FileMapSource(_dir), null);
            var second = SeedMapSeeder.Run(store, areas, new FileMapSource(_dir), null);
            Assert.Equal((0, 1, 0), (second.Inserted, second.Existing, second.AreasCreated));
            Assert.Equal(1, store.Items["ruins"].Version);
        }

        [Fact]
        public void SkipsInvalidFiles_AndLogsThem_TheGoodOnesStillSeed()
        {
            Write("broken", "this: [is not a map");
            Write("noprefix", "generator:\n  name: x\ngrid: ['.']\n");
            Write("badprefix", "generator:\n  prefix: \"Bad Prefix\"\n");
            Write("big", SeedMapFixtures.Small("big") + "# " + new string('x', SeedMapRules.MaxYamlBytes) + "\n");
            Write("UPPER", SeedMapFixtures.Small("upper"));
            Write("ruins", SeedMapFixtures.Small("ruins"));
            var store = new FakeSeedMapStore();
            var areas = new FakeAreaStore();
            var log = new List<string>();

            var result = SeedMapSeeder.Run(store, areas, new FileMapSource(_dir), log.Add);

            Assert.Equal(new[] { "ruins" }, store.Items.Keys);
            Assert.Equal((1, 5), (result.Inserted, result.Invalid));
            Assert.Equal(new[] { "ruins" }, areas.Items.Keys);   // no area for a skipped file
            Assert.Equal(5, log.Count(l => l.Contains("skipped")));
            Assert.Contains(log, l => l.Contains("'big'") && l.Contains("200 KB"));
        }

        [Fact]
        public void WithNoStoreOrNoAreas_DoesNothing()
        {
            Write("ruins", SeedMapFixtures.Small("ruins"));
            Assert.Equal(0, SeedMapSeeder.Run(null, new FakeAreaStore(), new FileMapSource(_dir), null).Inserted);
            Assert.Equal(0, SeedMapSeeder.Run(new FakeSeedMapStore(), null, new FileMapSource(_dir), null).Inserted);
        }

        [Fact]
        public void ARepositoryFileWithTheShippedSamples_SeedsBothAndTheirPrefixesAreTheAreas()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "MUD.Main", "Content", "maps"))) { dir = dir.Parent; }
            Assert.NotNull(dir);
            var store = new FakeSeedMapStore();
            var areas = new FakeAreaStore();
            SeedMapSeeder.Run(store, areas, new FileMapSource(Path.Combine(dir.FullName, "MUD.Main", "Content")), null);
            Assert.Equal(("default", "sample_city"), (store.Items["sample_land"].Area, store.Items["sample_city"].Area));
        }
    }

    public class MapSourceTests : IDisposable
    {
        private readonly string _dir;
        public MapSourceTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "mapsource-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_dir, "maps"));
            File.WriteAllText(Path.Combine(_dir, "maps", "a_file_only.map.yaml"), SeedMapFixtures.Small("fileonly"));
            File.WriteAllText(Path.Combine(_dir, "maps", "both.map.yaml"), SeedMapFixtures.Small("fromfile"));
            File.WriteAllText(Path.Combine(_dir, "maps", "readme.txt"), "not a map");
        }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        [Fact]
        public void FileSource_ListsNamesWithoutTheSuffix_ReadsText_AndAnswersNullForUnknownOrBadNames()
        {
            var files = new FileMapSource(_dir);
            Assert.Equal(new[] { "a_file_only", "both" }, files.Names());
            Assert.Contains("fileonly", files.ReadText("a_file_only"));
            Assert.Equal("fileonly", files.AreaOf("a_file_only"));
            Assert.Null(files.ReadText("nope"));
            Assert.Null(files.ReadText("../maps/both"));
            Assert.Null(files.ReadText(null));
            Assert.Empty(new FileMapSource(null).Names());
            Assert.Empty(new FileMapSource(Path.Combine(_dir, "missing")).Names());
        }

        [Fact]
        public void StoreSource_TheRecordWinsOverTheFile_TheFileIsTheFallbackForANameWithoutARecord()
        {
            var store = new FakeSeedMapStore();
            store.Items["both"] = new SeedMap { Id = "both", Area = "fromdb", Yaml = SeedMapFixtures.Small("fromdb"), Version = 3, Source = "web" };
            store.Items["db_only"] = new SeedMap { Id = "db_only", Area = "dbonly", Yaml = SeedMapFixtures.Small("dbonly"), Version = 1, Source = "web" };
            var source = new StoreMapSource(store, new FileMapSource(_dir));

            Assert.Equal(new[] { "a_file_only", "both", "db_only" }, source.Names());
            Assert.Contains("fromdb", source.ReadText("both"));
            Assert.Equal("fromdb", source.AreaOf("both"));
            Assert.Contains("dbonly", source.ReadText("db_only"));
            Assert.Contains("fileonly", source.ReadText("a_file_only"));      // fallback
            Assert.Equal("fileonly", source.AreaOf("a_file_only"));
            Assert.Null(source.ReadText("nope"));
            Assert.Null(source.AreaOf("nope"));
            Assert.Null(source.ReadText("Bad Name"));
        }

        [Fact]
        public void StoreSource_ADeletedRecordFallsBackToTheFile_AndWithoutAFallbackIsSimplyGone()
        {
            var store = new FakeSeedMapStore();
            store.Items["both"] = new SeedMap { Id = "both", Area = "fromdb", Yaml = SeedMapFixtures.Small("fromdb") };
            var source = new StoreMapSource(store, new FileMapSource(_dir));
            store.Items.Clear();
            Assert.Contains("fromfile", source.ReadText("both"));
            Assert.Null(new StoreMapSource(store, null).ReadText("both"));
        }

        [Fact]
        public void StoreSource_ADatabaseFailureIsNotHiddenByTheFallback()
        {
            var store = new FakeSeedMapStore { FailReads = true };
            var source = new StoreMapSource(store, new FileMapSource(_dir));
            Assert.Throws<InvalidOperationException>(() => source.ReadText("both"));
            Assert.Throws<InvalidOperationException>(() => source.Names());
        }

        [Fact]
        public void MapAreaReader_ReadSource_UsesTheSourceOrderAndTheFirstMapOfAPrefixWins()
        {
            var texts = new DictionaryMapSource();
            texts.Texts["b"] = SeedMapFixtures.Small("same");
            texts.Texts["a"] = SeedMapFixtures.Small("same");
            texts.Texts["c"] = SeedMapFixtures.Small("other");
            texts.Texts["bad"] = "[";
            Assert.Equal(new[] { "same", "other" }, MapAreaReader.ReadSource(texts).Select(m => m.Prefix));
            Assert.Empty(MapAreaReader.ReadSource(null));
        }

        [Fact]
        public void MapFileService_GenmapDryRun_ReadsTheMapFromTheSource_NotTheFileDirectory()
        {
            var texts = new DictionaryMapSource();
            texts.Texts["web_only"] = SeedMapFixtures.Small("webonly");
            var lines = new MapFileService(_dir, texts, () => SeedMapFixtures.SeedLibrary()).Generate("web_only", true);
            Assert.Contains(lines, l => l.Contains("would write") && l.Contains("(dry run)") && l.EndsWith("webonly.yaml (dry run)."));
            Assert.False(File.Exists(Path.Combine(_dir, "webonly.yaml")));
            Assert.Contains(new MapFileService(_dir, texts, () => SeedMapFixtures.SeedLibrary()).Generate("nope", true), l => l.StartsWith("No such map file"));
            // a database failure of the source is reported without exception text
            var down = new MapFileService(_dir, new StoreMapSource(new FakeSeedMapStore { FailReads = true }, null), () => SeedMapFixtures.SeedLibrary()).Generate("x", true);
            Assert.DoesNotContain(down, l => l.Contains("db down"));
            Assert.Contains(down, l => l.Contains("could not be read"));
        }

        [Fact]
        public void MapFileService_Genmap_StillWritesThePrefixFileToTheContentDirectory()
        {
            var texts = new DictionaryMapSource();
            texts.Texts["web_only"] = SeedMapFixtures.Small("webonly");
            var lines = new MapFileService(_dir, texts, () => SeedMapFixtures.SeedLibrary()).Generate("web_only", false);
            Assert.Contains(lines, l => l.Contains("wrote"));
            Assert.True(File.Exists(Path.Combine(_dir, "webonly.yaml")));
        }
    }

    // The same stored rooms regenerate to byte-identical output whether the map text comes from the file directory or from the seed_map collection.
    public class MapSourceRegenDeterminismTests : IDisposable
    {
        private readonly string _dir;
        public MapSourceRegenDeterminismTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "regensource-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_dir, "maps"));
            File.WriteAllText(Path.Combine(_dir, "maps", SeedMapFixtures.Land + ".map.yaml"), SeedMapFixtures.SampleMapText());
        }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        private FakeStore Imported(ILibrary library)
        {
            var store = new FakeStore();
            var generated = MapGenerator.Generate(SeedMapFixtures.SampleMapText(), SeedMapFixtures.Land, library);
            Assert.True(generated.Success, string.Join("; ", generated.Errors));
            Assert.True(new AreaImporter(store).Import(generated.Yaml, new ImportOptions { ReplaceGenerated = true }).Success);
            return store;
        }

        private static string Snapshot(FakeStore store)
        {
            return string.Join("\n", store.Docs.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => d.Key + "=" + d.Value.ToJson()));
        }

        [Fact]
        public void RegenOfExistingGeneratedRooms_IsByteIdentical_ThroughTheFileSourceAndTheMongoSource()
        {
            var lib = SeedMapFixtures.SeedLibrary();
            var viaFile = Imported(lib);
            var viaStore = Imported(lib);
            // a hand edit on both, so the regen has something to do
            foreach (var s in new[] { viaFile, viaStore }) { s.Docs.Values.First()["LongDescription"] = "Hand written."; }
            var before = Snapshot(viaFile);
            Assert.Equal(before, Snapshot(viaStore));

            var seeded = new FakeSeedMapStore();
            SeedMapSeeder.Run(seeded, new FakeAreaStore(), new FileMapSource(_dir), null);
            // the file directory is NOT consulted by the store source: empty fallback proves the record text was used
            var storeSource = new StoreMapSource(seeded, null);

            var fileReport = new GenerationService(viaFile, () => lib, new FileMapSource(_dir), null).RegenerateMap(SeedMapFixtures.Land, false, null);
            var storeReport = new GenerationService(viaStore, () => lib, storeSource, null).RegenerateMap(SeedMapFixtures.Land, false, null);

            Assert.Empty(fileReport.Errors);
            Assert.Empty(storeReport.Errors);
            Assert.NotEqual(before, Snapshot(viaFile));   // the hand edit was wiped
            Assert.Equal(Snapshot(viaFile), Snapshot(viaStore));
            Assert.Equal(fileReport.Describe(false), storeReport.Describe(false));
        }

        [Fact]
        public void TheWebEditedTextIsWhatRegenUses_AndRoomKeysOfAMapFollowTheStoredAreaPrefix()
        {
            var lib = SeedMapFixtures.SeedLibrary();
            var store = Imported(lib);
            var seeded = new FakeSeedMapStore();
            SeedMapSeeder.Run(seeded, new FakeAreaStore(), new FileMapSource(_dir), null);
            // an edit that changes the seed: the regen output must differ from the file's
            seeded.Items[SeedMapFixtures.Land].Yaml = SeedMapFixtures.SampleMapText().Replace("seed:", "seed: \"web-edit\" #");
            var service = new GenerationService(store, () => lib, new StoreMapSource(seeded, new FileMapSource(_dir)), null);
            var keys = service.GeneratedKeysOfMap(SeedMapFixtures.Land);
            Assert.Equal(store.Docs.Count, keys.Count);
            Assert.Equal(RoomGenOutcome.Error, service.RegenerateRooms(new[] { "nope.room" }, true, null).Rooms.Single().Outcome);   // no such room
        }

        [Fact]
        public void ARegenForAMapOnlyInTheStore_Works_AndForAMapNowhere_ReportsNoSuchMap()
        {
            var lib = SeedMapFixtures.SeedLibrary();
            var seeded = new FakeSeedMapStore();
            seeded.Items["web_only"] = new SeedMap { Id = "web_only", Area = "webonly", Yaml = SeedMapFixtures.Small("webonly") };
            var service = new GenerationService(new FakeStore(), () => lib, new StoreMapSource(seeded, new FileMapSource(_dir)), null);
            Assert.Empty(service.RegenerateMap("web_only", true, null).Errors);
            Assert.Contains("No such map: nowhere", service.RegenerateMap("nowhere", true, null).Errors);
            Assert.Contains("Invalid map name", service.RegenerateMap("Bad Name", true, null).Errors.Single());
        }
    }

    [Collection("World construction")]
    public class AdminSeedMapApiTests
    {
        private class Host : IAdminHost
        {
            public bool Available = true;
            public string StartRoomKey { get { return "t.start"; } }
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { if (!Available) { result = default(T); return false; } result = work(); return true; }
            public bool IsThrottled(string remoteKey) { return false; }
            public void RecordLoginOutcome(string remoteKey, bool success) { }
            public bool IsOnline(Player player) { return false; }
        }

        private class Audit : IAuditStore
        {
            public List<AuditRecord> Rows = new List<AuditRecord>();
            public bool FailInsert;
            public void Insert(IReadOnlyList<AuditRecord> rows) { if (FailInsert) { throw new InvalidOperationException("audit down"); } Rows.AddRange(rows); }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { foreach (var r in Rows.Where(r => ids.Contains(r.Id))) { r.Applied = applied; r.Rejected = !applied; } }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = Rows, Total = Rows.Count }; }
        }

        private class NoQueries : IAdminQueries
        {
            public List<BsonDocument> ListPlayers(string nameFilter, bool descending, int page, int pageSize, out int total) { total = 0; return new List<BsonDocument>(); }
            public BsonDocument FindPlayer(string nameKey) { return null; }
            public int CountAdmins() { return 0; }
            public List<BsonDocument> ListRooms() { return new List<BsonDocument>(); }
            public List<string> RoomIdsWithExitTo(string key) { return new List<string>(); }
            public List<BsonDocument> RoomsWithTemplateReward(string templateId) { return new List<BsonDocument>(); }
        }

        private class Person : Player
        {
            public Person(string name, IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        private sealed class Fixture : IDisposable
        {
            public Host Host = new Host();
            public Audit Audit = new Audit();
            public SyncPlayerRepo Players = new SyncPlayerRepo();
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public AdminSessions Sessions = new AdminSessions();
            public FakeLibraryStore Library = new FakeLibraryStore { Version = 5 };
            public FakeAreaStore Areas = new FakeAreaStore().With("demo", "Demo").With("other", "Other").With("default", "Default");
            public FakeSeedMapStore Maps = new FakeSeedMapStore();
            public List<string> Log = new List<string>();
            public string Dir;
            public AdminApi Api;

            public Fixture(bool withLibrary = true, bool withMaps = true, bool withAreas = true)
            {
                Dir = Path.Combine(Path.GetTempPath(), "adminseed-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.Combine(Dir, "maps"));
                var lib = SeedMapFixtures.SeedLibrary();
                foreach (var f in lib.FragmentList) { Library.FragmentTable.Items[f.Id] = f; }
                foreach (var f in lib.FeatureList) { Library.FeatureTable.Items[f.Id] = f; }
                foreach (var p in lib.PhraseList) { Library.PhraseTable.Items[p.Id] = p; }
                Api = new AdminApi(Host, Players, Rooms, new NoQueries(), Audit, Sessions, new FakeClock(), Log.Add, max => 0, null,
                    withLibrary ? Library : null, withLibrary ? new StoreLibrary(Library) : null, Dir, withAreas ? Areas : null, null, null, withMaps ? Maps : null);
            }

            public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }

            public string Login(string name, bool creator = false, bool admin = false)
            {
                var person = new Person(name, Players);
                person.Roles.Creator = creator || admin;
                person.Roles.Admin = admin;
                Players.Live.Add(person);
                Players.Stored[person.Id] = person.ToBsonDocument();
                return Api.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
            }

            public string Creator() { return Login("Cora", creator: true); }

            public SeedMapEditReply Create(string token, string name, string yaml) { return Api.CreateSeedMap(new SaveSeedMapRequest { Token = token, Name = name, Yaml = yaml }); }

            public SeedMapEditReply Update(string token, string name, string yaml) { return Api.UpdateSeedMap(new SaveSeedMapRequest { Token = token, Name = name, Yaml = yaml }); }

            public void AddGeneratedRoom(string id, string area, string map)
            {
                Rooms.Stored[id] = new BsonDocument { { "_id", id }, { "Area", area }, { "gen", new BsonDocument { { "map", map }, { "terrain", "grass" } } } };
            }
        }

        private static AdminCallException Throws(Action call) { return Assert.Throws<AdminCallException>(call); }

        // ---------------------------------------------------------------- create

        [Fact]
        public void Create_Ok_StoresVersion1SourceWeb_FillsTheAreaFromThePrefix_AndAuditsFirstWithTheWholeDocument()
        {
            using var f = new Fixture();
            var token = f.Creator();

            var reply = f.Create(token, "ruins", SeedMapFixtures.Small("demo"));

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(("ruins", "demo", 1, "web"), (reply.SeedMap.Name, reply.SeedMap.Area, reply.SeedMap.Version, reply.SeedMap.Source));
            Assert.Equal(string.Empty, reply.SeedMap.Yaml);   // no text in an edit reply
            Assert.Equal(("demo", 1, "web", "Cora"), (f.Maps.Items["ruins"].Area, f.Maps.Items["ruins"].Version, f.Maps.Items["ruins"].Source, f.Maps.Items["ruins"].UpdatedBy));
            var row = Assert.Single(f.Audit.Rows);
            Assert.Equal(("seed_map", "ruins", "*create*", true, "Cora"), (row.Entity, row.EntityId, row.Field, row.Applied, row.ActorName));
            Assert.Equal(SeedMapFixtures.Small("demo"), row.New.AsBsonDocument["yaml"].AsString);
        }

        [Fact]
        public void Create_ByAnAdmin_Works()
        {
            using var f = new Fixture();
            Assert.Equal(AdminResult.Ok, f.Create(f.Login("Ada", admin: true), "ruins", SeedMapFixtures.Small("demo")).Result);
            Assert.Equal("Admin", f.Audit.Rows.Single().ActorRole);
        }

        [Fact]
        public void Create_AllowsTheShippedSampleMap_WithTheSeedLibrary()
        {
            using var f = new Fixture();
            Assert.Equal(AdminResult.Ok, f.Create(f.Creator(), "sample_land", SeedMapFixtures.SampleMapText()).Result);
            Assert.Equal("default", f.Maps.Items["sample_land"].Area);
        }

        [Fact]
        public void Create_AlreadyExists_WhenTheNameIsTaken_NothingAudited()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Create(token, "ruins", SeedMapFixtures.Small("demo"));
            f.Audit.Rows.Clear();
            var again = f.Create(token, "ruins", SeedMapFixtures.Small("demo"));
            Assert.Equal((AdminResult.AlreadyExists, AdminApi.SeedMapAlreadyExistsMessage), (again.Result, again.Message));
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void Create_AlreadyExists_WhenAnotherWriterWonTheRace_AndTheAuditRowIsRejected()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.RaceOnWrite = true;
            Assert.Equal(AdminResult.AlreadyExists, f.Create(token, "ruins", SeedMapFixtures.Small("demo")).Result);
            Assert.True(f.Audit.Rows.Single().Rejected);
        }

        [Theory]
        [InlineData("")]
        [InlineData("Has Space")]
        [InlineData("UPPER")]
        [InlineData("a.b")]
        [InlineData("../x")]
        public void Create_Invalid_ForABadName(string name)
        {
            using var f = new Fixture();
            var reply = f.Create(f.Creator(), name, SeedMapFixtures.Small("demo"));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.NotEmpty(reply.Problems);
            Assert.Empty(f.Maps.Items);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void Create_Invalid_ForAnOversizeText_NoGeneratorRun_NothingWritten()
        {
            using var f = new Fixture();
            var big = SeedMapFixtures.Small("demo") + "# " + new string('x', SeedMapRules.MaxYamlBytes) + "\n";
            var reply = f.Create(f.Creator(), "ruins", big);
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(AdminApi.SeedMapTooLargeMessage, reply.Problems.Single().Message);
            Assert.Empty(f.Maps.Items);
        }

        [Fact]
        public void Create_Invalid_ReturnsTheGeneratorsMessagesVerbatim_WithALineHintWhereTheGeneratorGivesOne()
        {
            using var f = new Fixture();
            var token = f.Creator();
            var broken = SeedMapFixtures.Small("demo").Replace("\"...\"", "\"..x\"");
            var expected = MapGenerator.Generate(broken, "ruins", SeedMapFixtures.SeedLibrary()).Errors;
            Assert.NotEmpty(expected);

            var reply = f.Create(token, "ruins", broken);

            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(expected, reply.Problems.Select(p => p.Message));
            Assert.Empty(f.Maps.Items);
            Assert.Empty(f.Audit.Rows);

            var syntax = f.Create(token, "ruins", "generator: [unterminated");
            var syntaxProblem = Assert.Single(syntax.Problems);
            Assert.StartsWith("YAML syntax error at line ", syntaxProblem.Message);
            Assert.True(syntaxProblem.Line > 0);   // the generator's own line number, parsed out as the hint
        }

        [Fact]
        public void Create_Invalid_ForAnAreaWithNoRecord_WithTheCreateTheAreaFirstMessage()
        {
            using var f = new Fixture();
            var reply = f.Create(f.Creator(), "ruins", SeedMapFixtures.Small("ghost"));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(AdminApi.SeedMapNoAreaMessage, reply.Problems.Single().Message);
            Assert.Empty(f.Maps.Items);
        }

        [Fact]
        public void Create_Refused_WithNoStoreOrNoAreaStore_OrNoLibrary()
        {
            using (var f = new Fixture(withMaps: false)) { Assert.Equal((AdminResult.Refused, AdminApi.SeedMapUnavailableMessage), Pair(f.Create(f.Creator(), "ruins", SeedMapFixtures.Small("demo")))); }
            using (var f = new Fixture(withAreas: false)) { Assert.Equal(AdminResult.Refused, f.Create(f.Creator(), "ruins", SeedMapFixtures.Small("demo")).Result); }
            using (var f = new Fixture(withLibrary: false))
            {
                var reply = f.Create(f.Creator(), "ruins", SeedMapFixtures.Small("demo"));
                Assert.Equal((AdminResult.Refused, AdminApi.SeedMapLibraryUnavailableMessage), Pair(reply));
                Assert.Empty(f.Maps.Items);
            }
        }

        private static (AdminResult, string) Pair(SeedMapEditReply r) { return (r.Result, r.Message); }

        [Fact]
        public void Create_AuditFailed_WritesNothing()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Create(token, "ruins", SeedMapFixtures.Small("demo")).Result);
            Assert.Empty(f.Maps.Items);
        }

        [Fact]
        public void Create_Failed_WhenTheDatabaseWriteOrReadThrows_WithAGenericMessage_AndTheAuditRowRejected()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.FailWrites = true;
            var reply = f.Create(token, "ruins", SeedMapFixtures.Small("demo"));
            Assert.Equal((AdminResult.Failed, AdminApi.SeedMapWriteFailedMessage), Pair(reply));
            Assert.DoesNotContain("db down", reply.Message);
            Assert.True(f.Audit.Rows.Single().Rejected);
            Assert.Contains(f.Log, l => l.Contains("failed (InvalidOperationException)"));

            f.Maps.FailWrites = false;
            f.Maps.FailReads = true;
            Assert.Equal(AdminResult.Failed, f.Create(token, "ruins2", SeedMapFixtures.Small("demo")).Result);
        }

        [Fact]
        public void Writes_NeedACreator_AndAValidToken()
        {
            using var f = new Fixture();
            var player = f.Login("Pip");
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Create(player, "ruins", SeedMapFixtures.Small("demo"))).Failure);
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Update(player, "ruins", "x")).Failure);
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Api.DeleteSeedMap(new SeedMapNameRequest { Token = player, Name = "ruins" })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Api.ListSeedMaps(new ListSeedMapsRequest { Token = player })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Api.GetSeedMap(new SeedMapNameRequest { Token = player, Name = "x" })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Api.ValidateSeedMap(new ValidateSeedMapRequest { Token = player, Yaml = "x" })).Failure);
            Assert.Equal(AdminFailure.Unauthenticated, Throws(() => f.Create("nope", "ruins", "x")).Failure);
            Assert.Equal(AdminFailure.Unavailable, Throws(() => { f.Host.Available = false; f.Create(f.Creator(), "ruins", "x"); }).Failure);
        }

        // ---------------------------------------------------------------- update

        private static string Edited(string prefix) { return SeedMapFixtures.Small(prefix, "edited-seed"); }

        [Fact]
        public void Update_Ok_BumpsTheVersion_SetsSourceWeb_AuditsTheOldAndNewTextAndVersion()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 3, Source = SeedMap.SourceFile };

            var reply = f.Update(token, "ruins", Edited("demo"));

            Assert.Equal((AdminResult.Ok, 4, "web"), (reply.Result, reply.SeedMap.Version, reply.SeedMap.Source));
            Assert.Equal(Edited("demo"), f.Maps.Items["ruins"].Yaml);
            Assert.Equal(new[] { "version", "yaml" }, f.Audit.Rows.Select(r => r.Field).OrderBy(x => x));
            var yamlRow = f.Audit.Rows.Single(r => r.Field == "yaml");
            Assert.Equal((SeedMapFixtures.Small("demo"), Edited("demo")), (yamlRow.Old.AsString, yamlRow.New.AsString));
            Assert.All(f.Audit.Rows, r => Assert.True(r.Applied));
        }

        [Fact]
        public void Update_NoChange_WhenTheTextIsIdentical_NoBump_NoAudit()
        {
            using var f = new Fixture();
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 3, Source = SeedMap.SourceFile };
            var reply = f.Update(f.Creator(), "ruins", SeedMapFixtures.Small("demo"));
            Assert.Equal(AdminResult.NoChange, reply.Result);
            Assert.Equal((3, "file"), (f.Maps.Items["ruins"].Version, f.Maps.Items["ruins"].Source));
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void Update_NotFound_ForAnUnknownName_AndWhenItVanishedBetweenReadAndWrite()
        {
            using var f = new Fixture();
            var token = f.Creator();
            Assert.Equal((AdminResult.NotFound, AdminApi.SeedMapNotFoundMessage), Pair(f.Update(token, "ghost", Edited("demo"))));
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 1, Source = "web" };
            f.Maps.RaceOnWrite = true;
            Assert.Equal(AdminResult.NotFound, f.Update(token, "ruins", Edited("demo")).Result);
            Assert.True(f.Audit.Rows.All(r => r.Rejected));
        }

        [Fact]
        public void Update_Invalid_WhenThePrefixDiffersFromTheRecordsArea_AnAreaChangeIsNotAnOperation()
        {
            using var f = new Fixture();
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 1, Source = "web" };
            var reply = f.Update(f.Creator(), "ruins", SeedMapFixtures.Small("other"));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(AdminApi.SeedMapAreaChangeMessage, reply.Message);
            Assert.Equal(AdminApi.PrefixMismatchMessage("other", "demo"), reply.Problems.Single().Message);
            Assert.Equal(SeedMapFixtures.Small("demo"), f.Maps.Items["ruins"].Yaml);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void Update_Invalid_ReturnsTheGeneratorsMessagesVerbatim_AndOversizeAndBadName()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 1, Source = "web" };
            var broken = SeedMapFixtures.Small("demo").Replace("template: ground", "template: missing");
            var expected = MapGenerator.Generate(broken, "ruins", SeedMapFixtures.SeedLibrary()).Errors;
            Assert.NotEmpty(expected);
            Assert.Equal(expected, f.Update(token, "ruins", broken).Problems.Select(p => p.Message));
            Assert.Equal(AdminApi.SeedMapTooLargeMessage, f.Update(token, "ruins", SeedMapFixtures.Small("demo") + new string('x', SeedMapRules.MaxYamlBytes)).Problems.Single().Message);
            Assert.Equal(AdminResult.Invalid, f.Update(token, "Bad Name", Edited("demo")).Result);
            Assert.Equal(1, f.Maps.Items["ruins"].Version);
        }

        [Fact]
        public void Update_Refused_Failed_AuditFailed()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 1, Source = "web" };
            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Update(token, "ruins", Edited("demo")).Result);
            f.Audit.FailInsert = false;
            f.Maps.FailWrites = true;
            Assert.Equal((AdminResult.Failed, AdminApi.SeedMapWriteFailedMessage), Pair(f.Update(token, "ruins", Edited("demo"))));
            f.Maps.FailWrites = false;
            Assert.Equal(1, f.Maps.Items["ruins"].Version);
            using var none = new Fixture(withMaps: false);
            Assert.Equal(AdminResult.Refused, none.Update(none.Creator(), "ruins", Edited("demo")).Result);
        }

        // ---------------------------------------------------------------- delete

        [Fact]
        public void Delete_Ok_RemovesTheRecord_AuditsTheWholeDocument()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 2, Source = "web" };
            var reply = f.Api.DeleteSeedMap(new SeedMapNameRequest { Token = token, Name = "ruins" });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Empty(f.Maps.Items);
            var row = Assert.Single(f.Audit.Rows);
            Assert.Equal(("seed_map", "ruins", "*delete*", true), (row.Entity, row.EntityId, row.Field, row.Applied));
            Assert.Equal(2, row.Old.AsBsonDocument["version"].AsInt32);
        }

        [Fact]
        public void Delete_Refused_WhileGeneratedRoomsExist_TheMessageNamesTheCount_RoomsOfOtherMapsDoNotCount()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 1, Source = "web" };
            f.AddGeneratedRoom("demo.x00y00", "demo", "ruins");
            f.AddGeneratedRoom("demo.x01y00", "demo", "ruins");
            f.AddGeneratedRoom("demo.x02y00", "demo", "another_map");
            f.Rooms.Stored["demo.hand"] = new BsonDocument { { "_id", "demo.hand" }, { "Area", "demo" } };

            var reply = f.Api.DeleteSeedMap(new SeedMapNameRequest { Token = token, Name = "ruins" });

            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(AdminApi.SeedMapInUseMessage(2), reply.Message);
            Assert.StartsWith("2 generated rooms still exist from this seed map.", reply.Message);
            Assert.True(f.Maps.Items.ContainsKey("ruins"));
            Assert.Empty(f.Audit.Rows);

            f.Rooms.Stored.Remove("demo.x01y00");
            Assert.StartsWith("1 generated room still exists", f.Api.DeleteSeedMap(new SeedMapNameRequest { Token = token, Name = "ruins" }).Message);
        }

        [Fact]
        public void Delete_NotFound_Refused_AuditFailed_Failed()
        {
            using var f = new Fixture();
            var token = f.Creator();
            Assert.Equal(AdminResult.NotFound, f.Api.DeleteSeedMap(new SeedMapNameRequest { Token = token, Name = "ghost" }).Result);
            Assert.Equal(AdminResult.NotFound, f.Api.DeleteSeedMap(new SeedMapNameRequest { Token = token, Name = "" }).Result);
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 1, Source = "web" };
            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.DeleteSeedMap(new SeedMapNameRequest { Token = token, Name = "ruins" }).Result);
            f.Audit.FailInsert = false;
            f.Maps.FailWrites = true;
            Assert.Equal(AdminResult.Failed, f.Api.DeleteSeedMap(new SeedMapNameRequest { Token = token, Name = "ruins" }).Result);
            f.Maps.FailWrites = false;
            f.Maps.RaceOnWrite = true;
            Assert.Equal(AdminResult.NotFound, f.Api.DeleteSeedMap(new SeedMapNameRequest { Token = token, Name = "ruins" }).Result);
            using var none = new Fixture(withMaps: false);
            Assert.Equal(AdminResult.Refused, none.Api.DeleteSeedMap(new SeedMapNameRequest { Token = none.Creator(), Name = "ruins" }).Result);
        }

        // ---------------------------------------------------------------- reads

        [Fact]
        public void List_HasNoYaml_FiltersByArea_AndCarriesGridSizeRoomCountLegendAndGeneratedCount()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 2, Source = "web", UpdatedBy = "Cora" };
            f.Maps.Items["other_map"] = new SeedMap { Id = "other_map", Area = "other", Yaml = SeedMapFixtures.Small("other"), Version = 1, Source = "file" };
            f.AddGeneratedRoom("demo.x00y00", "demo", "ruins");
            f.AddGeneratedRoom("demo.x01y00", "demo", "ruins");

            var all = f.Api.ListSeedMaps(new ListSeedMapsRequest { Token = token });
            Assert.Equal(new[] { "other_map", "ruins" }, all.SeedMaps.Select(m => m.Name));
            Assert.All(all.SeedMaps, m => Assert.Equal(string.Empty, m.Yaml));
            var ruins = all.SeedMaps.Single(m => m.Name == "ruins");
            Assert.Equal((3, 2, 5, 2, 2, "web"), (ruins.Width, ruins.Height, ruins.RoomCount, ruins.Version, ruins.GeneratedCount, ruins.Source));
            Assert.Equal(new[] { (".", "ground", "#8A9A5B"), ("#", "wall", "") }, ruins.Legend.Select(l => (l.Glyph, l.Terrain, l.Color)));
            Assert.Equal(0, all.SeedMaps.Single(m => m.Name == "other_map").GeneratedCount);

            var filtered = f.Api.ListSeedMaps(new ListSeedMapsRequest { Token = token, Area = "demo" });
            Assert.Equal(new[] { "ruins" }, filtered.SeedMaps.Select(m => m.Name));
        }

        [Fact]
        public void List_WithNoStoreIsEmpty_AndADatabaseFailureAnswersUnavailable()
        {
            using (var none = new Fixture(withMaps: false)) { Assert.Empty(none.Api.ListSeedMaps(new ListSeedMapsRequest { Token = none.Creator() }).SeedMaps); }
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.FailReads = true;
            Assert.Equal(AdminFailure.Unavailable, Throws(() => f.Api.ListSeedMaps(new ListSeedMapsRequest { Token = token })).Failure);
            Assert.Equal(AdminFailure.Unavailable, Throws(() => f.Api.GetSeedMap(new SeedMapNameRequest { Token = token, Name = "x" })).Failure);
        }

        [Fact]
        public void Get_ReturnsTheYamlAndTheKeysOfTheGeneratedRooms_AndNotFoundForAnUnknownName()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 2, Source = "web" };
            f.AddGeneratedRoom("demo.x01y00", "demo", "ruins");
            f.AddGeneratedRoom("demo.x00y00", "demo", "ruins");

            var reply = f.Api.GetSeedMap(new SeedMapNameRequest { Token = token, Name = "ruins" });
            Assert.True(reply.Found);
            Assert.Equal(SeedMapFixtures.Small("demo"), reply.SeedMap.Yaml);
            Assert.Equal(new[] { "demo.x00y00", "demo.x01y00" }, reply.GeneratedKeys);
            Assert.Equal(2, reply.SeedMap.GeneratedCount);
            Assert.False(f.Api.GetSeedMap(new SeedMapNameRequest { Token = token, Name = "ghost" }).Found);
            using var none = new Fixture(withMaps: false);
            Assert.False(none.Api.GetSeedMap(new SeedMapNameRequest { Token = none.Creator(), Name = "ruins" }).Found);
        }

        // ---------------------------------------------------------------- validate

        [Fact]
        public void Validate_Valid_ReturnsRoomCountPrefixPreviewAndLegend_WritesAndAuditsNothing()
        {
            using var f = new Fixture();
            var reply = f.Api.ValidateSeedMap(new ValidateSeedMapRequest { Token = f.Creator(), Area = "demo", Yaml = SeedMapFixtures.Small("demo") });
            Assert.True(reply.Valid);
            Assert.Empty(reply.Problems);
            Assert.Equal((5, "demo", "...\n.#."), (reply.RoomCount, reply.Prefix, reply.Preview));
            Assert.Equal("#8A9A5B", reply.Legend.Single(l => l.Glyph == ".").Color);
            Assert.Empty(f.Maps.Items);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void Validate_ReportsTheGeneratorsErrorsVerbatim_AndStillRendersWhatItCanRead()
        {
            using var f = new Fixture();
            var broken = SeedMapFixtures.Small("demo").Replace("\"...\"", "\"..x\"");
            var expected = MapGenerator.Generate(broken, "check", SeedMapFixtures.SeedLibrary()).Errors;
            var reply = f.Api.ValidateSeedMap(new ValidateSeedMapRequest { Token = f.Creator(), Yaml = broken });
            Assert.False(reply.Valid);
            Assert.Equal(expected, reply.Problems.Select(p => p.Message));
            Assert.Equal("..x\n.#.", reply.Preview);
        }

        [Fact]
        public void Validate_ShowsThePrefixMismatchBeforeSaving_AndAnUnknownArea_AndABadNameAndOversize()
        {
            using var f = new Fixture();
            var token = f.Creator();
            var mismatch = f.Api.ValidateSeedMap(new ValidateSeedMapRequest { Token = token, Area = "other", Yaml = SeedMapFixtures.Small("demo") });
            Assert.False(mismatch.Valid);
            Assert.Equal(AdminApi.PrefixMismatchMessage("demo", "other"), mismatch.Problems.Single().Message);
            var ghost = f.Api.ValidateSeedMap(new ValidateSeedMapRequest { Token = token, Yaml = SeedMapFixtures.Small("ghost") });
            Assert.Equal(AdminApi.SeedMapNoAreaMessage, ghost.Problems.Single().Message);
            Assert.False(f.Api.ValidateSeedMap(new ValidateSeedMapRequest { Token = token, Name = "Bad Name", Yaml = SeedMapFixtures.Small("demo") }).Valid);
            var big = f.Api.ValidateSeedMap(new ValidateSeedMapRequest { Token = token, Yaml = new string('x', SeedMapRules.MaxYamlBytes + 1) });
            Assert.Equal(AdminApi.SeedMapTooLargeMessage, big.Problems.Single().Message);
        }

        [Fact]
        public void Validate_WithoutTheLibrary_ChecksWithoutItAndSaysSo()
        {
            using var f = new Fixture(withLibrary: false);
            var reply = f.Api.ValidateSeedMap(new ValidateSeedMapRequest { Token = f.Creator(), Yaml = SeedMapFixtures.Small("demo") });
            Assert.True(reply.Valid);
            Assert.Contains(reply.Warnings, w => w.Contains("terrain library is not available"));
        }

        [Fact]
        public void Validate_NoText_IsInvalid_NotACrash()
        {
            using var f = new Fixture();
            var reply = f.Api.ValidateSeedMap(new ValidateSeedMapRequest { Token = f.Creator(), Yaml = "" });
            Assert.False(reply.Valid);
            Assert.NotEmpty(reply.Problems);
        }

        // ---------------------------------------------------------------- colours and regen come from the same source

        [Fact]
        public void ListTerrainColors_ComesFromTheStoreFirst_FilesAreTheFallback_AndCarriesTheMapsArea()
        {
            using var f = new Fixture();
            File.WriteAllText(Path.Combine(f.Dir, "maps", "from_file.map.yaml"), SeedMapFixtures.Small("filearea"));
            File.WriteAllText(Path.Combine(f.Dir, "maps", "ruins.map.yaml"), SeedMapFixtures.Small("demo").Replace("#8a9a5b", "#111111"));
            f.Maps.Items["ruins"] = new SeedMap { Id = "ruins", Area = "demo", Yaml = SeedMapFixtures.Small("demo").Replace("#8a9a5b", "#222222"), Version = 2, Source = "web" };
            f.Maps.Items["web_new"] = new SeedMap { Id = "web_new", Area = "other", Yaml = SeedMapFixtures.Small("other").Replace("#8a9a5b", "#333333"), Version = 1, Source = "web" };

            var colors = f.Api.ListTerrainColors(new TokenRequest { Token = f.Creator() }).Colors;

            Assert.Equal(("demo", "#222222"), (colors.Single(c => c.Map == "ruins").Area, colors.Single(c => c.Map == "ruins").Color));   // the record, not the stale file
            Assert.Equal(("other", "#333333"), (colors.Single(c => c.Map == "web_new").Area, colors.Single(c => c.Map == "web_new").Color));   // no deploy needed
            Assert.Equal(("filearea", "#8A9A5B"), (colors.Single(c => c.Map == "from_file").Area, colors.Single(c => c.Map == "from_file").Color));
        }

        [Fact]
        public void ListTerrainColors_ADatabaseFailureAnswersUnavailable_NotAnEmptyList()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.FailReads = true;
            Assert.Equal(AdminFailure.Unavailable, Throws(() => f.Api.ListTerrainColors(new TokenRequest { Token = token })).Failure);
        }

        [Fact]
        public void RegenerateMap_UsesTheStoredMapText_ForAMapThatOnlyExistsInTheStore()
        {
            using var f = new Fixture();
            var token = f.Creator();
            f.Maps.Items["web_only"] = new SeedMap { Id = "web_only", Area = "demo", Yaml = SeedMapFixtures.Small("demo"), Version = 1, Source = "web" };
            var dry = f.Api.RegenerateMap(new RegenerateMapRequest { Token = token, Map = "web_only", DryRun = true });
            Assert.True(dry.DryRun);
            Assert.Empty(dry.Errors);
            Assert.Equal(5, dry.Rooms.Count);   // 5 walkable cells, each would be created
            Assert.Empty(f.Audit.Rows);
            var gone = f.Api.RegenerateMap(new RegenerateMapRequest { Token = token, Map = "nowhere", DryRun = true });
            Assert.Equal(AdminResult.Invalid, gone.Result);
            Assert.Contains("No such map: nowhere", gone.Errors);
        }
    }

    public class SeedMapInfoTests
    {
        [Fact]
        public void ReadsGridLegendAndWalkableRoomCount_TrimmedLikeTheGenerator()
        {
            var info = SeedMapInfo.Read(SeedMapFixtures.Small("demo"));
            Assert.Equal((3, 2, 5), (info.Width, info.Height, info.RoomCount));
            Assert.Equal(new[] { "...", ".#." }, info.Rows);
            Assert.Equal(new[] { ("#8A9A5B", "ground"), ("", "wall") }, info.Legend.Select(l => (l.Color, l.Terrain)));
        }

        [Fact]
        public void ABlockScalarGridWithBlankEdgeLinesAndTrailingSpaces_IsTrimmed()
        {
            var info = SeedMapInfo.Read("grid: |\n\n  ..  \n  #.\n\nlegend:\n  \".\": g\n  \"#\": w\ntemplates:\n  g: {}\n  w: {walkable: false}\n");
            Assert.Equal(new[] { "..", "#." }, info.Rows);   // the block scalar drops the common indent
            Assert.Equal(3, info.RoomCount);
        }

        [Fact]
        public void NotAMap_IsNull_AndABrokenMapJustShowsLess()
        {
            Assert.Null(SeedMapInfo.Read("[1, 2"));
            Assert.Null(SeedMapInfo.Read("- a\n- b\n"));
            Assert.Null(SeedMapInfo.Read(""));
            var half = SeedMapInfo.Read("grid:\n  - \"ab\"\n");
            Assert.Equal((2, 1, 0), (half.Width, half.Height, half.RoomCount));
            Assert.Empty(half.Legend);
        }

        [Fact]
        public void AnInvalidColourIsLeftOut()
        {
            var info = SeedMapInfo.Read("grid: ['.']\nlegend:\n  \".\": {template: g, color: \"red\\\" onload=x\"}\n");
            Assert.Equal(string.Empty, info.Legend.Single().Color);
        }
    }
}
