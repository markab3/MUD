using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.GameObjects;
using MUD.Core.Skills;
using Xunit;

namespace MUD.Tests
{
    // Skills (specs/SKILLS.md section 3): the eleven skills, the number rules, the bands and the stored shape. No Mongo.
    public class SkillsTests
    {
        [Fact]
        public void TheThirteenSkillsAreTheClosedList()
        {
            Assert.Equal(new[] { "piercing", "slashing", "cleaving", "blunt", "unarmed", "single-weapon", "dual-wielding", "weapon-and-shield", "two-handed", "polearm", "dodging", "parrying", "shields" }, Skill.All.Select(s => s.Key).ToArray());
            Assert.Equal(new[] { "Piercing", "Slashing", "Cleaving", "Blunt", "Unarmed", "Single weapon", "Dual wielding", "Weapon and Shield", "Two-handed", "Polearm", "Dodging", "Parrying", "Shields" }, Skill.All.Select(s => s.Name).ToArray());
        }

        [Theory]
        [InlineData("dodging", "Dodging")]
        [InlineData("parrying", "Parrying")]
        [InlineData("shields", "Shields")]
        public void TheDefensiveSkillsAreFoundByKeyAndDisplayName(string key, string name)
        {
            Skill skill = Skill.Find(key);
            Assert.NotNull(skill);
            Assert.Equal(key, skill.Key);
            Assert.Equal(name, skill.Name);
            Assert.Same(skill, Skill.Find(name));
            Assert.Same(skill, Skill.Find(" " + name.ToUpperInvariant() + " "));
        }

        [Fact]
        public void TheDefensiveSkillsComeAfterTheDamageSkillsAndTheSixStylesInOrder()
        {
            Assert.Equal(new[] { Skill.Dodging, Skill.Parrying, Skill.Shields }, Skill.All.Skip(10).ToArray());
        }

        [Theory]
        [InlineData("dodging")]
        [InlineData("parrying")]
        [InlineData("shields")]
        public void DefensiveSkillsHaveLevelsBandsAndClampingLikeTheOthers(string key)
        {
            Skill skill = Skill.Find(key);
            var levels = new SkillLevels();
            Assert.Equal(0, levels.Get(skill));
            Assert.Same(SkillBand.Beginner, levels.Band(skill));
            levels.Set(skill, -5);
            Assert.Equal(0, levels.Get(skill));
            levels.Set(skill, 300);
            Assert.Same(SkillBand.Expert, levels.Band(skill));
            levels.Set(skill, 600);
            Assert.Same(SkillBand.GreatMaster, levels.Band(skill));
            levels.Set(skill, 5000);
            Assert.Equal(5000, levels.Get(skill));
            levels.Set(skill, long.MaxValue);
            Assert.Equal(int.MaxValue, levels.Get(skill));
            levels.Set(skill, long.MinValue);
            Assert.Equal(0, levels.Get(skill));
            levels.Add(skill, -3);
            Assert.Equal(0, levels.Get(skill));
            levels.Add(skill, 7);
            Assert.Equal(7, levels.Get(skill));
            Assert.Equal(7, levels.ToStored()[key]);
            Assert.Single(levels.ToStored());
        }

        [Fact]
        public void AnOldStoredSizeSkillIsIgnoredAtLoad_AndTheRestLoad()
        {
            var old = new BsonDocument { { "_id", "n1" }, { "skills", new BsonDocument { { "piercing", 10 }, { "slashing", 20 }, { "cleaving", 30 }, { "blunt", 40 }, { "small", 50 }, { "one-handed", 60 }, { "two-handed", 70 }, { "polearm", 80 } } } };
            var npc = BsonSerializer.Deserialize<NPC>(old);
            Assert.Equal(80, npc.Skills.Get(Skill.Polearm));
            Assert.Equal(6, npc.Skills.ToStored().Count);
            Assert.Equal(0, npc.Skills.Get(Skill.Dodging));
            Assert.Equal(0, npc.Skills.Get(Skill.Parrying));
            Assert.Equal(0, npc.Skills.Get(Skill.Shields));
        }

        [Fact]
        public void PlayerRoundTripKeepsTheDefensiveLevels()
        {
            var player = new Player(null, null, null) { Id = "p1", PlayerName = "Ann" };
            player.Skills.Set(Skill.Dodging, 310);
            player.Skills.Set(Skill.Parrying, 0);
            player.Skills.Set(Skill.Shields, 3_000_000_000L);
            BsonDocument doc = player.ToBsonDocument();
            Assert.Equal(BsonType.Int32, doc["skills"]["dodging"].BsonType);
            var back = BsonSerializer.Deserialize<Player>(doc);
            Assert.Equal(310, back.Skills.Get(Skill.Dodging));
            Assert.Equal(0, back.Skills.Get(Skill.Parrying));
            Assert.Equal(int.MaxValue, back.Skills.Get(Skill.Shields));
            Assert.Equal(3, back.Skills.ToStored().Count);
        }

