using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Import;
using MUD.Core.ItemTemplates;
using Xunit;

namespace MUD.Tests
{
    // Coins (specs/ITEM_KINDS.md, Coins): a stack of gold coins as one item (descriptions, weight, matching), merging, the commands with a count,
    // the stored shape, the template kind and the area file. Driven the way players do it. No Mongo: fakes only.
    [Collection("World construction")]
    public class CoinsTests
    {
        private class CoinPlayer : Player
        {
            public readonly List<string> Messages = new List<string>();
            public CoinPlayer(World world, CommandQueue queue, FakePlayerRepo repo) : base(world, queue, repo) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class CoinScene
        {
            public World World;
            public Room Room;
            public CoinPlayer Player;
        }

        private static CoinScene NewScene()
        {
            var clock = new FakeClock();
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock);
            var room = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            var player = new CoinPlayer(world, new CommandQueue(clock), new FakePlayerRepo()) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann", Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(player, "ann arrives");
            player.CurrentLocation = room;
            player.CurrentLocationId = room.Id;
            player.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            return new CoinScene { World = world, Room = room, Player = player };
        }

        private static void Say(CoinScene scene, string line) { scene.Player.Messages.Clear(); scene.Player.DataReceivedHandler(null, line); }

        private static string Last(CoinScene scene) { return scene.Player.Messages.Last(); }

        private static Coins Stack(int count) { return new Coins(count); }

        private static Pouch Satchel(int capacity = 5000)
        {
            return new Pouch { Id = "i.satchel", ShortDescription = "satchel", LongDescription = "A satchel.", Handles = new List<string> { "satchel" }, Capacity = capacity };
        }

        private static Coins OnlyStack(IEnumerable<InventoryItem> place) { return Assert.IsType<Coins>(Assert.Single(place)); }

        // ---------------------------------------------------------------- one stack: descriptions, weight, matching

        [Theory]
        [InlineData(1, "a gold coin", "A single gold coin.")]
        [InlineData(2, "2 gold coins", "A pile of 2 gold coins.")]
        [InlineData(12, "12 gold coins", "A pile of 12 gold coins.")]
        public void TheDescriptionsAreMadeFromTheCount(int count, string shortText, string longText)
        {
            var coins = Stack(count);
            Assert.Equal(shortText, coins.ShortDescription);
            Assert.Equal(longText, coins.LongDescription);
            Assert.Equal(longText, coins.Examine());
            Assert.Equal(shortText, coins.NameWithArticle);
            coins.Count = 3;
            Assert.Equal("3 gold coins", coins.ShortDescription);
        }

        [Fact]
        public void AStackWeighsOneUnitPerCoin_WorkedOutAndNeverStored()
        {
            var coins = Stack(40);
            Assert.Equal(40, coins.TotalWeight);
            coins.Count = 7;
            Assert.Equal(7, coins.TotalWeight);
            Assert.Equal(0, coins.Weight);
            Assert.False(coins.ToBsonDocument().Contains("weight"));
            Assert.Equal(0, coins.Owned(new ItemProperties { Weight = 500 }).Weight);
        }

        [Fact]
        public void AStackInAContainerIsCountedOnceInTheContainerAndInTheCarriedWeight()
        {
            var scene = NewScene();
            var satchel = Satchel();
            satchel.Weight = 40;
            scene.Player.Inventory.Add(satchel);
            ((IContainer)satchel).Add(Stack(25));
            Assert.Equal(25, ((IContainer)satchel).ContentsWeight);
            Assert.Equal(65, satchel.TotalWeight);
            Assert.Equal(65, scene.Player.CarriedWeight);
        }

        [Theory]
        [InlineData("gold", true)]
        [InlineData("Gold", true)]
        [InlineData("coins", true)]
        [InlineData("coin", true)]
        [InlineData("gold coin", true)]
        [InlineData("gold coins", true)]
        [InlineData("12 gold coins", true)]
        [InlineData("silver", false)]
        [InlineData("copper coins", false)]
        public void CoinsMatchByTheirNames(string words, bool matches)
        {
            Assert.Equal(matches, Stack(12).IsMatchForString(words));
            Assert.False(Stack(12).IsPluralMatchForString(words));
        }

