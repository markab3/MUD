using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.Behaviors;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories;
using Xunit;

namespace MUD.Tests
{
    /// <summary>The one-time step that turns the food.servings / wand.charges components and the Food / Wand behavior entries into the Food and Wand item types (UsableItemMigration). No Mongo.</summary>
    [Collection("World construction")] // deserialising a stored Food or Wand needs the class maps a World registers
    public class UsableItemMigrationTests
    {
        private static BsonDocument Entry(string module, string type) { return new BsonDocument { { "hook", "command.entered" }, { "module", module }, { "type", type }, { "priority", 0 }, { "config", new BsonDocument() }, { "schemaVersion", 1 } }; }

        // The shape of the live loaf of bread: an ordinary-item discriminator, empty components, the Food entry. No servings component (it carries 0).
        private static BsonDocument OldBread(string id = "b1")
        {
            return new BsonDocument
            {
                { "_t", new BsonArray { "Entity", "GameObject", "InventoryItem" } }, { "_id", id }, { "ShortDescription", "loaf of bread" },
                { "components", new BsonDocument() }, { "behaviors", new BsonArray { Entry("food", "Food") } },
            };
        }

        private static BsonDocument OldFood(int servings)
        {
            BsonDocument item = OldBread("f1");
            item["components"] = new BsonDocument("food", new BsonDocument("servings", new BsonDocument("servings", servings)));
            return item;
        }

        private static BsonDocument OldWand(int current, int max)
        {
            return new BsonDocument
            {
                { "_t", new BsonArray { "Entity", "GameObject", "InventoryItem" } }, { "_id", "w1" }, { "ShortDescription", "wand of missiles" },
                { "components", new BsonDocument { { "wand", new BsonDocument("charges", new BsonDocument { { "current", current }, { "max", max } }) }, { "other", new BsonDocument("keep", new BsonDocument("x", 1)) } } },
                { "behaviors", new BsonArray { Entry("wand", "Wand"), Entry("m", "Keep") } },
            };
        }

        private static string LastType(BsonDocument item) { return item["_t"].AsBsonArray.Last().AsString; }

        private static BsonDocument Player(string id, BsonDocument carried, BsonDocument worn = null, BsonDocument held = null)
        {
            return new BsonDocument
            {
                { "_id", id }, { "Inventory", new BsonArray { carried } }, { "WornItems", new BsonArray(worn == null ? new BsonDocument[0] : new[] { worn }) },
                { "HeldItems", new BsonArray(held == null ? new BsonDocument[0] : new[] { new BsonDocument { { "Grip", "Right" }, { "Item", held } } }) },
            };
        }

        private sealed class Stores
        {
            public SyncPlayerRepo Players = new SyncPlayerRepo();
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public FakeItemTemplateRepository Templates = new FakeItemTemplateRepository();
            public List<string> Log = new List<string>();

            public UsableItemMigration Run()
            {
                var migration = new UsableItemMigration(Players, Rooms, Templates, Log.Add);
                migration.Run();
                return migration;
            }
        }

        [Fact]
        public void CarriedWornAndHeldItemsBecomeFoodAndWandWithTheSameUsesAndLoseTheOldMarkers()
        {
            var s = new Stores();
            s.Players.Stored["p1"] = Player("p1", OldFood(2), OldWand(1, 5), OldBread("b2"));
            s.Players.Stored["p1"]["HeldItems"].AsBsonArray[0].AsBsonDocument["Item"] = OldWand(4, 4);

            UsableItemMigration migration = s.Run();

            BsonDocument player = s.Players.Stored["p1"];
            BsonDocument food = player["Inventory"][0].AsBsonDocument;
            Assert.Equal("Food", LastType(food));
            Assert.Equal((2, 2), (food["uses"].AsInt32, food["maxUses"].AsInt32));
            Assert.False(food["components"].AsBsonDocument.Contains("food"));
            Assert.Empty(food["behaviors"].AsBsonArray);

            BsonDocument worn = player["WornItems"][0].AsBsonDocument;
            Assert.Equal("Wand", LastType(worn));
            Assert.Equal((1, 5), (worn["uses"].AsInt32, worn["maxUses"].AsInt32));
            Assert.False(worn["components"].AsBsonDocument.Contains("wand"));
            Assert.True(worn["components"].AsBsonDocument.Contains("other"));          // unrelated components stay
            Assert.Equal("Keep", Assert.Single(worn["behaviors"].AsBsonArray).AsBsonDocument["type"].AsString);

            BsonDocument held = player["HeldItems"][0]["Item"].AsBsonDocument;
            Assert.Equal((4, 4), (held["uses"].AsInt32, held["maxUses"].AsInt32));
            Assert.Equal(3, migration.Items);
        }

