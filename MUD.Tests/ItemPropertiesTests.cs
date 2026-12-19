using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.GameObjects;
using MUD.Core.Import;
using MUD.Core.ItemTemplates;
using Xunit;

namespace MUD.Tests
{
    // Item properties (weight, hands, wearable, slots): rules, stored shape, template copy, area file import and export.
    // No database: documents are built in memory; the Mongo repositories were not run (no MongoDB in the sandbox).
    public class ItemPropertiesRuleTests
    {
        [Fact]
        public void DefaultsAreValid()
        {
            Assert.Null(new ItemProperties().Check());
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(32768)]
        public void WeightOutOfRangeIsRefused(int weight)
        {
            Assert.NotNull(new ItemProperties { Weight = weight }.Check());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(6400)]
        [InlineData(32767)]
        public void WeightInRangeIsAccepted(int weight)
        {
            Assert.Null(new ItemProperties { Weight = weight }.Check());
        }

        [Theory]
        [InlineData(-1, false)]
        [InlineData(0, true)]
        [InlineData(1, true)]
        [InlineData(2, true)]
        [InlineData(3, false)]
        public void HandsMustBeZeroToTwo(int hands, bool ok)
        {
            Assert.Equal(ok, new ItemProperties { Hands = hands }.Check() == null);
        }

        [Theory]
        [InlineData("torso", true)]
        [InlineData("torso armor", true)]
        [InlineData("hands_armor", true)]
        [InlineData("Torso", false)]
        [InlineData("torso  armor", false)]
        [InlineData(" torso", false)]
        [InlineData("torso ", false)]
        [InlineData("torso2", false)]
        [InlineData("", false)]
        [InlineData("_torso", false)]
        public void SlotNamesAreLowerCaseWordsWithSingleSeparators(string slot, bool ok)
        {
            Assert.Equal(ok, new ItemProperties { Wearable = true, Slots = { slot } }.Check() == null);
        }

        [Fact]
        public void SlotNameLengthIsLimited()
        {
            Assert.Null(new ItemProperties { Wearable = true, Slots = { new string('a', ItemProperties.MaxSlotLength) } }.Check());
            Assert.NotNull(new ItemProperties { Wearable = true, Slots = { new string('a', ItemProperties.MaxSlotLength + 1) } }.Check());
        }

        [Fact]
        public void AtMostEightSlots_NoDuplicates()
        {
            var eight = Enumerable.Range(0, 8).Select(i => "slot" + new string((char)('a' + i), 1)).ToList();
            Assert.Null(new ItemProperties { Wearable = true, Slots = eight }.Check());
            eight.Add("extra");
            Assert.NotNull(new ItemProperties { Wearable = true, Slots = eight }.Check());
            Assert.NotNull(new ItemProperties { Wearable = true, Slots = { "feet", "feet" } }.Check());
        }

        [Fact]
        public void AWearableItemWithNoSlotsIsAllowed()
        {
            Assert.Null(new ItemProperties { Wearable = true }.Check());
        }

        [Fact]
        public void SlotsOnANonWearableItemAreNotAnError_ButAreClearedWhenNormalised()
        {
            var p = new ItemProperties { Wearable = false, Slots = { "feet" } };
            Assert.Null(p.Check());
            Assert.Empty(p.Normalised().Slots);
            Assert.Equal(new[] { "feet" }, new ItemProperties { Wearable = true, Slots = { "feet" } }.Normalised().Slots);
        }

        [Fact]
        public void NullSlotsAreEmpty()
        {
            var p = new ItemProperties { Slots = null };
            Assert.Empty(p.Slots);
        }

        [Fact]
        public void TemplateRulesUseTheSameCheck()
        {
            Assert.Null(ItemTemplateRules.CheckProperties(new ItemProperties { Weight = 40 }));
            Assert.NotNull(ItemTemplateRules.CheckProperties(new ItemProperties { Weight = -1 }));
        }
    }

    public class ItemPropertiesStorageTests
    {
        // A document stored before the fields existed.
        [Fact]
        public void AnOldStoredItemLoadsWithZerosFalseAndNoSlots()
        {
            var doc = new BsonDocument { { "_id", "i.old" }, { "ShortDescription", "a lamp" }, { "behaviors", new BsonArray() } };
            var item = BsonSerializer.Deserialize<InventoryItem>(doc);
            Assert.Equal((0, 0, false), ((int)item.Weight, item.Properties.Hands, item.Properties.Wearable));
            Assert.Empty(item.Properties.Slots);
        }

