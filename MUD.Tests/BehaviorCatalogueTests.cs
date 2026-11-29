using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.Behaviors;
using MUD.Core.Components;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.Modules;
using MUD.Modules.Desert;
using MUD.Modules.Hello;
using MUD.Modules.Sdk;
using MUD.Modules.Temple;
using Xunit;
using BehaviorHookInfo = MUD.Core.Behaviors.BehaviorHookInfo;
using BehaviorConfigField = MUD.Core.Behaviors.BehaviorConfigField;
using BehaviorRef = MUD.Core.Components.BehaviorRef;

namespace MUD.Tests
{
    // The behavior catalogue (specs/BEHAVIOR_CATALOGUE.md): metadata model, core completeness, schema against the config keys the code reads,
    // the optional "behaviors" part of --describe, the SDK round trip for the three modules, and ListBehaviors. No Mongo: fakes only.
    public class BehaviorCatalogueTests
    {
        private static string Root()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
            Assert.NotNull(dir);
            return dir.FullName;
        }

        private static string Source(string relative) { return File.ReadAllText(Path.Combine(Root(), relative.Replace('/', Path.DirectorySeparatorChar))); }

        // ---- core completeness ----

        [Fact]
        public void EveryBehaviorInCreateSharedHasCompleteMetadata()
        {
            InProcessBehaviorRegistry shared = InProcessBehaviorRegistry.CreateShared();
            IReadOnlyList<KeyValuePair<string, string>> keys = shared.RegisteredKeys();
            Assert.NotEmpty(keys);
            foreach (KeyValuePair<string, string> key in keys)
            {
                Assert.True(shared.HasInfo(key.Key, key.Value), "no metadata for " + key.Key + " " + key.Value);
            }
            IReadOnlyList<BehaviorInfo> catalogue = shared.Catalogue();
            Assert.Equal(keys.Count, catalogue.Count);
            foreach (BehaviorInfo info in catalogue)
            {
                Assert.Empty(BehaviorSchema.CompletenessProblems(info));
            }
            Assert.Equal(new[] { "food.Food", "secretexit.SecretExit", "status.Bleeding", "wand.Wand" }, catalogue.Select(i => i.Module + "." + i.Type).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void ARegistrationWithIncompleteMetadataIsRefused()
        {
            var registry = new InProcessBehaviorRegistry();
            Assert.Throws<ArgumentNullException>(() => registry.Register((BehaviorInfo)null, new FoodBehavior()));
            var bare = new BehaviorInfo { Module = "m", Type = "T", Title = "T" };
            ArgumentException refused = Assert.Throws<ArgumentException>(() => registry.Register(bare, new FoodBehavior()));
            Assert.Contains("summary is missing", refused.Message);
            Assert.False(registry.TryResolve("m", "T", out _));
        }

        [Fact]
        public void EveryCoreExampleValidatesAgainstItsOwnSchema()
        {
            foreach (BehaviorInfo info in InProcessBehaviorRegistry.CreateShared().Catalogue())
            {
                Assert.Empty(BehaviorSchema.ConfigProblems(info, info.ExampleJson, allowExtraKeys: false));
            }
        }

        // How the keys were checked: the config names of each core class are the string literals the class passes to its Config reads
        // (Text(config, "x") and config.GetValue("x") in SecretExitBehavior). The test extracts them from the SOURCE and compares both ways.
        [Fact]
        public void CoreSchemaFieldNamesEqualTheConfigKeysTheCodeReads()
        {
            string secretExit = Source("MUD.Core/Components/SecretExitBehavior.cs");
            var read = new SortedSet<string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(secretExit, "Text\\(config, \"(\\w+)\"")) { read.Add(m.Groups[1].Value); }
            foreach (Match m in Regex.Matches(secretExit, "config\\.GetValue\\(\"(\\w+)\"")) { read.Add(m.Groups[1].Value); }
            Assert.Contains("discovery", read);
            Assert.Contains("open_for_s", read);
            BehaviorInfo info = CoreBehaviorCatalogue.SecretExit();
            Assert.Equal(read.ToArray(), info.Config.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());

            // The three others read no config at all, and their schemas have no fields.
            foreach (string file in new[] { "FoodBehavior.cs", "WandBehavior.cs", "ItemVerbBehavior.cs", "BleedingBehavior.cs", "BleedingStatus.cs" })
            {
                Assert.DoesNotContain(".Config", Source("MUD.Core/Components/" + file));
                Assert.DoesNotContain("Entry.Config", Source("MUD.Core/Components/" + file));
            }
            Assert.Empty(CoreBehaviorCatalogue.Food().Config);
            Assert.Empty(CoreBehaviorCatalogue.Wand().Config);
            Assert.Empty(CoreBehaviorCatalogue.Bleeding().Config);
        }

        [Fact]
        public void CoreHookNotesMatchWhatTheCodeActsOn()
        {
            // SecretExit needs both hooks, as the class comment and code say; Food and Wand are command.entered only; Bleeding is heartbeat only.
            Assert.All(CoreBehaviorCatalogue.SecretExit().Hooks, h => Assert.True(h.Required));
            Assert.Equal(new[] { "command.entered", "heartbeat" }, CoreBehaviorCatalogue.SecretExit().Hooks.Select(h => h.Hook).OrderBy(h => h, StringComparer.Ordinal).ToArray());
            Assert.Equal(new[] { "command.entered" }, CoreBehaviorCatalogue.Food().Hooks.Select(h => h.Hook).ToArray());
            Assert.Equal(new[] { "command.entered" }, CoreBehaviorCatalogue.Wand().Hooks.Select(h => h.Hook).ToArray());
            Assert.Equal(new[] { "heartbeat" }, CoreBehaviorCatalogue.Bleeding().Hooks.Select(h => h.Hook).ToArray());
        }

        // ---- the schema ----

        private static BehaviorInfo Sample()
        {
            return new BehaviorInfo
            {
                Module = "m", Type = "T", Title = "T", Summary = "s", Description = "d", AppliesTo = { "room" },
                Hooks = { new BehaviorHookInfo { Hook = "heartbeat", Required = true } },
                Config =
                {
                    new BehaviorConfigField { Name = "n", Type = "integer", Required = true, Min = 1, Max = 10, Description = "x" },
                    new BehaviorConfigField { Name = "mode", Type = "string", Values = { "a", "b" }, Description = "x" },
                    new BehaviorConfigField { Name = "on", Type = "boolean", Description = "x" },
                    new BehaviorConfigField { Name = "list", Type = "stringlist", Description = "x" },
                    new BehaviorConfigField { Name = "any", Type = "json", Description = "x" },
                },
                ExampleJson = "{\"n\":3}"
            };
        }

        [Theory]
        [InlineData("{\"n\":3,\"mode\":\"a\",\"on\":true,\"list\":[\"x\"],\"any\":{\"k\":1}}", 0)]
        [InlineData("{}", 1)]                         // n required
        [InlineData("{\"n\":0}", 1)]                  // below min
        [InlineData("{\"n\":11}", 1)]                 // above max
        [InlineData("{\"n\":1.5}", 1)]                // not whole
        [InlineData("{\"n\":3,\"mode\":\"c\"}", 1)]   // not in values
        [InlineData("{\"n\":3,\"on\":\"yes\"}", 1)]   // not boolean
        [InlineData("{\"n\":3,\"list\":[1]}", 1)]     // not a list of text
        [InlineData("{\"n\":3,\"extra\":1}", 1)]      // unknown key (strict)
        [InlineData("[1]", 1)]
        [InlineData("{oops", 1)]
        public void ConfigProblemsAppliesTheSchema(string json, int expected)
        {
            Assert.Equal(expected, BehaviorSchema.ConfigProblems(Sample(), json, allowExtraKeys: false).Count);
        }

        [Fact]
        public void ExtraKeysCanBeAllowedForALenientEditor()
        {
            Assert.Empty(BehaviorSchema.ConfigProblems(Sample(), "{\"n\":3,\"extra\":1}", allowExtraKeys: true));
        }

        [Fact]
        public void StructureProblemsCatchesBadMetadata()
        {
            BehaviorInfo badExample = Sample(); badExample.ExampleJson = "{\"n\":99}";
            Assert.Contains(BehaviorSchema.StructureProblems(badExample), p => p.StartsWith("example:"));
            BehaviorInfo badHook = Sample(); badHook.Hooks.Add(new BehaviorHookInfo { Hook = "nope" });
            Assert.NotEmpty(BehaviorSchema.StructureProblems(badHook));
            BehaviorInfo badKind = Sample(); badKind.AppliesTo.Add("dragon");
            Assert.NotEmpty(BehaviorSchema.StructureProblems(badKind));
            BehaviorInfo badType = Sample(); badType.Config[0].Type = "float";
            Assert.NotEmpty(BehaviorSchema.StructureProblems(badType));
            BehaviorInfo twice = Sample(); twice.Config.Add(new BehaviorConfigField { Name = "n", Type = "integer" });
            Assert.NotEmpty(BehaviorSchema.StructureProblems(twice));
            BehaviorInfo longText = Sample(); longText.Summary = new string('x', BehaviorLimits.SummaryMax + 1);
            Assert.NotEmpty(BehaviorSchema.StructureProblems(longText));
            Assert.Empty(BehaviorSchema.StructureProblems(Sample()));
        }

        [Fact]
        public void CleanDropsMarkupAndControlCharacters()
        {
            Assert.Equal("\u2039b\u203Ahi\u203A/b\u2039", BehaviorSchema.Clean("<b>hi</b>".Replace("</b>", ">/b<")));
            Assert.DoesNotContain("<", BehaviorSchema.Clean("<script>x</script>"));
            Assert.Equal("a b", BehaviorSchema.Clean("a\u0001\tb"));
            Assert.Equal("a\nb", BehaviorSchema.Clean("a\nb", allowNewlines: true));
            Assert.Equal("ab", BehaviorSchema.Clean("a\nb"));
        }

        // ---- --describe parsing ----

        private const string Old = "{\"name\":\"old\",\"version\":\"1\",\"contract_version\":1,\"behavior_types\":[\"A\",\"B\"],\"required\":false}";

        private static ModuleDescription Parse(string json)
        {
            ModuleDescription d = ModuleDescription.Parse(json, out string problem);
            Assert.Null(problem);
            Assert.NotNull(d);
            return d;
        }

        [Fact]
        public void ADescriptionWithoutBehaviorsStillListsItsNamesAsBareEntries()
        {
            ModuleDescription d = Parse(Old);
            Assert.Empty(d.Behaviors);
            Assert.Empty(d.MetadataWarnings);
            Assert.Equal(new[] { "A", "B" }, d.BehaviorTypes.ToArray());
            IReadOnlyList<BehaviorInfo> entries = d.CatalogueEntries();
            Assert.Equal(new[] { "A", "B" }, entries.Select(e => e.Type).ToArray());
            Assert.All(entries, e => { Assert.False(e.HasMetadata); Assert.Equal("old", e.Module); });
        }

        [Fact]
        public void ADescriptionWithBehaviorsIsParsedAndTheNameListStillWins()
        {
            string json = "{\"name\":\"m\",\"contract_version\":1,\"behavior_types\":[\"A\",\"B\"],\"behaviors\":["
                + "{\"type\":\"A\",\"title\":\"Aye\",\"summary\":\"does a\",\"description\":\"p1\\np2\",\"hooks\":[{\"hook\":\"heartbeat\",\"required\":true,\"note\":\"n\"}],"
                + "\"applies_to\":[\"room\",\"item\"],\"config\":[{\"name\":\"k\",\"type\":\"integer\",\"required\":false,\"default\":5,\"min\":1,\"max\":9,\"description\":\"d\"}],\"example\":{\"k\":5},\"notes\":\"x\"},"
                + "{\"type\":\"Z\",\"title\":\"not listed\"}]}";
            ModuleDescription d = Parse(json);
            BehaviorInfo a = Assert.Single(d.Behaviors);
            Assert.Equal("A", a.Type);
            Assert.Equal("Aye", a.Title);
            Assert.True(a.Hooks[0].Required);
            Assert.Equal(new[] { "room", "item" }, a.AppliesTo.ToArray());
            BehaviorConfigField f = Assert.Single(a.Config);
            Assert.Equal("5", f.Default);
            Assert.Equal(1, f.Min);
            Assert.Equal(9, f.Max);
            Assert.Equal("{\"k\":5}", a.ExampleJson);
            Assert.Contains(d.MetadataWarnings, w => w.Contains("'Z'") && w.Contains("behavior_types"));
            // A is described, B is bare, Z is not a behavior of the module at all.
            Assert.Equal(new[] { "A", "B" }, d.CatalogueEntries().Select(e => e.Type).ToArray());
            Assert.True(d.CatalogueEntries()[0].HasMetadata);
            Assert.False(d.CatalogueEntries()[1].HasMetadata);
        }

        [Theory]
        [InlineData("\"behaviors\":\"nope\"")]
        [InlineData("\"behaviors\":[1,\"x\",null]")]
        [InlineData("\"behaviors\":[{\"title\":\"no type\"}]")]
        [InlineData("\"behaviors\":[{\"type\":\"A\",\"hooks\":[{\"hook\":\"bad.hook\"}]}]")]
        [InlineData("\"behaviors\":[{\"type\":\"A\",\"applies_to\":[3]}]")]
        [InlineData("\"behaviors\":[{\"type\":\"A\",\"config\":[{\"name\":\"k\",\"type\":\"float\"}]}]")]
        [InlineData("\"behaviors\":[{\"type\":\"A\",\"config\":[{\"name\":\"k\",\"type\":\"integer\",\"min\":1,\"max\":2}],\"example\":{\"k\":99}}]")]
        [InlineData("\"behaviors\":[{\"type\":\"A\",\"example\":[1]}]")]
        [InlineData("\"behaviors\":[{\"type\":\"A\",\"summary\":\"SUMMARYTOOLONG\"}]")]
        public void MalformedBehaviorMetadataIsIgnoredWithAWarningAndTheModuleStillLoads(string behaviors)
        {
            behaviors = behaviors.Replace("SUMMARYTOOLONG", new string('x', BehaviorLimits.SummaryMax + 1));
            string json = "{\"name\":\"m\",\"contract_version\":1,\"behavior_types\":[\"A\"]," + behaviors + "}";
            ModuleDescription d = Parse(json);
            Assert.Empty(d.Behaviors);
            Assert.NotEmpty(d.MetadataWarnings);
            Assert.Equal(new[] { "A" }, d.BehaviorTypes.ToArray());
            Assert.False(Assert.Single(d.CatalogueEntries()).HasMetadata);
        }

        [Fact]
        public void OneBadEntryDoesNotDropTheGoodOnes()
        {
            string json = "{\"name\":\"m\",\"contract_version\":1,\"behavior_types\":[\"A\",\"B\"],\"behaviors\":[{\"type\":\"A\",\"summary\":\"ok\"},{\"type\":\"B\",\"hooks\":[{\"hook\":\"zzz\"}]}]}";
            ModuleDescription d = Parse(json);
            Assert.Equal("A", Assert.Single(d.Behaviors).Type);
            Assert.Single(d.MetadataWarnings);
        }

        [Fact]
        public void OversizeMetadataIsIgnored()
        {
            string json = "{\"name\":\"m\",\"contract_version\":1,\"behavior_types\":[\"A\"],\"behaviors\":[{\"type\":\"A\",\"description\":\"" + new string('x', BehaviorLimits.DescriptionMax + 1) + "\"}]}";
            ModuleDescription d = Parse(json);
            Assert.Empty(d.Behaviors);
            Assert.Single(d.MetadataWarnings);
        }

        [Fact]
        public void MarkupInModuleTextIsNeutralised()
        {
            string json = "{\"name\":\"m\",\"contract_version\":1,\"behavior_types\":[\"A\"],\"behaviors\":[{\"type\":\"A\",\"title\":\"<b>Hi</b>\",\"summary\":\"<script>x</script>\"}]}";
            BehaviorInfo a = Assert.Single(Parse(json).Behaviors);
            Assert.DoesNotContain("<", a.Title + a.Summary);
        }

        // ---- the SDK round trip with the three real modules ----

        [Fact]
        public void TheContractVersionIsUnchangedByTheOptionalPart()
        {
            Assert.Equal(1u, ContractVersion.Current);
            Assert.Equal(ContractVersion.Current, Parse(ModuleRunner.Describe(HelloModule.Define())).ContractVersion);
        }

        public static IEnumerable<object[]> Modules()
        {
            yield return new object[] { "hello" };
            yield return new object[] { "desert" };
            yield return new object[] { "temple" };
        }

        private static ModuleDefinition Define(string name)
        {
            return name == "hello" ? HelloModule.Define() : name == "desert" ? DesertModule.Define() : TempleModule.Define();
        }

        [Theory]
        [MemberData(nameof(Modules))]
        public void EveryTypeOfTheRealModulesPrintsCompleteMetadataThatCoreParses(string module)
        {
            ModuleDefinition definition = Define(module);
            ModuleDescription d = Parse(ModuleRunner.Describe(definition));
            Assert.Empty(d.MetadataWarnings);
            Assert.Equal(definition.Behaviors.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray(), d.BehaviorTypes.ToArray());
            Assert.Equal(d.BehaviorTypes.Count, d.Behaviors.Count);
            foreach (BehaviorInfo info in d.Behaviors)
            {
                Assert.Empty(BehaviorSchema.CompletenessProblems(info));
                Assert.Empty(BehaviorSchema.ConfigProblems(info, info.ExampleJson, allowExtraKeys: false));
                // The hooks the module registered for the type are the hooks it documents.
                Assert.Equal(definition.Behaviors[info.Type].Hooks.OrderBy(h => h, StringComparer.Ordinal).ToArray(), info.Hooks.Select(h => h.Hook).OrderBy(h => h, StringComparer.Ordinal).ToArray());
            }
        }

        [Fact]
        public void AModuleWithoutMetadataPrintsNoBehaviorsPart()
        {
            ModuleDefinition definition = ModuleDefinition.Create("plain", "1").Behavior("P", new[] { "heartbeat" }, (call, context) => System.Threading.Tasks.Task.FromResult(BehaviorResult.Allow()));
            string json = ModuleRunner.Describe(definition);
            Assert.DoesNotContain("\"behaviors\"", json);
            ModuleDescription d = Parse(json);
            Assert.False(Assert.Single(d.CatalogueEntries()).HasMetadata);
        }

        // The module schemas were checked against the keys the modules read: the literal names in `call.Config, "x"` reads, from the source.
        [Theory]
        [InlineData("MUD.Modules.Hello/HelloModule.cs", "hello")]
        [InlineData("MUD.Modules.Desert/DesertModule.cs", "desert")]
        [InlineData("MUD.Modules.Temple/TempleModule.cs", "temple")]
        public void ModuleSchemaFieldNamesEqualTheConfigKeysTheModuleCodeReads(string file, string module)
        {
            var read = new SortedSet<string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(Source(file), "call\\.Config, \"(\\w+)\"")) { read.Add(m.Groups[1].Value); }
            Assert.NotEmpty(read);
            ModuleDescription d = Parse(ModuleRunner.Describe(Define(module)));
            var documented = new SortedSet<string>(d.Behaviors.SelectMany(b => b.Config.Select(f => f.Name)), StringComparer.Ordinal);
            Assert.Equal(read.ToArray(), documented.ToArray());
        }

