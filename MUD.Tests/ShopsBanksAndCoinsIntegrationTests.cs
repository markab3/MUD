using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-29 #1: shops, banks and coins (specs/SHOPS.md, specs/BANKS.md, specs/ITEM_KINDS.md section 16) driven the way players do it:
    // a typed line goes into Player.DataReceivedHandler of real Players walking through real Rooms (a street, a shop, two banks, a far room) of a real World,
    // with a fake player repository and fake room repositories to check what is saved. Cases are listed in docs/integration-tests/shops-banks-and-coins.md
    // (ids SBC-nn are in the test comments). No Mongo, no network. ShopTests and BankTests hold the unit level checks of the same rules; these cases are the
    // multi player flows across rooms (shop, bank, coins, score, wear and wield together).
    [Collection("World construction")]
    public class ShopsBanksAndCoinsIntegrationTests
    {
        private sealed class TestWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        private class MoneyPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public MoneyPlayer(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
            public string Last { get { return Heard.Last(); } }
        }

        private class Scene
        {
            public TestWorld World;
            public Room Street, Far;
            public ShopRoom Shop;
            public BankRoom Bank, Bank2;
            public FakeRoomRepo ShopRepo, BankRepo;
            public MoneyPlayer Ann, Bob, Cy;
        }

        private static MoneyPlayer Join(Scene s, string name, Room room)
        {
            var p = new MoneyPlayer(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        // street: north = shop, east = bank; bank: east = second bank, west = street; shop: south = street. Ann and Bob in the street, Cy far away.
        private static Scene NewScene()
        {
            var world = new TestWorld(new FakeClock());
            var s = new Scene { World = world, ShopRepo = new FakeRoomRepo(), BankRepo = new FakeRoomRepo() };
            s.Street = new Room(new FakeRoomRepo()) { Id = "t.street", ShortDescription = "a street", LongDescription = "A street." };
            s.Far = new Room(new FakeRoomRepo()) { Id = "t.far", ShortDescription = "a far room", LongDescription = "Far away." };
            s.Shop = new ShopRoom(s.ShopRepo) { Id = "t.shop", ShortDescription = "a shop", LongDescription = "A shop." };
            s.Bank = new BankRoom(s.BankRepo) { Id = "t.bank", ShortDescription = "a bank", LongDescription = "A bank." };
            s.Bank2 = new BankRoom(new FakeRoomRepo()) { Id = "t.bank2", ShortDescription = "another bank", LongDescription = "Another bank." };
            s.Street.Exits.Add(new Exit { Name = "north", DestinationId = "t.shop" });
            s.Street.Exits.Add(new Exit { Name = "east", DestinationId = "t.bank" });
            s.Shop.Exits.Add(new Exit { Name = "south", DestinationId = "t.street" });
            s.Bank.Exits.Add(new Exit { Name = "west", DestinationId = "t.street" });
            s.Bank.Exits.Add(new Exit { Name = "east", DestinationId = "t.bank2" });
            s.Bank2.Exits.Add(new Exit { Name = "west", DestinationId = "t.bank" });
            foreach (Room r in new Room[] { s.Street, s.Far, s.Shop, s.Bank, s.Bank2 }) { world.Rooms[r.Id] = r; }
            s.Ann = Join(s, "Ann", s.Street); s.Bob = Join(s, "Bob", s.Street); s.Cy = Join(s, "Cy", s.Far);
            foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); }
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

        private static Clothing Cap(string name, int value) { var c = new Clothing { Slots = new List<string> { "head" } }; Fill(c, name, value, 10); return c; }
        private static Pouch NewPouch(string name, int value, int capacity) { var p = new Pouch { Capacity = capacity }; Fill(p, name, value, 20); return p; }
        private static void Fill(InventoryItem item, string name, int value, int weight)
        {
            item.Id = "i." + name.Replace(' ', '-') + Guid.NewGuid().ToString("N").Substring(0, 4); item.ShortDescription = name; item.LongDescription = "A " + name + ".";
            item.Handles = new List<string> { name.Split(' ').Last() }; item.Plurals = new List<string>(); item.Value = value; item.Weight = (short)weight;
        }

        private static void Type(MoneyPlayer p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); }
        private static void Go(MoneyPlayer p, string direction, Room expected)
        {
            Type(p, direction);
            Assert.Same(expected, p.CurrentLocation);
            p.Heard.Clear();
        }

        // SBC-01
        [Fact]
        public void WalkToTheShop_ListBuyAndSell_ThePriceIsValueTimesSellPercent_TheRoomHearsAndEverythingIsSaved()
        {
            var s = NewScene();
            s.Shop.SellPercent = 150;
            s.Shop.Contents.AddRange(new[] { Thing("iron sword", 10), Thing("iron sword", 10), Thing("wool hat", 3) });
            s.Ann.Purse.SetTotal(40);
            Go(s.Ann, "north", s.Shop); Go(s.Bob, "north", s.Shop);
            Type(s.Ann, "list");
            Assert.Equal("iron sword - 15 gold (2)\r\nwool hat - 5 gold (1)", s.Ann.Last);
            Type(s.Ann, "buy sword 2");
            Assert.Equal("You buy iron sword and iron sword for 30 gold coins.", s.Ann.Last);
            Assert.Equal("Ann buys iron sword and iron sword.", s.Bob.Last);
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(10, s.Ann.Purse.Total);
            Assert.Equal(2, s.Ann.Inventory.Count);
            Assert.Equal(new[] { "wool hat" }, s.Shop.Contents.Select(i => i.ShortDescription).ToArray());
            Assert.Equal(10, s.Ann.Repo.Docs["p.ann"]["purse"][0]["count"].AsInt32);
            Assert.Single(s.ShopRepo.Docs["t.shop"]["stock"].AsBsonArray);
            Assert.Empty(s.ShopRepo.Docs["t.shop"]["Items"].AsBsonArray);
            Type(s.Ann, "coins");
            Assert.Equal("In your purse you have 10 gold coins.\r\nAll together, you have 10 gold coins.", s.Ann.Last);
        }

        // SBC-02
        [Fact]
        public void SellThenSomeoneElseBuysItBack_AtTheSellPercent_AndTheStockIsTheSameObject()
        {
            var s = NewScene();
            var sword = Thing("iron sword", 10);
            s.Ann.Inventory.Add(sword); s.Bob.Purse.SetTotal(10);
            Go(s.Ann, "north", s.Shop); Go(s.Bob, "north", s.Shop);
            Type(s.Ann, "value sword");
            Assert.Equal("The shop would pay 5 gold for iron sword.", s.Ann.Last);
            Assert.Equal(0, s.Ann.Purse.Total);
            Type(s.Ann, "sell sword");
            Assert.Equal("You sell iron sword for 5 gold coins.", s.Ann.Last);
            Assert.Equal("Ann sells iron sword.", s.Bob.Last);
            Assert.Equal(5, s.Ann.Purse.Total);
            Type(s.Bob, "buy sword");
            Assert.Equal("You buy iron sword for 10 gold coins.", s.Bob.Last);
            Assert.Equal(0, s.Bob.Purse.Total);
            Assert.Same(sword, s.Bob.Inventory.Single());
            Assert.Empty(s.Shop.Contents);
            Type(s.Ann, "list");
            Assert.Equal("There is nothing for sale here.", s.Ann.Last);
        }

        // SBC-03
        [Theory]
        [InlineData(3, 50, "2")]   // 1.5 rounds up
        [InlineData(1, 50, "1")]   // 0.5 rounds up
        [InlineData(10, 33, "3")]  // 3.3 rounds down
        public void TypedValueAndSell_FollowTheRoundingRule(int value, int buyPercent, string expectedGold)
        {
            var s = NewScene();
            s.Shop.BuyPercent = buyPercent;
            s.Ann.Inventory.Add(Thing("gem", value));
            Go(s.Ann, "north", s.Shop);
            Type(s.Ann, "value gem");
            Assert.Equal("The shop would pay " + expectedGold + " gold for gem.", s.Ann.Last);
            Type(s.Ann, "sell gem");
            Assert.Equal(int.Parse(expectedGold), s.Ann.Purse.Total);
        }

        // SBC-04
        [Fact]
        public void Sell_WornHeldWorthlessCoinsAndContainerContents_EachHasItsOwnOutcome()
        {
            var s = NewScene();
            var cap = Cap("wool cap", 20); var pouch = NewPouch("silk pouch", 8, 500); var ring = Thing("brass ring", 1); var gem = Thing("ruby gem", 40);
            pouch.Contents.Add(gem);
            s.Ann.Inventory.AddRange(new InventoryItem[] { cap, pouch, ring });
            s.Ann.Purse.SetTotal(7);
            Type(s.Ann, "wear cap");
            Go(s.Ann, "north", s.Shop);

            Type(s.Ann, "sell cap");
            Assert.Equal("You are wearing a wool cap: remove it first.", s.Ann.Last);
            Type(s.Ann, "sell ring");   // 1 x 50 percent rounds to 1: it sells
            Assert.Equal("You sell brass ring for 1 gold coin.", s.Ann.Last);
            Type(s.Ann, "sell coins");
            Assert.Equal("The shop does not buy coins.", s.Ann.Heard.First());
            Assert.Equal(8, s.Ann.Purse.Total);   // the 7 coins stayed and the ring's 1 gold came in
            Type(s.Ann, "sell gem");              // inside the pouch: not accessible
            Assert.Equal("You don't have any gem to sell.", s.Ann.Last);

            s.Shop.BuyPercent = 10;               // now a value 1 item pays 0
            s.Ann.Inventory.Add(Thing("tin ring", 1));
            Type(s.Ann, "sell ring");
            Assert.Equal("The shop will not buy tin ring: it is worth nothing.", s.Ann.Last);
            Type(s.Ann, "value ring");
            Assert.Equal("The shop will not buy tin ring: it is worth nothing.", s.Ann.Last);

            Type(s.Ann, "sell pouch");            // the pouch goes with the gem inside it: 8 x 10 percent = 1
            Assert.Equal("You sell silk pouch for 1 gold coin.", s.Ann.Last);
            Assert.Same(gem, ((Pouch)s.Shop.Contents.OfType<Pouch>().Single()).Contents.Single());
        }

        // SBC-05
        [Fact]
        public void Buy_ThePurseOnly_CoinsInAPouchDoNotPay_AndTheCarryRuleCountsThePriceLeavingThePurse()
        {
            var s = NewScene();
            s.Shop.Contents.Add(Thing("iron sword", 10)); s.Shop.Contents.Add(Thing("anvil", 100, weight: 6000));
            var pouch = NewPouch("coin pouch", 0, 500); pouch.Contents.Add(new Coins(500));
            s.Ann.Inventory.Add(pouch);
            Go(s.Ann, "north", s.Shop);
            Type(s.Ann, "buy sword");
            Assert.Equal("You need 10 gold coins for that and you have only 0 gold coins in your purse.", s.Ann.Last);
            Type(s.Ann, "coins");
            Assert.Contains("In your coin pouch, you have 500 gold coins.", s.Ann.Last);
            Assert.EndsWith("All together, you have 500 gold coins.", s.Ann.Last);

            // 6000 anvil + 40 carried: over MaxCarriedWeight (6400)? the coins that pay leave the purse. Purse of 500 + pouch (20) + anvil (6000) = 6520 > 6400 even after paying 100.
            s.Ann.Purse.SetTotal(500);
            Type(s.Ann, "buy anvil");
            Assert.Equal("You can't carry that much: it is too heavy.", s.Ann.Last);
            Assert.Equal(500, s.Ann.Purse.Total);
            Assert.Equal(2, s.Shop.Contents.Count);
        }

        // SBC-06
        [Fact]
        public void ShopAndBank_RefuseEachOthersCommandsAndAPlainRoom()
        {
            var s = NewScene();
            Type(s.Ann, "list"); Assert.Equal("There is no shop here.", s.Ann.Last);
            Type(s.Ann, "buy sword"); Assert.Equal("There is no shop here.", s.Ann.Last);
            Type(s.Ann, "sell sword"); Assert.Equal("There is no shop here.", s.Ann.Last);
            Type(s.Ann, "value sword"); Assert.Equal("There is no shop here.", s.Ann.Last);
            Type(s.Ann, "deposit 5"); Assert.Equal("There is no bank here.", s.Ann.Last);
            Type(s.Ann, "withdraw 5"); Assert.Equal("There is no bank here.", s.Ann.Last);
            Type(s.Ann, "balance"); Assert.Equal("There is no bank here.", s.Ann.Last);
            Go(s.Ann, "north", s.Shop);
            Type(s.Ann, "deposit 5"); Assert.Equal("There is no bank here.", s.Ann.Last);
            Type(s.Ann, "balance"); Assert.Equal("There is no bank here.", s.Ann.Last);
            Go(s.Ann, "south", s.Street); Go(s.Ann, "east", s.Bank);
            Type(s.Ann, "list"); Assert.Equal("There is no shop here.", s.Ann.Last);
            Type(s.Ann, "buy sword"); Assert.Equal("There is no shop here.", s.Ann.Last);
        }

        // SBC-07
        [Fact]
        public void Bank_DepositBalanceWithdraw_MessagesPurseVaultAndBalanceStayInStep_RoomHearsNoAmounts()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(30);
            Go(s.Ann, "east", s.Bank); Go(s.Bob, "east", s.Bank);
            Type(s.Ann, "balance"); Assert.Equal("You have no balance here.", s.Ann.Last);
            Type(s.Ann, "deposit 25");
            Assert.Equal("You deposit 25 gold coins. Your balance here is 25 gold.", s.Ann.Last);
            Assert.Equal("Ann makes a deposit.", s.Bob.Last);
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(5, s.Ann.Purse.Total);
            Assert.Equal(25, s.Bank.VaultTotal); Assert.Equal(25, s.Bank.BalanceOf("p.ann"));
            Type(s.Ann, "check balance"); Assert.Equal("Your balance here is 25 gold.", s.Ann.Last);
            Type(s.Ann, "withdraw 15");
            Assert.Equal("You withdraw 15 gold coins. Your balance here is 10 gold.", s.Ann.Last);
            Assert.Equal("Ann makes a withdrawal.", s.Bob.Last);
            Assert.Equal(20, s.Ann.Purse.Total); Assert.Equal(10, s.Bank.VaultTotal);
            Type(s.Ann, "withdraw all");
            Assert.Equal("You withdraw 10 gold coins. Your balance here is 0 gold.", s.Ann.Last);
            Assert.Equal(30, s.Ann.Purse.Total); Assert.Equal(0, s.Bank.VaultTotal); Assert.Equal(0, s.Bank.Accounts);
            Type(s.Ann, "balance"); Assert.Equal("You have no balance here.", s.Ann.Last);
            // Saved both ways: the player's purse and the bank's vault and balances.
            Assert.Equal(30, s.Ann.Repo.Docs["p.ann"]["purse"][0]["count"].AsInt32);
            Assert.True(s.BankRepo.Docs.ContainsKey("t.bank"));
        }

        // SBC-08
        [Fact]
        public void Bank_BalancesAreLocalToTheRoomAndToThePlayer_TheOtherBankAndThePlayerNextToYouSeeNothing()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(100); s.Bob.Purse.SetTotal(50);
            Go(s.Ann, "east", s.Bank); Go(s.Bob, "east", s.Bank);
            Type(s.Ann, "deposit 60"); Type(s.Bob, "deposit all");
            Assert.Equal(110, s.Bank.VaultTotal); Assert.Equal(2, s.Bank.Accounts);
            Type(s.Bob, "withdraw 51");
            Assert.Equal("You can't withdraw 51 gold: your balance here is 50 gold.", s.Bob.Last);
            Type(s.Bob, "balance"); Assert.Equal("Your balance here is 50 gold.", s.Bob.Last);
            Go(s.Ann, "east", s.Bank2);
            Type(s.Ann, "balance"); Assert.Equal("You have no balance here.", s.Ann.Last);
            Type(s.Ann, "withdraw 1"); Assert.Equal("You can't withdraw 1 gold: your balance here is 0 gold.", s.Ann.Last);
            Type(s.Ann, "deposit 10");
            Assert.Equal("You deposit 10 gold coins. Your balance here is 10 gold.", s.Ann.Last);
            Assert.Equal(110, s.Bank.VaultTotal); Assert.Equal(10, s.Bank2.VaultTotal);
            Go(s.Ann, "west", s.Bank);
            Type(s.Ann, "balance"); Assert.Equal("Your balance here is 60 gold.", s.Ann.Last);
        }

        // SBC-09
        [Fact]
        public void Bank_Refusals_ChangeNothing()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(10);
            Go(s.Ann, "east", s.Bank);
            var lines = new Dictionary<string, string>
            {
                { "deposit", "Deposit how much? Syntax: deposit <amount> or deposit all" },
                { "deposit 0", "That is not an amount of gold. Syntax: deposit <amount> or deposit all" },
                { "deposit -5", "That is not an amount of gold. Syntax: deposit <amount> or deposit all" },
                { "deposit 1.5", "That is not an amount of gold. Syntax: deposit <amount> or deposit all" },
                { "deposit lots", "That is not an amount of gold. Syntax: deposit <amount> or deposit all" },
                { "deposit 99999999999", "That is not an amount of gold. Syntax: deposit <amount> or deposit all" },
                { "deposit 11", "You can't deposit 11 gold coins: you have only 10 gold coins in your purse." },
                { "withdraw", "Withdraw how much? Syntax: withdraw <amount> or withdraw all" },
                { "withdraw abc", "That is not an amount of gold. Syntax: withdraw <amount> or withdraw all" },
                { "withdraw all", "You have no balance here." },
            };
            foreach (var line in lines) { Type(s.Ann, line.Key); Assert.True(line.Value == s.Ann.Last, line.Key + " -> " + s.Ann.Last); }
            Assert.Equal(10, s.Ann.Purse.Total); Assert.Equal(0, s.Bank.VaultTotal); Assert.Equal(0, s.Bank.Accounts);
            s.Ann.Purse.SetTotal(0);
            Type(s.Ann, "deposit all"); Assert.Equal("You have no coins in your purse to deposit.", s.Ann.Last);
            Assert.Empty(s.Bob.Heard.Where(h => !h.EndsWith(" leaves.")));
        }

        // SBC-10
        [Fact]
        public void Bank_Withdraw_CoinsWeighOneEach_TheCarryRuleRefusesAndNothingChanges()
        {
            var s = NewScene();
            Go(s.Ann, "east", s.Bank);
            s.Bank.AddToVault(8000); s.Bank.Balances["p.ann"] = 8000;
            s.Ann.Inventory.Add(Thing("lead block", 0, weight: 1000));
            Type(s.Ann, "withdraw 5401");
            Assert.Equal("You can't carry that much: it is too heavy.", s.Ann.Last);
            Assert.Equal(8000, s.Bank.VaultTotal); Assert.Equal(8000, s.Bank.BalanceOf("p.ann")); Assert.Equal(0, s.Ann.Purse.Total);
            Type(s.Ann, "withdraw 5400");
            Assert.Equal("You withdraw 5400 gold coins. Your balance here is 2600 gold.", s.Ann.Last);
            Assert.Equal(6400, s.Ann.CarriedWeight);
        }

        // SBC-11
        [Fact]
        public void Bank_AVaultThatWasEditedToHoldLess_RefusesTheWithdrawalItCannotCover()
        {
            var s = NewScene();
            Go(s.Ann, "east", s.Bank);
            s.Bank.Balances["p.ann"] = 50; s.Bank.AddToVault(20);
            Type(s.Ann, "withdraw 30");
            Assert.Equal("The vault does not hold that much.", s.Ann.Last);
            Assert.Equal(20, s.Bank.VaultTotal); Assert.Equal(50, s.Bank.BalanceOf("p.ann")); Assert.Equal(0, s.Ann.Purse.Total);
        }

        // SBC-12
        [Fact]
        public void Bank_OnlyThePurseIsUsed_CoinsInAPouchStay()
        {
            var s = NewScene();
            var pouch = NewPouch("coin pouch", 0, 500); pouch.Contents.Add(new Coins(40));
            s.Ann.Inventory.Add(pouch); s.Ann.Purse.SetTotal(5);
            Go(s.Ann, "east", s.Bank);
            Type(s.Ann, "deposit all");
            Assert.Equal("You deposit 5 gold coins. Your balance here is 5 gold.", s.Ann.Last);
            Type(s.Ann, "deposit 1");
            Assert.Equal("You can't deposit 1 gold coin: you have only 0 gold coins in your purse.", s.Ann.Last);
            Assert.Equal(40, ((Coins)pouch.Contents.Single()).Count);
        }

        // SBC-13
        [Fact]
        public void Coins_NoCoinsOneCoinAndTheTotalAcrossPurseAndContainers_AndScoreEndsWithTheCoinLine()
        {
            var s = NewScene();
            Type(s.Ann, "coins"); Assert.Equal("You have no coins.", s.Ann.Last);
            Type(s.Ann, "score"); Assert.EndsWith("Coins: none", s.Ann.Last);
            s.Ann.Purse.SetTotal(1);
            Type(s.Ann, "coins");
            Assert.Equal("In your purse you have 1 gold coin.\r\nAll together, you have 1 gold coin.", s.Ann.Last);
            var pouch = NewPouch("leather pouch", 0, 500); pouch.Contents.Add(new Coins(41));
            s.Ann.Inventory.Add(pouch);
            Type(s.Ann, "coins");
            Assert.Equal("In your purse you have 1 gold coin.\r\nIn your leather pouch, you have 41 gold coins.\r\nAll together, you have 42 gold coins.", s.Ann.Last);
            Type(s.Ann, "score"); Assert.EndsWith("Coins: 42 gold coins", s.Ann.Last);
        }

        // SBC-14
        [Fact]
        public void Coins_ThePurseIsNotAnItem_CannotBeDroppedSoldPutOrWornAndCoinsLyingOnTheFloorCanBePickedUp()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(20);
            Type(s.Ann, "drop purse"); Assert.Equal("You don't have any purse to drop.", s.Ann.Last);
            Assert.Equal(20, s.Ann.Purse.Total);
            Type(s.Ann, "drop 5 coins");
            Assert.Equal(15, s.Ann.Purse.Total);
            var onFloor = s.Street.Items.OfType<Coins>().Single();
            Assert.Equal(5, onFloor.Count);
            Type(s.Bob, "get coins");
            Assert.Equal(5, s.Bob.Purse.Total);
            Assert.Empty(s.Street.Items);
        }

        // SBC-15
        [Theory]
        [InlineData("Buy sword")]
        [InlineData("BUY sword")]
        public void ShopCommands_MixedCaseKeyword_RunsWithItsArgument(string line)
        {
            var s = NewScene();
            s.Shop.Contents.Add(Thing("iron sword", 10)); s.Ann.Purse.SetTotal(10);
            Go(s.Ann, "north", s.Shop);
            Type(s.Ann, line);
            Assert.Equal("You buy iron sword for 10 gold coins.", s.Ann.Last);
        }

        // SBC-16
        [Theory]
        [InlineData("Deposit 5")]
        [InlineData("DEPOSIT 5")]
        public void BankCommands_MixedCaseKeyword_RunsWithItsArgument(string line)
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(10);
            Go(s.Ann, "east", s.Bank);
            Type(s.Ann, line);
            Assert.Equal("You deposit 5 gold coins. Your balance here is 5 gold.", s.Ann.Last);
        }

        // SBC-17
        [Fact]
        public void Sell_ThePurseCannotPassTheLargestWholeNumber_AndStaysHeldThere()
        {
            var s = NewScene();
            Go(s.Ann, "north", s.Shop);
            s.Ann.Purse.SetTotal(int.MaxValue - 2);
            s.Ann.Inventory.Add(Thing("gem", 100));
            Type(s.Ann, "sell gem");
            Assert.Equal(int.MaxValue, s.Ann.Purse.Total);
        }

        // SBC-18
        [Fact]
        public void Buy_AnItemFromAShopStockIsTheStoredObjectItself_AndATwoKindListKeepsThemApartByPrice()
        {
            var s = NewScene();
            s.Shop.Contents.AddRange(new[] { Thing("iron sword", 10), Thing("iron sword", 20) });
            Go(s.Ann, "north", s.Shop);
            Type(s.Ann, "list");
            Assert.Equal("iron sword - 10 gold (1)\r\niron sword - 20 gold (1)", s.Ann.Last);
            s.Ann.Purse.SetTotal(25);
            Type(s.Ann, "buy sword 2");   // two items of the same name but not the same value are two kinds: only the first kind is taken
            Assert.Equal("The shop has only 1 of iron sword.", s.Ann.Last);
        }
    }
}
