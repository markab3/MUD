using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories;
using Xunit;

namespace MUD.Tests
{
    /// <summary>The item kinds (specs/ITEM_KINDS.md): stored shape, template rules and ToItem. No Mongo.</summary>
    [Collection("World construction")] // deserialising a stored kind needs the class maps a World registers
    public class ItemKindTests
    {
        // The class maps of the item types are registered by constructing a World (process-global, once).
        public ItemKindTests() { new MUD.Core.World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new MUD.Core.WorldSettings(), new FakeClock()); }

        private static BsonArray Discriminator(string last, params string[] between)
        {
            var t = new BsonArray { "Entity", "GameObject", "InventoryItem" };
            foreach (string b in between) { t.Add(b); }
            t.Add(last);
            return t;
        }

        private static BsonDocument Bands() { return new BsonDocument { { "part", "any" }, { "from", 30 }, { "to", 50 }, { "wound", "scratch" } }; }

        // ---------------------------------------------------------------- stored shape: golden documents

        [Fact]
        public void AWeaponRoundTripsAGoldenDocument()
        {
            var golden = new BsonDocument
            {
                { "_id", "i.sabre" }, { "ShortDescription", "a sabre" }, { "behaviors", new BsonArray() }, { "weight", 400 }, { "hands", 1 },
                { "woundBands", new BsonArray { Bands() } }, { "handling", "one-handed" }, { "damage", "slashing" }, { "_t", Discriminator("Weapon", "Holdable") },
            };
            var item = Assert.IsType<Weapon>(BsonSerializer.Deserialize<InventoryItem>(golden));
            Assert.Equal(("one-handed", "slashing", 1), (item.Handling, item.Damage, (int)item.Hands));
            BsonDocument back = item.ToBsonDocument();
            foreach (BsonElement e in golden.Where(e => e.Name != "_id" && e.Name != "_t")) { Assert.Equal(e.Value, back[e.Name]); }
        }

        [Fact]
        public void AWeaponStoresNeitherWearingNorArmor()
        {
            BsonDocument doc = new Weapon { Hands = 1, Properties = new ItemProperties { Wearable = true, Slots = { "head" }, Hands = 1 }, Armor = 4, Covers = { "head" } }.ToBsonDocument();
            foreach (string name in new[] { "wearable", "slots", "armor", "covers", "handling", "damage" }) { Assert.False(doc.Contains(name), name); }
        }

        [Fact]
        public void AnArmorRoundTripsAGoldenDocument()
        {
            var golden = new BsonDocument
            {
                { "_id", "i.plate" }, { "ShortDescription", "a breastplate" }, { "behaviors", new BsonArray() }, { "weight", 2400 }, { "wearable", true },
                { "slots", new BsonArray { "torso armor" } }, { "armor", 20 }, { "covers", new BsonArray { "torso" } }, { "_t", Discriminator("Armor") },
            };
            var item = Assert.IsType<Armor>(BsonSerializer.Deserialize<InventoryItem>(golden));
            Assert.Equal((20, true), (item.Armor, item.Wearable));
            BsonDocument back = item.ToBsonDocument();
            foreach (BsonElement e in golden.Where(e => e.Name != "_id" && e.Name != "_t")) { Assert.Equal(e.Value, back[e.Name]); }
        }

        [Fact]
        public void AnArmorStoresNoHandsAndNoBands()
        {
            BsonDocument doc = new Armor { Properties = new ItemProperties { Hands = 2, Wearable = true }, WoundBands = { new MUD.Core.Fighting.WoundBand { Part = "any", From = 0, To = 100, Wound = "gash" } } }.ToBsonDocument();
            Assert.False(doc.Contains("hands"));
            Assert.False(doc.Contains("woundBands"));
            Assert.True(doc["wearable"].AsBoolean);
        }

        [Fact]
        public void AClothingRoundTripsAGoldenDocumentAndStoresNoArmor()
        {
            var golden = new BsonDocument
            {
                { "_id", "i.robe" }, { "ShortDescription", "a robe" }, { "behaviors", new BsonArray() }, { "weight", 300 }, { "wearable", true },
                { "slots", new BsonArray { "torso" } }, { "_t", Discriminator("Clothing") },
            };
            var item = Assert.IsType<Clothing>(BsonSerializer.Deserialize<InventoryItem>(golden));
            BsonDocument back = item.ToBsonDocument();
            foreach (BsonElement e in golden.Where(e => e.Name != "_id" && e.Name != "_t")) { Assert.Equal(e.Value, back[e.Name]); }
            BsonDocument armored = new Clothing { Armor = 5, Covers = { "torso" } }.ToBsonDocument();
            Assert.False(armored.Contains("armor"));
            Assert.False(armored.Contains("covers"));
        }

