using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Driver;
using MUD.Core.Generation.Terrains;
using MUD.Core.ItemTemplates;
using MUD.Core.NpcTemplates;
using MUD.Data;

namespace MUD.Core.Areas
{
    // The area `default` (specs/ROOM_FILES.md "The default area"): created at startup when missing, never overwritten.
    public static class DefaultArea
    {
        // True when the record was created now. A store failure propagates (the caller logs it).
        public static bool Ensure(IAreaStore areas, Action<string> log = null, string updatedBy = "startup")
        {
            if (areas == null) { return false; }
            bool created = areas.Insert(new AreaEntry { Id = AreaRules.DefaultId, Name = AreaRules.DefaultName, Description = AreaRules.DefaultDescription }, updatedBy);
            if (created && log != null) { log("Default area: record '" + AreaRules.DefaultId + "' created."); }
            return created;
        }
    }

    // Persistence seam of the consolidation migration: raw documents, because the migration re-keys documents and rewrites fields that no
    // typed entity exposes. Core is the only process that uses it. Methods may throw when the database is unreachable.
    public interface IMigrationStore
    {
        IReadOnlyList<BsonDocument> Docs(string collection);
        // False when a document with this _id exists (nothing is written).
        bool Insert(string collection, BsonDocument document);
        // Replaces the document with the same _id.
        void Replace(string collection, BsonDocument document);
        void Delete(string collection, BsonValue id);
    }

    /// <summary>Raw documents in MongoDB. Not run against a database in the authoring sandbox.</summary>
    public sealed class MongoMigrationStore : IMigrationStore
    {
        private readonly IMongoDatabase _database;
        public MongoMigrationStore(IMongoDatabase database) { _database = database; }

        public IReadOnlyList<BsonDocument> Docs(string collection) { return _database.GetCollection<BsonDocument>(collection).Find(new BsonDocument()).ToList(); }

        public bool Insert(string collection, BsonDocument document)
        {
            try { _database.GetCollection<BsonDocument>(collection).InsertOne(document); return true; }
            catch (MongoWriteException ex) when (ex.WriteError != null && ex.WriteError.Category == ServerErrorCategory.DuplicateKey) { return false; }
        }

        public void Replace(string collection, BsonDocument document)
        {
            _database.GetCollection<BsonDocument>(collection).ReplaceOne(new BsonDocument("_id", document["_id"]), document);
        }

        public void Delete(string collection, BsonValue id)
        {
            _database.GetCollection<BsonDocument>(collection).DeleteOne(new BsonDocument("_id", id));
        }
    }

    public sealed class DefaultAreaMigrationResult
    {
        public int Rooms, RoomsRewritten, Players, ItemTemplates, NpcTemplates, TerrainTypes, Entries, AreasRemoved, Collisions;
        public bool DefaultCreated;
        public bool Changed { get { return Rooms + RoomsRewritten + Players + ItemTemplates + NpcTemplates + TerrainTypes + Entries + AreasRemoved + Collisions > 0 || DefaultCreated; } }
    }

    // Startup step (before the world loads rooms, before any content import): moves everything of the areas `sample_area` and `sample_land`
    // into `default` by replacing the key prefix and the area field. Idempotent: after a run nothing carries an old prefix, so a second run
    // finds nothing to do.
    //
    // Collision rule, per kind of document (rooms, item templates, NPC templates, terrain types): a target id that already exists, or that two
    // source documents would share, blocks EVERY document of that kind of the source area(s) involved: nothing of that kind is moved for that
    // area and each collision is logged as an error with both keys. What does not depend on the blocked kind carries on: item templates and
    // terrain do not depend on rooms, so they still move; the references to rooms (exits, player locations, behavior config) are rewritten
    // only for the room areas that did move; the area record is kept while any document still uses it.
    // A crash between the insert of a moved document and the delete of its source leaves both; the next run reports that as a collision.
    public static class DefaultAreaMigration
    {
        public static readonly string[] SourceAreas = { "sample_area", "sample_land" };

        public const string RoomCollection = "room";
        public const string PlayerCollection = "player";