        [Fact]
        public void AnItemWithDefaultsStoresNoneOfTheFields()
        {
            var doc = new InventoryItem { ShortDescription = "a lamp" }.ToBsonDocument();
            foreach (var name in new[] { "weight", "hands", "wearable", "slots" }) { Assert.False(doc.Contains(name), name); }
        }

        [Fact]
        public void ANewItemRoundTrips()
        {
            var item = new Armor { ShortDescription = "a breastplate", Weight = 4000, Wearable = true, Slots = { "torso armor", "arms armor" } };
            var doc = item.ToBsonDocument();
            Assert.Equal(4000, doc["weight"].AsInt32);
            Assert.False(doc.Contains("hands"));
            Assert.True(doc["wearable"].AsBoolean);
            Assert.Equal(new[] { "torso armor", "arms armor" }, doc["slots"].AsBsonArray.Select(v => v.AsString));

            var back = BsonSerializer.Deserialize<Armor>(doc);
            Assert.Equal((4000, true), ((int)back.Weight, back.Wearable));
            Assert.Equal(new[] { "torso armor", "arms armor" }, back.Slots);
        }

        [Fact]
        public void AHeldItemStoresHands_AndNoSlots()
        {
            var doc = new Torch { Hands = 2 }.ToBsonDocument();
            Assert.Equal(2, doc["hands"].AsInt32);
            Assert.False(doc.Contains("wearable"));
            Assert.False(doc.Contains("slots"));
        }

        [Fact]
        public void ATemplateStoresTheFieldsOnlyWhenNotDefault_AndRoundTrips()
        {
            Assert.False(new ItemTemplate { Id = "t.a", Area = "t" }.ToDefinitionDocument().Contains("weight"));
            var template = new ItemTemplate { Id = "t.a", Area = "t", Kind = "armor", Weight = 40, Hands = 1, Wearable = true, Slots = { "hands armor" } };
            var doc = template.ToDefinitionDocument();
            var back = BsonSerializer.Deserialize<ItemTemplate>(doc);
            Assert.Equal((40, 0, true), ((int)back.Weight, (int)back.Hands, back.Wearable));
            Assert.Equal(new[] { "hands armor" }, back.Slots);
        }

        [Fact]
        public void AnOldStoredTemplateLoadsWithDefaults()
        {
            var doc = new BsonDocument { { "_id", "t.a" }, { "area", "t" }, { "short", "a lamp" }, { "long", "A lamp." } };
            var back = BsonSerializer.Deserialize<ItemTemplate>(doc);
            Assert.Equal((0, 0, false, 0), ((int)back.Weight, (int)back.Hands, back.Wearable, back.Slots.Count));
        }

        [Fact]
        public void ToItemCopiesTheProperties_AsAnIndependentCopy()
        {
            var template = new ItemTemplate { Id = "t.a", Area = "t", Short = "a helm", Kind = "clothing", Weight = 300, Wearable = true, Slots = { "head" }, Version = 4 };
            var item = template.ToItem();
            var clothing = Assert.IsType<Clothing>(item);
            Assert.Equal((300, true), ((int)clothing.Weight, clothing.Wearable));
            Assert.Equal(new[] { "head" }, clothing.Slots);
            template.Slots.Add("face");
            Assert.Equal(new[] { "head" }, clothing.Slots);
            Assert.Null(item.TemplateId);
        }

        [Fact]
        public void ToItemClearsSlotsOfANonWearableTemplate()
        {
            var item = new ItemTemplate { Id = "t.a", Area = "t", Slots = { "head" } }.ToItem();
            Assert.Empty(item.Properties.Slots);
        }
    }

    // Armor, covers and wound bands (specs/WOUNDS.md 7.3): rules, stored shape (golden documents), template copy.
    public class ArmorAndWoundBandTests
    {
        [Fact]
        public void TheRulesAcceptTheEightPartsAndRefuseTheRest()
        {
            Assert.Null(new ItemProperties { Armor = 0, Covers = { "head", "neck", "torso", "left arm", "right arm", "hands", "legs", "feet" } }.Check());
            Assert.NotNull(new ItemProperties { Armor = -1 }.Check());
            Assert.NotNull(new ItemProperties { Covers = { "tail" } }.Check());
            Assert.NotNull(new ItemProperties { Covers = { "head", "head" } }.Check());
        }

