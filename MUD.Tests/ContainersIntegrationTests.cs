using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-21 #2: containers (put, get ... from, pouch and knapsack, capacity, weight) driven the way players do it: a typed line
    // goes into Player.DataReceivedHandler of real Players in real Rooms of a real World, with a second player in the room and a third elsewhere to
    // check who hears what, and a fake player repository to check what is saved. Cases are listed in docs/integration-tests/containers.md (ids CON-nn
    // are in the test comments). No Mongo, no network. ContainerTests holds the unit level checks of the same rules; these cases are the multi player,
    // multi command end to end flows.
    [Collection("World construction")]
    public class ContainersIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private class BagPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public BagPlayer(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public World World;
            public Room Hall, Cellar;
            public BagPlayer Ann, Bob, Cy;
        }

        private BagPlayer Join(Scene s, string name, Room room)
        {
            var p = new BagPlayer(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        private Scene NewScene()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), _clock);
            var s = new Scene { World = world };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.Cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            s.Ann = Join(s, "Ann", s.Hall); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Cellar);
            foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); }
            return s;
        }

        private static T Named<T>(T item, string name, int weight, string plural = null) where T : InventoryItem
        {
            item.Id = "i." + name.Replace(' ', '-') + Guid.NewGuid().ToString("N").Substring(0, 4);
            item.ShortDescription = name; item.LongDescription = "A " + name + ".";
            item.Handles = new List<string> { name.Split(' ').Last() };
            item.Plurals = plural == null ? new List<string>() : new List<string> { plural };
            item.Weight = (short)weight;
            return item;
        }

        private static InventoryItem Thing(string name, int weight, string plural = null) { return Named(new InventoryItem(), name, weight, plural); }
        private static Pouch NewPouch(string name, int weight, int capacity) { var p = Named(new Pouch(), name, weight); p.Capacity = capacity; return p; }
        private static Knapsack NewKnapsack(string name, int weight, int capacity) { var k = Named(new Knapsack(), name, weight); k.Capacity = capacity; k.Slots = new List<string> { "back" }; return k; }
        private static void Type(BagPlayer p, string line) { p.DataReceivedHandler(null, line); }

        // CON-01
        [Fact]
        public void Put_CarriedItemInCarriedPouch_MovesIt_TellsPlayerAndRoomOnly_AndSaves()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 800); var dagger = Thing("steel dagger", 400);
            s.Ann.Inventory.AddRange(new InventoryItem[] { pouch, dagger });
            Type(s.Ann, "put dagger in pouch");
            Assert.Equal("You put steel dagger in leather pouch.", s.Ann.Heard.Single());
            Assert.Equal("Ann puts steel dagger in leather pouch.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(new[] { dagger }, pouch.Contents.ToArray());
            Assert.DoesNotContain(dagger, s.Ann.Inventory);
            Assert.True(s.Ann.Repo.Docs.ContainsKey("p.ann"), "the player was not saved");
            Assert.True(s.Ann.Repo.Docs["p.ann"].ToJson().Contains("steel dagger"), "the saved player document must still hold the dagger (inside the pouch)");
        }

        // CON-02
        [Fact]
        public void GetFrom_Pouch_MovesItemToInventory_TellsPlayerAndRoomOnly()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 800); var dagger = Thing("steel dagger", 400);
            pouch.Contents.Add(dagger); s.Ann.Inventory.Add(pouch);
            Type(s.Ann, "get dagger from pouch");
            Assert.Equal("You get steel dagger from leather pouch.", s.Ann.Heard.Single());
            Assert.Equal("Ann gets steel dagger from leather pouch.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Empty(pouch.Contents);
            Assert.Contains(dagger, s.Ann.Inventory);
        }

        // CON-03
        [Theory]
        [InlineData("Put dagger in pouch")]
        [InlineData("PUT dagger IN pouch")]
        [InlineData("put Dagger in Pouch")]
        public void Put_MixedCase_StillPutsTheItemInTheContainer(string line)
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 800); var dagger = Thing("steel dagger", 400);
            s.Ann.Inventory.AddRange(new InventoryItem[] { pouch, dagger });
            Type(s.Ann, line);
            Assert.Equal(new[] { dagger }, pouch.Contents.ToArray());
        }

        // CON-04
        [Fact]
        public void GetFrom_MixedCaseKeywordAndSeparator_TakesTheItem()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 800); var dagger = Thing("steel dagger", 400);
            pouch.Contents.Add(dagger); s.Ann.Inventory.Add(pouch);
            Type(s.Ann, "GET dagger FROM pouch");
            Assert.Empty(pouch.Contents);
            Assert.Contains(dagger, s.Ann.Inventory);
        }

        // CON-05
        [Fact]
        public void Put_OverCapacity_IsRefused_NothingMoves_NobodyElseHears()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 800); var hammer = Thing("iron hammer", 500); var dagger = Thing("steel dagger", 400);
            pouch.Contents.Add(dagger);
            s.Ann.Inventory.AddRange(new InventoryItem[] { pouch, hammer });
            Type(s.Ann, "put hammer in pouch");
            Assert.Equal("leather pouch can't hold iron hammer: it would hold more than its capacity.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
            Assert.Contains(hammer, s.Ann.Inventory);
            Assert.Equal(new[] { dagger }, pouch.Contents.ToArray());
        }

        // CON-06
        [Fact]
        public void Put_ExactlyFillingTheCapacity_IsAllowed_TheContainersOwnWeightIsNotCounted()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 800); var dagger = Thing("steel dagger", 400); var sword = Thing("short sword", 400);
            s.Ann.Inventory.AddRange(new InventoryItem[] { pouch, dagger, sword });
            Type(s.Ann, "put dagger in pouch");
            Type(s.Ann, "put sword in pouch");
            Assert.Equal(2, pouch.Contents.Count);
            Assert.Equal(800, ((IContainer)pouch).ContentsWeight);
            Assert.Equal(840, pouch.TotalWeight);
        }

        // CON-07
        [Fact]
        public void Put_ManyMatches_EachIsCheckedInTurn_FittingOnesMove_OneMessageForTheMoved()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 250);
            var a = Thing("iron coin", 100, "coins"); var b = Thing("iron coin", 100, "coins"); var c = Thing("iron coin", 100, "coins");
            s.Ann.Inventory.AddRange(new InventoryItem[] { pouch, a, b, c });
            Type(s.Ann, "put coins in pouch");
            Assert.Equal(new[] { a, b }, pouch.Contents.ToArray());
            Assert.Contains(c, s.Ann.Inventory);
            Assert.Equal("leather pouch can't hold iron coin: it would hold more than its capacity.", s.Ann.Heard[0]);
            Assert.Equal("You put iron coin and iron coin in leather pouch.", s.Ann.Heard[1]);
            Assert.Equal("Ann puts iron coin and iron coin in leather pouch.", s.Bob.Heard.Single());
        }

        // CON-08
        [Fact]
        public void GetFrom_ByPluralQuantityAndOrdinal_TakesTheRightItems()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 5000);
            var c1 = Thing("iron coin", 1, "coins"); var c2 = Thing("iron coin", 1, "coins"); var c3 = Thing("iron coin", 1, "coins");
            var w1 = Thing("short sword", 10); var w2 = Thing("short sword", 10);
            pouch.Contents.AddRange(new[] { c1, c2, c3, w1, w2 });
            s.Ann.Inventory.Add(pouch);
            Type(s.Ann, "get 2 coins from pouch");
            Assert.Equal(new[] { c1, c2 }, s.Ann.Inventory.Where(i => i != pouch).ToArray());
            Type(s.Ann, "get sword 2 from pouch");
            Assert.Contains(w2, s.Ann.Inventory);
            Assert.DoesNotContain(w1, s.Ann.Inventory);
            Assert.Equal(new[] { c3, w1 }, pouch.Contents.ToArray());
        }

        // CON-09
        [Fact]
        public void PutAndGetFrom_DoNotChangeCarriedWeight_EvenAtTheCarryLimit()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 5000); var anvil = Thing("anvil", Living.MaxCarriedWeight - 40);
            s.Ann.Inventory.AddRange(new InventoryItem[] { pouch, anvil });
            Assert.Equal(Living.MaxCarriedWeight, s.Ann.CarriedWeight);
            Type(s.Ann, "put anvil in pouch");
            Assert.Equal(Living.MaxCarriedWeight, s.Ann.CarriedWeight);
            Type(s.Ann, "get anvil from pouch");
            Assert.Equal(Living.MaxCarriedWeight, s.Ann.CarriedWeight);
            Assert.Contains(anvil, s.Ann.Inventory);
        }

        // CON-10
        [Fact]
        public void Get_FullPouchFromTheFloor_IsCheckedWithAllItHolds_AndStaysWithItsContents()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 5000); var ingots = Thing("lead ingot", 4000);
            pouch.Contents.Add(ingots); s.Hall.Items.Add(pouch);
            s.Ann.Inventory.Add(Thing("anvil", 2400));     // 2400 + 4040 is over 6400
            Type(s.Ann, "get pouch");
            Assert.Equal("You can't carry any more: a leather pouch is too heavy.", s.Ann.Heard.Single());
            Assert.Contains(pouch, s.Hall.Items);
            Assert.Equal(new[] { ingots }, pouch.Contents.ToArray());
            // Bob has nothing: he can take it, contents and all.
            Type(s.Bob, "get pouch");
            Assert.Contains(pouch, s.Bob.Inventory);
            Assert.Equal(4040, s.Bob.CarriedWeight);
        }

        // CON-11
        [Fact]
        public void DropPouch_ContentsGoToTheFloorWithIt_AnotherPlayerCanTakeThemOut()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 800); var dagger = Thing("steel dagger", 400);
            pouch.Contents.Add(dagger); s.Ann.Inventory.Add(pouch);
            Type(s.Ann, "drop pouch");
            Assert.Contains(pouch, s.Hall.Items);
            Assert.DoesNotContain(dagger, s.Hall.Items);   // not a separate floor item
            Type(s.Bob, "get dagger");
            Assert.Equal("You can't get any dagger.", s.Bob.Heard.Last());
            Type(s.Bob, "get pouch");
            Type(s.Bob, "get dagger from pouch");
            Assert.Contains(dagger, s.Bob.Inventory);
            Assert.Empty(pouch.Contents);
        }

        // CON-12
        [Fact]
        public void WornKnapsack_HoldsItems_CannotBeDroppedWhileWorn_AfterRemoveAndDropTravelsWithContents()
        {
            var s = NewScene();
            var pack = NewKnapsack("canvas knapsack", 160, 4800); var rope = Thing("hemp rope", 100);
            s.Ann.Inventory.AddRange(new InventoryItem[] { pack, rope });
            Type(s.Ann, "wear knapsack");
            Assert.Equal("You wear a canvas knapsack.", s.Ann.Heard.Last());
            Assert.Contains(pack, s.Ann.WornItems);
            Type(s.Ann, "put rope in knapsack");
            Assert.Equal("You put hemp rope in canvas knapsack.", s.Ann.Heard.Last());
            Assert.Equal(new[] { rope }, pack.Contents.ToArray());
            Assert.Equal(260, s.Ann.CarriedWeight);          // counted once, through the knapsack
            Type(s.Ann, "drop knapsack");
            Assert.Equal("You are wearing a canvas knapsack: remove it first.", s.Ann.Heard.Last());
            Assert.Contains(pack, s.Ann.WornItems);
            Type(s.Ann, "remove knapsack");
            Type(s.Ann, "drop knapsack");
            Assert.Contains(pack, s.Hall.Items);
            Assert.Equal(new[] { rope }, pack.Contents.ToArray());
            Assert.Equal(0, s.Ann.CarriedWeight);
        }

        // CON-13
        [Fact]
        public void ItemInsidePouch_IsHiddenFromEveryCommand_UntilTakenOut_ThenWorksNormally()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 800);
            var wand = Named(new Wand(), "wand of sparks", 10); wand.Uses = 3; wand.MaxUses = 3; wand.Hands = 1; wand.Handles = new List<string> { "wand" };
            var bread = Named(new Food(), "loaf of bread", 10); bread.Uses = 2; bread.MaxUses = 2; bread.Handles = new List<string> { "bread" };
            s.Ann.Inventory.Add(pouch); pouch.Contents.AddRange(new InventoryItem[] { wand, bread });
            Type(s.Ann, "eat bread");
            Assert.Equal("You aren't carrying any bread to eat.", s.Ann.Heard.Last());
            Type(s.Ann, "wield wand");
            Assert.Equal("You aren't carrying any wand to wield.", s.Ann.Heard.Last());
            Type(s.Ann, "drop bread");
            Assert.Equal("You don't have any bread to drop.", s.Ann.Heard.Last());
            Assert.Equal(2, pouch.Contents.Count);
            Type(s.Ann, "get bread from pouch");
            Type(s.Ann, "eat bread");
            Assert.Equal("You eat some of the loaf of bread.", s.Ann.Heard.Last());
            Type(s.Ann, "get wand from pouch");
            Type(s.Ann, "wield wand");
            Assert.StartsWith("You hold a wand of sparks", s.Ann.Heard.Last());
        }

        // CON-14
        [Fact]
        public void Put_IntoAContainerNotCarried_OrNotAContainer_OrNothingNamed_IsRefusedWithItsOwnSentence()
        {
            var s = NewScene();
            var floorPouch = NewPouch("leather pouch", 40, 800); s.Hall.Items.Add(floorPouch);
            var rock = Thing("grey rock", 10); var stick = Thing("long stick", 10);
            s.Ann.Inventory.AddRange(new[] { rock, stick });
            Type(s.Ann, "put rock in pouch");
            Assert.Equal("You don't have any pouch to put things in.", s.Ann.Heard.Last());
            Type(s.Ann, "put rock in stick");
            Assert.Equal("You can't put anything in long stick: it is not a container.", s.Ann.Heard.Last());
            Type(s.Ann, "put boulder in stick");
            Assert.Equal("You don't have any boulder to put away.", s.Ann.Heard.Last());
            Type(s.Ann, "put rock");
            Assert.Equal("Put what? Syntax: put <object> in <container>", s.Ann.Heard.Last());
            Type(s.Ann, "put");
            Assert.Equal("Put what? Syntax: put <object> in <container>", s.Ann.Heard.Last());
            Assert.Empty(floorPouch.Contents);
            Assert.Contains(rock, s.Ann.Inventory);
            Assert.Empty(s.Bob.Heard);
        }

        // CON-15
        [Fact]
        public void GetFrom_Refusals_HaveTheirOwnSentences_AndGetKeepsItsMeaningForTheRoom()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 800); var stick = Thing("long stick", 10);
            s.Ann.Inventory.AddRange(new InventoryItem[] { pouch, stick });
            Type(s.Ann, "get rock from pouch");
            Assert.Equal("There is no rock in leather pouch.", s.Ann.Heard.Last());
            Type(s.Ann, "get rock from stick");
            Assert.Equal("You can't get anything from long stick: it is not a container.", s.Ann.Heard.Last());
            Type(s.Ann, "get rock from sack");
            Assert.Equal("You don't have any sack to get things from.", s.Ann.Heard.Last());
            Type(s.Ann, "get from pouch");
            Assert.Equal("Get what from what? Syntax: get <object> from <container>", s.Ann.Heard.Last());
            Assert.Empty(s.Bob.Heard);
        }

        // CON-16
        [Fact]
        public void Put_ContainerInItself_IsRefused_PouchInKnapsackNests_AndTheOuterCapacityCountsTheInnerTotal()
        {
            var s = NewScene();
            var pack = NewKnapsack("canvas knapsack", 160, 1000); var pouch = NewPouch("leather pouch", 40, 800); var dagger = Thing("steel dagger", 400);
            var pouch2 = NewPouch("silk purse", 40, 800); var anvil = Thing("heavy anvil", 560);
            pouch.Contents.Add(dagger); pouch2.Contents.Add(anvil);
            s.Ann.Inventory.AddRange(new InventoryItem[] { pack, pouch, pouch2 });
            Type(s.Ann, "put pouch in pouch");
            Assert.Equal("You can't put leather pouch inside itself.", s.Ann.Heard.Last());
            Type(s.Ann, "put pouch in knapsack");
            Assert.Equal(new[] { pouch }, pack.Contents.ToArray());       // 440 of 1000
            Assert.Equal(160 + 440 + 600, s.Ann.CarriedWeight);              // knapsack with the pouch inside (once) plus the purse with the anvil
            Type(s.Ann, "put purse in knapsack");                           // 440 + 600 = 1040 > 1000
            Assert.Equal("canvas knapsack can't hold silk purse: it would hold more than its capacity.", s.Ann.Heard.Last());
            Assert.Equal(new[] { pouch }, pack.Contents.ToArray());
        }

        // CON-17
        [Fact]
        public void Look_AtAContainer_ListsDirectContents_AnotherPlayerSeesTheSame_AndEmptyIsSaid()
        {
            var s = NewScene();
            var pack = NewKnapsack("canvas knapsack", 160, 5000); var pouch = NewPouch("leather pouch", 40, 800);
            pouch.Contents.Add(Thing("steel dagger", 400));
            pack.Contents.Add(pouch); pack.Contents.Add(Thing("hemp rope", 100));
            s.Hall.Items.Add(pack);
            Type(s.Bob, "look knapsack");
            Assert.Equal("A canvas knapsack.\r\nIt contains: leather pouch and hemp rope.", s.Bob.Heard.Last());
            var empty = NewPouch("silk purse", 10, 100); s.Ann.Inventory.Add(empty);
            Type(s.Ann, "look purse");
            Assert.Equal("A silk purse.\r\nIt is empty.", s.Ann.Heard.Last());
            Type(s.Ann, "inventory");
            Assert.DoesNotContain("dagger", string.Join("|", s.Ann.Heard));
        }

        // CON-18
        [Fact]
        public void Put_ZeroCapacityContainer_RefusesAnythingWithWeight()
        {
            var s = NewScene();
            var pouch = NewPouch("tiny pouch", 5, 0); var feather = Thing("white feather", 1);
            s.Ann.Inventory.AddRange(new InventoryItem[] { pouch, feather });
            Type(s.Ann, "put feather in pouch");
            Assert.Equal("tiny pouch can't hold white feather: it would hold more than its capacity.", s.Ann.Heard.Last());
            Assert.Empty(pouch.Contents);
        }

        // CON-19
        [Fact]
        public void Put_HeldItem_IsRefusedLikeDrop_AndTheContainerMayBeHeldOrWorn()
        {
            var s = NewScene();
            var pouch = NewPouch("leather pouch", 40, 800); var torch = Named(new Torch(), "pine torch", 50);
            s.Ann.Inventory.AddRange(new InventoryItem[] { pouch, torch });
            Type(s.Ann, "wield torch");
            Assert.Single(s.Ann.HeldItems);
            Type(s.Ann, "put torch in pouch");
            Assert.Equal("You are holding a pine torch: lower it first.", s.Ann.Heard.Last());
            Assert.Empty(pouch.Contents);
            Type(s.Ann, "lower torch");
            Type(s.Ann, "put torch in pouch");
            Assert.Equal(new[] { (InventoryItem)torch }, pouch.Contents.ToArray());
        }
    }
}
