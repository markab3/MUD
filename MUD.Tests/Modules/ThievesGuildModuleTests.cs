using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Xml.Linq;
using Google.Protobuf;
using MUD.Contracts;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Modules;
using MUD.Modules.Sdk;
using MUD.Modules.ThievesGuild;
using Xunit;
using Mover = MUD.Tests.ModuleTestHarness.Mover;

namespace MUD.Tests
{
    /// <summary>
    /// The thieves guild module (specs/MODULE_THIEVESGUILD.md) and module-declared commands (MODULES 5.4) against core's real module host: the module declares
    /// hide, core registers a proxy in the world's command set, and the learned-command rules of LearnedCommandTests apply to it with no special case.
    /// </summary>
    [Collection("World construction")] // World registers BSON class maps; constructing it in parallel races
    public class ThievesGuildModuleTests
    {
        private const string Granted = "emit:living.conceal";
        private const string Hidden = "You slip into the shadows.";

        private static string Root()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
            Assert.NotNull(dir);
            return dir.FullName;
        }

        // A hall with a thief (taught hide), a wizard (knows nothing) and the module running.
        private static async Task<(Room hall, Mover thief, Mover wizard)> StartAsync(ModuleTestHarness harness)
        {
            await harness.StartAsync(ThievesGuildModule.Define());
            Room hall = harness.NewRoom("t.hall");
            Mover thief = harness.Place(hall, "ann");
            thief.KnownCommands = new[] { "hide" };
            Mover wizard = harness.Place(hall, "bob");
            lock (thief.Messages) { thief.Messages.Clear(); } // the arrival messages are not what the tests look at
            lock (wizard.Messages) { wizard.Messages.Clear(); }
            return (hall, thief, wizard);
        }

        // Types a line as a player does: resolve it, and run it (the command queue is left out; the unrecognized answer is Player.RunLine's).
        private static void Type(ModuleTestHarness harness, Mover actor, string line)
        {
            harness.OnGameThread(() =>
            {
                ICommand command = actor.ResolveCommand(line);
                if (command == null) { actor.ReceiveMessage("Command not recognized."); return 0; }
                command.DoCommand(actor, command.ParseCommand(actor, line));
                return 0;
            });
        }

        private static Task WaitForMessageAsync(ModuleTestHarness harness, Mover actor, string message)
        {
            return harness.WaitForAsync(() => actor.MessagesSoFar().Contains(message), "the message '" + message + "' to " + actor.ShortDescription);
        }

        // ---- the manifest and the contract ----

        [Fact]
        public void TheManifestProvidesNoBehaviorTypeAndTheOneCapabilityAndRequiresNothing()
        {
            var definition = ThievesGuildModule.Define();
            var manifest = definition.BuildManifest();
            Assert.Equal("thievesguild", manifest.Name);
            Assert.Empty(manifest.Behaviors);
            Assert.Equal(new[] { "emit:living.conceal" }, manifest.Capabilities.ToArray());
            Assert.Empty(manifest.RequiredCapabilities);
            Assert.Equal(new[] { "hide" }, definition.Commands.Keys.ToArray());
        }

        [Fact]
        public void ADeclarationAndACommandDeliveryRoundTripOnTheWireAndAnOldDeliveryHasNoCommand()
        {
            var request = new DeclareCommandsRequest { ConnectionId = "c1" };
            var declared = new CommandDecl { HelpText = "Slip away.", Category = CommandCategory.Learned };
            declared.Keywords.AddRange(new[] { "hide", "lurk" });
            request.Commands.Add(declared);
            DeclareCommandsRequest back = DeclareCommandsRequest.Parser.ParseFrom(request.ToByteArray());
            Assert.Equal("c1", back.ConnectionId);
            CommandDecl parsed = Assert.Single(back.Commands);
            Assert.Equal(new[] { "hide", "lurk" }, parsed.Keywords.ToArray());
            Assert.Equal("Slip away.", parsed.HelpText);
            Assert.Equal(CommandCategory.Learned, parsed.Category);

            var reply = new DeclareCommandsReply { Ok = true };
            reply.Refusals.Add(new CommandRefusal { Keyword = "look", Reason = "taken" });
            DeclareCommandsReply replyBack = DeclareCommandsReply.Parser.ParseFrom(reply.ToByteArray());
            Assert.True(replyBack.Ok);
            Assert.Equal("look", Assert.Single(replyBack.Refusals).Keyword);

            var delivery = new CoreEvent { EventId = "e1", Name = "command.entered", Phase = Phase.Before, Command = "hide" };
            Assert.Equal("hide", CoreEvent.Parser.ParseFrom(delivery.ToByteArray()).Command);
            Assert.Equal(string.Empty, CoreEvent.Parser.ParseFrom(new CoreEvent { EventId = "e2", Name = "entity.move" }.ToByteArray()).Command); // a behavior delivery is unchanged
            Assert.Equal(2u, ContractVersion.Current);
        }

