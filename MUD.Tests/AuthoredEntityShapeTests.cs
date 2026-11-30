using System;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.Areas;
using MUD.Core.Generation;
using MUD.Core.ItemTemplates;
using MUD.Core.NpcTemplates;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Golden documents: the stored shape of each authored collection is what the hand-written stores wrote (same collection, same field names,
    // same BSON types, the string _id the author chose, no "_t" discriminator). A document in that exact shape reads into the entity
    // and writes back identical (field order is not part of the shape: the base class writes _id and the write stamp first, which no reader depends on). Extra fields in a stored document are ignored on read (Entity's BsonIgnoreExtraElements, as the old
    // From(BsonDocument) did by reading only the fields it knew), and so are dropped when the record is next replaced: the same as the old stores,
    // whose Replace wrote a whole new document.
    public class AuthoredEntityShapeTests
    {
        private static readonly DateTime Stamp = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

        private static T RoundTrip<T>(BsonDocument golden, out T entity) where T : AuthoredEntity
        {
            entity = BsonSerializer.Deserialize<T>(golden);
            BsonDocument back = entity.ToBsonDocument(typeof(T));
            Assert.Equal(golden.Names.OrderBy(n => n, StringComparer.Ordinal).ToList(), back.Names.OrderBy(n => n, StringComparer.Ordinal).ToList());
            foreach (BsonElement e in golden) { Assert.Equal(e.Value, back[e.Name]); Assert.Equal(e.Value.BsonType, back[e.Name].BsonType); }
            return entity;
        }

        [Fact]
        public void Area()
        {
            var golden = new BsonDocument { { "_id", "default" }, { "name", "Default" }, { "description", "The default area." }, { "updatedAt", Stamp }, { "updatedBy", "startup" } };
            RoundTrip<Area>(golden, out Area area);
            Assert.Equal(("default", "Default", "The default area.", "startup"), (area.Id, area.Name, area.Description, area.UpdatedBy));
            Assert.Equal(Stamp, area.UpdatedAt.ToUniversalTime());
            Assert.Equal(BsonType.String, area.ToBsonDocument()["_id"].BsonType);
        }

        [Fact]
        public void ItemTemplate_WithComponentsAndBehaviors()
        {
            var golden = new BsonDocument
            {
                { "_id", "temple.brass_lamp" }, { "area", "temple" }, { "short", "a brass lamp" }, { "long", "A brass lamp." },
                { "handles", new BsonArray { "lamp" } }, { "adjectives", new BsonArray { "brass" } }, { "plurals", new BsonArray { "lamps" } },
                { "components", new BsonDocument("desert", new BsonDocument("fuel", new BsonDocument("amount", 5))) },
                { "behaviors", new BsonArray { new BsonDocument { { "hook", "item.take" }, { "module", "desert" }, { "type", "Lamp" }, { "priority", 2 }, { "config", new BsonDocument("k", "v") }, { "schemaVersion", 1 } } } },
                { "version", 3 }, { "updatedAt", Stamp }, { "updatedBy", "Cora" },
            };
            RoundTrip<ItemTemplate>(golden, out ItemTemplate t);
            Assert.Equal(("temple.brass_lamp", "temple", 3), (t.Id, t.Area, t.Version));
            Assert.Equal("Lamp", Assert.Single(t.Behaviors).Type);
        }

        [Fact]
        public void ItemTemplate_WithoutComponents_StoresNoComponentsField()
        {
            var golden = new BsonDocument
            {
                { "_id", "a.b" }, { "area", "a" }, { "short", "s" }, { "long", "l" },
                { "handles", new BsonArray() }, { "adjectives", new BsonArray() }, { "plurals", new BsonArray() },
                { "behaviors", new BsonArray() }, { "version", 1 }, { "updatedAt", Stamp }, { "updatedBy", "x" },
            };
            RoundTrip<ItemTemplate>(golden, out ItemTemplate t);
            Assert.Null(t.Components);
        }

        [Fact]
        public void NpcTemplate_StoresOnlyTheStatsThatAreSet()
        {
            var golden = new BsonDocument
            {
                { "_id", "t.guard" }, { "area", "t" }, { "short", "a guard" }, { "long", "Stern." },
                { "handles", new BsonArray { "guard" } }, { "adjectives", new BsonArray { "stern" } }, { "plurals", new BsonArray { "guards" } },
                { "maxHealth", 500 }, { "experience", 5_000_000_000 }, { "strength", 18 }, { "charisma", 0 },
                { "version", 4 }, { "updatedAt", Stamp }, { "updatedBy", "Cora" },
            };
            RoundTrip<NpcTemplate>(golden, out NpcTemplate t);
            Assert.Equal((500, (int?)null, 5_000_000_000, 18, 0), (t.MaxHealth, t.MaxStamina, t.Experience, t.Strength, t.Charisma));
            Assert.Equal(BsonType.Int64, t.ToBsonDocument()["experience"].BsonType);
        }

        [Fact]
        public void SeedMap()
        {
            var golden = new BsonDocument
            {
                { "_id", "ruins" }, { "area", "demo" }, { "yaml", "generator:\n  prefix: demo\n" }, { "version", 2 }, { "source", "web" },
                { "updatedAt", Stamp }, { "updatedBy", "Cora" },
            };
            RoundTrip<SeedMap>(golden, out SeedMap m);
            Assert.Equal(("ruins", "demo", 2, "web"), (m.Id, m.Area, m.Version, m.Source));
        }

        [Fact]
        public void UnknownExtraFieldsAreIgnoredOnRead()
        {
            var doc = new BsonDocument { { "_id", "x" }, { "name", "N" }, { "description", "" }, { "legacy", 1 }, { "updatedAt", Stamp }, { "updatedBy", "u" } };
            Area area = BsonSerializer.Deserialize<Area>(doc);
            Assert.Equal("N", area.Name);
            Assert.False(area.ToBsonDocument().Contains("legacy"));
        }

        [Fact]
        public void AnAuthoredEntityHasNoIdUntilItsAuthorNamesIt()
        {
            Assert.Null(new Area().Id);
            Assert.Null(new ItemTemplate().Id);
            Assert.Null(new NpcTemplate().Id);
            Assert.Null(new SeedMap().Id);
        }

        [Fact]
        public void TheDefinitionDocumentIsTheStoredDocumentWithoutTheWriteStamp()
        {
            var item = new ItemTemplate { Id = "a.b", Area = "a", UpdatedBy = "x", UpdatedAt = Stamp };
            BsonDocument definition = item.ToDefinitionDocument();
            Assert.False(definition.Contains("updatedAt"));
            Assert.False(definition.Contains("updatedBy"));
            Assert.Equal("a.b", definition["_id"].AsString);
            Assert.False(definition.Contains("_t"));
        }
    }
}
