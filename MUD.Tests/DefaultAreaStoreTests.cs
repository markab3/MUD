using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Import;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories;
using Xunit;

namespace MUD.Tests
{
    // The City Square and the General Store of the shipped default area (MUD.Main/Content/default.yaml, specs/ITEM_TEMPLATES.md "Item values"),
    // and the values of its item templates. No Mongo.
    [Collection("World construction")]
    public class DefaultAreaStoreTests
    {
        private static string SamplePath()
        {
            for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d != null; d = d.Parent)
            {
                var candidate = Path.Combine(d.FullName, "MUD.Main", "Content", "default.yaml");
                if (File.Exists(candidate)) { return candidate; }
            }
            throw new FileNotFoundException("default.yaml not found");
        }

        // The seeded weapon and armor templates, as the seeders store them.
        private static List<ItemTemplate> SeededTemplates()
        {
            var all = new List<ItemTemplate>();
            foreach (string json in new[] { WeaponTemplateSeeder.ReadEmbedded(), ArmorTemplateSeeder.ReadEmbedded(), WeaponTemplateSeeder.ReadEmbedded("general-templates.json") })
            {
                foreach (BsonValue entry in BsonDocument.Parse(json)["itemTemplates"].AsBsonArray) { all.Add(BsonSerializer.Deserialize<ItemTemplate>(entry.AsBsonDocument)); }
            }
            return all;
        }


        private static FakeStore ImportSample(out ImportResult result)
        {
            var store = new FakeStore();
            result = new AreaImporter(store, null, FakeItemTemplateRepository.DefaultAreaSeeded(), new FakeNpcTemplateRepository()).Import(File.ReadAllText(SamplePath()));
            return store;
        }

        [Fact]
        public void TheSquareIsSouthOfTheHall_OutsideWithANightDescription_AndTheStoreIsEastOfTheSquare()
        {
            var store = ImportSample(out var result);
            Assert.True(result.Success, string.Join("; ", result.Errors));
            var hall = BsonSerializer.Deserialize<Room>(store.Docs["default.hall"]);
            var square = BsonSerializer.Deserialize<Room>(store.Docs["default.city_square"]);
            var shop = BsonSerializer.Deserialize<Room>(store.Docs["default.general_store"]);
            Assert.Equal("default.city_square", hall.Exits.Single(e => e.Name == "south").DestinationId);
            Assert.Equal("default.hall", square.Exits.Single(e => e.Name == "north").DestinationId);
            Assert.Equal("default.general_store", square.Exits.Single(e => e.Name == "east").DestinationId);
            Assert.Equal("default.city_square", shop.Exits.Single(e => e.Name == "west").DestinationId);
            Assert.True(square.Outside);
            Assert.False(string.IsNullOrWhiteSpace(square.NightDescription));
            Assert.False(shop.Outside);
        }

        [Fact]
        public void TheStoreStocksOneOfEveryItemTemplateOfTheDefaultArea_AndAReimportDoesNotRestock()
        {
            var store = ImportSample(out _);
            var shop = Assert.IsType<ShopRoom>(BsonSerializer.Deserialize<Room>(store.Docs["default.general_store"]));
            string[] expected = SeededTemplates().Select(t => t.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(33, expected.Length);
            Assert.Equal(expected, shop.StartingStock.Select(l => l.Template).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.All(shop.StartingStock, l => Assert.Equal(1, l.Count));
            Assert.Equal(33, shop.Contents.Count);
            Assert.True(shop.Stocked);

            var again = new AreaImporter(store, null, FakeItemTemplateRepository.DefaultAreaSeeded(), new FakeNpcTemplateRepository()).Import(File.ReadAllText(SamplePath()));
            Assert.True(again.Success, string.Join("; ", again.Errors));
            Assert.Equal(33, ((ShopRoom)BsonSerializer.Deserialize<Room>(store.Docs["default.general_store"])).Contents.Count);
        }

        [Fact]
        public void EveryDefaultAreaItemTemplateHasAValue()
        {
            Assert.All(SeededTemplates(), t => Assert.True(t.Value > 0, t.Id));
        }

        private class StorePlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public StorePlayer(World world) : base(world, new CommandQueue(new FakeClock()), new FakePlayerRepo()) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        [Fact]
        public void ABuyThenASellInTheStoreRoundTrips()
        {
            var store = ImportSample(out _);
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            var imported = BsonSerializer.Deserialize<Room>(store.Docs["default.general_store"]);
            var room = new ShopRoom(new FakeRoomRepo()) { Id = imported.Id, ShortDescription = imported.ShortDescription, LongDescription = imported.LongDescription };
            room.TakeDefinition((ShopRoom)imported);
            var player = new StorePlayer(world) { Id = "p.ann", PlayerName = "Ann", ShortDescription = "Ann", Race = "elf", KnownCommands = new string[0], Purse = { Contents = { new Coins(200) } } };
            room.EnterRoom(player, "Ann arrives");
            player.CurrentLocation = room; player.CurrentLocationId = room.Id;
            player.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            world.Players.Add(player);

            player.DataReceivedHandler(null, "buy stiletto");
            Assert.Equal("You buy stiletto for 25 gold coins.", player.Heard.Last());
            Assert.Equal(175, player.Purse.Total);
            Assert.Equal(32, room.Contents.Count);

            player.DataReceivedHandler(null, "sell stiletto");
            Assert.Equal("You sell stiletto for 13 gold coins.", player.Heard.Last());   // 25 at 50 percent, halves up
            Assert.Equal(188, player.Purse.Total);
            Assert.Equal(33, room.Contents.Count);
            Assert.Empty(player.Inventory);
        }

        [Fact]
        public void TheValueMigrationGivesAnUneditedValuelessTemplateItsValue_AndLeavesTheRestAlone()
        {
            var library = new FakeItemTemplateRepository();
            foreach (ItemTemplate t in SeededTemplates()) { t.Value = 0; library.Items[t.Id] = t; }
            library.Items["default.cosh"].Value = 7;              // a creator gave it a value
            library.Items["default.mace"].Version = 2;           // a creator edited it
            library.Items.Remove("default.spear");               // deleted on the website

            var migration = new DefaultItemValueMigration(library, null);
            migration.Run();
            Assert.Equal(30, migration.Updated);
            Assert.Equal(25, library.Items["default.stiletto"].Value);
            Assert.Equal(7, library.Items["default.cosh"].Value);
            Assert.Equal(0, library.Items["default.mace"].Value);
            Assert.False(library.Items.ContainsKey("default.spear"));

            migration.Run();
            Assert.Equal(0, migration.Updated);
        }
    }
}
