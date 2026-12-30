using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Areas;
using MUD.Core.Behaviors;
using MUD.Core.Behaviors.Livings;
using MUD.Core.Commands;
using MUD.Core.Components;
using MUD.Core.GameObjects;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-30 #2: behaviors, what a creator does with them in the game and what players then experience
    // (specs/BEHAVIOR_CATALOGUE.md, specs/ROOM_FILES.md behaviors list, the `behavior` and `apply` creator commands, the core
    // behaviors SecretExit and Bleeding). A typed line goes into Player.DataReceivedHandler of a real Player in a real Room of a real
    // World; the world's own command discovery supplies `behavior` and `apply`. Heartbeats are delivered by the world's dispatcher and
    // the fake clock. In-memory repositories only (SyncRoomRepo, FakePlayerRepo, area repositories). No Mongo, no network.
    // Cases are listed in docs/integration-tests/behaviors.md (ids BH-nn are in the test comments).
    [Collection("World construction")]
    public class BehaviorsIntegrationTests : IDisposable
    {
        private readonly FakeClock _clock = new FakeClock();
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bh-" + Guid.NewGuid().ToString("N"));

        private IDisposable _binding;

        public void Dispose() { _binding?.Dispose(); try { Directory.Delete(_dir, true); } catch (Exception) { } }

        private sealed class TestWorld : World
        {
            public readonly SyncRoomRepo Rooms;
            public TestWorld(IClock clock, SyncRoomRepo rooms) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { Rooms = rooms; }
            public override Room GetRoom(string roomId) { return Rooms.Get(roomId); }
        }

        private class Person : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public Person(World world, CommandQueue queue, FakePlayerRepo repo) : base(world, queue, repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
            public string All { get { return string.Join("\n", Heard); } }
        }

        private class Mob : NPC
        {
            public readonly List<string> Heard = new List<string>();
            public Mob(string name) : base(null) { ShortDescription = name; Handles = new List<string> { name }; Plurals = new List<string>(); }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public TestWorld World;
            public CommandQueue Queue;
            public Room Hall, Vault;
            public Person Cy, Ann, Bob; // creator, player who will find the hidden button, player who will not
        }

        private Scene NewScene()
        {
            var s = new Scene();
            s.World = new TestWorld(_clock, s.Rooms);
            _binding = s.World.Events.Bind(); // what World.Start does: the dispatcher is current, so a heartbeat entry puts its holder in the index
            s.Queue = (CommandQueue)typeof(World).GetField("_commandQueue", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(s.World);
            s.Hall = new Room(s.Rooms) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A plain hall.", Exits = new List<Exit>() };
            s.Vault = new Room(s.Rooms) { Id = "t.vault", ShortDescription = "a vault", LongDescription = "A cold vault.", Exits = new List<Exit> { new Exit { Name = "up", DestinationId = "t.hall" } } };
            s.Hall.Search.Entries.Add(new SearchEntry
            {
                EntryId = "floor_search", Target = "floor",
                Discovery = new SearchDiscovery { FlagId = "hidden_button", Found = "You search the floor and find a small hidden button!", Again = "You have already found the button here." }
            });
            s.Rooms.Insert(s.Hall); s.Rooms.Insert(s.Vault);
            s.Hall.RebuildExitCommands(); s.Vault.RebuildExitCommands();
            s.Cy = Join(s, "Cy", true); s.Ann = Join(s, "Ann", false); s.Bob = Join(s, "Bob", false);
            Clear(s);
            return s;
        }

        private Person Join(Scene s, string name, bool creator)
        {
            var p = new Person(s.World, s.Queue, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), ShortDescription = name, Race = "elf", KnownCommands = new[] { "search", "down", "up" } };
            p.Roles.Creator = creator;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            p.Repo.Docs[p.Id] = p.ToBsonDocument();
            s.World.Players.Add(p);
            s.Hall.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = s.Hall; p.CurrentLocationId = s.Hall.Id;
            return p;
        }

        private static void Clear(Scene s) { foreach (var p in new[] { s.Cy, s.Ann, s.Bob }) { p.Heard.Clear(); } }

        private static string Type(Person p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); return p.All; }

        private const string SecretConfig = "{\"discovery\":\"hidden_button\",\"to\":\"t.vault\",\"open_for_s\":30,\"press_msg\":\"You press the button.\",\"open_msg\":\"Stairs appear in the floor.\",\"close_msg\":\"The floor grinds shut.\",\"close_dest_msg\":\"The stairs above seal.\"}";

        // The creator wires the secret exit in the game, as the specs describe: one entry under each of the two hooks.
        private static void WireSecretExit(Scene s)
        {
            Type(s.Cy, "behavior here add command.entered secretexit SecretExit " + SecretConfig);
            Type(s.Cy, "behavior here add heartbeat secretexit SecretExit " + SecretConfig);
        }

        private void Heartbeat(Scene s) { s.World.Events.DeliverIndexedHeartbeats(); }

        // ---------------------------------------------------------------- who may use them

        // BH-01
        [Theory]
        [InlineData("behavior here list")]
        [InlineData("behavior me add heartbeat status Bleeding")]
        [InlineData("apply bleeding to me")]
        public void APlainPlayerTypingABehaviorCreatorCommand_IsToldItIsNotRecognized_AndNothingChanges(string line)
        {
            var s = NewScene();
            Assert.Equal("Command not recognized.", Type(s.Ann, line));
            Assert.Empty(s.Hall.Behaviors);
            Assert.Empty(s.Ann.Behaviors ?? new List<BehaviorRef>());
            Assert.False(BleedingStatus.IsBleeding(s.Ann));
        }

        // ---------------------------------------------------------------- the behavior command

        // BH-02
        [Fact]
        public void BehaviorList_OnABareRoom_SaysThereAreNone_AndAddingOneShowsItInTheList_AndStoresIt()
        {
            var s = NewScene();
            Assert.Equal("No behavior entries on room t.hall.", Type(s.Cy, "behavior here list"));

            string added = Type(s.Cy, "behavior here add heartbeat demo Pulse {\"n\": 3}");
            Assert.StartsWith("Added ", added);
            Assert.Contains("to room t.hall.", added);

            string listed = Type(s.Cy, "behavior here list");
            Assert.Contains("1 behavior entry on room t.hall:", listed);
            Assert.Contains("heartbeat demo Pulse priority 0", listed);
            Assert.Contains("\"n\" : 3", listed);

            BsonArray stored = s.Rooms.Stored["t.hall"]["behaviors"].AsBsonArray;
            Assert.Single(stored);
            Assert.Equal("heartbeat", stored[0]["hook"].AsString);
            Assert.Equal("demo", stored[0]["module"].AsString);
            Assert.Equal("Pulse", stored[0]["type"].AsString);
            Assert.Equal(3, stored[0]["config"]["n"].ToInt32());
        }

        // BH-03
        [Fact]
        public void BehaviorAdd_Refusals_NameTheProblem_AndChangeNothing()
        {
            var s = NewScene();
            Assert.StartsWith("Not added: ", Type(s.Cy, "behavior here add nosuchhook demo Pulse"));
            Assert.Contains("The config is not a valid JSON object", Type(s.Cy, "behavior here add heartbeat demo Pulse {not json"));
            Assert.StartsWith("Syntax:", Type(s.Cy, "behavior here add heartbeat demo"));
            Assert.StartsWith("Syntax:", Type(s.Cy, "behavior here"));
            Assert.StartsWith("Syntax:", Type(s.Cy, "behavior here list extra"));
            Assert.Contains("You cannot find 'unicorn'", Type(s.Cy, "behavior unicorn list"));
            Assert.Empty(s.Hall.Behaviors);

            Type(s.Cy, "behavior here add heartbeat demo Pulse");
            string again = Type(s.Cy, "behavior here add heartbeat demo Pulse {\"n\":1}");
            Assert.StartsWith("Not added: an entry for hook 'heartbeat', module 'demo', type 'Pulse' already exists; remove it first.", again);
            Assert.Single(s.Hall.Behaviors);
            Assert.Equal(0, s.Hall.Behaviors[0].Config.ElementCount); // the first entry was not replaced
        }

        // BH-04
        [Fact]
        public void BehaviorRemove_TakesTheEntryOffTheRoom_AndOffTheStoredRoom_AndAnUnknownEntryIsRefused()
        {
            var s = NewScene();
            Type(s.Cy, "behavior here add heartbeat demo Pulse");
            Assert.Equal("No entry heartbeat demo Other on room t.hall.", Type(s.Cy, "behavior here remove heartbeat demo Other"));
            Assert.Single(s.Hall.Behaviors);

            Assert.Equal("Removed heartbeat demo Pulse from room t.hall.", Type(s.Cy, "behavior here remove heartbeat demo Pulse"));
            Assert.Empty(s.Hall.Behaviors);
            Assert.Empty(s.Rooms.Stored["t.hall"]["behaviors"].AsBsonArray);
            Assert.Equal("No behavior entries on room t.hall.", Type(s.Cy, "behavior here list"));
        }

        // BH-05
        [Fact]
        public void BehaviorOnAnItemYouCarry_AndOnYourself_IsKept_AndSavedWithThePlayer()
        {
            var s = NewScene();
            s.Cy.Inventory.Add(new InventoryItem { Id = "i.lamp", ShortDescription = "a brass lamp", Handles = new List<string> { "lamp" }, Plurals = new List<string>() });

            Assert.Contains("Added ", Type(s.Cy, "behavior lamp add item.used demo Glow {\"colour\":\"red\"}"));
            Assert.Contains("1 behavior entry on a brass lamp:", Type(s.Cy, "behavior lamp list"));
            Assert.Contains("Added ", Type(s.Cy, "behavior me add heartbeat demo Aura"));
            Assert.Contains("1 behavior entry on", Type(s.Cy, "behavior me list"));

            BsonDocument stored = s.Cy.Repo.Docs["p.cy"];
            Assert.Equal("Aura", stored["behaviors"].AsBsonArray.Single()["type"].AsString);
            Assert.Contains("Glow", stored["Inventory"].ToJson());

            Assert.Contains("You cannot find 'sword'", Type(s.Cy, "behavior sword list"));
            Assert.Equal("Removed item.used demo Glow from a brass lamp.", Type(s.Cy, "behavior lamp remove item.used demo Glow"));
        }

        // BH-05b
        [Fact]
        public void BehaviorOnAnItemLyingInTheRoom_IsStoredWithTheRoomState()
        {
            var s = NewScene();
            s.Hall.Items.Add(new InventoryItem { Id = "i.rock", ShortDescription = "a grey rock", Handles = new List<string> { "rock" }, Adjectives = new List<string> { "grey" }, Plurals = new List<string>() });
            Assert.Contains("Added ", Type(s.Cy, "behavior rock add item.take demo Curse"));
            Assert.Contains("Curse", s.Rooms.Stored["t.hall"].ToJson());
            Assert.Contains("1 behavior entry on a grey rock:", Type(s.Cy, "behavior grey rock list"));
        }

        // BH-05c
        [Fact]
        public void BehaviorKeywordAndActionWithCapitals_AreUnderstood()
        {
            var s = NewScene();
            Assert.Contains("Added ", Type(s.Cy, "Behavior here add heartbeat demo Pulse"));
            Assert.Contains("1 behavior entry on room t.hall:", Type(s.Cy, "BEHAVIOR here list"));
        }

        // BH-05d: observation. The in-game add path does not use the catalogue validator (BEHAVIOR_CATALOGUE.md "The editor"): a key the schema does not name is stored.
        [Fact]
        public void BehaviorAdd_InGame_StoresAConfigKeyTheCatalogueDoesNotName_AsTheSpecSays()
        {
            var s = NewScene();
            Assert.Contains("Added ", Type(s.Cy, "behavior here add heartbeat secretexit SecretExit {\"discovry\":\"typo\"}"));
            Assert.Equal("typo", s.Hall.Behaviors.Single().Config["discovry"].AsString);
        }

        // BH-06
        [Fact]
        public void BehaviorOnAFeature_IsRefused_AsFeaturesCannotCarryBehaviors()
        {
            var s = NewScene();
            s.Hall.Features.Add(new Feature { ShortDescription = "an oak chair", Handles = new List<string> { "chair" }, Plurals = new List<string>(), LongDescription = "A chair." });
            string said = Type(s.Cy, "behavior chair list");
            Assert.StartsWith("You cannot find 'chair'", said);
            Assert.DoesNotContain("behavior entr", said);
        }

        // ---------------------------------------------------------------- the secret exit, end to end

        // BH-10
        [Fact]
        public void SecretExit_FoundBySearching_OpensOnPress_IsWalkable_AndGrindsShutAtTheHeartbeat()
        {
            var s = NewScene();
            WireSecretExit(s);
            Assert.Equal(2, s.Hall.Behaviors.Count);

            // Before finding: the verb is just an unknown command and leaks nothing.
            Assert.Equal("Command not recognized.", Type(s.Ann, "press button"));
            Assert.False(s.Hall.HasTemporaryExit("down"));

            Type(s.Ann, "search floor");
            _clock.Advance(SearchCommand.SearchDuration);
            s.Queue.Dispatch();
            Assert.Contains("find a small hidden button", s.Ann.All);

            Clear(s);
            Type(s.Ann, "press button");
            Assert.Contains("You press the button.", s.Ann.All);
            Assert.Contains("Stairs appear in the floor.", s.Ann.All);
            Assert.Contains("Stairs appear in the floor.", s.Bob.All);
            Assert.True(s.Hall.HasTemporaryExit("down"));

            // Anyone may walk the opened exit, also Bob who never found the button.
            Type(s.Bob, "down");
            Assert.Same(s.Vault, s.Bob.CurrentLocation);

            // Pressing again says it is open; the time is not extended.
            Assert.Contains("already open", Type(s.Ann, "press button"));

            // Not yet time: still open. After the time: shut, and both rooms are told.
            _clock.Advance(TimeSpan.FromSeconds(29)); Heartbeat(s);
            Assert.True(s.Hall.HasTemporaryExit("down"));
            Clear(s);
            _clock.Advance(TimeSpan.FromSeconds(2)); Heartbeat(s);
            Assert.False(s.Hall.HasTemporaryExit("down"));
            Assert.Contains("The floor grinds shut.", s.Ann.All);
            Assert.Contains("The stairs above seal.", s.Bob.All);

            // The hall has no exit down any more; Bob is in the vault and can still walk up.
            Assert.Equal("Command not recognized.", Type(s.Ann, "down"));
            Type(s.Bob, "up");
            Assert.Same(s.Hall, s.Bob.CurrentLocation);
        }

        // BH-11
        [Fact]
        public void SecretExit_NeverEntersTheStoredRoom_AndAFreshLoadOfTheStoredRoomStartsClosed()
        {
            var s = NewScene();
            WireSecretExit(s);
            Type(s.Ann, "search floor"); _clock.Advance(SearchCommand.SearchDuration); s.Queue.Dispatch();
            Type(s.Ann, "press button");
            Assert.True(s.Hall.HasTemporaryExit("down"));

            s.Hall.Save();
            BsonDocument stored = s.Rooms.Stored["t.hall"];
            Assert.DoesNotContain("down", stored["Exits"].ToJson());
            Assert.Equal(2, stored["behaviors"].AsBsonArray.Count);

            Room reloaded = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Room>(stored);
            Assert.False(reloaded.HasTemporaryExit("down"));
            Assert.Equal(2, reloaded.Behaviors.Count);
            Assert.Equal("hidden_button", reloaded.Behaviors[0].Config["discovery"].AsString);
        }

        // BH-12
        [Fact]
        public void SecretExit_WithOnlyTheHeartbeatEntry_NeverOpens_AndWithOnlyTheCommandEntry_NeverCloses()
        {
            var s = NewScene();
            Type(s.Cy, "behavior here add heartbeat secretexit SecretExit " + SecretConfig);
            Type(s.Ann, "search floor"); _clock.Advance(SearchCommand.SearchDuration); s.Queue.Dispatch();
            Assert.Equal("Command not recognized.", Type(s.Ann, "press button"));

            Type(s.Cy, "behavior here remove heartbeat secretexit SecretExit");
            Type(s.Cy, "behavior here add command.entered secretexit SecretExit " + SecretConfig);
            Type(s.Ann, "press button");
            Assert.True(s.Hall.HasTemporaryExit("down"));
            _clock.Advance(TimeSpan.FromMinutes(10)); Heartbeat(s);
            Assert.True(s.Hall.HasTemporaryExit("down")); // nothing closes it: the spec says the room needs both entries
        }

        // BH-13
        [Fact]
        public void SecretExit_PointingAtAMissingRoom_PressesButNothingHappens()
        {
            var s = NewScene();
            string config = SecretConfig.Replace("t.vault", "t.nowhere");
            Type(s.Cy, "behavior here add command.entered secretexit SecretExit " + config);
            Type(s.Ann, "search floor"); _clock.Advance(SearchCommand.SearchDuration); s.Queue.Dispatch();
            Assert.Equal("You press the button, but nothing happens.", Type(s.Ann, "press button"));
            Assert.False(s.Hall.HasTemporaryExit("down"));
        }

        // ---------------------------------------------------------------- dormant entries

        // BH-20
        [Fact]
        public void ADormantEntry_IsStoredAndListed_ButDoesNothing_AndNoHeartbeatOrCommandFails()
        {
            var s = NewScene();
            Type(s.Cy, "behavior here add heartbeat typo SecrtExit " + SecretConfig);
            Type(s.Cy, "behavior here add command.entered typo SecrtExit " + SecretConfig);
            Assert.Contains("2 behavior entries on room t.hall:", Type(s.Cy, "behavior here list"));

            Type(s.Ann, "search floor"); _clock.Advance(SearchCommand.SearchDuration); s.Queue.Dispatch();
            Assert.Equal("Command not recognized.", Type(s.Ann, "press button"));
            Heartbeat(s); s.Ann.DoHeartbeat();
            Assert.Equal(0, s.World.Events.HandlerFailures);
            Assert.Contains("A plain hall.", Type(s.Ann, "look"));
            Assert.False(s.Hall.HasTemporaryExit("down"));
        }

        // ---------------------------------------------------------------- bleeding

        // BH-30
        [Fact]
        public void ApplyBleeding_ToYourself_ShowsTheFlowEachHeartbeat_AndStopsWhenTheDurationRunsOut()
        {
            var s = NewScene();
            Assert.Equal("Applied bleeding.", Type(s.Cy, "apply bleeding to me").Split('\n').Last());
            Assert.True(BleedingStatus.IsBleeding(s.Cy));
            Assert.Contains("Blood begins to flow", s.Cy.All);
            Assert.NotNull(s.Cy.FindBehavior(BehaviorHooks.Heartbeat, "status", "Bleeding"));
            Assert.Contains("already bleeding", Type(s.Cy, "apply bleeding to me"));

            s.Cy.SetComponent(BleedingStatus.ComponentFullName, new BsonDocument(BleedingStatus.DurationField, 3));
            s.Cy.Heard.Clear();
            s.Cy.DoHeartbeat(); s.Cy.DoHeartbeat();
            Assert.Equal(2, s.Cy.Heard.Count(m => m == "You continue to bleed from your wounds."));
            Assert.Equal(1, BleedingStatus.RemainingDuration(s.Cy));
            Assert.True(BleedingStatus.IsBleeding(s.Cy));

            s.Cy.DoHeartbeat();
            Assert.Contains("The flow of blood slows to a trickle and then stops.", s.Cy.All);
            Assert.False(BleedingStatus.IsBleeding(s.Cy));
            Assert.Null(s.Cy.FindBehavior(BehaviorHooks.Heartbeat, "status", "Bleeding"));
            s.Cy.Heard.Clear();
            s.Cy.DoHeartbeat();
            Assert.Empty(s.Cy.Heard);
        }

        // BH-31
        [Fact]
        public void ApplyBleeding_ToAnotherPlayer_AndToAnNpc_AndTheRefusals()
        {
            var s = NewScene();
            var rat = new Mob("rat");
            s.Hall.EnterRoom(rat, "A rat scurries in.");
            rat.CurrentLocation = s.Hall;
            Clear(s);

            Assert.Equal("Applied bleeding.", Type(s.Cy, "apply bleeding to ann"));
            Assert.Contains("Blood begins to flow from your wounds.", s.Ann.All);
            Assert.True(BleedingStatus.IsBleeding(s.Ann));
            Assert.Equal("Applied bleeding.", Type(s.Cy, "apply bleeding to rat"));
            Assert.True(BleedingStatus.IsBleeding(rat));
            Assert.Contains("already bleeding", Type(s.Cy, "apply bleeding to rat"));

            Assert.Contains("You cannot find 'zed'", Type(s.Cy, "apply bleeding to zed"));
            Assert.StartsWith("Syntax: apply <status name> to <living>", Type(s.Cy, "apply bleeding"));
            Assert.StartsWith("Syntax: apply <status name> to <living>", Type(s.Cy, "apply poison to me"));
            Assert.False(BleedingStatus.IsBleeding(s.Bob));
        }

        // BH-32
        [Fact]
        public void TheWorldHeartbeat_BleedsAnNpc_ThroughTheHeartbeatIndex_UntilItStops()
        {
            var s = NewScene();
            var rat = new Mob("rat");
            s.Hall.EnterRoom(rat, "A rat scurries in.");
            rat.CurrentLocation = s.Hall;
            Type(s.Cy, "apply bleeding to rat");
            rat.SetComponent(BleedingStatus.ComponentFullName, new BsonDocument(BleedingStatus.DurationField, 2));
            rat.Heard.Clear();

            Heartbeat(s);
            Assert.Equal(1, BleedingStatus.RemainingDuration(rat));
            Heartbeat(s);
            Assert.False(BleedingStatus.IsBleeding(rat));
            Assert.Contains("The flow of blood slows to a trickle and then stops.", string.Join("\n", rat.Heard));
            Heartbeat(s);
            Assert.Equal(0, s.World.Events.HandlerFailures);
        }

        // BH-33
        [Fact]
        public void BleedingOfAPlayer_IsSavedWithThePlayer_AndGoneFromTheStoredPlayerOnceItEnds()
        {
            var s = NewScene();
            Type(s.Cy, "apply bleeding to ann");
            s.Ann.SetComponent(BleedingStatus.ComponentFullName, new BsonDocument(BleedingStatus.DurationField, 2));
            Assert.True(s.Ann.Save(true));
            BsonDocument stored = s.Ann.Repo.Docs["p.ann"];
            Assert.Equal(2, stored["components"]["status"]["bleeding"]["duration"].ToInt32());
            Assert.Contains("Bleeding", stored["behaviors"].ToJson());

            s.Ann.DoHeartbeat(); s.Ann.DoHeartbeat();
            Assert.False(BleedingStatus.IsBleeding(s.Ann));
            Assert.True(s.Ann.Save(true));
            stored = s.Ann.Repo.Docs["p.ann"];
            Assert.DoesNotContain("bleeding", stored.ToJson());
            Assert.False(stored.Contains("behaviors") && stored["behaviors"].AsBsonArray.Count > 0, "stored: " + stored["behaviors"]);
        }

        // ---------------------------------------------------------------- area files

        private const string AreaWithBehaviors = @"
