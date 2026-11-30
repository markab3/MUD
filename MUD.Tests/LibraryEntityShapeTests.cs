using System;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.Administration;
using MUD.Core.Generation.Terrains;
using Xunit;

namespace MUD.Tests
{
    // Golden documents: the stored shape of each terrain library collection and of the audit trail is what the hand-written stores wrote
    // (same collection, same field names, same BSON types, the string _id the author chose, no "_t" discriminator). A document in that exact
    // shape reads into the entity and writes back with the same fields. Extra fields in a stored document are ignored on read (Entity's
    // BsonIgnoreExtraElements, as the old From(BsonDocument) readers read only the fields they knew) and so dropped when the record is next replaced.
    public class LibraryEntityShapeTests
    {
        private static readonly DateTime Stamp = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

        private static T RoundTrip<T>(BsonDocument golden) where T : MUD.Data.Entity
        {
            T entity = BsonSerializer.Deserialize<T>(golden);
            BsonDocument back = entity.ToBsonDocument(typeof(T));
            Assert.Equal(golden.Names.OrderBy(n => n, StringComparer.Ordinal).ToList(), back.Names.OrderBy(n => n, StringComparer.Ordinal).ToList());
            foreach (BsonElement e in golden) { Assert.Equal(e.Value, back[e.Name]); Assert.Equal(e.Value.BsonType, back[e.Name].BsonType); }
            return entity;
        }

        [Fact]
        public void Fragment()
        {
            var golden = new BsonDocument
            {
                { "_id", "g1" }, { "terrain", "demo.forest" }, { "slot", "ground" }, { "text", "x" }, { "weight", 0 }, { "tags", new BsonArray { "wet" } },
                { "updatedAt", Stamp }, { "updatedBy", "Cora" },
            };
            DescriptionFragment f = RoundTrip<DescriptionFragment>(golden);
            Assert.Equal(("g1", "demo.forest", "ground", 0), (f.Id, f.Terrain, f.Slot, f.Weight));
        }

        [Fact]
        public void Feature_WithAndWithoutARoomLine()
        {
            var golden = new BsonDocument
            {
                { "_id", "b" }, { "terrain", "demo.grass" }, { "short", "s" }, { "long", "l" }, { "handles", new BsonArray { "h" } }, { "adjectives", new BsonArray { "a" } },
                { "roomLine", "r" }, { "weight", 3 }, { "chance", 0.25 }, { "version", 4 }, { "tags", new BsonArray { "t" } }, { "updatedAt", Stamp }, { "updatedBy", "Cora" },
            };
            FeatureTemplate f = RoundTrip<FeatureTemplate>(golden);
            Assert.Equal(("r", 3, 0.25, 4), (f.RoomLine, f.Weight, f.Chance, f.Version));

            // No room line is stored as an empty string and reads back as null.
            golden["roomLine"] = "";
            Assert.Null(RoundTrip<FeatureTemplate>(golden).RoomLine);
        }

        [Fact]
        public void Phrase()
        {
            var golden = new BsonDocument
            {
                { "_id", "p" }, { "terrain", "demo.grass" }, { "neighborTerrain", "demo.river" }, { "text", "{dir}" }, { "weight", 2 }, { "merge", false },
                { "updatedAt", Stamp }, { "updatedBy", "Cora" },
            };
            NeighborPhrase p = RoundTrip<NeighborPhrase>(golden);
            Assert.False(p.Merge);
            Assert.Equal(("demo.grass", "demo.river"), (p.Terrain, p.NeighborTerrain));
        }

        [Fact]
        public void TerrainType_AreaIsTheIdPrefix()
        {
            var golden = new BsonDocument { { "_id", "a.b.c_1" }, { "area", "a.b" }, { "name", "N" }, { "description", "D" }, { "updatedAt", Stamp }, { "updatedBy", "Cora" } };
            TerrainType t = RoundTrip<TerrainType>(golden);
            Assert.Equal(("a.b", "c_1"), (t.Area, t.Local));
        }

        [Fact]
        public void Meta_KeepsTheLibraryId()
        {
            var golden = new BsonDocument { { "_id", "library" }, { "version", 4 }, { "seededAt", Stamp } };
            LibraryMeta m = RoundTrip<LibraryMeta>(golden);
            Assert.Equal(4, m.Version);
        }

        [Fact]
        public void AuditRow_ObjectIdAndPascalCaseFields()
        {
            ObjectId id = ObjectId.GenerateNewId();
            var golden = new BsonDocument
            {
                { "_id", id }, { "At", Stamp }, { "ActorId", "p.1" }, { "ActorName", "Cora" }, { "ActorRole", "Admin" }, { "Entity", "room" }, { "EntityId", "t.hall" },
                { "EntityName", "t.hall" }, { "Field", "ShortDescription" }, { "Old", "a" }, { "New", BsonNull.Value }, { "Source", "web" }, { "Applied", true },
            };
            AuditRecord row = BsonSerializer.Deserialize<AuditRecord>(golden);
            Assert.Equal(id.ToString(), row.Id);
            Assert.True(row.Applied);
            BsonDocument back = row.ToBsonDocument(typeof(AuditRecord));
            Assert.Equal(golden, back);
            Assert.Equal(BsonType.ObjectId, back["_id"].BsonType);

            // An extra legacy field (RevBefore) is not read and not written back; Rejected is only present once set.
            golden["RevBefore"] = 3;
            golden["Applied"] = false;
            golden["Rejected"] = true;
            AuditRecord rejected = BsonSerializer.Deserialize<AuditRecord>(golden);
            Assert.True(rejected.Rejected);
            Assert.False(rejected.ToBsonDocument(typeof(AuditRecord)).Contains("RevBefore"));
        }
    }
}
