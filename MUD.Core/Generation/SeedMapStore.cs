using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using MUD.Core.Areas;
using MUD.Core.Generation.Terrains;
using MUD.Core.Import;
using MUD.Data;

namespace MUD.Core.Generation
{
    // A seed map: the generator's ASCII map file (specs/TERRAIN_GENERATORS.md), stored in MongoDB (collection "seed_map") so that edits made on the
    // website survive a deploy. The id is the map name (the file name stem); the area is the map's generator.prefix.
    public sealed class SeedMap
    {
        public const string SourceFile = "file";   // seeded from a repository file and never edited
        public const string SourceWeb = "web";     // created or edited through the Admin API

        public string Id { get; set; }
        public string Area { get; set; }
        public string Yaml { get; set; }
        public int Version { get; set; }
        public string Source { get; set; }
        public DateTime UpdatedAt { get; set; }
        public string UpdatedBy { get; set; }
    }

    public static class SeedMapRules
    {
        public const int MaxYamlBytes = 200 * 1024;
        public const int MaxName = RoomRules.MaxLocalKey;
        public static readonly Regex NamePattern = new Regex("^[a-z0-9_]+$");

        public static string CheckName(string name)
        {
            if (string.IsNullOrEmpty(name)) { return "The name is required."; }
            if (name.Length > MaxName) { return "The name is at most " + MaxName + " characters."; }
            if (!NamePattern.IsMatch(name)) { return "The name may only contain lowercase letters, digits and '_'."; }
            return null;
        }

        public static bool IsTooLarge(string yaml) { return Encoding.UTF8.GetByteCount(yaml ?? string.Empty) > MaxYamlBytes; }
    }

    // Persistence seam for the seed maps. Core is the only process that uses it. Methods may throw when the database is unreachable.
    public interface ISeedMapStore
    {
        // Ordered by id (ordinal).
        IReadOnlyList<SeedMap> List();
        SeedMap Get(string id);
        // False when a record with this id already exists (nothing is written; an existing record is never overwritten).
        bool Insert(SeedMap map, string updatedBy);
        // False when no record with this id exists.
        bool Replace(SeedMap map, string updatedBy);
        // False when no record with this id exists.
        bool Delete(string id);
    }

    public static class SeedMapDocuments
    {
        public const string Collection = "seed_map";

        public static BsonDocument ToDocument(SeedMap m)
        {
            return new BsonDocument
            {
                { "_id", m.Id }, { "area", m.Area ?? string.Empty }, { "yaml", m.Yaml ?? string.Empty }, { "version", m.Version }, { "source", m.Source ?? SeedMap.SourceWeb },
            };
        }

        // The same document without the (large) yaml: what a list or an audit row of a create/delete shows.
        public static BsonDocument ToSummaryDocument(SeedMap m)
        {
            var d = ToDocument(m);
            d.Remove("yaml");
            d["yamlBytes"] = Encoding.UTF8.GetByteCount(m.Yaml ?? string.Empty);
            return d;
        }

        public static SeedMap From(BsonDocument d)
        {
            return new SeedMap
            {
                Id = Text(d, "_id"), Area = Text(d, "area") ?? string.Empty, Yaml = Text(d, "yaml") ?? string.Empty,
                Version = d.TryGetValue("version", out var v) && v.IsNumeric ? v.ToInt32() : 1,
                Source = Text(d, "source") ?? SeedMap.SourceWeb,
                UpdatedAt = d.TryGetValue("updatedAt", out var at) && at.IsValidDateTime ? at.ToUniversalTime() : default(DateTime),
                UpdatedBy = Text(d, "updatedBy") ?? string.Empty,
            };
        }

        private static string Text(BsonDocument d, string name) { return d.TryGetValue(name, out var v) && v.IsString ? v.AsString : null; }
    }

    /// <summary>The seed maps in MongoDB (collection "seed_map"). Not run against a database in the authoring sandbox.</summary>
    public sealed class MongoSeedMapStore : ISeedMapStore
    {
        private readonly IMongoCollection<BsonDocument> _collection;

        public MongoSeedMapStore(IMongoDatabase database)
        {
            _collection = database.GetCollection<BsonDocument>(SeedMapDocuments.Collection);
        }

        public IReadOnlyList<SeedMap> List()
        {
            return _collection.Find(new BsonDocument()).Sort(Builders<BsonDocument>.Sort.Ascending("_id")).ToList().Select(SeedMapDocuments.From).ToList();
        }

        public SeedMap Get(string id)
        {
            var d = _collection.Find(new BsonDocument("_id", id)).FirstOrDefault();
            return d == null ? null : SeedMapDocuments.From(d);
        }

        public bool Insert(SeedMap map, string updatedBy)
        {
            try { _collection.InsertOne(Stamp(SeedMapDocuments.ToDocument(map), updatedBy)); return true; }
            catch (MongoWriteException ex) when (ex.WriteError != null && ex.WriteError.Category == ServerErrorCategory.DuplicateKey) { return false; }
        }

        public bool Replace(SeedMap map, string updatedBy)
        {
            var d = Stamp(SeedMapDocuments.ToDocument(map), updatedBy);
            return _collection.ReplaceOne(new BsonDocument("_id", d["_id"]), d).MatchedCount > 0;
        }

        public bool Delete(string id)
        {
            return _collection.DeleteOne(new BsonDocument("_id", id)).DeletedCount > 0;
        }

        private static BsonDocument Stamp(BsonDocument d, string updatedBy)
        {
            d["updatedAt"] = DateTime.UtcNow;
            d["updatedBy"] = updatedBy ?? string.Empty;
            return d;
        }
    }

