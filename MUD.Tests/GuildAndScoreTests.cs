using System.Collections.Generic;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Events;
using MUD.Core.GameObjects;
using Xunit;

namespace MUD.Tests
{
    /// <summary>The guild property on a living, the guild name rule and the score command (owner requests 2026-12-01). Fakes only, no Mongo.</summary>
    [Collection("World construction")]
    public class GuildAndScoreTests
    {
        private sealed class Listener : Living
        {
            public readonly List<string> Messages = new List<string>();
            public Listener(World world) : base(world) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        // ---- the guild name rule ----

        [Theory]
        [InlineData("Thieves Guild")]
        [InlineData("  Thieves Guild  ")]
        [InlineData("Order of the 3rd Moon")]
        [InlineData("Red-Hand")]
        [InlineData("")]
        [InlineData(null)]
        public void AcceptableGuildNamesPassTheCheck(string text)
        {
            Assert.Null(GuildName.Check(text));
            Assert.NotNull(GuildName.TryParse(text));
        }

        [Theory]
        [InlineData("Thieves, Guild")]
        [InlineData("Thieves_Guild")]
        [InlineData("Guild!")]
        [InlineData("Guild\tx")]
        public void ACharacterOutsideLettersDigitsSpacesAndHyphensIsRefused(string text)
        {
            Assert.Equal("Guild may contain only letters, digits, spaces and hyphens.", GuildName.Check(text));
            Assert.Null(GuildName.TryParse(text));
        }

        [Fact]
        public void ANameOfFortyCharactersPassesAndFortyOneIsRefusedAfterTrimming()
        {
            Assert.Null(GuildName.Check(new string('a', 40)));
            Assert.Null(GuildName.Check("  " + new string('a', 40) + "  "));
            Assert.Equal("Guild must be at most 40 characters.", GuildName.Check(new string('a', 41)));
        }

        [Fact]
        public void NamesAreComparedIgnoringCaseAndNoGuildIsNeverTheSameGuild()
        {
            GuildName thieves = GuildName.TryParse("thieves GUILD").Value;
            Assert.Equal("thieves GUILD", thieves.Text); // the owner's spelling is kept
            Assert.True(thieves.IsSameGuild(GuildName.Thieves));
            Assert.True(thieves.IsSameGuild(" Thieves Guild "));
            Assert.False(thieves.IsSameGuild("Thieves"));
            Assert.False(thieves.IsSameGuild(null));
            Assert.False(GuildName.TryParse("").Value.IsSameGuild(""));
            Assert.True(GuildName.TryParse("").Value.IsNone);
        }

        // ---- the property and its stored shape ----

        [Fact]
        public void TheGuildIsTrimmedAndEmptyMeansNone()
        {
            var living = new NPC(null) { Guild = "  Thieves Guild " };
            Assert.Equal("Thieves Guild", living.Guild);
            living.Guild = "   ";
            Assert.Null(living.Guild);
            living.Guild = "";
            Assert.Null(living.Guild);
        }

        [Fact]
        public void TheGuildRoundTripsAsTheCamelCaseFieldGuildOnAPlayerAndAnNpc()
        {
            var player = new Player(null, null, null) { Id = "p1", PlayerName = "Ann", Guild = "Thieves Guild" };
            BsonDocument doc = player.ToBsonDocument();
            Assert.Equal("Thieves Guild", doc["guild"].AsString);
            Assert.Equal("Thieves Guild", BsonSerializer.Deserialize<Player>(doc).Guild);

            var npc = new NPC(null) { Id = "n1", Guild = "Order of the Moon" };
            Assert.Equal("Order of the Moon", BsonSerializer.Deserialize<NPC>(npc.ToBsonDocument()).Guild);
        }

        [Fact]
        public void WithNoGuildTheFieldIsOmittedSoStoredDocumentsAreUnchanged()
        {
            Assert.False(new Player(null, null, null) { Id = "p1", PlayerName = "Ann" }.ToBsonDocument().Contains("guild"));
            Assert.False(new NPC(null) { Id = "n1" }.ToBsonDocument().Contains("guild"));
            var cleared = new NPC(null) { Id = "n1", Guild = "x" };
            cleared.Guild = null;
            Assert.False(cleared.ToBsonDocument().Contains("guild"));
        }

        // A player document as it was stored before the guild existed: no guild element at all.
        [Fact]
        public void AnOldPlayerDocumentLoadsWithNoGuildAndWritesBackWithoutOne()
        {
            var old = new BsonDocument
            {
                { "_id", "p.ann" }, { "PlayerName", "Ann" }, { "NameKey", "ann" }, { "ShortDescription", "Ann" },
                { "Race", "human" }, { "Gender", "female" }, { "Class", "fighter" }, { "Experience", 12L }
            };
            Player loaded = BsonSerializer.Deserialize<Player>(old);
            Assert.Null(loaded.Guild);
            Assert.Equal("Ann", loaded.PlayerName);
            Assert.Equal(12L, loaded.Experience);
            Assert.False(loaded.ToBsonDocument().Contains("guild"));
        }

