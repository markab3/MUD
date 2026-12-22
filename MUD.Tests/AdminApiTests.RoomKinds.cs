using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using Xunit;

namespace MUD.Tests
{
    // The Admin service tests for the kind of a room (specs/ROOM_FILES.md section 4a): the additive `kind` field, creating a room of a kind,
    // changing the kind of an existing room, and moving a room of a kind.
    public partial class AdminApiTests
    {
        private static RoomEditRequest KindEdit(string token, string key, string kind)
        {
            RoomEditRequest edit = Fixture.Edit(token, key, "room " + key, "long " + key, "t", "exitaa", "t.start");
            edit.Kind = kind;
            return edit;
        }

        [Fact]
        public void EveryRoomDetailSaysItsKind_ForALiveRoomAndForAStoredDocument()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            var shop = new ShopRoom(f.Rooms) { Id = "t.store", ShortDescription = "a store", LongDescription = "A store.", Area = "t" };
            f.Rooms.Cache["t.store"] = shop;
            f.Rooms.Stored["t.store"] = shop.ToBsonDocument(typeof(Room));
            // A stored shop that is not live: listed from its document, which names the class.
            f.Rooms.Stored["t.far"] = new BsonDocument { { "ShortDescription", "far" }, { "LongDescription", "Far." }, { "Area", "t" }, { "_t", new BsonArray { "Entity", "GameObject", "Room", "ShopRoom" } } };

            ListRoomsReply list = f.Api.ListRooms(new TokenRequest { Token = token });

            Assert.Equal("room", list.Rooms.Single(r => r.Key == "t.hall").Kind);
            Assert.Equal("shop", list.Rooms.Single(r => r.Key == "t.store").Kind);
            Assert.Equal("shop", list.Rooms.Single(r => r.Key == "t.far").Kind);
            Assert.Equal("shop", f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.store" }).Room.Kind);
            Assert.Equal("room", f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room.Kind);
        }

        [Fact]
        public void ARoomIsCreatedOfTheKindTheRequestNames_PlainWhenItNamesNone_AndAnotherWordIsRefused()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditRequest Make(string key, string kind)
            {
                var request = new RoomEditRequest { Token = token, Key = key, ShortDescription = "a place", LongDescription = "A place.", Area = "t", Kind = kind };
                request.Exits.Add(new RoomExit { Name = "out", To = "t.hall" });
                return request;
            }
            var plain = new RoomEditRequest { Token = token, Key = "t.plain", ShortDescription = "a place", LongDescription = "A place.", Area = "t" };
            plain.Exits.Add(new RoomExit { Name = "out", To = "t.hall" });

            Assert.Equal(AdminResult.Ok, f.Api.CreateRoom(plain).Result);
            Assert.Equal(AdminResult.Ok, f.Api.CreateRoom(Make("t.store", "shop")).Result);
            Assert.Equal(AdminResult.Ok, f.Api.CreateRoom(Make("t.room", "room")).Result);

            Assert.IsType<Room>(f.Rooms.Cache["t.plain"]);
            Assert.IsType<ShopRoom>(f.Rooms.Cache["t.store"]);
            Assert.IsType<Room>(f.Rooms.Cache["t.room"]);
            // A shop made with no shop part has the default percents.
            Assert.Equal((100, 50), (((ShopRoom)f.Rooms.Cache["t.store"]).SellPercent, ((ShopRoom)f.Rooms.Cache["t.store"]).BuyPercent));
            Assert.Equal("shop", f.Audit.Rows.Single(r => r.EntityId == "t.store" && r.Field == "kind").New.AsString);
            Assert.DoesNotContain(f.Audit.Rows, r => r.EntityId == "t.plain" && r.Field == "kind");

            RoomEditReply bad = f.Api.CreateRoom(Make("t.bank", "castle"));
            Assert.Equal(AdminResult.Invalid, bad.Result);
            Assert.Contains(bad.Errors, e => e.Field == "Kind" && e.Message == "The room type must be one of room, shop, bank.");
            Assert.False(f.Rooms.Stored.ContainsKey("t.bank"));
        }

        [Fact]
        public void ChangingAPlainRoomToAShop_MakesAShopRoomInPlace_KeepsItsPeopleAndItems_StocksIt_AndAuditsTheKind()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApi api = WithLibrary(f, ShopLibrary());
            string token = f.Login("cris");
            Room old = f.Rooms.Cache["t.hall"];
            old.Items.Add(new InventoryItem { Id = "i.rock", ShortDescription = "a rock", LongDescription = "A rock." });
            var person = new AdminApiPerson("Dee", f.Players);
            old.EnterRoom(person, null);
            person.CurrentLocation = old;
            RoomEditRequest edit = KindEdit(token, "t.hall", "shop");
            edit.ShopSet = true;
            edit.Shop = new RoomShop { SellPercent = 110, BuyPercent = 40 };
            edit.Shop.StartingStock.Add(new ShopStockLine { Template = "t.hat", Count = 2 });

