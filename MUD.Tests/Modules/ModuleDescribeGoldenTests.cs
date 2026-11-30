using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MUD.Modules.Desert;
using MUD.Modules.Hello;
using MUD.Modules.Sdk;
using MUD.Modules.Temple;
using Xunit;

namespace MUD.Tests
{
    /// <summary>
    /// The module wire contract must not change when a module is reorganised. The goldens in Golden/ are the `--describe` output of the three modules
    /// captured BEFORE the behaviors moved into Behaviors/ folders (one file per behavior). The text is compared as parsed JSON; the one field that is
    /// expected to differ is source_file of each behavior, which now names the file of the behavior class: it is checked separately.
    /// </summary>
    public class ModuleDescribeGoldenTests
    {
        private static string Root()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
            Assert.NotNull(dir);
            return dir.FullName;
        }

        private static JsonObject Golden(string module)
        {
            return (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Root(), "MUD.Tests", "Golden", "describe-" + module + ".json")));
        }

        private static JsonObject Describe(ModuleDefinition definition)
        {
            var description = (JsonObject)JsonNode.Parse(ModuleRunner.Describe(definition));
            description.Remove("build"); // the deploy stamp is not part of the module's own description
            return description;
        }

        private static Dictionary<string, string> TakeSourceFiles(JsonObject description)
        {
            var files = new Dictionary<string, string>();
            foreach (JsonObject behavior in description["behaviors"].AsArray())
            {
                files[(string)behavior["type"]] = (string)behavior["source_file"];
                behavior.Remove("source_file");
            }
            return files;
        }

        private static void AssertSameDescription(string module, ModuleDefinition definition, IDictionary<string, string> expectedFiles)
        {
            JsonObject golden = Golden(module);
            JsonObject actual = Describe(definition);
            TakeSourceFiles(golden);
            Dictionary<string, string> actualFiles = TakeSourceFiles(actual);

            Assert.True(JsonNode.DeepEquals(golden, actual), "The --describe output of " + module + " changed.\nbefore: " + golden.ToJsonString() + "\nafter:  " + actual.ToJsonString());
            // behaviors keep their order and their metadata (DeepEquals compares arrays in order)
            Assert.Equal(expectedFiles.OrderBy(p => p.Key).ToArray(), actualFiles.OrderBy(p => p.Key).ToArray());
            foreach (string path in actualFiles.Values) { Assert.True(File.Exists(Path.Combine(Root(), path.Replace('/', Path.DirectorySeparatorChar))), path); }
        }

        [Fact]
        public void HelloDescribesItselfAsBefore()
        {
            AssertSameDescription("hello", HelloModule.Define(), new Dictionary<string, string> { { "HelloGreeter", "MUD.Modules.Hello/Behaviors/HelloGreeterBehavior.cs" } });
        }

        [Fact]
        public void DesertDescribesItselfAsBefore()
        {
            AssertSameDescription("desert", DesertModule.Define(), new Dictionary<string, string>
            {
                { "DesertStormRoom", "MUD.Modules.Desert/Behaviors/DesertStormRoomBehavior.cs" },
                { "DesertStormExposure", "MUD.Modules.Desert/Behaviors/DesertStormExposureBehavior.cs" },
            });
        }

        [Fact]
        public void TempleDescribesItselfAsBefore()
        {
            AssertSameDescription("temple", TempleModule.Define(), new Dictionary<string, string>
            {
                { "DesertTempleTrap", "MUD.Modules.Temple/Behaviors/TempleTrapBehavior.cs" },
                { "TempleLeverRoom", "MUD.Modules.Temple/Behaviors/TempleLeverBehavior.cs" },
            });
        }

        // ---- the SDK: ModuleBehavior is additive, the lambda overload keeps working ----

        private sealed class PingBehavior : ModuleBehavior
        {
            public PingBehavior() : base() { }
            public override string Type { get { return "Ping"; } }
            public override IReadOnlyList<string> Hooks { get { return new[] { "heartbeat" }; } }
            public override BehaviorMetadata Metadata { get { return BehaviorMetadata.For("Ping", "Answers a heartbeat.").Hook("heartbeat", required: true).AppliesTo("room"); } }
            public override Task<BehaviorResult> HandleAsync(BehaviorCall call, ModuleContext context) { return Task.FromResult(BehaviorResult.Allow()); }
        }

        [Fact]
        public void AModuleBehaviorAndALambdaBehaviorRegisterSideBySide()
        {
            ModuleDefinition definition = ModuleDefinition.Create("mixed", "1.0.0")
                .Behavior(new PingBehavior())
                .Behavior("Pong", new[] { "living.enter" }, (call, context) => Task.FromResult(BehaviorResult.Allow()), BehaviorMetadata.For("Pong", "Lambda style."));

            Assert.Equal(new[] { "Ping", "Pong" }, definition.Behaviors.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            BehaviorRegistration ping = definition.Behaviors["Ping"];
            Assert.Equal(new[] { "heartbeat" }, ping.Hooks.ToArray());
            Assert.Equal("MUD.Tests/Modules/ModuleDescribeGoldenTests.cs", ping.SourceFile); // the file of the class, captured at build time
            Assert.Equal("MUD.Tests/Modules/ModuleDescribeGoldenTests.cs", definition.Behaviors["Pong"].SourceFile);
            Assert.NotNull(ping.Metadata);

            var manifest = definition.BuildManifest();
            Assert.Equal(new[] { "Ping", "Pong" }, manifest.Behaviors.Select(b => b.Type).OrderBy(t => t, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void ADuplicateOrMissingModuleBehaviorIsRefusedLikeALambdaOne()
        {
            ModuleDefinition definition = ModuleDefinition.Create("mixed", "1.0.0").Behavior(new PingBehavior());
            Assert.Throws<InvalidOperationException>(() => definition.Behavior(new PingBehavior()));
            Assert.Throws<InvalidOperationException>(() => definition.Behavior("Ping", new string[0], (call, context) => Task.FromResult(BehaviorResult.Allow())));
            Assert.Throws<ArgumentNullException>(() => definition.Behavior((ModuleBehavior)null));
        }
    }
}