        [Fact]
        public void AShieldRoundTripsAGoldenDocumentAndStoresNothingItDoesNotOwn()
        {
            var golden = new BsonDocument
            {
                { "_id", "i.round" }, { "ShortDescription", "a round shield" }, { "behaviors", new BsonArray() }, { "weight", 900 }, { "hands", 1 },
                { "_t", Discriminator("Shield", "Holdable") },
            };
            var item = Assert.IsType<Shield>(BsonSerializer.Deserialize<InventoryItem>(golden));
            BsonDocument back = item.ToBsonDocument();
            foreach (BsonElement e in golden.Where(e => e.Name != "_id" && e.Name != "_t")) { Assert.Equal(e.Value, back[e.Name]); }
            BsonDocument odd = new Shield { Properties = new ItemProperties { Wearable = true, Slots = { "head" }, Hands = 1 }, WoundBands = { new MUD.Core.Fighting.WoundBand { Part = "any", From = 0, To = 100, Wound = "gash" } } }.ToBsonDocument();
            foreach (string name in new[] { "wearable", "slots", "woundBands" }) { Assert.False(odd.Contains(name), name); }
        }

        [Fact]
        public void OnlyAWeaponHasWoundBands_AndAWandIsHoldableAndUsable()
        {
            foreach (InventoryItem item in new InventoryItem[] { new Shield(), new Wand(), new Torch(), new Pouch(), new Knapsack(), new Food(), new Armor(), new Clothing(), new InventoryItem() })
            {
                item.WoundBands.Add(new MUD.Core.Fighting.WoundBand { Part = "any", From = 0, To = 100, Wound = "gash" });
                Assert.False(item.ToBsonDocument().Contains("woundBands"), item.Kind);
            }
            Assert.IsAssignableFrom<IHoldable>(new Wand());
            Assert.IsAssignableFrom<IUsable>(new Wand());
            Assert.False(new Food() is IHoldable);
        }

        [Fact]
        public void APlainItemNoLongerStoresHandsWearableOrBands_AndOldDocumentsStillLoad()
        {
            BsonDocument doc = new InventoryItem { Properties = new ItemProperties { Hands = 1, Wearable = true }, Armor = 3 }.ToBsonDocument();
            foreach (string name in new[] { "hands", "wearable", "armor", "woundBands" }) { Assert.False(doc.Contains(name), name); }
            // A stored plain item of the old shape loads; hands are stored by the IHoldable classes only, so a stored hands value on a plain item is ignored on read (wound bands are still read).
            var old = BsonSerializer.Deserialize<InventoryItem>(new BsonDocument { { "_id", "i.old" }, { "behaviors", new BsonArray() }, { "hands", 1 }, { "woundBands", new BsonArray { Bands() } }, { "_t", new BsonArray { "Entity", "GameObject", "InventoryItem" } } });
            Assert.Equal((0, 1), (old.Properties.Hands, old.WoundBands.Count));
        }

        // ---------------------------------------------------------------- the kind words and the factory

        [Fact]
        public void EveryKindWordMakesItsClassAndAnUnknownWordMakesNone()
        {
            var expected = new Dictionary<string, Type>
            {
                { "food", typeof(Food) }, { "wand", typeof(Wand) }, { "weapon", typeof(Weapon) }, { "shield", typeof(Shield) }, { "torch", typeof(Torch) },
                { "armor", typeof(Armor) }, { "clothing", typeof(Clothing) }, { "pouch", typeof(Pouch) }, { "knapsack", typeof(Knapsack) },
            };
            Assert.Equal(expected.Keys.OrderBy(k => k), InventoryItem.Kinds.OrderBy(k => k));
            foreach (var pair in expected)
            {
                InventoryItem made = InventoryItem.Create(pair.Key);
                Assert.Equal(pair.Value, made.GetType());
                Assert.Equal(pair.Key, made.Kind);
                Assert.Equal(pair.Key, InventoryItem.KindOfClass(pair.Value.Name));
            }
            Assert.Null(InventoryItem.Create("potion"));
            Assert.Null(InventoryItem.Create("none"));
            Assert.Equal("none", new InventoryItem().Kind);
        }

        // ---------------------------------------------------------------- the template: rules and ToItem

        [Fact]
        public void ToItemMakesTheClassOfEachKindWithItsFields()
        {
            var weapon = Assert.IsType<Weapon>(new ItemTemplate { Id = "t.a", Short = "s", Long = "l", Kind = "weapon", Hands = 2, Handling = "polearm", Damage = "piercing", WoundBands = { new MUD.Core.Fighting.WoundBand { Part = "any", From = 30, To = 60, Wound = "gash" } } }.ToItem());
            Assert.Equal(("polearm", "piercing", 2, 1), (weapon.Handling, weapon.Damage, (int)weapon.Hands, weapon.WoundBands.Count));
            var armor = Assert.IsType<Armor>(new ItemTemplate { Id = "t.b", Short = "s", Long = "l", Kind = "armor", Armor = 7, Covers = { "head" }, Slots = { "head armor" } }.ToItem());
            Assert.Equal((7, true, "head"), (armor.Armor, armor.Wearable, armor.Covers.Single()));
            var clothing = Assert.IsType<Clothing>(new ItemTemplate { Id = "t.c", Short = "s", Long = "l", Kind = "clothing", Armor = 7, Covers = { "head" }, Slots = { "torso" } }.ToItem());
            Assert.Equal((0, 0, true), (clothing.Armor, clothing.Covers.Count, clothing.Wearable));
            Assert.Equal(new[] { "torso" }, clothing.Slots);
            var shield = Assert.IsType<Shield>(new ItemTemplate { Id = "t.d", Short = "s", Long = "l", Kind = "shield", Hands = 2 }.ToItem());
            Assert.Equal(1, (int)shield.Hands);
            var torch = Assert.IsType<Torch>(new ItemTemplate { Id = "t.e", Short = "s", Long = "l", Kind = "torch", Hands = 2 }.ToItem());
            Assert.Equal(1, (int)torch.Hands);
            Assert.Equal(typeof(InventoryItem), new ItemTemplate { Id = "t.f", Short = "s", Long = "l" }.ToItem().GetType());
        }