        private static readonly string[] EntryCollections =
            { LibraryDocuments.FragmentsCollection, LibraryDocuments.FeaturesCollection, LibraryDocuments.PhrasesCollection };

        private const string Tag = "Default area migration: ";

        public static DefaultAreaMigrationResult Run(IMigrationStore store, IAreaStore areas, Action<string> log)
        {
            log = log ?? (_ => { });
            var result = new DefaultAreaMigrationResult();
            result.DefaultCreated = DefaultArea.Ensure(areas, log, "migration");

            var rooms = store.Docs(RoomCollection);
            var itemTemplates = store.Docs(ItemTemplateDocuments.Collection);
            var npcTemplates = store.Docs(NpcTemplateDocuments.Collection);
            var terrainTypes = store.Docs(TerrainTypeDocuments.Collection);

            // The source areas that may move each kind of document.
            var roomAreas = Plan("room", rooms, log, result);
            var templateAreas = Plan("item template", itemTemplates, log, result);
            var npcAreas = Plan("NPC template", npcTemplates, log, result);
            var terrainAreas = Plan("terrain type", terrainTypes, log, result);

            // Independent of the rooms.
            MoveById(store, ItemTemplateDocuments.Collection, itemTemplates, templateAreas, log, n => result.ItemTemplates += n);
            MoveById(store, NpcTemplateDocuments.Collection, npcTemplates, npcAreas, log, n => result.NpcTemplates += n);
            MoveById(store, TerrainTypeDocuments.Collection, terrainTypes, terrainAreas, log, n => result.TerrainTypes += n);
            foreach (string collection in EntryCollections) { Rescope(store, collection, terrainAreas, log, result); }

            // Rooms, then every other stored reference to a moved room or template.
            var rules = new Rules { Rooms = roomAreas, Templates = templateAreas };
            MoveRooms(store, rooms, rules, log, result);
            foreach (BsonDocument player in store.Docs(PlayerCollection))
            {
                var edited = (BsonDocument)player.DeepClone();
                if (!Rewrite(edited, rules)) { continue; }
                store.Replace(PlayerCollection, edited);
                result.Players++;
                log(Tag + "player " + Id(player) + ": location " + Text(player, "CurrentLocationId") + " -> " + Text(edited, "CurrentLocationId"));
            }

            // Area records go once nothing uses them.
            if (areas != null)
            {
                foreach (string area in SourceAreas)
                {
                    if (areas.Get(area) == null) { continue; }
                    int remaining = StillUsing(store, area);
                    if (remaining > 0) { log(Tag + "area record '" + area + "' kept: " + remaining + " document(s) still use it."); continue; }
                    if (areas.Delete(area)) { result.AreasRemoved++; log(Tag + "area record '" + area + "' removed."); }
                }
            }

            if (result.Changed)
            {
                log(string.Format(Tag + "{0} room(s) moved, {1} other room(s) with references rewritten, {2} player(s), {3} item template(s), {4} NPC template(s), " +
                    "{5} terrain type(s), {6} entries re-scoped, {7} area record(s) removed, {8} created, {9} collision(s).",
                    result.Rooms, result.RoomsRewritten, result.Players, result.ItemTemplates, result.NpcTemplates, result.TerrainTypes, result.Entries,
                    result.AreasRemoved, result.DefaultCreated ? 1 : 0, result.Collisions));
            }
            return result;
        }

        private sealed class Rules
        {
            public HashSet<string> Rooms = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> Templates = new HashSet<string>(StringComparer.Ordinal);
        }

        // "sample_area.hall" -> "default.hall" when the key starts with the prefix of one of the areas; null otherwise.
        private static string Map(string key, HashSet<string> areas)
        {
            if (key == null) { return null; }
            foreach (string area in areas)
            {
                if (key.StartsWith(area + ".", StringComparison.Ordinal)) { return AreaRules.DefaultId + "." + key.Substring(area.Length + 1); }
            }
            return null;
        }

        private static string Text(BsonDocument d, string name) { return d.TryGetValue(name, out var v) && v.IsString ? v.AsString : null; }