    // Where map texts come from. Everything that reads a map (genmap, regen and update of generated rooms, the legend colours of the World page,
    // the terrain library migration) goes through this, so the website, the commands and regen all see the same text.
    public interface IMapSource
    {
        // Every known map name, ordered (ordinal).
        IReadOnlyList<string> Names();
        // The map text, or null when there is no such map (or the name is not a valid map name).
        string ReadText(string name);
        // The area (generator.prefix) of the map, or null when there is no such map or it has no valid prefix.
        string AreaOf(string name);
    }

    // <contentDirectory>/maps/*.map.yaml. After a deploy this directory is the release's copy of the repository files: only the seed of the
    // seed_map collection and the fallback of StoreMapSource, never a place the website writes to.
    public sealed class FileMapSource : IMapSource
    {
        public const string Suffix = ".map.yaml";
        private readonly string _contentDirectory;

        public FileMapSource(string contentDirectory) { _contentDirectory = contentDirectory; }

        private string Directory_ { get { return string.IsNullOrWhiteSpace(_contentDirectory) ? null : Path.Combine(_contentDirectory, MapFileService.MapSubdirectory); } }

        public IReadOnlyList<string> Names()
        {
            string dir = Directory_;
            if (dir == null || !Directory.Exists(dir)) { return new List<string>(); }
            try
            {
                return Directory.GetFiles(dir, "*" + Suffix)
                    .Select(p => Path.GetFileName(p)).Select(f => f.Substring(0, f.Length - Suffix.Length))
                    .OrderBy(n => n, StringComparer.Ordinal).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return new List<string>(); }
        }

        public string ReadText(string name)
        {
            string dir = Directory_;
            if (dir == null || string.IsNullOrWhiteSpace(name) || !AreaParser.PrefixPattern.IsMatch(name)) { return null; }
            string path = Path.Combine(dir, name + Suffix);
            try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        public string AreaOf(string name) { return MapAreaReader.Read(ReadText(name))?.Prefix; }
    }

    // The seed_map collection first; the fallback (the file directory) only for a name that has no record. A database failure is not hidden by the
    // fallback: it throws, so a regen never runs on stale file text while the real text is unreachable.
    public sealed class StoreMapSource : IMapSource
    {
        private readonly ISeedMapStore _store;
        private readonly IMapSource _fallback;

        public StoreMapSource(ISeedMapStore store, IMapSource fallback)
        {
            _store = store ?? throw new ArgumentNullException("store");
            _fallback = fallback;
        }

        public IReadOnlyList<string> Names()
        {
            var names = new HashSet<string>(_store.List().Select(m => m.Id), StringComparer.Ordinal);
            if (_fallback != null) { foreach (string n in _fallback.Names()) { names.Add(n); } }
            return names.OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        public string ReadText(string name)
        {
            var record = Find(name);
            if (record != null) { return record.Yaml; }
            return _fallback?.ReadText(name);
        }

        public string AreaOf(string name)
        {
            var record = Find(name);
            if (record != null) { return string.IsNullOrEmpty(record.Area) ? null : record.Area; }
            return _fallback?.AreaOf(name);
        }

        private SeedMap Find(string name)
        {
            return string.IsNullOrWhiteSpace(name) || !SeedMapRules.NamePattern.IsMatch(name) ? null : _store.Get(name);
        }
    }

    public sealed class SeedMapSeedResult
    {
        public int Inserted, Existing, Invalid, AreasCreated;
    }

    // Startup step next to the library seeding: every <contentDirectory>/maps/*.map.yaml with no seed_map record of that name is inserted (source
    // "file"). An existing record is NEVER overwritten (web edits win, the same rule as the area records); an invalid file is skipped and logged.
    // The area of the file's generator block is created when it has no record. Idempotent.
    public static class SeedMapSeeder
    {
        public static SeedMapSeedResult Run(ISeedMapStore store, IAreaStore areas, IMapSource files, Action<string> log, string by = "startup")
        {
            log = log ?? (_ => { });
            var result = new SeedMapSeedResult();
            if (store == null || areas == null || files == null) { return result; }
            foreach (string name in files.Names())
            {
                if (store.Get(name) != null) { result.Existing++; continue; }
                string problem = SeedMapRules.CheckName(name);
                string text = problem == null ? files.ReadText(name) : null;
                MapAreaInfo info = null;
                if (problem == null && text == null) { problem = "the file could not be read"; }
                else if (problem == null && SeedMapRules.IsTooLarge(text)) { problem = "the file is larger than " + (SeedMapRules.MaxYamlBytes / 1024) + " KB"; }
                else if (problem == null)
                {
                    info = MapAreaReader.Read(text);
                    if (info == null) { problem = "it has no valid generator block (generator.prefix)"; }
                }
                if (problem != null)
                {
                    result.Invalid++;
                    log("Seed maps: map file '" + name + "' skipped: " + problem + ".");
                    continue;
                }
                if (areas.Insert(new AreaEntry { Id = info.Prefix, Name = info.Name, Description = info.Description }, by))
                {
                    result.AreasCreated++;
                    log("Seed maps: area '" + info.Prefix + "' created from the map file '" + name + "'.");
                }
                if (store.Insert(new SeedMap { Id = name, Area = info.Prefix, Yaml = text, Version = 1, Source = SeedMap.SourceFile }, by))
                {
                    result.Inserted++;
                    log("Seed maps: '" + name + "' seeded from its file (area '" + info.Prefix + "').");
                }
                else { result.Existing++; }
            }
            return result;
        }
    }
}