area:
  schema_version: 1
  prefix: t
  name: Test land
  description: A small test area.
rooms:
  - key: cellar
    short: a cellar
    long: |
      A damp cellar.
    coords: {x: 0, y: 0, z: 0}
    behaviors:
      - hook: command.entered
        module: secretexit
        type: SecretExit
        config: {discovery: hidden_button, to: t.vault, dir: down}
      - hook: heartbeat
        module: secretexit
        type: SecretExit
        config: {discovery: hidden_button, to: t.vault, dir: down}
  - key: vault
    short: a vault
    long: A vault.
    coords: {x: 0, y: 0, z: -1}
";

        // BH-40
        [Fact]
        public void AnAreaFile_WithBehaviors_IsImportedOntoTheRoom_RunsInTheGame_AndExportsBack()
        {
            Directory.CreateDirectory(_dir);
            var s = NewScene();
            var rooms = s.Rooms;
            var areas = new FakeAreaRepository();
            var settings = new WorldSettings { ContentDirectory = _dir };
            s.World.CreatorCommands.Commands["import"] = new ImportCommand(rooms, settings, areas, new FakeItemTemplateRepository(), new FakeNpcTemplateRepository());
            s.World.CreatorCommands.Commands["export"] = new ExportCommand(rooms, settings, areas, new FakeNpcTemplateRepository());
            File.WriteAllText(Path.Combine(_dir, "t.yaml"), AreaWithBehaviors);

            string said = Type(s.Cy, "import t");
            Assert.Contains("Import complete", said);

            Assert.True(rooms.Stored.ContainsKey("t.cellar"), "stored: " + string.Join(",", rooms.Stored.Keys));
            // The importer stores; a room is brought to life when somebody first goes there (the repository cache). Do the same here.
            Room cellar = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Room>(rooms.Stored["t.cellar"]);
            rooms.Cache["t.cellar"] = cellar;
            cellar.RebuildExitCommands();
            Assert.NotNull(cellar);
            Assert.Equal(2, cellar.Behaviors.Count);
            Assert.Equal("hidden_button", cellar.Behaviors.First().Config["discovery"].AsString);
            BsonArray stored = rooms.Stored["t.cellar"]["behaviors"].AsBsonArray;
            Assert.Equal(2, stored.Count);

            Type(s.Cy, "navigate t.cellar");
            Assert.Contains("2 behavior entries on room t.cellar:", Type(s.Cy, "behavior here list"));

            // Re-import is idempotent: still two entries, not four.
            Type(s.Cy, "import t");
            Assert.Equal(2, rooms.Stored["t.cellar"]["behaviors"].AsBsonArray.Count);

            Assert.DoesNotContain("Could not", Type(s.Cy, "export area t"));
            string exported = File.ReadAllText(Path.Combine(_dir, "t.yaml"));
            Assert.Contains("module: secretexit", exported);
            Assert.Contains("type: SecretExit", exported);
            Assert.Contains("hidden_button", exported);
            Assert.Equal(2, exported.Split(new[] { "type: SecretExit" }, StringSplitOptions.None).Length - 1);
        }

        // BH-41
        [Fact]
        public void AnAreaFile_WithABadBehaviorHook_IsRefused_AndNoRoomIsChanged()
        {
            Directory.CreateDirectory(_dir);
            var s = NewScene();
            var settings = new WorldSettings { ContentDirectory = _dir };
            s.World.CreatorCommands.Commands["import"] = new ImportCommand(s.Rooms, settings, new FakeAreaRepository(), new FakeItemTemplateRepository(), new FakeNpcTemplateRepository());
            File.WriteAllText(Path.Combine(_dir, "t.yaml"), AreaWithBehaviors.Replace("hook: heartbeat", "hook: nosuchhook"));
            string said = Type(s.Cy, "import t");
            Assert.DoesNotContain("Import complete", said);
            Assert.Null(s.Rooms.Get("t.cellar"));
        }
    }
}
