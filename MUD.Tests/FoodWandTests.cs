using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Events;
using MUD.Core.GameObjects;
using Xunit;
using MUD.Core.Behaviors;

namespace MUD.Tests
{
    // Food and Wand as item types (UsableItem) with the eat and zap commands and the item.used event. Everything runs on fakes; there is no Mongo.
    [Collection("World construction")] // World registers BSON class maps; constructing it in parallel races
    public class FoodWandTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private class FoodWandPlayer : Player
        {
            public readonly List<string> Messages = new List<string>();
            public FoodWandPlayer(World world, CommandQueue queue, FakePlayerRepo repo) : base(world, queue, repo) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class Watcher : Living
        {
            public readonly List<string> Messages = new List<string>();
            public Watcher(World world) : base(world) { ShortDescription = "bob"; Id = "living.bob"; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class Scene
        {
            public World World;
            public Room Room;
            public FoodWandPlayer Player;
            public Watcher Watcher;
            public FakePlayerRepo Repo;
        }

        private Scene NewScene()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), _clock);
            var room = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            var repo = new FakePlayerRepo();
            var player = new FoodWandPlayer(world, new CommandQueue(_clock), repo) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann", KnownCommands = new string[0] };
            room.EnterRoom(player, "ann arrives");
            player.CurrentLocation = room;
            player.CurrentLocationId = room.Id;
            player.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            var watcher = new Watcher(world);
            room.EnterRoom(watcher, "bob arrives");
            watcher.CurrentLocation = room;
            return new Scene { World = world, Room = room, Player = player, Watcher = watcher, Repo = repo };
        }

        private static Food Bread(int servings)
        {
            return new Food { Id = "i.bread", ShortDescription = "loaf of bread", Handles = new List<string> { "bread" }, Plurals = new List<string>(), Uses = servings, MaxUses = Math.Max(servings, 3) };
        }

        private static Wand WandOf(int current, int max)
        {
            return new Wand { Id = "i.wand", ShortDescription = "wand of missiles", Handles = new List<string> { "wand" }, Plurals = new List<string>(), Uses = current, MaxUses = max };
        }

        private class Recorder : IEventObserver
        {
            public List<GameEvent> Seen = new List<GameEvent>();
            public void Observe(GameEvent gameEvent) { Seen.Add(gameEvent); }
        }

        private class Resolver : IEventHandlerResolver
        {
            public readonly Dictionary<string, IEventHandler> ByKey = new Dictionary<string, IEventHandler>();
            public bool TryResolve(string module, string type, out IEventHandler handler) { return ByKey.TryGetValue(module + "/" + type, out handler); }
        }

        private class Effect : IEventHandler
        {
            private readonly Action<EventDelivery> _action;
            public Effect(Action<EventDelivery> action) { _action = action; }
            public void Handle(EventDelivery delivery) { _action(delivery); }
        }

        // ---- storage ----

        [Fact]
        public void FoodAndWandSurviveSerializeAndDeserializeAsTheirOwnTypes()
        {
            var reloadedBread = BsonSerializer.Deserialize<InventoryItem>(Bread(2).ToBsonDocument(typeof(InventoryItem)));
            var reloadedWand = BsonSerializer.Deserialize<InventoryItem>(WandOf(4, 7).ToBsonDocument(typeof(InventoryItem)));

            Assert.Equal(2, Assert.IsType<Food>(reloadedBread).Uses);
            Assert.Equal(4, Assert.IsType<Wand>(reloadedWand).Uses);
            Assert.Equal(7, ((Wand)reloadedWand).MaxUses);
        }

        [Fact]
        public void TheStoredShapeIsFlatUsesAndMaxUsesAndAnOrdinaryItemHasNone()
        {
            BsonDocument stored = WandOf(4, 7).ToBsonDocument(typeof(InventoryItem));
            Assert.Equal(4, stored["uses"].AsInt32);
            Assert.Equal(7, stored["maxUses"].AsInt32);
            // The discriminator names the class: the last name of the hierarchy (the whole chain once the Entity root class map is registered by a World).
            BsonValue discriminator = stored["_t"];
            Assert.Equal("Wand", discriminator.IsBsonArray ? discriminator.AsBsonArray.Last().AsString : discriminator.AsString);

            BsonDocument ordinary = new InventoryItem { Id = "i.x", ShortDescription = "x" }.ToBsonDocument(typeof(InventoryItem));
            Assert.False(ordinary.Contains("uses"));
            Assert.False(ordinary.Contains("maxUses"));
        }

