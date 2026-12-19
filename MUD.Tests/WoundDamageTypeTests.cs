using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // The damage type of every wound type (specs/WOUNDS.md "Damage types"): the shipped file, the four tiers of each damage type, the peak
    // arithmetic of the serious and catastrophic wounds computed from the data with the library's real stacking rule, and the one-time backfill.
    [Collection("World construction")]
    public class WoundDamageTypeTests
    {
        // The tiers are checked BY ID: the stored shape has no tier field (the owner asked for none), so this table is the one place that says which
        // shipped wound is which tier. The numbers of each tier are then asserted from the data below, so a wrong row here fails.
        private static readonly Dictionary<string, string[]> Tiers = new Dictionary<string, string[]>
        {
            // damage type -> { very small, small, serious, catastrophic }
            { "piercing", new[] { "prick", "puncture", "deep_stab", "impalement" } },
            { "slashing", new[] { "scratch", "gash", "nasty_slash", "savage_slash" } },
            { "cleaving", new[] { "chip", "chop", "deep_chop", "cleave" } },
            { "blunt", new[] { "bruise", "contusion", "crushed_ribs", "pulverized" } },
            { "fire", new[] { "singe", "burn", "deep_burn", "immolation" } },
        };

        // Applied by another wound every heartbeat; never by a weapon, so not one of the four tiers.
        private static readonly string[] Secondaries = { "blood_loss", "internal_injury", "scorching" };

        private class Person : Living
        {
            public Person(World world) : base(world) { ShortDescription = "Ann"; Id = "living.Ann"; Race = "human"; }
            public override void ReceiveMessage(string message) { }
        }

        private static List<WoundType> Shipped()
        {
            return BsonDocument.Parse(WoundTypeSeeder.ReadEmbedded())["woundTypes"].AsBsonArray
                .Select(e => BsonSerializer.Deserialize<WoundType>(e.AsBsonDocument)).ToList();
        }

        private static FakeWoundTypeRepository SeededStore()
        {
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            return store;
        }

        // The peak of the combined health loss of one wound of the type, counted with the real wound clock (Living.AddWound, Living.AgeWounds and the
        // library): the sum of the health effects of the wounds on the living after the wound is added and after each heartbeat until none is left.
        // Living.Health is clamped at 0 (and at 0 the living dies), so the sum is taken from the wounds themselves.
        private static int PeakHealthLoss(FakeWoundTypeRepository store, string id)
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            world.WoundTypes = new WoundLibrary(store);
            var living = new Person(world);
            living.AddWound(store.Get(id));
            int peak = Loss(living, store);
            for (int beat = 0; beat < 1000 && living.Wounds.Count > 0; beat++)
            {
                living.AgeWounds();
                peak = Math.Max(peak, Loss(living, store));
            }
            return peak;
        }

        private static int Loss(Living living, FakeWoundTypeRepository store)
        {
            return -living.Wounds.Sum(w => (int)store.Get(w.Type).Health);
        }

        [Fact]
        public void EveryShippedType_HasAValidDamageType()
        {
            foreach (WoundType t in Shipped())
            {
                Assert.Matches("^[a-z0-9_]+$", t.DamageType);
                Assert.InRange(t.DamageType.Length, 1, 30);
                Assert.Matches("^[a-z0-9_]+$", t.Id);
            }
        }

        [Fact]
        public void TheExistingTypes_KeepTheirNumbersAndTexts_AndGetTheirDamageType()
        {
            var all = Shipped().ToDictionary(t => t.Id);
            Assert.Equal(new[] { "slashing", "slashing", "slashing", "bleeding" }, new[] { "scratch", "gash", "nasty_slash", "blood_loss" }.Select(i => all[i].DamageType));
            Assert.Equal((-10, 0, 15), ((int)all["scratch"].Health, (int)all["scratch"].Fatigue, all["scratch"].Duration));
            Assert.Equal((-100, -50, 45), ((int)all["gash"].Health, (int)all["gash"].Fatigue, all["gash"].Duration));
            Assert.Equal((-300, 0, 20, "blood_loss"), ((int)all["nasty_slash"].Health, (int)all["nasty_slash"].Fatigue, all["nasty_slash"].Duration, all["nasty_slash"].PerHeartbeat));
            Assert.Equal((-30, -40, 15), ((int)all["blood_loss"].Health, (int)all["blood_loss"].Fatigue, all["blood_loss"].Duration));
            Assert.Equal("You gash {target}.", all["gash"].Messages.InflictedActor);
        }

        [Fact]
        public void EveryDamageTypeOfTheFour_HasItsFourTiers_AndEachTierMatchesItsAim()
        {
            var all = Shipped().ToDictionary(t => t.Id);
            var store = SeededStore();
            Assert.Equal(new[] { "blunt", "cleaving", "fire", "piercing", "slashing" }, Tiers.Keys.OrderBy(k => k, StringComparer.Ordinal));
            foreach (var pair in Tiers)
            {
                Assert.Equal(4, pair.Value.Length);
                Assert.All(pair.Value, id => Assert.Equal(pair.Key, all[id].DamageType));
                WoundType small = all[pair.Value[1]], veryOrSmall = all[pair.Value[0]];

                Assert.InRange((int)veryOrSmall.Health, -20, -10);                 // very small
                Assert.True(veryOrSmall.Duration <= 15);                            // short
                Assert.InRange((int)small.Health, -120, -80);                       // small, a clear step up
                Assert.True(small.Fatigue < 0);                                     // with some fatigue
                Assert.True(small.Duration > veryOrSmall.Duration);                 // longer

                int serious = PeakHealthLoss(store, pair.Value[2]);                 // would probably kill if not treated
                int catastrophic = PeakHealthLoss(store, pair.Value[3]);            // kills quickly
                Assert.InRange(serious, 700, 1000);
                Assert.True(catastrophic > 1000, pair.Key + " catastrophic peak " + catastrophic);
                Assert.True(-all[pair.Value[3]].Health >= 800);                      // immediate loss near or above 800
            }
            // every shipped type of the four damage types is one of its four tiers, and the rest are the two secondaries
            var tiered = Tiers.Values.SelectMany(v => v).ToList();
            Assert.Equal(tiered.Concat(Secondaries).OrderBy(i => i, StringComparer.Ordinal), all.Keys.OrderBy(i => i, StringComparer.Ordinal));
            Assert.Equal("bleeding", all["blood_loss"].DamageType);
            Assert.Equal("blunt", all["internal_injury"].DamageType);
            Assert.Equal("fire", all["scorching"].DamageType);
        }

        [Fact]
        public void EveryPerHeartbeatTarget_Exists_IsNotItself_AndIsNotAWeaponWoundLoop()
        {
            var all = Shipped().ToDictionary(t => t.Id);
            var templates = BsonDocument.Parse(WeaponTemplateSeeder.ReadEmbedded())["itemTemplates"].AsBsonArray
                .Select(e => BsonSerializer.Deserialize<ItemTemplate>(e.AsBsonDocument)).ToList();
            var usedByWeapons = templates.SelectMany(t => t.WoundBands).Select(b => b.Wound).ToHashSet();
            foreach (WoundType t in all.Values.Where(t => t.PerHeartbeat != null))
            {
                Assert.True(all.ContainsKey(t.PerHeartbeat), t.Id + " names a missing wound " + t.PerHeartbeat);
                Assert.NotEqual(t.Id, t.PerHeartbeat);
                Assert.Null(all[t.PerHeartbeat].PerHeartbeat);                      // the secondary applies nothing itself: no chain, no loop
                Assert.Contains(t.PerHeartbeat, Secondaries);
                Assert.DoesNotContain(t.PerHeartbeat, usedByWeapons);               // a secondary is never inflicted by a weapon
            }
        }

        [Fact]
        public void ThePeaks_ComputedFromTheData_ByTheRealWoundClock_AreTheOnesTheSpecTableStates()
        {
            var store = SeededStore();
            // the arithmetic of specs/WOUNDS.md "Damage types": immediate loss + (the secondary's lifetime) x (the secondary's health), the parent
            // still lasting for the secondary's whole lifetime in each of these (duration - 1 >= the secondary's duration)
            var expected = new Dictionary<string, int>
            {
                { "nasty_slash", 300 + 15 * 30 }, { "deep_stab", 350 + 15 * 30 }, { "deep_chop", 400 + 15 * 30 }, { "crushed_ribs", 300 + 15 * 35 },
                { "deep_burn", 350 + 15 * 30 }, { "immolation", 850 + 15 * 30 }, { "savage_slash", 800 + 15 * 30 }, { "impalement", 850 + 15 * 30 }, { "cleave", 900 + 15 * 30 }, { "pulverized", 800 + 15 * 35 },
            };
            foreach (var pair in expected) { Assert.Equal(pair.Value, PeakHealthLoss(store, pair.Key)); }
            Assert.Equal(750, PeakHealthLoss(store, "nasty_slash"));
        }

        // ---- the backfill

        [Fact]
        public void Backfill_SetsOnlyTheDamageType_OfAStoredTypeWithNone_StampedStartup()
        {
            var store = new FakeWoundTypeRepository();
            store.Insert(new WoundType { Id = "gash", Name = "deep gash", Health = -999, Fatigue = -7, Duration = 3, Version = 4, Messages = new WoundMessages { Healed = "mine" } }, "Cora");
            var log = new List<string>();

            Assert.Equal(1, WoundDamageTypeBackfill.Run(store, WoundTypeSeeder.ReadEmbedded(), log.Add));

            WoundType g = store.Get("gash");
            Assert.Equal("slashing", g.DamageType);
            Assert.Equal(("deep gash", (short)-999, (short)-7, 3, 4, "mine"), (g.Name, g.Health, g.Fatigue, g.Duration, g.Version, g.Messages.Healed));
            Assert.Equal("startup", g.UpdatedBy);
            Assert.Single(log);
        }

        [Fact]
        public void Backfill_IsIdempotent_AndLeavesAnEditedDamageTypeAlone()
        {
            var store = new FakeWoundTypeRepository();
            store.Insert(new WoundType { Id = "scratch", Name = "scratch", Duration = 15 }, "old");
            store.Insert(new WoundType { Id = "gash", Name = "gash", Duration = 45, DamageType = "blunt" }, "Cora");

            Assert.Equal(1, WoundDamageTypeBackfill.Run(store, WoundTypeSeeder.ReadEmbedded(), null));
            Assert.Equal(0, WoundDamageTypeBackfill.Run(store, WoundTypeSeeder.ReadEmbedded(), null));

            Assert.Equal("slashing", store.Get("scratch").DamageType);
            Assert.Equal(("blunt", "Cora"), (store.Get("gash").DamageType, store.Get("gash").UpdatedBy));
        }

        [Fact]
        public void Backfill_GivesNothingToATypeNotInTheFile_AndLogsIt()
        {
            var store = new FakeWoundTypeRepository();
            store.Insert(new WoundType { Id = "my_own", Name = "my own", Duration = 5 }, "Cora");
            var log = new List<string>();

            Assert.Equal(0, WoundDamageTypeBackfill.Run(store, WoundTypeSeeder.ReadEmbedded(), log.Add));

            Assert.Equal((string.Empty, "Cora"), (store.Get("my_own").DamageType, store.Get("my_own").UpdatedBy));
            Assert.Contains("my_own", Assert.Single(log));
        }

        [Fact]
        public void Backfill_WithNoStoreOrNoFile_DoesNothing()
        {
            Assert.Equal(0, WoundDamageTypeBackfill.Run(null, WoundTypeSeeder.ReadEmbedded(), null));
            Assert.Equal(0, WoundDamageTypeBackfill.Run(new FakeWoundTypeRepository(), null, null));
        }

        [Fact]
        public void TheSeeder_InsertsTheNewTypes_NextToTheExistingRecords_AndBackfillAfterwardsFillsTheOldOnes()
        {
            var store = new FakeWoundTypeRepository();
            foreach (string id in new[] { "scratch", "gash", "nasty_slash", "blood_loss" }) { store.Insert(new WoundType { Id = id, Name = id, Duration = 1 }, "old"); }

            Assert.Equal(19, WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null));
            Assert.Equal(4, WoundDamageTypeBackfill.Run(store, WoundTypeSeeder.ReadEmbedded(), null));

            Assert.Equal(23, store.List().Count);
            Assert.All(store.List(), t => Assert.NotEqual(string.Empty, t.DamageType));
            Assert.Equal("bleeding", store.Get("blood_loss").DamageType);
        }
    }
}
