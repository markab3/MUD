using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using Xunit;

namespace MUD.Tests
{
    // A command of the category Learned, for these tests only (no production one exists yet).
    public class WhistleCommand : ICommand
    {
        public string[] CommandKeywords { get => new[] { "whistle" }; }
        public CommandCategories CommandCategory { get => CommandCategories.Learned; }
        public string HelpText { get => "Whistles a tune.\r\n \r\nSyntax: whistle"; }
        public object[] ParseCommand(Living commandIssuer, string input) { return new object[0]; }
        public void DoCommand(Living commandIssuer, object[] commandArgs) { commandIssuer.ReceiveMessage("You whistle."); }
    }

    // Learned commands: the stored list, matching only through the living's own list, commands, help and the teach command. No Mongo.
    public class LearnedCommandTests
    {
        private static readonly WhistleCommand Whistle = new WhistleCommand();
        private static readonly AnonymousCommand Wave = new AnonymousCommand
        {
            CommandKeywords = new[] { "wave" },
            HelpText = "Waves.",
            ParseCommandHandler = (issuer, input) => new object[0],
            DoCommandHandler = (issuer, args) => { }
        };

        private class Witness : Player
        {
            public readonly List<string> Messages = new List<string>();
            public Witness(World world, string name, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo)
            {
                Id = "p." + name;
                PlayerName = name;
                NameKey = name;
                ShortDescription = name;
            }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private static World NewWorld(params Player[] players)
        {
            World world = TestWorld.Create(players);
            var all = new List<ICommand> { Whistle, Wave, new CommandsCommand(world), new HelpCommand(), new TeachCommand(world) };
            world.AllCommands = new CommandSource(all);
            world.DefaultCommands = new CommandSource(new List<ICommand> { Wave, all[2], all[3] });
            world.CreatorCommands = new CommandSource(new List<ICommand> { all[4] });
            world.AdminCommands = new CommandSource();
            return world;
        }

        private static Witness Add(World world, string name, FakePlayerRepo repo = null)
        {
            var player = new Witness(world, name, repo ?? new FakePlayerRepo());
            world.Players.Add(player);
            return player;
        }

        private static void Say(Living living, string line)
        {
            ICommand command = living.ResolveCommand(line);
            if (command == null) { living.ReceiveMessage("Command not recognized."); return; }
            command.DoCommand(living, command.ParseCommand(living, line));
        }

        // ---- stored shape ----

        [Fact]
        public void APlayerAndAnNpcStoreTheirKnownCommandsInOrderUnderKnownCommands()
        {
            var ann = new Player(null, null, null) { Id = "p1", PlayerName = "Ann", KnownCommands = new[] { "whistle", "hide" } };
            var guard = new NPC(null) { Id = "n1", KnownCommands = new[] { "hide" } };

            Assert.Equal(new BsonArray { "whistle", "hide" }, ann.ToBsonDocument()["KnownCommands"]);
            Assert.Equal(new BsonArray { "hide" }, guard.ToBsonDocument()["KnownCommands"]);
        }

        [Fact]
        public void AStoredPlayerDocumentLoadsItsKnownCommands_AndOneWithNoneStoredHasAnEmptyList()
        {
            BsonDocument golden = new Player(null, null, null) { Id = "p1", PlayerName = "Ann" }.ToBsonDocument();
            golden["KnownCommands"] = new BsonArray { "whistle", "hide" };
            Assert.Equal(new[] { "whistle", "hide" }, BsonSerializer.Deserialize<Player>(golden).KnownCommands);

            golden.Remove("KnownCommands");
            Assert.Empty(BsonSerializer.Deserialize<Player>(golden).KnownCommands);

            golden["KnownCommands"] = BsonNull.Value;
            Assert.Empty(BsonSerializer.Deserialize<Player>(golden).KnownCommands);
        }

