using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.Generation.Terrains;
using MUD.Core.ItemTemplates;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    public class WeaponTemplateTests
    {
        // The meta collection as the seeder uses it: raw documents by id.
        public class MarkerStore : MUD.Core.Repositories.Interfaces.ILibraryMetaRepository
        {
            public Dictionary<string, BsonDocument> Documents = new Dictionary<string, BsonDocument>();
            public BsonDocument GetRawDocument(string id) { return Documents.TryGetValue(id, out var d) ? d : null; }
            public void UpsertFields(string id, BsonDocument set, BsonDocument setOnInsert)
            {
                if (!Documents.TryGetValue(id, out var d)) { d = new BsonDocument("_id", id); Documents[id] = d; }
                d.Merge(set.DeepClone().AsBsonDocument, true);
            }

            public int? GetVersion() { throw new NotSupportedException(); }
            public void InitMeta(int version) { throw new NotSupportedException(); }
            public int BumpVersion() { throw new NotSupportedException(); }
            public void Insert(LibraryMeta model) { throw new NotSupportedException(); }
            public bool Update(LibraryMeta model) { throw new NotSupportedException(); }
            public bool Delete(LibraryMeta model) { throw new NotSupportedException(); }
            public LibraryMeta Get(string id) { throw new NotSupportedException(); }
            public IEnumerable<LibraryMeta> GetAll() { throw new NotSupportedException(); }
            public IEnumerable<LibraryMeta> Search(System.Linq.Expressions.Expression<Func<LibraryMeta, bool>> m) { throw new NotSupportedException(); }
            public bool UpdateFields(string id, BsonDocument set) { throw new NotSupportedException(); }
            public bool UpdateFields(string id, BsonDocument set, IEnumerable<string> unset) { throw new NotSupportedException(); }
            public List<string> GetIdsByField(string f, string v) { throw new NotSupportedException(); }
        }

        private static readonly string[] Damages = { "piercing", "slashing", "cleaving", "blunt" };

        private static List<ItemTemplate> Shipped()
        {
            return BsonDocument.Parse(WeaponTemplateSeeder.ReadEmbedded())["itemTemplates"].AsBsonArray
                .Select(e => BsonSerializer.Deserialize<ItemTemplate>(e.AsBsonDocument)).ToList();
        }

        private static string Shape(ItemTemplate t) { Assert.Equal("weapon", t.Kind); Assert.Null(t.Components); return t.Polearm ? "polearm" : t.Hands == 2 ? "two-handed" : "one-handed"; }
        private static string Damage(ItemTemplate t) { return t.Damage; }

        [Fact]
        public void TheSixteenTemplates_AreTwoOneHandedAndOneTwoHandedAndOnePolearmOfEachDamage()
        {
            var pairs = Shipped().Select(t => Shape(t) + "/" + Damage(t)).ToList();
            Assert.Equal(16, pairs.Count);
            foreach (string d in Damages) { Assert.Equal(2, pairs.Count(p => p == "one-handed/" + d)); Assert.Single(pairs, "two-handed/" + d); Assert.Single(pairs, "polearm/" + d); }
        }

        [Fact]
        public void EveryShippedTemplateMakesAWeaponWithItsPolearmFlagAndDamage()
        {
            foreach (ItemTemplate t in Shipped())
            {
                var weapon = Assert.IsType<MUD.Core.GameObjects.Weapon>(t.ToItem());
                Assert.Equal((t.Polearm, t.Damage), (weapon.Polearm, weapon.Damage));
                Assert.Equal(Rows[t.Damage].Bands.Length, weapon.WoundBands.Count);
                Assert.Equal((Rows[t.Damage].MissLine, Rows[t.Damage].Penetration), (weapon.MissLine, weapon.Penetration));
            }
        }

        // The starting values of specs/COMBAT.md R6, the same row for every template of a damage type.
        private static readonly Dictionary<string, (int MissLine, int Penetration, string[] Bands)> Rows = new Dictionary<string, (int, int, string[])>
        {
            { "blunt", (15, 15, new[] { "15-59 bruise", "60-89 contusion", "90-100 crushed_ribs" }) },
            { "slashing", (25, 10, new[] { "25-54 scratch", "55-84 gash", "85-97 nasty_slash", "98-100 savage_slash" }) },
            { "cleaving", (35, 25, new[] { "35-49 chip", "50-74 chop", "75-92 deep_chop", "93-100 cleave" }) },
            { "piercing", (40, 35, new[] { "55-69 puncture", "70-89 deep_stab", "90-100 impalement" }) },
        };

        [Fact]
        public void EveryShippedTemplateCarriesTheStartingRowOfItsDamageType()
        {
            foreach (ItemTemplate t in Shipped())
            {
                Assert.Equal(Rows[t.Damage].MissLine, t.MissLine);
                Assert.Equal(Rows[t.Damage].Penetration, t.Penetration);
                Assert.Equal(Rows[t.Damage].Bands, t.WoundBands.Select(b => b.Part + " " + b.From + "-" + b.To + " " + b.Wound).Select(x => x.Replace("any ", string.Empty)));
            }
        }

        [Fact]
        public void Templates_PassTheRules_AndIdsAndShortsAreUnique()
        {
            var all = Shipped();
            var wounds = BsonDocument.Parse(WoundTypeSeeder.ReadEmbedded())["woundTypes"].AsBsonArray.Select(w => w["_id"].AsString).ToList();
            foreach (ItemTemplate t in all)
            {
                Assert.Equal("default", t.Area);
                Assert.Null(ItemTemplateRules.CheckId(t.Id, t.Area));
                Assert.Null(ItemTemplateRules.CheckProperties(t.Properties));
                Assert.Null(t.Properties.Check());
                Assert.False(t.Wearable);
                Assert.Equal(t.Id, "default." + t.Short.Replace(' ', '_'));
                Assert.Equal(Shape(t) == "one-handed" ? 1 : 2, (int)t.Hands); Assert.Null(t.LegacyHandling);
                Assert.InRange((int)t.Weight, 1, 1600);
                Assert.All(t.WoundBands, b => { Assert.Equal("any", b.Part); Assert.Contains(b.Wound, wounds); });
                Assert.Equal(100, t.WoundBands[t.WoundBands.Count - 1].To);
                for (int i = 1; i < t.WoundBands.Count; i++) { Assert.Equal(t.WoundBands[i - 1].To + 1, t.WoundBands[i].From); }
            }
            Assert.Equal(16, all.Select(t => t.Id).Distinct().Count());
            Assert.Equal(16, all.Select(t => t.Short).Distinct().Count());
        }

        private static ItemTemplate Existing(string id, string shortText)
        {
            return new ItemTemplate { Id = id, Area = "default", Short = shortText, Long = "Made on the website." };
        }

        [Fact]
        public void Seeder_CreatesAllInAnEmptyLibrary_ThenNothingTheSecondTime()
        {
            var store = new FakeItemTemplateRepository();
            var marker = new MarkerStore();
            var log = new List<string>();

            Assert.Equal(16, WeaponTemplateSeeder.Run(store, marker, WeaponTemplateSeeder.ReadEmbedded(), log.Add));
            Assert.Equal(16, store.Items.Count);
            Assert.Equal(16, log.Count);
            Assert.All(store.Items.Values, t => Assert.Equal("startup", t.UpdatedBy));

            Assert.Equal(0, WeaponTemplateSeeder.Run(store, marker, WeaponTemplateSeeder.ReadEmbedded(), log.Add));
            Assert.Equal(16, log.Count);
        }

        [Fact]
        public void Seeder_DoesNotOverwriteAnEditedTemplate()
        {
            var store = new FakeItemTemplateRepository();
            var marker = new MarkerStore();
            WeaponTemplateSeeder.Run(store, marker, WeaponTemplateSeeder.ReadEmbedded(), null);
            store.Items["default.mace"].Short = "spiked mace";
            store.Items["default.mace"].Version = 2;

            WeaponTemplateSeeder.Run(store, marker, WeaponTemplateSeeder.ReadEmbedded(), null);

            Assert.Equal("spiked mace", store.Items["default.mace"].Short);
            Assert.Equal(2, store.Items["default.mace"].Version);
        }

        [Fact]
        public void Seeder_DoesNotOverwriteATemplateThatExistedBeforeTheFirstRun()
        {
            var store = new FakeItemTemplateRepository();
            store.Items["default.maul"] = Existing("default.maul", "my maul");

            Assert.Equal(15, WeaponTemplateSeeder.Run(store, new MarkerStore(), WeaponTemplateSeeder.ReadEmbedded(), null));

            Assert.Equal("my maul", store.Items["default.maul"].Short);
        }

        [Fact]
        public void Seeder_DoesNotBringBackADeletedTemplate()
        {
            var store = new FakeItemTemplateRepository();
            var marker = new MarkerStore();
            WeaponTemplateSeeder.Run(store, marker, WeaponTemplateSeeder.ReadEmbedded(), null);
            store.Delete("default.cosh");

            Assert.Equal(0, WeaponTemplateSeeder.Run(store, marker, WeaponTemplateSeeder.ReadEmbedded(), null));

            Assert.False(store.Items.ContainsKey("default.cosh"));
        }

        [Fact]
        public void Seeder_LeavesTheOtherDefaultTemplatesUntouched()
        {
            var store = new FakeItemTemplateRepository();
            var before = new[] { Existing("default.red_robe", "red robe"), Existing("default.quarterstaff", "quarterstaff"), Existing("default.bread", "loaf of bread") };
            foreach (ItemTemplate t in before) { store.Items[t.Id] = t; }

            WeaponTemplateSeeder.Run(store, new MarkerStore(), WeaponTemplateSeeder.ReadEmbedded(), null);

            Assert.Equal(19, store.Items.Count);
            foreach (ItemTemplate t in before) { Assert.Same(t, store.Items[t.Id]); Assert.Equal("Made on the website.", t.Long); Assert.Equal(1, t.Version); }
        }
    }
}
