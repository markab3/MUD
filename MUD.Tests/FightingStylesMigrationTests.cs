using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories;
using Xunit;

namespace MUD.Tests
{
    /// <summary>The one-time step that moves stored size skills to the fighting styles and a weapon's handling to hands plus polearm (FightingStylesMigration). No Mongo.</summary>
    [Collection("World construction")]
    public class FightingStylesMigrationTests
    {
        private sealed class Stores
        {
            public SyncPlayerRepo Players = new SyncPlayerRepo();
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public FakeItemTemplateRepository Templates = new FakeItemTemplateRepository();
            public List<string> Log = new List<string>();

            public FightingStylesMigration Run()
            {
                var migration = new FightingStylesMigration(Players, Rooms, Templates, Log.Add);
                migration.Run();
                return migration;
            }
        }

        // The shape of the live player: every old skill stored, an int32 each.
        private static BsonDocument LivePlayer(string id, int small, int oneHanded, int twoHanded, int polearm)
        {
            return new BsonDocument
            {
                { "_id", id }, { "PlayerName", id },
                { "skills", new BsonDocument { { "piercing", 0 }, { "slashing", 0 }, { "cleaving", 0 }, { "blunt", 50 }, { "small", small }, { "one-handed", oneHanded }, { "two-handed", twoHanded }, { "polearm", polearm }, { "dodging", 80 }, { "parrying", 0 }, { "shields", 0 } } },
            };
        }

        private static BsonDocument Weapon(string handling, int hands)
        {
            return new BsonDocument
            {
                { "_t", new BsonArray { "Entity", "GameObject", "InventoryItem", "Weapon" } }, { "_id", "w" + handling }, { "ShortDescription", "a " + handling }, { "hands", hands },
                { "handling", handling }, { "damage", "slashing" },
            };
        }

        [Fact]
        public void SmallAndOneHandedBecomeSingleWeaponTheHigherOfTheTwo_TwoHandedAndPolearmStay_OldKeysAreDropped()
        {
            var s = new Stores();
            s.Players.Stored["maurlorn"] = LivePlayer("maurlorn", 30, 70, 5, 9);
            s.Players.Stored["lowsmall"] = LivePlayer("lowsmall", 70, 30, 0, 0);

            FightingStylesMigration migration = s.Run();

            BsonDocument skills = s.Players.Stored["maurlorn"]["skills"].AsBsonDocument;
            Assert.Equal(70, skills["single-weapon"].AsInt32);
            Assert.Equal(5, skills["two-handed"].AsInt32);
            Assert.Equal(9, skills["polearm"].AsInt32);
            Assert.False(skills.Contains("small")); Assert.False(skills.Contains("one-handed"));
            Assert.Equal(70, s.Players.Stored["lowsmall"]["skills"]["single-weapon"].AsInt32);
            Assert.Equal(50, skills["blunt"].AsInt32);
            Assert.Equal(80, skills["dodging"].AsInt32);
            Assert.Equal(2, migration.PlayersWithSkills);
        }

        [Fact]
        public void OnlyOneOldKeyStoredStillMoves_AndAZeroMovesAsAZero()
        {
            var s = new Stores();
            s.Players.Stored["a"] = new BsonDocument { { "_id", "a" }, { "skills", new BsonDocument { { "one-handed", 340 } } } };
            s.Players.Stored["b"] = new BsonDocument { { "_id", "b" }, { "skills", new BsonDocument { { "small", 0 } } } };
            s.Run();
            Assert.Equal(new BsonDocument("single-weapon", 340), s.Players.Stored["a"]["skills"]);
            Assert.Equal(new BsonDocument("single-weapon", 0), s.Players.Stored["b"]["skills"]);
        }

        [Fact]
        public void APlayerWithNoSkillsOrOnlyNewKeysIsNotWritten()
        {
            var s = new Stores();
            s.Players.Stored["a"] = new BsonDocument { { "_id", "a" }, { "PlayerName", "a" } };
            s.Players.Stored["b"] = new BsonDocument { { "_id", "b" }, { "skills", new BsonDocument { { "single-weapon", 12 }, { "blunt", 3 } } } };
            BsonDocument before = s.Players.Stored["b"].DeepClone().AsBsonDocument;
            FightingStylesMigration migration = s.Run();
            Assert.Equal(0, migration.PlayersWithSkills);
            Assert.Equal(before, s.Players.Stored["b"]);
            Assert.Empty(s.Log);
        }