        [Fact]
        public void ATemplateStoresOnlyTheFieldsOfItsKind_AndRoundTripsAGoldenDocument()
        {
            var golden = new BsonDocument
            {
                { "_id", "default.sabre" }, { "area", "default" }, { "short", "sabre" }, { "long", "A sabre." }, { "handles", new BsonArray { "sabre" } },
                { "adjectives", new BsonArray() }, { "plurals", new BsonArray() }, { "behaviors", new BsonArray() }, { "weight", 400 }, { "hands", 1 },
                { "woundBands", new BsonArray { Bands() } }, { "kind", "weapon" }, { "handling", "one-handed" }, { "damage", "slashing" },
                { "version", 1 }, { "updatedAt", new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc) }, { "updatedBy", "Cora" },
            };
            ItemTemplate template = BsonSerializer.Deserialize<ItemTemplate>(golden);
            BsonDocument back = template.ToDefinitionDocument();
            Assert.Equal(string.Join(",", golden.Names.Where(n => n != "updatedAt" && n != "updatedBy").OrderBy(n => n, StringComparer.Ordinal)), string.Join(",", back.Names.Where(n => n != "_t").OrderBy(n => n, StringComparer.Ordinal)));
            foreach (BsonElement e in golden.Where(e => e.Name != "updatedAt" && e.Name != "updatedBy")) { Assert.Equal(e.Value, back[e.Name]); }

            BsonDocument clothing = new ItemTemplate { Id = "t.a", Area = "t", Kind = "clothing", Hands = 1, Wearable = true, Armor = 3, Covers = { "head" }, Handling = "small", Uses = 2 }.ToDefinitionDocument();
            foreach (string name in new[] { "hands", "armor", "covers", "handling", "uses", "woundBands" }) { Assert.False(clothing.Contains(name), name); }
            Assert.True(clothing["wearable"].AsBoolean);
        }

        [Theory]
        [InlineData("potion", "kind must be empty, food, wand, weapon, shield, torch, armor, clothing, pouch, knapsack.")]
        [InlineData("Weapon", "kind must be empty, food, wand, weapon, shield, torch, armor, clothing, pouch, knapsack.")]
        [InlineData("holdable", "kind must be empty, food, wand, weapon, shield, torch, armor, clothing, pouch, knapsack.")]
        public void AKindThatIsNoKindIsRefusedWithAPlainSentence(string kind, string sentence)
        {
            Assert.Equal(sentence, ItemTemplateRules.CheckKind(kind));
        }

        [Fact]
        public void EveryKindWordAndNoWordPassTheKindRule()
        {
            Assert.Null(ItemTemplateRules.CheckKind(null));
            Assert.Null(ItemTemplateRules.CheckKind(""));
            foreach (string kind in InventoryItem.Kinds) { Assert.Null(ItemTemplateRules.CheckKind(kind)); }
        }

        [Theory]
        [InlineData(0, null, null, "a weapon is held: hands must be 1 (one-handed) or 2 (two-handed).")]
        [InlineData(3, null, null, "a weapon is held: hands must be 1 (one-handed) or 2 (two-handed).")]
        [InlineData(1, "sword", null, "handling must be empty or one of: small, one-handed, two-handed, polearm.")]
        [InlineData(1, null, "fire", "damage must be empty or one of: piercing, slashing, cleaving, blunt.")]
        [InlineData(2, "polearm", "blunt", null)]
        [InlineData(1, "", "", null)]
        public void AWeaponChecksItsHandsHandlingAndDamage(int hands, string handling, string damage, string sentence)
        {
            Assert.Equal(sentence, Weapon.Check(hands, handling, damage));
        }

        [Fact]
        public void TheUsesRuleIsUnchanged()
        {
            Assert.Equal("uses and maximum uses cannot be negative.", ItemTemplateRules.CheckUses(-1, 3));
            Assert.Equal("uses cannot be more than the maximum uses.", ItemTemplateRules.CheckUses(4, 3));
            Assert.Null(ItemTemplateRules.CheckUses(3, 3));
        }
    }
}
