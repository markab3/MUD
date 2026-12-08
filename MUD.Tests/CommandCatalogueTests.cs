using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Modules;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // The command catalogue (specs/COMMAND_CATALOGUE.md): ListCommands builds core and module groups from the commands the host supplies. No Mongo: fakes only.
    [Collection("World construction")]
    public class CommandCatalogueTests
    {
        private sealed class ModuleCommand : ICommand
        {
            public string[] CommandKeywords { get => new[] { "hide", "conceal" }; }
            public CommandCategories CommandCategory { get => CommandCategories.Learned; }
            public string HelpText { get => "Hide in the shadows.\r\n \r\nSyntax: hide"; }
            public string Module { get => "thievesguild"; }
            public string SourceFile { get => "MUD.Modules.ThievesGuild/HideCommand.cs"; }
            public object[] ParseCommand(Living commandIssuer, string input) { return new object[0]; }
            public void DoCommand(Living commandIssuer, object[] commandArgs) { }
        }

        private sealed class BareCommand : ICommand
        {
            public string[] CommandKeywords { get => new[] { "bare" }; }
            public CommandCategories CommandCategory { get => CommandCategories.Admin; }
            public string HelpText { get => "Nothing declared."; }
            public object[] ParseCommand(Living commandIssuer, string input) { return new object[0]; }
            public void DoCommand(Living commandIssuer, object[] commandArgs) { }
        }

        private sealed class Host : IAdminHost
        {
            public string StartRoomKey { get { return "t.start"; } }
            public bool OnGameThread;
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { OnGameThread = true; result = work(); return true; }
            public bool IsThrottled(string remoteKey) { return false; }
            public void RecordLoginOutcome(string remoteKey, bool success) { }
            public bool IsOnline(Player player) { return false; }
        }

        private sealed class Audit : IAuditRepository
        {
            public void Insert(IReadOnlyList<AuditRecord> rows) { }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = new List<AuditRecord>(), Total = 0 }; }
        }

        private sealed class Modules : IModuleControl
        {
            public List<ModuleStatus> Statuses = new List<ModuleStatus>();
            public IReadOnlyList<ModuleStatus> GetStatuses() { return Statuses; }
            public string RequestStart(string name) { return null; }
            public string RequestStop(string name) { return null; }
            public string RequestRestart(string name) { return null; }
        }

        private sealed class CommandCataloguePerson : Player
        {
            public CommandCataloguePerson(string name, MUD.Core.Repositories.Interfaces.IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        private sealed class Api
        {
            public AdminApi Value;
            public Host Host = new Host();
            public Modules Modules = new Modules();
            public string Creator, Admin, Player;
        }

        private static Api Build(params ICommand[] commands)
        {
            var api = new Api();
            var players = new SyncPlayerRepo();
            api.Value = new AdminApi(api.Host, players, new SyncRoomRepo(), new Audit(), new AdminSessions(), new FakeClock(), s => { }, max => 0, api.Modules, commands: () => commands);
            string Login(string name, bool creator, bool admin)
            {
                var person = new CommandCataloguePerson(name, players);
                person.Roles.Creator = creator || admin;
                person.Roles.Admin = admin;
                players.Live.Add(person);
                players.Stored[person.Id] = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument(person);
                return api.Value.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
            }
            api.Creator = Login("Cora", true, false);
            api.Admin = Login("Adam", false, true);
            api.Player = Login("Pat", false, false);
            return api;
        }

        private static ICommand[] KnownCommands() => new ICommand[]
        {
            new QuitCommand(), new CDCommand(), new ModuleCommand(), new BareCommand(),
        };

        [Fact]
        public void CoreIsListedFirstThenOneGroupPerModule_WithTheStateOfTheModule()
        {
            Api a = Build(KnownCommands());
            a.Modules.Statuses.Add(new ModuleStatus { Name = "thievesguild", State = ModuleState.Ready, Version = "1.0" });
            a.Modules.Statuses.Add(new ModuleStatus { Name = "desert", State = ModuleState.Stopped });
            ListCommandsReply reply = a.Value.ListCommands(new TokenRequest { Token = a.Creator });
            Assert.Equal(new[] { "core", "module:desert", "module:thievesguild" }, reply.Sources.Select(s => s.Source).ToArray());
            Assert.Equal(BehaviorSourceState.Available, reply.Sources[0].State);
            Assert.Equal(BehaviorSourceState.NotStarted, reply.Sources[1].State);
            Assert.Equal(BehaviorSourceState.Running, reply.Sources[2].State);
            Assert.Empty(reply.Sources[1].Commands);
            Assert.Equal(new[] { "bare", "cd", "quit" }, reply.Sources[0].Commands.Select(c => c.Keywords[0]).ToArray());
            Assert.Equal(new[] { "hide", "conceal" }, reply.Sources[2].Commands.Single().Keywords.ToArray());
        }

        [Fact]
        public void AnEntryCarriesCategoryHelpTextWithItsLineBreaksAndTheSourceFile()
        {
            Api a = Build(KnownCommands());
            ListCommandsReply reply = a.Value.ListCommands(new TokenRequest { Token = a.Creator });
            CommandEntry quit = reply.Sources[0].Commands.Single(c => c.Keywords[0] == "quit");
            Assert.Equal(CommandCategoryKind.Default, quit.Category);
            Assert.Equal(new QuitCommand().HelpText, quit.HelpText);
            Assert.Equal("MUD.Core/Commands/Player/QuitCommand.cs", quit.SourceFile);
            Assert.Equal(CommandCategoryKind.Creator, reply.Sources[0].Commands.Single(c => c.Keywords[0] == "cd").Category);
            Assert.Equal("MUD.Core/Commands/Creator/CDCommand.cs", reply.Sources[0].Commands.Single(c => c.Keywords[0] == "cd").SourceFile);
            Assert.Equal(CommandCategoryKind.Admin, reply.Sources[0].Commands.Single(c => c.Keywords[0] == "bare").Category);
            ModuleCommand module = new ModuleCommand();
            CommandEntry hide = reply.Sources.Single(s => s.Source == "module:thievesguild" || s.Commands.Any(c => c.Keywords[0] == "hide")).Commands.Single(c => c.Keywords[0] == "hide");
            Assert.Contains("\r\n", hide.HelpText);
            Assert.Equal(module.HelpText, hide.HelpText);
            Assert.Equal(CommandCategoryKind.Learned, hide.Category);
            Assert.Equal("MUD.Modules.ThievesGuild/HideCommand.cs", hide.SourceFile);
        }

        [Fact]
        public void ACommandThatDeclaresNoFileHasAnEmptySourceFile_AndAModuleCommandOfAnUnlistedModuleIsStillShown()
        {
            Api a = Build(KnownCommands());
            ListCommandsReply reply = a.Value.ListCommands(new TokenRequest { Token = a.Creator });
            Assert.Equal(string.Empty, reply.Sources[0].Commands.Single(c => c.Keywords[0] == "bare").SourceFile);
            // The supervisor lists no module: the module command is not lost, its group is named after the module.
            Assert.Equal(new[] { "core", "module:thievesguild" }, reply.Sources.Select(s => s.Source).ToArray());
            Assert.Equal("thievesguild", reply.Sources[1].Label);
            Assert.Equal(BehaviorSourceState.Unspecified, reply.Sources[1].State);
        }

        [Fact]
        public void WithoutModuleCommands_OnlyCoreHasCommands_AndTheModulesProvideNone()
        {
            Api a = Build(new QuitCommand(), new CDCommand());
            a.Modules.Statuses.Add(new ModuleStatus { Name = "desert", State = ModuleState.Ready });
            ListCommandsReply reply = a.Value.ListCommands(new TokenRequest { Token = a.Creator });
            Assert.Equal(2, reply.Sources.Count);
            Assert.Equal(2, reply.Sources[0].Commands.Count);
            Assert.Empty(reply.Sources[1].Commands);
        }

        [Fact]
        public void CreatorAndAdminMayAsk_APlayerAndAnUnknownTokenMayNot_AndItRunsOnTheGameThread()
        {
            Api a = Build(KnownCommands());
            Assert.NotEmpty(a.Value.ListCommands(new TokenRequest { Token = a.Creator }).Sources);
            Assert.NotEmpty(a.Value.ListCommands(new TokenRequest { Token = a.Admin }).Sources);
            Assert.True(a.Host.OnGameThread);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => a.Value.ListCommands(new TokenRequest { Token = a.Player })).Failure);
            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => a.Value.ListCommands(new TokenRequest { Token = "nope" })).Failure);
        }

        [Fact]
        public void ARealModuleCommandProxy_IsListedUnderItsModule_WithNoSourceFile()
        {
            var proxy = new MUD.Core.Modules.ModuleCommandProxy(null, "thievesguild", new[] { "hide", "sneak" }, "Hide in the shadows.\r\n \r\nSyntax: hide");
            Api a = Build(new QuitCommand(), proxy);
            a.Modules.Statuses.Add(new ModuleStatus { Name = "thievesguild", State = ModuleState.Ready });
            ListCommandsReply reply = a.Value.ListCommands(new TokenRequest { Token = a.Creator });
            Assert.Equal(new[] { "quit" }, reply.Sources[0].Commands.Select(c => c.Keywords[0]).ToArray());
            CommandEntry hide = Assert.Single(reply.Sources.Single(s => s.Source == "module:thievesguild").Commands);
            Assert.Equal(new[] { "hide", "sneak" }, hide.Keywords.ToArray());
            Assert.Equal(CommandCategoryKind.Learned, hide.Category);
            Assert.Equal(string.Empty, hide.SourceFile);
        }

        [Fact]
        public void EveryCoreCommandClassDeclaresItsOwnFile_ByCapturingIt()
        {
            var types = typeof(ICommand).Assembly.GetTypes()
                .Where(t => typeof(ICommand).IsAssignableFrom(t) && t.IsClass && !t.IsAbstract && t.Name != "AnonymousCommand" && t.Name != "ModuleCommandProxy").ToList();
            Assert.NotEmpty(types);
            foreach (Type type in types)
            {
                Assert.True(type.GetProperty("SourceFile") != null, type.Name + " does not declare SourceFile.");
            }
        }
    }
}