        [Fact]
        public void AStoredNpcDocumentLoadsItsKnownCommands_AndOneWithNoneStoredHasAnEmptyList()
        {
            BsonDocument golden = new NPC(null) { Id = "n1" }.ToBsonDocument();
            golden["KnownCommands"] = new BsonArray { "hide" };
            Assert.Equal(new[] { "hide" }, BsonSerializer.Deserialize<NPC>(golden).KnownCommands);

            golden.Remove("KnownCommands");
            Assert.Empty(BsonSerializer.Deserialize<NPC>(golden).KnownCommands);
        }

        [Fact]
        public void TheKnownCommandsOfASavedPlayerSurviveARestart()
        {
            var repo = new FakePlayerRepo();
            World world = NewWorld();
            Witness ann = Add(world, "ann", repo);
            TeachCommand.AddKnownCommand(ann, "whistle");
            Assert.True(ann.Save(true));

            Player reloaded = BsonSerializer.Deserialize<Player>(repo.Docs["p.ann"]);

            Assert.Equal(new[] { "whistle" }, reloaded.KnownCommands);
        }

        [Fact]
        public void LearningAWordAlreadyKnownChangesNothing_AndTheListKeepsItsOrder()
        {
            var living = new NPC(null);
            Assert.True(TeachCommand.AddKnownCommand(living, "hide"));
            Assert.True(TeachCommand.AddKnownCommand(living, "whistle"));
            Assert.False(TeachCommand.AddKnownCommand(living, "hide"));
            Assert.Equal(new[] { "hide", "whistle" }, living.KnownCommands);
        }

        // ---- matching ----

        [Fact]
        public void ALearnedCommandIsFoundOnlyByALivingThatKnowsIt_Creators_AndAdminsToo()
        {
            World world = NewWorld();
            Witness thief = Add(world, "thief");
            TeachCommand.AddKnownCommand(thief, "whistle");
            Witness wizard = Add(world, "wizard");
            Witness creator = Add(world, "creator");
            creator.Roles.Creator = true;
            Witness admin = Add(world, "admin");
            admin.Roles.Creator = true;
            admin.Roles.Admin = true;

            Assert.Same(Whistle, thief.ResolveCommand("whistle"));
            foreach (Witness other in new[] { wizard, creator, admin })
            {
                Assert.Null(other.ResolveCommand("whistle"));
                Say(other, "whistle");
                Assert.Equal("Command not recognized.", other.Messages.Last());
            }
        }

        [Fact]
        public void ALearnedCommandNeverComesFromTheDefaultCommands()
        {
            World world = NewWorld();
            Assert.DoesNotContain("whistle", world.DefaultCommands.Commands.Keys);
            Assert.DoesNotContain("whistle", world.CreatorCommands.Commands.Keys);
            Assert.Contains("whistle", world.AllCommands.LearnedKeywords());
            Assert.DoesNotContain("wave", world.AllCommands.LearnedKeywords());
        }

        // ---- commands ----

        [Fact]
        public void CommandsListsWhatTheLivingKnowsAndNeverAWordItDoesNotKnow()
        {
            World world = NewWorld();
            Witness thief = Add(world, "thief");
            TeachCommand.AddKnownCommand(thief, "whistle");
            Witness wizard = Add(world, "wizard");

            Say(thief, "commands");
            Say(wizard, "commands");

            string forThief = thief.Messages.Last();
            Assert.Contains("Learned Commands:\r\n\r\nwhistle (0/1000)", forThief);
            Assert.Contains("Default Commands:", forThief);
            string forWizard = wizard.Messages.Last();
            Assert.DoesNotContain("whistle", forWizard);
            Assert.DoesNotContain("Learned Commands", forWizard);
            Assert.Contains("Default Commands:", forWizard);
        }

        [Fact]
        public void ALearnedCommandWithAPartialScoreShowsItOutOf1000_AtTheTop()
        {
            World world = NewWorld();
            Witness thief = Add(world, "thief");
            TeachCommand.AddKnownCommand(thief, "whistle");
            thief.Mastery.Set("whistle", 340);

            Say(thief, "commands");

            string text = thief.Messages.Last();
            Assert.StartsWith("Learned Commands:\r\n\r\nwhistle (340/1000)\r\n\r\nDefault Commands:", text);
        }

