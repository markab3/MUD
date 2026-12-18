using System.Collections.Generic;
using System.Linq;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Skills;
using Xunit;

namespace MUD.Tests
{
    // The skills command (specs/SKILLS.md section 3.5). Fakes only, no Mongo.
    [Collection("World construction")]
    public class SkillsCommandTests
    {
        private sealed class SkillsPlayer : Player
        {
            public readonly List<string> Messages = new List<string>();
            public SkillsPlayer(World world) : base(world, new CommandQueue(new FakeClock()), new FakePlayerRepo()) { PlayerName = "ann"; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private sealed class SkillsNpc : NPC
        {
            public readonly List<string> Messages = new List<string>();
            public SkillsNpc(World world) : base(world) { ShortDescription = "a guard"; Id = "n.guard"; KnownCommands = new string[0]; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private static World NewWorld() { return new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock()); }

        private static void Run(Living who, string line)
        {
            var command = new SkillsCommand();
            command.DoCommand(who, command.ParseCommand(who, line));
        }

        private static string[] Lines(string message) { return message.Split(new[] { "\r\n" }, System.StringSplitOptions.None); }

        [Fact]
        public void ALivingWithNoSkillsShowsAllElevenAtZeroInTheBeginnerBand()
        {
            var ann = new SkillsPlayer(null);
            Run(ann, "skills");
            Assert.Equal(
                "Skills for ann\r\n  Piercing: 0 (beginner)\r\n  Slashing: 0 (beginner)\r\n  Cleaving: 0 (beginner)\r\n  Blunt: 0 (beginner)\r\n"
                + "  Unarmed: 0 (beginner)\r\n  Single weapon: 0 (beginner)\r\n  Dual wielding: 0 (beginner)\r\n  Weapon and Shield: 0 (beginner)\r\n  Two-handed: 0 (beginner)\r\n  Polearm: 0 (beginner)\r\n  Dodging: 0 (beginner)\r\n  Parrying: 0 (beginner)\r\n  Shields: 0 (beginner)",
                Assert.Single(ann.Messages));
        }

        [Fact]
        public void LevelsInEachBandShowTheirBandWord()
        {
            var ann = new SkillsPlayer(null);
            ann.Skills.Set(Skill.Slashing, 120);
            ann.Skills.Set(Skill.SingleWeapon, 340);
            ann.Skills.Set(Skill.Polearm, 950);
            ann.Skills.Set(Skill.Dodging, 301);
            ann.Skills.Set(Skill.Parrying, 600);
            ann.Skills.Set(Skill.Shields, 299);
            Run(ann, "skills");
            string[] lines = Lines(Assert.Single(ann.Messages));
            Assert.Equal(14, lines.Length);
            Assert.Equal("  Dodging: 301 (expert)", lines[11]);
            Assert.Equal("  Parrying: 600 (great master)", lines[12]);
            Assert.Equal("  Shields: 299 (beginner)", lines[13]);
            Assert.Equal("  Slashing: 120 (beginner)", lines[2]);
            Assert.Equal("  Single weapon: 340 (expert)", lines[6]);
            Assert.Equal("  Polearm: 950 (great master)", lines[10]);
        }

        [Theory]
        [InlineData(0, "beginner")]
        [InlineData(299, "beginner")]
        [InlineData(300, "expert")]
        [InlineData(599, "expert")]
        [InlineData(600, "great master")]
        [InlineData(2147483647, "great master")]
        public void TheBandEdgesFollowTheBoundaryRule(int level, string band)
        {
            var ann = new SkillsPlayer(null);
            ann.Skills.Set(Skill.Blunt, level);
            Run(ann, "skills");
            Assert.Equal("  Blunt: " + level + " (" + band + ")", Lines(Assert.Single(ann.Messages))[4]);
        }

        [Fact]
        public void TheOrderIsTheSpecOrder_ArgumentsAreIgnored_AndRepeatingGivesTheSameOutput()
        {
            var ann = new SkillsPlayer(null);
            ann.Skills.Set(Skill.Polearm, 1);
            ann.Skills.Set(Skill.Piercing, 700);
            Run(ann, "skills");
            Run(ann, "skills polearm extra words");
            Assert.Equal(ann.Messages[0], ann.Messages[1]);
            string[] lines = Lines(ann.Messages[0]);
            Assert.Equal("Skills for ann", lines[0]);
            Assert.Equal(Skill.All.Select(s => "  " + s.Name + ": ").ToArray(), lines.Skip(1).Select(l => l.Substring(0, l.IndexOf(':') + 2)).ToArray());
        }

        [Fact]
        public void AnNpcIssuesItThroughNormalResolution_AndIsNamedByItsShortDescription()
        {
            World world = NewWorld();
            var npc = new SkillsNpc(world);
            npc.Skills.Set(Skill.Cleaving, 610);
            ICommand command = npc.ResolveCommand("skills");
            Assert.IsType<SkillsCommand>(command);
            command.DoCommand(npc, command.ParseCommand(npc, "skills"));
            string[] lines = Lines(Assert.Single(npc.Messages));
            Assert.Equal(14, lines.Length);
            Assert.Equal("Skills for a guard", lines[0]);
            Assert.Equal("  Cleaving: 610 (great master)", lines[3]);
        }

        [Fact]
        public void ItIsADefaultCommand_AndDoesNotChangeScore()
        {
            Assert.Equal(CommandCategories.Default, new SkillsCommand().CommandCategory);
            Assert.Equal(new[] { "skills" }, new SkillsCommand().CommandKeywords);
            Assert.Contains("Syntax: skills", new SkillsCommand().HelpText);

            var ann = new SkillsPlayer(null);
            new ScoreCommand().DoCommand(ann, null);
            string before = ann.Messages.Single();
            ann.Skills.Set(Skill.Blunt, 700);
            ann.Messages.Clear();
            new ScoreCommand().DoCommand(ann, null);
            Assert.Equal(before, ann.Messages.Single());
        }
    }
}