        [Fact]
        public void BothBehaviorsAreGoneFromTheSharedRegistry()
        {
            Assert.False(InProcessBehaviorRegistry.Shared.TryResolve("food", "Food", out _));
            Assert.False(InProcessBehaviorRegistry.Shared.TryResolve("wand", "Wand", out _));
        }

        // ---- eating ----

        [Fact]
        public void EatingUsesAServingAndTellsThePlayerAndTheRoom()
        {
            Scene scene = NewScene();
            Food bread = Bread(3);
            scene.Player.Inventory.Add(bread);

            scene.Player.DataReceivedHandler(null, "eat bread");

            Assert.Equal(2, bread.Uses);
            Assert.Contains("You eat some of the loaf of bread.", scene.Player.Messages);
            Assert.Contains("ann eats some of the loaf of bread.", scene.Watcher.Messages);
            Assert.DoesNotContain("ann eats some of the loaf of bread.", scene.Player.Messages);
            Assert.DoesNotContain("Command not recognized.", scene.Player.Messages);
            Assert.Contains(bread, scene.Player.Inventory);
        }

        [Fact]
        public void EatingTheLastServingRemovesTheItemAndSavesThePlayer()
        {
            Scene scene = NewScene();
            Food bread = Bread(1);
            scene.Player.Inventory.Add(bread);

            scene.Player.DataReceivedHandler(null, "eat bread");

            Assert.Empty(scene.Player.Inventory);
            Assert.Contains("You eat some of the loaf of bread.", scene.Player.Messages);
            Assert.Contains("You finish the loaf of bread.", scene.Player.Messages);
            BsonDocument stored = scene.Repo.Docs["p.ann"];
            Assert.Empty(stored["Inventory"].AsBsonArray);
        }

        [Fact]
        public void FoodWithNoServingsLeftStaysAndSaysThereIsNothingLeft()
        {
            Scene scene = NewScene();
            Food bread = Bread(0);
            scene.Player.Inventory.Add(bread);

            scene.Player.DataReceivedHandler(null, "eat bread");

            Assert.Contains("There is nothing left of the loaf of bread.", scene.Player.Messages);
            Assert.Contains(bread, scene.Player.Inventory);
            Assert.Equal(0, bread.Uses);
            Assert.Empty(scene.Watcher.Messages);
        }

        [Fact]
        public void EatWithoutAnObjectAsksWhat()
        {
            Scene scene = NewScene();
            Food bread = Bread(2);
            scene.Player.Inventory.Add(bread);

            scene.Player.DataReceivedHandler(null, "eat");

            Assert.Contains("Eat what? Syntax: eat <object>", scene.Player.Messages);
            Assert.Equal(2, bread.Uses);
        }

        [Fact]
        public void EatingSomethingNotHeldOrNotFoodSaysYouAreNotCarryingIt()
        {
            Scene scene = NewScene();
            Food floor = Bread(3);
            floor.Handles = new List<string> { "cheese" };
            scene.Room.Items.Add(floor);                 // on the floor, not on the person
            Wand wand = WandOf(2, 2);
            scene.Player.Inventory.Add(wand);

            scene.Player.DataReceivedHandler(null, "eat cheese");
            scene.Player.DataReceivedHandler(null, "eat wand");     // carried, but not food

            Assert.Equal(1, scene.Player.Messages.Count(m => m == "You aren't carrying any cheese to eat."));
            Assert.Equal(1, scene.Player.Messages.Count(m => m == "You aren't carrying any wand to eat."));
            Assert.Equal(3, floor.Uses);
            Assert.Equal(2, wand.Uses);
        }

        [Fact]
        public void FoodWornOrHeldCanBeEaten()
        {
            Scene scene = NewScene();
            Food bread = Bread(2);
            scene.Player.WornItems.Add(bread);

            scene.Player.DataReceivedHandler(null, "eat bread");

            Assert.Equal(1, bread.Uses);
        }

