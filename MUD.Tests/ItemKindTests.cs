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
    /// <summary>The item kinds (specs/ITEM_KINDS.md): stored shape, template rules, ToItem, and ItemKindMigration. No Mongo.</summary>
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
            BsonDocument doc = new Weapon { Hands = 1, Wearable = true, Slots = { "head" }, Armor = 4, Covers = { "head" } }.ToBsonDocument();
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
            BsonDocument doc = new Armor { Hands = 2, WoundBands = { new MUD.Core.Fighting.WoundBand { Part = "any", From = 0, To = 100, Wound = "gash" } } }.ToBsonDocument();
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
            BsonDocument odd = new Shield { Wearable = true, Slots = { "head" }, WoundBands = { new MUD.Core.Fighting.WoundBand { Part = "any", From = 0, To = 100, Wound = "gash" } } }.ToBsonDocument();
            foreach (string name in new[] { "wearable", "slots", "woundBands" }) { Assert.False(odd.Contains(name), name); }
        }

        [Fact]
        public void OnlyAWeaponHasWoundBands_AndAWandIsHoldableAndUsable()
        {
            foreach (InventoryItem item in new InventoryItem[] { new Shield(), new Wand(), new Holdable(), new Food(), new Armor(), new Clothing(), new InventoryItem() })
            {
                item.WoundBands.Add(new MUD.Core.Fighting.WoundBand { Part = "any", From = 0, To = 100, Wound = "gash" });
                Assert.False(item.ToBsonDocument().Contains("woundBands"), item.Kind);
            }
            Assert.IsAssignableFrom<Holdable>(new Wand());
            Assert.IsAssignableFrom<IUsable>(new Wand());
            Assert.False(new Food() is Holdable);
        }

        [Fact]
        public void APlainItemNoLongerStoresHandsWearableOrBands_AndOldDocumentsStillLoad()
        {
            BsonDocument doc = new InventoryItem { Hands = 1, Wearable = true, Armor = 3 }.ToBsonDocument();
            foreach (string name in new[] { "hands", "wearable", "armor", "woundBands" }) { Assert.False(doc.Contains(name), name); }
            // A stored plain item of the old shape loads (the fields are read; the migration then gives it a kind and the next save drops what the kind does not own).
            var old = BsonSerializer.Deserialize<InventoryItem>(new BsonDocument { { "_id", "i.old" }, { "behaviors", new BsonArray() }, { "hands", 1 }, { "woundBands", new BsonArray { Bands() } }, { "_t", new BsonArray { "Entity", "GameObject", "InventoryItem" } } });
            Assert.Equal((1, 1), ((int)old.Hands, old.WoundBands.Count));
        }

        // ---------------------------------------------------------------- the kind words and the factory

        [Fact]
        public void EveryKindWordMakesItsClassAndAnUnknownWordMakesNone()
        {
            var expected = new Dictionary<string, Type>
            {
                { "food", typeof(Food) }, { "wand", typeof(Wand) }, { "holdable", typeof(Holdable) }, { "weapon", typeof(Weapon) },
                { "armor", typeof(Armor) }, { "clothing", typeof(Clothing) }, { "shield", typeof(Shield) },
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
            var holdable = Assert.IsType<Holdable>(new ItemTemplate { Id = "t.e", Short = "s", Long = "l", Kind = "holdable", Hands = 1 }.ToItem());
            Assert.Equal(1, (int)holdable.Hands);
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
        [InlineData("potion", "kind must be empty, food, wand, holdable, weapon, armor, clothing, shield.")]
        [InlineData("Weapon", "kind must be empty, food, wand, holdable, weapon, armor, clothing, shield.")]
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

        // ---------------------------------------------------------------- the migration

        private static BsonDocument OldItem(string id, params BsonElement[] fields)
        {
            var doc = new BsonDocument { { "_t", new BsonArray { "Entity", "GameObject", "InventoryItem" } }, { "_id", id }, { "ShortDescription", id }, { "components", new BsonDocument() }, { "behaviors", new BsonArray() } };
            foreach (BsonElement f in fields) { doc[f.Name] = f.Value; }
            return doc;
        }

        private static BsonElement F(string name, BsonValue value) { return new BsonElement(name, value); }

        private static BsonDocument Skills(string handling, string damage) { return new BsonDocument("weaponSkills", new BsonDocument { { "handling", handling }, { "damage", damage } }); }

        private static string LastType(BsonDocument item) { return item["_t"].AsBsonArray.Last().AsString; }

        private static BsonDocument Player(string id, params BsonDocument[] carried)
        {
            return new BsonDocument { { "_id", id }, { "Inventory", new BsonArray(carried) }, { "WornItems", new BsonArray() }, { "HeldItems", new BsonArray() } };
        }

        private sealed class Stores
        {
            public SyncPlayerRepo Players = new SyncPlayerRepo();
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public FakeItemTemplateRepository Templates = new FakeItemTemplateRepository();
            public List<string> Log = new List<string>();

            public ItemKindMigration Run()
            {
                var migration = new ItemKindMigration(Players, Rooms, Templates, Log.Add);
                migration.Run();
                return migration;
            }

            public BsonDocument Carried(string player, int index = 0) { return Players.Stored[player]["Inventory"][index].AsBsonDocument; }
        }

        [Fact]
        public void AnItemWithBandsBecomesAWeaponWithItsSkillsAndThePlaceholderIsRemoved()
        {
            var s = new Stores();
            BsonDocument sabre = OldItem("sabre", F("hands", 1), F("woundBands", new BsonArray { Bands() }), F("components", new BsonDocument { { "weaponSkills", Skills("one-handed", "slashing")["weaponSkills"] }, { "keep", new BsonDocument("x", new BsonDocument("y", 1)) } }));
            s.Players.Stored["p1"] = Player("p1", sabre);

            ItemKindMigration m = s.Run();

            BsonDocument weapon = s.Carried("p1");
            Assert.Equal("Weapon", LastType(weapon));
            Assert.Equal(("one-handed", "slashing"), (weapon["handling"].AsString, weapon["damage"].AsString));
            Assert.False(weapon["components"].AsBsonDocument.Contains("weaponSkills"));
            Assert.True(weapon["components"].AsBsonDocument.Contains("keep"));
            Assert.Empty(s.Log.Where(l => l.Contains("sabre")));
            Assert.Equal(1, m.Items);
            Assert.IsType<Weapon>(BsonSerializer.Deserialize<InventoryItem>(weapon));
        }

        [Fact]
        public void AWearableWithArmorOrCoversBecomesArmor_AnyOtherWearableBecomesClothing()
        {
            var s = new Stores();
            s.Players.Stored["p1"] = Player("p1",
                OldItem("plate", F("wearable", true), F("armor", 20), F("covers", new BsonArray { "torso" }), F("slots", new BsonArray { "torso armor" })),
                OldItem("cap", F("wearable", true), F("covers", new BsonArray { "head" })),
                OldItem("robe", F("wearable", true), F("slots", new BsonArray { "torso" })),
                OldItem("bare", F("wearable", true)));

            ItemKindMigration m = s.Run();

            Assert.Equal(new[] { "Armor", "Armor", "Clothing", "Clothing" }, Enumerable.Range(0, 4).Select(i => LastType(s.Carried("p1", i))));
            Assert.Equal(2, m.Made["armor"]);
            Assert.Equal(2, m.Made["clothing"]);
            Assert.False(s.Carried("p1", 2).Contains("armor"));
        }

        [Fact]
        public void APlainItemWithHandsAndNoBandsBecomesAHoldableAndIsLogged_AnythingElseStaysPlain()
        {
            var s = new Stores();
            s.Players.Stored["p1"] = Player("p1", OldItem("torch", F("hands", 1)), OldItem("rock"));

            ItemKindMigration m = s.Run();

            Assert.Equal("Holdable", LastType(s.Carried("p1", 0)));
            Assert.Equal("InventoryItem", LastType(s.Carried("p1", 1)));
            Assert.Single(s.Log, l => l.Contains("torch") && l.Contains("Holdable"));
            Assert.Equal((1, 1), (m.Items, m.Listed));
        }

        [Fact]
        public void AnItemThatFitsTwoKindsBecomesAWeaponAndIsLogged()
        {
            var s = new Stores();
            s.Players.Stored["p1"] = Player("p1", OldItem("odd", F("hands", 1), F("wearable", true), F("armor", 4), F("woundBands", new BsonArray { Bands() }), F("components", Skills("small", "blunt"))));

            s.Run();

            BsonDocument odd = s.Carried("p1");
            Assert.Equal("Weapon", LastType(odd));
            foreach (string dropped in new[] { "wearable", "armor", "covers", "slots" }) { Assert.False(odd.Contains(dropped), dropped); }
            Assert.Single(s.Log, l => l.Contains("odd") && l.Contains("wound bands and also"));
        }

        [Fact]
        public void AWeaponWithoutSkillsOrHandsIsListed()
        {
            var s = new Stores();
            s.Players.Stored["p1"] = Player("p1", OldItem("club", F("woundBands", new BsonArray { Bands() }), F("components", Skills("sword", "blunt"))));

            s.Run();

            BsonDocument club = s.Carried("p1");
            Assert.Equal("Weapon", LastType(club));
            Assert.False(club.Contains("handling"));
            Assert.Equal("blunt", club["damage"].AsString);
            Assert.True(club["components"].AsBsonDocument.Contains("weaponSkills"));   // not removed: nothing was moved completely
            Assert.Contains(s.Log, l => l.Contains("club") && l.Contains("no handling set"));
            Assert.Contains(s.Log, l => l.Contains("club") && l.Contains("hands 0"));
        }

        [Fact]
        public void FoodAndWandStayAndAreListedWhenTheyCarryWhatTheyDoNotOwn()
        {
            var s = new Stores();
            BsonDocument bread = OldItem("bread", F("uses", 1), F("woundBands", new BsonArray { Bands() }));
            bread["_t"] = Discriminator("Food", "UsableItem");
            s.Players.Stored["p1"] = Player("p1", bread);

            ItemKindMigration m = s.Run();

            Assert.Equal("Food", LastType(s.Carried("p1")));
            Assert.Equal(0, m.Items);
            Assert.Single(s.Log, l => l.Contains("bread") && l.Contains("stays Food"));
        }

        [Fact]
        public void RoomItemsRewardsAndHeldItemsAreVisitedToo()
        {
            var s = new Stores();
            s.Players.Stored["p1"] = new BsonDocument { { "_id", "p1" }, { "Inventory", new BsonArray() }, { "WornItems", new BsonArray { OldItem("robe", F("wearable", true)) } },
                { "HeldItems", new BsonArray { new BsonDocument { { "Grip", "Right" }, { "Item", OldItem("axe", F("hands", 2), F("woundBands", new BsonArray { Bands() })) } } } } };
            s.Rooms.Stored["t.hall"] = new BsonDocument { { "_id", "t.hall" }, { "Items", new BsonArray { OldItem("plate", F("wearable", true), F("armor", 5)) } },
                { "search", new BsonDocument("entries", new BsonArray { new BsonDocument("reward", OldItem("hat", F("wearable", true))) }) } };

            ItemKindMigration m = s.Run();

            Assert.Equal("Clothing", LastType(s.Players.Stored["p1"]["WornItems"][0].AsBsonDocument));
            Assert.Equal("Weapon", LastType(s.Players.Stored["p1"]["HeldItems"][0]["Item"].AsBsonDocument));
            Assert.Equal("Armor", LastType(s.Rooms.Stored["t.hall"]["Items"][0].AsBsonDocument));
            Assert.Equal("Clothing", LastType(s.Rooms.Stored["t.hall"]["search"]["entries"][0]["reward"].AsBsonDocument));
            Assert.Equal(4, m.Items);
        }

        [Fact]
        public void TemplatesBecomeKindsAndTheOldUsableFieldIsRenamed()
        {
            var s = new Stores();
            s.Templates.Items["t.bread"] = new ItemTemplate { Id = "t.bread", Area = "t", LegacyUsable = "food", Uses = 3, MaxUses = 3 };
            s.Templates.Items["t.sabre"] = new ItemTemplate { Id = "t.sabre", Area = "t", Hands = 1, WoundBands = { new MUD.Core.Fighting.WoundBand { Part = "any", From = 30, To = 60, Wound = "gash" } }, Components = new BsonDocument("weaponSkills", new BsonDocument { { "handling", "one-handed" }, { "damage", "slashing" } }) };
            s.Templates.Items["t.plate"] = new ItemTemplate { Id = "t.plate", Area = "t", Wearable = true, Armor = 4 };
            s.Templates.Items["t.robe"] = new ItemTemplate { Id = "t.robe", Area = "t", Wearable = true };
            s.Templates.Items["t.rock"] = new ItemTemplate { Id = "t.rock", Area = "t" };

            ItemKindMigration m = s.Run();

            Assert.Equal(("food", null), (s.Templates.Items["t.bread"].Kind, s.Templates.Items["t.bread"].LegacyUsable));
            ItemTemplate sabre = s.Templates.Items["t.sabre"];
            Assert.Equal(("weapon", "one-handed", "slashing"), (sabre.Kind, sabre.Handling, sabre.Damage));
            Assert.Null(sabre.Components);
            Assert.Equal("armor", s.Templates.Items["t.plate"].Kind);
            Assert.Equal("clothing", s.Templates.Items["t.robe"].Kind);
            Assert.Null(s.Templates.Items["t.rock"].Kind);
            Assert.Equal(4, m.Templates);
            Assert.All(new[] { "t.bread", "t.sabre", "t.plate", "t.robe" }, id => Assert.Equal("ItemKindMigration", s.Templates.Items[id].UpdatedBy));
        }

        [Fact]
        public void TheSixteenShippedWeaponTemplatesOfTheOldShapeBecomeWeaponsWithTheirSkills()
        {
            // The live shape: no kind, hands, bands and the placeholder component.
            var s = new Stores();
            foreach (string handling in new[] { "small", "one-handed", "two-handed", "polearm" })
            {
                foreach (string damage in new[] { "piercing", "slashing", "cleaving", "blunt" })
                {
                    string id = "default." + handling + "_" + damage;
                    s.Templates.Items[id] = new ItemTemplate { Id = id, Area = "default", Hands = (byte)(handling == "small" || handling == "one-handed" ? 1 : 2),
                        WoundBands = { new MUD.Core.Fighting.WoundBand { Part = "any", From = 30, To = 60, Wound = "scratch" } }, Components = new BsonDocument("weaponSkills", new BsonDocument { { "handling", handling }, { "damage", damage } }) };
                }
            }

            ItemKindMigration m = s.Run();

            Assert.Equal(16, m.Made["weapon"]);
            Assert.Empty(s.Log.Where(l => !l.Contains("changed;")));   // none listed: only the summary line
            Assert.All(s.Templates.Items.Values, t => { Assert.Equal("weapon", t.Kind); Assert.Null(t.Components); Assert.Contains(t.Id, new[] { "default." + t.Handling + "_" + t.Damage }); });
        }

        [Fact]
        public void AnotherRunChangesNothing()
        {
            var s = new Stores();
            s.Players.Stored["p1"] = Player("p1", OldItem("torch", F("hands", 1)), OldItem("sabre", F("hands", 1), F("woundBands", new BsonArray { Bands() }), F("components", Skills("small", "piercing"))), OldItem("robe", F("wearable", true)));
            s.Templates.Items["t.bread"] = new ItemTemplate { Id = "t.bread", Area = "t", LegacyUsable = "wand", Uses = 1, MaxUses = 1 };
            s.Run();
            BsonDocument before = s.Players.Stored["p1"].DeepClone().AsBsonDocument;
            string beforeBy = s.Templates.Items["t.bread"].UpdatedBy;
            s.Log.Clear();

            ItemKindMigration second = s.Run();

            Assert.Equal(before, s.Players.Stored["p1"]);
            Assert.Equal((0, 0), (second.Items, second.Templates));
            Assert.Empty(s.Log.Where(l => l.Contains("changed;")));
            Assert.Equal(beforeBy, s.Templates.Items["t.bread"].UpdatedBy);
        }
    }
}