        private static string Id(BsonDocument d) { return Text(d, "_id"); }

        // The source areas whose documents of this kind move: every source area except the blocked ones.
        private static HashSet<string> Plan(string what, IReadOnlyList<BsonDocument> docs, Action<string> log, DefaultAreaMigrationResult result)
        {
            var existing = new HashSet<string>(docs.Select(Id).Where(i => i != null), StringComparer.Ordinal);
            var all = new HashSet<string>(SourceAreas, StringComparer.Ordinal);
            var claims = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);   // target -> source keys
            foreach (string key in existing.OrderBy(k => k, StringComparer.Ordinal))
            {
                string target = Map(key, all);
                if (target == null) { continue; }
                if (!claims.TryGetValue(target, out var list)) { claims[target] = list = new List<string>(); }
                list.Add(key);
            }
            var blocked = new HashSet<string>(StringComparer.Ordinal);
            foreach (var claim in claims)
            {
                bool taken = existing.Contains(claim.Key);
                if (!taken && claim.Value.Count < 2) { continue; }
                foreach (string source in claim.Value)
                {
                    blocked.Add(SourceAreas.First(a => source.StartsWith(a + ".", StringComparison.Ordinal)));
                    log(Tag + "ERROR collision (" + what + "): " + source + " -> " + claim.Key + ": " +
                        (taken ? claim.Key + " already exists" : "another " + what + " would get the same key (" + string.Join(", ", claim.Value) + ")") + "; the " + what + "s of that area are not moved.");
                    result.Collisions++;
                }
            }
            return new HashSet<string>(SourceAreas.Where(a => !blocked.Contains(a)), StringComparer.Ordinal);
        }

        private static void MoveById(IMigrationStore store, string collection, IReadOnlyList<BsonDocument> docs, HashSet<string> moving, Action<string> log, Action<int> count)
        {
            foreach (var d in docs)
            {
                string id = Id(d);
                string target = Map(id, moving);
                if (target == null) { continue; }
                var moved = (BsonDocument)d.DeepClone();
                moved["_id"] = target;
                if (moved.TryGetValue("area", out var area) && area.IsString && moving.Contains(area.AsString)) { moved["area"] = AreaRules.DefaultId; }
                if (!store.Insert(collection, moved)) { continue; }   // cannot happen after Plan; never overwrite
                store.Delete(collection, id);
                count(1);
                log(Tag + id + " -> " + target);
            }
        }

        // `terrain` and `neighborTerrain` of every library entry that point at a terrain type that moved. Entry ids are provenance keys: unchanged.
        private static void Rescope(IMigrationStore store, string collection, HashSet<string> moving, Action<string> log, DefaultAreaMigrationResult result)
        {
            foreach (var d in store.Docs(collection))
            {
                var edited = (BsonDocument)d.DeepClone();
                var notes = new List<string>();
                foreach (string field in new[] { "terrain", "neighborTerrain" })
                {
                    string target = Map(Text(edited, field), moving);
                    if (target == null) { continue; }
                    notes.Add(field + " " + edited[field].AsString + " -> " + target);
                    edited[field] = target;
                }
                if (notes.Count == 0) { continue; }
                store.Replace(collection, edited);
                result.Entries++;
                log(Tag + collection + " '" + Id(d) + "': " + string.Join(", ", notes));
            }
        }