        [Theory]
        [InlineData("coins")]
        [InlineData("coin")]
        [InlineData("gold")]
        public void TheCommandsFindCoinsByTheirNames(string name)
        {
            var scene = NewScene();
            scene.Player.Inventory.Add(Stack(12));
            Say(scene, "drop " + name);
            Assert.Equal("You drop 12 gold coins.", Last(scene));
            Say(scene, "get " + name);
            Assert.Equal("You get 12 gold coins.", Last(scene));
        }

        // ---------------------------------------------------------------- merging in the places items are added

        [Fact]
        public void ADroppedStackMergesIntoTheStackOnTheFloor()
        {
            var scene = NewScene();
            scene.Room.Items.Add(Stack(3));
            scene.Player.Inventory.Add(Stack(4));
            Say(scene, "drop coins");
            Assert.Equal("You drop 4 gold coins.", Last(scene));
            Assert.Equal(7, OnlyStack(scene.Room.Items).Count);
            Assert.Empty(scene.Player.Inventory);
        }

        [Fact]
        public void APickedUpStackMergesIntoTheStackInThePurse()
        {
            var scene = NewScene();
            scene.Player.Purse.Contents.Add(Stack(2));
            scene.Room.Items.Add(Stack(5));
            Say(scene, "get coins");
            Assert.Equal("You get 5 gold coins.", Last(scene));
            Assert.Equal(7, OnlyStack(scene.Player.Purse.Contents).Count);
            Assert.Empty(scene.Room.Items);
        }

        [Fact]
        public void AStackPutInAContainerMergesIntoTheStackInsideAndCoinsInsideAreNotFoundUntilTakenOut()
        {
            var scene = NewScene();
            var satchel = Satchel();
            scene.Player.Inventory.Add(satchel);
            scene.Player.Purse.Contents.Add(Stack(6));
            ((IContainer)satchel).Add(Stack(7));
            Say(scene, "put coins in satchel");
            Assert.Equal("You put 6 gold coins in satchel.", Last(scene));
            Assert.Equal(13, OnlyStack(satchel.Contents).Count);
            Assert.Single(scene.Player.Inventory);
            Say(scene, "drop coins");
            Assert.Equal("You don't have any coins to drop.", Last(scene));
            Say(scene, "get coins from satchel");
            Assert.Equal("You get 13 gold coins from satchel.", Last(scene));
            Assert.Equal(13, scene.Player.Purse.Contents.OfType<Coins>().Single().Count);
            Assert.Empty(satchel.Contents);
        }

        [Fact]
        public void TheContainerCapacityCountsTheCoins()
        {
            var scene = NewScene();
            var satchel = Satchel(10);
            scene.Player.Inventory.Add(satchel);
            scene.Player.Inventory.Add(Stack(11));
            Say(scene, "put coins in satchel");
            Assert.Equal("satchel can't hold 11 gold coins: it would hold more than its capacity.", Last(scene));
            Assert.Equal(11, scene.Player.Inventory.OfType<Coins>().Single().Count);
            Say(scene, "put 10 coins in satchel");
            Assert.Equal("You put 10 gold coins in satchel.", Last(scene));
            Assert.Equal(1, scene.Player.Inventory.OfType<Coins>().Single().Count);
            Say(scene, "put coins in satchel");
            Assert.Equal("satchel can't hold a gold coin: it would hold more than its capacity.", Last(scene));
        }

        // ---------------------------------------------------------------- counts

        [Fact]
        public void GetWithACountSplitsTheStackOnTheFloor()
        {
            var scene = NewScene();
            scene.Room.Items.Add(Stack(12));
            Say(scene, "get 5 coins");
            Assert.Equal("You get 5 gold coins.", Last(scene));
            Assert.Equal(7, OnlyStack(scene.Room.Items).Count);
            Assert.Equal(5, OnlyStack(scene.Player.Purse.Contents).Count);
            Say(scene, "get 7 gold");
            Assert.Empty(scene.Room.Items);
            Assert.Equal(12, OnlyStack(scene.Player.Purse.Contents).Count);
        }

