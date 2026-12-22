using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using Xunit;

namespace MUD.Tests
{
    // The item interfaces and the containers (specs/ITEM_KINDS.md): IHoldable, IWearable, IContainer, Torch, Pouch, Knapsack, the weight rules, put and
    // get ... from, the contents line, stored shape and the old name Holdable. No Mongo: fakes only.
    [Collection("World construction")] // deserialising a stored kind needs the class maps a World registers
    public class ContainerTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private class ContainerPlayer : Player
        {
            public readonly List<string> Messages = new List<string>();
            public ContainerPlayer(World world, CommandQueue queue, FakePlayerRepo repo) : base(world, queue, repo) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class ContainerOnlooker : Living
        {
            public readonly List<string> Messages = new List<string>();
            public ContainerOnlooker(World world) : base(world) { ShortDescription = "bob"; Id = "living.bob"; Race = "human"; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class Scene
        {
            public World World;
            public Room Room;
            public ContainerPlayer Player;
            public ContainerOnlooker Watcher;
        }

        private Scene NewScene()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), _clock);
            var room = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            var player = new ContainerPlayer(world, new CommandQueue(_clock), new FakePlayerRepo()) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann", Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(player, "ann arrives");
            player.CurrentLocation = room;
            player.CurrentLocationId = room.Id;
            player.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            var watcher = new ContainerOnlooker(world);
            room.EnterRoom(watcher, "bob arrives");
            watcher.CurrentLocation = room;
            return new Scene { World = world, Room = room, Player = player, Watcher = watcher };
        }

        private static T Named<T>(T item, string name, int weight = 0) where T : InventoryItem
        {
            item.Id = "i." + name.Replace(' ', '-'); item.ShortDescription = name; item.LongDescription = "A " + name + ".";
            item.Handles = new List<string> { name.Split(' ').Last() }; item.Plurals = new List<string>(); item.Weight = (short)weight;
            return item;
        }

        private static Pouch Pouch(string name, int weight, int capacity) { var p = Named(new Pouch(), name, weight); p.Capacity = capacity; return p; }

        private static Knapsack Knapsack(string name, int weight, int capacity) { var k = Named(new Knapsack(), name, weight); k.Capacity = capacity; k.Slots = new List<string> { "back" }; return k; }

        private static InventoryItem Thing(string name, int weight) { return Named(new InventoryItem(), name, weight); }

        private static void Say(Scene scene, string line) { scene.Player.DataReceivedHandler(null, line); }

        private static string Last(Scene scene) { return scene.Player.Messages.Last(); }

        private static BsonArray Discriminator(string last, params string[] between)
        {
            var t = new BsonArray { "Entity", "GameObject", "InventoryItem" };
            foreach (string b in between) { t.Add(b); }
            t.Add(last);
            return t;
        }

        // ---------------------------------------------------------------- the interfaces

        [Fact]
        public void EachClassImplementsExactlyTheInterfacesOfTheSpecTable()
        {
            var table = new (InventoryItem item, bool holdable, bool wearable, bool container, bool usable)[]
            {
                (new InventoryItem(), false, false, false, false), (new Food(), false, false, false, true), (new Wand(), true, false, false, true),
                (new Weapon(), true, false, false, false), (new Shield(), true, false, false, false), (new Torch(), true, false, false, false),
                (new Armor(), false, true, false, false), (new Clothing(), false, true, false, false), (new Pouch(), false, false, true, false),
                (new Knapsack(), false, true, true, false),
            };
            foreach (var row in table)
            {
                Assert.Equal(row.holdable, row.item is IHoldable);
                Assert.Equal(row.wearable, row.item is IWearable);
                Assert.Equal(row.container, row.item is IContainer);
                Assert.Equal(row.usable, row.item is IUsable);
            }
        }

        [Fact]
        public void TheClassHolderIsGoneAndTheTorchAndShieldFixOneHand()
        {
            Assert.Null(typeof(InventoryItem).Assembly.GetType("MUD.Core.GameObjects.Holdable"));
            Assert.Equal(1, new Torch().Hands);
            Assert.Equal(1, new Shield().Hands);
            Assert.Equal(1, new Torch().Owned(new ItemProperties { Hands = 2 }).Hands);
            Assert.True(new Knapsack().Wearable);
            Assert.False(new Pouch() is IWearable);
        }

        [Fact]
        public void HandsAreOwnedByHoldablesAndWearingByWearablesOnly()
        {
            Assert.Equal(0, new Pouch().Owned(new ItemProperties { Hands = 2, Wearable = true, Slots = { "back" } }).Hands);
            Assert.False(new Pouch().Owned(new ItemProperties { Wearable = true, Slots = { "back" } }).Wearable);
            Assert.Equal(new[] { "back" }, new Knapsack().Owned(new ItemProperties { Slots = { "back" } }).Slots);
            Assert.Equal(0, new Knapsack().Owned(new ItemProperties { Hands = 2 }).Hands);
            Assert.False(new Food().Owned(new ItemProperties { Wearable = true }).Wearable);
        }

