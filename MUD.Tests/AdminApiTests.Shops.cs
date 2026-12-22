using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using Xunit;

namespace MUD.Tests
{
    // The Admin service tests for shops (specs/SHOPS.md): the Shop of a room, the value of an item template and the purse of a player.
    public partial class AdminApiTests
    {
        private static FakeItemTemplateRepository ShopLibrary()
        {
            var items = new FakeItemTemplateRepository();
            items.Items["t.sword"] = new ItemTemplate { Id = "t.sword", Area = "t", Short = "a sword", Long = "A sword.", Value = 30 };
            items.Items["t.hat"] = new ItemTemplate { Id = "t.hat", Area = "t", Short = "a hat", Long = "A hat.", Value = 4 };
            return items;
        }

        // The same admin service as the fixture's, but with an item template library to stock shops from.
        private static AdminApi WithLibrary(Fixture f, FakeItemTemplateRepository items)
        {
            return new AdminApi(f.Host, f.Players, f.Rooms, f.Audit, f.Sessions, new FakeClock(), f.Log.Add, max => 0, f.Modules, null, null, null, null, items,
                learnedCommands: () => new[] { "whistle", "hide" });
        }

        private static RoomEditRequest ShopEdit(string token, int sell, int buy, params (string template, int count)[] stock)
        {
            RoomEditRequest edit = Fixture.Edit(token, "t.hall", "room t.hall", "long t.hall", "t", "exitaa", "t.start");
            edit.ShopSet = true;
            edit.Shop = new RoomShop { SellPercent = sell, BuyPercent = buy };
            foreach (var line in stock) { edit.Shop.StartingStock.Add(new ShopStockLine { Template = line.template, Count = line.count }); }
            return edit;
        }

        [Fact]
        public void MakingARoomAShopStocksItOnceFromTheTemplates_StoresItAndAuditsIt()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApi api = WithLibrary(f, ShopLibrary());
            string token = f.Login("cris");

            RoomEditReply reply = api.UpdateRoom(ShopEdit(token, 120, 40, ("t.sword", 2), ("t.hat", 1)));

            Assert.Equal(AdminResult.Ok, reply.Result);
            var live = Assert.IsType<ShopRoom>(f.Rooms.Cache["t.hall"]);
            Assert.Equal((120, 40, true, 3), (live.SellPercent, live.BuyPercent, live.Stocked, live.Contents.Count));
            Assert.Equal(new[] { 30, 30, 4 }, live.Contents.Select(i => i.Value).OrderByDescending(v => v).ToArray());
            BsonDocument stored = f.Rooms.Stored["t.hall"];
            Assert.Equal(3, stored["stock"].AsBsonArray.Count);
            Assert.Equal(120, stored["sellPercent"].AsInt32);
            Assert.Empty(f.Rooms.Cache["t.hall"].Items);
            AuditRecord row = f.Audit.Rows.Single(r => r.Field == "shop");
            Assert.True(row.Old.IsBsonNull);
            Assert.Equal(120, row.New["sellPercent"].AsInt32);
            // The reply and a later read show the percents, the starting stock and how many items are in stock.
            Assert.Equal((120, 40, 3), (reply.Room.Shop.SellPercent, reply.Room.Shop.BuyPercent, reply.Room.Shop.ItemsInStock));
            Assert.Equal(new[] { "t.sword", "t.hat" }, api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room.Shop.StartingStock.Select(l => l.Template).ToArray());
        }

