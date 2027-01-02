using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Google.Protobuf;
using MUD.Contracts;
using MUD.Core;
using MUD.Core.Administration;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Modules;
using MUD.CoreApi;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass "Command catalogue" (docs/integration-tests/command-catalogue.md, cases CC-xx). The catalogue is checked against the REAL command set of a
    // real World (every command the dependency container finds, World.AllCommands), not against hand made commands as CommandCatalogueTests does: what ListCommands
    // lists must be what the game really has, in the right category and group, with a help text that is the one `help` shows and a source file that exists.
    // Expected results come from specs/COMMAND_CATALOGUE.md, specs/ADMIN_API.md "Command catalogue" and the help text of each command. No Mongo, no network.
    [Collection("World construction")]
    public class CommandCatalogueIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private sealed class TestWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        private sealed class Sink : IFrontEndSink
        {
            public readonly List<string> Shown = new List<string>();
            public void Output(SessionId id, OutputChannel channel, string markupText, bool flush) { Shown.Add(markupText); }
            public void SetEchoHidden(SessionId id, bool hidden) { }
            public void Prompt(SessionId id, string text) { Shown.Add(text); }
            public void Close(SessionId id, string farewellMarkup, bool flush) { }
            public void SetTerminal(SessionId id, string terminalName) { }
            public void SessionEnded(SessionId id, SessionEndReason reason) { }
            public string All { get { return string.Join("\n", Shown); } }
        }

        private sealed class Person : Player
        {
            public readonly Sink Out;
            public Person(World world, CommandQueue queue, FakePlayerRepo repo, Sink sink) : base(world, queue, repo) { Out = sink; }
        }

        private sealed class Modules : IModuleControl
        {
            public readonly List<ModuleStatus> Statuses = new List<ModuleStatus>();
            public IReadOnlyList<ModuleStatus> GetStatuses() { return Statuses; }
            public string RequestStart(string name) { return null; }
            public string RequestStop(string name) { return null; }
            public string RequestRestart(string name) { return null; }
        }

        private sealed class Scene
        {
            public TestWorld World;
            public Room Hall;
            public Person Plain, Maker, Boss;
            public Modules Modules = new Modules();
        }

        private static CommandQueue WorldQueue(World world)
        {
            return (CommandQueue)typeof(World).GetField("_commandQueue", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(world);
        }

        private Person Join(Scene s, string name, bool creator, bool admin)
        {
            var sink = new Sink();
            var repo = new FakePlayerRepo();
            var p = new Person(s.World, WorldQueue(s.World), repo, sink)
            {
                Id = "p." + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), ShortDescription = name, Race = "elf",
                KnownCommands = new string[0], Password = "secret1"
            };
            p.Roles.Creator = creator || admin;
            p.Roles.Admin = admin;
            p.Attach(new SessionId("s." + name.ToLower()), sink, "5.6.7.8");
            s.Hall.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = s.Hall; p.CurrentLocationId = s.Hall.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            repo.Insert(p);
            return p;
        }

        private Scene NewScene()
        {
            var s = new Scene { World = new TestWorld(_clock) };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A fine hall." };
            s.World.Rooms[s.Hall.Id] = s.Hall;
            s.Plain = Join(s, "Pat", false, false);
            s.Maker = Join(s, "Cora", true, false);
            s.Boss = Join(s, "Adam", false, true);
            foreach (var p in new[] { s.Plain, s.Maker, s.Boss }) { p.Out.Shown.Clear(); }
            return s;
        }

        private static void Type(Person p, string line) { p.DataReceivedHandler(null, line); }

        // The catalogue as AdminHost.CreateAdminApi builds it: the supplier is World.AllCommands.Commands.Values.ToList() (AdminHost.cs). The token check and the
        // game thread hop are covered by CommandCatalogueTests; here the answer is built by the real AdminApi over the real world's commands.
        private sealed class OpenHost : IAdminHost
        {
            public string StartRoomKey { get { return "t.hall"; } }
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { result = work(); return true; }
            public bool IsThrottled(string remoteKey) { return false; }
            public void RecordLoginOutcome(string remoteKey, bool success) { }
            public bool IsOnline(Player player) { return false; }
        }

        private sealed class NoAudit : MUD.Core.Repositories.Interfaces.IAuditRepository
        {
            public void Insert(IReadOnlyList<AuditRecord> rows) { }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = new List<AuditRecord>(), Total = 0 }; }
        }

        private sealed class CatalogueSession
        {
            public AdminApi Api;
            public string Creator, Player;
        }

        private CatalogueSession Catalogue(Scene s)
        {
            var players = new SyncPlayerRepo();
            var api = new AdminApi(new OpenHost(), players, new SyncRoomRepo(), new NoAudit(), new AdminSessions(), _clock, m => { }, max => 0, s.Modules,
                commands: () => s.World.AllCommands.Commands.Values.ToList());
            string Login(string name, bool creator)
            {
                var stored = new Person(null, null, new FakePlayerRepo(), new Sink())
                {
                    Id = "p.x" + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), ShortDescription = name, Password = "secret1", Race = "human", Gender = "female", Class = "fighter"
                };
                stored.Roles.Creator = creator;
                players.Live.Add(stored);
                players.Stored[stored.Id] = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument((Player)stored);
                return api.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
            }
            return new CatalogueSession { Api = api, Creator = Login("Maker", true), Player = Login("Plain", false) };
        }

        private ListCommandsReply ListAll(Scene s)
        {
            var session = Catalogue(s);
            return session.Api.ListCommands(new TokenRequest { Token = session.Creator });
        }

        private static string FirstKeyword(CommandEntry e) { return e.Keywords[0]; }

        private static List<CommandEntry> CoreEntries(ListCommandsReply reply) { return reply.Sources.Single(g => g.Source == "core").Commands.ToList(); }

        private static string RepositoryRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
            Assert.NotNull(dir);
            return dir.FullName;
        }

        // CC-01
        [Fact]
        public void EveryCommandOfTheRealWorld_IsListedExactlyOnce_UnderCore_WithAllItsKeywords()
        {
            var s = NewScene();
            var reply = ListAll(s);
            Assert.Equal("core", reply.Sources[0].Source);
            Assert.Single(reply.Sources);                                   // no supervisor module, no module command registered: core only
            var listed = CoreEntries(reply);
            var real = s.World.AllCommands.Commands.Values.Distinct().ToList();
            Assert.True(real.Count > 60, "the real command set is expected to have well over 60 commands, found " + real.Count);
            Assert.Equal(real.Count, listed.Count);
            var firsts = listed.Select(FirstKeyword).ToList();
            Assert.Equal(firsts.Count, firsts.Distinct(StringComparer.Ordinal).Count());
            foreach (ICommand command in real)
            {
                CommandEntry entry = listed.Single(e => e.Keywords[0] == command.CommandKeywords[0]);
                // the keywords that made it into the world's set, in the command's own order
                Assert.Equal(command.CommandKeywords.Where(k => s.World.AllCommands.Commands.TryGetValue(k, out ICommand owner) && ReferenceEquals(owner, command)).ToArray(),
                    entry.Keywords.Where(k => s.World.AllCommands.Commands.TryGetValue(k, out ICommand owner) && ReferenceEquals(owner, command)).ToArray());
                Assert.Equal(command.CommandKeywords.ToArray(), entry.Keywords.ToArray());
            }
        }

        // CC-02
        [Fact]
        public void TheGroupsAreSortedByFirstKeyword_AndTheCategoriesMatchTheCommandSetsTheWorldKeeps()
        {
            var s = NewScene();
            var reply = ListAll(s);
            var listed = CoreEntries(reply);
            Assert.Equal(listed.Select(FirstKeyword).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ThenBy(k => k, StringComparer.Ordinal).ToList(), listed.Select(FirstKeyword).ToList());
            Func<CommandCategoryKind, HashSet<string>> inCatalogue = kind => listed.Where(e => e.Category == kind).Select(FirstKeyword).ToHashSet();
            Func<CommandSource, HashSet<string>> inWorld = set => set.Commands.Values.Select(c => c.CommandKeywords[0]).ToHashSet();
            Assert.Equal(inWorld(s.World.DefaultCommands), inCatalogue(CommandCategoryKind.Default));
            Assert.Equal(inWorld(s.World.CreatorCommands), inCatalogue(CommandCategoryKind.Creator));
            Assert.Equal(inWorld(s.World.AdminCommands), inCatalogue(CommandCategoryKind.Admin));
            Assert.NotEmpty(inCatalogue(CommandCategoryKind.Default));
            Assert.NotEmpty(inCatalogue(CommandCategoryKind.Creator));
            Assert.NotEmpty(inCatalogue(CommandCategoryKind.Admin));
            Assert.Contains("look", inCatalogue(CommandCategoryKind.Default));
            Assert.Contains("clone", inCatalogue(CommandCategoryKind.Creator));
            Assert.Contains("promote", inCatalogue(CommandCategoryKind.Admin));
            Assert.Equal(listed.Count, listed.Count(e => e.Category != CommandCategoryKind.Learned) + listed.Count(e => e.Category == CommandCategoryKind.Learned));
        }

        // CC-03
        [Fact]
        public void EveryEntry_HasAHelpText_ALowerCaseTrimmedKeyword_AndAnExistingSourceFile_ThatNamesItsClass()
        {
            var s = NewScene();
            var reply = ListAll(s);
            string root = RepositoryRoot();
            var problems = new List<string>();
            foreach (ICommand command in s.World.AllCommands.Commands.Values.Distinct())
            {
                CommandEntry entry = CoreEntries(reply).Single(e => e.Keywords[0] == command.CommandKeywords[0]);
                if (string.IsNullOrWhiteSpace(entry.HelpText)) { problems.Add(entry.Keywords[0] + ": empty help text"); }
                if (entry.HelpText != command.HelpText) { problems.Add(entry.Keywords[0] + ": help text differs from the command's own (cut at " + AdminApi.MaxCommandHelpLength + "?)"); }
                foreach (string keyword in entry.Keywords) { if (keyword.Length == 0 || keyword != keyword.Trim() || keyword != keyword.ToLowerInvariant()) { problems.Add(entry.Keywords[0] + ": bad keyword '" + keyword + "'"); } }
                if (string.IsNullOrEmpty(entry.SourceFile)) { problems.Add(entry.Keywords[0] + ": no source file"); continue; }
                string path = Path.Combine(root, entry.SourceFile.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) { problems.Add(entry.Keywords[0] + ": source file does not exist: " + entry.SourceFile); continue; }
                if (!Regex.IsMatch(File.ReadAllText(path), @"\bclass\s+" + command.GetType().Name + @"\b")) { problems.Add(entry.Keywords[0] + ": " + entry.SourceFile + " does not declare class " + command.GetType().Name); }
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems));
        }

        // CC-04
        [Fact]
        public void NoKeywordIsClaimedByTwoCommands_SoNoCommandLosesAWordToTheFirstOneRegistered()
        {
            var s = NewScene();
            var clashes = new List<string>();
            foreach (ICommand command in s.World.AllCommands.Commands.Values.Distinct())
            {
                foreach (string keyword in command.CommandKeywords)
                {
                    if (!ReferenceEquals(s.World.AllCommands.Commands[keyword], command)) { clashes.Add(keyword + " of " + command.GetType().Name + " is answered by " + s.World.AllCommands.Commands[keyword].GetType().Name); }
                }
            }
            Assert.True(clashes.Count == 0, string.Join("\n", clashes));
        }

        // CC-05
        [Fact]
        public void TheHelpTextOfTheCatalogue_IsTheTextThatTheHelpCommandShows()
        {
            var s = NewScene();
            var reply = ListAll(s);
            foreach (string word in new[] { "quit", "look", "get", "say" })
            {
                s.Plain.Out.Shown.Clear();
                Type(s.Plain, "help " + word);
                string help = CoreEntries(reply).Single(e => e.Keywords.Contains(word)).HelpText;
                Assert.Contains(help, s.Plain.Out.All);
            }
            foreach (string word in new[] { "cd", "clone" })
            {
                s.Maker.Out.Shown.Clear();
                Type(s.Maker, "help " + word);
                Assert.Contains(CoreEntries(reply).Single(e => e.Keywords.Contains(word)).HelpText, s.Maker.Out.All);
            }
        }

        // CC-06
        [Fact]
        public void ACommandIsReachableByTheRolesItsCategoryNames_AndByNoOtherRole()
        {
            var s = NewScene();
            var reply = ListAll(s);
            var wrong = new List<string>();
            foreach (CommandEntry e in CoreEntries(reply))
            {
                foreach (string keyword in e.Keywords)
                {
                    bool plain = s.Plain.ResolveCommand(keyword) != null, maker = s.Maker.ResolveCommand(keyword) != null, boss = s.Boss.ResolveCommand(keyword) != null;
                    bool expectPlain = e.Category == CommandCategoryKind.Default;
                    bool expectMaker = e.Category == CommandCategoryKind.Default || e.Category == CommandCategoryKind.Creator;
                    bool expectBoss = e.Category != CommandCategoryKind.Learned;      // an admin also has the creator commands (Living.ResolveCommand)
                    if (plain != expectPlain || maker != expectMaker || boss != expectBoss)
                    {
                        wrong.Add(keyword + " (" + e.Category + "): plain=" + plain + " creator=" + maker + " admin=" + boss);
                    }
                }
            }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        // CC-07
        [Fact]
        public void TheCommandsCommand_ListsTheSameWordsPerCategoryAsTheCatalogue_ForAnAdmin()
        {
            var s = NewScene();
            var reply = ListAll(s);
            Type(s.Boss, "commands");
            string text = s.Boss.Out.Shown.Last();
            int d = text.IndexOf("Default Commands:", StringComparison.Ordinal), c = text.IndexOf("Creator Commands:", StringComparison.Ordinal), a = text.IndexOf("Admin Commands:", StringComparison.Ordinal);
            Assert.True(d >= 0 && c > d && a > c, "the three sections are in the order default, creator, admin");
            Func<string, HashSet<string>> words = section => Regex.Split(section, @"[^A-Za-z0-9_\-]+").Where(w => w.Length > 0).ToHashSet();
            Func<CommandCategoryKind, HashSet<string>> expected = kind => CoreEntries(reply).Where(e => e.Category == kind).Select(FirstKeyword).ToHashSet();
            var defaultWords = words(text.Substring(d + "Default Commands:".Length, c - d - "Default Commands:".Length));
            var creatorWords = words(text.Substring(c + "Creator Commands:".Length, a - c - "Creator Commands:".Length));
            var adminWords = words(text.Substring(a + "Admin Commands:".Length));
            Assert.True(expected(CommandCategoryKind.Default).IsSubsetOf(defaultWords), "missing from Default: " + string.Join(", ", expected(CommandCategoryKind.Default).Except(defaultWords)));
            Assert.True(expected(CommandCategoryKind.Creator).IsSubsetOf(creatorWords), "missing from Creator: " + string.Join(", ", expected(CommandCategoryKind.Creator).Except(creatorWords)));
            Assert.True(expected(CommandCategoryKind.Admin).IsSubsetOf(adminWords), "missing from Admin: " + string.Join(", ", expected(CommandCategoryKind.Admin).Except(adminWords)));
            // and a player is not told about the creator and admin words
            Type(s.Plain, "commands");
            string plainText = s.Plain.Out.Shown.Last();
            Assert.DoesNotContain("Creator Commands:", plainText);
            Assert.DoesNotContain("Admin Commands:", plainText);
        }

        // CC-08
        [Fact]
        public void TheRealReply_TravelsOverTheWire_AndComesBackEqual_WithNoHelpTextCut()
        {
            var s = NewScene();
            ListCommandsReply reply = ListAll(s);
            ListCommandsReply back = ListCommandsReply.Parser.ParseFrom(reply.ToByteArray());
            Assert.Equal(reply, back);
            Assert.All(CoreEntries(back), e => Assert.True(e.HelpText.Length <= AdminApi.MaxCommandHelpLength));
            // a help text with a line break keeps it (the page shows it as it came)
            Assert.Contains("\r\n", CoreEntries(back).Single(e => e.Keywords.Contains("quit")).HelpText);
        }

        // CC-09
        [Fact]
        public void AModuleCommandRegisteredInTheWorld_IsListedUnderItsModule_AndReachedOnlyByAPlayerWhoLearnedIt()
        {
            var s = NewScene();
            s.Modules.Statuses.Add(new ModuleStatus { Name = "thievesguild", State = ModuleState.Ready, Version = "1.0" });
            s.Modules.Statuses.Add(new ModuleStatus { Name = "desert", State = ModuleState.Stopped });
            var proxy = new ModuleCommandProxy(null, "thievesguild", new[] { "pickle", "brine" }, "Pickle something.\r\n \r\nSyntax: pickle");
            s.World.AllCommands.AddCommand(proxy);
            var reply = ListAll(s);
            Assert.Equal(new[] { "core", "module:desert", "module:thievesguild" }, reply.Sources.Select(g => g.Source).ToArray());
            Assert.Equal(BehaviorSourceState.NotStarted, reply.Sources[1].State);
            Assert.Equal(BehaviorSourceState.Running, reply.Sources[2].State);
            Assert.Empty(reply.Sources[1].Commands);
            CommandEntry entry = Assert.Single(reply.Sources[2].Commands);
            Assert.Equal(new[] { "pickle", "brine" }, entry.Keywords.ToArray());
            Assert.Equal(CommandCategoryKind.Learned, entry.Category);
            Assert.Equal(string.Empty, entry.SourceFile);
            Assert.DoesNotContain(CoreEntries(reply), e => e.Keywords.Contains("pickle"));
            // the word is a learned command: nobody has it until a creator teaches it
            Assert.Null(s.Plain.ResolveCommand("pickle"));
            Assert.Null(s.Maker.ResolveCommand("pickle"));
            Type(s.Maker, "teach pat pickle");
            Assert.Contains("pickle", s.Plain.KnownCommands);
            Assert.Same(proxy, s.Plain.ResolveCommand("pickle"));
            Assert.Null(s.Maker.ResolveCommand("pickle"));
        }

        // CC-10
        [Fact]
        public void APlayerWithNoCreatorRole_IsRefusedTheCatalogue_AndASecondCallAnswersTheSame()
        {
            var s = NewScene();
            var session = Catalogue(s);
            var first = session.Api.ListCommands(new TokenRequest { Token = session.Creator });
            var second = session.Api.ListCommands(new TokenRequest { Token = session.Creator });
            Assert.Equal(first, second);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => session.Api.ListCommands(new TokenRequest { Token = session.Player })).Failure);
        }
    }
}
