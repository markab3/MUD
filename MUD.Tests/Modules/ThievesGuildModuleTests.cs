using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Xml.Linq;
using MUD.Core.Behaviors;
using MUD.Core.Events;
using MUD.Core.GameObjects;
using MUD.Modules.Sdk;
using MUD.Modules.ThievesGuild;
using Xunit;
using Mover = MUD.Tests.ModuleTestHarness.Mover;

namespace MUD.Tests
{
    /// <summary>The thieves guild module (specs/MODULE_THIEVESGUILD.md) against core's real module host, like the desert and temple tests.</summary>
    [Collection("World construction")] // World registers BSON class maps; constructing it in parallel races
    public class ThievesGuildModuleTests
    {
        private const string Granted = "emit:living.conceal";

        private static string Root()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
            Assert.NotNull(dir);
            return dir.FullName;
        }

        // A hall with a guild member (carries the behavior entry on the player, as a creator would add it) and a bystander.
        private static async Task<(Room hall, Mover member, Mover other)> StartAsync(ModuleTestHarness harness)
        {
            await harness.StartAsync(ThievesGuildModule.Define());
            Room hall = harness.NewRoom("t.hall");
            Mover member = harness.Place(hall, "ann");
            member.Guild = "Thieves Guild";
            Mover other = harness.Place(hall, "bob");
            harness.Attach(member, BehaviorHooks.CommandEntered, ThievesGuildModule.HideType, new MongoDB.Bson.BsonDocument());
            return (hall, member, other);
        }

        // Types a line as the actor, the way core's command.entered chain does: the actor's own entries are asked.
        private static Task<BeforeOutcome> TypeLine(ModuleTestHarness harness, Mover actor, Room room, string line)
        {
            var done = new TaskCompletionSource<BeforeOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            string[] hook = { BehaviorHooks.CommandEntered };
            var parties = new List<EventParty> { new EventParty("actor", actor, hook, 0), new EventParty("room", room, hook, 2) };
            harness.OnGameThread(() =>
            {
                harness.World.Events.BeginBefore(EventNames.CommandEntered, parties, new Dictionary<string, object> { { "line", line } }, true, outcome => done.TrySetResult(outcome));
                return 0;
            });
            return done.Task;
        }

        // ---- the manifest ----

        [Fact]
        public void TheManifestDeclaresTheOneBehaviorOnItsHookAndTheOneCapabilityAndRequiresNothing()
        {
            var manifest = ThievesGuildModule.Define().BuildManifest();
            Assert.Equal("thievesguild", manifest.Name);
            Assert.Equal(new[] { "command.entered" }, manifest.Behaviors.Single(b => b.Type == "ThievesGuildHide").Hooks.ToArray());
            Assert.Single(manifest.Behaviors);
            Assert.Equal(new[] { "emit:living.conceal" }, manifest.Capabilities.ToArray());
            Assert.Empty(manifest.RequiredCapabilities); // flavor: fail open (D60)
        }

        // ---- the command ----

