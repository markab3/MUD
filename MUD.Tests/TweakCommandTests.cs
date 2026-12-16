using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using Xunit;

namespace MUD.Tests
{
    // The creator command tweak: target resolution, which properties can be set, value rules and what is saved. No Mongo: the fake repositories.
    public class TweakCommandTests
    {
        private class TweakWitness : Player
        {
            public readonly List<string> Messages = new List<string>();
            public TweakWitness(FakePlayerRepo repo, string name) : base(null, null, repo)
            {
                Id = "p." + name;
                PlayerName = name;
                NameKey = name;
                ShortDescription = name;
                Handles = new List<string> { name.ToLowerInvariant() };
                Plurals = new List<string>();
            }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class TweakMob : Living
        {
            public readonly List<string> Messages = new List<string>();
            public TweakMob(string name) : base(null)
            {
                ShortDescription = name;
                Handles = new List<string> { name };
                Plurals = new List<string>();
            }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class Scene
        {
            public FakePlayerRepo Players = new FakePlayerRepo();
            public FakeRoomRepo Rooms = new FakeRoomRepo();
            public Room Room;
            public TweakWitness Creator;

            public Scene()
            {
                Room = new Room(Rooms) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A long hall." };
                Rooms.Insert(Room);
                Creator = new TweakWitness(Players, "cris") { CurrentLocation = Room };
                Creator.Roles.Creator = true;
                Players.Insert(Creator);
                Room.Occupants.Add(Creator);
            }

            public TweakWitness AddPlayer(string name)
            {
                var player = new TweakWitness(Players, name) { CurrentLocation = Room };
                Players.Insert(player);
                Room.Occupants.Add(player);
                return player;
            }

            public TweakMob AddMob(string name)
            {
                var mob = new TweakMob(name) { CurrentLocation = Room };
                Room.Occupants.Add(mob);
                return mob;
            }

            public InventoryItem Item(string name)
            {
                return new InventoryItem { ShortDescription = name, Handles = new List<string> { name }, Plurals = new List<string>() };
            }

            public string Tweak(string line, Living who = null)
            {
                who = who ?? Creator;
                var messages = ((dynamic)who).Messages as List<string>;
                messages.Clear();
                var command = new TweakCommand();
                command.DoCommand(who, command.ParseCommand(who, line));
                return string.Join("\n", messages);
            }
        }

        // ---- the command itself ----

        [Fact]
        public void TweakIsACreatorCommandWithHelpThatHasSyntaxAndAnExample()
        {
            var command = new TweakCommand();
            Assert.Equal(new[] { "tweak" }, command.CommandKeywords);
            Assert.Equal(CommandCategories.Creator, command.CommandCategory);
            Assert.Contains("Syntax: tweak <target> <property> <value>", command.HelpText);
            Assert.Contains("Example: tweak me guild Thieves Guild", command.HelpText);
        }

        [Fact]
        public void ANonCreatorIsRefusedAndNothingChanges()
        {
            var scene = new Scene();
            scene.Creator.Roles.Creator = false;

            Assert.Equal("This is a creator only command. How did you get this?!", scene.Tweak("tweak me guild Thieves Guild"));
            Assert.Null(scene.Creator.Guild);
        }

        [Theory]
        [InlineData("tweak")]
        [InlineData("tweak me")]
        [InlineData("tweak me guild")]
        public void TooFewWordsShowTheSyntax(string line)
        {
            Assert.Equal("Syntax: tweak <target> <property> <value>", new Scene().Tweak(line));
        }

        // ---- targets ----

        [Fact]
        public void MeSetsThePlayerAndTheValueIsTheRestOfTheLineWithSpaces()
        {
            var scene = new Scene();

            string said = scene.Tweak("tweak me guild Thieves Guild");

            Assert.Equal("Set guild of cris to Thieves Guild.", said);
            Assert.Equal("Thieves Guild", scene.Creator.Guild);
        }

        [Fact]
        public void ThePropertyNameIsMatchedIgnoringCase()
        {
            var scene = new Scene();
            scene.Tweak("tweak me GUILD Thieves Guild");
            Assert.Equal("Thieves Guild", scene.Creator.Guild);
        }

        [Fact]
        public void HereSetsTheRoom()
        {
            var scene = new Scene();

            Assert.Equal("Set shortdescription of room t.hall to a grand hall.", scene.Tweak("tweak here shortdescription a grand hall"));
            Assert.Equal("a grand hall", scene.Room.ShortDescription);
        }

        [Fact]
        public void ANamedOccupantIsSetAndIsNotTold()
        {
            var scene = new Scene();
            TweakWitness ann = scene.AddPlayer("ann");

            Assert.Equal("Set guild of ann to Thieves Guild.", scene.Tweak("tweak ann guild Thieves Guild"));
            Assert.Equal("Thieves Guild", ann.Guild);
            Assert.Empty(ann.Messages);
        }

        [Fact]
        public void ANamedItemInTheRoomIsSet()
        {
            var scene = new Scene();
            InventoryItem sword = scene.Item("sword");
            scene.Room.Items.Add(sword);

            Assert.Equal("Set weight of sword to 25.", scene.Tweak("tweak sword weight 25"));
            Assert.Equal(25, sword.Weight);
        }

        [Fact]
        public void ANamedItemOnTheCreatorIsSet()
        {
            var scene = new Scene();
            var lamp = new Clothing { ShortDescription = "lamp", Handles = new List<string> { "lamp" }, Plurals = new List<string>() };
            scene.Creator.Inventory.Add(lamp);

            Assert.Equal("Set wearable of lamp to True.", scene.Tweak("tweak lamp wearable true"));
            Assert.True(lamp.Wearable);
        }

        [Fact]
        public void NoMatchIsRefused()
        {
            Assert.Equal("You cannot find 'dragon'.", new Scene().Tweak("tweak dragon guild X"));
        }

        [Fact]
        public void SeveralMatchesAreRefused()
        {
            var scene = new Scene();
            scene.AddMob("rat");
            scene.AddMob("rat");

            Assert.Equal("'rat' matches more than one thing; be more specific.", scene.Tweak("tweak rat guild X"));
        }

        // ---- properties ----

        [Fact]
        public void AnUnknownPropertyIsRefusedWithTheListOfWhatCanBeSet()
        {
            string said = new Scene().Tweak("tweak me banana 3");

            Assert.StartsWith("'banana' is not a basic property that can be set on cris. These can be set: ", said);
            Assert.Contains("guild", said);
            Assert.Contains("strength", said);
            Assert.DoesNotContain(" id,", said);
        }

        [Theory]
        [InlineData("id")]
        [InlineData("health")]
        [InlineData("stamina")]
        [InlineData("alacrity")]
        [InlineData("inventory")]
        [InlineData("wounds")]
        [InlineData("handles")]
        [InlineData("knowncommands")]
        [InlineData("components")]
        [InlineData("currentlocation")]
        [InlineData("password")]
        public void IdDerivedVitalsListsNestedAndNotStoredPropertiesCannotBeSet(string property)
        {
            var scene = new Scene();
            string before = scene.Creator.Id;

            Assert.StartsWith("'" + property + "' is not a basic property that can be set on cris.", scene.Tweak("tweak me " + property + " 5"));
            Assert.Equal(before, scene.Creator.Id);
        }

        [Fact]
        public void TheRoomListsItsOwnBasicProperties()
        {
            string said = new Scene().Tweak("tweak here exits x");

            Assert.Contains("area", said);
            Assert.Contains("shortdescription", said);
            Assert.DoesNotContain("guild", said);
        }

        // ---- values ----

        [Fact]
        public void AWholeNumberIsSetThroughTheSettersOwnClamping()
        {
            var scene = new Scene();

            Assert.Equal("Set maxhealth of cris to 1000.", scene.Tweak("tweak me maxhealth 5000"));
            Assert.Equal(1000, scene.Creator.MaxHealth);
            Assert.Equal("Set experience of cris to 0.", scene.Tweak("tweak me experience -4"));
            Assert.Equal(0, scene.Creator.Experience);
            scene.Tweak("tweak me strength 17");
            Assert.Equal(17, scene.Creator.Strength);
        }

        [Theory]
        [InlineData("strength", "abc", "a whole number of the type Byte (0 to 255)")]
        [InlineData("strength", "256", "a whole number of the type Byte (0 to 255)")]
        [InlineData("strength", "-1", "a whole number of the type Byte (0 to 255)")]
        [InlineData("strength", "1.5", "a whole number of the type Byte (0 to 255)")]
        [InlineData("maxhealth", "40000", "a whole number of the type Int16 (-32768 to 32767)")]
        [InlineData("experience", "lots", "a whole number of the type Int64")]
        public void ANumberThatDoesNotFitIsRefusedNamingTheTypeAndNothingChanges(string property, string value, string typeText)
        {
            var scene = new Scene();
            byte strength = scene.Creator.Strength;

            string said = scene.Tweak("tweak me " + property + " " + value);

            Assert.StartsWith("'" + value + "' is not " + typeText, said);
            Assert.Equal(strength, scene.Creator.Strength);
        }

        [Fact]
        public void ANullableWholeNumberIsSetOnTheRoom()
        {
            var scene = new Scene();

            scene.Tweak("tweak here x 7");

            Assert.Equal(7, scene.Room.X);
        }

        [Fact]
        public void ABoolIsSetByTrueOrFalseIgnoringCaseAndOtherTextIsRefused()
        {
            var scene = new Scene();

            Assert.Equal("Set dead of cris to True.", scene.Tweak("tweak me dead TRUE"));
            Assert.True(scene.Creator.Dead);
            scene.Tweak("tweak me dead false");
            Assert.False(scene.Creator.Dead);
            Assert.Equal("'maybe' is not true or false.", scene.Tweak("tweak me dead maybe"));
        }

        [Fact]
        public void AnEnumIsSetByNameIgnoringCaseAndAnUnknownNameListsTheNames()
        {
            var scene = new Scene();

            Assert.Equal("Set dominanthand of cris to Left.", scene.Tweak("tweak me dominanthand LEFT"));
            Assert.Equal(Hand.Left, scene.Creator.DominantHand);
            Assert.Equal("'both' is not one of " + string.Join(", ", System.Enum.GetNames(typeof(Hand))) + ".", scene.Tweak("tweak me dominanthand both"));
        }

        [Fact]
        public void TheGuildRuleIsTheAdminApisAndTheSetterTrimsAndTurnsBlankIntoNone()
        {
            var scene = new Scene();

            Assert.Equal("Guild may contain only letters, digits, spaces and hyphens.", scene.Tweak("tweak me guild Thieves_Guild!"));
            Assert.Equal("Guild must be at most 40 characters.", scene.Tweak("tweak me guild " + new string('a', 41)));
            Assert.Null(scene.Creator.Guild);

            scene.Tweak("tweak me guild ThievesGuild");
            Assert.Equal("ThievesGuild", scene.Creator.Guild);
        }

        [Fact]
        public void TheAdminApiRulesForDescriptionsAndFreeTextAreAppliedToTheSameProperties()
        {
            var scene = new Scene();

            Assert.Equal("Short description must be at most 100 characters.", scene.Tweak("tweak me shortdescription " + new string('a', 101)));
            Assert.Equal("Race must be at most 32 characters.", scene.Tweak("tweak me race " + new string('a', 33)));
            Assert.Equal("Area prefix must match the room key (the key is '<area prefix>.<local key>').", scene.Tweak("tweak here area other"));
            Assert.Equal("cris", scene.Creator.ShortDescription);
            Assert.Null(scene.Creator.Race);
        }

        // ---- saving ----

        [Fact]
        public void ThePlayerIsSavedWithThePlayerRecord()
        {
            var scene = new Scene();

            scene.Tweak("tweak me guild Thieves Guild");

            Assert.Equal("Thieves Guild", scene.Players.Docs["p.cris"]["guild"].AsString);
        }

        [Fact]
        public void AnotherPlayerIsSavedWithTheirOwnRecord()
        {
            var scene = new Scene();
            scene.AddPlayer("ann");

            scene.Tweak("tweak ann guild Thieves Guild");

            Assert.Equal("Thieves Guild", scene.Players.Docs["p.ann"]["guild"].AsString);
        }

        [Fact]
        public void TheRoomIsSavedThroughItsRepository()
        {
            var scene = new Scene();

            scene.Tweak("tweak here longdescription A very long hall.");

            Assert.Equal("A very long hall.", scene.Rooms.Docs["t.hall"]["LongDescription"].AsString);
        }

        [Fact]
        public void AnItemInTheRoomIsSavedWithTheRoomState()
        {
            var scene = new Scene();
            scene.Room.Items.Add(scene.Item("sword"));

            scene.Tweak("tweak sword weight 25");

            Assert.Equal(25, scene.Rooms.Docs["t.hall"]["Items"][0]["weight"].AsInt32);
        }

        [Fact]
        public void AnItemOnTheCreatorIsSavedWithTheCreator()
        {
            var scene = new Scene();
            scene.Creator.Inventory.Add(scene.Item("lamp"));

            scene.Tweak("tweak lamp weight 3");

            Assert.Equal(3, scene.Players.Docs["p.cris"]["Inventory"][0]["weight"].AsInt32);
        }

        [Fact]
        public void ALivingThatIsNotAPlayerIsSetButNotStoredAndSaysSo()
        {
            var scene = new Scene();
            TweakMob rat = scene.AddMob("rat");

            string said = scene.Tweak("tweak rat guild Vermin");

            Assert.Equal("Set guild of rat to Vermin. It is not stored, so this lasts only while it exists.", said);
            Assert.Equal("Vermin", rat.Guild);
            Assert.Empty(rat.Messages);
        }

        [Fact]
        public void ARefusedTweakSavesNothing()
        {
            var scene = new Scene();
            int writes = scene.Players.FieldUpdateCount + scene.Players.ReplaceCount;

            scene.Tweak("tweak me guild Bad_Guild");

            Assert.Equal(writes, scene.Players.FieldUpdateCount + scene.Players.ReplaceCount);
        }
    }
}
