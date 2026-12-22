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
    // Shops (specs/SHOPS.md): the purse, the value of items, the Shop of a room and the list, buy, sell and value commands, driven the way players do it
    // (a typed line goes into Player.DataReceivedHandler of real Players in a real Room of a real World). No Mongo, no network.
    [Collection("World construction")]
    public class ShopTests
    {
        private class ShopPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public ShopPlayer(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
            public string Last { get { return Heard.Last(); } }
        }

        private class ShopKeeperMob : NPC
        {
            public readonly List<string> Heard = new List<string>();
            public ShopKeeperMob(World world) : base(world) { ShortDescription = "a haggler"; Id = "npc.haggler"; Race = "human"; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public World World;
            public Room Shop, Street;
            public FakeRoomRepo ShopRepo;
            public ShopPlayer Ann, Bob;
        }

        private static ShopPlayer Join(Scene s, string name, Room room)
        {
            var p = new ShopPlayer(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        // A room that is a shop (sell 100 percent, buy 50 percent) with nobody's stock yet, a street next to it that is not, Ann and Bob in the shop.
        private static Scene NewScene()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            var s = new Scene { World = world };
            s.ShopRepo = new FakeRoomRepo();
            s.Shop = new Room(s.ShopRepo) { Id = "t.shop", ShortDescription = "a shop", LongDescription = "A shop.", Shop = new Shop() };
            s.Street = new Room(new FakeRoomRepo()) { Id = "t.street", ShortDescription = "a street", LongDescription = "A street." };
            s.Ann = Join(s, "Ann", s.Shop); s.Bob = Join(s, "Bob", s.Shop);
            s.Ann.Heard.Clear(); s.Bob.Heard.Clear();
            return s;
        }

        private static InventoryItem Thing(string name, int value, int weight = 10, string plural = null)
        {
            return new InventoryItem
            {
                Id = "i." + name.Replace(' ', '-') + Guid.NewGuid().ToString("N").Substring(0, 4), ShortDescription = name, LongDescription = "A " + name + ".",
                Handles = new List<string> { name.Split(' ').Last() }, Plurals = plural == null ? new List<string>() : new List<string> { plural },
                Value = value, Weight = (short)weight,
            };
        }

        private static void Type(ShopPlayer p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); }

        // ---------------------------------------------------------------- list

        [Fact]
        public void List_ElsewhereSaysThereIsNoShop_AnEmptyShopSaysNothingIsForSale()
        {
            var s = NewScene();
            Type(s.Ann, "list");
            Assert.Equal("There is nothing for sale here.", s.Ann.Last);
            s.Street.EnterRoom(s.Ann, "Ann arrives"); s.Ann.CurrentLocation = s.Street;
            Type(s.Ann, "list");
            Assert.Equal("There is no shop here.", s.Ann.Last);
        }

        [Fact]
        public void List_ShowsOneLinePerKindWithNamePriceAndCount_PriceIsValueTimesSellPercent()
        {
            var s = NewScene();
            s.Shop.Shop.SellPercent = 150;
            s.Shop.Shop.Contents.AddRange(new[] { Thing("iron sword", 10), Thing("iron sword", 10), Thing("iron sword", 10), Thing("wool hat", 3) });
            Type(s.Ann, "list");
            Assert.Equal("iron sword - 15 gold (3)\r\nwool hat - 5 gold (1)", s.Ann.Last);
        }

        // ---------------------------------------------------------------- buy

        [Fact]
        public void Buy_TakesTheItemOutOfTheStock_PaysTheGold_SavesPlayerAndRoom_AndTellsTheRoom()
        {
            var s = NewScene();
            s.Shop.Shop.Contents.AddRange(new[] { Thing("iron sword", 10), Thing("iron sword", 10) });
            s.Ann.Purse.SetTotal(25);
            Type(s.Ann, "buy sword");
            Assert.Equal("You buy iron sword for 10 gold coins.", s.Ann.Last);
            Assert.Equal(15, s.Ann.Purse.Total);
            Assert.Single(s.Ann.Inventory);
            Assert.Single(s.Shop.Shop.Contents);
            Assert.Contains("Ann buys iron sword.", s.Bob.Heard);
            // Saved: the player with the new purse, the room with the stock that is left (and nothing of it in the room's own items).
            Assert.Equal(15, s.Ann.Repo.Docs["p.ann"]["purse"][0]["count"].AsInt32);
            Assert.Single(s.ShopRepo.Docs["t.shop"]["shop"]["stock"].AsBsonArray);
            Assert.Empty(s.ShopRepo.Docs["t.shop"]["Items"].AsBsonArray);
        }

        [Fact]
        public void Buy_WithACount_TakesThatManyAndChargesForAll()
        {
            var s = NewScene();
            for (int i = 0; i < 3; i++) { s.Shop.Shop.Contents.Add(Thing("iron sword", 10)); }
            s.Ann.Purse.SetTotal(100);
            Type(s.Ann, "buy sword 2");
            Assert.Equal(80, s.Ann.Purse.Total);
            Assert.Equal(2, s.Ann.Inventory.Count);
            Assert.Single(s.Shop.Shop.Contents);
        }

        [Fact]
        public void Buy_RefusalsEachHaveTheirOwnSentenceAndChangeNothing()
        {
            var s = NewScene();
            s.Shop.Shop.Contents.Add(Thing("iron sword", 10));
            s.Shop.Shop.Contents.Add(Thing("anvil", 5, weight: 6000));
            s.Ann.Purse.SetTotal(9);

            Type(s.Ann, "buy dragon");
            Assert.Equal("The shop has no dragon for sale.", s.Ann.Last);
            Type(s.Ann, "buy sword 2");
            Assert.Equal("The shop has only 1 of iron sword.", s.Ann.Last);
            Type(s.Ann, "buy sword");
            Assert.Equal("You need 10 gold coins for that and you have only 9 gold coins in your purse.", s.Ann.Last);
            s.Ann.Purse.SetTotal(1000);
            s.Ann.Inventory.Add(Thing("lead block", 0, weight: 1000));
            Type(s.Ann, "buy anvil");
            Assert.Equal("You can't carry that much: it is too heavy.", s.Ann.Last);
            Type(s.Ann, "buy sword 0");
            Assert.Equal("You must buy at least one.", s.Ann.Last);
            Type(s.Ann, "buy");
            Assert.StartsWith("Buy what?", s.Ann.Last);

            Assert.Equal(1000, s.Ann.Purse.Total);
            Assert.Equal(2, s.Shop.Shop.Contents.Count);
            Assert.Single(s.Ann.Inventory);

            s.Street.EnterRoom(s.Ann, "Ann arrives"); s.Ann.CurrentLocation = s.Street;
            Type(s.Ann, "buy sword");
            Assert.Equal("There is no shop here.", s.Ann.Last);
        }

        [Theory]
        [InlineData(3, 50, 2)]   // 1.5 rounds up
        [InlineData(1, 50, 1)]   // 0.5 rounds up
        [InlineData(10, 33, 3)]  // 3.3 rounds down
        [InlineData(10, 100, 10)]
        [InlineData(7, 0, 0)]
        [InlineData(2000000000, 100, 2000000000)]  // no overflow
        public void ThePriceIsValueTimesThePercentRoundedToTheNearestGold(int value, int percent, int expected)
        {
            var shop = new Shop { SellPercent = percent, BuyPercent = percent };
            var item = Thing("gem", value);
            Assert.Equal(expected, shop.PriceOf(item));
            Assert.Equal(expected, shop.PaymentFor(item));
        }

        // ---------------------------------------------------------------- sell and value

        [Fact]
        public void Sell_GivesTheItemToTheShopsStock_AndPaysValueTimesBuyPercent()
        {
            var s = NewScene();
            var sword = Thing("iron sword", 10);
            s.Ann.Inventory.Add(sword);
            Type(s.Ann, "sell sword");
            Assert.Equal("You sell iron sword for 5 gold coins.", s.Ann.Last);
            Assert.Equal(5, s.Ann.Purse.Total);
            Assert.Empty(s.Ann.Inventory);
            Assert.Same(sword, s.Shop.Shop.Contents.Single());
            Assert.Contains("Ann sells iron sword.", s.Bob.Heard);
            // What was sold can be bought at the sell percent.
            Type(s.Bob, "list");
            Assert.Equal("iron sword - 10 gold (1)", s.Bob.Last);
        }

        [Fact]
        public void Sell_RefusalsEachHaveTheirOwnSentence()
        {
            var s = NewScene();
            Type(s.Ann, "sell sword");
            Assert.Equal("You don't have any sword to sell.", s.Ann.Last);

            s.Ann.Inventory.Add(Thing("old rag", 0));
            Type(s.Ann, "sell rag");
            Assert.Equal("The shop will not buy old rag: it is worth nothing.", s.Ann.Last);
            Assert.Single(s.Ann.Inventory);

            // Worth 1 gold at 50 percent rounds to 1 (0.5 up), so it sells; at buy percent 0 nothing is paid and it is refused.
            s.Shop.Shop.BuyPercent = 0;
            s.Ann.Inventory.Add(Thing("gold ring", 100));
            Type(s.Ann, "sell ring");
            Assert.Equal("The shop will not buy gold ring: it is worth nothing.", s.Ann.Last);

            var worn = new Clothing { Id = "i.cloak", ShortDescription = "cloak", Handles = new List<string> { "cloak" }, Value = 40 };
            worn.Wearable = true;
            s.Ann.WornItems.Add(worn);
            s.Shop.Shop.BuyPercent = 50;
            Type(s.Ann, "sell cloak");
            Assert.Equal("You are wearing a cloak: remove it first.", s.Ann.Last);
            Assert.Empty(s.Shop.Shop.Contents);

            s.Street.EnterRoom(s.Ann, "Ann arrives"); s.Ann.CurrentLocation = s.Street;
            Type(s.Ann, "sell rag");
            Assert.Equal("There is no shop here.", s.Ann.Last);
        }

        [Fact]
        public void Sell_DoesNotFindItemsInsideAContainer()
        {
            var s = NewScene();
            var pouch = new Pouch { Id = "i.pouch", ShortDescription = "a pouch", Handles = new List<string> { "pouch" }, Capacity = 1000 };
            pouch.Contents.Add(Thing("silver coin", 20));
            s.Ann.Inventory.Add(pouch);
            Type(s.Ann, "sell coin");
            Assert.Equal("You don't have any coin to sell.", s.Ann.Last);
        }

        [Fact]
        public void Value_SaysWhatTheShopWouldPay_AndSellsNothing()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Thing("iron sword", 10));
            s.Ann.Inventory.Add(Thing("old rag", 0));
            Type(s.Ann, "value sword");
            Assert.Equal("The shop would pay 5 gold for iron sword.", s.Ann.Last);
            Type(s.Ann, "value rag");
            Assert.Equal("The shop will not buy old rag: it is worth nothing.", s.Ann.Last);
            Type(s.Ann, "value dragon");
            Assert.Equal("You are not carrying any dragon.", s.Ann.Last);
            Assert.Equal(2, s.Ann.Inventory.Count);
            Assert.Equal(0, s.Ann.Purse.Total);
            s.Street.EnterRoom(s.Ann, "Ann arrives"); s.Ann.CurrentLocation = s.Street;
            Type(s.Ann, "value sword");
            Assert.Equal("There is no shop here.", s.Ann.Last);
        }

        [Fact]
        public void AnNpcUsesTheSameCommands()
        {
            var s = NewScene();
            var mob = new ShopKeeperMob(s.World);
            s.Shop.EnterRoom(mob, "x arrives"); mob.CurrentLocation = s.Shop; mob.CurrentLocationId = s.Shop.Id;
            s.Shop.Shop.Contents.Add(Thing("iron sword", 10));
            mob.Purse.SetTotal(10);
            new BuyCommand().DoCommand(mob, new object[] { "sword" });
            Assert.Equal(0, mob.Purse.Total);
            Assert.Single(mob.Inventory);
            new SellCommand().DoCommand(mob, new object[] { "sword" });
            Assert.Equal(5, mob.Purse.Total);
            Assert.Single(s.Shop.Shop.Contents);
        }

        [Fact]
        public void Score_ShowsTheCoins()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(42);
            Type(s.Ann, "score");
            Assert.EndsWith("Coins: 42 gold coins", s.Ann.Last);
        }

        // ---------------------------------------------------------------- stored shape

        [Fact]
        public void ThePurseAndTheValueAreStoredOnlyWhenNotZero_AndComeBack()
        {
            var ann = new ShopPlayer(null, new FakePlayerRepo()) { Id = "p.ann" };
            Assert.False(ann.ToBsonDocument().Contains("purse"));
            ann.Purse.SetTotal(7);
            Assert.Equal(7, ann.ToBsonDocument()["purse"][0]["count"].AsInt32);

            var plain = Thing("gem", 0);
            Assert.False(plain.ToBsonDocument().Contains("value"));
            var valued = new Weapon { Id = "i.axe", ShortDescription = "an axe", Value = 12 };
            BsonDocument document = valued.ToBsonDocument();
            Assert.Equal(12, document["value"].AsInt32);
            Assert.Equal(12, BsonSerializer.Deserialize<InventoryItem>(document).Value);
        }

        [Fact]
        public void ATemplateStoresItsValueWhenNotZero_AndTheItemMadeFromItCopiesIt()
        {
            var template = new ItemTemplate { Id = "t.sword", Area = "t", Short = "a sword", Long = "A sword.", Value = 30 };
            BsonDocument document = template.ToBsonDocument();
            Assert.Equal(30, document["value"].AsInt32);
            Assert.Equal(30, BsonSerializer.Deserialize<ItemTemplate>(document).Value);
            Assert.Equal(30, template.ToItem().Value);
            Assert.False(new ItemTemplate { Id = "t.rag", Area = "t", Short = "a rag", Long = "A rag." }.ToBsonDocument().Contains("value"));
        }

        [Fact]
        public void AShopRoundTripsThroughItsStoredDocumentWithItsStock()
        {
            var room = new Room(new FakeRoomRepo()) { Id = "t.shop", ShortDescription = "a shop", LongDescription = "A shop." };
            room.Shop = new Shop { SellPercent = 120, BuyPercent = 40, Stocked = true };
            room.Shop.StartingStock.Add(new ShopStockEntry { Template = "t.sword", Count = 2 });
            room.Shop.Contents.Add(Thing("iron sword", 10));
            room.Items.Add(Thing("lying on the floor", 1));

            Room back = BsonSerializer.Deserialize<Room>(room.ToBsonDocument());

            Assert.Equal((120, 40, true), (back.Shop.SellPercent, back.Shop.BuyPercent, back.Shop.Stocked));
            Assert.Equal("iron sword", back.Shop.Contents.Single().ShortDescription);
            Assert.Equal(10, back.Shop.Contents.Single().Value);
            Assert.Equal(("t.sword", 2), (back.Shop.StartingStock.Single().Template, back.Shop.StartingStock.Single().Count));
            // The stock is apart from what lies in the room.
            Assert.Equal("lying on the floor", back.Items.Single().ShortDescription);
            Assert.False(new Room(new FakeRoomRepo()) { Id = "t.plain" }.ToBsonDocument().Contains("shop"));
            Assert.Null(BsonSerializer.Deserialize<Room>(new BsonDocument { { "_id", "t.x" } }).Shop);
        }

        [Fact]
        public void ASaleSavesTheRoomsStockAndThePlayersPurse_IncludingAPurseThatIsBackToZero()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Thing("iron sword", 10));
            Type(s.Ann, "sell sword");
            Assert.Single(s.ShopRepo.Docs["t.shop"]["shop"]["stock"].AsBsonArray);
            Assert.Equal(5, s.Ann.Repo.Docs["p.ann"]["purse"][0]["count"].AsInt32);
            s.Shop.Shop.SellPercent = 50;
            Type(s.Ann, "buy sword");
            Assert.Equal(0, s.Ann.Purse.Total);
            Assert.Empty(s.Ann.Repo.Docs["p.ann"]["purse"].AsBsonArray);   // the field-level save writes the empty list that the snapshot leaves out
        }

        // ---------------------------------------------------------------- area files

        private const string ShopArea = @"
