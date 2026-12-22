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
    // Banks (specs/BANKS.md): the BankRoom kind, the deposit, withdraw and balance commands driven the way players do it (a typed line goes into
    // Player.DataReceivedHandler of real Players in a real Room of a real World), the stored vault and balances, and the area file key `type: bank`.
    // No Mongo, no network.
    [Collection("World construction")]
    public class BankTests
    {
        private class BankPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public BankPlayer(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
            public string Last { get { return Heard.Last(); } }
        }

        private class Scene
        {
            public World World;
            public BankRoom Bank, OtherBank;
            public ShopRoom Shop;
            public Room Street;
            public FakeRoomRepo BankRepo;
            public BankPlayer Ann, Bob;
        }

        private static BankPlayer Join(Scene s, string name, Room room)
        {
            var p = new BankPlayer(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        // Two banks, a shop and a street; Ann and Bob in the first bank.
        private static Scene NewScene()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            var s = new Scene { World = world };
            s.BankRepo = new FakeRoomRepo();
            s.Bank = new BankRoom(s.BankRepo) { Id = "t.bank", ShortDescription = "a bank", LongDescription = "A bank." };
            s.OtherBank = new BankRoom(new FakeRoomRepo()) { Id = "t.bank2", ShortDescription = "another bank", LongDescription = "Another bank." };
            s.Shop = new ShopRoom(new FakeRoomRepo()) { Id = "t.shop", ShortDescription = "a shop", LongDescription = "A shop." };
            s.Street = new Room(new FakeRoomRepo()) { Id = "t.street", ShortDescription = "a street", LongDescription = "A street." };
            s.Ann = Join(s, "Ann", s.Bank); s.Bob = Join(s, "Bob", s.Bank);
            s.Ann.Heard.Clear(); s.Bob.Heard.Clear();
            return s;
        }

        private static void Type(BankPlayer p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); }

        private static void MoveTo(BankPlayer p, Room room) { room.EnterRoom(p, p.PlayerName + " arrives"); p.CurrentLocation = room; p.CurrentLocationId = room.Id; }

        // ---------------------------------------------------------------- deposit

        [Fact]
        public void Deposit_MovesCoinsFromThePurseToTheVault_GrowsTheBalance_SavesRoomAndPlayer_AndTellsTheRoom()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(40);
            Type(s.Ann, "deposit 25");
            Assert.Equal("You deposit 25 gold coins. Your balance here is 25 gold.", s.Ann.Last);
            Assert.Equal(15, s.Ann.Purse.Total);
            Assert.Equal(25, s.Bank.VaultTotal);
            Assert.Equal(25, s.Bank.BalanceOf("p.ann"));
            Assert.Contains("Ann makes a deposit.", s.Bob.Heard);
            Assert.Equal(15, s.Ann.Repo.Docs["p.ann"]["purse"][0]["count"].AsInt32);
            Assert.Equal(25, s.BankRepo.Docs["t.bank"]["vault"][0]["count"].AsInt32);
            Assert.Equal(25, s.BankRepo.Docs["t.bank"]["balances"][0]["v"].AsInt32);
            Assert.Empty(s.BankRepo.Docs["t.bank"]["Items"].AsBsonArray);
            Assert.Empty(s.Bank.Items);

            Type(s.Ann, "deposit 5");
            Assert.Equal("You deposit 5 gold coins. Your balance here is 30 gold.", s.Ann.Last);
            Assert.Single(s.Bank.Contents);
        }

        [Fact]
        public void DepositAll_PutsTheWholePurseInTheVault()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(7);
            Type(s.Ann, "deposit all");
            Assert.Equal("You deposit 7 gold coins. Your balance here is 7 gold.", s.Ann.Last);
            Assert.Equal(0, s.Ann.Purse.Total);
            Assert.Equal(7, s.Bank.VaultTotal);
        }

        [Fact]
        public void Deposit_RefusesNothingToDeposit_NotEnoughCoins_AndABadAmount_AndChangesNothing()
        {
            var s = NewScene();
            Type(s.Ann, "deposit all");
            Assert.Equal("You have no coins in your purse to deposit.", s.Ann.Last);
            s.Ann.Purse.SetTotal(10);
            Type(s.Ann, "deposit 11");
            Assert.Equal("You can't deposit 11 gold coins: you have only 10 gold coins in your purse.", s.Ann.Last);
            foreach (string bad in new[] { "0", "-5", "ten", "1.5", "99999999999" })
            {
                Type(s.Ann, "deposit " + bad);
                Assert.Equal("That is not an amount of gold. Syntax: deposit <amount> or deposit all", s.Ann.Last);
            }
            Type(s.Ann, "deposit");
            Assert.Equal("Deposit how much? Syntax: deposit <amount> or deposit all", s.Ann.Last);
            Assert.Equal(10, s.Ann.Purse.Total);
            Assert.Equal(0, s.Bank.VaultTotal);
            Assert.Empty(s.Bank.Balances);
        }

        [Fact]
        public void Deposit_UsesOnlyThePurse_CoinsInAContainerAreNotTouched()
        {
            var s = NewScene();
            var pouch = new Pouch { Id = "i.pouch", ShortDescription = "a pouch", LongDescription = "A pouch.", Handles = new List<string> { "pouch" }, Capacity = 1000 };
            pouch.Contents.Add(new Coins(50));
            s.Ann.Inventory.Add(pouch);
            Type(s.Ann, "deposit 5");
            Assert.Equal("You can't deposit 5 gold coins: you have only 0 gold coins in your purse.", s.Ann.Last);
            Assert.Equal(50, ((Coins)pouch.Contents.Single()).Count);
        }

        // ---------------------------------------------------------------- withdraw

        [Fact]
        public void Withdraw_ShrinksTheBalance_MovesCoinsFromTheVaultToThePurse_AndSavesPlayerAndRoom()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(40);
            Type(s.Ann, "deposit all");
            Type(s.Ann, "withdraw 15");
            Assert.Equal("You withdraw 15 gold coins. Your balance here is 25 gold.", s.Ann.Last);
            Assert.Equal(15, s.Ann.Purse.Total);
            Assert.Equal(25, s.Bank.VaultTotal);
            Assert.Equal(25, s.Bank.BalanceOf("p.ann"));
            Assert.Contains("Ann makes a withdrawal.", s.Bob.Heard);
            Assert.Equal(15, s.Ann.Repo.Docs["p.ann"]["purse"][0]["count"].AsInt32);
            Assert.Equal(25, s.BankRepo.Docs["t.bank"]["vault"][0]["count"].AsInt32);

            Type(s.Ann, "withdraw all");
            Assert.Equal("You withdraw 25 gold coins. Your balance here is 0 gold.", s.Ann.Last);
            Assert.Equal(40, s.Ann.Purse.Total);
            Assert.Equal(0, s.Bank.VaultTotal);
            Assert.Empty(s.Bank.Balances);
            Assert.Empty(s.Bank.Contents);
        }

        [Fact]
        public void Withdraw_RefusesABalanceThatIsTooLow_NoBalance_ABadAmount_AndTooMuchToCarry()
        {
            var s = NewScene();
            Type(s.Ann, "withdraw all");
            Assert.Equal("You have no balance here.", s.Ann.Last);
            s.Ann.Purse.SetTotal(10);
            Type(s.Ann, "deposit all");
            Type(s.Ann, "withdraw 11");
            Assert.Equal("You can't withdraw 11 gold: your balance here is 10 gold.", s.Ann.Last);
            foreach (string bad in new[] { "0", "-5", "ten", "2.5" })
            {
                Type(s.Ann, "withdraw " + bad);
                Assert.Equal("That is not an amount of gold. Syntax: withdraw <amount> or withdraw all", s.Ann.Last);
            }
            Type(s.Ann, "withdraw");
            Assert.Equal("Withdraw how much? Syntax: withdraw <amount> or withdraw all", s.Ann.Last);
            Assert.Equal(10, s.Bank.BalanceOf("p.ann"));

            // The coins weigh 1 each; a purse that is nearly the most a living may carry cannot take more.
            s.Ann.Purse.SetTotal(Living.MaxCarriedWeight - 5);
            Type(s.Ann, "withdraw 10");
            Assert.Equal("You can't carry that much: it is too heavy.", s.Ann.Last);
            Assert.Equal(Living.MaxCarriedWeight - 5, s.Ann.Purse.Total);
            Assert.Equal(10, s.Bank.VaultTotal);
            Type(s.Ann, "withdraw 5");
            Assert.Equal(Living.MaxCarriedWeight, s.Ann.Purse.Total);
        }

        // ---------------------------------------------------------------- balance

        [Fact]
        public void Balance_SaysTheGoldHere_OrThatThereIsNone_AlsoTypedCheckBalance()
        {
            var s = NewScene();
            Type(s.Ann, "balance");
            Assert.Equal("You have no balance here.", s.Ann.Last);
            Type(s.Ann, "check balance");
            Assert.Equal("You have no balance here.", s.Ann.Last);
            s.Ann.Purse.SetTotal(25);
            Type(s.Ann, "deposit 25");
            Type(s.Ann, "balance");
            Assert.Equal("Your balance here is 25 gold.", s.Ann.Last);
            Type(s.Ann, "check balance");
            Assert.Equal("Your balance here is 25 gold.", s.Ann.Last);
            Type(s.Bob, "balance");
            Assert.Equal("You have no balance here.", s.Bob.Last);
        }

        // ---------------------------------------------------------------- local balances, the invariant

        [Fact]
        public void BalancesAreLocalToTheRoom_TheSamePlayerHasASeparateBalanceInEveryBank()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(100);
            Type(s.Ann, "deposit 30");
            MoveTo(s.Ann, s.OtherBank);
            Type(s.Ann, "balance");
            Assert.Equal("You have no balance here.", s.Ann.Last);
            Type(s.Ann, "withdraw 1");
            Assert.Equal("You can't withdraw 1 gold: your balance here is 0 gold.", s.Ann.Last);
            Type(s.Ann, "deposit 20");
            Type(s.Ann, "balance");
            Assert.Equal("Your balance here is 20 gold.", s.Ann.Last);
            Assert.Equal((30, 20), (s.Bank.BalanceOf("p.ann"), s.OtherBank.BalanceOf("p.ann")));
            Assert.Equal((30L, 20L), (s.Bank.VaultTotal, s.OtherBank.VaultTotal));
        }

        [Fact]
        public void TheVaultHoldsAtLeastTheSumOfTheBalances_AfterEveryDepositAndWithdrawal()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(100); s.Bob.Purse.SetTotal(100);
            foreach (string line in new[] { "deposit 30", "deposit 12", "withdraw 7", "withdraw all", "deposit all" })
            {
                Type(s.Ann, line);
                Assert.True(s.Bank.VaultTotal >= s.Bank.Balances.Values.Sum(), line);
                Type(s.Bob, line);
                Assert.True(s.Bank.VaultTotal >= s.Bank.Balances.Values.Sum(), line);
            }
            Assert.Equal(s.Bank.Balances.Values.Sum(), s.Bank.VaultTotal);
            Assert.Equal(200, s.Bank.VaultTotal + s.Ann.Purse.Total + s.Bob.Purse.Total);
        }

        [Fact]
        public void AVaultEditedToHoldLessThanTheBalance_IsNotGuarded_TheWithdrawalIsRefusedAndNothingChanges()
        {
            var s = NewScene();
            s.Bank.Balances["p.ann"] = 10;
            s.Bank.AddToVault(4);
            Type(s.Ann, "withdraw 10");
            Assert.Equal("The vault does not hold that much.", s.Ann.Last);
            Assert.Equal((10, 4L, 0), (s.Bank.BalanceOf("p.ann"), s.Bank.VaultTotal, s.Ann.Purse.Total));
        }

        [Fact]
        public void AnNpcMayUseTheCommandsToo_KeyedByItsId()
        {
            var s = NewScene();
            var mob = new NPC(s.World) { ShortDescription = "a banker", Id = "npc.banker", Race = "human" };
            s.Bank.EnterRoom(mob, null); mob.CurrentLocation = s.Bank;
            mob.Purse.SetTotal(9);
            new DepositCommand().DoCommand(mob, new object[] { "all" });
            Assert.Equal(9, s.Bank.BalanceOf("npc.banker"));
            new WithdrawCommand().DoCommand(mob, new object[] { "4" });
            Assert.Equal((5, 4), (s.Bank.BalanceOf("npc.banker"), mob.Purse.Total));
        }

        // ---------------------------------------------------------------- a bank is not a shop

        [Fact]
        public void TheBankCommandsRefuseOutsideABank_AndTheShopCommandsRefuseInABank()
        {
            var s = NewScene();
            s.Ann.Purse.SetTotal(10);
            foreach (Room elsewhere in new Room[] { s.Shop, s.Street })
            {
                MoveTo(s.Ann, elsewhere);
                foreach (string line in new[] { "deposit 5", "deposit all", "withdraw 5", "withdraw all", "balance", "check balance" })
                {
                    Type(s.Ann, line);
                    Assert.Equal("There is no bank here.", s.Ann.Last);
                }
            }
            Assert.Equal(10, s.Ann.Purse.Total);

            MoveTo(s.Ann, s.Bank);
            foreach (string line in new[] { "list", "buy sword", "sell sword", "value sword" })
            {
                Type(s.Ann, line);
                Assert.Equal("There is no shop here.", s.Ann.Last);
            }
        }

        [Fact]
        public void ABankIsABankOnly_AShopIsAShopOnly_AndTheKindsAreRoomShopBank()
        {
            Assert.Equal(new[] { "room", "shop", "bank" }, Room.Kinds);
            Assert.Equal(typeof(BankRoom), Room.Create("bank", null).GetType());
            Assert.Equal("bank", Room.Create("bank", null).Kind);
            Assert.Equal("bank", Room.KindOfClass("BankRoom"));
            Assert.False(Room.Create("bank", null) is ShopRoom);
            Assert.False(Room.Create("shop", null) is BankRoom);
        }

        // ---------------------------------------------------------------- persistence

        [Fact]
        public void TheVaultAndTheBalancesRoundTripThroughTheDocument_UnderTheNamesVaultAndBalances()
        {
            var s = NewScene();
            s.Bank.AddToVault(30);
            s.Bank.Balances["p.ann"] = 20;
            s.Bank.Balances["p.with.dot"] = 10;

            BsonDocument document = s.Bank.ToBsonDocument(typeof(Room));
            Assert.Equal("BankRoom", document["_t"].IsBsonArray ? document["_t"].AsBsonArray.Last().AsString : document["_t"].AsString);
            Assert.Equal(30, document["vault"][0]["count"].AsInt32);
            Assert.Equal(2, document["balances"].AsBsonArray.Count);

            var loaded = Assert.IsType<BankRoom>(BsonSerializer.Deserialize<Room>(document));
            Assert.Equal(30, loaded.VaultTotal);
            Assert.Equal(new[] { ("p.ann", 20), ("p.with.dot", 10) }, loaded.Balances.OrderBy(p => p.Key).Select(p => (p.Key, p.Value)).ToArray());
            Assert.Equal(2, loaded.Accounts);

            // A stored bank that never had a deposit has an empty vault and no balances.
            var fresh = Assert.IsType<BankRoom>(BsonSerializer.Deserialize<Room>(new BsonDocument { { "_id", "t.new" }, { "_t", new BsonArray { "Entity", "GameObject", "Room", "BankRoom" } } }));
            Assert.Equal((0L, 0), (fresh.VaultTotal, fresh.Accounts));
        }

        [Fact]
        public void SaveStateWritesTheVaultAndTheBalancesWithTheItems_AndNothingOfABankIsWrittenForAPlainRoom()
        {
            var repo = new SyncRoomRepo();
            var bank = new BankRoom(repo) { Id = "t.bank", ShortDescription = "a bank", LongDescription = "A bank." };
            repo.Stored["t.bank"] = bank.ToBsonDocument(typeof(Room));
            bank.AddToVault(12);
            bank.Balances["p.ann"] = 12;

            Assert.True(bank.SaveState());

            Assert.Equal(12, repo.Stored["t.bank"]["vault"][0]["count"].AsInt32);
            Assert.Equal(12, repo.Stored["t.bank"]["balances"][0]["v"].AsInt32);
            var plain = new Room(repo) { Id = "t.plain", ShortDescription = "a hall", LongDescription = "A hall." };
            repo.Stored["t.plain"] = plain.ToBsonDocument(typeof(Room));
            Assert.True(plain.SaveState());
            foreach (string field in BankRoom.OwnedFields) { Assert.False(repo.Stored["t.plain"].Contains(field), field); }
        }

        // ---------------------------------------------------------------- the area file

        private static string Area(string roomLines) { return "area:\n  schema_version: 1\n  prefix: t\n  name: Test\nrooms:\n  - key: hall\n    short: a hall\n    long: A hall.\n" + roomLines; }

        private static string ClassName(BsonDocument document)
        {
            BsonValue names = document.GetValue("_t", BsonNull.Value);
            return names.IsBsonArray ? names.AsBsonArray.Last().AsString : names.IsString ? names.AsString : null;
        }

        [Fact]
        public void TypeBankMakesABankRoom_WithNoVaultOrBalancesInTheFile_AndABankKeyOnAShopOrAShopKeyOnABankIsRefused()
        {
            var store = new FakeStore();
            ImportResult result = new AreaImporter(store, null, new FakeItemTemplateRepository()).Import(Area("    type: bank\n"));
            Assert.True(result.Success, string.Join("; ", result.Errors));
            Assert.Equal("BankRoom", ClassName(store.Docs["t.hall"]));

            ImportResult mixed = new AreaImporter(new FakeStore(), null, new FakeItemTemplateRepository()).Import(Area("    type: bank\n    shop:\n      sellPercent: 100\n"));
            Assert.False(mixed.Success);
            Assert.Contains(mixed.Errors, e => e == "room 'hall': 'shop' is only for a room of type shop.");
            ImportResult unknown = new AreaImporter(new FakeStore(), null, new FakeItemTemplateRepository()).Import(Area("    type: vault\n"));
            Assert.Contains(unknown.Errors, e => e == "room 'hall': 'type' must be one of room, shop, bank.");
        }

        [Fact]
        public void ImportingAgainNeverOverwritesTheVaultOrTheBalances_AndTheExporterWritesOnlyTypeBank_AndTheFileRoundTrips()
        {
            var store = new FakeStore();
            var importer = new AreaImporter(store, null, new FakeItemTemplateRepository());
            Assert.True(importer.Import(Area("    type: bank\n")).Success);
            store.Docs["t.hall"]["vault"] = new BsonArray { new BsonDocument { { "ShortDescription", "30 gold coins" }, { "count", 30 }, { "_t", new BsonArray { "Entity", "GameObject", "InventoryItem", "Coins" } } } };
            store.Docs["t.hall"]["balances"] = new BsonArray { new BsonDocument { { "k", "p.ann" }, { "v", 30 } } };
            BsonDocument before = store.Docs["t.hall"].DeepClone().AsBsonDocument;

            ImportResult again = importer.Import(Area("    type: bank\n"));
            Assert.True(again.Success, string.Join("; ", again.Errors));
            Assert.Equal(1, again.Count(ImportAction.Unchanged));
            Assert.Equal(before, store.Docs["t.hall"]);

            // A changed description is applied, the state stays.
            ImportResult edited = importer.Import(Area("    type: bank\n").Replace("A hall.", "A grand hall."));
            Assert.Equal(1, edited.Count(ImportAction.Update));
            Assert.Equal(before["vault"], store.Docs["t.hall"]["vault"]);
            Assert.Equal(before["balances"], store.Docs["t.hall"]["balances"]);

            var exported = new AreaExporter(store, null, null, new FakeItemTemplateRepository()).ExportArea("t");
            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Contains("type: bank", exported.Yaml);
            Assert.DoesNotContain("vault", exported.Yaml);
            Assert.DoesNotContain("balances", exported.Yaml);
            Assert.DoesNotContain("p.ann", exported.Yaml);
            ImportResult reimport = importer.Import(exported.Yaml);
            Assert.True(reimport.Success, string.Join("; ", reimport.Errors));
            Assert.Equal(0, reimport.Count(ImportAction.Update));
            Assert.Equal(before["vault"], store.Docs["t.hall"]["vault"]);
        }

        [Fact]
        public void ABankBecomesAnotherKindByImportOnlyWhenItsVaultIsEmpty_AndAShopOrRoomBecomesABank()
        {
            var store = new FakeStore();
            var importer = new AreaImporter(store, null, new FakeItemTemplateRepository());
            Assert.True(importer.Import(Area("")).Success);

            ImportResult toBank = importer.Import(Area("    type: bank\n"));
            Assert.True(toBank.Success, string.Join("; ", toBank.Errors));
            Assert.Equal(new[] { "t.hall: room to bank" }, toBank.KindChanges);
            Assert.Equal("BankRoom", ClassName(store.Docs["t.hall"]));

            // Money in the vault: the import is refused and nothing is written.
            store.Docs["t.hall"]["vault"] = new BsonArray { new BsonDocument { { "count", 30 } } };
            ImportResult refused = importer.Import(Area("    type: shop\n"));
            Assert.False(refused.Success);
            Assert.Contains(refused.Errors, e => e == "t.hall: the bank holds 30 gold and cannot become a room of type shop.");
            Assert.Equal("BankRoom", ClassName(store.Docs["t.hall"]));
            Assert.Equal(30, store.Docs["t.hall"]["vault"][0]["count"].AsInt32);

            // An empty vault: it becomes a plain room and the bank fields go.
            store.Docs["t.hall"]["vault"] = new BsonArray();
            ImportResult toShop = importer.Import(Area("    type: shop\n"));
            Assert.True(toShop.Success, string.Join("; ", toShop.Errors));
            Assert.Equal("ShopRoom", ClassName(store.Docs["t.hall"]));
            foreach (string field in BankRoom.OwnedFields) { Assert.False(store.Docs["t.hall"].Contains(field), field); }
        }
    }
}