        [Fact]
        public void NpcRoundTripKeepsTheDefensiveLevels()
        {
            var npc = new NPC(null) { Id = "n1" };
            npc.Skills.Set(Skill.Dodging, 601);
            npc.Skills.Set(Skill.Parrying, 299);
            npc.Skills.Set(Skill.Shields, 1);
            npc.Skills.Set(Skill.Polearm, 9);
            var back = BsonSerializer.Deserialize<NPC>(npc.ToBsonDocument());
            Assert.Equal(601, back.Skills.Get(Skill.Dodging));
            Assert.Equal(299, back.Skills.Get(Skill.Parrying));
            Assert.Equal(1, back.Skills.Get(Skill.Shields));
            Assert.Equal(9, back.Skills.Get(Skill.Polearm));
            Assert.Equal(4, back.Skills.ToStored().Count);
        }

        [Fact]
        public void FindMatchesKeyOrDisplayNameIgnoringCase_AndNullForUnknown()
        {
            Assert.Same(Skill.SingleWeapon, Skill.Find("single-weapon"));
            Assert.Same(Skill.SingleWeapon, Skill.Find(" Single Weapon "));
            Assert.Same(Skill.Polearm, Skill.Find("POLEARM"));
            Assert.Null(Skill.Find("archery"));
            Assert.Null(Skill.Find(""));
            Assert.Null(Skill.Find(null));
        }

        [Fact]
        public void UnknownSkillRefusalIsASentenceListingTheValidOnes()
        {
            Assert.Equal("There is no skill called 'archery'. The skills are: Piercing, Slashing, Cleaving, Blunt, Unarmed, Single weapon, Dual wielding, Weapon and Shield, Two-handed, Polearm, Dodging, Parrying, Shields.", Skill.Refusal("archery"));
        }

        [Fact]
        public void ASkillNeverGivenReadsZero()
        {
            var levels = new SkillLevels();
            foreach (Skill skill in Skill.All) { Assert.Equal(0, levels.Get(skill)); }
            Assert.True(levels.IsEmpty);
        }

        [Fact]
        public void SetClampsBelowZeroToZeroAndHasNoGameCap()
        {
            var levels = new SkillLevels();
            levels.Set(Skill.Blunt, -5);
            Assert.Equal(0, levels.Get(Skill.Blunt));
            levels.Set(Skill.Blunt, 1000);
            Assert.Equal(1000, levels.Get(Skill.Blunt));
            levels.Set(Skill.Blunt, 5000);
            Assert.Equal(5000, levels.Get(Skill.Blunt));
            levels.Set(Skill.Blunt, long.MaxValue);
            Assert.Equal(int.MaxValue, levels.Get(Skill.Blunt));
            levels.Set(Skill.Blunt, long.MinValue);
            Assert.Equal(0, levels.Get(Skill.Blunt));
        }

        [Fact]
        public void SettingZeroStoresZero()
        {
            var levels = new SkillLevels();
            levels.Set(Skill.Unarmed, 0);
            Assert.False(levels.IsEmpty);
            Assert.Equal(0, levels.ToStored()["unarmed"]);
        }

        [Fact]
        public void AddClampsAtZeroAndAtTheTypeLimitWithoutOverflow()
        {
            var levels = new SkillLevels();
            levels.Add(Skill.Slashing, 40);
            levels.Add(Skill.Slashing, 2);
            Assert.Equal(42, levels.Get(Skill.Slashing));
            levels.Add(Skill.Slashing, -100);
            Assert.Equal(0, levels.Get(Skill.Slashing));
            levels.Set(Skill.Slashing, int.MaxValue - 1);
            levels.Add(Skill.Slashing, 10);
            Assert.Equal(int.MaxValue, levels.Get(Skill.Slashing));
            levels.Add(Skill.Slashing, int.MaxValue);
            Assert.Equal(int.MaxValue, levels.Get(Skill.Slashing));
        }

        [Fact]
        public void SkillsAreIndependent()
        {
            var levels = new SkillLevels();
            levels.Set(Skill.Piercing, 7);
            Assert.Equal(0, levels.Get(Skill.Cleaving));
        }

