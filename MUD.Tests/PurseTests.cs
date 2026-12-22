using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Repositories;
using Xunit;

namespace MUD.Tests
{
    // The purse and the coins command (specs/ITEM_KINDS.md, Coins; specs/SHOPS.md): the slot of a living's coins, the line texts of `coins`, where `get` puts
    // coins, the stored shape and the one-time GoldToCoinsMigration. Driven the way players do it. No Mongo: fakes only.
    [Collection("World construction")]
    public class PurseTests
    {
        private class PursePlayer : Player
        {
            public readonly List<string> Messages = new List<string>();
            public PursePlayer(World world, CommandQueue queue, FakePlayerRepo repo) : base(world, queue, repo) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class Scene
        {
            public Room Room;
            public PursePlayer Player;
            public FakePlayerRepo Repo;
        }

        private static Scene NewScene()
        {
            var clock = new FakeClock();
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock);
            var room = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            var repo = new FakePlayerRepo();
            var player = new PursePlayer(world, new CommandQueue(clock), repo) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann", Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(player, "ann arrives");
            player.CurrentLocation = room;
            player.CurrentLocationId = room.Id;
            player.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            return new Scene { Room = room, Player = player, Repo = repo };
        }

        private static void Say(Scene scene, string line) { scene.Player.Messages.Clear(); scene.Player.DataReceivedHandler(null, line); }

        private static string Last(Scene scene) { return scene.Player.Messages.Last(); }

        private static Pouch Satchel(string name = "satchel", int capacity = 5000)
        {
            return new Pouch { Id = "i." + name, ShortDescription = name, LongDescription = "A " + name + ".", Handles = new List<string> { "satchel" }, Capacity = capacity };
        }

        // ---------------------------------------------------------------- the purse as a container

        [Fact]
        public void ThePurseHoldsOnlyCoins_WithNoCapacityLimit_AndTheStacksMerge()
        {
            IContainer purse = new Purse();
            Assert.Equal(ContainerAddResult.NotCoins, purse.Add(new InventoryItem { ShortDescription = "a gem" }));
            Assert.Empty(purse.Contents);
            Assert.Equal(ContainerAddResult.Added, purse.Add(new Coins(1000000)));
            Assert.Equal(ContainerAddResult.Added, purse.Add(new Coins(5)));
            Assert.Equal(1000005, Assert.IsType<Coins>(Assert.Single(purse.Contents)).Count);
        }

        [Fact]
        public void ThePurseIsNotAnItem_ItCannotBeDroppedWornSoldOrListed()
        {
            Scene scene = NewScene();
            scene.Player.Purse.Add(5);
            Say(scene, "drop purse");
            Assert.Equal("You don't have any purse to drop.", Last(scene));
            Say(scene, "wear purse");
            Assert.Equal(5, scene.Player.Purse.Total);
            Assert.Empty(scene.Player.Inventory);
            Assert.DoesNotContain(scene.Player.Purse, scene.Player.ItemsOnPerson().OfType<object>());
            Assert.Equal(string.Empty, scene.Player.DescribeBelongings());
        }

        [Fact]
        public void TheWeightOfThePurseCountsOnceInTheCarryRule()
        {
            Scene scene = NewScene();
            scene.Player.Purse.Add(25);
            Assert.Equal(25, scene.Player.CarriedWeight);
            scene.Player.Purse.Take(5);
            Assert.Equal(20, scene.Player.CarriedWeight);
            Assert.False(scene.Player.Purse.Take(21));
            Assert.Equal(20, scene.Player.Purse.Total);
        }

        // ---------------------------------------------------------------- get, drop, put

        [Fact]
        public void GetPutsCoinsInThePurse_AndMergesThem()
        {
            Scene scene = NewScene();
            scene.Player.Purse.Add(2);
            scene.Room.Items.Add(new Coins(5));
            Say(scene, "get coins");
            Assert.Equal("You get 5 gold coins.", Last(scene));
            Assert.Equal(7, Assert.IsType<Coins>(Assert.Single(scene.Player.Purse.Contents)).Count);
            Assert.Empty(scene.Player.Inventory);
            Assert.Empty(scene.Room.Items);
        }

