using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-20 #2: get, drop and inventory driven the way a player does it: a typed line goes into Player.DataReceivedHandler,
    // is resolved to a command by the player's real command sources and runs against a real World, Room, Player and items. Cases are listed in
    // docs/integration-tests/get-drop-inventory.md (ids GDI-nn). No Mongo, no network. Containers (put, get ... from) are left to their own pass.
    [Collection("World construction")]
    public class GetDropInventoryIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private class ItemPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public ItemPlayer(World world) : base(world, new CommandQueue(new FakeClock()), new FakePlayerRepo()) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public World World;
            public Room Hall, Cellar;
            public ItemPlayer Ann, Bob, Cy;
        }

        private ItemPlayer Join(Scene s, string name, Room room)
        {
            var p = new ItemPlayer(s.World) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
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

        private static T Make<T>(string shortDescription, int weight = 10, string plural = null) where T : InventoryItem, new()
        {
            var item = new T
            {
                Id = "i." + shortDescription.Replace(' ', '-') + Guid.NewGuid().ToString("N").Substring(0, 4),
                ShortDescription = shortDescription,
                LongDescription = "A " + shortDescription + ".",
                Handles = new List<string> { shortDescription.Split(' ').Last() },
                Plurals = plural == null ? new List<string>() : new List<string> { plural },
                Weight = (short)weight
            };
            return item;
        }

        private static InventoryItem Thing(string name, int weight = 10, string plural = null) { return Make<InventoryItem>(name, weight, plural); }

        private static void Type(ItemPlayer p, string line) { p.DataReceivedHandler(null, line); }

        // GDI-01
        [Fact]
        public void Get_ItemOnTheFloor_MovesToInventory_TellsPlayerAndRoomOnly()
        {
            var s = NewScene();
            var rock = Thing("grey rock"); s.Hall.Items.Add(rock);
            Type(s.Ann, "get rock");
            Assert.Equal("You get grey rock.", s.Ann.Heard.Single());
            Assert.Equal("Ann gets grey rock.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Contains(rock, s.Ann.Inventory);
            Assert.DoesNotContain(rock, s.Hall.Items);
        }

        // GDI-02
        [Fact]
        public void Get_ItemNotHere_IsRefused_NothingChanges()
        {
            var s = NewScene();
            s.Cellar.Items.Add(Thing("grey rock"));
            Type(s.Ann, "get rock");
            Assert.Equal("You can't get any rock.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
            Assert.Empty(s.Ann.Inventory);
            Assert.Single(s.Cellar.Items);
        }

        // GDI-03
        [Theory]
        [InlineData("get")]
        [InlineData("get    ")]
        public void Get_WithNoObject_AsksWhat(string line)
        {
            var s = NewScene();
            s.Hall.Items.Add(Thing("grey rock"));
            Type(s.Ann, line);
            Assert.Equal("Get what? Syntax: get <object>", s.Ann.Heard.Single());
            Assert.Single(s.Hall.Items);
        }

        // GDI-04
        [Fact]
        public void Get_ByPlural_TakesEveryMatchingItem_InOneMessage()
        {
            var s = NewScene();
            var a = Thing("iron coin", 1, "coins"); var b = Thing("iron coin", 1, "coins"); var other = Thing("grey rock");
            s.Hall.Items.AddRange(new[] { a, b, other });
            Type(s.Ann, "get coins");
            Assert.Equal(new[] { a, b }, s.Ann.Inventory.ToArray());
            Assert.Equal(new[] { other }, s.Hall.Items.ToArray());
            Assert.Equal("You get iron coin and iron coin.", s.Ann.Heard.Single());
        }

        // GDI-05
        [Fact]
        public void Get_WithQuantity_TakesThatMany()
        {
            var s = NewScene();
            var coins = Enumerable.Range(0, 3).Select(i => Thing("iron coin", 1, "coins")).ToList();
            s.Hall.Items.AddRange(coins);
            Type(s.Ann, "get 2 coins");
            Assert.Equal(2, s.Ann.Inventory.Count);
            Assert.Single(s.Hall.Items);
        }

        // GDI-06
        [Fact]
        public void Get_WithTrailingNumber_TakesTheSecondOfTwoSwords()
        {
            var s = NewScene();
            var first = Thing("short sword"); var second = Thing("short sword");
            s.Hall.Items.AddRange(new[] { first, second });
            Type(s.Ann, "get sword 2");
            Assert.Equal(new[] { second }, s.Ann.Inventory.ToArray());
            Assert.Equal(new[] { first }, s.Hall.Items.ToArray());
        }

        // GDI-F1: the number counts from 1
        [Fact]
        public void Get_WithTrailingNumberOne_TakesTheFirstSword()
        {
            var s = NewScene();
            var first = Thing("short sword"); var second = Thing("short sword");
            s.Hall.Items.AddRange(new[] { first, second });
            Type(s.Ann, "get sword 1");
            Assert.Equal(new[] { first }, s.Ann.Inventory.ToArray());
            Assert.Equal(new[] { second }, s.Hall.Items.ToArray());
        }

        [Theory]
        [InlineData(1, 0)]
        [InlineData(2, 1)]
        [InlineData(3, 2)]
        public void Get_WithTrailingNumber_OfThreeSwords_TakesTheNth(int number, int index)
        {
            var s = NewScene();
            var swords = new[] { Thing("short sword"), Thing("short sword"), Thing("short sword") };
            s.Hall.Items.AddRange(swords);
            Type(s.Ann, "get sword " + number);
            Assert.Equal(new[] { swords[index] }, s.Ann.Inventory.ToArray());
            Assert.Equal(2, s.Hall.Items.Count);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(4)]
        public void Get_WithTrailingNumber_ZeroOrBeyondTheCount_TakesAllMatches(int number)
        {
            var s = NewScene();
            var swords = new[] { Thing("short sword"), Thing("short sword"), Thing("short sword") };
            s.Hall.Items.AddRange(swords);
            Type(s.Ann, "get sword " + number);
            Assert.Equal(swords, s.Ann.Inventory.ToArray());
            Assert.Empty(s.Hall.Items);
        }

        // GDI-07
        [Fact]
        public void Get_WhatWouldReachExactlyTheLimit_IsTaken()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Thing("anvil", Living.MaxCarriedWeight - 100));
            var fits = Thing("brick", 100); s.Hall.Items.Add(fits);
            Type(s.Ann, "get brick");
            Assert.Equal(Living.MaxCarriedWeight, s.Ann.CarriedWeight);
            Assert.Contains(fits, s.Ann.Inventory);
        }

        // GDI-08
        [Fact]
        public void Get_OneUnitOverTheLimit_IsRefusedAndTheItemStaysOnTheFloor()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Thing("anvil", Living.MaxCarriedWeight - 99));
            var heavy = Thing("brick", 100); s.Hall.Items.Add(heavy);
            Type(s.Ann, "get brick");
            Assert.Equal("You can't carry any more: a brick is too heavy.", s.Ann.Heard.Single());
            Assert.Contains(heavy, s.Hall.Items);
            Assert.DoesNotContain(heavy, s.Ann.Inventory);
            Assert.Empty(s.Bob.Heard);
        }

        // GDI-09
        [Fact]
        public void Get_SeveralItems_TakesTheOnesThatFit_AndNamesTheOnesThatDoNot()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Thing("anvil", Living.MaxCarriedWeight - 250));
            var a = Thing("iron bar", 200, "bars"); var b = Thing("iron bar", 200, "bars"); var c = Thing("iron bar", 40, "bars");
            s.Hall.Items.AddRange(new[] { a, b, c });
            Type(s.Ann, "get bars");
            Assert.Contains(a, s.Ann.Inventory);
            Assert.Contains(c, s.Ann.Inventory);
            Assert.Contains(b, s.Hall.Items);
            Assert.Equal(Living.MaxCarriedWeight - 10, s.Ann.CarriedWeight);
            Assert.Contains("You can't carry any more: an iron bar is too heavy.", s.Ann.Heard);
            Assert.Contains("You get iron bar and iron bar.", s.Ann.Heard);
        }

        // GDI-10
        [Fact]
        public void Get_AnotherPlayersItem_IsNotPossible()
        {
            var s = NewScene();
            var bobsRock = Thing("grey rock"); s.Bob.Inventory.Add(bobsRock);
            Type(s.Ann, "get rock");
            Assert.Equal("You can't get any rock.", s.Ann.Heard.Single());
            Assert.Contains(bobsRock, s.Bob.Inventory);
        }

        // GDI-11
        [Fact]
        public void Get_OwnCarriedItem_IsNotTakenAgain()
        {
            var s = NewScene();
            var rock = Thing("grey rock"); s.Ann.Inventory.Add(rock);
            Type(s.Ann, "get rock");
            Assert.Equal("You can't get any rock.", s.Ann.Heard.Single());
            Assert.Single(s.Ann.Inventory);
        }

        // GDI-12
        [Fact]
        public void Drop_CarriedItem_MovesToTheRoom_TellsPlayerAndRoomOnly()
        {
            var s = NewScene();
            var rock = Thing("grey rock"); s.Ann.Inventory.Add(rock);
            Type(s.Ann, "drop rock");
            Assert.Equal("You drop grey rock.", s.Ann.Heard.Single());
            Assert.Equal("Ann drops grey rock.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Contains(rock, s.Hall.Items);
            Assert.Empty(s.Ann.Inventory);
        }

        // GDI-13
        [Fact]
        public void Drop_ItemNotCarried_IsRefused_AFloorItemIsNotAffected()
        {
            var s = NewScene();
            var floorRock = Thing("grey rock"); s.Hall.Items.Add(floorRock);
            Type(s.Ann, "drop rock");
            Assert.Equal("You don't have any rock to drop.", s.Ann.Heard.Single());
            Assert.Equal(new[] { floorRock }, s.Hall.Items.ToArray());
            Assert.Empty(s.Bob.Heard);
        }

        // GDI-14
        [Theory]
        [InlineData("drop")]
        [InlineData("drop   ")]
        public void Drop_WithNoObject_AsksWhat(string line)
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Thing("grey rock"));
            Type(s.Ann, line);
            Assert.Equal("Drop what? Syntax: drop <object>", s.Ann.Heard.Single());
            Assert.Single(s.Ann.Inventory);
        }

        // GDI-15
        [Fact]
        public void Drop_ByPlural_DropsEveryMatchingCarriedItem()
        {
            var s = NewScene();
            var a = Thing("iron coin", 1, "coins"); var b = Thing("iron coin", 1, "coins"); var keep = Thing("grey rock");
            s.Ann.Inventory.AddRange(new[] { a, b, keep });
            Type(s.Ann, "drop coins");
            Assert.Equal(new[] { keep }, s.Ann.Inventory.ToArray());
            Assert.Equal(2, s.Hall.Items.Count);
            Assert.Equal("You drop iron coin and iron coin.", s.Ann.Heard.Single());
        }

        // GDI-16
        [Fact]
        public void Drop_HeldItem_IsRefusedWithLowerHint()
        {
            var s = NewScene();
            var torch = Make<Torch>("torch");
            s.Ann.HeldItems.Add(new HeldItem(torch, Grip.Right));
            Type(s.Ann, "drop torch");
            Assert.Equal("You are holding a torch: lower it first.", s.Ann.Heard.Single());
            Assert.Empty(s.Hall.Items);
            Assert.Single(s.Ann.HeldItems);
        }

        // GDI-17
        [Fact]
        public void Drop_WornItem_IsRefusedWithRemoveHint()
        {
            var s = NewScene();
            var robe = Make<Clothing>("robe"); robe.Slots = new List<string> { "torso" };
            s.Ann.WornItems.Add(robe);
            Type(s.Ann, "drop robe");
            Assert.Equal("You are wearing a robe: remove it first.", s.Ann.Heard.Single());
            Assert.Empty(s.Hall.Items);
            Assert.Single(s.Ann.WornItems);
        }

        // GDI-18
        [Fact]
        public void GetThenDrop_RoundTrip_LeavesWorldAndInventoryAsBefore_AndWeightFollows()
        {
            var s = NewScene();
            var rock = Thing("grey rock", 250); s.Hall.Items.Add(rock);
            Type(s.Ann, "get rock");
            Assert.Equal(250, s.Ann.CarriedWeight);
            Type(s.Ann, "drop rock");
            Assert.Equal(0, s.Ann.CarriedWeight);
            Assert.Equal(new[] { rock }, s.Hall.Items.ToArray());
            Assert.Empty(s.Ann.Inventory);
        }

        // GDI-19
        [Fact]
        public void Get_ByAnotherPlayer_AfterADrop_GivesTheItemToThem()
        {
            var s = NewScene();
            var rock = Thing("grey rock"); s.Ann.Inventory.Add(rock);
            Type(s.Ann, "drop rock");
            Type(s.Bob, "get rock");
            Assert.Contains(rock, s.Bob.Inventory);
            Assert.Empty(s.Hall.Items);
            Assert.Equal("Bob gets grey rock.", s.Ann.Heard.Last());
        }

        // GDI-20
        [Fact]
        public void Get_NameOfAnOccupant_IsNotAnItem()
        {
            var s = NewScene();
            Type(s.Ann, "get bob");
            Assert.Equal("You can't get any bob.", s.Ann.Heard.Single());
            Assert.Contains(s.Bob, s.Hall.Occupants);
        }

        // GDI-21
        [Fact]
        public void Inventory_Empty_SaysYouHaveNothing()
        {
            var s = NewScene();
            Type(s.Ann, "inventory");
            Assert.Equal("You have nothing.\r\n", s.Ann.Heard.Single());
        }

        // GDI-22
        [Theory]
        [InlineData("inventory")]
        [InlineData("i")]
        [InlineData("eq")]
        [InlineData("equipment")]
        public void Inventory_Aliases_ShowHoldingWearingCarrying_InThatOrder(string line)
        {
            var s = NewScene();
            s.Ann.HeldItems.Add(new HeldItem(Make<Torch>("torch"), Grip.Left));
            var robe = Make<Clothing>("robe"); robe.Slots = new List<string> { "torso" }; s.Ann.WornItems.Add(robe);
            s.Ann.Inventory.Add(Thing("grey rock")); s.Ann.Inventory.Add(Thing("iron coin"));
            Type(s.Ann, line);
            Assert.Equal("Holding: a torch (left hand)\r\nWearing: a robe\r\nCarrying: a grey rock and an iron coin\r\n", s.Ann.Heard.Single());
        }

        // GDI-23
        [Fact]
        public void Inventory_ShowsOnlyTheSectionsThatHaveSomething()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Thing("grey rock"));
            Type(s.Ann, "i");
            Assert.Equal("Carrying: a grey rock\r\n", s.Ann.Heard.Single());
        }

        // GDI-24
        [Fact]
        public void Inventory_FollowsGetAndDrop()
        {
            var s = NewScene();
            s.Hall.Items.Add(Thing("grey rock"));
            Type(s.Ann, "get rock"); s.Ann.Heard.Clear();
            Type(s.Ann, "i");
            Assert.Equal("Carrying: a grey rock\r\n", s.Ann.Heard.Single());
            Type(s.Ann, "drop rock"); s.Ann.Heard.Clear();
            Type(s.Ann, "i");
            Assert.Equal("You have nothing.\r\n", s.Ann.Heard.Single());
        }

        // GDI-25
        [Fact]
        public void Inventory_IsPrivate_OtherPlayersHearNothing()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Thing("grey rock"));
            Type(s.Ann, "i");
            Assert.Empty(s.Bob.Heard);
        }

        // GDI-26: COM-F1 (see docs/integration-tests/communication.md) also hits get and drop, observed in this pass.
        [Theory]
        [InlineData("Get rock")]
        [InlineData("GET rock")]
        public void Get_MixedCaseKeyword_TakesTheItem(string line)
        {
            var s = NewScene();
            var rock = Thing("grey rock"); s.Hall.Items.Add(rock);
            Type(s.Ann, line);
            Assert.Contains(rock, s.Ann.Inventory);
        }

        // GDI-27
        [Theory]
        [InlineData("Drop rock")]
        [InlineData("DROP rock")]
        public void Drop_MixedCaseKeyword_DropsTheItem(string line)
        {
            var s = NewScene();
            var rock = Thing("grey rock"); s.Ann.Inventory.Add(rock);
            Type(s.Ann, line);
            Assert.Contains(rock, s.Hall.Items);
        }
    }
}