        [Fact]
        public async Task AMemberWhoTypesHideIsHandledToldSoAndConcealedAndNobodyElseIs()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, member, other) = await StartAsync(harness);

                BeforeOutcome outcome = await TypeLine(harness, member, hall, "hide");
                Assert.True(outcome.Handled);
                await harness.WaitForAsync(() => harness.Pump() >= 0 && member.IsHidden, "the member hidden");

                Assert.Equal("You slip into the shadows.", outcome.Message); // core shows the handled verdict's message to the actor
                Assert.False(other.IsHidden);
                Assert.Empty(other.MatchObjects("ann")); // core's visibility rule: the others no longer find the member
            }
        }

        [Fact]
        public async Task TheVerbIsCaseInsensitiveAndConfigurable()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, member, other) = await StartAsync(harness);
                Mover cat = harness.Place(hall, "cat");
                cat.Guild = "Thieves Guild";
                harness.Attach(cat, BehaviorHooks.CommandEntered, ThievesGuildModule.HideType, new MongoDB.Bson.BsonDocument { { "verb", "lurk" } });

                Assert.True((await TypeLine(harness, member, hall, "HIDE")).Handled);
                Assert.False((await TypeLine(harness, cat, hall, "hide")).Handled);
                Assert.True((await TypeLine(harness, cat, hall, "lurk")).Handled);
                await harness.WaitForAsync(() => harness.Pump() >= 0 && member.IsHidden && cat.IsHidden, "both hidden");
            }
        }

        [Fact]
        public async Task ANonMemberTypingHideIsNotHandledAndNobodyIsConcealed()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, member, other) = await StartAsync(harness);

                BeforeOutcome outcome = await TypeLine(harness, other, hall, "hide");
                Assert.False(outcome.Handled);
                harness.Pump();
                Assert.False(other.IsHidden);
                Assert.False(member.IsHidden);
            }
        }

        // Membership is the guild AND the entry (specs/MODULE_THIEVESGUILD.md): the entry only gets the line to the module.
        [Fact]
        public async Task APlayerWithTheEntryButAnotherGuildOrNoGuildIsNotHandledAndNotConcealed()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, member, other) = await StartAsync(harness);
                Mover rival = harness.Place(hall, "dan");
                rival.Guild = "Merchants Guild";
                harness.Attach(rival, BehaviorHooks.CommandEntered, ThievesGuildModule.HideType, new MongoDB.Bson.BsonDocument());
                harness.Attach(other, BehaviorHooks.CommandEntered, ThievesGuildModule.HideType, new MongoDB.Bson.BsonDocument()); // no guild at all

                Assert.False((await TypeLine(harness, rival, hall, "hide")).Handled);
                Assert.False((await TypeLine(harness, other, hall, "hide")).Handled);
                harness.Pump();
                Assert.False(rival.IsHidden);
                Assert.False(other.IsHidden);
            }
        }

        [Fact]
        public async Task TheGuildIsComparedIgnoringCase()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, member, other) = await StartAsync(harness);
                member.Guild = "THIEVES guild";
                Assert.True((await TypeLine(harness, member, hall, "hide")).Handled);
                await harness.WaitForAsync(() => harness.Pump() >= 0 && member.IsHidden, "the member hidden");
            }
        }

        [Fact]
        public async Task AGuildThatOnlyStartsWithOrContainsTheNameIsNotAMember()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, member, other) = await StartAsync(harness);
                foreach (string guild in new[] { "Thieves", "Thieves Guild of the East", "Not Thieves Guild" })
                {
                    member.Guild = guild;
                    Assert.False((await TypeLine(harness, member, hall, "hide")).Handled, guild);
                }
                harness.Pump();
                Assert.False(member.IsHidden);
            }
        }

        [Fact]
        public async Task LosingTheGuildEndsTheMembershipEvenWithTheEntryStillThere()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, member, other) = await StartAsync(harness);
                Assert.True((await TypeLine(harness, member, hall, "hide")).Handled);
                member.Guild = null;
                Assert.False((await TypeLine(harness, member, hall, "hide")).Handled);
            }
        }

        [Fact]
        public async Task HideWithMoreWordsOrAnotherVerbIsNotHandled()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, member, other) = await StartAsync(harness);

                foreach (string line in new[] { "hide sword", "hide ann", "hiding", "look", "" })
                {
                    Assert.False((await TypeLine(harness, member, hall, line)).Handled, line);
                }
                harness.Pump();
                Assert.False(member.IsHidden);
            }
        }

        [Fact]
        public async Task HidingWhileAlreadyHiddenIsHandledAndTellsTheSameThing()
        {
            using (var harness = new ModuleTestHarness("thievesguild", Granted))
            {
                var (hall, member, other) = await StartAsync(harness);
                Assert.True((await TypeLine(harness, member, hall, "hide")).Handled);
                await harness.WaitForAsync(() => harness.Pump() >= 0 && member.IsHidden, "the member hidden");

                BeforeOutcome again = await TypeLine(harness, member, hall, "hide");
                Assert.True(again.Handled);
                Assert.Equal("You slip into the shadows.", again.Message);
                harness.Pump();
                Assert.True(member.IsHidden);
            }
        }

        [Fact]
        public async Task WithoutTheGrantNothingIsHandledAndOneClearLineIsLoggedAtStart()
        {
            using (var harness = new ModuleTestHarness("thievesguild", ""))
            {
                var (hall, member, other) = await StartAsync(harness);

                Assert.False((await TypeLine(harness, member, hall, "hide")).Handled);
                harness.Pump();
                Assert.False(member.IsHidden);
                string line = Assert.Single(harness.LogLines(), l => l.Contains("emit:living.conceal") && l.Contains("module-grants.yaml"));
                Assert.Contains("thievesguild", line);
            }
        }

        // ---- the module on disk: describe output and the deploy.sh convention ----

        [Fact]
        public void TheDescribeOutputCarriesTheCatalogueMetadataOfTheBehavior()
        {
            var description = (JsonObject)JsonNode.Parse(ModuleRunner.Describe(ThievesGuildModule.Define()));
            Assert.Equal("thievesguild", (string)description["name"]);

            JsonObject behavior = (JsonObject)Assert.Single(description["behaviors"].AsArray());
            Assert.Equal("ThievesGuildHide", (string)behavior["type"]);
            Assert.Equal("MUD.Modules.ThievesGuild/Behaviors/ThievesGuildHideBehavior.cs", (string)behavior["source_file"]);
            Assert.True(File.Exists(Path.Combine(Root(), "MUD.Modules.ThievesGuild", "Behaviors", "ThievesGuildHideBehavior.cs")));
            Assert.False(string.IsNullOrWhiteSpace((string)behavior["title"]));
            Assert.False(string.IsNullOrWhiteSpace((string)behavior["summary"]));
            Assert.False(string.IsNullOrWhiteSpace((string)behavior["description"]));
            Assert.Equal("hide", (string)behavior["example"]["verb"]);
            Assert.Contains("living", behavior["applies_to"].AsArray().Select(n => (string)n));
            JsonObject hook = (JsonObject)Assert.Single(behavior["hooks"].AsArray());
            Assert.Equal("command.entered", (string)hook["hook"]);
            Assert.True((bool)hook["required"]);
            JsonObject field = (JsonObject)Assert.Single(behavior["config"].AsArray());
            Assert.Equal("verb", (string)field["name"]);
            Assert.Equal("hide", (string)field["default"]);
            Assert.Contains("membership", (string)behavior["notes"], StringComparison.OrdinalIgnoreCase);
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
