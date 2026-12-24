using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Tests
{
    // A room repository with a live cache and a stored copy, like the real one but in memory.
    public class SyncRoomRepo : IRoomRepository, ISnapshotRepository
    {
        public Dictionary<string, Room> Cache = new Dictionary<string, Room>();
        public Dictionary<string, BsonDocument> Stored = new Dictionary<string, BsonDocument>();
        public List<string> Evicted = new List<string>();

        public Room Get(string id) { Room r; return id != null && Cache.TryGetValue(id, out r) ? r : null; }
        public BsonDocument GetRawDocument(string id) { BsonDocument d; return id != null && Stored.TryGetValue(id, out d) ? d.DeepClone().AsBsonDocument : null; }
        public bool UpdateFields(string id, BsonDocument set)
        {
            if (!Stored.ContainsKey(id)) { return false; }
            foreach (var e in set) { Stored[id][e.Name] = e.Value.DeepClone(); }
            return true;
        }
        public bool UpdateFields(string id, BsonDocument set, IEnumerable<string> unset)
        {
            if (!UpdateFields(id, set)) { return false; }
            foreach (string name in unset ?? new string[0]) { Stored[id].Remove(name); }
            return true;
        }
        public void Insert(Room model) { Stored[model.Id] = model.ToBsonDocument(); Cache[model.Id] = model; }
        public bool Update(Room model) { Stored[model.Id] = model.ToBsonDocument(); Cache[model.Id] = model; return true; }
        public bool Delete(Room model) { return Stored.Remove(model.Id); }
        public IEnumerable<Room> GetAll() { return Cache.Values; }
        public IEnumerable<Room> Search(Expression<Func<Room, bool>> m) { return new Room[0]; }
        public List<string> GetIdsByField(string f, string v) { return Stored.Values.Where(d => d.Contains(f) && d[f].IsString && d[f].AsString == v).Select(d => d["_id"].AsString).ToList(); }
        public int Upserts;
        public void UpsertFields(string id, BsonDocument set, BsonDocument setOnInsert)
        {
            Upserts++;
            if (!Stored.ContainsKey(id)) { Stored[id] = new BsonDocument("_id", id); if (setOnInsert != null) { Stored[id].Merge(setOnInsert, true); } }
            foreach (var e in set) { Stored[id][e.Name] = e.Value.DeepClone(); }
            // Like the real repository: a cached live room is refreshed from the stored document, never left stale.
            Room live;
            if (Cache.TryGetValue(id, out live))
            {
                Room fresh = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Room>(Stored[id]);
                if (live.GetType() == fresh.GetType()) { live.ApplyDefinition(fresh); }
                else
                {
                    // A stored room of another kind takes the live room's place (RoomRepository.RefreshCached).
                    Room changed = live.ChangedTo(fresh.Kind);
                    live.PassPeopleTo(changed);
                    changed.ApplyDefinition(fresh);
                    Cache[id] = changed;
                }
            }
        }

        // The listings the admin api reads (stored documents). Tests make them fail or add extra documents through these members.
        public bool FailListings;
        public bool FailRewardScan;
        public List<BsonDocument> BehaviorDocuments = new List<BsonDocument>();   // what ListBehaviors returns (when not empty), else the stored rooms' behaviors
        public List<BsonDocument> RewardDocuments = new List<BsonDocument>();     // rooms ("_id", "search") the template reward scan reads

        public List<BsonDocument> ListDefinitions()
        {
            if (FailListings) { throw new InvalidOperationException("db down"); }
            return Stored.Select(p => { var d = p.Value.DeepClone().AsBsonDocument; d["_id"] = p.Key; return d; }).ToList();
        }
        public List<string> IdsWithExitTo(string key)
        {
            return Stored.Where(p => p.Value.Contains("Exits") && p.Value["Exits"].AsBsonArray.Any(e => e["DestinationId"].AsString == key)).Select(p => p.Key).ToList();
        }
        public List<BsonDocument> ListStoredItems() { return Stored.Select(p => { var d = p.Value.DeepClone().AsBsonDocument; d["_id"] = p.Key; return d; }).ToList(); }
        public List<BsonDocument> ListWithShopField() { return Stored.Where(p => p.Value.Contains("shop")).Select(p => { var d = p.Value.DeepClone().AsBsonDocument; d["_id"] = p.Key; return d; }).ToList(); }
        public List<BsonDocument> ListBehaviors()
        {
            if (FailListings) { throw new InvalidOperationException("db down"); }
            return BehaviorDocuments;
        }
        public List<BsonDocument> WithTemplateReward(string templateId)
        {
            if (FailRewardScan) { throw new InvalidOperationException("db down"); }
            return MUD.Core.ItemTemplates.ItemTemplateReferences.Scan(RewardDocuments, templateId).Select(r => r.RoomKey).Distinct().Select(k => RewardDocuments.First(d => d["_id"].AsString == k)).ToList();
        }

        public string CollectionName { get { return "room"; } }
        public IPersistSink Sink { get; set; }
        public bool ReplaceDocument(string id, BsonDocument document) { Stored[id] = document; return true; }
        public bool SetFields(string id, BsonDocument set, IEnumerable<string> unset) { return UpdateFields(id, set, unset); }
        public void Evict(string id) { Evicted.Add(id); Cache.Remove(id); }
        public List<string> CachedIds() { return Cache.Keys.ToList(); }
    }

    // A player repository with a stored copy and a live list, like the real one but in memory. UpdateFields has $set
    // semantics, so tests can see exactly which stored fields a game save touches.
    public class SyncPlayerRepo : IPlayerRepository, ISnapshotRepository
    {
        public Dictionary<string, BsonDocument> Stored = new Dictionary<string, BsonDocument>();
        public List<Player> Live = new List<Player>();
        public List<BsonDocument> FieldWrites = new List<BsonDocument>();
        public int Replaces;

        public void CreateNameKeyIndex() { }
        public void Insert(Player model) { Stored[model.Id] = model.ToBsonDocument(); }
        public bool Update(Player model) { Replaces++; Stored[model.Id] = model.ToBsonDocument(); return true; }
        public bool Delete(Player model) { return Stored.Remove(model.Id); }
        public Player Get(string id) { return Live.FirstOrDefault(p => p.Id == id); }
        public IEnumerable<Player> GetAll() { return Live; }
        public IEnumerable<Player> Search(Expression<Func<Player, bool>> m) { return Live.Where(m.Compile()).ToList(); }
        public bool UpdateFields(string id, BsonDocument set)
        {
            if (!Stored.ContainsKey(id)) { return false; }
            FieldWrites.Add(set.DeepClone().AsBsonDocument);
            foreach (var e in set) { Stored[id][e.Name] = e.Value.DeepClone(); }
            return true;
        }
        public bool UpdateFields(string id, BsonDocument set, IEnumerable<string> unset)
        {
            if (!UpdateFields(id, set)) { return false; }
            foreach (string name in unset ?? new string[0]) { Stored[id].Remove(name); }
            return true;
        }
        public BsonDocument GetRawDocument(string id) { return Stored.ContainsKey(id) ? Stored[id].DeepClone().AsBsonDocument : null; }
        public List<string> GetIdsByField(string f, string v) { return new List<string>(); }
        public void UpsertFields(string id, BsonDocument set, BsonDocument setOnInsert) { }

        public List<BsonDocument> ListSummaries(string nameFilter, bool descending, int page, int pageSize, out int total)
        {
            IEnumerable<BsonDocument> all = Stored.Values.Where(d => string.IsNullOrEmpty(nameFilter) || d["PlayerName"].AsString.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0);
            List<BsonDocument> sorted = (descending ? all.OrderByDescending(d => d["NameKey"].AsString) : all.OrderBy(d => d["NameKey"].AsString)).ToList();
            total = sorted.Count;
            return sorted.Skip((page - 1) * pageSize).Take(pageSize).Select(Strip).ToList();
        }

        // Like the real projection: never the password.
        private static BsonDocument Strip(BsonDocument document)
        {
            BsonDocument copy = document.DeepClone().AsBsonDocument;
            copy.Remove("Password");
            return copy;
        }

        public BsonDocument FindSummary(string nameKey) { return Stored.Values.Where(d => d["NameKey"].AsString == nameKey).Select(Strip).FirstOrDefault(); }

        public List<BsonDocument> ListGuildCommandsAndBehaviors() { return Stored.Values.Select(d => d.DeepClone().AsBsonDocument).ToList(); }
        public List<BsonDocument> ListStoredSkills() { return Stored.Values.Select(d => d.DeepClone().AsBsonDocument).ToList(); }
        public List<BsonDocument> ListStoredGold() { return Stored.Values.Select(d => d.DeepClone().AsBsonDocument).ToList(); }
        public List<BsonDocument> ListStoredItems() { return Stored.Values.Select(d => d.DeepClone().AsBsonDocument).ToList(); }

        public int CountAdmins()
        {
            return Stored.Values.Count(d => d.Contains("roles") && d["roles"].AsBsonDocument.Contains("admin") && d["roles"]["admin"].AsBoolean);
        }

        public string CollectionName { get { return "player"; } }
        public IPersistSink Sink { get; set; }
        public bool ReplaceDocument(string id, BsonDocument document) { Stored[id] = document; return true; }
        public bool SetFields(string id, BsonDocument set, IEnumerable<string> unset) { return UpdateFields(id, set, unset); }
        public void Evict(string id) { Live.RemoveAll(p => p.Id == id); }
        public List<string> CachedIds() { return Live.Select(p => p.Id).ToList(); }
    }
}