            RoomEditReply reply = api.UpdateRoom(edit);

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("shop", reply.Room.Kind);
            var now = Assert.IsType<ShopRoom>(f.Rooms.Cache["t.hall"]);
            Assert.NotSame(old, now);
            Assert.Equal((110, 40, 2), (now.SellPercent, now.BuyPercent, now.Contents.Count));
            Assert.Same(now, person.CurrentLocation);
            Assert.Contains(person, now.Occupants);
            Assert.Empty(old.Occupants);
            Assert.Equal("a rock", now.Items.Single().ShortDescription);
            BsonDocument stored = f.Rooms.Stored["t.hall"];
            Assert.Equal("ShopRoom", stored["_t"].IsBsonArray ? stored["_t"].AsBsonArray.Last().AsString : stored["_t"].AsString);
            Assert.Equal(2, stored["stock"].AsBsonArray.Count);
            Assert.Equal("room t.hall", stored["ShortDescription"].AsString);
            AuditRecord row = f.Audit.Rows.Single(r => r.Field == "kind");
            Assert.Equal(("room", "shop"), (row.Old.AsString, row.New.AsString));
            Assert.Contains(f.Audit.Rows, r => r.Field == "shop");
        }

        [Fact]
        public void ChangingAShopToAPlainRoom_DropsWhatOnlyAShopOwns_KeepsTheRest_AndTheStoredDocumentIsPlain()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApi api = WithLibrary(f, ShopLibrary());
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, api.UpdateRoom(ShopEdit(token, 120, 40, ("t.sword", 2))).Result);
            Assert.IsType<ShopRoom>(f.Rooms.Cache["t.hall"]);
            Room before = f.Rooms.Cache["t.hall"];
            before.Items.Add(new InventoryItem { Id = "i.rock", ShortDescription = "a rock", LongDescription = "A rock." });
            RoomEditRequest edit = KindEdit(token, "t.hall", "room");

            RoomEditReply reply = api.UpdateRoom(edit);

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("room", reply.Room.Kind);
            Assert.Null(reply.Room.Shop);
            var now = f.Rooms.Cache["t.hall"];
            Assert.IsType<Room>(now);
            Assert.Equal("a rock", now.Items.Single().ShortDescription);
            BsonDocument stored = f.Rooms.Stored["t.hall"];
            foreach (string field in ShopRoom.OwnedFields) { Assert.False(stored.Contains(field), field); }
            Assert.DoesNotContain("ShopRoom", stored.GetValue("_t", string.Empty).ToString());
            Assert.Equal(("shop", "room"), (f.Audit.Rows.Last(r => r.Field == "kind").Old.AsString, f.Audit.Rows.Last(r => r.Field == "kind").New.AsString));
        }

        [Fact]
        public void TheKindIsLeftAloneWhenTheRequestSaysNothingAboutIt_AndSavingTheSameKindChangesNothing()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApi api = WithLibrary(f, ShopLibrary());
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, api.UpdateRoom(ShopEdit(token, 100, 50, ("t.sword", 1))).Result);

            RoomEditRequest older = Fixture.Edit(token, "t.hall", "a new short", "a new long", "t", "exitaa", "t.start");
            Assert.Equal(AdminResult.Ok, api.UpdateRoom(older).Result);
            Assert.IsType<ShopRoom>(f.Rooms.Cache["t.hall"]);

            RoomEditRequest same = KindEdit(token, "t.hall", "shop");
            same.ShortDescription = "a new short"; same.LongDescription = "a new long";
            Assert.Equal(AdminResult.NoChange, api.UpdateRoom(same).Result);
        }

        [Fact]
        public void AWordThatIsNoKind_AndAShopSentForAnotherKind_AreRefusedWithAFieldError()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApi api = WithLibrary(f, ShopLibrary());
            string token = f.Login("cris");

            RoomEditReply unknown = api.UpdateRoom(KindEdit(token, "t.hall", "castle"));
            Assert.Equal(AdminResult.Invalid, unknown.Result);
            Assert.Contains(unknown.Errors, e => e.Field == "Kind");

            RoomEditRequest mixed = ShopEdit(token, 100, 50);
            mixed.Kind = "room";
            RoomEditReply refused = api.UpdateRoom(mixed);
            Assert.Equal(AdminResult.Invalid, refused.Result);
            Assert.Contains(refused.Errors, e => e.Field == "Shop" && e.Message == "Only a room of type shop has a shop.");
            Assert.IsType<Room>(f.Rooms.Cache["t.hall"]);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void MovingAShopRoomMakesAShopRoomUnderTheNewKey_WithItsStock()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.Host.StartRoomKey = "t.start";
            AdminApi api = WithLibrary(f, ShopLibrary());
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, api.UpdateRoom(ShopEdit(token, 120, 40, ("t.sword", 2))).Result);

            RoomEditReply reply = api.MoveRoom(new MoveRoomRequest { Token = token, Key = "t.hall", NewArea = "t", NewLocalKey = "market" });

            Assert.Equal(AdminResult.Ok, reply.Result);
            var moved = Assert.IsType<ShopRoom>(f.Rooms.Cache["t.market"]);
            Assert.Equal((120, 40, true, 2), (moved.SellPercent, moved.BuyPercent, moved.Stocked, moved.Contents.Count));
            Assert.Equal("shop", reply.Room.Kind);
        }
    }
}