        [Fact]
        public void TheSnapshotCarriesTheGuildOnlyWhenSet()
        {
            var member = new Listener(null) { Id = "living.m", ShortDescription = "m", Guild = "Thieves Guild" };
            var other = new Listener(null) { Id = "living.o", ShortDescription = "o" };
            var hook = new[] { "command.entered" };
            Assert.Equal("Thieves Guild", EntitySnapshot.From(new EventParty("actor", member, hook, 0)).Guild);
            Assert.Null(EntitySnapshot.From(new EventParty("actor", other, hook, 0)).Guild);
            Assert.Null(EntitySnapshot.From(new EventParty("room", new Room(new FakeRoomRepo()) { Id = "r" }, hook, 1)).Guild);
        }

        // ---- the score command ----

        // A living of a world whose library has one wound type with these effects, wounded once: the way a vital below its maximum is made.
        private static Listener Wounded(short health, short fatigue, short alacrity, System.Action<Listener> set = null)
        {
            var world = TestWorld.Create();
            var store = new FakeWoundTypeRepository();
            store.Insert(new MUD.Core.Wounds.WoundType { Id = "w", Name = "w", Health = health, Fatigue = fatigue, Alacrity = alacrity, Duration = 5 }, "t");
            world.WoundTypes = new MUD.Core.Wounds.WoundLibrary(store);
            var living = new Listener(world) { ShortDescription = "x" };
            set?.Invoke(living);
            living.Wounds.Add(new MUD.Core.Wounds.Wound { Type = "w", Remaining = 5 });
            return living;
        }

        private static (Listener living, string text) Score(Listener living)
        {
            new ScoreCommand().DoCommand(living, null);
            return (living, string.Join("\n", living.Messages));
        }

        [Fact]
        public void ScoreShowsEveryFieldInTheFixedLayout()
        {
            var living = Wounded(-360, -375, 0, l =>
            {
                l.ShortDescription = "Ann"; l.Race = "elf"; l.Guild = "Thieves Guild"; l.Experience = 5_000_000_000L;
                l.Strength = 14; l.Dexterity = 11; l.Intelligence = 12; l.Wisdom = 13; l.Constitution = 15; l.Charisma = 9;
                l.MaxHealth = 1000; l.MaxStamina = 500; l.MaxAlacrity = 800;
            });

            string text = Score(living).text.Replace("\r\n", "\n");

            Assert.Equal(
                "Score for Ann\nRace: elf\nGuild: Thieves Guild\nExperience: 5000000000\n"
                + "Strength: 14  Dexterity: 11  Intelligence: 12\nWisdom: 13  Constitution: 15  Charisma: 9\n"
                + "Condition:\n  Health: 640/1000 (64%)\n  Fatigue: 125/500 (25%)\n  Alacrity: 800/800 (100%)\nCoins: none", text);
        }

        [Fact]
        public void ScoreUsesAPlayersNameAndSaysNoneForAnEmptyGuildAndRace()
        {
            var player = new ScoringPlayer { PlayerName = "Ann", ShortDescription = "a tall woman" };
            new ScoreCommand().DoCommand(player, null);
            string text = string.Join("\n", player.Messages);
            Assert.StartsWith("Score for Ann\r\n", text);
            Assert.Contains("Race: none", text);
            Assert.Contains("Guild: none", text);
        }

        private sealed class ScoringPlayer : Player
        {
            public readonly List<string> Messages = new List<string>();
            public ScoringPlayer() : base(null, null, null) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        [Fact]
        public void FatigueIsTheStaminaValue()
        {
            var living = Wounded(0, -990, 0);
            Assert.Contains("Fatigue: 10/1000 (1%)", Score(living).text);
        }

        [Theory]
        [InlineData(0, 1000, 0)]
        [InlineData(1, 1000, 0)]   // 0.1% rounds down
        [InlineData(5, 1000, 1)]   // 0.5% rounds up (halves go up)
        [InlineData(994, 1000, 99)]
        [InlineData(995, 1000, 100)]
        [InlineData(1, 3, 33)]
        [InlineData(2, 3, 67)]
        [InlineData(1000, 1000, 100)]
        public void PercentagesAreRoundedToTheNearestWholeNumber(int current, int max, int percent)
        {
            Assert.Equal(percent, new VitalReading(current, max).Percent);
            Assert.Equal(current + "/" + max + " (" + percent + "%)", new VitalReading(current, max).ToString());
        }

        [Fact]
        public void AMaximumOfZeroGivesZeroPercentWithoutDividing()
        {
            Assert.Equal(0, new VitalReading(0, 0).Percent);
            Assert.Equal("0/0 (0%)", new VitalReading(0, 0).ToString());
            Assert.Equal(0, new VitalReading(5, -1).Percent);
        }

        [Fact]
        public void ALivingWithMaximaBelowAThousandIsShownAgainstItsOwnMaxima()
        {
            var living = Wounded(-200, 0, -1, l => { l.MaxHealth = 300; l.MaxStamina = 7; l.MaxAlacrity = 1; });
            string text = Score(living).text;
            Assert.Contains("Health: 100/300 (33%)", text);
            Assert.Contains("Fatigue: 7/7 (100%)", text);
            Assert.Contains("Alacrity: 0/1 (0%)", text);
        }

        [Fact]
        public void ScoreIsADefaultCommandOnTheKeywordScore()
        {
            var command = new ScoreCommand();
            Assert.Equal(new[] { "score" }, command.CommandKeywords);
            Assert.Equal(CommandCategories.Default, command.CommandCategory);
            Assert.Contains("Syntax: score", command.HelpText);
        }
    }
}