        [Fact]
        public void TheLiveLoafOfBreadWithOnlyTheEntryBecomesFoodWithZeroUses()
        {
            var s = new Stores();
            s.Players.Stored["p1"] = Player("p1", OldBread());

            s.Run();

            BsonDocument bread = s.Players.Stored["p1"]["Inventory"][0].AsBsonDocument;
            Assert.Equal("Food", LastType(bread));
            Assert.Equal((0, 0), (bread["uses"].AsInt32, bread["maxUses"].AsInt32));
        }

        [Fact]
        public void ARewrittenPlayerLoadsBackAsFoodAndWandObjects()
        {
            var s = new Stores();
            s.Players.Stored["p1"] = Player("p1", OldFood(2), OldWand(1, 5));
            s.Run();
            // A stored player document reduced to the fields the step reads; the item arrays deserialise as the new types.
            BsonDocument carried = s.Players.Stored["p1"]["Inventory"][0].AsBsonDocument;
            Assert.IsType<Food>(BsonSerializer.Deserialize<InventoryItem>(carried));
            Assert.IsType<Wand>(BsonSerializer.Deserialize<InventoryItem>(s.Players.Stored["p1"]["WornItems"][0].AsBsonDocument));
        }

        [Fact]
        public void RoomItemsAndSearchRewardsAreConverted()
        {
            var s = new Stores();
            s.Rooms.Stored["t.hall"] = new BsonDocument
            {
                { "Items", new BsonArray { OldFood(3) } },
                { "search", new BsonDocument("entries", new BsonArray { new BsonDocument { { "id", "e1" }, { "reward", OldWand(2, 2) }, { "nextRewardAt", BsonNull.Value } } }) },
            };

            UsableItemMigration migration = s.Run();

            Assert.Equal("Food", LastType(s.Rooms.Stored["t.hall"]["Items"][0].AsBsonDocument));
            BsonDocument reward = s.Rooms.Stored["t.hall"]["search"]["entries"][0]["reward"].AsBsonDocument;
            Assert.Equal("Wand", LastType(reward));
            Assert.Equal((2, 2), (reward["uses"].AsInt32, reward["maxUses"].AsInt32));
            Assert.Equal(2, migration.Items);
        }

        [Fact]
        public void ItemTemplatesBecomeFoodAndWandTemplatesWithTheSameUsesAndKeepTheirVersion()
        {
            var s = new Stores();
            s.Templates.Items["default.bread"] = new ItemTemplate { Id = "default.bread", Area = "default", Short = "loaf of bread", Long = "l", Version = 1, Behaviors = { new BehaviorRef("command.entered", "food", "Food") } };
            s.Templates.Items["t.food"] = new ItemTemplate
            {
                Id = "t.food", Area = "t", Short = "apple", Long = "l", Version = 4,
                Components = new BsonDocument("food", new BsonDocument("servings", new BsonDocument("servings", 5))), Behaviors = { new BehaviorRef("command.entered", "food", "Food") },
            };
            s.Templates.Items["t.wand"] = new ItemTemplate
            {
                Id = "t.wand", Area = "t", Short = "wand", Long = "l", Version = 2,
                Components = new BsonDocument { { "wand", new BsonDocument("charges", new BsonDocument { { "current", 2 }, { "max", 6 } }) }, { "keep", new BsonDocument("x", new BsonDocument()) } },
                Behaviors = { new BehaviorRef("command.entered", "wand", "Wand"), new BehaviorRef("heartbeat", "m", "Keep") },
            };
            s.Templates.Items["t.sword"] = new ItemTemplate { Id = "t.sword", Area = "t", Short = "sword", Long = "l" };

            UsableItemMigration migration = s.Run();

            ItemTemplate bread = s.Templates.Items["default.bread"];
            Assert.Equal(("food", 0, 0, 1), (bread.Usable, bread.Uses, bread.MaxUses, bread.Version));
            Assert.Empty(bread.Behaviors);
            ItemTemplate food = s.Templates.Items["t.food"];
            Assert.Equal(("food", 5, 5, 4), (food.Usable, food.Uses, food.MaxUses, food.Version));
            Assert.Null(food.Components);
            ItemTemplate wand = s.Templates.Items["t.wand"];
            Assert.Equal(("wand", 2, 6, 2), (wand.Usable, wand.Uses, wand.MaxUses, wand.Version));
            Assert.True(wand.Components.Contains("keep")); Assert.False(wand.Components.Contains("wand"));
            Assert.Equal("Keep", Assert.Single(wand.Behaviors).Type);
            Assert.Null(s.Templates.Items["t.sword"].Usable);
            Assert.Equal("UsableItemMigration", bread.UpdatedBy);
            Assert.Equal(3, migration.Templates);
        }