        [Fact]
        public void TheTempleAndDesertDefaultsAreTheOnesTheCodeUses()
        {
            ModuleDescription temple = Parse(ModuleRunner.Describe(TempleModule.Define()));
            BehaviorInfo trap = temple.Behaviors.Single(b => b.Type == "DesertTempleTrap");
            Assert.Equal(new[] { "actor_msg", "group", "pit_room", "rearm_after_s", "room_msg" }, trap.Config.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
            Assert.Equal(TempleModule.DefaultRearmSeconds.ToString(), trap.Config.Single(f => f.Name == "rearm_after_s").Default);
            Assert.Equal("\"" + TempleModule.DefaultActorMessage + "\"", trap.Config.Single(f => f.Name == "actor_msg").Default);
            Assert.True(trap.Config.Single(f => f.Name == "pit_room").Required);
            BehaviorInfo lever = temple.Behaviors.Single(b => b.Type == "TempleLeverRoom");
            Assert.Equal(new[] { "group", "noun", "rearm_after_s", "traps", "verb" }, lever.Config.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
            BehaviorInfo storm = Parse(ModuleRunner.Describe(DesertModule.Define())).Behaviors.Single(b => b.Type == "DesertStormRoom");
            Assert.Equal(new[] { "next", "step_s" }, storm.Config.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        }

        // ---- ListBehaviors ----

        private sealed class Queries : IAdminQueries
        {
            public List<BsonDocument> Rooms = new List<BsonDocument>();
            public bool Fail;
            public List<BsonDocument> ListPlayers(string nameFilter, bool descending, int page, int pageSize, out int total) { total = 0; return new List<BsonDocument>(); }
            public BsonDocument FindPlayer(string nameKey) { return null; }
            public int CountAdmins() { return 0; }
            public List<BsonDocument> ListRooms() { return new List<BsonDocument>(); }
            public List<string> RoomIdsWithExitTo(string key) { return new List<string>(); }
            public List<BsonDocument> RoomsWithTemplateReward(string templateId) { return new List<BsonDocument>(); }
            public List<BsonDocument> ListRoomBehaviors() { if (Fail) { throw new InvalidOperationException("db down"); } return Rooms; }
        }

        private sealed class FakeModules : IModuleControl
        {
            public List<ModuleStatus> Statuses = new List<ModuleStatus>();
            public IReadOnlyList<ModuleStatus> GetStatuses() { return Statuses; }
            public string RequestStart(string name) { return null; }
            public string RequestStop(string name) { return null; }
            public string RequestRestart(string name) { return null; }
        }

        private static BsonDocument RoomWith(string key, params string[] moduleTypes)
        {
            var behaviors = new BsonArray(moduleTypes.Select(mt => (BsonValue)new BsonDocument { { "hook", "heartbeat" }, { "module", mt.Split('.')[0] }, { "type", mt.Split('.')[1] } }));
            return new BsonDocument { { "_id", key }, { "behaviors", behaviors } };
        }

        private sealed class Api
        {
            public AdminApi Value;
            public Queries Queries = new Queries();
            public FakeModules Modules = new FakeModules();
            public FakeItemTemplateStore Templates = new FakeItemTemplateStore();
            public string Creator, Player, Anonymous = "no-such-token";
        }

        private sealed class Host : IAdminHost
        {
            public string StartRoomKey { get { return "t.start"; } }
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { result = work(); return true; }
            public bool IsThrottled(string remoteKey) { return false; }
            public void RecordLoginOutcome(string remoteKey, bool success) { }
            public bool IsOnline(Player player) { return false; }
        }

        private sealed class Audit : IAuditStore
        {
            public void Insert(IReadOnlyList<AuditRecord> rows) { }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = new List<AuditRecord>(), Total = 0 }; }
        }

        private sealed class Person : Player
        {
            public Person(string name, MUD.Core.Repositories.Interfaces.IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        private static Api Build()
        {
            var api = new Api();
            var players = new SyncPlayerRepo();
            var rooms = new SyncRoomRepo();
            api.Value = new AdminApi(new Host(), players, rooms, api.Queries, new Audit(), new AdminSessions(), new FakeClock(), s => { }, max => 0, api.Modules, null, null, null, null, api.Templates);
            string Login(string name, bool creator)
            {
                var person = new Person(name, players);
                person.Roles.Creator = creator;
                players.Live.Add(person);
                players.Stored[person.Id] = person.ToBsonDocument();
                return api.Value.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
            }
            api.Creator = Login("Cora", true);
            api.Player = Login("Pat", false);
            return api;
        }

        [Fact]
        public void ListBehaviorsListsCoreFirstWithStateAndUsage()
        {
            Api a = Build();
            a.Queries.Rooms.Add(RoomWith("t.start", "secretexit.SecretExit", "status.Bleeding"));
            a.Queries.Rooms.Add(RoomWith("t.hall", "secretexit.SecretExit"));
            a.Templates.Items["t.apple"] = new ItemTemplateEntry { Id = "t.apple", Area = "t", Behaviors = { new BehaviorRef("command.entered", "food", "Food") } };
            ListBehaviorsReply reply = a.Value.ListBehaviors(new TokenRequest { Token = a.Creator });
            Assert.False(reply.UsageUnavailable);
            BehaviorSourceInfo core = reply.Sources[0];
            Assert.Equal("core", core.Source);
            Assert.Equal(BehaviorSourceState.Available, core.State);
            Assert.Equal(new[] { "Food", "SecretExit", "Bleeding", "Wand" }.OrderBy(x => x).ToArray(), reply.Behaviors.Where(b => b.Source == "core").Select(b => b.Type).OrderBy(x => x).ToArray());
            BehaviorEntry secret = reply.Behaviors.Single(b => b.Type == "SecretExit");
            Assert.Equal(2, secret.Usage.RoomCount);
            Assert.Equal(new[] { "t.hall", "t.start" }, secret.Usage.RoomKeys.ToArray());
            Assert.Equal(0, secret.Usage.ItemTemplateCount);
            Assert.Equal(11, secret.Config.Count);
            Assert.True(secret.Config.Single(c => c.Name == "open_for_s").HasMin);
            Assert.Equal(1, reply.Behaviors.Single(b => b.Type == "Food").Usage.ItemTemplateCount);
            Assert.Equal(new[] { "t.apple" }, reply.Behaviors.Single(b => b.Type == "Food").Usage.ItemTemplateIds.ToArray());
            Assert.Equal(0, reply.Behaviors.Single(b => b.Type == "Wand").Usage.RoomCount);
            Assert.All(reply.Behaviors.Where(b => b.Source == "core"), b => Assert.True(b.HasMetadata));
            // the declaring file travels on the wire (captured at build time, relative to the repository root)
            Assert.Equal("MUD.Core/Components/SecretExitBehavior.cs", secret.SourceFile);
            Assert.Equal("MUD.Core/Components/FoodBehavior.cs", reply.Behaviors.Single(b => b.Type == "Food").SourceFile);
        }

        [Fact]
        public void ListBehaviorsCapsTheKeysAtFiftyButCountsAll()
        {
            Api a = Build();
            for (int i = 0; i < 70; i++) { a.Queries.Rooms.Add(RoomWith("t.r" + i.ToString("000"), "secretexit.SecretExit")); }
            for (int i = 0; i < 55; i++) { a.Templates.Items["t.i" + i.ToString("000")] = new ItemTemplateEntry { Id = "t.i" + i.ToString("000"), Area = "t", Behaviors = { new BehaviorRef("command.entered", "secretexit", "SecretExit") } }; }
            BehaviorEntry entry = a.Value.ListBehaviors(new TokenRequest { Token = a.Creator }).Behaviors.Single(b => b.Type == "SecretExit");
            Assert.Equal(70, entry.Usage.RoomCount);
            Assert.Equal(50, entry.Usage.RoomKeys.Count);
            Assert.Equal("t.r000", entry.Usage.RoomKeys[0]);
            Assert.Equal(55, entry.Usage.ItemTemplateCount);
            Assert.Equal(50, entry.Usage.ItemTemplateIds.Count);
        }

        [Fact]
        public void ListBehaviorsShowsModulesWithStatesAndTheirMetadata()
        {
            Api a = Build();
            ModuleDescription temple = Parse(ModuleRunner.Describe(TempleModule.Define()));
            ModuleDescription bare = Parse(Old);
            a.Modules.Statuses.Add(new ModuleStatus { Name = "temple", State = ModuleState.Ready, Version = "1.0.0", Catalogue = temple.CatalogueEntries(), EverStarted = true });
            a.Modules.Statuses.Add(new ModuleStatus { Name = "old", State = ModuleState.Stopped, Catalogue = bare.CatalogueEntries(), EverStarted = false });
            a.Modules.Statuses.Add(new ModuleStatus { Name = "gone", State = ModuleState.Stopped, FolderMissing = true, Catalogue = null });
            a.Modules.Statuses.Add(new ModuleStatus { Name = "was", State = ModuleState.Stopped, EverStarted = true, Catalogue = new BehaviorInfo[0] });
            a.Modules.Statuses.Add(new ModuleStatus { Name = "bad", State = ModuleState.Failed, Catalogue = new BehaviorInfo[0] });
            ListBehaviorsReply reply = a.Value.ListBehaviors(new TokenRequest { Token = a.Creator });
            Dictionary<string, BehaviorSourceInfo> sources = reply.Sources.ToDictionary(s => s.Source);
            Assert.Equal(BehaviorSourceState.Running, sources["module:temple"].State);
            Assert.Equal(BehaviorSourceState.NotStarted, sources["module:old"].State);
            Assert.Equal(BehaviorSourceState.FolderMissing, sources["module:gone"].State);
            Assert.Equal(BehaviorSourceState.Stopped, sources["module:was"].State);
            Assert.Equal(BehaviorSourceState.Unavailable, sources["module:bad"].State);
            Assert.False(sources["module:gone"].Described);
            Assert.True(sources["module:temple"].Described);
            BehaviorEntry trap = reply.Behaviors.Single(b => b.Module == "temple" && b.Type == "DesertTempleTrap");
            Assert.Equal("module:temple", trap.Source);
            Assert.Equal(BehaviorSourceState.Running, trap.State);
            Assert.True(trap.HasMetadata);
            Assert.True(trap.Config.Single(c => c.Name == "pit_room").Required);
            BehaviorEntry noMeta = reply.Behaviors.Single(b => b.Module == "old" && b.Type == "A");
            Assert.False(noMeta.HasMetadata);
            Assert.Equal(BehaviorSourceState.NotStarted, noMeta.State);
        }

        [Fact]
        public void ListBehaviorsListsStoredBehaviorsNothingProvidesAsDormantWithCounts()
        {
            Api a = Build();
            a.Modules.Statuses.Add(new ModuleStatus { Name = "temple", State = ModuleState.Stopped, Catalogue = Parse(ModuleRunner.Describe(TempleModule.Define())).CatalogueEntries() });
            a.Queries.Rooms.Add(RoomWith("t.a", "temple.DesertTempleTrap", "secretexit.SecrtExit", "ghost.Haunt"));
            a.Queries.Rooms.Add(RoomWith("t.b", "ghost.Haunt"));
            a.Templates.Items["t.x"] = new ItemTemplateEntry { Id = "t.x", Area = "t", Behaviors = { new BehaviorRef("item.take", "ghost", "Haunt") } };
            ListBehaviorsReply reply = a.Value.ListBehaviors(new TokenRequest { Token = a.Creator });
            List<BehaviorEntry> dormant = reply.Behaviors.Where(b => b.Source == "dormant").ToList();
            Assert.Equal(new[] { "ghost.Haunt", "secretexit.SecrtExit" }, dormant.Select(d => d.Module + "." + d.Type).ToArray());
            Assert.All(dormant, d => { Assert.Equal(BehaviorSourceState.Dormant, d.State); Assert.False(d.HasMetadata); });
            BehaviorEntry ghost = dormant[0];
            Assert.Equal(2, ghost.Usage.RoomCount);
            Assert.Equal(1, ghost.Usage.ItemTemplateCount);
            // The module's own behavior is not dormant even though the module is stopped.
            Assert.DoesNotContain(dormant, d => d.Type == "DesertTempleTrap");
            Assert.Equal(1, reply.Behaviors.Single(b => b.Type == "DesertTempleTrap").Usage.RoomCount);
        }

        [Fact]
        public void ACoreBehaviorCannotBeShadowedByAModule()
        {
            Api a = Build();
            a.Modules.Statuses.Add(new ModuleStatus { Name = "secretexit", State = ModuleState.Ready, Catalogue = new[] { BehaviorInfo.Bare("secretexit", "SecretExit") } });
            ListBehaviorsReply reply = a.Value.ListBehaviors(new TokenRequest { Token = a.Creator });
            BehaviorEntry entry = Assert.Single(reply.Behaviors, b => b.Type == "SecretExit");
            Assert.Equal("core", entry.Source);
        }

        [Fact]
        public void ListBehaviorsSaysWhenUsageCouldNotBeRead()
        {
            Api a = Build();
            a.Queries.Fail = true;
            ListBehaviorsReply reply = a.Value.ListBehaviors(new TokenRequest { Token = a.Creator });
            Assert.True(reply.UsageUnavailable);
            Assert.NotEmpty(reply.Behaviors);
            Assert.All(reply.Behaviors, b => Assert.Equal(0, b.Usage.RoomCount));
        }

        [Fact]
        public void ListBehaviorsNeedsACreator()
        {
            Api a = Build();
            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => a.Value.ListBehaviors(new TokenRequest { Token = a.Anonymous })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => a.Value.ListBehaviors(new TokenRequest { Token = a.Player })).Failure);
        }

        [Fact]
        public void EveryStringOfTheReplyIsCappedAndFreeOfMarkup()
        {
            Api a = Build();
            BehaviorInfo big = Parse("{\"name\":\"m\",\"contract_version\":1,\"behavior_types\":[\"A\"],\"behaviors\":[{\"type\":\"A\",\"title\":\"<i>t</i>\",\"summary\":\"<b>s</b>\"}]}").Behaviors[0];
            a.Modules.Statuses.Add(new ModuleStatus { Name = "m", State = ModuleState.Ready, Catalogue = new[] { big } });
            ListBehaviorsReply reply = a.Value.ListBehaviors(new TokenRequest { Token = a.Creator });
            foreach (BehaviorEntry entry in reply.Behaviors)
            {
                Assert.True(entry.Title.Length <= BehaviorLimits.TitleMax);
                Assert.True(entry.Summary.Length <= BehaviorLimits.SummaryMax);
                Assert.True(entry.Description.Length <= BehaviorLimits.DescriptionMax);
                Assert.DoesNotContain("<", entry.Title + entry.Summary + entry.Description + entry.Notes);
            }
        }
    }
}