        private static void MoveRooms(IMigrationStore store, IReadOnlyList<BsonDocument> rooms, Rules rules, Action<string> log, DefaultAreaMigrationResult result)
        {
            foreach (var room in rooms)
            {
                string id = Id(room);
                string target = Map(id, rules.Rooms);
                bool inMovedArea = Text(room, "Area") != null && rules.Rooms.Contains(Text(room, "Area"));
                var edited = (BsonDocument)room.DeepClone();
                bool referencesChanged = Rewrite(edited, rules);
                if (inMovedArea) { edited["Area"] = AreaRules.DefaultId; }
                if (target != null)
                {
                    edited["_id"] = target;
                    if (!store.Insert(RoomCollection, edited)) { continue; }   // cannot happen after Plan; never overwrite
                    store.Delete(RoomCollection, id);
                    result.Rooms++;
                    log(Tag + id + " -> " + target);
                }
                else if (inMovedArea)
                {
                    // A room of the area whose key does not carry the prefix (legacy data): only its area field moves.
                    store.Replace(RoomCollection, edited);
                    result.Rooms++;
                    log(Tag + id + " -> " + id + " (area " + Text(room, "Area") + " -> " + AreaRules.DefaultId + ")");
                }
                else if (referencesChanged)
                {
                    store.Replace(RoomCollection, edited);
                    result.RoomsRewritten++;
                    log(Tag + "room " + id + ": references rewritten");
                }
            }
        }

        // Rewrites, in place, the stored references in a room or player document: exit destinations, the player's location, item template
        // references (`templateId`, lower case; the capitalised feature `TemplateId` names a terrain feature template whose id does not change)
        // and the string values inside behavior `config` documents. Structure and keys are kept. True when something changed.
        private static bool Rewrite(BsonDocument document, Rules rules)
        {
            bool changed = false;
            Walk(document, rules, ref changed);
            return changed;
        }

        private static void Walk(BsonValue value, Rules rules, ref bool changed)
        {
            if (value.IsBsonDocument)
            {
                var doc = value.AsBsonDocument;
                foreach (var name in doc.Names.ToList())
                {
                    var child = doc[name];
                    if (child.IsString && (name == "DestinationId" || name == "CurrentLocationId")) { Replace(doc, name, rules.Rooms, ref changed); }
                    else if (child.IsString && name == "templateId") { Replace(doc, name, rules.Templates, ref changed); }
                    else if (name == "behaviors" && child.IsBsonArray)
                    {
                        foreach (var behavior in child.AsBsonArray)
                        {
                            if (behavior.IsBsonDocument && behavior.AsBsonDocument.TryGetValue("config", out var config)) { Strings(config, rules.Rooms, ref changed); }
                        }
                    }
                    else { Walk(child, rules, ref changed); }
                }
            }
            else if (value.IsBsonArray)
            {
                foreach (var item in value.AsBsonArray) { Walk(item, rules, ref changed); }
            }
        }

        private static void Replace(BsonDocument doc, string name, HashSet<string> areas, ref bool changed)
        {
            string target = Map(doc[name].AsString, areas);
            if (target != null) { doc[name] = target; changed = true; }
        }

        // Every string value (never a key) inside a config document that starts with a moved room prefix.
        private static void Strings(BsonValue value, HashSet<string> areas, ref bool changed)
        {
            if (value.IsBsonDocument)
            {
                var doc = value.AsBsonDocument;
                foreach (var name in doc.Names.ToList())
                {
                    if (doc[name].IsString) { Replace(doc, name, areas, ref changed); }
                    else { Strings(doc[name], areas, ref changed); }
                }
            }
            else if (value.IsBsonArray)
            {
                var array = value.AsBsonArray;
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i].IsString)
                    {
                        string target = Map(array[i].AsString, areas);
                        if (target != null) { array[i] = target; changed = true; }
                    }
                    else { Strings(array[i], areas, ref changed); }
                }
            }
        }

        // Documents that still belong to the area after the moves (area field or key prefix).
        private static int StillUsing(IMigrationStore store, string area)
        {
            int count = 0;
            count += store.Docs(RoomCollection).Count(d => Uses(d, "Area", area));
            count += store.Docs(ItemTemplateDocuments.Collection).Count(d => Uses(d, "area", area));
            count += store.Docs(NpcTemplateDocuments.Collection).Count(d => Uses(d, "area", area));
            count += store.Docs(TerrainTypeDocuments.Collection).Count(d => Uses(d, "area", area));
            return count;
        }

        private static bool Uses(BsonDocument d, string areaField, string area)
        {
            string id = Id(d);
            return (id != null && id.StartsWith(area + ".", StringComparison.Ordinal)) || Text(d, areaField) == area;
        }
    }
}