        // ---------------------------------------------------------------- the weight rules

        [Fact]
        public void ATotalWeightIsTheOwnWeightPlusEverythingInsideAndTheStoredWeightStaysOwn()
        {
            var pack = Knapsack("backpack", 160, 5000);
            pack.Contents.Add(Thing("anvil", 4800));
            Assert.Equal(160, pack.Weight);
            Assert.Equal(4960, pack.TotalWeight);
            Assert.Equal(4800, ((IContainer)pack).ContentsWeight);
            Assert.Equal(400, Thing("dagger", 400).TotalWeight);
        }

        [Fact]
        public void AWeightIsCountedOnceThroughNestedContainersAndIsAnIntBeyondAShort()
        {
            var sack = Knapsack("sack", 160, 100000);
            var pouch = Pouch("pouch", 40, 100000);
            pouch.Contents.Add(Thing("dagger", 400));
            sack.Contents.Add(pouch);
            Assert.Equal(600, sack.TotalWeight);
            for (int i = 0; i < 10; i++) { sack.Contents.Add(Thing("rock " + i, 4000)); }
            Assert.Equal(40600, sack.TotalWeight);
            Assert.True(sack.TotalWeight > short.MaxValue);
        }

        [Fact]
        public void ACarriedKnapsackCountsAllItHoldsOnceAndTheItemsInsideAreNotAlsoCounted()
        {
            var player = NewScene().Player;
            var sack = Knapsack("sack", 160, 5000);
            var pouch = Pouch("pouch", 40, 1000);
            pouch.Contents.Add(Thing("dagger", 400));
            sack.Contents.Add(pouch);
            player.Inventory.Add(sack);
            Assert.Equal(600, player.CarriedWeight);
            Assert.Equal(new InventoryItem[] { sack }, player.ItemsOnPerson());
        }

        [Fact]
        public void AFullBackpackCountsAgainstTheCarryLimitOnGet()
        {
            Scene scene = NewScene();
            var pack = Knapsack("backpack", 160, 4800);
            pack.Contents.Add(Thing("anvil", 4800));
            scene.Player.Inventory.Add(pack);
            Assert.Equal(4960, scene.Player.CarriedWeight);
            var rock = Thing("rock", 1500);
            scene.Room.Items.Add(rock);
            Assert.False(new GetCommand().CanCarryMore(scene.Player, rock));
            Say(scene, "get rock");
            Assert.Equal("You can't carry any more: a rock is too heavy.", Last(scene));
            Assert.Contains(rock, scene.Room.Items);
        }

