using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Skills;
using Xunit;

namespace MUD.Tests
{
    // Timed skill modifiers on a living (specs/SKILLS.md 3.8). Fakes only, no Mongo.
    [Collection("World construction")]
    public class SkillModifierTests
    {
        private sealed class ModPerson : Living
        {
            public readonly List<string> Messages = new List<string>();
            public ModPerson(World world) : base(world) { ShortDescription = "ann"; Id = "living.ann"; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private sealed class ModMob : NPC
        {
            public ModMob(World world) : base(world) { ShortDescription = "a rat"; Id = "npc.rat"; KnownCommands = new string[0]; }
            public override void ReceiveMessage(string message) { }
        }

        private static World NewWorld() { return new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock()); }

        private static void WorldBeats(World world, int count)
        {
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { method.Invoke(world, new object[] { null }); }
        }

        [Fact]
        public void AModifierAddsToTheEffectiveLevelAndLeavesTheStoredLevel()
        {
            var ann = new ModPerson(null);
            ann.Skills.Set(Skill.Dodging, 100);
            ann.AddSkillModifier("Nebulosity", Skill.Dodging, 40, 5);
            Assert.Equal(140, ann.EffectiveSkill(Skill.Dodging));
            Assert.Equal(100, ann.Skills.Get(Skill.Dodging));
            Assert.Equal(0, ann.EffectiveSkill(Skill.Parrying));
        }

        [Fact]
        public void AModifierDropsOffWhenItsBeatsRunOut()
        {
            var ann = new ModPerson(null);
            ann.Skills.Set(Skill.Dodging, 100);
            ann.AddSkillModifier("Nebulosity", Skill.Dodging, 40, 2);
            ann.DoHeartbeat();
            Assert.Equal(140, ann.EffectiveSkill(Skill.Dodging));
            Assert.Equal(1, Assert.Single(ann.SkillModifiers).Remaining);
            ann.DoHeartbeat();
            Assert.Empty(ann.SkillModifiers);
            Assert.Equal(100, ann.EffectiveSkill(Skill.Dodging));
        }

        [Fact]
        public void ModifiersStackAndEachExpiresOnItsOwn()
        {
            var ann = new ModPerson(null);
            ann.Skills.Set(Skill.Dodging, 100);
            ann.AddSkillModifier("Nebulosity", Skill.Dodging, 40, 3);
            ann.AddSkillModifier("Nebulosity", Skill.Dodging, 40, 1);
            ann.AddSkillModifier("Curse", Skill.Dodging, -10, 3);
            Assert.Equal(170, ann.EffectiveSkill(Skill.Dodging));
            ann.DoHeartbeat();
            Assert.Equal(130, ann.EffectiveSkill(Skill.Dodging));
            Assert.Equal(2, ann.SkillModifiers.Count);
        }

        [Fact]
        public void TheEffectiveLevelIsNeverBelowZero()
        {
            var ann = new ModPerson(null);
            ann.Skills.Set(Skill.Dodging, 30);
            ann.AddSkillModifier("Curse", Skill.Dodging, -100, 5);
            Assert.Equal(0, ann.EffectiveSkill(Skill.Dodging));
            Assert.Equal(30, ann.Skills.Get(Skill.Dodging));
            ann.AddSkillModifier("Blessing", Skill.Dodging, 80, 5);
            Assert.Equal(10, ann.EffectiveSkill(Skill.Dodging));
        }

        [Fact]
        public void TheSkillsCommandShowsTheEffectiveLevelAndItsBand()
        {
            var ann = new ModPerson(null);
            ann.Skills.Set(Skill.Dodging, 290);
            ann.AddSkillModifier("Nebulosity", Skill.Dodging, 20, 5);
            var command = new SkillsCommand();
            command.DoCommand(ann, command.ParseCommand(ann, "skills"));
            Assert.Contains("  Dodging: 310 (expert)", Assert.Single(ann.Messages));
            Assert.Equal(290, ann.Skills.Get(Skill.Dodging));
        }

        [Fact]
        public void AnNpcsModifiersAgeOnTheWorldHeartbeatAndTheNpcIsThenUntracked()
        {
            World world = NewWorld();
            var rat = new ModMob(world);
            rat.AddSkillModifier("Nebulosity", Skill.Dodging, 40, 2);
            Assert.Equal(1, world.WoundedNpcs.Count);
            WorldBeats(world, 1);
            Assert.Equal(40, rat.EffectiveSkill(Skill.Dodging));
            Assert.Equal(1, world.WoundedNpcs.Count);
            WorldBeats(world, 1);
            Assert.Equal(0, rat.EffectiveSkill(Skill.Dodging));
            Assert.Empty(rat.SkillModifiers);
            Assert.Equal(0, world.WoundedNpcs.Count);
        }

        [Fact]
        public void ModifiersAreStoredWithTheLivingLikeWounds()
        {
            var ann = new ModPerson(null);
            Assert.False(ann.ToBsonDocument().Contains("modifiers"));
            ann.AddSkillModifier("Nebulosity", Skill.Dodging, 40, 5);
            BsonDocument document = ann.ToBsonDocument();
            BsonDocument stored = document["modifiers"].AsBsonArray.Single().AsBsonDocument;
            Assert.Equal("Nebulosity", stored["source"].AsString);
            Assert.Equal("dodging", stored["skill"].AsString);
            Assert.Equal(40, stored["amount"].AsInt32);
            Assert.Equal(5, stored["remaining"].AsInt32);
        }
    }
}