        [Fact]
        public void ServingsAndInventoryReloadAfterAPlayerSave()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Bread(3));
            scene.Player.DataReceivedHandler(null, "eat bread");
            scene.Player.Save(true);

            var reloaded = BsonSerializer.Deserialize<Player>(scene.Repo.Docs["p.ann"]);

            Food item = Assert.IsType<Food>(Assert.Single(reloaded.Inventory));
            Assert.Equal(2, item.Uses);
        }

        // ---- zapping ----

        [Theory]
        [InlineData("zap wand")]
        [InlineData("use wand")]
        public void ZapAndUseSpendACharge(string line)
        {
            Scene scene = NewScene();
            Wand wand = WandOf(2, 5);
            scene.Player.Inventory.Add(wand);

            scene.Player.DataReceivedHandler(null, line);

            Assert.Equal(1, wand.Uses);
            Assert.Equal(5, wand.MaxUses);
            Assert.Contains("You zap the wand of missiles. Nothing happens.", scene.Player.Messages);
            Assert.DoesNotContain("Command not recognized.", scene.Player.Messages);
        }

        [Fact]
        public void ADepletedWandFizzlesAndStaysInTheInventory()
        {
            Scene scene = NewScene();
            Wand wand = WandOf(1, 5);
            scene.Player.Inventory.Add(wand);

            scene.Player.DataReceivedHandler(null, "zap wand");
            scene.Player.DataReceivedHandler(null, "zap wand");
            scene.Player.DataReceivedHandler(null, "zap wand");

            Assert.Equal(1, scene.Player.Messages.Count(m => m == "You zap the wand of missiles. Nothing happens."));
            Assert.Equal(2, scene.Player.Messages.Count(m => m == "The wand of missiles fizzles; it has no charges left."));
            Assert.Equal(0, wand.Uses);
            Assert.Equal(5, wand.MaxUses);
            Assert.Contains(wand, scene.Player.Inventory);
        }

        [Fact]
        public void ZapWithoutAnObjectAsksWhatAndKeepsTheCharge()
        {
            Scene scene = NewScene();
            Wand wand = WandOf(2, 5);
            scene.Player.Inventory.Add(wand);

            scene.Player.DataReceivedHandler(null, "zap");

            Assert.Contains("Use what? Syntax: zap <object>", scene.Player.Messages);
            Assert.Equal(2, wand.Uses);
        }

        [Fact]
        public void ZapSomethingNotHeldOrNotAWandSaysYouAreNotCarryingIt()
        {
            Scene scene = NewScene();
            Wand floor = WandOf(2, 2);
            scene.Room.Items.Add(floor);
            Food bread = Bread(3);
            scene.Player.Inventory.Add(bread);
            // The verb exists only while a wand is on the person, so the player carries another wand (not the one on the floor).
            Wand rod = WandOf(1, 1);
            rod.Id = "i.rod"; rod.ShortDescription = "rod"; rod.Handles = new List<string> { "rod" };
            scene.Player.Inventory.Add(rod);

            scene.Player.DataReceivedHandler(null, "zap wand");
            scene.Player.DataReceivedHandler(null, "use bread");

            Assert.Equal(1, scene.Player.Messages.Count(m => m == "You aren't carrying any wand to zap."));
            Assert.Equal(1, scene.Player.Messages.Count(m => m == "You aren't carrying any bread to zap."));
            Assert.Equal(2, floor.Uses);
            Assert.Equal(3, bread.Uses);
        }

        [Fact]
        public void ChargesReloadAfterAPlayerSave()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(WandOf(3, 6));
            scene.Player.DataReceivedHandler(null, "zap wand");
            scene.Player.Save(true);

            var reloaded = BsonSerializer.Deserialize<Player>(scene.Repo.Docs["p.ann"]);

            Wand item = Assert.IsType<Wand>(Assert.Single(reloaded.Inventory));
            Assert.Equal(2, item.Uses);
            Assert.Equal(6, item.MaxUses);
        }

        [Fact]
        public void TheTypeOfTheItemDecidesWhichCommandActs()
        {
            Scene scene = NewScene();
            Food bread = Bread(2);
            Wand wand = WandOf(2, 2);
            scene.Player.Inventory.Add(bread);
            scene.Player.Inventory.Add(wand);

            scene.Player.DataReceivedHandler(null, "zap wand");
            scene.Player.DataReceivedHandler(null, "eat bread");

            Assert.Equal(1, wand.Uses);
            Assert.Equal(1, bread.Uses);
        }

        // ---- the wand supplies its own verb while it is on the person ----

        private static Wand NamedWand(string id, string name, string handle, int uses)
        {
            return new Wand { Id = id, ShortDescription = name, Handles = new List<string> { handle, "wand" }, Plurals = new List<string>(), Uses = uses, MaxUses = uses };
        }

        [Fact]
        public void WithNoWandZapAndUseAreNotRecognizedAndTheCommandIsInNoCommandSet()
        {
            Scene scene = NewScene();
            scene.Player.DataReceivedHandler(null, "zap wand");
            scene.Player.DataReceivedHandler(null, "use wand");

            Assert.Equal(2, scene.Player.Messages.Count(m => m == "Command not recognized."));
            Assert.Null(scene.Player.ResolveCommand("zap wand"));
            Assert.DoesNotContain(scene.World.AllCommands.Commands.Values, c => c is WandCommand);
            Assert.False(scene.World.AllCommands.Commands.ContainsKey("zap"));
            Assert.False(scene.World.DefaultCommands.Commands.ContainsKey("zap"));
            Assert.False(scene.World.AllCommands.Commands.ContainsKey("use"));
            Assert.True(scene.World.DefaultCommands.Commands.ContainsKey("eat"));
        }

        [Fact]
        public void AWizardWithNoWandGetsCommandNotRecognizedForZap()
        {
            Scene scene = NewScene();
            scene.Player.Roles.Creator = true;
            scene.Player.Roles.Admin = true;

            scene.Player.DataReceivedHandler(null, "zap wand");

            Assert.Contains("Command not recognized.", scene.Player.Messages);
            Assert.Null(scene.Player.ResolveCommand("zap wand"));
        }

        [Fact]
        public void DroppingTheWandTakesTheVerbAwayAtOnce()
        {
            Scene scene = NewScene();
            Wand wand = WandOf(3, 3);
            scene.Player.Inventory.Add(wand);

            scene.Player.DataReceivedHandler(null, "zap wand");
            Assert.NotNull(scene.Player.ResolveCommand("zap wand"));
            scene.Player.DataReceivedHandler(null, "drop wand");
            Assert.NotNull(scene.Player.CurrentLocation.Items.SingleOrDefault(i => i == wand));
            scene.Player.DataReceivedHandler(null, "zap wand");

            Assert.Equal(2, wand.Uses);
            Assert.Null(scene.Player.ResolveCommand("zap wand"));
            Assert.Contains("Command not recognized.", scene.Player.Messages);
        }

        [Fact]
        public void AHeldOrWornWandSuppliesTheVerbToo()
        {
            Scene scene = NewScene();
            Wand wand = WandOf(2, 2);
            scene.Player.WornItems.Add(wand);

            scene.Player.DataReceivedHandler(null, "use wand");

            Assert.Equal(1, wand.Uses);
        }

        [Fact]
        public void AnEmptyWandFizzlesThroughTheItemCommand()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(WandOf(0, 3));

            scene.Player.DataReceivedHandler(null, "use wand");

            Assert.Contains("The wand of missiles fizzles; it has no charges left.", scene.Player.Messages);
        }

        [Fact]
        public void TwoWandsAnswerToTheNameGivenAndAskWhichWhenNoNameIsGiven()
        {
            Scene scene = NewScene();
            Wand fire = NamedWand("i.fire", "wand of fire", "fire", 2);
            Wand ice = NamedWand("i.ice", "wand of ice", "ice", 2);
            scene.Player.Inventory.Add(fire);
            scene.Player.Inventory.Add(ice);

            scene.Player.DataReceivedHandler(null, "zap ice");
            scene.Player.DataReceivedHandler(null, "zap");

            Assert.Equal(2, fire.Uses);
            Assert.Equal(1, ice.Uses);
            Assert.Contains("You zap the wand of ice. Nothing happens.", scene.Player.Messages);
            Assert.Contains("Use what? Syntax: zap <object>", scene.Player.Messages);
            Assert.Single(scene.Player.Messages.Where(m => m == "Use what? Syntax: zap <object>"));
            // a word that matches both wands takes the first match, as the command did before
            scene.Player.DataReceivedHandler(null, "zap wand");
            Assert.Equal(1, fire.Uses);
        }

        [Fact]
        public void ZapWithNoWordAsksWhatEvenWithExactlyOneWand()
        {
            Scene scene = NewScene();
            Wand wand = WandOf(2, 2);
            scene.Player.Inventory.Add(wand);

            scene.Player.DataReceivedHandler(null, "use");

            Assert.Contains("Use what? Syntax: zap <object>", scene.Player.Messages);
            Assert.Equal(2, wand.Uses);
        }

        [Fact]
        public void AnNpcHoldingAWandIssuesItThroughNormalResolution()
        {
            Scene scene = NewScene();
            var npc = new NPC(scene.World) { Id = "n.mage", ShortDescription = "a mage", Race = "human", KnownCommands = new string[0] };
            scene.Room.EnterRoom(npc, "a mage arrives");
            npc.CurrentLocation = scene.Room;
            Wand wand = WandOf(2, 2);

            Assert.Null(npc.ResolveCommand("zap wand"));
            npc.Inventory.Add(wand);
            ICommand command = npc.ResolveCommand("zap wand");
            Assert.NotNull(command);
            command.DoCommand(npc, command.ParseCommand(npc, "zap wand"));

            Assert.Equal(1, wand.Uses);
        }

        [Fact]
        public void TheCommandsListShowsTheVerbsOfTheWandAndNothingWithoutOne()
        {
            Scene scene = NewScene();
            var commands = new CommandsCommand(scene.World);

            commands.DoCommand(scene.Player, null);
            Assert.DoesNotContain(scene.Player.Messages, m => m.Contains("zap"));

            scene.Player.Messages.Clear();
            scene.Player.Inventory.Add(WandOf(2, 2));
            commands.DoCommand(scene.Player, null);

            Assert.Contains(scene.Player.Messages, m => m.Contains("Item Commands:") && m.Contains("zap, use (from the wand of missiles)"));
            Assert.Contains(scene.Player.Messages, m => m.Contains("eat"));   // eat is still a default command

            scene.Player.Messages.Clear();
            scene.Player.Inventory.Clear();
            commands.DoCommand(scene.Player, null);
            Assert.DoesNotContain(scene.Player.Messages, m => m.Contains("zap"));
        }

        // ---- item.used ----

        [Fact]
        public void EachUseRaisesItemUsedOnceWithActorItemAndUsesLeft()
        {
            Scene scene = NewScene();
            var recorder = new Recorder();
            scene.World.Events.AddObserver(recorder);
            Wand wand = WandOf(2, 2);
            scene.Player.Inventory.Add(wand);

            scene.Player.DataReceivedHandler(null, "zap wand");
            scene.World.Events.Pump();

            GameEvent used = Assert.Single(recorder.Seen.Where(e => e.Name == "item.used"));
            Assert.Equal(EventPhase.After, used.Phase);
            Assert.Equal("p.ann", used.Payload["actor"]);
            Assert.Equal("i.wand", used.Payload["item"]);
            Assert.Equal(1, used.Payload["uses_left"]);
            Assert.Equal(new[] { "item", "actor" }, used.Parties.Select(x => x.Role).ToArray());
        }

        [Fact]
        public void NothingIsRaisedWhenTheItemIsEmptyNoNounIsGivenOrNothingMatches()
        {
            Scene scene = NewScene();
            var recorder = new Recorder();
            scene.World.Events.AddObserver(recorder);
            scene.Player.Inventory.Add(WandOf(0, 2));

            scene.Player.DataReceivedHandler(null, "zap wand");
            scene.Player.DataReceivedHandler(null, "zap");
            scene.Player.DataReceivedHandler(null, "eat bread");
            scene.World.Events.Pump();

            Assert.DoesNotContain(recorder.Seen, e => e.Name == "item.used");
        }

        [Fact]
        public void TheLastServingRaisesItemUsedWithZeroLeft()
        {
            Scene scene = NewScene();
            var recorder = new Recorder();
            scene.World.Events.AddObserver(recorder);
            scene.Player.Inventory.Add(Bread(1));

            scene.Player.DataReceivedHandler(null, "eat bread");
            scene.World.Events.Pump();

            GameEvent used = Assert.Single(recorder.Seen.Where(e => e.Name == "item.used"));
            Assert.Equal(0, used.Payload["uses_left"]);
        }

        [Fact]
        public void ABehaviorOnTheItemAnswersItemUsedAndTheUseIsSpentWhateverItDoes()
        {
            Scene scene = NewScene();
            var seen = new List<string>();
            var resolver = new Resolver();
            resolver.ByKey["effects/Heal"] = new Effect(d =>
            {
                seen.Add(d.Event.Name + ":" + d.Event.Payload["uses_left"]);
                throw new InvalidOperationException("the effect failed");
            });
            scene.World.Events.Resolver = resolver;
            Wand wand = WandOf(2, 2);
            wand.Behaviors.Add(new BehaviorRef(BehaviorHooks.ItemUsed, "effects", "Heal"));
            scene.Player.Inventory.Add(wand);

            scene.Player.DataReceivedHandler(null, "zap wand");
            scene.World.Events.Pump();

            Assert.Equal(new[] { "item.used:1" }, seen);
            Assert.Equal(1, wand.Uses);                      // spent although the effect failed
            Assert.Contains("You zap the wand of missiles. Nothing happens.", scene.Player.Messages);
        }

        [Fact]
        public void ItemUsedIsAKnownHookSoAnEntryOnItIsValid()
        {
            Assert.True(BehaviorHooks.IsKnown("item.used"));
            Assert.Null(new BehaviorRef(BehaviorHooks.ItemUsed, "effects", "Heal").Validate());
        }
    }
}