        [Fact]
        public void AContainerOffTheFloorIsCheckedWithAllItHolds()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Thing("rock", 1500));
            var heavy = Knapsack("backpack", 160, 4800);
            heavy.Contents.Add(Thing("anvil", 4800));
            var light = Knapsack("satchel", 160, 4800);
            light.Contents.Add(Thing("ingot", 4000));
            scene.Room.Items.Add(heavy);
            scene.Room.Items.Add(light);
            Say(scene, "get backpack");
            Assert.Contains(heavy, scene.Room.Items);
            Say(scene, "get satchel");
            Assert.Contains(light, scene.Player.Inventory);
            Assert.Equal(5660, scene.Player.CarriedWeight);
        }

        // ---------------------------------------------------------------- the rules of adding

        [Fact]
        public void CapacityLimitsTheContentsAndEqualIsAllowed()
        {
            var pouch = Pouch("pouch", 40, 800);
            Assert.Equal(ContainerAddResult.Added, ((IContainer)pouch).Add(Thing("dagger", 400)));
            Assert.Equal(ContainerAddResult.Added, ((IContainer)pouch).Add(Thing("rope", 300)));
            Assert.Equal(ContainerAddResult.TooHeavy, ((IContainer)pouch).Add(Thing("hammer", 500)));
            Assert.Equal(ContainerAddResult.Added, ((IContainer)pouch).Add(Thing("nail", 100)));
            Assert.Equal(3, pouch.Contents.Count);
            Assert.Equal(800, ((IContainer)pouch).ContentsWeight);
            Assert.Equal(ContainerAddResult.TooHeavy, ((IContainer)pouch).Add(Thing("pin", 1)));
        }

        [Fact]
        public void TheContainersOwnWeightIsNotPartOfTheCapacity()
        {
            var pouch = Pouch("pouch", 9000, 100);
            Assert.Equal(ContainerAddResult.Added, ((IContainer)pouch).Add(Thing("coin", 100)));
        }

        [Fact]
        public void CapacityZeroHoldsNothingExceptAnItemOfNoWeight()
        {
            var pouch = Pouch("pouch", 40, 0);
            Assert.Equal(ContainerAddResult.TooHeavy, ((IContainer)pouch).Add(Thing("feather", 1)));
            Assert.Equal(ContainerAddResult.Added, ((IContainer)pouch).Add(Thing("thought", 0)));
        }

        [Fact]
        public void ANestedContainerCountsWithAllItHoldsTowardTheOuterCapacity()
        {
            var sack = Knapsack("sack", 160, 1000);
            var inner = Pouch("pouch", 40, 1000);
            inner.Contents.Add(Thing("dagger", 400));
            Assert.Equal(ContainerAddResult.Added, ((IContainer)sack).Add(inner));
            var second = Pouch("second", 100, 1000); second.Contents.Add(Thing("ingot", 500));
            Assert.Equal(ContainerAddResult.TooHeavy, ((IContainer)sack).Add(second));   // 440 + 600 = 1040
            var third = Pouch("third", 60, 1000); third.Contents.Add(Thing("ingot", 500));
            Assert.Equal(ContainerAddResult.Added, ((IContainer)sack).Add(third));        // 440 + 560 = 1000
        }

        [Fact]
        public void AContainerCannotBePutInsideItselfOrInsideSomethingItContains()
        {
            var outer = Pouch("outer", 40, 5000);
            var inner = Pouch("inner", 40, 5000);
            var deepest = Pouch("deepest", 40, 5000);
            ((IContainer)outer).Add(inner);
            ((IContainer)inner).Add(deepest);
            Assert.Equal(ContainerAddResult.InsideItself, ((IContainer)outer).Add(outer));
            Assert.Equal(ContainerAddResult.InsideWhatItHolds, ((IContainer)inner).Add(outer));
            Assert.Equal(ContainerAddResult.InsideWhatItHolds, ((IContainer)deepest).Add(outer));
            Assert.Empty(deepest.Contents);
            Assert.True(((IContainer)outer).Holds(deepest));
            Assert.False(((IContainer)deepest).Holds(outer));
        }

        [Fact]
        public void AnInterfaceThatDeclaresOnlyContentsAndCapacityIsEnoughForARoomLater()
        {
            string[] declared = typeof(IContainer).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { "Capacity", "Contents" }, declared.Where(n => n == "Capacity" || n == "Contents").ToArray());
            Assert.DoesNotContain("Weight", declared);
        }

        // ---------------------------------------------------------------- contents are not accessible

        [Fact]
        public void ContentsAreNotOnThePersonNotMatchedAndSupplyNoCommands()
        {
            Scene scene = NewScene();
            var wand = Named(new Wand(), "wand of missiles", 10); wand.Uses = 3; wand.MaxUses = 3; wand.Hands = 1; wand.Handles = new List<string> { "wand" };
            var bread = Named(new Food(), "loaf of bread", 10); bread.Uses = 1; bread.MaxUses = 1; bread.Handles = new List<string> { "bread" };
            var plate = Named(new Armor(), "plate", 10); plate.Slots = new List<string> { "torso armor" }; plate.Handles = new List<string> { "plate" };
            var pack = Knapsack("pack", 160, 5000);
            pack.Contents.AddRange(new InventoryItem[] { wand, bread, plate });
            scene.Player.Inventory.Add(pack);

            Assert.DoesNotContain(wand, scene.Player.ItemsOnPerson());
            Assert.False(scene.Player.IsOnPerson(wand));
            Assert.Empty(scene.Player.MatchObjects("wand"));
            Assert.Empty(scene.Player.MatchObjects("bread"));
            Assert.Null(scene.Player.GetItemCommandSource().GetCommandFromInput("zap wand"));

            Say(scene, "zap wand");
            Say(scene, "wield wand");
            Assert.Equal("You aren't carrying any wand to wield.", Last(scene));
            Say(scene, "wear plate");
            Assert.Equal("You aren't carrying any plate to wear.", Last(scene));
            Say(scene, "eat bread");
            Assert.Equal(3, pack.Contents.Count);
            Assert.Empty(scene.Player.HeldItems);
            Assert.Empty(scene.Player.WornItems);
            Say(scene, "look wand");
            Assert.Equal("There is no wand to look at.", Last(scene));
            Say(scene, "drop wand");
            Assert.Equal("You don't have any wand to drop.", Last(scene));
        }

        [Fact]
        public void ArmorInsideAPackAddsNothingInCombatAndAWornKnapsackProtectsNothing()
        {
            Scene scene = NewScene();
            var plate = Named(new Armor(), "plate", 10); plate.Covers = new List<string> { "torso" }; plate.Armor = 90;
            var pack = Knapsack("pack", 160, 5000);
            pack.Contents.Add(plate);
            scene.Player.WornItems.Add(pack);
            Assert.DoesNotContain(plate, scene.Player.ItemsOnPerson());
            Assert.Single(scene.Player.ItemsOnPerson());
            Assert.Empty(scene.Player.WornItems.Where(i => i.Kind == Armor.KindName));
        }

        // ---------------------------------------------------------------- put

        [Fact]
        public void PutAndGetFromRoundTripWithASave()
        {
            Scene scene = NewScene();
            var pouch = Pouch("pouch", 40, 800);
            scene.Player.Inventory.Add(pouch);
            scene.Player.Inventory.Add(Thing("dagger", 400));

            Say(scene, "put dagger in pouch");
            Assert.Equal("You put dagger in pouch.", Last(scene));
            Assert.Contains("ann puts dagger in pouch.", scene.Watcher.Messages);
            Assert.Equal(new[] { "pouch" }, scene.Player.Inventory.Select(i => i.ShortDescription));
            Assert.Equal("dagger", Assert.Single(pouch.Contents).ShortDescription);

            // The container is part of the player's document: write it, read it back.
            var loaded = BsonSerializer.Deserialize<Player>(scene.Player.ToBsonDocument());
            var loadedPouch = Assert.IsType<Pouch>(Assert.Single(loaded.Inventory));
            Assert.Equal("dagger", Assert.Single(loadedPouch.Contents).ShortDescription);
            Assert.Equal((40, 800, 440), ((int)loadedPouch.Weight, loadedPouch.Capacity, loadedPouch.TotalWeight));

            Say(scene, "look pouch");
            Assert.Equal("A pouch.\r\nIt contains: dagger.", Last(scene));
            Say(scene, "get dagger from pouch");
            Assert.Equal("You get dagger from pouch.", Last(scene));
            Assert.Contains("ann gets dagger from pouch.", scene.Watcher.Messages);
            Assert.Empty(pouch.Contents);
            Assert.Equal(2, scene.Player.Inventory.Count);
            Say(scene, "look pouch");
            Assert.Equal("A pouch.\r\nIt is empty.", Last(scene));
            var reloaded = BsonSerializer.Deserialize<Player>(scene.Player.ToBsonDocument());
            Assert.Empty(Assert.IsType<Pouch>(reloaded.Inventory.First(i => i is Pouch)).Contents);
        }

        [Fact]
        public void PutAndGetFromDoNotChangeTheCarriedWeightAndNeverCheckTheCarryLimit()
        {
            Scene scene = NewScene();
            var pack = Knapsack("pack", 160, 6000);
            scene.Player.Inventory.Add(pack);
            scene.Player.Inventory.Add(Thing("anvil", 6000));
            Assert.Equal(6160, scene.Player.CarriedWeight);
            Say(scene, "put anvil in pack");
            Assert.Equal(6160, scene.Player.CarriedWeight);
            Say(scene, "get anvil from pack");
            Assert.Equal("You get anvil from pack.", Last(scene));
            Assert.Equal(6160, scene.Player.CarriedWeight);
        }

        [Fact]
        public void PutFindsTheContainerAmongHeldAndWornItemsToo()
        {
            Scene scene = NewScene();
            var pack = Knapsack("pack", 160, 800);
            scene.Player.WornItems.Add(pack);
            scene.Player.Inventory.Add(Thing("dagger", 400));
            Say(scene, "put dagger in pack");
            Assert.Equal("You put dagger in pack.", Last(scene));
            Assert.Single(pack.Contents);
        }

        [Fact]
        public void EveryPutRefusalHasItsOwnSentence()
        {
            Scene scene = NewScene();
            var pouch = Pouch("pouch", 40, 500);
            var sword = Thing("sword", 400);
            var brick = Thing("brick", 300);
            var held = Named(new Torch(), "torch", 10);
            var worn = Named(new Clothing(), "robe", 10); worn.Slots = new List<string> { "torso" };
            scene.Player.Inventory.AddRange(new InventoryItem[] { pouch, sword, brick, Thing("rock", 1) });
            scene.Player.HeldItems.Add(new HeldItem(held, Grip.Right));
            scene.Player.WornItems.Add(worn);

            Say(scene, "put");
            Assert.Equal("Put what? Syntax: put <object> in <container>", Last(scene));
            Say(scene, "put sword");
            Assert.Equal("Put what? Syntax: put <object> in <container>", Last(scene));
            Say(scene, "put dragon in pouch");
            Assert.Equal("You don't have any dragon to put away.", Last(scene));
            Say(scene, "put torch in pouch");
            Assert.Equal("You are holding a torch: lower it first.", Last(scene));
            Say(scene, "put robe in pouch");
            Assert.Equal("You are wearing a robe: remove it first.", Last(scene));
            Say(scene, "put sword in sack");
            Assert.Equal("You don't have any sack to put things in.", Last(scene));
            Say(scene, "put sword in brick");
            Assert.Equal("You can't put anything in brick: it is not a container.", Last(scene));
            Say(scene, "put pouch in pouch");
            Assert.Equal("You can't put pouch inside itself.", Last(scene));
            Say(scene, "put sword in pouch");
            Assert.Equal("You put sword in pouch.", Last(scene));
            Say(scene, "put brick in pouch");
            Assert.Equal("pouch can't hold brick: it would hold more than its capacity.", Last(scene));
            Assert.Contains(brick, scene.Player.Inventory);
            Assert.Equal(new[] { "sword" }, pouch.Contents.Select(i => i.ShortDescription));
        }

        [Fact]
        public void AContainerCannotBePutInsideWhatItContainsThroughTheCommandsOnlyByItself()
        {
            // What is inside a container is not found by name, so only "inside itself" can be typed; the other case is the model's (IContainer.Add above).
            Scene scene = NewScene();
            var outer = Pouch("outer pouch", 40, 5000);
            var inner = Pouch("inner pouch", 40, 5000);
            ((IContainer)outer).Add(inner);
            scene.Player.Inventory.Add(outer);
            Say(scene, "put inner in outer");
            Assert.Equal("You don't have any inner to put away.", Last(scene));
        }

        [Fact]
        public void PutMovesEveryMatchInTurnAndRefusesThoseThatDoNotFit()
        {
            Scene scene = NewScene();
            var pouch = Pouch("pouch", 40, 250);
            scene.Player.Inventory.Add(pouch);
            scene.Player.Inventory.Add(Named(new InventoryItem(), "iron coin", 100));
            scene.Player.Inventory.Add(Named(new InventoryItem(), "iron coin", 100));
            scene.Player.Inventory.Add(Named(new InventoryItem(), "iron coin", 100));
            Say(scene, "put coin in pouch");
            Assert.Equal(2, pouch.Contents.Count);
            Assert.Contains("pouch can't hold iron coin: it would hold more than its capacity.", scene.Player.Messages);
            Assert.Equal(2, scene.Player.Inventory.Count);
        }

        [Fact]
        public void APouchInsideAKnapsackCountsOnceAndTheDaggerIsFoundOnlyAfterTheyAreTakenOut()
        {
            Scene scene = NewScene();
            var sack = Knapsack("knapsack", 160, 1000);
            var pouch = Pouch("pouch", 40, 1000);
            pouch.Contents.Add(Thing("dagger", 400));
            scene.Player.Inventory.Add(sack);
            scene.Player.Inventory.Add(pouch);
            Assert.Equal(600, scene.Player.CarriedWeight);
            Say(scene, "put pouch in knapsack");
            Assert.Equal("You put pouch in knapsack.", Last(scene));
            Assert.Equal(600, scene.Player.CarriedWeight);
            Assert.Empty(scene.Player.MatchObjects("dagger"));
            Say(scene, "get dagger from knapsack");
            Assert.Equal("There is no dagger in knapsack.", Last(scene));
            Say(scene, "look knapsack");
            Assert.Equal("A knapsack.\r\nIt contains: pouch.", Last(scene));
            Say(scene, "get pouch from knapsack");
            Say(scene, "get dagger from pouch");
            Assert.Equal("You get dagger from pouch.", Last(scene));
        }

        // ---------------------------------------------------------------- get ... from

        [Fact]
        public void EveryGetFromRefusalHasItsOwnSentenceAndGetKeepsItsMeaningForTheRoom()
        {
            Scene scene = NewScene();
            var pouch = Pouch("pouch", 40, 800);
            var brick = Thing("brick", 300);
            pouch.Contents.Add(Thing("dagger", 400));
            scene.Player.Inventory.AddRange(new InventoryItem[] { pouch, brick });
            scene.Room.Items.Add(Thing("rope", 10));

            Say(scene, "get");
            Assert.Equal("Get what? Syntax: get <object>", Last(scene));
            Say(scene, "get dagger from");
            Assert.Equal("Get what from what? Syntax: get <object> from <container>", Last(scene));
            Say(scene, "get from pouch");
            Assert.Equal("Get what from what? Syntax: get <object> from <container>", Last(scene));
            Say(scene, "get dagger from sack");
            Assert.Equal("You don't have any sack to get things from.", Last(scene));
            Say(scene, "get dagger from brick");
            Assert.Equal("You can't get anything from brick: it is not a container.", Last(scene));
            Say(scene, "get sword from pouch");
            Assert.Equal("There is no sword in pouch.", Last(scene));
            Say(scene, "get rope");
            Assert.Equal("You get rope.", Last(scene));
            Assert.Single(pouch.Contents);
        }

        [Fact]
        public void GetFromAnEmptyContainerSaysThereIsNothingInIt()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Pouch("pouch", 40, 800));
            Say(scene, "get dagger from pouch");
            Assert.Equal("There is no dagger in pouch.", Last(scene));
        }

        [Fact]
        public void GetFromTakesOnlyDirectContentsAndAllMatches()
        {
            Scene scene = NewScene();
            var sack = Knapsack("sack", 160, 5000);
            var pouch = Pouch("pouch", 40, 5000);
            pouch.Contents.Add(Thing("dagger", 400));
            sack.Contents.Add(pouch);
            sack.Contents.Add(Named(new InventoryItem(), "iron coin", 1));
            sack.Contents.Add(Named(new InventoryItem(), "iron coin", 1));
            scene.Player.Inventory.Add(sack);
            Say(scene, "get dagger from sack");
            Assert.Equal("There is no dagger in sack.", Last(scene));
            Say(scene, "get coin from sack");
            Assert.Equal("You get iron coin and iron coin from sack.", Last(scene));
            Assert.Equal(new[] { pouch }, sack.Contents);
            Assert.Equal(3, scene.Player.Inventory.Count);
        }

        // ---------------------------------------------------------------- looking

        [Fact]
        public void LookingAtAContainerListsItsDirectContentsAndNamesAnInnerContainerWithoutOpeningIt()
        {
            Scene scene = NewScene();
            var sack = Knapsack("sack", 160, 5000);
            var pouch = Pouch("pouch", 40, 5000);
            pouch.Contents.Add(Thing("dagger", 400));
            sack.Contents.Add(pouch);
            sack.Contents.Add(Thing("rope", 10));
            sack.Contents.Add(Thing("coin", 1));
            scene.Room.Items.Add(sack);   // a container on the floor can be looked at too
            Say(scene, "look sack");
            Assert.Equal("A sack.\r\nIt contains: pouch, rope and coin.", Last(scene));
            Say(scene, "look rope");
            Assert.Equal("There is no rope to look at.", Last(scene));
            Assert.DoesNotContain("dagger", Last(scene));
            scene.Room.Items.Remove(sack);
            Assert.Equal("A thing.", Thing("thing", 1).Examine(scene.Player));
        }

        [Fact]
        public void TheBelongingsAndTheInventoryNameAContainerOnlyAndHelpTextsMentionTheNewSyntax()
        {
            Scene scene = NewScene();
            var pouch = Pouch("pouch", 40, 800);
            pouch.Contents.Add(Thing("dagger", 400));
            scene.Player.Inventory.Add(pouch);
            Assert.Equal("Carrying: a pouch", scene.Player.DescribeBelongings());
            Assert.Contains("get <object> from <container>", new GetCommand().HelpText);
            Assert.Contains("put <object> in <container>", new PutCommand().HelpText);
        }

        // ---------------------------------------------------------------- stored shape

        [Fact]
        public void APouchAndAKnapsackRoundTripGoldenDocumentsWithNestedItemsAndTheirOwnDiscriminators()
        {
            var dagger = new BsonDocument { { "_id", "i.dagger" }, { "ShortDescription", "dagger" }, { "behaviors", new BsonArray() }, { "weight", 400 }, { "hands", 1 }, { "_t", Discriminator("Weapon") } };
            var pouch = new BsonDocument
            {
                { "_id", "i.pouch" }, { "ShortDescription", "pouch" }, { "behaviors", new BsonArray() }, { "weight", 40 }, { "capacity", 800 },
                { "contents", new BsonArray { dagger } }, { "_t", Discriminator("Pouch") },
            };
            var sack = new BsonDocument
            {
                { "_id", "i.sack" }, { "ShortDescription", "knapsack" }, { "behaviors", new BsonArray() }, { "weight", 160 }, { "wearable", true },
                { "slots", new BsonArray { "back" } }, { "capacity", 4800 }, { "contents", new BsonArray { pouch } }, { "_t", Discriminator("Knapsack") },
            };
            var loaded = Assert.IsType<Knapsack>(BsonSerializer.Deserialize<InventoryItem>(sack));
            var loadedPouch = Assert.IsType<Pouch>(Assert.Single(loaded.Contents));
            var loadedDagger = Assert.IsType<Weapon>(Assert.Single(loadedPouch.Contents));
            Assert.Equal((4800, 600), (loaded.Capacity, loaded.TotalWeight));
            Assert.Equal(1, loadedDagger.Hands);
            BsonDocument back = loaded.ToBsonDocument(typeof(InventoryItem));
            foreach (BsonElement e in sack.Where(e => e.Name != "_id" && e.Name != "_t" && e.Name != "contents")) { Assert.Equal(e.Value, back[e.Name]); }
            BsonDocument backPouch = back["contents"].AsBsonArray.Single().AsBsonDocument;
            Assert.Equal("Pouch", backPouch["_t"].AsString);   // a nested item is written with the class name under InventoryItem, its own discriminator
            Assert.Equal(800, backPouch["capacity"].AsInt32);
            Assert.Equal("Weapon", backPouch["contents"].AsBsonArray.Single()["_t"].AsString);
            foreach (BsonElement e in dagger.Where(e => e.Name != "_id" && e.Name != "_t")) { Assert.Equal(e.Value, backPouch["contents"].AsBsonArray.Single()[e.Name]); }
        }

        [Fact]
        public void AnEmptyContainerStoresNeitherContentsNorACapacityOfZero_AndOldDocumentsWithoutThemLoadEmpty()
        {
            BsonDocument doc = new Pouch { Weight = 40 }.ToBsonDocument();
            Assert.False(doc.Contains("contents"));
            Assert.False(doc.Contains("capacity"));
            var old = Assert.IsType<Pouch>(BsonSerializer.Deserialize<InventoryItem>(new BsonDocument { { "_id", "i.p" }, { "behaviors", new BsonArray() }, { "_t", Discriminator("Pouch") } }));
            Assert.Empty(old.Contents);
            Assert.Equal(0, old.Capacity);
            Assert.False(new Pouch().ToBsonDocument().Contains("wearable"));
            Assert.True(new Knapsack().ToBsonDocument()["wearable"].AsBoolean);
        }

        [Fact]
        public void ATorchRoundTripsAGoldenDocument()
        {
            var golden = new BsonDocument { { "_id", "i.torch" }, { "ShortDescription", "torch" }, { "behaviors", new BsonArray() }, { "weight", 100 }, { "hands", 1 }, { "_t", Discriminator("Torch") } };
            var item = Assert.IsType<Torch>(BsonSerializer.Deserialize<InventoryItem>(golden));
            BsonDocument back = item.ToBsonDocument();
            foreach (BsonElement e in golden.Where(e => e.Name != "_id" && e.Name != "_t")) { Assert.Equal(e.Value, back[e.Name]); }
        }

        [Fact]
        public void AContainerInsideAPlayersDocumentRoundTrips()
        {
            Scene scene = NewScene();
            var sack = Knapsack("sack", 160, 5000);
            var pouch = Pouch("pouch", 40, 1000);
            pouch.Contents.Add(Thing("dagger", 400));
            sack.Contents.Add(pouch);
            scene.Player.WornItems.Add(sack);
            BsonDocument doc = scene.Player.ToBsonDocument();
            var loaded = BsonSerializer.Deserialize<Player>(doc);
            var loadedSack = Assert.IsType<Knapsack>(Assert.Single(loaded.WornItems));
            Assert.Equal("dagger", Assert.Single(Assert.IsType<Pouch>(Assert.Single(loadedSack.Contents)).Contents).ShortDescription);
            Assert.Equal(600, loaded.CarriedWeight);
        }

        [Fact]
        public void NestingTwentyContainersDeepRoundTripsThroughTheDriver()
        {
            const int depth = 20;
            Pouch outermost = Pouch("level 0", 1, 100000);
            Pouch at = outermost;
            for (int i = 1; i < depth; i++) { Pouch next = Pouch("level " + i, 1, 100000); at.Contents.Add(next); at = next; }
            at.Contents.Add(Thing("dagger", 400));
            var loaded = Assert.IsType<Pouch>(BsonSerializer.Deserialize<InventoryItem>(outermost.ToBsonDocument(typeof(InventoryItem))));
            Assert.Equal(depth + 400, loaded.TotalWeight);   // one weight unit per container, plus the dagger, each counted once
        }

        // ---------------------------------------------------------------- the old name Holdable

        [Fact]
        public void AStoredPlainHoldableLoadsAsATorchAndSavesAsATorch()
        {
            NewScene();   // registers the class maps and the alias
            var old = new BsonDocument { { "_id", "i.lamp" }, { "ShortDescription", "a lamp" }, { "behaviors", new BsonArray() }, { "weight", 100 }, { "hands", 1 }, { "_t", Discriminator("Holdable") } };
            var item = Assert.IsType<Torch>(BsonSerializer.Deserialize<InventoryItem>(old));
            Assert.Equal((100, 1), ((int)item.Weight, (int)item.Hands));
            Assert.Equal("Torch", item.ToBsonDocument(typeof(InventoryItem))["_t"].AsString);
        }

        [Fact]
        public void AStoredWeaponThatListsHoldableInTheMiddleLoadsAsAWeaponAndSavesWithoutIt()
        {
            NewScene();
            var old = new BsonDocument { { "_id", "i.sabre" }, { "ShortDescription", "a sabre" }, { "behaviors", new BsonArray() }, { "weight", 400 }, { "hands", 1 }, { "_t", Discriminator("Weapon", "Holdable") } };
            var item = Assert.IsType<Weapon>(BsonSerializer.Deserialize<InventoryItem>(old));
            Assert.Equal(1, item.Hands);
            Assert.Equal("Weapon", item.ToBsonDocument(typeof(InventoryItem))["_t"].AsString);
        }

        [Fact]
        public void APlayerDocumentWithAnOldHoldableLoads()
        {
            NewScene();
            var held = new BsonDocument { { "_id", "i.lamp" }, { "ShortDescription", "a lamp" }, { "behaviors", new BsonArray() }, { "hands", 1 }, { "_t", Discriminator("Holdable") } };
            var doc = new Player(null, null, null) { Id = "p.old", PlayerName = "old" }.ToBsonDocument();
            doc["Inventory"] = new BsonArray { held };
            var loaded = BsonSerializer.Deserialize<Player>(doc);
            Assert.IsType<Torch>(Assert.Single(loaded.Inventory));
        }

        // ---------------------------------------------------------------- the template kinds

        [Theory]
        [InlineData("torch", typeof(Torch))]
        [InlineData("pouch", typeof(Pouch))]
        [InlineData("knapsack", typeof(Knapsack))]
        public void TheNewKindWordsMakeTheirClasses(string kind, Type expected)
        {
            Assert.Equal(expected, InventoryItem.Create(kind).GetType());
            Assert.Equal(kind, InventoryItem.KindOfClass(expected.Name));
            Assert.Null(ItemTemplateRules.CheckKind(kind));
            Assert.Null(InventoryItem.Create("holdable"));
            Assert.Equal(new[] { "food", "wand", "weapon", "shield", "torch", "armor", "clothing", "pouch", "knapsack", "coins" }, InventoryItem.Kinds);
        }

        [Fact]
        public void AContainerTemplateMakesAnEmptyContainerWithItsCapacityAndSlots()
        {
            var pouch = Assert.IsType<Pouch>(new ItemTemplate { Id = "t.p", Short = "a pouch", Long = "l", Kind = "pouch", Weight = 40, Capacity = 800, Hands = 2, Slots = { "back" }, Wearable = true }.ToItem());
            Assert.Equal((40, 800, 0, false), ((int)pouch.Weight, pouch.Capacity, pouch.Contents.Count, pouch.Properties.Wearable));
            Assert.Empty(pouch.Properties.Slots);
            Assert.Equal(0, pouch.Properties.Hands);
            var sack = Assert.IsType<Knapsack>(new ItemTemplate { Id = "t.k", Short = "a knapsack", Long = "l", Kind = "knapsack", Weight = 160, Capacity = 4800, Slots = { "back" } }.ToItem());
            Assert.Equal((160, 4800, true), ((int)sack.Weight, sack.Capacity, sack.Wearable));
            Assert.Equal(new[] { "back" }, sack.Slots);
            Assert.Empty(sack.Contents);
        }

        [Fact]
        public void ACapacityIsStoredOnlyForAContainerTemplateAndAKnapsackTemplateStoresItsSlots()
        {
            Assert.Equal(800, new ItemTemplate { Id = "t.p", Area = "t", Kind = "pouch", Capacity = 800 }.ToDefinitionDocument()["capacity"].AsInt32);
            Assert.False(new ItemTemplate { Id = "t.s", Area = "t", Kind = "weapon", Hands = 1, Capacity = 800 }.ToDefinitionDocument().Contains("capacity"));
            Assert.False(new ItemTemplate { Id = "t.n", Area = "t" }.ToDefinitionDocument().Contains("capacity"));
            BsonDocument knap = new ItemTemplate { Id = "t.k", Area = "t", Kind = "knapsack", Capacity = 5, Wearable = true, Slots = { "back" }, Hands = 1 }.ToDefinitionDocument();
            Assert.Equal(new[] { "back" }, knap["slots"].AsBsonArray.Select(v => v.AsString));
            Assert.True(knap["wearable"].AsBoolean);
            Assert.False(knap.Contains("hands"));
            Assert.Equal(5, knap["capacity"].AsInt32);
        }

        [Fact]
        public void TheCapacityRuleRefusesANegativeCapacity()
        {
            Assert.Equal("capacity cannot be negative.", ItemTemplateRules.CheckCapacity(-1));
            Assert.Null(ItemTemplateRules.CheckCapacity(0));
            Assert.Null(ItemTemplateRules.CheckCapacity(1));
        }
    }
}
