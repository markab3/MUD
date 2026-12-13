using System.Collections.Generic;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.GameObjects;
using MUD.Core.Mastery;
using Xunit;

namespace MUD.Tests
{
    // Mastery (specs/SKILLS.md section 4): keys, score rules, the active count and the stored shape. No Mongo.
    public class MasteryTests
    {
        [Theory]
        [InlineData("pick-pocket", true)]
        [InlineData("fireball", true)]
        [InlineData("a", true)]
        [InlineData("a1-b2-c3", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("Fireball", false)]
        [InlineData("pick pocket", false)]
        [InlineData("-a", false)]
        [InlineData("a-", false)]
        [InlineData("a--b", false)]
        [InlineData("a_b", false)]
        public void KeyForm(string key, bool valid)
        {
            Assert.Equal(valid, MasteryKey.IsValid(key));
        }

        [Fact]
        public void KeyLengthEdges()
        {
            Assert.True(MasteryKey.IsValid(new string('a', 40)));
            Assert.False(MasteryKey.IsValid(new string('a', 41)));
        }

        [Fact]
        public void AMasteryNeverGivenReadsZero_AndIsNotMastered()
        {
            var scores = new MasteryScores();
            Assert.Equal(0, scores.Get("fireball"));
            Assert.Equal(0, scores.Get(null));
            Assert.False(scores.IsMastered("fireball"));
            Assert.True(scores.IsEmpty);
            Assert.Equal(0, scores.ActiveCount);
        }

        [Fact]
        public void SetClampsAtZeroAndAtOneThousand()
        {
            var scores = new MasteryScores();
            Assert.True(scores.Set("fireball", -1));
            Assert.Equal(0, scores.Get("fireball"));
            scores.Set("fireball", 0);
            Assert.Equal(0, scores.Get("fireball"));
            scores.Set("fireball", 999);
            Assert.Equal(999, scores.Get("fireball"));
            scores.Set("fireball", 1000);
            Assert.Equal(1000, scores.Get("fireball"));
            scores.Set("fireball", 1001);
            Assert.Equal(1000, scores.Get("fireball"));
            scores.Set("fireball", long.MaxValue);
            Assert.Equal(1000, scores.Get("fireball"));
            scores.Set("fireball", long.MinValue);
            Assert.Equal(0, scores.Get("fireball"));
        }

        [Fact]
        public void AddClampsAtBothEdgesWithoutOverflow()
        {
            var scores = new MasteryScores();
            scores.Add("lock-pick", 40);
            scores.Add("lock-pick", 2);
            Assert.Equal(42, scores.Get("lock-pick"));
            scores.Add("lock-pick", -100);
            Assert.Equal(0, scores.Get("lock-pick"));
            scores.Set("lock-pick", 995);
            scores.Add("lock-pick", 10);
            Assert.Equal(1000, scores.Get("lock-pick"));
            scores.Add("lock-pick", long.MaxValue);
            Assert.Equal(1000, scores.Get("lock-pick"));
            scores.Add("lock-pick", long.MinValue);
            Assert.Equal(0, scores.Get("lock-pick"));
        }

        [Fact]
        public void AnInvalidKeyIsRefusedAndNothingChanges()
        {
            var scores = new MasteryScores();
            Assert.False(scores.Set("Fire Ball", 50));
            Assert.False(scores.Add("", 50));
            Assert.False(scores.Set(null, 50));
            Assert.True(scores.IsEmpty);
        }

        [Fact]
        public void MasteredIsExactlyOneThousand()
        {
            var scores = new MasteryScores();
            scores.Set("pick-pocket", 999);
            Assert.False(scores.IsMastered("pick-pocket"));
            scores.Add("pick-pocket", 1);
            Assert.True(scores.IsMastered("pick-pocket"));
        }

        [Fact]
        public void ActiveCountIsKeysAboveZeroAndBelowOneThousand()
        {
            var scores = new MasteryScores();
            scores.Set("a", 0);       // stored but not started
            scores.Set("b", 1);       // started
            scores.Set("c", 500);
            scores.Set("d", 999);
            scores.Set("e", 1000);    // mastered: drops out
            scores.Set("f", 1000);
            Assert.Equal(3, scores.ActiveCount);
            scores.Add("d", 1);
            Assert.Equal(2, scores.ActiveCount);
            scores.Set("e", 400);     // a mastery set back below 1000 counts again
            Assert.Equal(3, scores.ActiveCount);
        }

        [Fact]
        public void FromStoredClampsAndIgnoresInvalidKeys_NullIsEmpty()
        {
            var scores = MasteryScores.FromStored(new Dictionary<string, int> { { "a", -3 }, { "b", 5000 }, { "c", 9 }, { "Bad Key", 50 } });
            Assert.Equal(0, scores.Get("a"));
            Assert.Equal(1000, scores.Get("b"));
            Assert.Equal(9, scores.Get("c"));
            Assert.Equal(3, scores.ToStored().Count);
            Assert.True(MasteryScores.FromStored(null).IsEmpty);
        }

        // Golden document: the stored shape of specs/SKILLS.md 4.2, an int32 per mastery key in a document named "mastery".
        [Fact]
        public void LivingDocument_ReadsAndWritesTheGoldenShape()
        {
            var mastery = new BsonDocument { { "pick-pocket", 1000 }, { "lock-pick", 140 } };
            var golden = new BsonDocument { { "_id", "n1" }, { "mastery", mastery } };

            var npc = BsonSerializer.Deserialize<NPC>(golden);
            Assert.Equal(1000, npc.Mastery.Get("pick-pocket"));
            Assert.Equal(140, npc.Mastery.Get("lock-pick"));
            Assert.Equal(0, npc.Mastery.Get("fireball"));
            Assert.Equal(1, npc.Mastery.ActiveCount);

            BsonDocument written = npc.ToBsonDocument();
            Assert.Equal(mastery, written["mastery"].AsBsonDocument);
            foreach (BsonElement e in mastery) { Assert.Equal(BsonType.Int32, written["mastery"][e.Name].BsonType); }
        }

        [Fact]
        public void LivingWithNoMasteryGivenStoresNothing_AndADocumentWithoutTheFieldOrWithNullLoadsEmpty()
        {
            Assert.False(new NPC(null) { Id = "n1" }.ToBsonDocument().Contains("mastery"));
            Assert.False(new Player(null, null, null) { Id = "p1", PlayerName = "Ann" }.ToBsonDocument().Contains("mastery"));

            var without = BsonSerializer.Deserialize<NPC>(new BsonDocument { { "_id", "n1" } });
            Assert.True(without.Mastery.IsEmpty);
            var stored = BsonSerializer.Deserialize<Player>(new BsonDocument { { "_id", "p1" }, { "PlayerName", "Ann" }, { "mastery", BsonNull.Value } });
            Assert.True(stored.Mastery.IsEmpty);
            Assert.Equal(0, stored.Mastery.Get("fireball"));
        }

        [Fact]
        public void PlayerRoundTripKeepsTheScores()
        {
            var player = new Player(null, null, null) { Id = "p1", PlayerName = "Ann" };
            player.Mastery.Set("pick-pocket", 1000);
            player.Mastery.Set("lock-pick", 250);
            player.Mastery.Set("fireball", 0);
            var back = BsonSerializer.Deserialize<Player>(player.ToBsonDocument());
            Assert.Equal(1000, back.Mastery.Get("pick-pocket"));
            Assert.Equal(250, back.Mastery.Get("lock-pick"));
            Assert.Equal(3, back.Mastery.ToStored().Count);
            Assert.Equal(1, back.Mastery.ActiveCount);
        }

        [Fact]
        public void NpcRoundTripKeepsTheScores()
        {
            var npc = new NPC(null) { Id = "n1" };
            npc.Mastery.Set("backstab", 77);
            npc.Mastery.Set("fireball", 5000);
            var back = BsonSerializer.Deserialize<NPC>(npc.ToBsonDocument());
            Assert.Equal(77, back.Mastery.Get("backstab"));
            Assert.Equal(1000, back.Mastery.Get("fireball"));
            Assert.True(back.Mastery.IsMastered("fireball"));
        }

        [Fact]
        public void MasteryAndSkillsAreSeparateDocuments()
        {
            var npc = new NPC(null) { Id = "n1" };
            npc.Mastery.Set("fireball", 10);
            Assert.False(npc.ToBsonDocument().Contains("skills"));
            Assert.True(npc.Skills.IsEmpty);
        }
    }
}
