using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.Fighting;
using MUD.Core.ItemTemplates;
using Xunit;

namespace MUD.Tests
{
    public class ArmorTemplateTests
    {
        private static List<ItemTemplate> Shipped()
        {
            return BsonDocument.Parse(ArmorTemplateSeeder.ReadEmbedded())["itemTemplates"].AsBsonArray
                .Select(e => BsonSerializer.Deserialize<ItemTemplate>(e.AsBsonDocument)).ToList();
        }

        [Fact]
        public void TheShippedTemplates_AreArmorOrShield_PassTheRules_AndCarryNoValue()
        {
            var all = Shipped();
            Assert.Equal(14, all.Count);
            Assert.Equal(14, all.Select(t => t.Id).Distinct().Count());
            foreach (ItemTemplate t in all)
            {
                Assert.Equal("default", t.Area);
                Assert.Null(ItemTemplateRules.CheckId(t.Id, t.Area));
                Assert.Equal(t.Id, "default." + t.Short.Replace(' ', '_'));
                Assert.Null(ItemTemplateRules.CheckKind(t.Kind));
                Assert.Null(ItemTemplateRules.CheckProperties(t.Properties));
                Assert.InRange((int)t.Weight, 1, 1600);
                Assert.False(BsonDocument.Parse(ArmorTemplateSeeder.ReadEmbedded())["itemTemplates"].AsBsonArray.Any(e => e.AsBsonDocument.Contains("value")));
            }
            Assert.Equal(11, all.Count(t => t.Kind == "armor"));
            Assert.Equal(new[] { 80, 100, 120 }, all.Where(t => t.Kind == "shield").Select(t => t.Scaling));
        }

        [Fact]
        public void EveryArmorCoversRealBodyParts_AndTogetherTheyCoverAllEight()
        {
            var armor = Shipped().Where(t => t.Kind == "armor").ToList();
            Assert.All(armor, t => { Assert.True(t.Wearable); Assert.NotEmpty(t.Slots); Assert.NotEmpty(t.Covers); Assert.InRange(t.Armor, 1, 95); Assert.All(t.Covers, c => Assert.NotNull(BodyPart.Named(c))); });
            Assert.Equal(BodyPart.All.Select(p => p.Name).OrderBy(n => n), armor.SelectMany(t => t.Covers).Distinct().OrderBy(n => n));
        }

        [Fact]
        public void Seeder_CreatesAllOnce_NotAgain_AndNotADeletedOne()
        {
            var store = new FakeItemTemplateRepository();
            var marker = new WeaponTemplateTests.MarkerStore();
            var log = new List<string>();

            Assert.Equal(14, ArmorTemplateSeeder.Run(store, marker, ArmorTemplateSeeder.ReadEmbedded(), log.Add));
            Assert.Equal(14, store.Items.Count);
            Assert.Equal(14, log.Count);

            store.Delete("default.leather_cap");
            Assert.Equal(0, ArmorTemplateSeeder.Run(store, marker, ArmorTemplateSeeder.ReadEmbedded(), log.Add));
            Assert.Equal(13, store.Items.Count);
            Assert.False(store.Items.ContainsKey("default.leather_cap"));
        }

        [Fact]
        public void Seeder_DoesNotOverwriteAnExistingTemplate_AndKeepsItsOwnMarkerApartFromTheWeapons()
        {
            var store = new FakeItemTemplateRepository();
            store.Items["default.chain_coif"] = new ItemTemplate { Id = "default.chain_coif", Area = "default", Short = "my coif", Long = "Made on the website." };
            var marker = new WeaponTemplateTests.MarkerStore();

            Assert.Equal(13, ArmorTemplateSeeder.Run(store, marker, ArmorTemplateSeeder.ReadEmbedded(), null));
            Assert.Equal("my coif", store.Items["default.chain_coif"].Short);
            Assert.Equal(16, WeaponTemplateSeeder.Run(store, marker, WeaponTemplateSeeder.ReadEmbedded(), null));
            Assert.True(marker.Documents.ContainsKey("armor_templates") && marker.Documents.ContainsKey("weapon_templates"));
        }
    }
}
