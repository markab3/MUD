using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-22 #1: wear, wield, remove, lower (specs/LIVING_STATS.md "Equipment", specs/ITEM_KINDS.md) driven the way players do it:
    // a typed line goes into Player.DataReceivedHandler of real Players in real Rooms of a real World, with a second player in the room and a third
    // elsewhere to check who hears what. Cases are listed in docs/integration-tests/wear-and-wield.md (ids WW-nn are in the test comments). No Mongo, no
    // network. EquipmentTests holds the unit level checks of the same rules; these cases are the multi player, multi command flows and the sentences.
    [Collection("World construction")]
    public class WearAndWieldIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private class GearPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public GearPlayer(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public World World;
            public Room Hall, Cellar;
            public GearPlayer Ann, Bob, Cy;
        }

        private GearPlayer Join(Scene s, string name, Room room)
        {
            var p = new GearPlayer(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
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

        private static T Named<T>(T item, string name, int weight) where T : InventoryItem
        {
            item.Id = "i." + name.Replace(' ', '-') + Guid.NewGuid().ToString("N").Substring(0, 4);
            item.ShortDescription = name; item.LongDescription = "A " + name + ".";
            item.Handles = new List<string> { name.Split(' ').Last() };
            item.Plurals = new List<string>();
            item.Weight = (short)weight;
            return item;
        }

        private static InventoryItem Thing(string name, int weight) { return Named(new InventoryItem(), name, weight); }
        private static Armor Mail(string name, int weight, params string[] slots) { var a = Named(new Armor(), name, weight); a.Slots = slots.ToList(); return a; }
        private static Clothing Cloth(string name, int weight, params string[] slots) { var c = Named(new Clothing(), name, weight); c.Slots = slots.ToList(); return c; }
        private static Weapon Blade(string name, int weight, byte hands) { var w = Named(new Weapon(), name, weight); w.Hands = hands; return w; }
        private static Torch Brand(string name, int weight) { return Named(new Torch(), name, weight); }
        private static void Type(GearPlayer p, string line) { p.DataReceivedHandler(null, line); }

        // WW-01
        [Fact]
        public void Wear_CarriedArmor_MovesItToWorn_TellsPlayerAndRoomOnly_AndSaves()
        {
            var s = NewScene();
            var plate = Mail("steel breastplate", 400, "torso armor");
            s.Ann.Inventory.Add(plate);
            Type(s.Ann, "wear breastplate");
            Assert.Equal("You wear a steel breastplate.", s.Ann.Heard.Single());
            Assert.Equal("Ann wears a steel breastplate.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(new[] { plate }, s.Ann.WornItems.ToArray());
            Assert.Empty(s.Ann.Inventory);
            Assert.True(s.Ann.Repo.Docs.ContainsKey("p.ann"), "the player was not saved");
            Assert.Contains("steel breastplate", s.Ann.Repo.Docs["p.ann"].ToJson());
        }

        // WW-02
        [Fact]
        public void Wear_SecondItemOnTheSameSlot_IsRefusedNamingTheBlockerAndTheSlot_NobodyElseHears()
        {
            var s = NewScene();
            var plate = Mail("steel breastplate", 400, "torso armor"); var vest = Cloth("leather vest", 100, "torso armor");
            s.Ann.Inventory.AddRange(new InventoryItem[] { plate, vest });
            Type(s.Ann, "wear breastplate");
            s.Ann.Heard.Clear(); s.Bob.Heard.Clear();
            Type(s.Ann, "wear vest");
            Assert.Equal("You can't wear a leather vest: a steel breastplate already covers torso armor.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
            Assert.Equal(new[] { plate }, s.Ann.WornItems.ToArray());
            Assert.Equal(new[] { vest }, s.Ann.Inventory.ToArray());
        }

        // WW-03
        [Fact]
        public void Wear_ItemWithSeveralSlots_IsBlockedByAnyOneOfThem_UntilTheBlockerIsRemoved()
        {
            var s = NewScene();
            var sleeves = Mail("mail sleeves", 200, "arms armor");
            var halfPlate = Mail("half plate", 600, "torso armor", "arms armor");
            s.Ann.Inventory.AddRange(new InventoryItem[] { sleeves, halfPlate });
            Type(s.Ann, "wear sleeves");
            Type(s.Ann, "wear plate");
            Assert.Equal("You can't wear a half plate: a mail sleeves already covers arms armor.", s.Ann.Heard.Last());
            Type(s.Ann, "remove sleeves");
            Type(s.Ann, "wear plate");
            Assert.Equal("You wear a half plate.", s.Ann.Heard.Last());
            Assert.Equal(new[] { halfPlate }, s.Ann.WornItems.ToArray());
        }

        // WW-04
        [Theory]
        [InlineData("remove cloak")]
        [InlineData("unwear cloak")]
        [InlineData("Remove cloak")]
        public void Remove_WornItem_GoesBackToCarried_TellsPlayerAndRoomOnly_AndSaves(string line)
        {
            var s = NewScene();
            var cloak = Cloth("grey cloak", 50, "back");
            s.Ann.WornItems.Add(cloak);
            Type(s.Ann, line);
            Assert.Equal("You remove a grey cloak.", s.Ann.Heard.Single());
            Assert.Equal("Ann removes a grey cloak.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Empty(s.Ann.WornItems);
            Assert.Equal(new[] { cloak }, s.Ann.Inventory.ToArray());
            Assert.True(s.Ann.Repo.Docs.ContainsKey("p.ann"), "the player was not saved");
        }

        // WW-05
        [Fact]
        public void WearAndRemove_Refusals_SaySoAndChangeNothing()
        {
            var s = NewScene();
            var rope = Thing("hemp rope", 100); var cloak = Cloth("grey cloak", 50, "back");
            s.Ann.Inventory.Add(rope); s.Ann.Inventory.Add(cloak);
            Type(s.Ann, "wear"); Type(s.Ann, "wear hat"); Type(s.Ann, "wear rope");
            Type(s.Ann, "remove"); Type(s.Ann, "remove cloak");
            Assert.Equal(new[]
            {
                "Wear what? Syntax: wear <item>",
                "You aren't carrying any hat to wear.",
                "That can't be worn.",
                "Remove what? Syntax: remove <item>",
                "You aren't wearing that."
            }, s.Ann.Heard.ToArray());
            Assert.Empty(s.Ann.WornItems);
            Assert.Equal(2, s.Ann.Inventory.Count);
            Assert.Empty(s.Bob.Heard);
            Assert.False(s.Ann.Repo.Docs.ContainsKey("p.ann"), "nothing changed, so nothing should have been saved");
        }

        // WW-06
        [Theory]
        [InlineData("Wear cloak")]
        [InlineData("WEAR Cloak")]
        public void Wear_MixedCase_StillWearsTheItem(string line)
        {
            var s = NewScene();
            var cloak = Cloth("grey cloak", 50, "back");
            s.Ann.Inventory.Add(cloak);
            Type(s.Ann, line);
            Assert.Equal(new[] { cloak }, s.Ann.WornItems.ToArray());
        }

        // WW-07
        [Fact]
        public void Wear_NameMatchingTwoItemsOnTheSameSlot_WearsTheFirst_RefusesTheSecond_InOneRun()
        {
            var s = NewScene();
            var one = Cloth("grey cloak", 50, "back"); var two = Cloth("green cloak", 50, "back");
            s.Ann.Inventory.AddRange(new InventoryItem[] { one, two });
            Type(s.Ann, "wear cloak");
            Assert.Equal(new[] { "You wear a grey cloak.", "You can't wear a green cloak: a grey cloak already covers back." }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { one }, s.Ann.WornItems.ToArray());
            Assert.Equal(new[] { two }, s.Ann.Inventory.ToArray());
            Assert.Equal("Ann wears a grey cloak.", s.Bob.Heard.Single());
        }

        // WW-08
        [Fact]
        public void Wear_WearableWithNoSlots_AlwaysFits_EvenTwice()
        {
            var s = NewScene();
            var a = Cloth("lucky charm", 1); var b = Cloth("silver charm", 1);
            s.Ann.Inventory.AddRange(new InventoryItem[] { a, b });
            Type(s.Ann, "wear charm");
            Assert.Equal(new[] { "You wear a lucky charm.", "You wear a silver charm." }, s.Ann.Heard.ToArray());
            Assert.Equal(2, s.Ann.WornItems.Count);
        }

        // WW-09
        [Fact]
        public void Wield_OneHandedItems_FillTheDominantHandThenTheOther_ThenTheHandsAreFull()
        {
            var s = NewScene();
            var sword = Blade("short sword", 300, 1); var torch = Brand("pine torch", 50); var dagger = Blade("steel dagger", 100, 1);
            s.Ann.Inventory.AddRange(new InventoryItem[] { sword, torch, dagger });
            Type(s.Ann, "wield sword");
            Type(s.Ann, "wield torch");
            Type(s.Ann, "wield dagger");
            Assert.Equal(new[]
            {
                "You hold a short sword in your right hand.",
                "You hold a pine torch in your left hand.",
                "Your hands are full: you are holding a short sword."
            }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { "Ann holds a short sword.", "Ann holds a pine torch." }, s.Bob.Heard.ToArray());
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(new[] { Grip.Right, Grip.Left }, s.Ann.HeldItems.Select(h => h.Grip).ToArray());
            Assert.Equal(new[] { dagger }, s.Ann.Inventory.ToArray());
            Assert.True(s.Ann.Repo.Docs.ContainsKey("p.ann"), "the player was not saved");
        }

        // WW-10
        [Fact]
        public void Wield_WithASide_UsesThatHand_AndRefusesWhenItIsBusy_EvenIfTheOtherIsFree()
        {
            var s = NewScene();
            var sword = Blade("short sword", 300, 1); var dagger = Blade("steel dagger", 100, 1);
            s.Ann.Inventory.AddRange(new InventoryItem[] { sword, dagger });
            Type(s.Ann, "wield sword left");
            Type(s.Ann, "wield dagger LEFT");
            Type(s.Ann, "wield dagger right");
            Assert.Equal(new[]
            {
                "You hold a short sword in your left hand.",
                "Your hands are full: you are holding a short sword.",
                "You hold a steel dagger in your right hand."
            }, s.Ann.Heard.ToArray());
        }

        // WW-11
        [Fact]
        public void Wield_LeftHandedPlayer_PutsTheFirstItemInTheLeftHand()
        {
            var s = NewScene();
            s.Ann.DominantHand = Hand.Left;
            s.Ann.Inventory.Add(Blade("short sword", 300, 1));
            Type(s.Ann, "hold sword");
            Assert.Equal("You hold a short sword in your left hand.", s.Ann.Heard.Single());
        }

        // WW-12
        [Fact]
        public void Wield_TwoHandedItem_NeedsBothHandsFree_AndTakesBoth()
        {
            var s = NewScene();
            var axe = Blade("great axe", 900, 2); var dagger = Blade("steel dagger", 100, 1);
            s.Ann.Inventory.AddRange(new InventoryItem[] { axe, dagger });
            Type(s.Ann, "wield dagger");
            Type(s.Ann, "wield axe");
            Assert.Equal("Your hands are full: you are holding a steel dagger.", s.Ann.Heard.Last());
            Type(s.Ann, "lower dagger");
            Type(s.Ann, "wield axe left");        // the side is ignored for a two-handed item
            Assert.Equal("You hold a great axe in both hands.", s.Ann.Heard.Last());
            Assert.Equal("Ann holds a great axe.", s.Bob.Heard.Last());
            Assert.Equal(Grip.Both, Assert.Single(s.Ann.HeldItems).Grip);
            Type(s.Ann, "wield dagger");          // the one hand-held entry occupies both hands
            Assert.Equal("Your hands are full: you are holding a great axe.", s.Ann.Heard.Last());
        }

        // WW-13
        [Theory]
        [InlineData("lower torch")]
        [InlineData("unwield torch")]
        [InlineData("unhold torch")]
        public void Lower_HeldItem_GoesBackToCarried_TellsPlayerAndRoomOnly_FreesTheHand(string line)
        {
            var s = NewScene();
            var torch = Brand("pine torch", 50);
            s.Ann.HeldItems.Add(new HeldItem(torch, Grip.Right));
            Type(s.Ann, line);
            Assert.Equal("You lower a pine torch.", s.Ann.Heard.Single());
            Assert.Equal("Ann lowers a pine torch.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Empty(s.Ann.HeldItems);
            Assert.Equal(new[] { torch }, s.Ann.Inventory.ToArray());
            Assert.True(s.Ann.Repo.Docs.ContainsKey("p.ann"), "the player was not saved");
        }

        // WW-14
        [Fact]
        public void WieldAndLower_Refusals_SaySoAndChangeNothing()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Thing("hemp rope", 100));
            s.Ann.Inventory.Add(Cloth("grey cloak", 50, "back"));
            Type(s.Ann, "wield"); Type(s.Ann, "wield spear"); Type(s.Ann, "wield rope"); Type(s.Ann, "wield cloak");
            Type(s.Ann, "lower"); Type(s.Ann, "lower rope");
            Assert.Equal(new[]
            {
                "Wield what? Syntax: wield <item> [left|right]",
                "You aren't carrying any spear to wield.",
                "That can't be wielded.",
                "That can't be wielded.",
                "Lower what? Syntax: lower <item>",
                "You aren't holding that."
            }, s.Ann.Heard.ToArray());
            Assert.Empty(s.Ann.HeldItems);
            Assert.Empty(s.Bob.Heard);
            Assert.False(s.Ann.Repo.Docs.ContainsKey("p.ann"), "nothing changed, so nothing should have been saved");
        }

        // WW-15
        [Fact]
        public void Inventory_ListsHoldingWearingCarrying_InThatOrder_AndNothingWhenEmpty()
        {
            var s = NewScene();
            Type(s.Ann, "inventory");
            Assert.Equal("You have nothing.\r\n", s.Ann.Heard.Last());
            s.Ann.Inventory.Add(Thing("hemp rope", 100));
            s.Ann.WornItems.Add(Cloth("grey cloak", 50, "back")); s.Ann.WornItems.Add(Mail("steel helm", 100, "head"));
            s.Ann.HeldItems.Add(new HeldItem(Blade("short sword", 300, 1), Grip.Left));
            s.Ann.HeldItems.Add(new HeldItem(Brand("pine torch", 50), Grip.Right));
            Type(s.Ann, "inventory");
            Assert.Equal("Holding: a short sword (left hand) and a pine torch (right hand)\r\nWearing: a grey cloak and a steel helm\r\nCarrying: a hemp rope\r\n", s.Ann.Heard.Last());
            var axe = Blade("great axe", 900, 2);
            s.Ann.HeldItems.Clear(); s.Ann.HeldItems.Add(new HeldItem(axe, Grip.Both));
            Type(s.Ann, "inventory");
            Assert.Contains("Holding: a great axe (both hands)", s.Ann.Heard.Last());
            s.Ann.Inventory.Clear(); s.Ann.WornItems.Clear();
            Type(s.Ann, "inventory");
            Assert.Equal("Holding: a great axe (both hands)\r\n", s.Ann.Heard.Last());
        }

        // WW-16
        [Fact]
        public void Look_AtAnotherPlayer_ShowsWhatTheyHoldAndWear_AfterTheDescription()
        {
            var s = NewScene();
            Type(s.Ann, "wield sword");           // not carried yet: nothing happens
            s.Ann.Inventory.Add(Blade("short sword", 300, 1)); s.Ann.Inventory.Add(Cloth("grey cloak", 50, "back"));
            Type(s.Ann, "wield sword"); Type(s.Ann, "wear cloak");
            s.Bob.Heard.Clear();
            Type(s.Bob, "look ann");
            string seen = s.Bob.Heard.Last();
            Assert.Contains("Holding: a short sword (right hand)\r\nWearing: a grey cloak", seen);
            Assert.True(seen.IndexOf("Holding:", StringComparison.Ordinal) > 0, "the belongings come after the description");
            Type(s.Ann, "look sword");            // the held item is found by name on the person
            Assert.Equal("A short sword.", s.Ann.Heard.Last());
        }

        // WW-17
        [Fact]
        public void Drop_HeldOrWornItem_IsRefusedWithLowerOrRemove_AndWorksAfterwards()
        {
            var s = NewScene();
            var cloak = Cloth("grey cloak", 50, "back"); var torch = Brand("pine torch", 50);
            s.Ann.Inventory.AddRange(new InventoryItem[] { cloak, torch });
            Type(s.Ann, "wear cloak"); Type(s.Ann, "wield torch");
            s.Ann.Heard.Clear(); s.Bob.Heard.Clear();
            Type(s.Ann, "drop cloak"); Type(s.Ann, "drop torch");
            Assert.Equal(new[] { "You are wearing a grey cloak: remove it first.", "You are holding a pine torch: lower it first." }, s.Ann.Heard.ToArray());
            Assert.Empty(s.Hall.Items);
            Assert.Empty(s.Bob.Heard);
            s.Ann.Heard.Clear();
            Type(s.Ann, "remove cloak"); Type(s.Ann, "lower torch"); Type(s.Ann, "drop cloak"); Type(s.Ann, "drop torch");
            Assert.Equal(2, s.Hall.Items.Count);
            Assert.Empty(s.Ann.WornItems); Assert.Empty(s.Ann.HeldItems); Assert.Empty(s.Ann.Inventory);
        }

        // WW-18
        [Fact]
        public void CarriedWeight_CountsWornAndHeldItems_AndGetRefusesOverTheLimit()
        {
            var s = NewScene();
            s.Ann.WornItems.Add(Mail("plate harness", 2000, "torso armor"));
            s.Ann.HeldItems.Add(new HeldItem(Blade("great axe", 1900, 2), Grip.Both));
            s.Ann.Inventory.Add(Thing("hemp rope", 100));
            Assert.Equal(4000, s.Ann.CarriedWeight);
            var anvil = Thing("anvil", 2500);     // 4000 + 2500 is over 6400
            s.Hall.Items.Add(anvil);
            Type(s.Ann, "get anvil");
            Assert.Equal("You can't carry any more: an anvil is too heavy.", s.Ann.Heard.Single());
            Assert.Contains(anvil, s.Hall.Items);
            Type(s.Ann, "lower axe");              // the moves between lists do not change the weight
            Type(s.Ann, "remove harness");
            Assert.Equal(4000, s.Ann.CarriedWeight);
            Type(s.Ann, "wield axe");
            Assert.Equal(4000, s.Ann.CarriedWeight);
        }

        // WW-19
        [Fact]
        public void EquipmentSurvivesASaveAndLoad_WithEachGripAndTheDominantHand()
        {
            var s = NewScene();
            s.Ann.DominantHand = Hand.Left;
            s.Ann.Inventory.AddRange(new InventoryItem[] { Mail("steel helm", 100, "head"), Blade("short sword", 300, 1), Brand("pine torch", 50), Thing("hemp rope", 100) });
            Type(s.Ann, "wear helm"); Type(s.Ann, "wield sword"); Type(s.Ann, "wield torch");
            var loaded = BsonSerializer.Deserialize<Player>(s.Ann.Repo.Docs["p.ann"]);
            Assert.Equal(Hand.Left, loaded.DominantHand);
            Assert.Equal(new[] { "steel helm" }, loaded.WornItems.Select(i => (string)i.ShortDescription).ToArray());
            Assert.Equal(new[] { "short sword", "pine torch" }, loaded.HeldItems.Select(h => (string)h.Item.ShortDescription).ToArray());
            Assert.Equal(new[] { Grip.Left, Grip.Right }, loaded.HeldItems.Select(h => h.Grip).ToArray());
            Assert.Equal(new[] { "hemp rope" }, loaded.Inventory.Select(i => (string)i.ShortDescription).ToArray());
            Assert.Equal(550, loaded.CarriedWeight);
        }

        // WW-20
        [Fact]
        public void Wear_ItemInsideAPouch_IsNotFound_UntilTakenOut()
        {
            var s = NewScene();
            var pouch = Named(new Pouch(), "leather pouch", 40); pouch.Capacity = 800;
            var cloak = Cloth("grey cloak", 50, "back");
            pouch.Contents.Add(cloak); s.Ann.Inventory.Add(pouch);
            Type(s.Ann, "wear cloak");
            Assert.Equal("You aren't carrying any cloak to wear.", s.Ann.Heard.Last());
            Type(s.Ann, "get cloak from pouch"); Type(s.Ann, "wear cloak");
            Assert.Equal("You wear a grey cloak.", s.Ann.Heard.Last());
        }
    }
}
