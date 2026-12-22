using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Components;
using MUD.Core.GameObjects;
using MUD.Core.NpcTemplates;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-22 #4: stealth, the hidden state and the search command (specs/STEALTH.md; the search component of ROOM_FILES).
    // A typed line goes into Player.DataReceivedHandler of real Players in real Rooms of a real World; a second player in the room and a third elsewhere
    // show who hears what. The hide command itself is a learned command of the thievesguild module (MODULES 5.4), so a case puts a player into the hidden
    // state with Living.Hide(), the call that the module's living.conceal action makes (ConcealActionTests covers that action through the module host).
    // Cases are listed in docs/integration-tests/stealth.md (ids SL-nn are in the test comments). No Mongo, no network.
    [Collection("World construction")]
    public class StealthIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private sealed class TestWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        private class SneakPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public readonly CommandQueue Queue;
            public SneakPlayer(World world, CommandQueue queue, FakePlayerRepo repo) : base(world, queue, repo) { Repo = repo; Queue = queue; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public TestWorld World;
            public Room Hall, Cellar;
            public SneakPlayer Ann, Bob, Cy;
        }

        // The one command queue of the running game: commands resolved by DI (search) are built on the world's queue, so players share it, as they do live.
        private static CommandQueue WorldQueue(World world)
        {
            return (CommandQueue)typeof(World).GetField("_commandQueue", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(world);
        }

        private SneakPlayer Join(Scene s, string name, Room room)
        {
            var repo = new FakePlayerRepo();
            var p = new SneakPlayer(s.World, WorldQueue(s.World), repo) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        // Hall --north--> Cellar (and back south). Ann and Bob in the hall, Cy in the cellar.
        private Scene NewScene()
        {
            var s = new Scene { World = new TestWorld(_clock) };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A fine hall." };
            s.Cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A damp cellar." };
            s.World.Rooms[s.Hall.Id] = s.Hall; s.World.Rooms[s.Cellar.Id] = s.Cellar;
            s.Hall.Exits.Add(new Exit { Name = "north", DestinationId = "t.cellar" });
            s.Cellar.Exits.Add(new Exit { Name = "south", DestinationId = "t.hall" });
            s.Ann = Join(s, "Ann", s.Hall); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Cellar);
            ClearAll(s);
            return s;
        }

        private static void Type(SneakPlayer p, string line) { p.DataReceivedHandler(null, line); }

        private static void ClearAll(Scene s) { foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); } }

        private const string NoLonger = "You are no longer hidden.";

        // SL-01
        [Fact]
        public void Look_HiddenPlayerIsLeftOutForOthers_ButTheHiderSeesTheRoomAndTheOthers()
        {
            var s = NewScene();
            s.Ann.Hide();
            Type(s.Bob, "look");
            string bobSees = s.Bob.Heard.Single();
            Assert.StartsWith("a hall (t.hall)\r\nA fine hall.\r\n", bobSees);
            Assert.DoesNotContain("Ann", bobSees);
            Assert.DoesNotContain("is here", bobSees); // nobody else is visible to Bob
            s.Bob.Heard.Clear();
            Type(s.Ann, "look");
            string annSees = s.Ann.Heard.Single();
            Assert.Contains("Bob is here.", annSees);
            Assert.DoesNotContain("Ann is here", annSees);
            Assert.True(s.Ann.IsHidden); // looking does not reveal
            Assert.Empty(s.Bob.Heard); Assert.Empty(s.Cy.Heard);
        }

        // SL-02
        [Fact]
        public void Look_AtAHiddenPlayerFindsNothing_ButTheHiderCanLookAtItself()
        {
            var s = NewScene();
            s.Ann.Hide();
            Type(s.Bob, "look ann");
            Assert.Equal("There is no ann to look at.", s.Bob.Heard.Single());
            s.Bob.Heard.Clear();
            Type(s.Ann, "look ann");
            Assert.DoesNotContain("There is no", string.Join("|", s.Ann.Heard));
            Assert.NotEmpty(s.Ann.Heard);
            Assert.True(s.Ann.IsHidden);
        }

        // SL-03
        [Fact]
        public void Attack_AtAHiddenPlayer_IsAnoMatchRefusal_AndNoFightBegins()
        {
            var s = NewScene();
            s.Ann.Hide();
            Type(s.Bob, "attack ann");
            Assert.Equal("There is no ann here to attack.", s.Bob.Heard.Single());
            Assert.Empty(s.World.Combat.FightsOf(s.Bob));
            Assert.Empty(s.Ann.Heard); // the hider is not told
            Assert.True(s.Ann.IsHidden);
        }

        // SL-04
        [Fact]
        public void Walking_RevealsTheHiderOnce_BeforeTheLeaveMessage_AndTheOthersThenSeeIt()
        {
            var s = NewScene();
            s.Ann.Hide();
            Type(s.Ann, "north");
            Assert.False(s.Ann.IsHidden);
            Assert.Equal(1, s.Ann.Heard.Count(m => m == NoLonger));
            Assert.Same(s.Cellar, s.Ann.CurrentLocation);
            Assert.Empty(s.Bob.Heard.Where(m => m == NoLonger));
            Assert.Contains(s.Bob.Heard, m => m.Contains("Ann")); // the leave message is heard
            Assert.Contains(s.Cy.Heard, m => m.Contains("Ann")); // the arrival is heard
            s.Cy.Heard.Clear();
            Type(s.Cy, "look");
            Assert.Contains("Ann is here.", s.Cy.Heard.Single());
        }

        // SL-05
        [Fact]
        public void Say_RevealsBeforeTheWordsAreDelivered_AndAnEmptySayDoesNot()
        {
            var s = NewScene();
            s.Ann.Hide();
            Type(s.Ann, "say");
            Assert.True(s.Ann.IsHidden);
            Assert.DoesNotContain(NoLonger, s.Ann.Heard);
            s.Ann.Heard.Clear();
            Type(s.Ann, "say   ");
            Assert.True(s.Ann.IsHidden);
            Type(s.Ann, "say hello");
            Assert.False(s.Ann.IsHidden);
            int told = s.Ann.Heard.IndexOf(NoLonger);
            Assert.True(told >= 0);
            Assert.Single(s.Ann.Heard.Where(m => m == NoLonger));
            Assert.Contains(s.Bob.Heard, m => m.Contains("hello"));
            Assert.Empty(s.Cy.Heard);
            s.Bob.Heard.Clear();
            Type(s.Bob, "look");
            Assert.Contains("Ann is here.", s.Bob.Heard.Single());
        }

        // SL-06
        [Fact]
        public void Tell_RevealsBeforeTheWordsAreDelivered()
        {
            var s = NewScene();
            s.Ann.Hide();
            Type(s.Ann, "tell cy hello");
            Assert.False(s.Ann.IsHidden);
            Assert.Contains(NoLonger, s.Ann.Heard);
            Assert.Contains(s.Cy.Heard, m => m.Contains("hello"));
            Assert.Empty(s.Bob.Heard);
        }

        // SL-07
        [Fact]
        public void Chat_RevealsBeforeTheWordsAreDelivered()
        {
            var s = NewScene();
            s.Ann.Hide();
            Type(s.Ann, "chat hello all");
            Assert.False(s.Ann.IsHidden);
            Assert.Contains(NoLonger, s.Ann.Heard);
            Assert.Contains(s.Cy.Heard, m => m.Contains("hello all"));
        }

        // SL-08
        [Fact]
        public void Attack_RevealsTheAttackerBeforeTheAttackMessages_AndTheTargetThenSeesIt()
        {
            var s = NewScene();
            s.Ann.Hide();
            Type(s.Ann, "attack bob");
            Assert.False(s.Ann.IsHidden);
            Assert.Equal(new[] { NoLonger, "You attack Bob." }, s.Ann.Heard.Take(2).ToArray());
            Assert.Contains(s.Bob.Heard, m => m.Contains("attacks you"));
            Assert.NotEmpty(s.World.Combat.FightsOf(s.Ann));
        }

        // SL-09
        [Fact]
        public void Attack_RefusalsDoNotReveal()
        {
            var s = NewScene();
            s.Ann.Hide();
            Type(s.Ann, "attack");
            Assert.Equal("Attack whom? Syntax: attack <target>", s.Ann.Heard.Last());
            Type(s.Ann, "attack nobody");
            Assert.Equal("There is no nobody here to attack.", s.Ann.Heard.Last());
            Type(s.Ann, "attack ann");
            Assert.Equal("You can't attack yourself.", s.Ann.Heard.Last());
            Assert.True(s.Ann.IsHidden);
            Assert.DoesNotContain(NoLonger, s.Ann.Heard);
            Assert.Empty(s.Bob.Heard);
        }

        // SL-10
        [Fact]
        public void AHiderAlreadyInAFight_StaysHiddenWhenItYields()
        {
            var s = NewScene();
            Type(s.Ann, "attack bob");
            s.Ann.Hide();
            ClearAll(s);
            Type(s.Ann, "yield");
            Assert.Contains(s.Ann.Heard, m => m.StartsWith("You yield"));
            Assert.True(s.Ann.IsHidden);
            Assert.DoesNotContain(NoLonger, s.Ann.Heard);
        }

        // SL-11
        [Fact]
        public void OtherActions_GetDropInventoryWearWield_DoNotReveal()
        {
            var s = NewScene();
            s.Hall.Items.Add(new InventoryItem { Id = "i.rock", ShortDescription = "a grey rock", LongDescription = "A rock.", Handles = new List<string> { "rock" }, Weight = 1 });
            s.Ann.Hide();
            Type(s.Ann, "get rock");
            Type(s.Ann, "inventory");
            Type(s.Ann, "wear rock");
            Type(s.Ann, "drop rock");
            Type(s.Ann, "look");
            Type(s.Ann, "exits");
            Type(s.Ann, "stance block");
            Assert.True(s.Ann.IsHidden);
            Assert.DoesNotContain(NoLonger, s.Ann.Heard);
            Assert.Empty(s.Bob.Heard.Where(m => m.Contains("Ann is here")));
        }

        // SL-12
        [Fact]
        public void Who_AndTellByName_StillFindAHiddenPlayer()
        {
            var s = NewScene();
            s.Ann.Hide();
            Type(s.Cy, "who");
            Assert.Contains("Ann", string.Join("\n", s.Cy.Heard));
            s.Cy.Heard.Clear();
            Type(s.Cy, "tell ann are you there");
            Assert.Contains(s.Ann.Heard, m => m.Contains("are you there"));
            Assert.True(s.Ann.IsHidden); // being told something reveals nothing
        }

        // SL-13
        [Fact]
        public void HiddenState_IsNeverStored_AndAQuitClearsIt()
        {
            var s = NewScene();
            BsonDocument before = s.Ann.ToBsonDocument();
            s.Ann.Hide();
            Type(s.Ann, "save");
            Assert.True(s.Ann.Repo.Docs.ContainsKey("p.ann"));
            Assert.Equal(before, s.Ann.ToBsonDocument());
            Assert.DoesNotContain("hidden", s.Ann.Repo.Docs["p.ann"].ToJson().ToLowerInvariant());
            Type(s.Ann, "quit");
            Assert.False(s.Ann.IsHidden);
        }

        // SL-14
        [Fact]
        public void HiddenNpc_IsLeftOutOfLook_AndCannotBeAttacked_ButStillInOccupants()
        {
            var s = NewScene();
            s.Ann.Roles.Creator = true;
            var template = new NpcTemplate { Id = "t.rat", Area = "t", Short = "a grey rat", Long = "A grey rat.", Handles = { "rat" }, Adjectives = { "grey" }, Version = 1 };
            var clone = new CloneCommand(id => null, id => id == "t.rat" ? template : null);
            clone.DoCommand(s.Ann, clone.ParseCommand(s.Ann, "clone npc t.rat"));
            var rat = Assert.IsType<NPC>(Assert.Single(s.Hall.Occupants.Where(o => !(o is Player))));
            ClearAll(s);
            Type(s.Bob, "look");
            Assert.Contains("rat", s.Bob.Heard.Single());
            s.Bob.Heard.Clear();
            rat.Hide();
            Type(s.Bob, "look");
            Assert.DoesNotContain("rat", s.Bob.Heard.Single());
            s.Bob.Heard.Clear();
            Type(s.Bob, "attack rat");
            Assert.Equal("There is no rat here to attack.", s.Bob.Heard.Single());
            Assert.Contains(rat, s.Hall.Occupants);
        }

        private static void GiveSearchEntry(Room room, string target, int refreshMs, string rewardName = null, string flagId = null)
        {
            var entry = new SearchEntry { EntryId = "e." + target, Target = target, RefreshMilliseconds = refreshMs };
            if (rewardName != null) { entry.Reward = new InventoryItem { Id = "i.reward", ShortDescription = rewardName, LongDescription = rewardName + ".", Handles = new List<string> { rewardName.Split(' ').Last() }, Weight = 1 }; }
            if (flagId != null) { entry.Discovery = new SearchDiscovery { FlagId = flagId, Found = "A lever clicks.", Again = "Only the lever you found." }; }
            room.Search.Entries.Add(entry);
        }

        // Types a search, lets the three seconds of search time pass on the fake clock and dispatches the finishing step.
        private void SearchAndFinish(SneakPlayer p, string line)
        {
            Type(p, line);
            _clock.Advance(SearchCommand.SearchDuration + TimeSpan.FromMilliseconds(1));
            p.Queue.Dispatch();
        }

        // SL-20
        [Fact]
        public void Search_BeginsAtOnce_FindsTheRewardAfterTheDelay_AndTheRoomHearsTheSearcher()
        {
            var s = NewScene();
            GiveSearchEntry(s.Hall, "table", 60000, "brass key");
            Type(s.Ann, "search table");
            Assert.Equal("You begin your search.", s.Ann.Heard.Single());
            Assert.Empty(s.Ann.Inventory); // not found yet
            Assert.Empty(s.Bob.Heard);
            _clock.Advance(SearchCommand.SearchDuration + TimeSpan.FromMilliseconds(1));
            s.Ann.Queue.Dispatch();
            Assert.Contains(s.Ann.Heard, m => m == "You search the table and find a brass key!");
            Assert.Single(s.Ann.Inventory);
            Assert.Equal("Ann searches around a bit.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
        }

        // SL-21
        [Fact]
        public void Search_AgainInsideTheCooldown_FindsNothing_AndAfterItGivesTheRewardAgain()
        {
            var s = NewScene();
            GiveSearchEntry(s.Hall, "table", 60000, "brass key");
            SearchAndFinish(s.Ann, "search table");
            Assert.Single(s.Ann.Inventory);
            s.Ann.Heard.Clear();
            SearchAndFinish(s.Bob, "search table");
            Assert.Empty(s.Bob.Inventory); // the cooldown belongs to the room, not to the player
            Assert.Contains("You finish your search.", s.Bob.Heard);
            _clock.Advance(TimeSpan.FromMilliseconds(60000));
            s.Bob.Heard.Clear();
            SearchAndFinish(s.Bob, "search table");
            Assert.Single(s.Bob.Inventory);
            Assert.Contains("You search the table and find a brass key!", s.Bob.Heard);
        }

        // SL-22
        [Fact]
        public void Search_WithNoTargetOrAnUnknownTarget_FindsNothing_ButTheRoomStillSeesTheSearch()
        {
            var s = NewScene();
            GiveSearchEntry(s.Hall, "table", 60000, "brass key");
            SearchAndFinish(s.Ann, "search");
            SearchAndFinish(s.Ann, "search chair");
            Assert.Equal(2, s.Ann.Heard.Count(m => m == "You finish your search."));
            Assert.Empty(s.Ann.Inventory);
            Assert.Equal(2, s.Bob.Heard.Count(m => m == "Ann searches around a bit."));
        }

        // SL-23
        [Fact]
        public void Search_TargetIsMatchedWithoutCase()
        {
            var s = NewScene();
            GiveSearchEntry(s.Hall, "old table", 60000, "brass key");
            SearchAndFinish(s.Ann, "search OLD Table");
            Assert.Single(s.Ann.Inventory);
        }

        // SL-24
        [Fact]
        public void Search_Discovery_IsPerPlayer_SavedWithThePlayer_AndSaysAgainTheSecondTime()
        {
            var s = NewScene();
            GiveSearchEntry(s.Hall, "wall", 0, null, "d.lever");
            SearchAndFinish(s.Ann, "search wall");
            Assert.Contains("A lever clicks.", s.Ann.Heard);
            Assert.True(s.Ann.Repo.Docs.ContainsKey("p.ann")); // flag saved with the player
            s.Ann.Heard.Clear();
            SearchAndFinish(s.Ann, "search wall");
            Assert.Contains("Only the lever you found.", s.Ann.Heard);
            SearchAndFinish(s.Bob, "search wall");
            Assert.Contains("A lever clicks.", s.Bob.Heard); // another player finds it for themselves
        }

        // SL-25
        [Fact]
        public void Search_StopCancelsASearchInProgress()
        {
            var s = NewScene();
            GiveSearchEntry(s.Hall, "table", 60000, "brass key");
            Type(s.Ann, "search table");
            Type(s.Ann, "stop");
            _clock.Advance(SearchCommand.SearchDuration + TimeSpan.FromSeconds(1));
            s.Ann.Queue.Dispatch();
            Assert.Empty(s.Ann.Inventory);
            Assert.DoesNotContain(s.Ann.Heard, m => m.StartsWith("You search the table"));
            Assert.Empty(s.Bob.Heard);
        }

        // SL-26
        [Fact]
        public void Search_WhileBusy_QueuesAnotherCommand()
        {
            var s = NewScene();
            GiveSearchEntry(s.Hall, "table", 60000, "brass key");
            Type(s.Ann, "search table");
            s.Ann.Heard.Clear();
            Type(s.Ann, "say hi");
            Assert.Equal("Command queued.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
        }
    }
}