        [Fact]
        public void DropWithACountSplitsTheStackCarried()
        {
            var scene = NewScene();
            scene.Player.Inventory.Add(Stack(50));
            Say(scene, "drop 20 coins");
            Assert.Equal("You drop 20 gold coins.", Last(scene));
            Assert.Equal(30, OnlyStack(scene.Player.Inventory).Count);
            Assert.Equal(20, OnlyStack(scene.Room.Items).Count);
            Say(scene, "drop 1 coin");
            Assert.Equal("You drop a gold coin.", Last(scene));
            Assert.Equal(21, OnlyStack(scene.Room.Items).Count);
        }

        [Fact]
        public void PutAndGetFromWithACountSplitTheStacks()
        {
            var scene = NewScene();
            var satchel = Satchel();
            scene.Player.Inventory.Add(satchel);
            scene.Player.Purse.Contents.Add(Stack(10));
            Say(scene, "put 3 coins in satchel");
            Assert.Equal("You put 3 gold coins in satchel.", Last(scene));
            Assert.Equal(7, scene.Player.Purse.Contents.OfType<Coins>().Single().Count);
            Assert.Equal(3, OnlyStack(satchel.Contents).Count);
            Say(scene, "get 2 coins from satchel");
            Assert.Equal("You get 2 gold coins from satchel.", Last(scene));
            Assert.Equal(1, OnlyStack(satchel.Contents).Count);
            Assert.Equal(9, scene.Player.Purse.Contents.OfType<Coins>().Single().Count);
        }

        [Fact]
        public void AllTheWaysToAskForMoreOrLessThanTheStackAreRefusedWithAPlainSentence()
        {
            var scene = NewScene();
            var satchel = Satchel();
            scene.Player.Inventory.Add(satchel);
            scene.Player.Inventory.Add(Stack(5));
            scene.Room.Items.Add(Stack(3));
            ((IContainer)satchel).Add(Stack(2));

            Say(scene, "drop 6 coins");
            Assert.Equal("You can't drop 6 coins: there are only 5 gold coins.", Last(scene));
            Say(scene, "drop 0 coins");
            Assert.Equal("You can't drop 0 coins.", Last(scene));
            Say(scene, "put 6 coins in satchel");
            Assert.Equal("You can't put 6 coins: there are only 5 gold coins.", Last(scene));
            Say(scene, "get 4 coins");
            Assert.Equal("You can't get 4 coins: there are only 3 gold coins.", Last(scene));
            Say(scene, "get 3 coins from satchel");
            Assert.Equal("You can't get 3 coins: there are only 2 gold coins.", Last(scene));
            Say(scene, "get 0 coins from satchel");
            Assert.Equal("You can't get 0 coins.", Last(scene));

            Assert.Equal(5, scene.Player.Inventory.OfType<Coins>().Single().Count);
            Assert.Equal(3, OnlyStack(scene.Room.Items).Count);
            Assert.Equal(2, OnlyStack(satchel.Contents).Count);
        }

        [Fact]
        public void ACountOfCoinsThatWouldBeTooHeavyToCarryLeavesTheStackWhereItIs()
        {
            var scene = NewScene();
            scene.Player.Inventory.Add(Stack(Living.MaxCarriedWeight - 1));
            scene.Room.Items.Add(Stack(10));
            Say(scene, "get 2 coins");
            Assert.Equal("You can't carry any more: 2 gold coins is too heavy.", Last(scene));
            Assert.Equal(10, OnlyStack(scene.Room.Items).Count);
            Say(scene, "get 1 coin");
            Assert.Equal("You get a gold coin.", Last(scene));
            Assert.Equal(9, OnlyStack(scene.Room.Items).Count);
        }