        [Fact]
        public void AnAlreadyStoredSingleWeaponLevelCountsInTheHigherOf()
        {
            var s = new Stores();
            s.Players.Stored["a"] = new BsonDocument { { "_id", "a" }, { "skills", new BsonDocument { { "single-weapon", 90 }, { "small", 10 } } } };
            s.Run();
            Assert.Equal(90, s.Players.Stored["a"]["skills"]["single-weapon"].AsInt32);
        }

        [Fact]
        public void StoredWeaponsOnPlayersAndInRoomsGetHandsAndPolearmFromHandling_AndLoseHandling()
        {
            var s = new Stores();
            var held = new BsonArray { new BsonDocument { { "Grip", "Both" }, { "Item", Weapon("polearm", 2) } } };
            s.Players.Stored["p"] = new BsonDocument
            {
                { "_id", "p" },
                { "Inventory", new BsonArray { Weapon("small", 1), Weapon("one-handed", 1), Weapon("two-handed", 1) } },
                { "WornItems", new BsonArray() }, { "HeldItems", held },
            };
            s.Rooms.Stored["r"] = new BsonDocument { { "_id", "r" }, { "Items", new BsonArray { Weapon("two-handed", 2) } } };

            FightingStylesMigration migration = s.Run();

            BsonArray carried = s.Players.Stored["p"]["Inventory"].AsBsonArray;
            Assert.Equal(new[] { 1, 1, 2 }, carried.Select(i => i["hands"].AsInt32).ToArray());
            Assert.All(carried, i => { Assert.False(i.AsBsonDocument.Contains("handling")); Assert.False(i.AsBsonDocument.Contains("polearm")); });
            BsonDocument pole = s.Players.Stored["p"]["HeldItems"][0]["Item"].AsBsonDocument;
            Assert.True(pole["polearm"].AsBoolean);
            Assert.Equal(2, pole["hands"].AsInt32);
            Assert.False(pole.Contains("handling"));
            Assert.Equal(2, s.Rooms.Stored["r"]["Items"][0]["hands"].AsInt32);
            Assert.False(s.Rooms.Stored["r"]["Items"][0].AsBsonDocument.Contains("handling"));
            Assert.Equal(5, migration.Weapons);
        }

        [Fact]
        public void ATemplateGetsHandsAndPolearmFromHandling_AndTheFieldIsNotWrittenBack()
        {
            var s = new Stores();
            foreach ((string id, string handling, int hands) in new[] { ("t.a", "small", 1), ("t.b", "one-handed", 1), ("t.c", "two-handed", 2), ("t.d", "polearm", 2) })
            {
                s.Templates.Items[id] = new ItemTemplate { Id = id, Area = "t", Short = id, Long = "l", Kind = "weapon", Hands = 2, LegacyHandling = handling, Damage = "blunt" };
                if (hands == 1) { s.Templates.Items[id].Hands = 0; }
            }
            FightingStylesMigration migration = s.Run();
            Assert.Equal(4, migration.Templates);
            Assert.Equal(new[] { (1, false), (1, false), (2, false), (2, true) }, new[] { "t.a", "t.b", "t.c", "t.d" }.Select(id => ((int)s.Templates.Items[id].Hands, s.Templates.Items[id].Polearm)).ToArray());
            Assert.All(s.Templates.Items.Values, t => { Assert.Null(t.LegacyHandling); Assert.False(t.ToDefinitionDocument().Contains("handling")); });
            Assert.Equal(true, s.Templates.Items["t.d"].ToDefinitionDocument()["polearm"].AsBoolean);
        }

        [Fact]
        public void ASecondRunFindsNothingAndWritesNothing()
        {
            var s = new Stores();
            s.Players.Stored["maurlorn"] = LivePlayer("maurlorn", 30, 70, 5, 9);
            s.Players.Stored["p"] = new BsonDocument { { "_id", "p" }, { "Inventory", new BsonArray { Weapon("polearm", 2) } }, { "WornItems", new BsonArray() }, { "HeldItems", new BsonArray() } };
            s.Templates.Items["t.a"] = new ItemTemplate { Id = "t.a", Area = "t", Short = "a", Long = "l", Kind = "weapon", LegacyHandling = "polearm" };
            s.Run();
            BsonDocument playerAfterFirst = s.Players.Stored["maurlorn"].DeepClone().AsBsonDocument;
            BsonDocument itemsAfterFirst = s.Players.Stored["p"].DeepClone().AsBsonDocument;
            s.Log.Clear();

            FightingStylesMigration second = s.Run();

            Assert.Equal((0, 0, 0), (second.PlayersWithSkills, second.Weapons, second.Templates));
            Assert.Equal(playerAfterFirst, s.Players.Stored["maurlorn"]);
            Assert.Equal(itemsAfterFirst, s.Players.Stored["p"]);
            Assert.Empty(s.Log);
        }
    }
}
