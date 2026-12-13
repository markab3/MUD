using System.Collections.Generic;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.GameObjects;
using MUD.Core.Knowledge;
using Xunit;

namespace MUD.Tests
{
    // Knowledge (specs/SKILLS.md section 5): the item rules, totals and the stored shape on the player. No Mongo.
    public class KnowledgeTests
    {
        private const string GuidA = "3f2a9c1e5b7d4a0e8c6f1d2b9a4e7c30";
        private const string GuidB = "b81d0e47c2a94f3a95e6d7c1f0a2b3c4";
        private const string GuidC = "00000000000000000000000000000001";

        private static KeyValuePair<string, long> Pair(string tag, long amount) { return new KeyValuePair<string, long>(tag, amount); }

        [Fact]
        public void AddOnce_IsAdded_AndCounted()
        {
            var list = new KnowledgeList();
            Assert.True(list.IsEmpty);
            KnowledgeResult result = list.Add(GuidA, new[] { Pair("alchemy", 10) });
            Assert.True(result.Added);
            Assert.Equal(KnowledgeOutcome.Added, result.Outcome);
            Assert.Equal(string.Empty, result.Refusal);
            Assert.Equal(1, list.Count);
            Assert.True(list.Contains(GuidA));
            Assert.Equal(10, list.Total("alchemy"));
        }

        [Fact]
        public void AddTwice_IsRefused_AndChangesNothing_EvenWithOtherTagsAndAmounts()
        {
            var list = new KnowledgeList();
            list.Add(GuidA, new[] { Pair("alchemy", 10) });
            KnowledgeResult again = list.Add(GuidA, new[] { Pair("alchemy", 99), Pair("herbs", 3) });
            Assert.False(again.Added);
            Assert.Equal(KnowledgeOutcome.GuidAlreadyAdded, again.Outcome);
            Assert.Equal("That knowledge was already added.", again.Refusal);
            Assert.Equal(1, list.Count);
            Assert.Equal(10, list.Total("alchemy"));
            Assert.Equal(0, list.Total("herbs"));
            Assert.Equal(10, list.ToStored()[0].Tags["alchemy"]);
            Assert.Single(list.ToStored()[0].Tags);
        }

        [Fact]
        public void TotalsSumAcrossItemsPerTag()
        {
            var list = new KnowledgeList();
            list.Add(GuidA, new[] { Pair("alchemy", 10) });
            list.Add(GuidB, new[] { Pair("alchemy", 5), Pair("herbs", 12) });
            list.Add(GuidC, new[] { Pair("herbs", 1) });
            Assert.Equal(15, list.Total("alchemy"));
            Assert.Equal(13, list.Total("herbs"));
            Assert.Equal(0, list.Total("metallurgy"));
            Assert.Equal(0, list.Total(null));
        }

        [Fact]
        public void TotalIsSixtyFourBit()
        {
            var list = new KnowledgeList();
            list.Add(GuidA, new[] { Pair("alchemy", int.MaxValue) });
            list.Add(GuidB, new[] { Pair("alchemy", int.MaxValue) });
            Assert.Equal(2L * int.MaxValue, list.Total("alchemy"));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-5)]
        [InlineData((long)int.MaxValue + 1)]
        public void AnAmountOutOfRangeIsRefused_NotClamped(long amount)
        {
            var list = new KnowledgeList();
            KnowledgeResult result = list.Add(GuidA, new[] { Pair("alchemy", amount) });
            Assert.Equal(KnowledgeOutcome.AmountInvalid, result.Outcome);
            Assert.Equal("A knowledge amount is a whole number from 1 to 2147483647.", result.Refusal);
            Assert.True(list.IsEmpty);
        }

        [Fact]
        public void AmountEdgesAreAccepted()
        {
            var list = new KnowledgeList();
            Assert.True(list.Add(GuidA, new[] { Pair("a", 1), Pair("b", int.MaxValue) }).Added);
        }

        [Theory]
        [InlineData("Alchemy")]
        [InlineData("al chemy")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("-a")]
        [InlineData("a--b")]
        public void AnInvalidTagIsRefused(string tag)
        {
            var list = new KnowledgeList();
            KnowledgeResult result = list.Add(GuidA, new[] { Pair("herbs", 1), Pair(tag, 1) });
            Assert.Equal(KnowledgeOutcome.TagInvalid, result.Outcome);
            Assert.Equal("A knowledge tag is 1 to 40 lowercase letters or digits, with single hyphens between them.", result.Refusal);
            Assert.True(list.IsEmpty);
        }