        [Fact]
        public void ACountInFrontOfThingsThatAreNotCoinsStillMeansTheFirstThatMany()
        {
            var scene = NewScene();
            for (int i = 0; i < 3; i++)
            {
                scene.Room.Items.Add(new InventoryItem { Id = "i.rock" + i, ShortDescription = "a rock", LongDescription = "A rock.", Handles = new List<string> { "rock" }, Plurals = new List<string> { "rocks" } });
            }
            Say(scene, "get 2 rocks");
            Assert.Equal(2, scene.Player.Inventory.Count);
            Assert.Single(scene.Room.Items);
        }

        [Fact]
        public void TheInventoryLineNamesCoinsWithoutASecondArticle()
        {
            var scene = NewScene();
            scene.Player.Inventory.Add(Stack(1));
            Assert.Equal("Carrying: a gold coin", scene.Player.DescribeBelongings());
            scene.Player.Inventory.Clear();
            scene.Player.Inventory.Add(Stack(4));
            Assert.Equal("Carrying: 4 gold coins", scene.Player.DescribeBelongings());
        }

        // ---------------------------------------------------------------- stored shape

        [Fact]
        public void AStackRoundTripsWithItsClassDiscriminatorAndCount()
        {
            _ = NewScene();   // the class maps are registered by constructing a World
            var coins = Stack(12);
            coins.Id = "i.coins";
            BsonDocument doc = coins.ToBsonDocument(typeof(InventoryItem));
            Assert.Equal("Coins", doc["_t"] is BsonArray types ? types.Last().AsString : doc["_t"].AsString);
            Assert.Equal(12, doc["count"].AsInt32);
            Assert.False(doc.Contains("weight"));
            var back = Assert.IsType<Coins>(BsonSerializer.Deserialize<InventoryItem>(doc));
            Assert.Equal((12, "12 gold coins", 12), (back.Count, back.ShortDescription, back.TotalWeight));
            Assert.Equal("coins", back.Kind);
            Assert.Equal("coins", InventoryItem.KindOfClass("Coins"));
        }

        [Fact]
        public void StacksInsideAContainerAreStoredWithTheirOwnDiscriminators()
        {
            _ = NewScene();
            var satchel = Satchel();
            ((IContainer)satchel).Add(Stack(13));
            BsonDocument doc = satchel.ToBsonDocument(typeof(InventoryItem));
            var back = Assert.IsType<Pouch>(BsonSerializer.Deserialize<InventoryItem>(doc));
            Assert.Equal(13, Assert.IsType<Coins>(Assert.Single(back.Contents)).Count);
            Assert.Equal(13, ((IContainer)back).ContentsWeight);
        }

        // ---------------------------------------------------------------- shops

        [Fact]
        public void AShopDoesNotBuyCoins_AndDoesNotStockThem()
        {
            var scene = NewScene();
            var shopRoom = new ShopRoom(new FakeRoomRepo()) { Id = "t.shop", ShortDescription = "a shop", LongDescription = "A shop." };
            scene.Room.ExitRoom(scene.Player);
            shopRoom.EnterRoom(scene.Player, "ann arrives");
            scene.Player.CurrentLocation = shopRoom;
            scene.Player.CurrentLocationId = shopRoom.Id;
            scene.Player.Inventory.Add(Stack(5));
            scene.Player.Inventory.Add(new InventoryItem { Id = "i.gem", ShortDescription = "a gem", LongDescription = "A gem.", Handles = new List<string> { "gem" }, Value = 10 });
            Say(scene, "sell coins");
            Assert.Equal("The shop does not buy coins.", Last(scene));
            Say(scene, "sell gold");
            Assert.Equal("The shop does not buy coins.", Last(scene));
            Assert.Empty(shopRoom.Contents);
            Assert.Equal(2, scene.Player.Inventory.Count);

            var shop = new ShopRoom(new FakeRoomRepo()) { StartingStock = { new ShopStockEntry { Template = "t.gold_coin", Count = 3 }, new ShopStockEntry { Template = "t.gem", Count = 1 } } };
            var library = new FakeItemTemplateRepository();
            library.Items["t.gold_coin"] = new ItemTemplate { Id = "t.gold_coin", Area = "t", Short = "gold coin", Long = "A coin.", Kind = "coins" };
            library.Items["t.gem"] = new ItemTemplate { Id = "t.gem", Area = "t", Short = "a gem", Long = "A gem." };
            Assert.True(shop.StockFrom(key => library.Items.TryGetValue(key, out var t) ? t : null));
            Assert.Equal("a gem", Assert.Single(shop.Contents).ShortDescription);
        }