        [Fact]
        public void GetFromAContainerPutsCoinsInThePurseToo()
        {
            Scene scene = NewScene();
            Pouch satchel = Satchel();
            scene.Player.Inventory.Add(satchel);
            ((IContainer)satchel).Add(new Coins(9));
            Say(scene, "get 4 coins from satchel");
            Assert.Equal("You get 4 gold coins from satchel.", Last(scene));
            Assert.Equal(4, scene.Player.Purse.Total);
            Assert.Equal(5, Assert.IsType<Coins>(Assert.Single(satchel.Contents)).Count);
        }

        [Fact]
        public void DropTakesFromThePurseFirst_AndLeavesCoinsInContainersAlone()
        {
            Scene scene = NewScene();
            Pouch satchel = Satchel();
            scene.Player.Inventory.Add(satchel);
            ((IContainer)satchel).Add(new Coins(3));
            scene.Player.Purse.Add(50);
            Say(scene, "drop 20 coins");
            Assert.Equal("You drop 20 gold coins.", Last(scene));
            Assert.Equal(30, scene.Player.Purse.Total);
            Assert.Equal(20, Assert.IsType<Coins>(Assert.Single(scene.Room.Items)).Count);
            Say(scene, "drop coins");
            Assert.Equal(0, scene.Player.Purse.Total);
            Assert.Equal(50, Assert.IsType<Coins>(Assert.Single(scene.Room.Items)).Count);
            Assert.Equal(3, Assert.IsType<Coins>(Assert.Single(satchel.Contents)).Count);
        }

        [Fact]
        public void PutTakesCoinsFromThePurseIntoAContainer()
        {
            Scene scene = NewScene();
            Pouch satchel = Satchel();
            scene.Player.Inventory.Add(satchel);
            scene.Player.Purse.Add(10);
            Say(scene, "put 3 coins in satchel");
            Assert.Equal("You put 3 gold coins in satchel.", Last(scene));
            Assert.Equal(7, scene.Player.Purse.Total);
            Assert.Equal(3, Assert.IsType<Coins>(Assert.Single(satchel.Contents)).Count);
        }

        // ---------------------------------------------------------------- the coins command

        [Fact]
        public void CoinsShowsThePurseTheContainerAndTheTotal_InTheOwnersForm()
        {
            Scene scene = NewScene();
            scene.Player.Purse.Add(12);
            Pouch satchel = Satchel();
            scene.Player.Inventory.Add(satchel);
            ((IContainer)satchel).Add(new Coins(7));
            Say(scene, "coins");
            Assert.Equal("In your purse you have 12 gold coins.\r\nIn your satchel, you have 7 gold coins.\r\nAll together, you have 19 gold coins.", Last(scene));
        }

        [Fact]
        public void CoinsUsesTheSingularForOne_AndStillShowsTheTotalForThePurseAlone()
        {
            Scene scene = NewScene();
            scene.Player.Purse.Add(1);
            Say(scene, "coins");
            Assert.Equal("In your purse you have 1 gold coin.\r\nAll together, you have 1 gold coin.", Last(scene));
        }

        [Fact]
        public void CoinsWithNothingSaysSo_AndAContainerWithoutCoinsHasNoLine()
        {
            Scene scene = NewScene();
            scene.Player.Inventory.Add(Satchel());
            Say(scene, "coins");
            Assert.Equal("You have no coins.", Last(scene));
        }

        [Fact]
        public void CoinsHasOneLinePerContainerThatDirectlyHoldsCoins_NestedOnesToo_NamedWithoutTheArticle()
        {
            Scene scene = NewScene();
            Pouch outer = Satchel("a leather satchel");
            Pouch inner = Satchel("a small pouch");
            Pouch empty = Satchel("an empty bag");
            scene.Player.Inventory.Add(outer);
            scene.Player.Inventory.Add(empty);
            ((IContainer)outer).Add(new Coins(4));
            ((IContainer)outer).Add(inner);
            ((IContainer)inner).Add(new Coins(1));
            Say(scene, "coins");
            Assert.Equal("In your leather satchel, you have 4 gold coins.\r\nIn your small pouch, you have 1 gold coin.\r\nAll together, you have 5 gold coins.", Last(scene));
        }