        [Fact]
        public void TagLengthEdges()
        {
            Assert.True(new KnowledgeList().Add(GuidA, new[] { Pair(new string('a', 40), 1) }).Added);
            Assert.Equal(KnowledgeOutcome.TagInvalid, new KnowledgeList().Add(GuidA, new[] { Pair(new string('a', 41), 1) }).Outcome);
        }

        [Fact]
        public void TheSameTagTwiceInOneItemIsRefused()
        {
            var list = new KnowledgeList();
            KnowledgeResult result = list.Add(GuidA, new[] { Pair("alchemy", 1), Pair("alchemy", 2) });
            Assert.Equal(KnowledgeOutcome.TagRepeated, result.Outcome);
            Assert.Equal("A knowledge item may carry each tag only once.", result.Refusal);
            Assert.True(list.IsEmpty);
        }

        [Fact]
        public void NoPairsIsRefused()
        {
            var list = new KnowledgeList();
            Assert.Equal(KnowledgeOutcome.NoTags, list.Add(GuidA, new KeyValuePair<string, long>[0]).Outcome);
            Assert.Equal(KnowledgeOutcome.NoTags, list.Add(GuidA, null).Outcome);
            Assert.Equal("A knowledge item needs at least one tag and amount.", list.Add(GuidA, null).Refusal);
            Assert.True(list.IsEmpty);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("3F2A9C1E5B7D4A0E8C6F1D2B9A4E7C30")]
        [InlineData("3f2a9c1e-5b7d-4a0e-8c6f-1d2b9a4e7c30")]
        [InlineData("3f2a9c1e5b7d4a0e8c6f1d2b9a4e7c3")]
        [InlineData("3f2a9c1e5b7d4a0e8c6f1d2b9a4e7c300")]
        [InlineData("zf2a9c1e5b7d4a0e8c6f1d2b9a4e7c30")]
        public void AGuidThatIsNotThirtyTwoLowercaseHexDigitsIsRefused(string guid)
        {
            var list = new KnowledgeList();
            KnowledgeResult result = list.Add(guid, new[] { Pair("alchemy", 1) });
            Assert.Equal(KnowledgeOutcome.GuidInvalid, result.Outcome);
            Assert.Equal("A knowledge guid is 32 lowercase hexadecimal digits.", result.Refusal);
            Assert.True(list.IsEmpty);
            Assert.False(list.Contains(guid));
        }

        // Golden document: the stored shape of specs/SKILLS.md 5.2.
        [Fact]
        public void PlayerDocument_ReadsAndWritesTheGoldenShape()
        {
            var golden = new BsonDocument
            {
                { "_id", "p1" }, { "PlayerName", "Brand" },
                { "knowledge", new BsonArray
                    {
                        new BsonDocument { { "guid", GuidA }, { "tags", new BsonDocument { { "alchemy", 10 } } } },
                        new BsonDocument { { "guid", GuidB }, { "tags", new BsonDocument { { "alchemy", 5 }, { "herbs", 12 } } } }
                    } }
            };

            var player = BsonSerializer.Deserialize<Player>(golden);
            Assert.Equal(2, player.Knowledge.Count);
            Assert.Equal(15, player.Knowledge.Total("alchemy"));
            Assert.Equal(12, player.Knowledge.Total("herbs"));
            Assert.False(player.Knowledge.Add(GuidA, new[] { Pair("alchemy", 1) }).Added);

            BsonDocument written = player.ToBsonDocument();
            Assert.Equal(golden["knowledge"], written["knowledge"]);
            Assert.Equal(BsonType.Int32, written["knowledge"][1]["tags"]["herbs"].BsonType);
            Assert.Equal(BsonType.String, written["knowledge"][0]["guid"].BsonType);
        }

        [Fact]
        public void PlayerWithNoKnowledgeStoresNothing_AndADocumentWithoutTheFieldOrWithNullLoadsEmpty()
        {
            Assert.False(new Player(null, null, null) { Id = "p1", PlayerName = "Ann" }.ToBsonDocument().Contains("knowledge"));

            var without = BsonSerializer.Deserialize<Player>(new BsonDocument { { "_id", "p1" }, { "PlayerName", "Ann" } });
            Assert.True(without.Knowledge.IsEmpty);
            var stored = BsonSerializer.Deserialize<Player>(new BsonDocument { { "_id", "p1" }, { "PlayerName", "Ann" }, { "knowledge", BsonNull.Value } });
            Assert.True(stored.Knowledge.IsEmpty);
            Assert.Equal(0, stored.Knowledge.Total("alchemy"));
        }

