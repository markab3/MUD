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
    // Living equipment: dominant hand, held/worn/carried lists, wear slots, hands, weight limit and the display. No Mongo.
    [Collection("World construction")]
    public class EquipmentTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private class EquipPlayer : Player
        {
            public readonly List<string> Messages = new List<string>();
            public EquipPlayer(World world, CommandQueue queue, FakePlayerRepo repo) : base(world, queue, repo) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class EquipmentOnlooker : Living
        {
            public readonly List<string> Messages = new List<string>();
            public EquipmentOnlooker(World world) : base(world) { ShortDescription = "bob"; Id = "living.bob"; Race = "human"; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class Scene
        {
            public World World;
            public Room Room;
            public EquipPlayer Player;
            public EquipmentOnlooker Watcher;
            public FakePlayerRepo Repo;
        }

        private Scene NewScene()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), _clock);
            var room = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            var repo = new FakePlayerRepo();
            var player = new EquipPlayer(world, new CommandQueue(_clock), repo) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann", Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(player, "ann arrives");
            player.CurrentLocation = room;
            player.CurrentLocationId = room.Id;
            player.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            var watcher = new EquipmentOnlooker(world);
            room.EnterRoom(watcher, "bob arrives");
            watcher.CurrentLocation = room;
            return new Scene { World = world, Room = room, Player = player, Watcher = watcher, Repo = repo };
        }

        private static InventoryItem Item(string name, int weight = 0, int hands = 0, params string[] wornSlots)
        {
            InventoryItem item = (wornSlots != null && wornSlots.Length > 0) ? new Clothing() : hands > 0 ? new Torch() : new InventoryItem();
            item.Id = "i." + name.Replace(' ', '-'); item.ShortDescription = name; item.Handles = new List<string> { name.Split(' ').Last() }; item.Plurals = new List<string>();
            item.Weight = (short)weight;
            item.Properties.Hands = hands;
            if (wornSlots != null && wornSlots.Length > 0) { item.Properties.Wearable = true; item.Properties.Slots = wornSlots.ToList(); }
            return item;
        }

        // A wearable item that covers no slot (the gold necklace).
        private static InventoryItem Trinket(string name)
        {
            Clothing item = new Clothing { Id = "i." + name.Replace(' ', '-'), ShortDescription = name, Handles = new List<string> { name.Split(' ').Last() }, Plurals = new List<string>() };
            return item;
        }

        private static InventoryItem Sword(string name = "short sword") { return Item(name, 0, 1, null); }

        private static void Say(Scene scene, string line) { scene.Player.DataReceivedHandler(null, line); }

        private static string Last(Scene scene) { return scene.Player.Messages.Last(); }

        // ---- stored shape ----

        [Fact]
        public void OldPlayerDocumentWithoutTheNewFieldsLoadsRightHandedWithEmptyLists()
        {
            BsonDocument doc = new Player(null, null, null) { Id = "p1", PlayerName = "Ann" }.ToBsonDocument();
            doc.Remove("DominantHand");
            doc["HeldItems"] = new BsonArray();
            doc["WornItems"] = new BsonArray();
            doc["Inventory"] = new BsonArray { new BsonDocument { { "_id", "i.cool" }, { "ShortDescription", "really cool sword" } } };

            var player = BsonSerializer.Deserialize<Player>(doc);

            Assert.Equal(Hand.Right, player.DominantHand);
            Assert.Empty(player.HeldItems);
            Assert.Empty(player.WornItems);
            Assert.Equal("really cool sword", Assert.Single(player.Inventory).ShortDescription);
            Assert.Equal(0, player.CarriedWeight);
        }

        [Fact]
        public void AllThreeListsAndTheHandRoundTrip()
        {
            var ann = new Player(null, null, null) { Id = "p1", PlayerName = "Ann", DominantHand = Hand.Left };
            ann.Inventory.Add(Item("rope", 50));
            ann.WornItems.Add(Item("breastplate", 400, 0, "torso armor"));
            ann.HeldItems.Add(new HeldItem(Item("short sword", 30, 1), Grip.Left));
            ann.HeldItems.Add(new HeldItem(Item("great axe", 90, 2), Grip.Both));

            BsonDocument doc = ann.ToBsonDocument();
            Assert.Equal("Left", doc["DominantHand"].AsString);
            var loaded = BsonSerializer.Deserialize<Player>(doc);

            Assert.Equal(Hand.Left, loaded.DominantHand);
            Assert.Equal("rope", Assert.Single(loaded.Inventory).ShortDescription);
            Assert.Equal(new[] { "torso armor" }, ((IWearable)Assert.Single(loaded.WornItems)).Slots);
            Assert.Equal(2, loaded.HeldItems.Count);
            Assert.Equal(Grip.Left, loaded.HeldItems[0].Grip);
            Assert.Equal(Grip.Both, loaded.HeldItems[1].Grip);
            Assert.Equal(2, ((IHoldable)loaded.HeldItems[1].Item).Hands);
            Assert.Equal(570, loaded.CarriedWeight);
        }

        [Fact]
        public void TheWorldRepositoryRoundTripKeepsEquipmentWhenAPlayerIsSaved()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Item("cloak", 10, 0, "robe"));
            Say(scene, "wear cloak");
            BsonDocument stored = scene.Repo.Docs["p.ann"];
            Assert.Equal("cloak", Assert.Single(stored["WornItems"].AsBsonArray)["ShortDescription"].AsString);
            Assert.Empty(stored["Inventory"].AsBsonArray);
        }

        // ---- wearing ----

        private static void Dress(Living living)
        {
            living.Inventory.Add(Item("steel breastplate", 0, 0, "torso armor"));
            living.Inventory.Add(Item("cotton shirt", 0, 0, "torso", "arms"));
            living.Inventory.Add(Item("cotton breeches", 0, 0, "legs"));
            living.Inventory.Add(Item("black leather boots", 0, 0, "feet"));
            living.Inventory.Add(Item("green cloak", 0, 0, "robe"));
            living.Inventory.Add(Trinket("gold necklace"));
            foreach (InventoryItem item in living.Inventory.ToList()) { Assert.True(new WearCommand().Apply(living, item).Succeeded); }
        }

        [Fact]
        public void TheOwnersWornExample()
        {
            var living = new EquipmentOnlooker(null);
            Dress(living);
            Assert.Equal(6, living.WornItems.Count);

            living.Inventory.Add(Item("steel breastplate", 0, 0, "torso armor"));
            EquipResult second = new WearCommand().Apply(living, living.Inventory[0]);
            Assert.Equal(EquipOutcome.SlotTaken, second.Outcome);
            Assert.Equal("steel breastplate", second.Blocker.ShortDescription);
            Assert.Equal("torso armor", second.Slot);

            InventoryItem halfPlate = Item("half-plate", 0, 0, "torso armor", "arms armor");
            living.Inventory.Add(halfPlate);
            Assert.Equal(EquipOutcome.SlotTaken, new WearCommand().Apply(living, halfPlate).Outcome);

            InventoryItem necklace = Trinket("silver necklace");
            living.Inventory.Add(necklace);
            Assert.True(new WearCommand().Apply(living, necklace).Succeeded);

            InventoryItem gauntlets = Item("leather gauntlets", 0, 0, "hands armor");
            living.Inventory.Add(gauntlets);
            Assert.True(new WearCommand().Apply(living, gauntlets).Succeeded);

            // The half-plate stays refused while ANY worn item has torso armor or arms armor; the breastplate is the only one.
            InventoryItem breastplate = living.WornItems.First(w => w.ShortDescription == "steel breastplate");
            Assert.True(new RemoveCommand().Apply(living, breastplate).Succeeded);
            Assert.True(new WearCommand().Apply(living, halfPlate).Succeeded);
        }

        [Fact]
        public void HalfPlateIsStillRefusedWhileAnotherWornItemHasAnyOfItsSlots()
        {
            var living = new EquipmentOnlooker(null);
            InventoryItem armsGuard = Item("arm guards", 0, 0, "arms armor");
            living.Inventory.Add(armsGuard);
            Assert.True(new WearCommand().Apply(living, armsGuard).Succeeded);
            InventoryItem halfPlate = Item("half-plate", 0, 0, "torso armor", "arms armor");
            living.Inventory.Add(halfPlate);
            EquipResult refused = new WearCommand().Apply(living, halfPlate);
            Assert.Equal(EquipOutcome.SlotTaken, refused.Outcome);
            Assert.Equal("arms armor", refused.Slot);
            Assert.Contains(halfPlate, living.Inventory);
        }

        [Theory]
        [InlineData("wear Steel Cloak", "Steel Cloak")]
        [InlineData("Wear Steel Cloak", "Steel Cloak")]
        [InlineData("WEAR Steel Cloak", "Steel Cloak")]
        [InlineData("Wear", "")]
        public void WearCommand_KeywordIsMatchedIgnoringCase_AndTheArgumentKeepsItsLetters(string line, string expected)
        {
            object[] args = new WearCommand().ParseCommand(null, line);
            Assert.Equal(expected, (string)args[0]);
        }

        [Fact]
        public void WearCommandMessages()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Item("steel breastplate", 0, 0, "torso armor"));
            scene.Player.Inventory.Add(Item("steel breastplate", 0, 0, "torso armor"));
            scene.Player.Inventory.Add(Item("rope"));

            Say(scene, "wear");
            Assert.StartsWith("Wear what?", Last(scene));
            Say(scene, "wear rope");
            Assert.Equal("That can't be worn.", Last(scene));
            // Both breastplates match; the first is worn, the second is refused naming the first and the slot.
            Say(scene, "wear breastplate");
            Assert.Contains("You wear a steel breastplate.", scene.Player.Messages);
            Assert.Equal("You can't wear a steel breastplate: a steel breastplate already covers torso armor.", Last(scene));
            Assert.Contains("ann wears a steel breastplate.", scene.Watcher.Messages);
            Say(scene, "wear lantern");
            Assert.Contains("lantern", Last(scene));
            Assert.Single(scene.Player.WornItems);
        }

        [Fact]
        public void RemoveCommand()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Item("cloak", 0, 0, "robe"));
            Say(scene, "remove cloak");
            Assert.Equal("You aren't wearing that.", Last(scene));
            Say(scene, "wear cloak");
            Say(scene, "remove");
            Assert.StartsWith("Remove what?", Last(scene));
            Say(scene, "remove cloak");
            Assert.Equal("You remove a cloak.", Last(scene));
            Assert.Contains("ann removes a cloak.", scene.Watcher.Messages);
            Assert.Empty(scene.Player.WornItems);
            Assert.Single(scene.Player.Inventory);
            Assert.Empty(scene.Repo.Docs["p.ann"]["WornItems"].AsBsonArray);
        }

        // ---- hands ----

        [Fact]
        public void OneHandedGoesToTheDominantHandThenTheOtherThenIsRefused()
        {
            var living = new EquipmentOnlooker(null);
            InventoryItem a = Sword("short sword"), b = Sword("wooden shield"), c = Sword("dagger");
            living.Inventory.AddRange(new[] { a, b, c });

            Assert.Equal(Grip.Right, new WieldCommand().Apply(living, a, null).Grip);
            Assert.Equal(Grip.Left, new WieldCommand().Apply(living, b, null).Grip);
            EquipResult third = new WieldCommand().Apply(living, c, null);
            Assert.Equal(EquipOutcome.HandsBusy, third.Outcome);
            Assert.Same(a, third.Blocker);
            Assert.Contains(c, living.Inventory);
        }

        [Fact]
        public void LeftHandedLivingUsesTheLeftHandFirst()
        {
            var living = new EquipmentOnlooker(null) { DominantHand = Hand.Left };
            InventoryItem a = Sword("short sword"), b = Sword("dagger");
            living.Inventory.AddRange(new[] { a, b });
            Assert.Equal(Grip.Left, new WieldCommand().Apply(living, a, null).Grip);
            Assert.Equal(Grip.Right, new WieldCommand().Apply(living, b, null).Grip);
        }

        [Fact]
        public void ANamedSideIsUsedAndRefusedWhenBusy()
        {
            var living = new EquipmentOnlooker(null);
            InventoryItem a = Sword("short sword"), b = Sword("dagger");
            living.Inventory.AddRange(new[] { a, b });
            Assert.Equal(Grip.Left, new WieldCommand().Apply(living, a, Hand.Left).Grip);
            EquipResult busy = new WieldCommand().Apply(living, b, Hand.Left);
            Assert.Equal(EquipOutcome.HandsBusy, busy.Outcome);
            Assert.Same(a, busy.Blocker);
            Assert.Equal(Grip.Right, new WieldCommand().Apply(living, b, Hand.Right).Grip);
        }

        [Fact]
        public void TwoHandedNeedsBothHandsAndIsStoredOnce()
        {
            var living = new EquipmentOnlooker(null);
            InventoryItem axe = Item("great axe", 0, 2);
            InventoryItem dagger = Sword("dagger");
            living.Inventory.AddRange(new[] { axe, dagger });

            Assert.True(new WieldCommand().Apply(living, dagger, null).Succeeded);
            EquipResult refused = new WieldCommand().Apply(living, axe, null);
            Assert.Equal(EquipOutcome.HandsBusy, refused.Outcome);
            Assert.Same(dagger, refused.Blocker);

            Assert.True(new LowerCommand().Apply(living, dagger).Succeeded);
            EquipResult both = new WieldCommand().Apply(living, axe, Hand.Left); // the side is ignored
            Assert.Equal(Grip.Both, both.Grip);
            Assert.Single(living.HeldItems);
            Assert.Same(axe, new WieldCommand().HeldIn(living, Hand.Right).Item);
            Assert.Same(axe, new WieldCommand().HeldIn(living, Hand.Left).Item);

            Assert.Equal(EquipOutcome.HandsBusy, new WieldCommand().Apply(living, dagger, null).Outcome);
            Assert.True(new LowerCommand().Apply(living, axe).Succeeded);
            Assert.Empty(living.HeldItems);
            Assert.True(new WieldCommand().Apply(living, dagger, null).Succeeded);
        }

        [Fact]
        public void ItemsThatCannotBeWieldedOrWornAreRefused()
        {
            var living = new EquipmentOnlooker(null);
            InventoryItem rope = Item("rope");
            living.Inventory.Add(rope);
            Assert.Equal(EquipOutcome.NotWieldable, new WieldCommand().Apply(living, rope, null).Outcome);
            Assert.Equal(EquipOutcome.NotWearable, new WearCommand().Apply(living, rope).Outcome);
            Assert.Equal(EquipOutcome.NotAvailable, new WieldCommand().Apply(living, Sword(), null).Outcome);
            Assert.Equal(EquipOutcome.NotAvailable, new LowerCommand().Apply(living, rope).Outcome);
            Assert.Equal(EquipOutcome.NotAvailable, new RemoveCommand().Apply(living, rope).Outcome);
        }

        [Fact]
        public void WieldAndLowerCommands()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Sword("short sword"));
            scene.Player.Inventory.Add(Sword("wooden shield"));
            scene.Player.Inventory.Add(Sword("dagger"));
            scene.Player.Inventory.Add(Item("great axe", 0, 2));
            scene.Player.Inventory.Add(Item("rope"));

            Say(scene, "wield");
            Assert.StartsWith("Wield what?", Last(scene));
            Say(scene, "wield rope");
            Assert.Equal("That can't be wielded.", Last(scene));
            Say(scene, "wield sword");
            Assert.Equal("You hold a short sword in your right hand.", Last(scene));
            Assert.Contains("ann holds a short sword.", scene.Watcher.Messages);
            Say(scene, "hold shield left");
            Assert.Equal("You hold a wooden shield in your left hand.", Last(scene));
            Say(scene, "wield dagger");
            Assert.Equal("Your hands are full: you are holding a short sword.", Last(scene));
            Say(scene, "wield axe");
            Assert.Equal("Your hands are full: you are holding a short sword.", Last(scene));

            Say(scene, "lower");
            Assert.StartsWith("Lower what?", Last(scene));
            Say(scene, "lower dagger");
            Assert.Equal("You aren't holding that.", Last(scene));
            Say(scene, "lower sword");
            Assert.Equal("You lower a short sword.", Last(scene));
            Assert.Contains("ann lowers a short sword.", scene.Watcher.Messages);
            Say(scene, "unwield shield");
            Say(scene, "wield axe");
            Assert.Equal("You hold a great axe in both hands.", Last(scene));
            Say(scene, "inventory");
            Assert.Contains("Holding: a great axe (both hands)", Last(scene));
            Assert.Single(scene.Repo.Docs["p.ann"]["HeldItems"].AsBsonArray);
        }

        // ---- display ----

        [Fact]
        public void InventoryShowsHoldingWearingAndCarryingEachOnItsOwnLineOmittingEmptyOnes()
        {
            Scene scene = NewScene();
            Say(scene, "inventory");
            Assert.Equal("You have nothing.\r\n", Last(scene));

            scene.Player.Inventory.Add(Item("rope"));
            Say(scene, "i");
            Assert.Equal("Carrying: a rope\r\n", Last(scene));

            var living = scene.Player;
            living.Inventory.Add(Sword("short sword"));
            living.Inventory.Add(Sword("wooden shield"));
            living.Inventory.Add(Item("steel breastplate", 0, 0, "torso armor"));
            living.Inventory.Add(Item("cotton shirt", 0, 0, "torso"));
            living.Inventory.Add(Item("green cloak", 0, 0, "robe"));
            living.Inventory.Add(Item("lantern"));
            living.Inventory.Add(Item("loaf of bread"));
            Say(scene, "wield short sword");
            Say(scene, "wield wooden shield");
            Say(scene, "wear breastplate");
            Say(scene, "wear shirt");
            Say(scene, "wear cloak");

            Say(scene, "inventory");
            Assert.Equal("Holding: a short sword (right hand) and a wooden shield (left hand)\r\n"
                + "Wearing: a steel breastplate, a cotton shirt and a green cloak\r\n"
                + "Carrying: a rope, a lantern and a loaf of bread\r\n", Last(scene));
        }

        [Fact]
        public void LookingAtALivingShowsTheSameLinesAfterTheDescription()
        {
            Scene scene = NewScene();
            scene.Watcher.Inventory.Add(Item("rope"));
            scene.Watcher.Inventory.Add(Sword("short sword"));
            new WieldCommand().Apply(scene.Watcher, scene.Watcher.Inventory[1], null);

            Say(scene, "look bob");
            Assert.Equal("Here stands bob, a prime example of a human.\r\nHolding: a short sword (right hand)\r\nCarrying: a rope", Last(scene));

            scene.Watcher.HeldItems.Clear();
            scene.Watcher.Inventory.Clear();
            Say(scene, "look bob");
            Assert.Equal("Here stands bob, a prime example of a human.", Last(scene));
        }

        [Fact]
        public void LookingAtYourselfShowsYourInventoryStyle()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Item("rope"));
            Assert.Equal(scene.Player.DescribeBelongings(), scene.Player.Examine(scene.Player).Split("\r\n").Last());
            Assert.EndsWith("Carrying: a rope", scene.Player.Examine(scene.Player));
        }

        // ---- on the living (D5) ----

        [Fact]
        public void LookDropAndVerbsFindHeldAndWornItems()
        {
            Scene scene = NewScene();
            Wand wand = new Wand { Id = "i.wand", ShortDescription = "wand of missiles", Handles = new List<string> { "wand" }, Plurals = new List<string>(), Properties = new ItemProperties { Hands = 1 }, Uses = 3, MaxUses = 3 };
            Food bread = new Food { Id = "i.bread", ShortDescription = "loaf of bread", Handles = new List<string> { "bread" }, Plurals = new List<string>(), Properties = new ItemProperties { Wearable = true, Slots = new List<string> { "mouth" } }, Uses = 1, MaxUses = 1 };
            scene.Player.Inventory.Add(wand);
            scene.Player.Inventory.Add(bread);

            Say(scene, "wield wand");
            // Food is not wearable: the bread is put on the body by hand to look at the held and worn lists.
            scene.Player.Inventory.Remove(bread); scene.Player.WornItems.Add(bread);
            Assert.Empty(scene.Player.Inventory);

            Say(scene, "zap wand");
            Assert.Contains("You zap the wand of missiles. Nothing happens.", scene.Player.Messages);
            Assert.Equal(2, wand.Uses);
            Assert.Single(scene.Player.HeldItems);

            Say(scene, "look wand");
            Assert.DoesNotContain("There is no wand to look at.", scene.Player.Messages);

            Say(scene, "drop wand");
            Assert.Equal("You are holding a wand of missiles: lower it first.", Last(scene));
            Say(scene, "drop bread");
            Assert.Equal("You are wearing a loaf of bread: remove it first.", Last(scene));
            Assert.Empty(scene.Room.Items);

            Say(scene, "eat bread");
            Assert.Contains("You finish the loaf of bread.", scene.Player.Messages);
            Assert.Empty(scene.Player.WornItems);
        }

        // ---- weight ----

        [Fact]
        public void TheLimitIs6400AndCountsCarriedHeldAndWorn()
        {
            Scene scene = NewScene();
            Assert.Equal(6400, Living.MaxCarriedWeight);
            scene.Player.Inventory.Add(Item("pack", 2000));
            scene.Player.HeldItems.Add(new HeldItem(Item("anvil", 2400, 1), Grip.Right));
            scene.Player.WornItems.Add(Item("plate", 1000, 0, "torso armor"));
            Assert.Equal(5400, scene.Player.CarriedWeight);

            scene.Room.Items.Add(Item("stone", 1000));
            Say(scene, "get stone");
            Assert.Equal("You get stone.", scene.Player.Messages.Last(m => m.StartsWith("You")));
            Assert.Equal(6400, scene.Player.CarriedWeight);

            scene.Room.Items.Add(Item("feather", 1));
            Say(scene, "get feather");
            Assert.Equal("You can't carry any more: a feather is too heavy.", Last(scene));
            Assert.Single(scene.Room.Items);
            Assert.Equal(6400, scene.Player.CarriedWeight);
        }

        [Fact]
        public void GettingSeveralTakesThoseThatFitInOrderAndReportsTheRest()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Item("pack", 5000));
            foreach (int weight in new[] { 800, 700, 600 })
            {
                InventoryItem coin = Item("coin", weight);
                coin.Plurals = new List<string> { "coins" };
                scene.Room.Items.Add(coin);
            }

            Say(scene, "get coins");

            Assert.Equal(6400, scene.Player.CarriedWeight); // the 800 and the 600 fit, the 700 does not
            Assert.Equal(2, scene.Player.Inventory.Count(i => i.ShortDescription == "coin"));
            Assert.Single(scene.Room.Items);
            Assert.Contains("You can't carry any more: a coin is too heavy.", scene.Player.Messages);
            Assert.Contains("You get coin and coin.", scene.Player.Messages);
        }

        [Fact]
        public void AnOverLimitLivingCanPickUpNothingButSearchAndCloneBypassTheLimit()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Item("boulder", 7000)); // over the limit already (bypass paths put it there)
            scene.Room.Items.Add(Item("feather", 1));
            Say(scene, "get feather");
            Assert.Equal("You can't carry any more: a feather is too heavy.", Last(scene));

            // A zero-weight item still fits only when the total is within the limit: the check is total + weight <= 6400.
            Assert.False(new GetCommand().CanCarryMore(scene.Player, Item("feather", 1)));
            Assert.False(new GetCommand().CanCarryMore(scene.Player, Item("air", 0)));

            // Adding to Inventory directly (what a search reward and clone do) is not checked.
            scene.Player.Inventory.Add(Item("big rock", 7000));
            Assert.Equal(14000, scene.Player.CarriedWeight);

            Say(scene, "drop rock");
            Assert.Equal(7000, scene.Player.CarriedWeight);
        }

        [Fact]
        public void ExactlyAtTheLimitIsAllowedAndOneOverIsRefused()
        {
            var living = new EquipmentOnlooker(null);
            living.Inventory.Add(Item("load", 6399));
            Assert.True(new GetCommand().CanCarryMore(living, Item("one", 1)));
            Assert.False(new GetCommand().CanCarryMore(living, Item("two", 2)));
        }

        [Fact]
        public void AnItemWithNoWeightWeighsNothing()
        {
            var living = new EquipmentOnlooker(null);
            living.Inventory.Add(Item("rope"));
            Assert.Equal(0, living.CarriedWeight);
        }

        // ---- an NPC (a Living that is not a Player) is never saved ----

        [Fact]
        public void ANonPlayerLivingEquipsWithoutBeingSaved()
        {
            var npc = new EquipmentOnlooker(null);
            InventoryItem sword = Sword();
            InventoryItem cloak = Item("cloak", 0, 0, "robe");
            npc.Inventory.AddRange(new[] { sword, cloak });
            Assert.True(new WieldCommand().Apply(npc, sword, null).Succeeded);
            Assert.True(new WearCommand().Apply(npc, cloak).Succeeded);
            Assert.Equal("Holding: a short sword (right hand)\r\nWearing: a cloak", npc.DescribeBelongings());
        }

        // ---- an NPC issues the commands through normal command resolution ----

        [Fact]
        public void AnNpcWearsAndWieldsThroughLivingResolveCommand()
        {
            Scene scene = NewScene();
            var npc = new NPC(scene.World) { Id = "n.guard", ShortDescription = "a guard", Race = "human", KnownCommands = new string[0] };
            scene.Room.EnterRoom(npc, "a guard arrives");
            npc.CurrentLocation = scene.Room;
            InventoryItem sword = Sword();
            InventoryItem cloak = Item("cloak", 0, 0, "robe");
            npc.Inventory.AddRange(new[] { sword, cloak });

            foreach (string line in new[] { "wield sword", "wear cloak" })
            {
                ICommand command = npc.ResolveCommand(line);
                Assert.NotNull(command);
                command.DoCommand(npc, command.ParseCommand(npc, line));
            }
            Assert.Equal("Holding: a short sword (right hand)\r\nWearing: a cloak", npc.DescribeBelongings());
            Assert.Contains("a guard wears a cloak.", scene.Player.Messages);
        }

        [Fact]
        public void TheNpcDocumentCarriesTheDominantHand()
        {
            BsonDocument doc = new NPC(null) { Id = "n1", DominantHand = Hand.Left }.ToBsonDocument();
            Assert.Equal(Hand.Left, BsonSerializer.Deserialize<NPC>(doc).DominantHand);
            doc.Remove("DominantHand");
            Assert.Equal(Hand.Right, BsonSerializer.Deserialize<NPC>(doc).DominantHand);
        }
    }
}