        [Theory]
        [InlineData("any", 0, 100, true)]
        [InlineData("torso", 30, 30, true)]
        [InlineData("left arm", 51, 70, true)]
        [InlineData("tail", 30, 50, false)]
        [InlineData("any", -1, 50, false)]
        [InlineData("any", 0, 101, false)]
        [InlineData("any", 51, 50, false)]
        public void AWoundBandIsValidWhenThePartIsKnownTheRollsAreInRangeAndFirstIsNotAboveLast(string part, int from, int to, bool ok)
        {
            Assert.Equal(ok, new ItemProperties { WoundBands = { new MUD.Core.Fighting.WoundBand { Part = part, From = from, To = to, Wound = "gash" } } }.Check() == null);
        }

        [Fact]
        public void AWoundTypeIdIsNotCheckedWhenStored()
        {
            Assert.Null(new ItemProperties { WoundBands = { new MUD.Core.Fighting.WoundBand { Part = "any", From = 0, To = 100, Wound = "no_such_wound" } } }.Check());
        }

        [Fact]
        public void AnItemRoundTripsAGoldenDocument()
        {
            var golden = new BsonDocument
            {
                { "_id", "i.mail" }, { "ShortDescription", "a mail shirt" }, { "behaviors", new BsonArray() },
                { "wearable", true }, { "armor", 25 }, { "covers", new BsonArray { "torso", "left arm" } },
            };
            var item = BsonSerializer.Deserialize<Armor>(golden);
            Assert.Equal((25, true), (item.Armor, item.Wearable));
            Assert.Equal(new[] { "torso", "left arm" }, item.Covers);
            BsonDocument back = item.ToBsonDocument();
            foreach (BsonElement e in golden.Where(e => e.Name != "_id")) { Assert.Equal(e.Value, back[e.Name]); }
        }

        [Fact]
        public void AnOldStoredItemHasNoArmorNoCoversNoBands_AndDefaultsStoreNone()
        {
            var item = BsonSerializer.Deserialize<InventoryItem>(new BsonDocument { { "_id", "i.old" }, { "ShortDescription", "a lamp" }, { "behaviors", new BsonArray() } });
            Assert.Equal((0, 0, 0), (item.Armor, item.Covers.Count, item.WoundBands.Count));
            BsonDocument doc = new InventoryItem { ShortDescription = "a lamp" }.ToBsonDocument();
            foreach (string name in new[] { "armor", "covers", "woundBands" }) { Assert.False(doc.Contains(name), name); }
        }

        [Fact]
        public void ArmorAndCoversAreNotStoredByAWeapon_ButBandsAre()
        {
            var doc = new Weapon { Hands = 1, Armor = 4, Covers = { "head" }, WoundBands = { new MUD.Core.Fighting.WoundBand { Part = "any", From = 30, To = 100, Wound = "gash" } } }.ToBsonDocument();
            Assert.False(doc.Contains("armor"));
            Assert.False(doc.Contains("covers"));
            Assert.True(doc.Contains("woundBands"));
        }

        [Fact]
        public void ATemplateRoundTrips_AndToItemCopiesAsIndependentCopies()
        {
            var template = new ItemTemplate
            {
                Id = "t.a", Area = "t", Short = "a helm", Long = "l", Kind = "armor", Wearable = true, Armor = 9, Covers = { "head" },
            };
            var back = BsonSerializer.Deserialize<ItemTemplate>(template.ToDefinitionDocument());
            Assert.Equal((9, "head"), (back.Armor, back.Covers.Single()));
            InventoryItem item = template.ToItem();
            Assert.Equal((9, "head"), (item.Armor, item.Covers.Single()));
            template.Covers.Add("neck");
            Assert.Single(item.Covers);
        }

        [Fact]
        public void ToItemClearsArmorAndCoversOfANonWearableTemplate()
        {
            InventoryItem item = new ItemTemplate { Id = "t.a", Area = "t", Armor = 3, Covers = { "head" } }.ToItem();
            Assert.Equal((0, 0), (item.Armor, item.Covers.Count));
        }
    }

    public class ItemPropertiesAreaFileTests
    {
        private const string Header = @"
area:
  schema_version: 1
  prefix: t
  name: Test
rooms:
  - key: hall
    short: a hall
    long: A plain hall.
    properties:
      - behavior: search
        id: s1
        params:
          target: table
          refresh_ms: 1000
          reward:
";

