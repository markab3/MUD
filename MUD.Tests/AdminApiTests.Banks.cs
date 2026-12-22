using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using Xunit;

namespace MUD.Tests
{
    // The Admin service tests for a bank room (specs/BANKS.md): the kind `bank`, the read-only bank record, and the refusal to change a bank that holds money.
    public partial class AdminApiTests
    {
        private static RoomEditRequest BankEdit(string token, string key, string kind)
        {
            RoomEditRequest edit = Fixture.Edit(token, key, "room " + key, "long " + key, "t", "exitaa", "t.start");
            edit.Kind = kind;
            return edit;
        }

        [Fact]
        public void ABankRoomSaysItsKindAndItsVaultTotalAndAccounts_ForALiveRoomAndForAStoredDocument_AndAPlainRoomHasNoBankRecord()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            var bank = new BankRoom(f.Rooms) { Id = "t.bank", ShortDescription = "a bank", LongDescription = "A bank.", Area = "t" };
            bank.AddToVault(30);
            bank.Balances["p.ann"] = 20;
            bank.Balances["p.bob"] = 10;
            f.Rooms.Cache["t.bank"] = bank;
            f.Rooms.Stored["t.bank"] = bank.ToBsonDocument(typeof(Room));
            var far = new BankRoom(f.Rooms) { Id = "t.far", ShortDescription = "far", LongDescription = "Far.", Area = "t" };
            far.AddToVault(5);
            far.Balances["p.ann"] = 5;
            f.Rooms.Stored["t.far"] = far.ToBsonDocument(typeof(Room));

            ListRoomsReply list = f.Api.ListRooms(new TokenRequest { Token = token });

            Assert.Equal("bank", list.Rooms.Single(r => r.Key == "t.bank").Kind);
            Assert.Equal((30L, 2), (list.Rooms.Single(r => r.Key == "t.bank").Bank.VaultTotal, list.Rooms.Single(r => r.Key == "t.bank").Bank.Accounts));
            Assert.Equal("bank", list.Rooms.Single(r => r.Key == "t.far").Kind);
            Assert.Equal((5L, 1), (list.Rooms.Single(r => r.Key == "t.far").Bank.VaultTotal, list.Rooms.Single(r => r.Key == "t.far").Bank.Accounts));
            Assert.Equal(30L, f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.bank" }).Room.Bank.VaultTotal);
            Assert.Null(f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room.Bank);
            Assert.Null(list.Rooms.Single(r => r.Key == "t.hall").Bank);
        }

        [Fact]
        public void ARoomIsCreatedAsABank_WithAnEmptyVault_AndTheKindIsAudited()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            var request = new RoomEditRequest { Token = token, Key = "t.vault", ShortDescription = "a vault", LongDescription = "A vault.", Area = "t", Kind = "bank" };
            request.Exits.Add(new RoomExit { Name = "out", To = "t.hall" });

            RoomEditReply reply = f.Api.CreateRoom(request);

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("bank", reply.Room.Kind);
            Assert.Equal((0L, 0), (reply.Room.Bank.VaultTotal, reply.Room.Bank.Accounts));
            var bank = Assert.IsType<BankRoom>(f.Rooms.Cache["t.vault"]);
            Assert.Equal(0, bank.VaultTotal);
            Assert.Equal("bank", f.Audit.Rows.Single(r => r.EntityId == "t.vault" && r.Field == "kind").New.AsString);
        }

        [Fact]
        public void ChangingAPlainRoomToABank_AndAnEmptyBankBackToAPlainRoom_Works_KeepingPeopleAndItems()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Room old = f.Rooms.Cache["t.hall"];
            old.Items.Add(new InventoryItem { Id = "i.rock", ShortDescription = "a rock", LongDescription = "A rock." });
            var person = new AdminApiPerson("Dee", f.Players);
            old.EnterRoom(person, null);
            person.CurrentLocation = old;

            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(BankEdit(token, "t.hall", "bank")).Result);

            var bank = Assert.IsType<BankRoom>(f.Rooms.Cache["t.hall"]);
            Assert.Same(bank, person.CurrentLocation);
            Assert.Equal("a rock", bank.Items.Single().ShortDescription);
            Assert.Contains("BankRoom", f.Rooms.Stored["t.hall"]["_t"].ToString());

            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(BankEdit(token, "t.hall", "room")).Result);
            Assert.IsType<Room>(f.Rooms.Cache["t.hall"]);
            foreach (string field in BankRoom.OwnedFields) { Assert.False(f.Rooms.Stored["t.hall"].Contains(field), field); }
        }

        [Fact]
        public void ABankThatHoldsMoneyIsNotChangedToAnotherKind_TheSentenceNamesTheVaultTotal_AndNothingChanges()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(BankEdit(token, "t.hall", "bank")).Result);
            var bank = (BankRoom)f.Rooms.Cache["t.hall"];
            bank.AddToVault(30);
            bank.Balances["p.ann"] = 30;
            int audited = f.Audit.Rows.Count;

            foreach (string kind in new[] { "room", "shop" })
            {
                RoomEditReply reply = f.Api.UpdateRoom(BankEdit(token, "t.hall", kind));
                Assert.Equal(AdminResult.Invalid, reply.Result);
                Assert.Contains(reply.Errors, e => e.Field == "Kind" && e.Message == "The vault holds 30 gold, so this bank cannot become a room of type " + kind + ".");
            }
            Assert.Same(bank, f.Rooms.Cache["t.hall"]);
            Assert.Equal(30, bank.VaultTotal);
            Assert.Equal(audited, f.Audit.Rows.Count);

            // Saving it as a bank still works.
            RoomEditRequest same = BankEdit(token, "t.hall", "bank");
            same.ShortDescription = "a new short";
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(same).Result);
            Assert.Equal(30, ((BankRoom)f.Rooms.Cache["t.hall"]).VaultTotal);
        }

        [Fact]
        public void MovingABankRoomMakesABankRoomUnderTheNewKey_WithItsVaultAndBalances()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.Host.StartRoomKey = "t.start";
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(BankEdit(token, "t.hall", "bank")).Result);
            var bank = (BankRoom)f.Rooms.Cache["t.hall"];
            bank.AddToVault(30);
            bank.Balances["p.ann"] = 30;

            RoomEditReply reply = f.Api.MoveRoom(new MoveRoomRequest { Token = token, Key = "t.hall", NewArea = "t", NewLocalKey = "market" });

            Assert.Equal(AdminResult.Ok, reply.Result);
            var moved = Assert.IsType<BankRoom>(f.Rooms.Cache["t.market"]);
            Assert.Equal((30L, 30), (moved.VaultTotal, moved.BalanceOf("p.ann")));
            Assert.Equal("bank", reply.Room.Kind);
        }
    }
}