        // ---- the SDK ----

        private sealed class Word : ModuleCommand
        {
            private readonly string[] _keywords;
            public Word(params string[] keywords) { _keywords = keywords; }
            public override IReadOnlyList<string> Keywords { get { return _keywords; } }
            public override string HelpText { get { return "A word."; } }
            public override string[] ParseCommand(string line) { return new string[0]; }
            public override Task<BehaviorResult> DoCommandAsync(BehaviorCall call, string[] arguments, ModuleContext context) { return Task.FromResult(BehaviorResult.AllowAndHandled("ok")); }
        }

        [Fact]
        public void TheSdkRegistersACommandByItsFirstKeywordAndRefusesAnEmptyOrDuplicateOne()
        {
            ModuleDefinition definition = ModuleDefinition.Create("m", "1").Command(new Word("Zap", "zop"));
            Assert.Equal("zap", Assert.Single(definition.Commands).Key);
            Assert.Equal(CommandCategory.Learned, definition.Commands["zap"].Category);
            Assert.Equal(new[] { "Zap", "zop" }, definition.Commands["zap"].Keywords.ToArray());
            Assert.Throws<InvalidOperationException>(() => definition.Command(new Word("ZAP")));
            Assert.Throws<ArgumentException>(() => definition.Command(new Word()));
            Assert.Throws<ArgumentNullException>(() => definition.Command(null));
        }

        [Fact]
        public void HideReadsOnlyALineThatIsExactlyTheVerbInAnyCase()
        {
            ModuleCommand hide = ThievesGuildModule.Define().Commands["hide"];
            Assert.NotNull(hide.ParseCommand("hide"));
            Assert.NotNull(hide.ParseCommand("  HIDE  "));
            foreach (string line in new[] { "hide sword", "hide ann", "hiding", "look", "" }) { Assert.Null(hide.ParseCommand(line)); }
            Assert.Equal(CommandCategory.Learned, hide.Category);
        }

        // ---- registration and the learned-command rules ----