        [Fact]
        public void ALearnedCommandAt1000ShowsMastered()
        {
            World world = NewWorld();
            Witness thief = Add(world, "thief");
            TeachCommand.AddKnownCommand(thief, "whistle");
            thief.Mastery.Set("whistle", 1000);

            Say(thief, "commands");

            Assert.Contains("Learned Commands:\r\n\r\nwhistle (mastered)\r\n\r\n", thief.Messages.Last());
            Assert.DoesNotContain("1000", thief.Messages.Last());
        }

        [Fact]
        public void SeveralLearnedCommandsAreListedInTheOrderTaughtEachWithItsOwnScore()
        {
            World world = NewWorld();
            Witness thief = Add(world, "thief");
            TeachCommand.AddKnownCommand(thief, "hide");
            TeachCommand.AddKnownCommand(thief, "whistle");
            thief.Mastery.Set("whistle", 5);

            Say(thief, "commands");

            Assert.StartsWith("Learned Commands:\r\n\r\nhide (0/1000) and whistle (5/1000)\r\n\r\n", thief.Messages.Last());
        }

        [Fact]
        public void AMasteryForACommandTheLivingDoesNotKnowIsNotShown()
        {
            World world = NewWorld();
            Witness thief = Add(world, "thief");
            TeachCommand.AddKnownCommand(thief, "whistle");
            thief.Mastery.Set("fireball", 700);
            Witness wizard = Add(world, "wizard");
            wizard.Mastery.Set("fireball", 700);

            Say(thief, "commands");
            Say(wizard, "commands");

            Assert.DoesNotContain("fireball", thief.Messages.Last());
            Assert.DoesNotContain("fireball", wizard.Messages.Last());
            Assert.DoesNotContain("Learned Commands", wizard.Messages.Last());
        }

        [Fact]
        public void TheLearnedSectionStaysFirstForACreatorWithItemCommands_AndTheOtherSectionsAreAsBefore()
        {
            World world = NewWorld();
            Witness plain = Add(world, "plain");
            plain.Roles.Creator = true;
            plain.Inventory.Add(new Wand { Id = "i.wand", ShortDescription = "wand of missiles", Handles = new List<string> { "wand" }, Plurals = new List<string>(), Uses = 1, MaxUses = 1 });
            Witness thief = Add(world, "thief");
            thief.Roles.Creator = true;
            thief.Inventory.Add(new Wand { Id = "i.wand2", ShortDescription = "wand of missiles", Handles = new List<string> { "wand" }, Plurals = new List<string>(), Uses = 1, MaxUses = 1 });
            TeachCommand.AddKnownCommand(thief, "whistle");
            thief.Mastery.Set("whistle", 340);

            Say(plain, "commands");
            Say(thief, "commands");

            string withoutLearned = plain.Messages.Last();
            string withLearned = thief.Messages.Last();
            Assert.StartsWith("Item Commands:", withoutLearned);
            Assert.StartsWith("Learned Commands:\r\n\r\nwhistle (340/1000)\r\n\r\n", withLearned);
            Assert.True(withLearned.IndexOf("Item Commands:") < withLearned.IndexOf("Default Commands:"));
            Assert.True(withLearned.IndexOf("Default Commands:") < withLearned.IndexOf("Creator Commands:"));
            // Everything after the learned section is exactly what a living with no learned commands gets.
            Assert.Equal(withoutLearned, withLearned.Substring(withLearned.IndexOf("Item Commands:")));
        }

        [Fact]
        public void CommandsForACreatorDoesNotNameALearnedCommandTheyDoNotKnow()
        {
            World world = NewWorld();
            Witness creator = Add(world, "creator");
            creator.Roles.Creator = true;

            Say(creator, "commands");

            Assert.DoesNotContain("whistle", creator.Messages.Last());
            Assert.Contains("teach", creator.Messages.Last());
        }

        // ---- help ----