        [Fact]
        public void ASecondRunFindsNothingAndWritesNothing()
        {
            var s = new Stores();
            s.Players.Stored["p1"] = Player("p1", OldFood(2));
            s.Rooms.Stored["t.hall"] = new BsonDocument("Items", new BsonArray { OldWand(1, 1) });
            s.Templates.Items["default.bread"] = new ItemTemplate { Id = "default.bread", Area = "default", Short = "b", Long = "l", Behaviors = { new BehaviorRef("command.entered", "food", "Food") } };
            s.Run();
            BsonDocument playerAfter = s.Players.Stored["p1"].DeepClone().AsBsonDocument;
            BsonDocument roomAfter = s.Rooms.Stored["t.hall"].DeepClone().AsBsonDocument;
            int fieldWrites = s.Players.FieldWrites.Count;
            s.Log.Clear();

            UsableItemMigration second = s.Run();

            Assert.Equal((0, 0), (second.Items, second.Templates));
            Assert.Equal(fieldWrites, s.Players.FieldWrites.Count);
            Assert.Equal(playerAfter, s.Players.Stored["p1"]);
            Assert.Equal(roomAfter, s.Rooms.Stored["t.hall"]);
            Assert.Empty(s.Log);
        }

        [Fact]
        public void ADocumentWithNoItemsOrOrdinaryItemsIsLeftAlone()
        {
            var s = new Stores();
            var sword = new BsonDocument { { "_t", new BsonArray { "Entity", "GameObject", "InventoryItem" } }, { "_id", "s1" }, { "components", new BsonDocument() }, { "behaviors", new BsonArray() } };
            s.Players.Stored["p1"] = Player("p1", sword);
            s.Players.Stored["p2"] = new BsonDocument("_id", "p2");

            UsableItemMigration migration = s.Run();

            Assert.Equal(0, migration.Items);
            Assert.Empty(s.Players.FieldWrites);
            Assert.False(s.Players.Stored["p1"]["Inventory"][0].AsBsonDocument.Contains("uses"));
        }

        [Fact]
        public void AFailedWriteIsLoggedAndTheNextRunTriesAgain()
        {
            var s = new Stores();
            s.Templates.Items["default.bread"] = new ItemTemplate { Id = "default.bread", Area = "default", Short = "b", Long = "l", Behaviors = { new BehaviorRef("command.entered", "food", "Food") } };
            s.Templates.RaceOnWrite = true;

            UsableItemMigration first = s.Run();

            Assert.Equal(0, first.Templates);
            Assert.Contains(s.Log, line => line.Contains("default.bread") && line.Contains("tried again"));
            s.Templates.RaceOnWrite = false;
            // The real store hands out a fresh copy of the unchanged stored document on every read; the fake shares the object, so put the stored one back.
            s.Templates.Items["default.bread"] = new ItemTemplate { Id = "default.bread", Area = "default", Short = "b", Long = "l", Behaviors = { new BehaviorRef("command.entered", "food", "Food") } };
            Assert.Equal(1, s.Run().Templates);
        }
    }
}