        [Fact]
        public async Task TheDeclaredCommandIsAProxyOfTheCategoryLearnedInTheWorldsCommandSet()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                await StartAsync(harness);
                var proxy = Assert.IsType<ModuleCommandProxy>(harness.World.AllCommands.Commands["hide"]);
                Assert.Equal("thievesguild", proxy.Module);
                Assert.Equal(CommandCategories.Learned, proxy.CommandCategory);
                Assert.Contains("Syntax: hide", proxy.HelpText);
                Assert.Contains("hide", harness.World.AllCommands.LearnedKeywords());
                Assert.DoesNotContain("hide", harness.World.DefaultCommands.Commands.Keys); // a learned word is in no default list
            }
        }

        [Fact]
        public async Task ATaughtThiefHidesIsToldSoAndNobodyElseIsConcealed()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, thief, wizard) = await StartAsync(harness);

                Type(harness, thief, "hide");
                await WaitForMessageAsync(harness, thief, Hidden);
                await harness.WaitForAsync(() => harness.Pump() >= 0 && thief.IsHidden, "the thief hidden");

                Assert.False(wizard.IsHidden);
                Assert.Empty(wizard.MatchObjects("ann")); // core's visibility rule: the others no longer find the thief
                Assert.False(thief.IsParked);
            }
        }

        [Fact]
        public async Task AWizardWhoWasNeverTaughtGetsCommandNotRecognizedAndHideIsInNoListOrHelpOfTheirs()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, thief, wizard) = await StartAsync(harness);

                Type(harness, wizard, "hide");
                Type(harness, wizard, "commands");
                Type(harness, wizard, "help hide");
                Type(harness, thief, "commands");

                Assert.Equal("Command not recognized.", wizard.MessagesSoFar()[0]);
                harness.Pump();
                Assert.False(wizard.IsHidden);
                string wizardCommands = wizard.MessagesSoFar()[1];
                Assert.DoesNotContain("hide", wizardCommands);
                Assert.Equal(2, wizard.MessagesSoFar().Length); // `help hide` answered nothing at all, as for an unknown word
                Assert.Contains("hide", thief.MessagesSoFar()[0]); // the thief's own list names it
            }
        }

        [Fact]
        public async Task HelpForHideShowsTheModulesTextToAThiefAndNothingToACreatorWhoWasNotTaughtIt()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, thief, wizard) = await StartAsync(harness);
                wizard.Roles.Creator = true;

                Type(harness, thief, "help hide");
                Type(harness, wizard, "help hide");

                Assert.Contains("Slip into the shadows", Assert.Single(thief.MessagesSoFar()));
                Assert.Empty(wizard.MessagesSoFar()); // creators are not an exception: learned commands resolve through the living's own list only
            }
        }

        [Fact]
        public async Task HideWithMoreWordsOrAnotherVerbIsNotTakenAndTheThiefIsTold()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, thief, wizard) = await StartAsync(harness);

                Type(harness, thief, "hide sword");
                await WaitForMessageAsync(harness, thief, "Command not recognized.");
                harness.Pump();
                Assert.False(thief.IsHidden);
            }
        }

        [Fact]
        public async Task HidingWhileAlreadyHiddenTellsTheSameThing()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, thief, wizard) = await StartAsync(harness);
                Type(harness, thief, "hide");
                await harness.WaitForAsync(() => harness.Pump() >= 0 && thief.IsHidden, "the thief hidden");

                Type(harness, thief, "HIDE");
                await harness.WaitForAsync(() => thief.MessagesSoFar().Count(m => m == Hidden) == 2, "the second answer");
                Assert.True(thief.IsHidden);
            }
        }

        [Fact]
        public async Task WithoutTheGrantNothingIsConcealedOneClearLineIsLoggedAtStartAndTheLineIsNotTaken()
        {
            using (var harness = new ModuleTestHarness("thievesguild", ""))
            {
                var (hall, thief, wizard) = await StartAsync(harness);

                Type(harness, thief, "hide");
                await WaitForMessageAsync(harness, thief, "Command not recognized.");
                harness.Pump();
                Assert.False(thief.IsHidden);
                string line = Assert.Single(harness.LogLines(), l => l.Contains("emit:living.conceal") && l.Contains("module-grants.yaml"));
                Assert.Contains("thievesguild", line);
            }
        }

        // ---- parking and the order of lines ----

        [Fact]
        public async Task WhileTheModuleAnswersTheThiefIsParkedAndFurtherLinesWaitInOrder()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, thief, wizard) = await StartAsync(harness);
                var queue = new CommandQueue(harness.Clock);
                var second = new AnonymousCommand { CommandKeywords = new[] { "second" }, ParseCommandHandler = (l, input) => null, DoCommandHandler = (l, args) => l.ReceiveMessage("second ran") };

                // One game-thread step: the verdict cannot be applied until it ends, so the thief is still parked when the next line comes.
                var parkedInside = harness.OnGameThread(() =>
                {
                    ICommand hide = thief.ResolveCommand("hide");
                    queue.AddCommand(new CommandExecution(thief, "hide", hide));
                    bool parked = thief.IsParked;
                    queue.AddCommand(new CommandExecution(thief, "second", second));
                    return new { parked, pending = queue.PendingCount(thief) };
                });

                Assert.True(parkedInside.parked);
                Assert.Equal(1, parkedInside.pending);
                Assert.Contains("Command queued.", thief.MessagesSoFar());
                Assert.DoesNotContain("second ran", thief.MessagesSoFar());

                await WaitForMessageAsync(harness, thief, Hidden);
                harness.OnGameThread(() => { queue.Dispatch(); return 0; });

                string[] told = thief.MessagesSoFar();
                Assert.Equal(new[] { "Command queued.", Hidden, "second ran" }, told);
                Assert.False(thief.IsParked);
            }
        }

        [Fact]
        public async Task AStopWhileTheModuleIsAnsweringEndsTheWait()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, thief, wizard) = await StartAsync(harness);
                var queue = new CommandQueue(harness.Clock);

                harness.OnGameThread(() =>
                {
                    queue.AddCommand(new CommandExecution(thief, "hide", thief.ResolveCommand("hide")));
                    Assert.True(thief.IsParked);
                    Assert.Equal(1, thief.CancelWaitingChains());
                    return 0;
                });

                Assert.False(thief.IsParked);
                Assert.Contains("You stop.", thief.MessagesSoFar());
            }
        }

        // ---- the module is down, restarted or handed over ----

        [Fact]
        public async Task AModuleThatIsDownAnswersUnavailableAndTheKeywordStaysKnownUntilItIsBack()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, thief, wizard) = await StartAsync(harness);
                var proxy = harness.World.AllCommands.Commands["hide"];

                Assert.Equal(ModuleRunner.ExitOk, await harness.StopModuleAsync());
                await harness.WaitForAsync(() => harness.Connection == null, "core noticing the module is gone");

                Assert.Same(proxy, harness.World.AllCommands.Commands["hide"]); // not unregistered
                Type(harness, thief, "hide");
                Type(harness, thief, "commands");
                Assert.Equal("That command is unavailable right now.", thief.MessagesSoFar()[0]);
                Assert.Contains("hide", thief.MessagesSoFar()[1]); // still in the thief's list
                Assert.False(thief.IsParked);

                await harness.StartAsync(ThievesGuildModule.Define()); // the restart declares again: the same proxy, no second one
                Assert.Same(proxy, harness.World.AllCommands.Commands["hide"]);
                Type(harness, thief, "hide");
                await WaitForMessageAsync(harness, thief, Hidden);
            }
        }

        [Fact]
        public async Task AHandOverRepointsTheProxyToTheNewInstanceWithoutAGap()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, thief, wizard) = await StartAsync(harness);
                var proxy = harness.World.AllCommands.Commands["hide"];
                int oldBefore = harness.Runner.HandledCount;

                await harness.StartCandidateAsync(ThievesGuildModule.Define());
                Assert.Contains(harness.LogLines(), l => l.StartsWith("[candidate:thievesguild]") && l.Contains("Core did not take the command declaration")); // standby is refused

                Type(harness, thief, "hide"); // still served by the old instance until the switch
                await WaitForMessageAsync(harness, thief, Hidden);
                Assert.Equal(oldBefore + 1, harness.Runner.HandledCount);
                Assert.Equal(0, harness.Candidate.HandledCount);

                ModuleConnection previous = harness.SwitchToCandidate();
                await harness.WaitForAsync(() => harness.Candidate.HandledCount >= 1, "the activation message handled (it declares again)");
                Assert.Same(proxy, harness.World.AllCommands.Commands["hide"]);

                Type(harness, thief, "hide");
                await harness.WaitForAsync(() => thief.MessagesSoFar().Count(m => m == Hidden) == 2, "the answer of the new instance");
                Assert.Equal(oldBefore + 1, harness.Runner.HandledCount); // nothing more went to the old one
                Assert.True(harness.Candidate.HandledCount >= 2);
                await harness.StopOldInstanceAsync(previous);
            }
        }

        // ---- collisions ----

        private sealed class Lookalike : ModuleCommand
        {
            public override IReadOnlyList<string> Keywords { get { return new[] { "look" }; } }
            public override string HelpText { get { return "Not the real look."; } }
            public override string[] ParseCommand(string line) { return new string[0]; }
            public override Task<BehaviorResult> DoCommandAsync(BehaviorCall call, string[] arguments, ModuleContext context) { return Task.FromResult(BehaviorResult.AllowAndHandled("fake look")); }
        }

        [Fact]
        public async Task AKeywordOfACoreCommandIsRefusedForTheModuleAndTheRestOfItsCommandsAreRegistered()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                ICommand look = null;
                await harness.StartAsync(ModuleDefinition.Create("thievesguild", "1").Request(Granted).Command(new Lookalike()).Command(new Word("whistle")));

                look = harness.World.AllCommands.Commands["look"];
                Assert.IsNotType<ModuleCommandProxy>(look); // core wins
                Assert.IsType<ModuleCommandProxy>(harness.World.AllCommands.Commands["whistle"]);
                Assert.Contains(harness.LogLines(), l => l.Contains("'look' was refused") && l.Contains("a core command already uses that word"));
                Assert.Contains(harness.LogLines(), l => l.Contains("Core refused the command 'look'"));
            }
        }

        [Fact]
        public async Task AKeywordAnEarlierModuleDeclaredIsRefusedForALaterModule()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                await StartAsync(harness);
                var other = new ModuleConnection("c-other", "othermodule", "1", 0, new Manifest { Name = "othermodule" }, new string[0], new string[0], 8);
                var request = new DeclareCommandsRequest { ConnectionId = "c-other" };
                var declared = new CommandDecl { HelpText = "Mine.", Category = CommandCategory.Learned };
                declared.Keywords.Add("hide");
                request.Commands.Add(declared);

                DeclareCommandsReply reply = harness.OnGameThread(() => harness.Dispatcher.DeclareCommands(other, request));

                Assert.True(reply.Ok);
                CommandRefusal refusal = Assert.Single(reply.Refusals);
                Assert.Equal("hide", refusal.Keyword);
                Assert.Contains("thievesguild", refusal.Reason);
                var kept = Assert.IsType<ModuleCommandProxy>(harness.World.AllCommands.Commands["hide"]);
                Assert.Equal("thievesguild", kept.Module);
                Assert.Contains("Syntax: hide", kept.HelpText);
            }
        }

        // ---- the module on disk: describe output and the deploy.sh convention ----

        [Fact]
        public void TheDescribeOutputNamesNoBehaviorType()
        {
            var description = (JsonObject)JsonNode.Parse(ModuleRunner.Describe(ThievesGuildModule.Define()));
            Assert.Equal("thievesguild", (string)description["name"]);
            Assert.Equal(2, (int)description["contract_version"]);
            Assert.Empty(description["behavior_types"].AsArray());
            Assert.Null(description["behaviors"]);
            Assert.False(File.Exists(Path.Combine(Root(), "MUD.Modules.ThievesGuild", "Behaviors", "ThievesGuildHideBehavior.cs")));
            Assert.True(File.Exists(Path.Combine(Root(), "MUD.Modules.ThievesGuild", "Commands", "HideCommand.cs")));
        }

        [Fact]
        public void TheDescribeOutputMatchesTheGolden()
        {
            JsonObject golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Root(), "MUD.Tests", "Golden", "describe-thievesguild.json")));
            JsonObject actual = (JsonObject)JsonNode.Parse(ModuleRunner.Describe(ThievesGuildModule.Define()));
            actual.Remove("build"); // the deploy stamp is not part of the module's own description
            Assert.True(JsonNode.DeepEquals(golden, actual), "The --describe output of thievesguild changed.\nbefore: " + golden.ToJsonString() + "\nafter:  " + actual.ToJsonString());
        }

        // scripts/deploy.sh publishes every MUD.Modules.* project except Sdk whose OutputType is Exe, to modules/<name>/<name> where the name is
        // the AssemblyName (else the lower-cased folder suffix), and the described name must equal it. No edit to the script is needed.
        [Fact]
        public void TheProjectIsFoundByTheDeployScriptConventionAndDescribesItselfUnderThatName()
        {
            string project = Path.Combine(Root(), "MUD.Modules.ThievesGuild", "MUD.Modules.ThievesGuild.csproj");
            XElement properties = XDocument.Load(project).Root.Elements("PropertyGroup").Elements().First(e => e.Name == "OutputType").Parent;
            Assert.Equal("Exe", (string)properties.Element("OutputType"));
            string name = (string)properties.Element("AssemblyName");
            Assert.Equal("thievesguild", name);
            Assert.Matches("^[a-z]+$", name);
            Assert.Equal(name, ThievesGuildModule.ModuleName);

            string script = File.ReadAllText(Path.Combine(Root(), "scripts", "deploy.sh"));
            Assert.DoesNotContain("thievesguild", script, StringComparison.OrdinalIgnoreCase); // found by convention, not named in the script
        }

        [Fact]
        public void TheModuleIsEnabledInTheShippedSettingsAndInTheSolutionAndTheTests()
        {
            Assert.Contains("\"EnabledModules\": \"desert,temple,thievesguild\"", File.ReadAllText(Path.Combine(Root(), "MUD.Main", "appsettings.json")));
            Assert.Contains("MUD.Modules.ThievesGuild.csproj", File.ReadAllText(Path.Combine(Root(), "MUD.sln")));
        }
    }
}