        [Fact]
        public void HelpForALearnedCommandTheLivingDoesNotKnowAnswersAsForAnUnknownWord()
        {
            World world = NewWorld();
            Witness thief = Add(world, "thief");
            TeachCommand.AddKnownCommand(thief, "whistle");
            Witness wizard = Add(world, "wizard");

            Say(thief, "help whistle");
            Say(wizard, "help whistle");
            Say(wizard, "help nonsuchword");
            var control = new List<string>(wizard.Messages);

            Assert.Contains("Whistles a tune.", thief.Messages.Last());
            Assert.Equal(new List<string>(), control); // an unknown word, and so the learned word, gets no help text at all
            Assert.DoesNotContain(wizard.Messages, m => m.Contains("whistle") || m.Contains("Whistles"));
        }

        // ---- teach ----

        [Fact]
        public void TeachAddsTheWordSavesThePlayerAndTellsBoth()
        {
            var repo = new FakePlayerRepo();
            World world = NewWorld();
            Witness creator = Add(world, "cris");
            creator.Roles.Creator = true;
            Witness ann = Add(world, "ann", repo);

            Say(creator, "teach Ann whistle");

            Assert.Equal(new[] { "whistle" }, ann.KnownCommands);
            Assert.Equal("You have learned the whistle command.", ann.Messages.Last());
            Assert.Equal("ann has learned the whistle command.", creator.Messages.Last());
            Assert.Equal(new BsonArray { "whistle" }, repo.Docs["p.ann"]["KnownCommands"]);
            Assert.Same(Whistle, ann.ResolveCommand("whistle"));
        }

        [Fact]
        public void TeachRefusesAWordThatIsNotALearnedCommand()
        {
            World world = NewWorld();
            Witness creator = Add(world, "cris");
            creator.Roles.Creator = true;
            Witness ann = Add(world, "ann");

            Say(creator, "teach ann wave");
            Assert.Equal("There is no learned command called wave.", creator.Messages.Last());
            Say(creator, "teach ann nonsuchword");
            Assert.Equal("There is no learned command called nonsuchword.", creator.Messages.Last());

            Assert.Empty(ann.KnownCommands);
            Assert.Empty(ann.Messages);
        }

        [Fact]
        public void TeachRefusesAPlayerWhoIsNotOnline()
        {
            World world = NewWorld();
            Witness creator = Add(world, "cris");
            creator.Roles.Creator = true;

            Say(creator, "teach nobody whistle");

            Assert.Equal("nobody is not online. Only online players can be taught.", creator.Messages.Last());
        }

        [Fact]
        public void TeachingWhatThePlayerAlreadyKnowsSaysSoAndDoesNotTellThePlayerAgain()
        {
            World world = NewWorld();
            Witness creator = Add(world, "cris");
            creator.Roles.Creator = true;
            Witness ann = Add(world, "ann");
            TeachCommand.AddKnownCommand(ann, "whistle");

            Say(creator, "teach ann whistle");

            Assert.Equal("ann already knows the whistle command.", creator.Messages.Last());
            Assert.Equal(new[] { "whistle" }, ann.KnownCommands);
            Assert.Empty(ann.Messages);
        }

        [Theory]
        [InlineData("teach")]
        [InlineData("teach ann")]
        [InlineData("teach ann whistle extra")]
        public void TeachWithTheWrongNumberOfWordsShowsTheSyntax(string line)
        {
            World world = NewWorld();
            Witness creator = Add(world, "cris");
            creator.Roles.Creator = true;
            Witness ann = Add(world, "ann");

            Say(creator, line);

            Assert.Equal("Syntax: teach <player name> <command word>", creator.Messages.Last());
            Assert.Empty(ann.KnownCommands);
        }

        [Fact]
        public void TeachIsACreatorCommandAndAPlayerWhoIsNotACreatorDoesNotFindIt()
        {
            World world = NewWorld();
            Witness ann = Add(world, "ann");

            Assert.Null(ann.ResolveCommand("teach ann whistle"));
            Assert.Equal(CommandCategories.Creator, new TeachCommand(world).CommandCategory);
        }
    }
}
