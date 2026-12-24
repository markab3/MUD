using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using MongoDB.Bson;
using MUD.Core.Areas;
using MUD.Core.Generation;
using MUD.Core.ItemTemplates;
using MUD.Core.NpcTemplates;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Tests
{
    // An in-memory authored repository (the concept AuthoredRepository names): the records by id, with switches to make the "database" fail
    // or lose a race, like the stores these replace. Reads count in Reads. Like the real one it never hands out its own stored objects' stamp
    // for the caller to see changed (the stamp is set on the stored object, as the Mongo repository stamps its stored copy).
    public class FakeAuthoredRepository<T> : IAuthoredRepository<T> where T : AuthoredEntity
    {
        public Dictionary<string, T> Items = new Dictionary<string, T>();
        public bool FailReads;
        public bool FailWrites;
        public bool RaceOnWrite;   // another writer got there first: Insert/Replace/Delete report false
        public int Inserts;
        public int Reads;

        public IReadOnlyList<T> List() { Check(false); return Items.Values.OrderBy(a => a.Id, StringComparer.Ordinal).ToList(); }
        public T Get(string id) { Check(false); return id != null && Items.TryGetValue(id, out var v) ? v : null; }
        public bool Insert(T e, string by) { Check(true); if (RaceOnWrite || Items.ContainsKey(e.Id)) { return false; } Inserts++; e.UpdatedBy = by ?? string.Empty; Items[e.Id] = e; return true; }
        public bool Replace(T e, string by) { Check(true); if (RaceOnWrite || !Items.ContainsKey(e.Id)) { return false; } e.UpdatedBy = by ?? string.Empty; Items[e.Id] = e; return true; }
        public bool Delete(string id) { Check(true); return !RaceOnWrite && Items.Remove(id); }

        public IEnumerable<T> GetAll() { return List(); }
        public IEnumerable<T> Search(Expression<Func<T, bool>> match) { Check(false); return Items.Values.Where(match.Compile()).OrderBy(a => a.Id, StringComparer.Ordinal).ToList(); }
        public void Insert(T model) { if (!Insert(model, null)) { throw new DuplicateKeyException(); } }
        public bool Update(T model) { Check(true); Items[model.Id] = model; return true; }
        public bool Delete(T model) { return Delete(model.Id); }
        public bool UpdateFields(string id, BsonDocument set) { throw new NotSupportedException(); }
        public bool UpdateFields(string id, BsonDocument set, IEnumerable<string> unset) { throw new NotSupportedException(); }
        public BsonDocument GetRawDocument(string id) { var item = Get(id); return item == null ? null : item.ToBsonDocument(typeof(T)); }
        public List<string> GetIdsByField(string fieldName, string value) { throw new NotSupportedException(); }
        public void UpsertFields(string id, BsonDocument set, BsonDocument setOnInsert) { throw new NotSupportedException(); }

        private void Check(bool write) { Reads++; if (write ? FailWrites : FailReads) { throw new InvalidOperationException("db down"); } }
    }

    public class FakeAreaRepository : FakeAuthoredRepository<Area>, IAreaRepository
    {
        public FakeAreaRepository With(string id, string name = null, string description = "") { Items[id] = new Area { Id = id, Name = name ?? id, Description = description }; return this; }
    }

    public class FakeItemTemplateRepository : FakeAuthoredRepository<ItemTemplate>, IItemTemplateRepository
    {
        public IReadOnlyList<ItemTemplate> List(string area) { return Search(i => string.IsNullOrEmpty(area) || i.Area == area).ToList(); }
        // The library as the start-up seeders leave it: the weapon and armor templates of the default area (the shipped default.yaml stocks a shop from it).
        public static FakeItemTemplateRepository DefaultAreaSeeded()
        {
            var library = new FakeItemTemplateRepository();
            foreach (string json in new[] { MUD.Core.ItemTemplates.WeaponTemplateSeeder.ReadEmbedded(), MUD.Core.ItemTemplates.ArmorTemplateSeeder.ReadEmbedded(), MUD.Core.ItemTemplates.WeaponTemplateSeeder.ReadEmbedded("general-templates.json") })
            {
                foreach (BsonValue entry in BsonDocument.Parse(json)["itemTemplates"].AsBsonArray) { var t = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<ItemTemplate>(entry.AsBsonDocument); library.Items[t.Id] = t; }
            }
            return library;
        }
        public int CountInArea(string area) { return Search(i => i.Area == area).Count(); }
    }

    public class FakeNpcTemplateRepository : FakeAuthoredRepository<NpcTemplate>, INpcTemplateRepository
    {
        public IReadOnlyList<NpcTemplate> List(string area) { return Search(i => string.IsNullOrEmpty(area) || i.Area == area).ToList(); }
        public int CountInArea(string area) { return Search(i => i.Area == area).Count(); }
    }

    public class FakeSeedMapRepository : FakeAuthoredRepository<SeedMap>, ISeedMapRepository { }

    public class FakeWoundTypeRepository : FakeAuthoredRepository<MUD.Core.Wounds.WoundType>, IWoundTypeRepository { }
}