        // ---------------------------------------------------------------- the template kind

        [Fact]
        public void ACoinsTemplateStoresItsCount_AndMakesAStack()
        {
            var template = new ItemTemplate { Id = "t.pile", Area = "t", Short = "gold coins", Long = "Gold.", Kind = "coins", Count = 30 };
            BsonDocument doc = template.ToDefinitionDocument();
            Assert.Equal(("coins", 30), (doc["kind"].AsString, doc["count"].AsInt32));
            var made = Assert.IsType<Coins>(template.ToItem());
            Assert.Equal((30, "30 gold coins"), (made.Count, made.ShortDescription));
            Assert.NotSame(made, template.ToItem());

            BsonDocument plain = new ItemTemplate { Id = "t.rock", Area = "t", Short = "rock", Long = "A rock." }.ToDefinitionDocument();
            Assert.False(plain.Contains("count"));
            Assert.Null(ItemTemplateRules.CheckKind("coins"));
        }

        [Theory]
        [InlineData(1, null)]
        [InlineData(9, null)]
        [InlineData(0, "count must be 1 or more.")]
        [InlineData(-3, "count must be 1 or more.")]
        public void TheTemplateRuleJudgesTheCount(int count, string problem)
        {
            Assert.Equal(problem, ItemTemplateRules.CheckCount(count));
        }

        // ---------------------------------------------------------------- the seeded template

        [Fact]
        public void TheGoldCoinTemplateIsSeededOnceAndNeverBroughtBack()
        {
            var store = new FakeItemTemplateRepository();
            var marker = new WeaponTemplateTests.MarkerStore();
            var log = new List<string>();
            Assert.Equal(1, CoinTemplateSeeder.Run(store, marker, CoinTemplateSeeder.ReadEmbedded(), log.Add));
            ItemTemplate t = Assert.Single(store.Items.Values);
            Assert.Equal(("default.gold_coin", "coins", 1, 1, "startup"), (t.Id, t.Kind, t.Count, t.Version, t.UpdatedBy));
            Assert.Equal("a gold coin", Assert.IsType<Coins>(t.ToItem()).ShortDescription);
            Assert.Equal(0, CoinTemplateSeeder.Run(store, marker, CoinTemplateSeeder.ReadEmbedded(), log.Add));
            store.Delete("default.gold_coin");
            Assert.Equal(0, CoinTemplateSeeder.Run(store, marker, CoinTemplateSeeder.ReadEmbedded(), log.Add));
            Assert.Empty(store.Items);
            Assert.Single(log);
        }

        [Fact]
        public void TheSeededCoinTemplateIsNotInTheGeneralStoreStockList()
        {
            string path = null;
            for (var d = new System.IO.DirectoryInfo(System.IO.Directory.GetCurrentDirectory()); d != null && path == null; d = d.Parent)
            {
                string candidate = System.IO.Path.Combine(d.FullName, "MUD.Main", "Content", "default.yaml");
                if (System.IO.File.Exists(candidate)) { path = candidate; }
            }
            Assert.NotNull(path);
            Assert.DoesNotContain("_coin", System.IO.File.ReadAllText(path));
        }

        // ---------------------------------------------------------------- the area file

        private const string Header = @"
area:
  schema_version: 1
  prefix: t
  name: Test
rooms:
  - key: hall
    short: a hall
    long: A plain hall.
    properties:
      - behavior: search
        id: s1
        params:
          target: table
          refresh_ms: 1000
          reward:
";