        [Fact]
        public void ChangingTheShopLaterKeepsTheStock_AndNeverRestocks()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApi api = WithLibrary(f, ShopLibrary());
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, api.UpdateRoom(ShopEdit(token, 100, 50, ("t.sword", 2))).Result);
            ((ShopRoom)f.Rooms.Cache["t.hall"]).Contents.RemoveAt(0);   // one sword was bought
            f.Rooms.Cache["t.hall"].SaveState();

            RoomEditReply reply = api.UpdateRoom(ShopEdit(token, 90, 50, ("t.sword", 5), ("t.hat", 5)));

            Assert.Equal(AdminResult.Ok, reply.Result);
            var live = Assert.IsType<ShopRoom>(f.Rooms.Cache["t.hall"]);
            Assert.Equal((90, 1), (live.SellPercent, live.Contents.Count));
            Assert.Equal(2, live.StartingStock.Count);
            Assert.Equal(1, f.Rooms.Stored["t.hall"]["stock"].AsBsonArray.Count);
            Assert.Equal(1, reply.Room.Shop.ItemsInStock);
            // Saving the same form again changes nothing.
            Assert.Equal(AdminResult.NoChange, api.UpdateRoom(ShopEdit(token, 90, 50, ("t.sword", 5), ("t.hat", 5))).Result);
        }

        [Fact]
        public void ASaveThatDoesNotSayAnythingAboutTheShopLeavesItAlone_AndShopSetWithNoShopRemovesIt()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApi api = WithLibrary(f, ShopLibrary());
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, api.UpdateRoom(ShopEdit(token, 100, 50, ("t.sword", 1))).Result);

            RoomEditRequest older = Fixture.Edit(token, "t.hall", "a new short", "a new long", "t", "exitaa", "t.start");
            Assert.Equal(AdminResult.Ok, api.UpdateRoom(older).Result);
            Assert.IsType<ShopRoom>(f.Rooms.Cache["t.hall"]);

            RoomEditRequest remove = Fixture.Edit(token, "t.hall", "a new short", "a new long", "t", "exitaa", "t.start");
            remove.ShopSet = true;
            Assert.Equal(AdminResult.Ok, api.UpdateRoom(remove).Result);
            Assert.IsType<Room>(f.Rooms.Cache["t.hall"]);
            Assert.False(f.Rooms.Stored["t.hall"].Contains("stock"));
            Assert.Null(api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room.Shop);
        }

        [Fact]
        public void ABadShopIsRefusedWithAFieldErrorAndNothingChanges()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApi api = WithLibrary(f, ShopLibrary());
            string token = f.Login("cris");

            foreach (RoomEditRequest bad in new[]
            {
                ShopEdit(token, -1, 50), ShopEdit(token, 100, 10001), ShopEdit(token, 100, 50, ("t.sword", 0)), ShopEdit(token, 100, 50, ("t.nothing", 1)), ShopEdit(token, 100, 50, ("", 1)),
            })
            {
                RoomEditReply reply = api.UpdateRoom(bad);
                Assert.Equal(AdminResult.Invalid, reply.Result);
                Assert.Contains(reply.Errors, e => e.Field == "Shop");
            }
            Assert.IsType<Room>(f.Rooms.Cache["t.hall"]);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void ACreatedRoomCanBeAShop()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApi api = WithLibrary(f, ShopLibrary());
            string token = f.Login("cris");
            var request = new RoomEditRequest { Token = token, Key = "t.store", ShortDescription = "a store", LongDescription = "A store.", Area = "t", ShopSet = true, Shop = new RoomShop { SellPercent = 100, BuyPercent = 50 } };
            request.Shop.StartingStock.Add(new ShopStockLine { Template = "t.hat", Count = 2 });
            request.Exits.Add(new RoomExit { Name = "out", To = "t.hall" });

            RoomEditReply reply = api.CreateRoom(request);

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(2, ((ShopRoom)f.Rooms.Cache["t.store"]).Contents.Count);
            Assert.Equal(2, reply.Room.Shop.ItemsInStock);
        }

        [Fact]
        public void AnItemTemplateHasAValue_StoredWhenNotZero_ChangedAndRefusedWhenNegative()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            var items = new FakeItemTemplateRepository();
            AdminApi api = new AdminApi(f.Host, f.Players, f.Rooms, f.Audit, f.Sessions, new FakeClock(), f.Log.Add, max => 0, f.Modules, null, null, null, new FakeAreaRepository().With("t"), items);
            string token = f.Login("cris");
            var record = new ItemTemplateRecord { Id = "t.gem", Area = "t", Short = "a gem", Long = "A gem.", Value = 75 };

            ItemTemplateEditReply created = api.CreateItemTemplate(new SaveItemTemplateRequest { Token = token, Template = record });
            Assert.Equal(AdminResult.Ok, created.Result);
            Assert.Equal(75, created.Template.Value);
            Assert.Equal(75, items.Items["t.gem"].ToBsonDocument()["value"].AsInt32);
            Assert.Equal(75, items.Items["t.gem"].ToItem().Value);

            record.Value = 80;
            Assert.Equal(AdminResult.Ok, api.UpdateItemTemplate(new SaveItemTemplateRequest { Token = token, Template = record }).Result);
            Assert.Contains(f.Audit.Rows, r => r.Field == "value" && r.Old.AsInt32 == 75 && r.New.AsInt32 == 80);

            record.Value = -1;
            ItemTemplateEditReply bad = api.UpdateItemTemplate(new SaveItemTemplateRequest { Token = token, Template = record });
            Assert.Equal(AdminResult.Invalid, bad.Result);
            Assert.Contains(bad.Errors, e => e.Field == "Value");

            record.Value = 0;
            Assert.Equal(AdminResult.Ok, api.UpdateItemTemplate(new SaveItemTemplateRequest { Token = token, Template = record }).Result);
            Assert.False(items.Items["t.gem"].ToBsonDocument().Contains("value"));
        }

        [Fact]
        public void APlayersCoinsAreShownAndSetByTheAdminApi_OnlyWhenSent_AndNeverNegative()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            pat.Purse.SetTotal(12);
            f.Players.Stored[pat.Id] = pat.ToBsonDocument();
            string token = f.Login("cris");
            Assert.Equal(12, f.Api.GetPlayer(new GetPlayerRequest { Token = token, NameKey = "pat" }).Player.Coins);

            UpdatePlayerRequest keep = PlayerEdit(token, "pat");
            Assert.Equal(AdminResult.NoChange, f.Api.UpdatePlayer(keep).Result);
            Assert.Equal(12, pat.Purse.Total);

            UpdatePlayerRequest set = PlayerEdit(token, "pat");
            set.Coins = 500;
            UpdatePlayerReply reply = f.Api.UpdatePlayer(set);
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(500, pat.Purse.Total);
            Assert.Equal(500, reply.Player.Coins);
            Assert.Equal(500, f.Players.Stored[pat.Id]["purse"][0]["count"].AsInt32);
            Assert.Contains(f.Audit.Rows, r => r.Field == "coins" && r.Old.AsInt32 == 12 && r.New.AsInt32 == 500);

            UpdatePlayerRequest negative = PlayerEdit(token, "pat");
            negative.Coins = -3;
            UpdatePlayerReply bad = f.Api.UpdatePlayer(negative);
            Assert.Equal(AdminResult.Invalid, bad.Result);
            Assert.Contains(bad.Errors, e => e.Field == "Coins");
            Assert.Equal(500, pat.Purse.Total);
        }
    }
}
