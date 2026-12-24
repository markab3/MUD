using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Data;
using MUD.Core.GameObjects;
using MUD.Core.Repositories;
using MUD.CoreApi;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-24 #2: account and session commands of a logged-in player: score, save, quit, term, help, commands, chpwd
    // (specs/SESSION_API.md, GAME_LOOP.md 8.4 for logout, the HelpText of each command). A typed line goes into Player.DataReceivedHandler of real
    // Players attached to a recording front end sink (the same sink the telnet host is behind), in real Rooms of a real World. The pre-login steps
    // (login, create character) are covered by LoginSessionTests, CoreLoginApiTests and RetiredLoginTests and are not repeated here.
    // Cases are listed in docs/integration-tests/account-and-session.md (ids AS-nn are in the test comments). No Mongo, no network.
    [Collection("World construction")]
    public class AccountAndSessionIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private sealed class TestWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        // The front end of one session: records what the player is shown (output and prompts), echo changes, terminal pushes, close and end.
        private sealed class RecordingSink : IFrontEndSink
        {
            public readonly List<string> Events = new List<string>();
            public readonly List<string> Shown = new List<string>();
            public readonly List<string> Terminals = new List<string>();
            public readonly List<SessionEndReason> Ended = new List<SessionEndReason>();
            public int Closes;
            public void Output(SessionId id, OutputChannel channel, string markupText, bool flush) { Shown.Add(markupText); Events.Add("out:" + markupText); }
            public void SetEchoHidden(SessionId id, bool hidden) { Events.Add(hidden ? "echo-off" : "echo-on"); }
            public void Prompt(SessionId id, string text) { Shown.Add(text); Events.Add("prompt:" + text); }
            public void Close(SessionId id, string farewellMarkup, bool flush) { Closes++; Events.Add("close"); }
            public void SetTerminal(SessionId id, string terminalName) { Terminals.Add(terminalName); }
            public void SessionEnded(SessionId id, SessionEndReason reason) { Ended.Add(reason); Events.Add("ended:" + reason); }
            public string All { get { return string.Join("\n", Shown); } }
        }

        private class AccountPlayer : Player
        {
            public readonly FakePlayerRepo Repo;
            public readonly RecordingSink Sink;
            public AccountPlayer(World world, CommandQueue queue, FakePlayerRepo repo, RecordingSink sink) : base(world, queue, repo) { Repo = repo; Sink = sink; }
        }

        private class Scene
        {
            public TestWorld World;
            public Room Hall;
            public AccountPlayer Ann, Bob;
        }

        private static CommandQueue WorldQueue(World world)
        {
            return (CommandQueue)typeof(World).GetField("_commandQueue", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(world);
        }

        private AccountPlayer Join(Scene s, string name, string password = "oldsecret")
        {
            var sink = new RecordingSink();
            var repo = new FakePlayerRepo();
            var p = new AccountPlayer(s.World, WorldQueue(s.World), repo, sink)
            {
                Id = "p." + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), ShortDescription = name, Race = "elf",
                KnownCommands = new string[0], Password = password
            };
            p.Attach(new SessionId("s." + name.ToLower()), sink, "5.6.7.8");
            s.Hall.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = s.Hall; p.CurrentLocationId = s.Hall.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            repo.Insert(p); // a stored character: saves are field-level
            return p;
        }

        private Scene NewScene()
        {
            var s = new Scene { World = new TestWorld(_clock) };
            s.World.LoginThrottle = new LoginThrottle(3, TimeSpan.FromMinutes(5));
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A fine hall." };
            s.World.Rooms[s.Hall.Id] = s.Hall;
            s.Ann = Join(s, "Ann"); s.Bob = Join(s, "Bob");
            Clear(s);
            return s;
        }

        private static void Clear(Scene s) { foreach (var p in new[] { s.Ann, s.Bob }) { p.Sink.Shown.Clear(); p.Sink.Events.Clear(); } }

        private static void Type(AccountPlayer p, string line) { p.DataReceivedHandler(null, line); }

        private static Player Reload(AccountPlayer p) { return BsonSerializer.Deserialize<Player>(p.Repo.Docs[p.Id]); }

        // ---- score ----

        // AS-01
        [Fact]
        public void Score_ShowsNameRaceGuildExperienceScoresAndCondition_AndTellsNobodyElse()
        {
            var s = NewScene();
            s.Ann.Guild = "thieves"; s.Ann.Experience = 1234;
            Type(s.Ann, "score");
            string text = s.Ann.Sink.Shown.Single();
            Assert.StartsWith("Score for Ann\r\n", text);
            Assert.Contains("Race: elf", text);
            Assert.Contains("Guild: thieves", text);
            Assert.Contains("Experience: 1234", text);
            Assert.Contains("Strength: " + s.Ann.Strength + "  Dexterity: " + s.Ann.Dexterity + "  Intelligence: " + s.Ann.Intelligence, text);
            Assert.Contains("Wisdom: " + s.Ann.Wisdom + "  Constitution: " + s.Ann.Constitution + "  Charisma: " + s.Ann.Charisma, text);
            Assert.Contains("Health: " + s.Ann.Health + "/" + s.Ann.MaxHealth + " (", text);
            Assert.Contains("Fatigue: " + s.Ann.Stamina + "/" + s.Ann.MaxStamina + " (", text);
            Assert.Contains("Alacrity: " + s.Ann.Alacrity + "/" + s.Ann.MaxAlacrity + " (", text);
            Assert.Contains("Coins: none", text);
            Assert.Empty(s.Bob.Sink.Shown);
        }

        // AS-02
        [Fact]
        public void Score_WithoutGuildOrRace_SaysNone_AndAfterCoinsAreCarried_ShowsThem()
        {
            var s = NewScene();
            s.Ann.Race = null;
            Type(s.Ann, "score");
            string text = s.Ann.Sink.Shown.Single();
            Assert.Contains("Race: none", text);
            Assert.Contains("Guild: none", text);
            Assert.Contains("Experience: 0", text);
            s.Ann.Sink.Shown.Clear();

            s.Ann.Purse.Contents.Add(new Coins(25));
            Type(s.Ann, "score");
            text = s.Ann.Sink.Shown.Single();
            Assert.DoesNotContain("Coins: none", text);
            Assert.Contains("Coins: ", text);
            Assert.Contains("25", text.Substring(text.IndexOf("Coins: ", StringComparison.Ordinal)));
            Assert.Contains("Health: " + s.Ann.Health + "/" + s.Ann.MaxHealth + " (100%)", text); // unwounded
        }

        // ---- save ----

        // AS-03
        [Fact]
        public void Save_WritesTheCharacterToTheStore_AfterEveryChange_AndSaysSaving_AndTellsNobodyElse()
        {
            var s = NewScene();
            s.Ann.Experience = 77;
            Type(s.Ann, "save");
            Assert.Equal("%^Bold%^%^Yellow%^Saving...%^Reset%^", s.Ann.Sink.Shown.Single());
            Assert.Equal(77, Reload(s.Ann).Experience);
            Assert.Empty(s.Bob.Sink.Shown);

            s.Ann.Experience = 99; s.Ann.Guild = "thieves";
            Type(s.Ann, "save");
            Player loaded = Reload(s.Ann);
            Assert.Equal(99, loaded.Experience);
            Assert.Equal("thieves", loaded.Guild);
            Assert.Equal("Ann", loaded.PlayerName);
            Assert.Equal("oldsecret", loaded.Password); // an ordinary save does not touch the password
        }

        // AS-04
        [Fact]
        public void Save_StoresTheLocationAndCarriedItems_SoALaterLoginFindsThem()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(new InventoryItem { ShortDescription = "brass key", Handles = new List<string> { "key" }, Plurals = new List<string>() });
            Type(s.Ann, "save");
            Player loaded = Reload(s.Ann);
            Assert.Equal("t.hall", loaded.CurrentLocationId);
            Assert.Equal("brass key", Assert.Single(loaded.Inventory).ShortDescription);
        }

        // ---- quit ----

        // AS-05
        [Fact]
        public void Quit_SaysFarewell_SavesOnce_LeavesTheWorld_TellsTheOthers_ClosesTheSession_AndEndsItAsQuit()
        {
            var s = NewScene();
            s.Ann.Experience = 5;
            Type(s.Ann, "quit");
            Assert.Equal("Thanks for playing!", s.Ann.Sink.Shown.Single());
            Assert.Equal(PlayerConnectionStatuses.Offline, s.Ann.ConnectionStatus);
            Assert.DoesNotContain(s.Ann, s.World.Players);
            Assert.DoesNotContain(s.Ann, s.Hall.Occupants);
            Assert.Contains("Ann leaves the game.", s.Bob.Sink.All);
            Assert.Contains("Ann left Planar Realms", s.Bob.Sink.All);
            Assert.Equal(1, s.Ann.Sink.Closes);
            Assert.Equal(new[] { SessionEndReason.Quit }, s.Ann.Sink.Ended);
            Assert.Equal(5, Reload(s.Ann).Experience); // the final save
            Assert.Equal(1, s.Ann.Repo.FieldUpdateCount);
            Assert.Contains(s.Bob, s.World.Players);
        }

        // AS-06
        [Fact]
        public void Quit_TypedTwice_OnlySavesAndClosesOnce()
        {
            var s = NewScene();
            Type(s.Ann, "quit");
            Type(s.Ann, "quit");
            Assert.Equal(1, s.Ann.Sink.Closes);
            Assert.Single(s.Ann.Sink.Ended);
            Assert.Equal(1, s.Ann.Repo.FieldUpdateCount);
            Assert.Single(s.Ann.Sink.Shown.Where(m => m == "Thanks for playing!"));
        }

        // AS-07
        [Fact]
        public void Quit_InAFight_EndsTheFightForBoth()
        {
            var s = NewScene();
            Type(s.Ann, "attack bob");
            Assert.NotEmpty(s.World.Combat.FightsOf(s.Ann));
            Type(s.Ann, "quit");
            Assert.Empty(s.World.Combat.FightsOf(s.Ann));
            Assert.Empty(s.World.Combat.FightsOf(s.Bob));
        }

        // AS-08
        [Fact]
        public void Quit_InTheMiddleOfAPasswordPrompt_DropsThePrompt_AndNothingIsChanged()
        {
            var s = NewScene();
            Type(s.Ann, "chpwd");
            Assert.True(s.Ann.HasPrompt);
            s.Ann.Quit();
            Assert.False(s.Ann.HasPrompt);
            Assert.Equal("oldsecret", s.Ann.Password);
            Assert.Equal("oldsecret", Reload(s.Ann).Password);
        }

        // ---- term ----

        // AS-10
        [Fact]
        public void Term_WithoutArgument_ShowsTheCurrentTerminal()
        {
            var s = NewScene();
            s.Ann.SelectedTerm = "mudlet";
            Type(s.Ann, "term");
            Assert.Equal("Terminal currently set to: mudlet", s.Ann.Sink.Shown.Single());
        }

        // AS-11
        [Fact]
        public void Term_SetsTheTerminal_PushesItToTheFrontEnd_AndSavesIt_AlsoWhenTypedInCapitalsOrAsTerminal()
        {
            var s = NewScene();
            s.Ann.Sink.Terminals.Clear();
            Type(s.Ann, "term ansi");
            Assert.Equal("Terminal type set to ansi.", s.Ann.Sink.Shown.Single());
            Assert.Equal("ansi", s.Ann.SelectedTerm);
            Assert.Equal(new[] { "ansi" }, s.Ann.Sink.Terminals);
            s.Ann.Sink.Shown.Clear();
            Type(s.Ann, "terminal MUDLET");
            Assert.Equal("Terminal type set to mudlet.", s.Ann.Sink.Shown.Single());
            Assert.Equal(new[] { "ansi", "mudlet" }, s.Ann.Sink.Terminals);
            Type(s.Ann, "save");
            Assert.Equal("mudlet", Reload(s.Ann).SelectedTerm);
            Assert.Empty(s.Bob.Sink.Shown);
        }

        // AS-12
        [Fact]
        public void Term_UnknownType_IsRefused_AndNothingChanges()
        {
            var s = NewScene();
            s.Ann.SelectedTerm = "ansi";
            s.Ann.Sink.Terminals.Clear();
            Type(s.Ann, "term vt100");
            Assert.Equal("Terminal type vt100 not recognized. Current types include: ansi, default, gmud and mudlet", s.Ann.Sink.Shown.Single());
            Assert.Equal("ansi", s.Ann.SelectedTerm);
            Assert.Empty(s.Ann.Sink.Terminals);
        }

        // AS-13
        [Fact]
        public void Term_ChoiceIsPushedToTheFrontEndAgain_WhenTheStoredPlayerLogsInOnANewSession()
        {
            var s = NewScene();
            Type(s.Ann, "term gmud");
            Type(s.Ann, "save");
            Player loaded = Reload(s.Ann);
            var sink = new RecordingSink();
            loaded.Attach(new SessionId("s.ann2"), sink, "5.6.7.8");
            Assert.Equal(new[] { "gmud" }, sink.Terminals);
        }

        // ---- help ----

        // AS-20
        [Fact]
        public void Help_WithoutArgument_AsksWhatYouNeed()
        {
            var s = NewScene();
            Type(s.Ann, "help");
            Assert.Equal("What did you need help with?", s.Ann.Sink.Shown.Single());
        }

        // AS-21
        [Theory]
        [InlineData("help save", "Syntax: save")]
        [InlineData("help quit", "Syntax: quit")]
        [InlineData("help score", "Syntax: score")]
        [InlineData("help term", "Syntax: term <terminal type>")]
        [InlineData("help terminal", "Syntax: term <terminal type>")]
        [InlineData("help commands", "Syntax: commands")]
        [InlineData("help chpwd", "Syntax: chpwd")]
        [InlineData("help help", "Syntax: help <command>")]
        [InlineData("help look", "Syntax: ")]
        [InlineData("help attack", "Syntax: ")]
        public void Help_ForADefaultCommand_ShowsItsHelpTextInTheHelpFrame(string line, string expected)
        {
            var s = NewScene();
            Type(s.Ann, line);
            string text = s.Ann.Sink.Shown.Single();
            Assert.Contains("Help System", text);
            Assert.Contains(expected, text);
            Assert.Empty(s.Bob.Sink.Shown);
        }

        // AS-22
        [Fact]
        public void Help_TermHelp_ListsTheTerminalTypes()
        {
            var s = NewScene();
            Type(s.Ann, "help term");
            Assert.Contains("Current types include: ansi, default, gmud and mudlet", s.Ann.Sink.Shown.Single());
        }

        // AS-23
        [Fact]
        public void Help_ForAnUnknownCommand_SaysNothing_AsDocumented()
        {
            // specs/ARCHITECTURE_V2.md: help resolves the word through ResolveCommand, so a word that does not resolve (unknown, or a learned command
            // the living does not know) "answers exactly as an unknown word (nothing is said)". A first run expected a message here: wrong expectation.
            var s = NewScene();
            Type(s.Ann, "help nonesuchcommand");
            Assert.Empty(s.Ann.Sink.Shown);
            Assert.Empty(s.Bob.Sink.Shown);
        }

        // AS-24
        [Fact]
        public void Help_ForACreatorCommand_IsOnlyForACreator()
        {
            var s = NewScene();
            Type(s.Ann, "help build");
            string plain = s.Ann.Sink.All;
            Assert.DoesNotContain("Help System", plain);
            s.Ann.Roles.Creator = true;
            s.Ann.Sink.Shown.Clear();
            Type(s.Ann, "help build");
            Assert.Contains("Help System", s.Ann.Sink.All);
        }

        // ---- commands ----

        // AS-30
        [Fact]
        public void Commands_ForAPlayer_ListsTheDefaultCommands_AndNoCreatorOrAdminCommands()
        {
            var s = NewScene();
            Type(s.Ann, "commands");
            string text = s.Ann.Sink.Shown.Single();
            Assert.Contains("Default Commands:", text);
            foreach (string word in new[] { "look", "say", "score", "save", "quit", "term", "help", "commands", "chpwd", "attack", "get", "drop" })
            {
                Assert.Contains(word, text);
            }
            Assert.DoesNotContain("Learned Commands:", text);
            Assert.DoesNotContain("Item Commands:", text);
            Assert.DoesNotContain("Creator Commands:", text);
            Assert.DoesNotContain("Admin Commands:", text);
        }

        // AS-31
        [Fact]
        public void Commands_ForACreatorAndAnAdmin_AddTheirSections()
        {
            var s = NewScene();
            s.Ann.Roles.Creator = true;
            Type(s.Ann, "commands");
            string text = s.Ann.Sink.Shown.Single();
            Assert.Contains("Creator Commands:", text);
            Assert.Contains("build", text);
            Assert.DoesNotContain("Admin Commands:", text);
            s.Ann.Sink.Shown.Clear();
            s.Ann.Roles.Admin = true;
            Type(s.Ann, "commands");
            text = s.Ann.Sink.Shown.Single();
            Assert.Contains("Creator Commands:", text);
            Assert.Contains("Admin Commands:", text);
        }

        // AS-32
        [Fact]
        public void Commands_ListsLearnedCommandsFirst_WithTheirMastery()
        {
            var s = NewScene();
            s.Ann.KnownCommands = new[] { "hide", "pick-pocket" };
            s.Ann.Mastery.Set("hide", 340); s.Ann.Mastery.Set("pick-pocket", 1000);
            Type(s.Ann, "commands");
            string text = s.Ann.Sink.Shown.Single();
            Assert.StartsWith("Learned Commands:\r\n\r\nhide (340/1000) and pick-pocket (mastered)", text);
            Assert.True(text.IndexOf("Learned Commands:", StringComparison.Ordinal) < text.IndexOf("Default Commands:", StringComparison.Ordinal));
        }

        // ---- chpwd ----

        private static void SetUpThrottle(Scene s, int max) { s.World.LoginThrottle = new LoginThrottle(max, TimeSpan.FromMinutes(5)); }

        // AS-40
        [Fact]
        public void Chpwd_FullFlow_ChangesAndStoresThePassword_PromptsHiddenAndNeverShowsAPassword()
        {
            var s = NewScene();
            Type(s.Ann, "chpwd");
            Assert.Equal(new[] { "echo-off", "prompt:Current password: " }, s.Ann.Sink.Events);
            Type(s.Ann, "oldsecret");
            Assert.Equal("prompt:New password: ", s.Ann.Sink.Events.Last());
            Type(s.Ann, "brandnew1");
            Assert.Equal("prompt:Confirm new password: ", s.Ann.Sink.Events.Last());
            Type(s.Ann, "brandnew1");
            Assert.Equal("out:" + PasswordChangeFlow.SuccessMessage, s.Ann.Sink.Events.Last());
            Assert.False(s.Ann.HasPrompt);
            Assert.Equal("brandnew1", s.Ann.Password);
            Assert.Equal("brandnew1", s.Ann.Repo.Docs["p.ann"]["Password"].AsString); // the store: a later login with the new password works
            Assert.DoesNotContain("oldsecret", s.Ann.Sink.All);
            Assert.DoesNotContain("brandnew1", s.Ann.Sink.All);
            // echo is hidden while each of the three passwords is typed and restored after each
            Assert.Equal(new[] { "echo-off", "echo-on", "echo-off", "echo-on", "echo-off", "echo-on" }, s.Ann.Sink.Events.Where(e => e.StartsWith("echo")).ToArray());
        }

        // AS-41
        [Fact]
        public void Chpwd_WithTheNewPasswordTypedOnTheCommandLine_IsWarned_AndTheArgumentIsNotUsed()
        {
            var s = NewScene();
            Type(s.Ann, "chpwd brandnew1");
            Assert.Contains("Do not type a password on the command line. You will be prompted for it.", s.Ann.Sink.Shown);
            Assert.True(s.Ann.HasPrompt);
            Assert.Equal("oldsecret", s.Ann.Password);
            Assert.DoesNotContain("brandnew1", s.Ann.Sink.All);
        }

        // AS-42
        [Fact]
        public void Chpwd_LinesTypedAtAPrompt_AreNotCommands_AndTheRoomHearsNothing()
        {
            var s = NewScene();
            Type(s.Ann, "chpwd");
            Type(s.Ann, "say oldsecret");   // would be a say if it were resolved as a command
            Assert.Empty(s.Bob.Sink.Shown);
            Assert.Equal("Password not changed.", s.Ann.Sink.Shown.Last());
            Assert.False(s.Ann.HasPrompt);
            Assert.Equal("oldsecret", s.Ann.Password);
        }

        // AS-43
        [Fact]
        public void Chpwd_WrongCurrentPassword_ChangesNothing_AndRepeatedFailuresBlockIt()
        {
            var s = NewScene();
            SetUpThrottle(s, 3);
            for (int i = 0; i < 3; i++)
            {
                Type(s.Ann, "chpwd"); Type(s.Ann, "wrong");
                Assert.Equal(WrongText, s.Ann.Sink.Shown.Last());
            }
            s.Ann.Sink.Shown.Clear();
            Type(s.Ann, "chpwd");
            Assert.Equal(PasswordChangeFlow.BlockedMessage, s.Ann.Sink.Shown.Single());
            Assert.False(s.Ann.HasPrompt);
            Assert.Equal("oldsecret", s.Ann.Password);
        }

        private const string WrongText = PasswordChangeFlow.WrongCurrentMessage;

        // AS-44
        [Fact]
        public void Chpwd_RefusalsOfTheNewPassword_KeepTheOldOne()
        {
            var s = NewScene();
            string[][] attempts =
            {
                new[] { "short", "short" },            // too short
                new[] { "oldsecret", "oldsecret" },    // same as the current one
                new[] { "brandnew1", "different1" },   // confirmation does not match
            };
            string[] messages =
            {
                "Passwords must be", PasswordChangeFlow.SameMessage, PasswordChangeFlow.MismatchMessage,
            };
            for (int i = 0; i < attempts.Length; i++)
            {
                Type(s.Ann, "chpwd"); Type(s.Ann, "oldsecret"); Type(s.Ann, attempts[i][0]);
                if (i == 2) { Type(s.Ann, attempts[i][1]); }
                Assert.Contains(messages[i], s.Ann.Sink.Shown.Last());
                Assert.False(s.Ann.HasPrompt);
                Assert.Equal("oldsecret", s.Ann.Password);
                Assert.Equal("oldsecret", s.Ann.Repo.Docs["p.ann"]["Password"].AsString);
            }
        }

        // AS-45
        [Fact]
        public void Chpwd_APasswordChangedOnTheWebsiteMeanwhile_IsTheCurrentOne_AndASaveDoesNotRevertIt()
        {
            var s = NewScene();
            s.Ann.Repo.Docs["p.ann"]["Password"] = "fromtheweb1";   // the website wrote the store
            Type(s.Ann, "save");                                    // an ordinary save must not put the old one back
            Assert.Equal("fromtheweb1", s.Ann.Repo.Docs["p.ann"]["Password"].AsString);
            Type(s.Ann, "chpwd"); Type(s.Ann, "oldsecret");
            Assert.Equal("Password not changed.", s.Ann.Sink.Shown.Last());
            Type(s.Ann, "chpwd"); Type(s.Ann, "fromtheweb1"); Type(s.Ann, "brandnew1"); Type(s.Ann, "brandnew1");
            Assert.Equal(PasswordChangeFlow.SuccessMessage, s.Ann.Sink.Shown.Last());
            Assert.Equal("brandnew1", s.Ann.Repo.Docs["p.ann"]["Password"].AsString);
        }

        // AS-46
        [Fact]
        public void Chpwd_ForACharacterNotYetStored_StoresItWhole()
        {
            var s = NewScene();
            s.Ann.Repo.Docs.Remove("p.ann");   // nothing stored: the field-level write finds nothing and the whole write is what is tried (fake accepts it)
            Type(s.Ann, "chpwd"); Type(s.Ann, "oldsecret"); Type(s.Ann, "brandnew1"); Type(s.Ann, "brandnew1");
            Assert.Equal(PasswordChangeFlow.SuccessMessage, s.Ann.Sink.Shown.Last());
            Assert.Equal("brandnew1", s.Ann.Repo.Docs["p.ann"]["Password"].AsString); // a character that was never stored is stored whole
        }
    }
}