area:
  schema_version: 1
  prefix: t
  name: Test
rooms:
  - key: shop
    short: a shop
    long: |
      A shop.
    shop:
      sellPercent: 120
      buyPercent: 40
      stock:
        - template: t.sword
          count: 2
        - template: t.hat
  - key: plain
    short: a room
    long: A room.
";

        private static FakeItemTemplateRepository Library()
        {
            var items = new FakeItemTemplateRepository();
            items.Items["t.sword"] = new ItemTemplate { Id = "t.sword", Area = "t", Short = "a sword", Long = "A sword.", Value = 30, Handles = new List<string> { "sword" } };
            items.Items["t.hat"] = new ItemTemplate { Id = "t.hat", Area = "t", Short = "a hat", Long = "A hat.", Value = 4, Handles = new List<string> { "hat" } };
            return items;
        }

        [Fact]
        public void ImportMakesTheStartingStockFromTheTemplatesOnce_AndNeverAgain()
        {
            var store = new FakeStore();
            var importer = new AreaImporter(store, null, Library());
            Assert.True(importer.Import(ShopArea).Success);

            var stored = BsonSerializer.Deserialize<Room>(store.Docs["t.shop"]);
            Assert.Equal((120, 40, true), (stored.Shop.SellPercent, stored.Shop.BuyPercent, stored.Shop.Stocked));
            Assert.Equal(new[] { "a hat", "a sword", "a sword" }, stored.Shop.Contents.Select(i => i.ShortDescription).OrderBy(x => x).ToArray());
            Assert.Equal(new[] { 30, 30, 4 }, stored.Shop.Contents.Select(i => i.Value).OrderByDescending(x => x).ToArray());
            Assert.False(store.Docs["t.plain"].Contains("shop"));

            // A buyer takes both swords and the stored room is saved; importing the same file again does not restock it.
            stored.Shop.Contents.RemoveAll(i => i.ShortDescription == "a sword");
            store.Docs["t.shop"]["shop"] = stored.ToBsonDocument()["shop"];
            Assert.True(importer.Import(ShopArea).Success);
            Assert.Equal(new[] { "a hat" }, BsonSerializer.Deserialize<Room>(store.Docs["t.shop"]).Shop.Contents.Select(i => i.ShortDescription).ToArray());

            // A shop sold out stays sold out.
            var empty = BsonSerializer.Deserialize<Room>(store.Docs["t.shop"]);
            empty.Shop.Contents.Clear();
            store.Docs["t.shop"]["shop"] = empty.ToBsonDocument()["shop"];
            Assert.True(importer.Import(ShopArea).Success);
            Assert.Empty(BsonSerializer.Deserialize<Room>(store.Docs["t.shop"]).Shop.Contents);

            // The percents are definition: a changed file changes them and keeps the stock.
            Assert.True(importer.Import(ShopArea.Replace("sellPercent: 120", "sellPercent: 90")).Success);
            Assert.Equal(90, BsonSerializer.Deserialize<Room>(store.Docs["t.shop"]).Shop.SellPercent);
        }

        [Fact]
        public void ImportRefusesAStockLineWhoseTemplateDoesNotExist_OrWhenThereIsNoLibrary()
        {
            var unknown = new AreaImporter(new FakeStore(), null, Library()).Import(ShopArea.Replace("template: t.hat", "template: t.nothing"));
            Assert.False(unknown.Success);
            Assert.Contains(unknown.Errors, e => e.Contains("t.nothing") && e.Contains("does not exist"));
            Assert.False(new AreaImporter(new FakeStore()).Import(ShopArea).Success);
        }

        [Fact]
        public void TheShopKeyIsCheckedByTheParser()
        {
            Assert.False(new AreaImporter(new FakeStore(), null, Library()).Import(ShopArea.Replace("sellPercent: 120", "sellPercent: -1")).Success);
            Assert.False(new AreaImporter(new FakeStore(), null, Library()).Import(ShopArea.Replace("count: 2", "count: 0")).Success);
            Assert.False(new AreaImporter(new FakeStore(), null, Library()).Import(ShopArea.Replace("buyPercent: 40", "buyPercent: 40\n      bonus: 1")).Success);
        }

        [Fact]
        public void TheShopSurvivesExportAndReimport_WithTheStartingStockAndNoItems()
        {
            var store = new FakeStore();
            var importer = new AreaImporter(store, null, Library());
            Assert.True(importer.Import(ShopArea).Success);

            var exported = new AreaExporter(store, null, null, Library()).ExportArea("t");
            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Contains("shop:", exported.Yaml);
            Assert.Contains("sellPercent: 120", exported.Yaml);
            Assert.Contains("template: t.sword", exported.Yaml);

            var before = store.UpsertCount;
            var reimport = importer.Import(exported.Yaml);
            Assert.True(reimport.Success, string.Join("; ", reimport.Errors));
            Assert.Equal(0, reimport.Count(ImportAction.Update));
        }

        [Fact]
        public void ARewardTakesItsValueFromTheFileOrTheTemplate_AndTheExportWritesIt()
        {
            const string yaml = @"
area:
  schema_version: 1
  prefix: t
  name: Test
rooms:
  - key: hall
    short: a hall
    long: A hall.
    features:
      - short: a table
        long: A table.
        handles: [table]
    properties:
      - behavior: search
        id: s1
        params:
          target: table
          refresh_ms: 1000
          reward: {short: a gem, long: A gem., value: 75}
      - behavior: search
        id: s2
        params:
          target: table
          refresh_ms: 1000
          reward: {template: t.sword}
";
            var store = new FakeStore();
            Assert.True(new AreaImporter(store, null, Library()).Import(yaml).Success);
            var entries = BsonSerializer.Deserialize<Room>(store.Docs["t.hall"]).Search.Entries;
            Assert.Equal(75, entries.Single(e => e.EntryId == "s1").Reward.Value);
            Assert.Equal(30, entries.Single(e => e.EntryId == "s2").Reward.Value);
            Assert.Contains("value: 75", new AreaExporter(store, null, null, Library()).ExportArea("t").Yaml);
        }
    }
}