        private static string Yaml(string reward) { return Header + reward; }

        private static BsonDocument Reward(FakeStore store)
        {
            return store.Docs["t.hall"]["search"]["entries"].AsBsonArray[0].AsBsonDocument["reward"].AsBsonDocument;
        }

        private static FakeItemTemplateRepository Library()
        {
            var lib = new FakeItemTemplateRepository();
            lib.Items["lib.plate"] = new ItemTemplate { Id = "lib.plate", Area = "lib", Kind = "armor", Short = "a steel breastplate", Long = "Steel.", Weight = 4000, Wearable = true, Slots = { "torso armor" }, Version = 2 };
            return lib;
        }

        [Fact]
        public void InlineRewardKeysAreImported()
        {
            var store = new FakeStore();
            var result = new AreaImporter(store).Import(Yaml("            short: a plate\n            long: Plate.\n            kind: armor\n            weight: 4000\n            wearable: true\n            slots: [torso armor, arms armor]\n"));
            Assert.True(result.Success, string.Join("; ", result.Errors));
            var reward = Reward(store);
            Assert.Equal(4000, reward["weight"].AsInt32);
            Assert.True(reward["wearable"].AsBoolean);
            Assert.Equal(new[] { "torso armor", "arms armor" }, reward["slots"].AsBsonArray.Select(v => v.AsString));
            Assert.False(reward.Contains("hands"));
        }

        [Fact]
        public void ARewardWithoutKeysStoresNone()
        {
            var store = new FakeStore();
            Assert.True(new AreaImporter(store).Import(Yaml("            short: a rock\n            long: A rock.\n")).Success);
            foreach (var name in new[] { "weight", "hands", "wearable", "slots" }) { Assert.False(Reward(store).Contains(name), name); }
        }

        [Theory]
        [InlineData("weight: -5", "weight cannot be negative")]
        [InlineData("hands: 3", "hands must be")]
        [InlineData("wearable: yes", "'wearable' must be true or false")]
        [InlineData("weight: heavy", "'weight' must be an integer")]
        [InlineData("wearable: true\n            slots: [Torso]", "each slot must be")]
        [InlineData("wearable: true\n            slots: [feet, feet]", "slots lists a slot twice")]
        public void BadKeysAreValidationErrors(string keys, string expected)
        {
            var store = new FakeStore();
            var result = new AreaImporter(store).Import(Yaml("            short: a rock\n            long: A rock.\n            " + keys + "\n"));
            Assert.False(result.Success);
            Assert.Contains(result.Errors, e => e.Contains(expected));
            Assert.Empty(store.Docs);
        }

        [Fact]
        public void SlotsGivenForAnItemThatIsNotWearableAreDropped()
        {
            var store = new FakeStore();
            var result = new AreaImporter(store).Import(Yaml("            short: a rock\n            long: A rock.\n            slots: [feet]\n"));
            Assert.True(result.Success);
            Assert.False(Reward(store).Contains("slots"));
        }

        [Fact]
        public void TemplateReferenceCopiesTheProperties_AndFileKeysWin()
        {
            var store = new FakeStore();
            Assert.True(new AreaImporter(store, null, Library()).Import(Yaml("            template: lib.plate\n")).Success);
            Assert.Equal(4000, Reward(store)["weight"].AsInt32);
            Assert.Equal("torso armor", Reward(store)["slots"].AsBsonArray[0].AsString);

            var over = new FakeStore();
            Assert.True(new AreaImporter(over, null, Library()).Import(Yaml("            template: lib.plate\n            weight: 1500\n            slots: [arms armor]\n")).Success);
            Assert.Equal(1500, Reward(over)["weight"].AsInt32);
            Assert.True(Reward(over)["wearable"].AsBoolean);
            Assert.Equal(new[] { "arms armor" }, Reward(over)["slots"].AsBsonArray.Select(v => v.AsString));

            var off = new FakeStore();
            Assert.True(new AreaImporter(off, null, Library()).Import(Yaml("            template: lib.plate\n            wearable: false\n")).Success);
            Assert.True(Reward(off)["wearable"].AsBoolean);   // an Armor is always wearable: the file key cannot turn it off (specs/ITEM_KINDS.md)
            Assert.Equal("torso armor", Reward(off)["slots"].AsBsonArray[0].AsString);
        }