        [Theory]
        [InlineData(-1, "beginner")]
        [InlineData(0, "beginner")]
        [InlineData(299, "beginner")]
        [InlineData(300, "expert")]
        [InlineData(599, "expert")]
        [InlineData(600, "great master")]
        [InlineData(1000, "great master")]
        [InlineData(int.MaxValue, "great master")]
        public void BandEdges(int level, string band)
        {
            Assert.Equal(band, SkillBand.ForLevel(level).Name);
        }

        [Fact]
        public void BandOfASkillIsTheBandOfItsLevel()
        {
            var levels = new SkillLevels();
            Assert.Same(SkillBand.Beginner, levels.Band(Skill.Polearm));
            levels.Set(Skill.Polearm, 300);
            Assert.Same(SkillBand.Expert, levels.Band(Skill.Polearm));
            levels.Set(Skill.Polearm, 600);
            Assert.Same(SkillBand.GreatMaster, levels.Band(Skill.Polearm));
        }

        [Fact]
        public void FromStoredClampsAndIgnoresKeysThatAreNotSkills_NullIsEmpty()
        {
            var levels = SkillLevels.FromStored(new Dictionary<string, int> { { "slashing", -3 }, { "polearm", 9 }, { "archery", 50 } });
            Assert.Equal(0, levels.Get(Skill.Slashing));
            Assert.Equal(9, levels.Get(Skill.Polearm));
            Assert.Equal(2, levels.ToStored().Count);
            Assert.True(SkillLevels.FromStored(null).IsEmpty);
        }

        // Golden document: the stored shape of specs/SKILLS.md 3.2, an int32 per skill key in a document named "skills".
        [Fact]
        public void LivingDocument_ReadsAndWritesTheGoldenShape()
        {
            var skills = new BsonDocument { { "slashing", 120 }, { "single-weapon", 340 }, { "polearm", 5 } };
            var golden = new BsonDocument { { "_id", "n1" }, { "skills", skills } };

            var npc = BsonSerializer.Deserialize<NPC>(golden);
            Assert.Equal(120, npc.Skills.Get(Skill.Slashing));
            Assert.Equal(340, npc.Skills.Get(Skill.SingleWeapon));
            Assert.Equal(5, npc.Skills.Get(Skill.Polearm));
            Assert.Equal(0, npc.Skills.Get(Skill.Blunt));

            BsonDocument written = npc.ToBsonDocument();
            Assert.Equal(skills, written["skills"].AsBsonDocument);
            foreach (BsonElement e in skills) { Assert.Equal(BsonType.Int32, written["skills"][e.Name].BsonType); }
        }

        [Fact]
        public void LivingWithNoSkillsGivenStoresNothing_AndADocumentWithoutTheFieldOrWithNullLoadsEmpty()
        {
            Assert.False(new NPC(null) { Id = "n1" }.ToBsonDocument().Contains("skills"));
            Assert.False(new Player(null, null, null) { Id = "p1", PlayerName = "Ann" }.ToBsonDocument().Contains("skills"));

            var without = BsonSerializer.Deserialize<NPC>(new BsonDocument { { "_id", "n1" } });
            Assert.True(without.Skills.IsEmpty);
            var stored = BsonSerializer.Deserialize<Player>(new BsonDocument { { "_id", "p1" }, { "PlayerName", "Ann" }, { "skills", BsonNull.Value } });
            Assert.True(stored.Skills.IsEmpty);
            Assert.Equal(0, stored.Skills.Get(Skill.Unarmed));
        }

        [Fact]
        public void PlayerRoundTripKeepsTheLevels()
        {
            var player = new Player(null, null, null) { Id = "p1", PlayerName = "Ann" };
            player.Skills.Set(Skill.TwoHanded, 650);
            player.Skills.Set(Skill.Unarmed, 0);
            var back = BsonSerializer.Deserialize<Player>(player.ToBsonDocument());
            Assert.Equal(650, back.Skills.Get(Skill.TwoHanded));
            Assert.Equal(0, back.Skills.Get(Skill.Unarmed));
            Assert.Equal(2, back.Skills.ToStored().Count);
            Assert.Equal(0, back.Skills.Get(Skill.Piercing));
        }

        [Fact]
        public void NpcRoundTripKeepsTheLevels()
        {
            var npc = new NPC(null) { Id = "n1" };
            npc.Skills.Set(Skill.Cleaving, 3_000_000_000L);
            npc.Skills.Set(Skill.Piercing, 299);
            var back = BsonSerializer.Deserialize<NPC>(npc.ToBsonDocument());
            Assert.Equal(int.MaxValue, back.Skills.Get(Skill.Cleaving));
            Assert.Equal(299, back.Skills.Get(Skill.Piercing));
        }
    }
}
