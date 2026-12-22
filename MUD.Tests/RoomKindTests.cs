using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.GameObjects;
using MUD.Core.Import;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // The kind of a room (specs/ROOM_FILES.md section 4a): the class stored with the room document, the area file key `type`, the importer changing a kind in place,
    // the exporter, and the one-time ShopRoomMigration. The class maps are the World's (a World is made so they are registered), as in ShopTests.
    [Collection("World construction")]
    public class RoomKindTests
    {
        private static World NewWorld() { return new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock()); }

        private static FakeItemTemplateRepository Library()
        {
            var items = new FakeItemTemplateRepository();
            items.Items["t.sword"] = new ItemTemplate { Id = "t.sword", Area = "t", Short = "a sword", Long = "A sword.", Value = 30, Handles = new List<string> { "sword" } };
            return items;
        }

        private static string ClassName(BsonDocument document)
        {
            BsonValue names = document.GetValue("_t", BsonNull.Value);
            return names.IsBsonArray ? names.AsBsonArray.Last().AsString : names.IsString ? names.AsString : null;
        }

        // ---------------------------------------------------------------- the class and the discriminator

        [Fact]
        public void TheKindsAreRoomShopAndBank_EachWithItsOwnConcreteClass_AndAnUnknownWordMakesNothing()
        {
            Assert.Equal(new[] { "room", "shop", "bank" }, Room.Kinds);
            Assert.Equal(typeof(Room), Room.Create("room", null).GetType());
            Assert.Equal(typeof(ShopRoom), Room.Create("shop", null).GetType());
            Assert.Equal("room", Room.Create("room", null).Kind);
            Assert.Equal("shop", Room.Create("shop", null).Kind);
            Assert.Null(Room.Create("castle", null));
            Assert.Equal("room", Room.KindOfClass(null));
            Assert.Equal("room", Room.KindOfClass("Room"));
            Assert.Equal("shop", Room.KindOfClass("ShopRoom"));
            Assert.Null(Room.KindOfClass("Castle"));
        }

        [Fact]
        public void EveryStoredClassNameIsUniqueAcrossTheCoreAndTheTestProject()
        {
            // The class maps of all Entity classes are registered together; two with one simple name make the discriminator ambiguous. The kind classes
            // are the only types of their names in the core, the realms project and the test project (nested classes included).
            var types = typeof(Room).Assembly.GetTypes().Concat(typeof(MUD.PlanarRealms.Planes.Neutral.Rooms.TowerOfAellioc_1).Assembly.GetTypes()).Concat(typeof(RoomKindTests).Assembly.GetTypes()).ToList();
            foreach (string kindClass in Room.Kinds.Select(k => Room.Create(k, null).GetType().Name))
            {
                Assert.Single(types.Where(t => t.Name == kindClass));
            }
            var coreNames = typeof(Room).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Entity))).Select(t => t.Name).ToList();
            Assert.Empty(coreNames.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key));
        }

        [Fact]
        public void EachKindRoundTripsThroughItsDocument_AndADocumentWithNoDiscriminatorIsAPlainRoom()
        {
            NewWorld();
            var plain = new Room(new FakeRoomRepo()) { Id = "t.plain", ShortDescription = "a hall", LongDescription = "A hall." };
            var shop = new ShopRoom(new FakeRoomRepo()) { Id = "t.shop", ShortDescription = "a shop", LongDescription = "A shop.", SellPercent = 120 };

            Assert.IsType<Room>(BsonSerializer.Deserialize<Room>(plain.ToBsonDocument(typeof(Room))));
            BsonDocument shopDocument = shop.ToBsonDocument(typeof(Room));
            Assert.Equal("ShopRoom", ClassName(shopDocument));
            Assert.Equal(120, Assert.IsType<ShopRoom>(BsonSerializer.Deserialize<Room>(shopDocument)).SellPercent);
            Assert.Equal("ShopRoom", ClassName(new BsonDocument("_t", Room.StoredClassName("shop"))));
            Assert.True(Room.StoredClassName("room").IsBsonNull);

            // The live rooms: no discriminator at all, or the plain chain.
            Assert.IsType<Room>(BsonSerializer.Deserialize<Room>(new BsonDocument { { "_id", "default.hall" }, { "ShortDescription", "a hall" } }));
            Assert.IsType<Room>(BsonSerializer.Deserialize<Room>(new BsonDocument { { "_id", "default.entry" }, { "_t", new BsonArray { "Entity", "GameObject", "Room" } }, { "ShortDescription", "an entry" } }));
        }

        [Fact]
        public void AGoldenStoredShopRoomReloadsAsAShopRoom_ThroughTheDriverAndTheSyncRepositoryCache()
        {
            NewWorld();
            var golden = new BsonDocument
            {
                { "_id", "default.general_store" }, { "ShortDescription", "the General Store" }, { "LongDescription", "Shelves." }, { "Area", "default" },
                { "sellPercent", 110 }, { "buyPercent", 45 }, { "stocked", true },
                { "startingStock", new BsonArray { new BsonDocument { { "template", "t.sword" }, { "count", 2 } } } },
                { "stock", new BsonArray { new BsonDocument { { "ShortDescription", "a sword" }, { "Value", 30 }, { "_t", "InventoryItem" } } } },
                { "_t", new BsonArray { "Entity", "GameObject", "Room", "ShopRoom" } },
            };

            var loaded = Assert.IsType<ShopRoom>(BsonSerializer.Deserialize<Room>(golden));
            Assert.Equal((110, 45, true), (loaded.SellPercent, loaded.BuyPercent, loaded.Stocked));
            Assert.Equal("a sword", loaded.Contents.Single().ShortDescription);
            Assert.Equal(("t.sword", 2), (loaded.StartingStock.Single().Template, loaded.StartingStock.Single().Count));

            // Through the repository seam: the stored document, read raw, is the one that was written; the cached live room is the ShopRoom.
            var repo = new SyncRoomRepo();
            repo.Stored["default.general_store"] = golden.DeepClone().AsBsonDocument;
            repo.Cache["default.general_store"] = loaded;
            Assert.IsType<ShopRoom>(repo.Get("default.general_store"));
            Assert.Equal("ShopRoom", ClassName(repo.GetRawDocument("default.general_store")));
        }

        [Fact]
        public void AShopSavesItsStockWithItsItems_AndNothingOfTheShopIsWrittenForAPlainRoom()
        {
            var repo = new SyncRoomRepo();
            var shop = new ShopRoom(repo) { Id = "t.shop", ShortDescription = "a shop", LongDescription = "A shop.", Stocked = true };
            shop.Contents.Add(new InventoryItem { Id = "i.a", ShortDescription = "a hat", LongDescription = "A hat.", Value = 4 });
            repo.Stored["t.shop"] = shop.ToBsonDocument(typeof(Room));
            shop.Contents.Clear();

            Assert.True(shop.SaveState());

            Assert.Empty(repo.Stored["t.shop"]["stock"].AsBsonArray);
            var plain = new Room(repo) { Id = "t.plain", ShortDescription = "a hall", LongDescription = "A hall." };
            repo.Stored["t.plain"] = plain.ToBsonDocument(typeof(Room));
            Assert.True(plain.SaveState());
            foreach (string field in ShopRoom.OwnedFields) { Assert.False(repo.Stored["t.plain"].Contains(field), field); }
        }

        // ---------------------------------------------------------------- the area file key `type`

        private static string Area(string roomLines) { return "area:\n  schema_version: 1\n  prefix: t\n  name: Test\nrooms:\n  - key: hall\n    short: a hall\n    long: A hall.\n" + roomLines; }

        [Fact]
        public void TheTypeKeyChoosesTheKind_AShopKeyWithNoTypeIsAShop_AndAPlainFileStaysPlain()
        {
            var store = new FakeStore();
            var importer = new AreaImporter(store, null, Library());

            Assert.True(importer.Import(Area("    type: shop\n    shop:\n      sellPercent: 120\n      stock:\n        - template: t.sword\n")).Success);
            Assert.Equal("ShopRoom", ClassName(store.Docs["t.hall"]));
            Assert.Equal(120, store.Docs["t.hall"]["sellPercent"].AsInt32);
            Assert.Equal(1, store.Docs["t.hall"]["stock"].AsBsonArray.Count);
            Assert.True(store.Docs["t.hall"]["stocked"].AsBoolean);

            var other = new FakeStore();
            Assert.True(new AreaImporter(other, null, Library()).Import(Area("    type: shop\n")).Success);
            Assert.Equal((100, 50), (other.Docs["t.hall"]["sellPercent"].AsInt32, other.Docs["t.hall"]["buyPercent"].AsInt32));
            Assert.Empty(other.Docs["t.hall"]["stock"].AsBsonArray);

            var old = new FakeStore();
            Assert.True(new AreaImporter(old, null, Library()).Import(Area("    shop:\n      sellPercent: 130\n")).Success);
            Assert.Equal("ShopRoom", ClassName(old.Docs["t.hall"]));

            var plain = new FakeStore();
            Assert.True(new AreaImporter(plain, null, Library()).Import(Area("")).Success);
            Assert.False(plain.Docs["t.hall"].Contains("_t"));
            var explicitRoom = new FakeStore();
            Assert.True(new AreaImporter(explicitRoom, null, Library()).Import(Area("    type: room\n")).Success);
            Assert.False(explicitRoom.Docs["t.hall"].Contains("_t"));
        }

        [Fact]
        public void AnUnknownTypeIsRefusedNamingTheAllowedOnes_AndAShopKeyOnAnotherTypeIsRefused()
        {
            ImportResult unknown = new AreaImporter(new FakeStore(), null, Library()).Import(Area("    type: castle\n"));
            Assert.False(unknown.Success);
            Assert.Contains(unknown.Errors, e => e == "room 'hall': 'type' must be one of room, shop, bank.");

            ImportResult mixed = new AreaImporter(new FakeStore(), null, Library()).Import(Area("    type: room\n    shop:\n      sellPercent: 100\n"));
            Assert.False(mixed.Success);
            Assert.Contains(mixed.Errors, e => e == "room 'hall': 'shop' is only for a room of type shop.");
        }

        [Fact]
        public void TheImporterChangesTheKindOfAStoredRoomInPlace_SaysSoInTheSummary_KeepsTheSharedFieldsAndState_AndASecondImportChangesNothing()
        {
            var store = new FakeStore();
            var importer = new AreaImporter(store, null, Library());
            Assert.True(importer.Import(Area("")).Success);
            store.Docs["t.hall"]["Items"] = new BsonArray { new BsonDocument { { "ShortDescription", "a rock" }, { "_t", "InventoryItem" } } };

            // A plain room becomes a shop.
            ImportResult toShop = importer.Import(Area("    type: shop\n    shop:\n      stock:\n        - template: t.sword\n"));
            Assert.True(toShop.Success, string.Join("; ", toShop.Errors));
            Assert.Equal(new[] { "t.hall: room to shop" }, toShop.KindChanges);
            Assert.EndsWith("Room type changed: t.hall: room to shop.", toShop.Summary());
            Assert.Equal(1, toShop.Count(ImportAction.Update));
            Assert.Equal("ShopRoom", ClassName(store.Docs["t.hall"]));
            Assert.Equal("a hall", store.Docs["t.hall"]["ShortDescription"].AsString);
            Assert.Equal("a rock", store.Docs["t.hall"]["Items"][0]["ShortDescription"].AsString);
            Assert.Equal(1, store.Docs["t.hall"]["stock"].AsBsonArray.Count);
            Assert.Equal(0, importer.Import(Area("    type: shop\n    shop:\n      stock:\n        - template: t.sword\n")).KindChanges.Count);

            // The shop sold its sword; the stock is state and stays across an import that keeps the kind.
            store.Docs["t.hall"]["stock"] = new BsonArray();
            ImportResult again = importer.Import(Area("    type: shop\n    shop:\n      stock:\n        - template: t.sword\n"));
            Assert.Equal(1, again.Count(ImportAction.Unchanged));
            Assert.Empty(store.Docs["t.hall"]["stock"].AsBsonArray);

            // The shop becomes a plain room: what only a shop owns is dropped, the rest stays.
            ImportResult toRoom = importer.Import(Area(""));
            Assert.True(toRoom.Success, string.Join("; ", toRoom.Errors));
            Assert.Equal(new[] { "t.hall: shop to room" }, toRoom.KindChanges);
            foreach (string field in ShopRoom.OwnedFields) { Assert.False(store.Docs["t.hall"].Contains(field), field); }
            Assert.False(store.Docs["t.hall"].Contains("_t"));
            Assert.Equal("a rock", store.Docs["t.hall"]["Items"][0]["ShortDescription"].AsString);
            Assert.Equal(1, importer.Import(Area("")).Count(ImportAction.Unchanged));
        }

        [Fact]
        public void AStoredRoomTakesTheNewKindInTheLiveCache_PeopleAndItemsStay()
        {
            NewWorld();
            var repo = new SyncRoomRepo();
            var hall = new Room(repo) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall.", Area = "t" };
            hall.Items.Add(new InventoryItem { Id = "i.rock", ShortDescription = "a rock", LongDescription = "A rock." });
            repo.Stored["t.hall"] = hall.ToBsonDocument(typeof(Room));
            repo.Cache["t.hall"] = hall;
            var person = new ShopPlayerStub();
            hall.EnterRoom(person, null);
            person.CurrentLocation = hall;

            var importer = new AreaImporter(new RoomRepositoryImportStore(repo), null, Library());
            Assert.True(importer.Import(Area("    type: shop\n")).Success);

            var live = Assert.IsType<ShopRoom>(repo.Get("t.hall"));
            Assert.Same(live, person.CurrentLocation);
            Assert.Contains(person, live.Occupants);
            Assert.Equal("a rock", live.Items.Single().ShortDescription);
        }

        private sealed class ShopPlayerStub : NPC
        {
            public ShopPlayerStub() : base(null) { Id = "npc.stub"; ShortDescription = "a stub"; }
            public override void ReceiveMessage(string message) { }
        }

        [Fact]
        public void TheExporterWritesTypeShopAndTheShopKey_AndAPlainRoomHasNoTypeKey_AndTheFileImportsUnchanged()
        {
            var store = new FakeStore();
            var importer = new AreaImporter(store, null, Library());
            Assert.True(importer.Import(Area("    type: shop\n    shop:\n      sellPercent: 120\n      stock:\n        - template: t.sword\n          count: 2\n") + "  - key: yard\n    short: a yard\n    long: A yard.\n").Success);

            var exported = new AreaExporter(store, null, null, Library()).ExportArea("t");

            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Equal(1, exported.Yaml.Split(new[] { "type: shop" }, StringSplitOptions.None).Length - 1);
            Assert.DoesNotContain("type: room", exported.Yaml);
            Assert.Contains("sellPercent: 120", exported.Yaml);
            ImportResult reimport = importer.Import(exported.Yaml);
            Assert.True(reimport.Success, string.Join("; ", reimport.Errors));
            Assert.Equal(0, reimport.Count(ImportAction.Update));
            Assert.Empty(reimport.KindChanges);
        }

        // ---------------------------------------------------------------- the one-time migration

        private static BsonDocument OldShopDocument()
        {
            // A shop as the shops card stored it: the part under "shop", and a class chain that names only Room.
            return new BsonDocument
            {
                { "_id", "default.general_store" }, { "ShortDescription", "the General Store" }, { "LongDescription", "Shelves." }, { "Area", "default" },
                { "Items", new BsonArray() },
                { "shop", new BsonDocument
                    {
                        { "sellPercent", 100 }, { "buyPercent", 50 }, { "stocked", true },
                        { "startingStock", new BsonArray { new BsonDocument { { "template", "t.sword" }, { "count", 2 } } } },
                        { "stock", new BsonArray { new BsonDocument { { "ShortDescription", "a sword" }, { "Value", 30 }, { "_t", "InventoryItem" } } } },
                    } },
                { "_t", new BsonArray { "Entity", "GameObject", "Room" } },
            };
        }

        [Fact]
        public void TheMigrationRewritesAStoredShopAsAShopRoom_KeepsItsStock_LeavesOtherRoomsAlone_AndASecondRunWritesNothing()
        {
            NewWorld();
            var repo = new SyncRoomRepo();
            repo.Stored["default.general_store"] = OldShopDocument();
            repo.Stored["default.entry"] = new BsonDocument { { "_id", "default.entry" }, { "ShortDescription", "an entry" }, { "_t", new BsonArray { "Entity", "GameObject", "Room" } } };
            repo.Stored["default.hall"] = new BsonDocument { { "_id", "default.hall" }, { "ShortDescription", "a hall" } };
            // A shop that was taken away stored "shop" as null: a plain room, the field goes.
            repo.Stored["default.gone"] = new BsonDocument { { "_id", "default.gone" }, { "ShortDescription", "gone" }, { "shop", BsonNull.Value } };
            BsonDocument entryBefore = repo.Stored["default.entry"].DeepClone().AsBsonDocument;
            var log = new List<string>();

            var migration = new ShopRoomMigration(repo, log.Add);
            migration.Run();

            Assert.Equal((1, 1), (migration.Converted, migration.Cleared));
            BsonDocument store = repo.Stored["default.general_store"];
            Assert.False(store.Contains("shop"));
            Assert.Equal("ShopRoom", ClassName(store));
            var loaded = Assert.IsType<ShopRoom>(BsonSerializer.Deserialize<Room>(store));
            Assert.Equal((100, 50, true), (loaded.SellPercent, loaded.BuyPercent, loaded.Stocked));
            Assert.Equal("a sword", loaded.Contents.Single().ShortDescription);
            Assert.Equal(("t.sword", 2), (loaded.StartingStock.Single().Template, loaded.StartingStock.Single().Count));
            Assert.Equal("the General Store", loaded.ShortDescription);
            Assert.Equal(entryBefore, repo.Stored["default.entry"]);
            Assert.False(repo.Stored["default.hall"].Contains("_t"));
            Assert.False(repo.Stored["default.gone"].Contains("shop"));
            Assert.IsType<Room>(BsonSerializer.Deserialize<Room>(repo.Stored["default.gone"]));
            Assert.Single(log);

            // Idempotent: nothing has a "shop" field any more, so nothing is written.
            BsonDocument afterFirst = repo.Stored["default.general_store"].DeepClone().AsBsonDocument;
            log.Clear();
            var second = new ShopRoomMigration(repo, log.Add);
            second.Run();
            Assert.Equal((0, 0), (second.Converted, second.Cleared));
            Assert.Empty(log);
            Assert.Equal(afterFirst, repo.Stored["default.general_store"]);
        }

        [Fact]
        public void TheLiveDatabaseShape_SixRoomsAndNoShop_IsLeftAsItIs()
        {
            // Read from the live database before this card: 6 rooms, none with a shop field, three with the plain class chain and three with no discriminator.
            var repo = new SyncRoomRepo();
            foreach (string key in new[] { "default.hall", "default.study", "default.landing" }) { repo.Stored[key] = new BsonDocument { { "_id", key }, { "ShortDescription", key } }; }
            foreach (string key in new[] { "default.secret_vault", "default.courtyard", "default.entry" }) { repo.Stored[key] = new BsonDocument { { "_id", key }, { "ShortDescription", key }, { "_t", new BsonArray { "Entity", "GameObject", "Room" } } }; }
            var before = repo.Stored.ToDictionary(p => p.Key, p => p.Value.DeepClone());

            var migration = new ShopRoomMigration(repo, _ => { });
            migration.Run();

            Assert.Equal((0, 0), (migration.Converted, migration.Cleared));
            Assert.All(repo.Stored, p => Assert.Equal(before[p.Key], p.Value));
        }
    }
}