        [Fact]
        public void TemplateReferenceWithAnInvalidOverrideIsAnError()
        {
            var store = new FakeStore();
            var result = new AreaImporter(store, null, Library()).Import(Yaml("            template: lib.plate\n            hands: 5\n"));
            Assert.False(result.Success);
            Assert.Contains(result.Errors, e => e.Contains("lib.plate") && e.Contains("hands must be"));
        }


        [Fact]
        public void AnInlineRewardKindAndWeaponSkillsAreImported_AndExportedAndImportedAgainUnchanged()
        {
            var store = new FakeStore();
            var yaml = Yaml("            short: a sabre\n            long: Sharp.\n            kind: weapon\n            polearm: true\n            damage: slashing\n            hands: 2\n");
            var result = new AreaImporter(store).Import(yaml);
            Assert.True(result.Success, string.Join("; ", result.Errors));
            BsonDocument reward = Reward(store);
            Assert.Equal((true, "slashing", "Weapon"), (reward["polearm"].AsBoolean, reward["damage"].AsString, reward["_t"].ToString()));

            var exported = new AreaExporter(store).ExportArea("t");
            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Contains("kind: weapon", exported.Yaml);
            Assert.Contains("polearm: true", exported.Yaml);
            Assert.Contains("damage: slashing", exported.Yaml);
            var again = new FakeStore();
            Assert.True(new AreaImporter(again).Import(exported.Yaml).Success);
            Assert.Equal(Reward(store), Reward(again));
            Assert.Equal(exported.Yaml, new AreaExporter(again).ExportArea("t").Yaml);
        }

        [Theory]
        [InlineData("kind: potion", "kind must be empty")]
        [InlineData("kind: weapon\n            hands: 0", "a weapon is held")]
        [InlineData("kind: weapon\n            hands: 1\n            polearm: true", "a polearm needs two hands")]
        [InlineData("kind: armor\n            damage: blunt", "polearm and damage are only for a weapon")]
        public void BadKindKeysAreValidationErrors(string keys, string expected)
        {
            var store = new FakeStore();
            var result = new AreaImporter(store).Import(Yaml("            short: a rock\n            long: A rock.\n            " + keys + "\n"));
            Assert.False(result.Success);
            Assert.Contains(result.Errors, e => e.Contains(expected));
            Assert.Empty(store.Docs);
        }

        [Fact]
        public void MissLinePenetrationAndScalingAreImported_ExportedOnlyWhenNotTheDefault_AndImportedAgainUnchanged()
        {
            var store = new FakeStore();
            var yaml = Yaml("            short: a sabre\n            long: Sharp.\n            kind: weapon\n            hands: 1\n            missLine: 25\n            penetration: 10\n");
            Assert.True(new AreaImporter(store).Import(yaml).Success);
            Assert.Equal((25, 10), (Reward(store)["missLine"].AsInt32, Reward(store)["penetration"].AsInt32));
            var exported = new AreaExporter(store).ExportArea("t");
            Assert.Contains("missLine: 25", exported.Yaml);
            Assert.Contains("penetration: 10", exported.Yaml);
            Assert.DoesNotContain("scaling", exported.Yaml);
            var again = new FakeStore();
            Assert.True(new AreaImporter(again).Import(exported.Yaml).Success);
            Assert.Equal(Reward(store), Reward(again));

            var shield = new FakeStore();
            Assert.True(new AreaImporter(shield).Import(Yaml("            short: a shield\n            long: Round.\n            kind: shield\n            scaling: 120\n")).Success);
            Assert.Equal(120, Reward(shield)["scaling"].AsInt32);
            var shieldYaml = new AreaExporter(shield).ExportArea("t").Yaml;
            Assert.Contains("scaling: 120", shieldYaml);

            var plain = new FakeStore();
            Assert.True(new AreaImporter(plain).Import(Yaml("            short: a sabre\n            long: Sharp.\n            kind: weapon\n            hands: 1\n")).Success);
            var plainYaml = new AreaExporter(plain).ExportArea("t").Yaml;
            Assert.DoesNotContain("missLine", plainYaml);
            Assert.DoesNotContain("penetration", plainYaml);
        }

