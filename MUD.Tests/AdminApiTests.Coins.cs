using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using Xunit;

namespace MUD.Tests
{
    // The Admin service tests for coins (specs/ITEM_KINDS.md, Coins): a coins item template and a shop that does not stock coins.
    public partial class AdminApiTests
    {
        [Fact]
        public void ACoinsTemplateIsSavedWithItsCount_ComesBackInTheRecord_AndIsAudited()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            var items = new FakeItemTemplateRepository();
            AdminApi api = new AdminApi(f.Host, f.Players, f.Rooms, f.Audit, f.Sessions, new FakeClock(), f.Log.Add, max => 0, f.Modules, null, null, null, new FakeAreaRepository().With("t"), items);
            string token = f.Login("cris");
            var record = new ItemTemplateRecord { Id = "t.pile", Area = "t", Short = "silver coins", Long = "Silver.", Kind = "coins", Count = 30 };

            ItemTemplateEditReply created = api.CreateItemTemplate(new SaveItemTemplateRequest { Token = token, Template = record });
            Assert.Equal(AdminResult.Ok, created.Result);
            Assert.Equal(30, created.Template.Count);
            var made = Assert.IsType<Coins>(items.Items["t.pile"].ToItem());
            Assert.Equal(30, made.Count);

            record.Count = 31;
            Assert.Equal(AdminResult.Ok, api.UpdateItemTemplate(new SaveItemTemplateRequest { Token = token, Template = record }).Result);
            Assert.Contains(f.Audit.Rows, r => r.Field == "count" && r.Old.AsInt32 == 30 && r.New.AsInt32 == 31);
        }

        [Theory]
        [InlineData(0, "Count", "Count must be 1 or more.")]
        public void ACoinsTemplateWithABadCountIsRefusedWithAFieldError(int count, string field, string message)
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            var items = new FakeItemTemplateRepository();
            AdminApi api = new AdminApi(f.Host, f.Players, f.Rooms, f.Audit, f.Sessions, new FakeClock(), f.Log.Add, max => 0, f.Modules, null, null, null, new FakeAreaRepository().With("t"), items);
            string token = f.Login("cris");
            var record = new ItemTemplateRecord { Id = "t.pile", Area = "t", Short = "coins", Long = "Coins.", Kind = "coins", Count = count };
            ItemTemplateEditReply reply = api.CreateItemTemplate(new SaveItemTemplateRequest { Token = token, Template = record });
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal((field, message), (Assert.Single(reply.Errors).Field, Assert.Single(reply.Errors).Message));
            Assert.Empty(items.Items);
        }

        [Fact]
        public void ACountSentForAnotherKindIsNotStored()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            var items = new FakeItemTemplateRepository();
            AdminApi api = new AdminApi(f.Host, f.Players, f.Rooms, f.Audit, f.Sessions, new FakeClock(), f.Log.Add, max => 0, f.Modules, null, null, null, new FakeAreaRepository().With("t"), items);
            string token = f.Login("cris");
            var record = new ItemTemplateRecord { Id = "t.rock", Area = "t", Short = "a rock", Long = "A rock.", Count = 9 };
            Assert.Equal(AdminResult.Ok, api.CreateItemTemplate(new SaveItemTemplateRequest { Token = token, Template = record }).Result);
            BsonDocument doc = items.Items["t.rock"].ToDefinitionDocument();
            Assert.False(doc.Contains("count"));
        }

        [Fact]
        public void ARoomEditStockingACoinsTemplateInAShopIsRefused()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            FakeItemTemplateRepository items = ShopLibrary();
            items.Items["t.gold_coin"] = new ItemTemplate { Id = "t.gold_coin", Area = "t", Short = "gold coin", Long = "A coin.", Kind = "coins" };
            AdminApi api = WithLibrary(f, items);
            string token = f.Login("cris");
            RoomEditReply reply = api.UpdateRoom(ShopEdit(token, 100, 50, ("t.gold_coin", 1)));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(("Shop", "A shop does not stock coins."), (Assert.Single(reply.Errors).Field, Assert.Single(reply.Errors).Message));
        }
    }
}
