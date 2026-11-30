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
            Assert.Equal((0, 0, false), ((int)item.Weight, (int)item.Hands, item.Wearable));
            Assert.Empty(item.Slots);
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
            var item = new InventoryItem { ShortDescription = "a breastplate", Weight = 4000, Hands = 0, Wearable = true, Slots = { "torso armor", "arms armor" } };
            var doc = item.ToBsonDocument();
            Assert.Equal(4000, doc["weight"].AsInt32);
            Assert.False(doc.Contains("hands"));
            Assert.True(doc["wearable"].AsBoolean);
            Assert.Equal(new[] { "torso armor", "arms armor" }, doc["slots"].AsBsonArray.Select(v => v.AsString));

            var back = BsonSerializer.Deserialize<InventoryItem>(doc);
            Assert.Equal((4000, true), ((int)back.Weight, back.Wearable));
            Assert.Equal(new[] { "torso armor", "arms armor" }, back.Slots);
        }

        [Fact]
        public void AHeldItemStoresHands_AndSlotsAreNotStoredWhenNotWearable()
        {
            var doc = new InventoryItem { Hands = 2, Slots = { "feet" } }.ToBsonDocument();
            Assert.Equal(2, doc["hands"].AsInt32);
            Assert.False(doc.Contains("wearable"));
            Assert.False(doc.Contains("slots"));
        }

        [Fact]
        public void ATemplateStoresTheFieldsOnlyWhenNotDefault_AndRoundTrips()
        {
            Assert.False(new ItemTemplate { Id = "t.a", Area = "t" }.ToDefinitionDocument().Contains("weight"));
            var template = new ItemTemplate { Id = "t.a", Area = "t", Weight = 40, Hands = 1, Wearable = true, Slots = { "hands armor" } };
            var doc = template.ToDefinitionDocument();
            var back = BsonSerializer.Deserialize<ItemTemplate>(doc);
            Assert.Equal((40, 1, true), ((int)back.Weight, (int)back.Hands, back.Wearable));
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
            var template = new ItemTemplate { Id = "t.a", Area = "t", Short = "a helm", Weight = 300, Wearable = true, Slots = { "head" }, Version = 4 };
            var item = template.ToItem();
            Assert.Equal((300, true), ((int)item.Weight, item.Wearable));
            Assert.Equal(new[] { "head" }, item.Slots);
            template.Slots.Add("face");
            Assert.Equal(new[] { "head" }, item.Slots);
            Assert.Null(item.TemplateId);
        }

        [Fact]
        public void ToItemClearsSlotsOfANonWearableTemplate()
        {
            var item = new ItemTemplate { Id = "t.a", Area = "t", Slots = { "head" } }.ToItem();
            Assert.Empty(item.Slots);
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
            lib.Items["lib.plate"] = new ItemTemplate { Id = "lib.plate", Area = "lib", Short = "a steel breastplate", Long = "Steel.", Weight = 4000, Wearable = true, Slots = { "torso armor" }, Version = 2 };
            return lib;
        }

        [Fact]
        public void InlineRewardKeysAreImported()
        {
            var store = new FakeStore();
            var result = new AreaImporter(store).Import(Yaml("            short: a plate\n            long: Plate.\n            weight: 4000\n            wearable: true\n            slots: [torso armor, arms armor]\n"));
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
            Assert.False(Reward(off).Contains("wearable"));
            Assert.False(Reward(off).Contains("slots"));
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
        public void ExportThenImportIsStable_AndDefaultsAreOmitted()
        {
            var store = new FakeStore();
            var yaml = Yaml("            short: a plate\n            long: Plate.\n            weight: 4000\n            hands: 1\n            wearable: true\n            slots: [torso armor]\n")
                + "  - key: study\n    short: a study\n    long: A study.\n    properties:\n      - behavior: search\n        id: s2\n        params:\n          target: desk\n          refresh_ms: 1000\n          reward: {short: a rock, long: A rock.}\n";
            Assert.True(new AreaImporter(store).Import(yaml).Success);

            var exported = new AreaExporter(store).ExportArea("t");
            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Contains("weight: 4000", exported.Yaml);
            Assert.Contains("hands: 1", exported.Yaml);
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