        [Theory]
        [InlineData("kind: armor\n            missLine: 5", "missLine and penetration are only for a weapon")]
        [InlineData("penetration: 5", "missLine and penetration are only for a weapon")]
        [InlineData("kind: weapon\n            hands: 1\n            scaling: 5", "scaling is only for a shield")]
        [InlineData("kind: weapon\n            hands: 1\n            missLine: 101", "miss line must be from 0 to 100")]
        [InlineData("kind: shield\n            scaling: -1", "scaling cannot be negative")]
        public void BadCombatKeysAreValidationErrors(string keys, string expected)
        {
            var store = new FakeStore();
            var result = new AreaImporter(store).Import(Yaml("            short: a rock\n            long: A rock.\n            " + keys + "\n"));
            Assert.False(result.Success);
            Assert.Contains(result.Errors, e => e.Contains(expected));
            Assert.Empty(store.Docs);
        }

        [Fact]
        public void ATemplateRewardTakesTheTemplatesMissLine_AndAGivenKeyWins_AndAKeyForAnotherKindIsAnError()
        {
            var lib = new FakeItemTemplateRepository();
            lib.Items["lib.sabre"] = new ItemTemplate { Id = "lib.sabre", Area = "lib", Short = "a sabre", Long = "Sharp.", Kind = "weapon", Hands = 1, MissLine = 25, Penetration = 10 };
            var store = new FakeStore();
            Assert.True(new AreaImporter(store, null, lib).Import(Yaml("            template: lib.sabre\n")).Success);
            Assert.Equal((25, 10), (Reward(store)["missLine"].AsInt32, Reward(store)["penetration"].AsInt32));
            var over = new FakeStore();
            Assert.True(new AreaImporter(over, null, lib).Import(Yaml("            template: lib.sabre\n            missLine: 40\n")).Success);
            Assert.Equal((40, 10), (Reward(over)["missLine"].AsInt32, Reward(over)["penetration"].AsInt32));
            var wrong = new AreaImporter(new FakeStore(), null, lib).Import(Yaml("            template: lib.sabre\n            scaling: 90\n"));
            Assert.False(wrong.Success);
            Assert.Contains(wrong.Errors, e => e.Contains("scaling is only for a shield"));
        }

        [Fact]
        public void AWeaponTemplateRewardCopiesTheKindAndTheSkills_AndKindKeysCannotAccompanyATemplate()
        {
            var lib = new FakeItemTemplateRepository();
            lib.Items["lib.sabre"] = new ItemTemplate { Id = "lib.sabre", Area = "lib", Short = "a sabre", Long = "Sharp.", Kind = "weapon", Hands = 2, Polearm = true, Damage = "slashing" };
            var store = new FakeStore();
            var result = new AreaImporter(store, null, lib).Import(Yaml("            template: lib.sabre\n"));
            Assert.True(result.Success, string.Join("; ", result.Errors));
            Assert.Equal(("Weapon", true, "slashing"), (Reward(store)["_t"].ToString(), Reward(store)["polearm"].AsBoolean, Reward(store)["damage"].AsString));
            Assert.False(new AreaImporter(new FakeStore(), null, lib).Import(Yaml("            template: lib.sabre\n            kind: armor\n")).Success);
        }
        [Fact]
        public void ExportThenImportIsStable_AndDefaultsAreOmitted()
        {
            var store = new FakeStore();
            var yaml = Yaml("            short: a plate\n            long: Plate.\n            kind: armor\n            weight: 4000\n            wearable: true\n            slots: [torso armor]\n")
                + "  - key: study\n    short: a study\n    long: A study.\n    properties:\n      - behavior: search\n        id: s2\n        params:\n          target: desk\n          refresh_ms: 1000\n          reward: {short: a rock, long: A rock.}\n";
            Assert.True(new AreaImporter(store).Import(yaml).Success);

            var exported = new AreaExporter(store).ExportArea("t");
            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Contains("weight: 4000", exported.Yaml);
            Assert.Contains("kind: armor", exported.Yaml);
            Assert.Contains("wearable: true", exported.Yaml);
            Assert.Contains("slots: [\"torso armor\"]", exported.Yaml);
            Assert.Equal(1, exported.Yaml.Split("weight:").Length - 1);   // the rock has no keys

            var again = new FakeStore();
            Assert.True(new AreaImporter(again).Import(exported.Yaml).Success);
            Assert.Equal(Reward(store), Reward(again));
            Assert.Equal(store.Docs["t.study"]["search"], again.Docs["t.study"]["search"]);
            Assert.Equal(exported.Yaml, new AreaExporter(again).ExportArea("t").Yaml);
        }
    }
}