        [Fact]
        public void ACarriedHeldOrWornContainerIsListed()
        {
            Scene scene = NewScene();
            Pouch worn = Satchel("pouch");
            ((IContainer)worn).Add(new Coins(2));
            scene.Player.WornItems.Add(worn);
            Say(scene, "coins");
            Assert.Equal("In your pouch, you have 2 gold coins.\r\nAll together, you have 2 gold coins.", Last(scene));
        }

        [Fact]
        public void ScoreShowsAllTheCoins()
        {
            Scene scene = NewScene();
            scene.Player.Purse.Add(10);
            Pouch satchel = Satchel();
            scene.Player.Inventory.Add(satchel);
            ((IContainer)satchel).Add(new Coins(1));
            Say(scene, "score");
            Assert.EndsWith("Coins: 11 gold coins", Last(scene));
        }

        // ---------------------------------------------------------------- stored shape

        [Fact]
        public void ThePurseIsStoredAsAListOfStacks_OmittedWhenEmpty_AndComesBack()
        {
            Scene scene = NewScene();
            Assert.False(scene.Player.ToBsonDocument().Contains("purse"));
            scene.Player.Purse.Add(30);
            scene.Player.Save(true);
            BsonDocument stored = scene.Repo.Docs["p.ann"];
            Assert.Equal(30, stored["purse"][0]["count"].AsInt32);
            Player back = BsonSerializer.Deserialize<Player>(stored);
            Assert.Equal(30, back.Purse.Total);
            Assert.IsType<Coins>(Assert.Single(back.Purse.Contents));
        }

        [Fact]
        public void AStoredPlayerWithoutAPurseLoadsWithAnEmptyOne()
        {
            Player back = BsonSerializer.Deserialize<Player>(new BsonDocument { { "_id", "p.old" }, { "PlayerName", "old" } });
            Assert.Equal(0, back.Purse.Total);
        }

        // ---------------------------------------------------------------- GoldToCoinsMigration

        private static SyncPlayerRepo Repo(params BsonDocument[] players)
        {
            var repo = new SyncPlayerRepo();
            foreach (BsonDocument player in players) { repo.Stored[player["_id"].AsString] = player; }
            return repo;
        }

        [Fact]
        public void TheMigrationTurnsTheGoldNumberIntoThatManyCoins_AndALaterRunWritesNothing()
        {
            // The shape of a live player: a gold number, with the other fields beside it.
            SyncPlayerRepo repo = Repo(
                new BsonDocument { { "_id", "p.rich" }, { "PlayerName", "rich" }, { "gold", 250 } },
                new BsonDocument { { "_id", "p.poor" }, { "PlayerName", "poor" } },
                new BsonDocument { { "_id", "p.none" }, { "PlayerName", "none" }, { "gold", 0 } });
            var log = new List<string>();
            var migration = new GoldToCoinsMigration(repo, log.Add);
            migration.Run();
            Assert.Equal(1, migration.Converted);
            Assert.Equal(250, repo.Stored["p.rich"]["purse"][0]["count"].AsInt32);
            Assert.Equal(0, repo.Stored["p.rich"]["gold"].AsInt32);
            Assert.False(repo.Stored["p.poor"].Contains("purse"));
            Assert.False(repo.Stored["p.none"].Contains("purse"));
            Player rich = BsonSerializer.Deserialize<Player>(repo.Stored["p.rich"]);
            Assert.Equal(250, rich.Purse.Total);

            repo.FieldWrites.Clear();
            migration.Run();
            Assert.Equal(0, migration.Converted);
            Assert.Empty(repo.FieldWrites);
            Assert.Equal(250, repo.Stored["p.rich"]["purse"][0]["count"].AsInt32);
        }
    }
}