        [Fact]
        public void AnNpcDocumentCarryingKnowledgeIgnoresIt()
        {
            var document = new BsonDocument { { "_id", "n1" }, { "knowledge", new BsonArray() } };
            var npc = BsonSerializer.Deserialize<NPC>(document);
            Assert.False(npc.ToBsonDocument().Contains("knowledge"));
        }

        [Fact]
        public void PlayerRoundTripKeepsTheItemsInOrder()
        {
            var player = new Player(null, null, null) { Id = "p1", PlayerName = "Ann" };
            player.Knowledge.Add(GuidB, new[] { Pair("alchemy", 5), Pair("herbs", 12) });
            player.Knowledge.Add(GuidA, new[] { Pair("alchemy", 10) });

            var back = BsonSerializer.Deserialize<Player>(player.ToBsonDocument());
            List<KnowledgeItem> items = back.Knowledge.ToStored();
            Assert.Equal(2, items.Count);
            Assert.Equal(GuidB, items[0].Guid);
            Assert.Equal(GuidA, items[1].Guid);
            Assert.Equal(15, back.Knowledge.Total("alchemy"));
            Assert.Equal(12, back.Knowledge.Total("herbs"));
            Assert.False(back.Knowledge.Add(GuidB, new[] { Pair("alchemy", 1) }).Added);
        }

        [Fact]
        public void AStoredItemThatBreaksTheRulesOrRepeatsAGuidIsIgnoredAtLoad()
        {
            var document = new BsonDocument
            {
                { "_id", "p1" },
                { "knowledge", new BsonArray
                    {
                        new BsonDocument { { "guid", GuidA }, { "tags", new BsonDocument { { "alchemy", 10 } } } },
                        new BsonDocument { { "guid", GuidA }, { "tags", new BsonDocument { { "alchemy", 99 } } } },
                        new BsonDocument { { "guid", "bad" }, { "tags", new BsonDocument { { "alchemy", 1 } } } },
                        new BsonDocument { { "guid", GuidB }, { "tags", new BsonDocument { { "alchemy", 0 } } } }
                    } }
            };
            var player = BsonSerializer.Deserialize<Player>(document);
            Assert.Equal(1, player.Knowledge.Count);
            Assert.Equal(10, player.Knowledge.Total("alchemy"));
        }

        // The save goes through Player.SavedFields: a field-level $set of every field except _id, so the knowledge list is in it.
        [Fact]
        public void SaveWritesKnowledgeByFieldLevelSet_AndALoadReadsItBack()
        {
            var repo = new SyncPlayerRepo();
            var player = new Player(null, null, repo) { Id = "p1", PlayerName = "Ann", NameKey = "ann", Password = "x" };
            repo.Insert(player);
            Assert.False(repo.Stored["p1"].Contains("knowledge"));

            player.Knowledge.Add(GuidA, new[] { Pair("alchemy", 10) });
            player.Knowledge.Add(GuidB, new[] { Pair("alchemy", 5), Pair("herbs", 12) });
            Assert.True(player.Save(true));

            Assert.Equal(0, repo.Replaces);
            Assert.Single(repo.FieldWrites);
            Assert.True(repo.FieldWrites[0].Contains("knowledge"));
            Assert.False(repo.FieldWrites[0].Contains("_id"));
            Assert.Equal(2, repo.Stored["p1"]["knowledge"].AsBsonArray.Count);

            var loaded = BsonSerializer.Deserialize<Player>(repo.Stored["p1"]);
            Assert.Equal(15, loaded.Knowledge.Total("alchemy"));
            Assert.Equal(12, loaded.Knowledge.Total("herbs"));
            Assert.False(loaded.Knowledge.Add(GuidA, new[] { Pair("alchemy", 1) }).Added);
        }

        [Fact]
        public void KnowledgeAndMasteryAndSkillsAreSeparate()
        {
            var player = new Player(null, null, null) { Id = "p1", PlayerName = "Ann" };
            player.Knowledge.Add(GuidA, new[] { Pair("alchemy", 10) });
            Assert.False(player.ToBsonDocument().Contains("mastery"));
            Assert.False(player.ToBsonDocument().Contains("skills"));
            Assert.True(player.Mastery.IsEmpty);
            Assert.True(player.Skills.IsEmpty);
        }
    }
}