        private static BsonDocument Reward(FakeStore store)
        {
            return store.Docs["t.hall"]["search"]["entries"].AsBsonArray[0].AsBsonDocument["reward"].AsBsonDocument;
        }

        [Fact]
        public void ACoinsRewardIsImported_ExportedAndImportedAgainUnchanged()
        {
            var store = new FakeStore();
            var result = new AreaImporter(store).Import(Header + "            short: some coins\n            long: Coins.\n            kind: coins\n            count: 12\n");
            Assert.True(result.Success, string.Join("; ", result.Errors));
            Assert.Equal(12, Reward(store)["count"].AsInt32);
            var exported = new AreaExporter(store).ExportArea("t");
            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Contains("kind: coins", exported.Yaml);
            Assert.Contains("count: 12", exported.Yaml);
            var again = new FakeStore();
            Assert.True(new AreaImporter(again).Import(exported.Yaml).Success);
            Assert.Equal(Reward(store), Reward(again));
            Assert.Equal(exported.Yaml, new AreaExporter(again).ExportArea("t").Yaml);
        }

        [Fact]
        public void ACoinsRewardWithNoCountIsOneCoin_AndSearchingMergesItIntoTheStackCarried()
        {
            var store = new FakeStore();
            Assert.True(new AreaImporter(store).Import(Header + "            short: a coin\n            long: A coin.\n            kind: coins\n").Success);
            var entry = BsonSerializer.Deserialize<MUD.Core.Components.SearchEntry>(store.Docs["t.hall"]["search"]["entries"].AsBsonArray[0].AsBsonDocument);
            var reward = Assert.IsType<Coins>(entry.Reward);
            Assert.Equal(1, reward.Count);
            var scene = NewScene();
            scene.Player.Inventory.Add(Stack(4));
            reward.Clone<InventoryItem>().AddTo(scene.Player.Inventory);
            Assert.Equal(5, OnlyStack(scene.Player.Inventory).Count);
        }

        [Fact]
        public void ACoinsRewardFromATemplateTakesItsCount()
        {
            var lib = new FakeItemTemplateRepository();
            lib.Items["lib.pile"] = new ItemTemplate { Id = "lib.pile", Area = "lib", Short = "a pile", Long = "Coins.", Kind = "coins", Count = 8, Version = 1 };
            var store = new FakeStore();
            var result = new AreaImporter(store, null, lib).Import(Header + "            template: lib.pile\n");
            Assert.True(result.Success, string.Join("; ", result.Errors));
            Assert.Equal(8, Reward(store)["count"].AsInt32);
        }

        [Theory]
        [InlineData("kind: coins\n            count: 0", "count must be 1 or more")]
        [InlineData("kind: food\n            count: 3", "count is only for coins")]
        [InlineData("count: 3", "count is only for coins")]
        public void BadCoinKeysAreValidationErrors(string keys, string expected)
        {
            var store = new FakeStore();
            var result = new AreaImporter(store).Import(Header + "            short: a rock\n            long: A rock.\n            " + keys + "\n");
            Assert.False(result.Success);
            Assert.Contains(result.Errors, e => e.Contains(expected));
            Assert.Empty(store.Docs);
        }

        [Fact]
        public void AShopStockListNamingACoinsTemplateIsAnImportError()
        {
            var lib = new FakeItemTemplateRepository();
            lib.Items["t.gold_coin"] = new ItemTemplate { Id = "t.gold_coin", Area = "t", Short = "gold coin", Long = "A coin.", Kind = "coins" };
            var yaml = "area:\n  schema_version: 1\n  prefix: t\n  name: Test\nrooms:\n  - key: store\n    short: a store\n    long: A store.\n    shop:\n      stock:\n        - template: t.gold_coin\n";
            var result = new AreaImporter(new FakeStore(), null, lib).Import(yaml);
            Assert.False(result.Success);
            Assert.Contains(result.Errors, e => e.Contains("a shop does not stock coins"));
        }
    }
}
