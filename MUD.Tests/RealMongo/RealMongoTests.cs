using System;
using System.Linq;
using System.Threading;
using MongoDB.Bson;
using MongoDB.Driver;
using MUD.Contracts;
using MUD.CoreApi;
using Xunit;
using Xunit.Abstractions;

namespace MUD.Tests.RealMongo
{
    /// <summary>
    /// Integration tests against a REAL Mongo and the REAL gRPC wire (docs/integration-tests/README.md). A throwaway mongod and a real core process
    /// (RealMongoCore); players log in through the Session service, the website's calls go through the Admin service, and what is stored is read
    /// back from Mongo. Ids (NT-nn, AS-nn, IE-nn, ...) are those of the feature files in docs/integration-tests. Run with
    /// MUD_REALMONGO=1 dotnet test MUD.Tests --filter Category=RealMongo ; without MUD_REALMONGO=1 every test here is skipped.
    /// </summary>
    [Collection("RealMongo")]
    [Trait("Category", "RealMongo")]
    public class RealMongoTests
    {
        private const string Password = "pw-realmongo-1";
        private readonly RealMongoCore _core;
        private readonly ITestOutputHelper _output;

        public RealMongoTests(RealMongoCore core, ITestOutputHelper output) { _core = core; _output = output; }

        private const string VaultArea = @"area:
  schema_version: 1
  prefix: vt
  name: ""Vault test""
  description: ""A bank and a lobby for the real database tests.""
rooms:
  - key: lobby
    short: ""a lobby""
    long: ""A bare lobby.""
    coords: {x: 0, y: 0, z: 0}
    exits:
      - dir: east
        to: bank
        reverse: west
  - key: bank
    type: bank
    short: ""a bank""
    long: ""A quiet bank.""
    coords: {x: 1, y: 0, z: 0}
";

        private static string ImportArea(string study, string kindOfB) => @"area:
  schema_version: 1
  prefix: ie
  name: ""Import export""
  description: ""Area for IE tests.""
rooms:
  - key: a
    short: ""room a""
    long: """ + study + @"""
    coords: {x: 0, y: 0, z: 0}
    exits:
      - dir: east
        to: b
        reverse: west
  - key: b
" + (kindOfB == "shop" ? @"    type: shop
    shop:
      sellPercent: 120
      buyPercent: 40
      stock:
        - template: default.bread
          count: 2
" : "") + @"    short: ""room b""
    long: ""Room b.""
    coords: {x: 1, y: 0, z: 0}
npcs:
  - key: imp
    short: ""an imp""
    long: ""A small imp.""
    handles: [imp]
    maxHealth: 120
    stance: parry
";

        private void PrepareFiles()
        {
            _core.WriteAreaFile("vt", VaultArea);
            _core.WriteAreaFile("ie", ImportArea("First text of room a.", "plain"));
        }

        private static void WaitFor(Func<bool> condition, int milliseconds = 8000)
        {
            for (int waited = 0; waited < milliseconds && !condition(); waited += 100) { Thread.Sleep(100); }
        }

        private string Json(BsonValue value) => value == null ? "<no document>" : value.ToJson();

        // The website's way to set the purse: UpdatePlayer with the coins (the other fields as an edit form would send them).
        private static UpdatePlayerReply GiveCoins(Admin.AdminClient admin, string token, string nameKey, int coins)
        {
            return admin.UpdatePlayer(new UpdatePlayerRequest
            {
                Token = token, NameKey = nameKey, ShortDescription = char.ToUpperInvariant(nameKey[0]) + nameKey.Substring(1), LongDescription = "",
                Race = "human", Gender = "female", Class = "fighter", Guild = "", Coins = coins,
            });
        }

        private IMongoCollection<BsonDocument> Collection(string name) => _core.Db.GetCollection<BsonDocument>(name);

        // ---- NT-21 and IE-33: the startup import into the real library ----

        [RealMongoFact]
        public void NT21_IE33_StartupImport_FillsTheRealCollectionsAndRepeatsWithoutChange()
        {
            PrepareFiles();
            _core.RestartCore(importOnStartup: true);
            var templates = Collection("npc_template").Find(new BsonDocument()).ToList();
            _output.WriteLine(string.Join("\n", templates.Select(Json)));
            var ids = templates.Select(t => t["_id"].AsString).OrderBy(i => i).ToList();
            Assert.Equal(new[] { "default.dire_wolf", "default.giant_rat", "default.goblin_scout", "ie.imp" }, ids);
            Assert.All(templates, t => Assert.Equal(1, t["version"].ToInt32()));
            var areas = Collection("area").Find(new BsonDocument()).ToList().Select(a => a["_id"].AsString).OrderBy(i => i).ToList();
            Assert.Contains("default", areas); Assert.Contains("ie", areas); Assert.Contains("vt", areas);
            var rooms = Collection("room").Find(new BsonDocument()).ToList();
            _output.WriteLine("rooms: " + string.Join(", ", rooms.Select(r => r["_id"].ToString())));
            Assert.Contains(rooms, r => r["_id"].ToString() == "default.hall");
            Assert.Contains(rooms, r => r["_id"].ToString() == "vt.bank");
            long roomCount = rooms.Count;

            _core.RestartCore(importOnStartup: true);   // the same files again: nothing new, no version change
            Assert.Equal(roomCount, Collection("room").CountDocuments(new BsonDocument()));
            Assert.All(Collection("npc_template").Find(new BsonDocument()).ToList(), t => Assert.Equal(1, t["version"].ToInt32()));
            Assert.Equal(1, Collection("npc_template").CountDocuments(new BsonDocument("_id", "ie.imp")));
        }

        // ---- NT-20: the admin gRPC wire for NPC templates ----

        [RealMongoFact]
        public void NT20_NpcTemplatesOverTheAdminWire_AgreeWithTheStoredDocuments()
        {
            PrepareFiles();
            _core.RestartCore(importOnStartup: true);
            _core.SeedPlayer("Nora", Password, "default.hall");
            var admin = _core.ConnectAdmin();
            var auth = admin.WebAuthenticate(new WebAuthRequest { Name = "Nora", Password = Password, RemoteKey = "realmongo" });
            Assert.False(string.IsNullOrEmpty(auth.Token), "no token: " + auth.Result);
            string token = auth.Token;

            var list = admin.ListNpcTemplates(new ListNpcTemplatesRequest { Token = token, Area = "default" });
            Assert.Equal(new[] { "default.dire_wolf", "default.giant_rat", "default.goblin_scout" }, list.Templates.Select(t => t.Id).OrderBy(i => i).ToArray());
            var wolf = admin.GetNpcTemplate(new NpcTemplateIdRequest { Token = token, Id = "default.dire_wolf" });
            Assert.True(wolf.Found);
            Assert.Equal(800, wolf.Template.MaxHealth);

            var created = admin.CreateNpcTemplate(new SaveNpcTemplateRequest { Token = token, Template = new NpcTemplateRecord { Id = "vt.guard", Area = "vt", Short = "a guard", Long = "A guard.", MaxHealth = 300, Stance = "parry" } });
            Assert.Equal(AdminResult.Ok, created.Result);
            var stored = Collection("npc_template").Find(new BsonDocument("_id", "vt.guard")).FirstOrDefault();
            _output.WriteLine(Json(stored));
            Assert.NotNull(stored);
            Assert.Equal(300, stored["maxHealth"].ToInt32());
            Assert.Equal(1, stored["version"].ToInt32());

            var again = admin.CreateNpcTemplate(new SaveNpcTemplateRequest { Token = token, Template = new NpcTemplateRecord { Id = "vt.guard", Area = "vt", Short = "a guard", Long = "A guard." } });
            Assert.Equal(AdminResult.AlreadyExists, again.Result);

            var edit = created.Template.Clone();
            edit.Short = "a tall guard";
            var updated = admin.UpdateNpcTemplate(new SaveNpcTemplateRequest { Token = token, Template = edit });
            Assert.Equal(AdminResult.Ok, updated.Result);
            stored = Collection("npc_template").Find(new BsonDocument("_id", "vt.guard")).First();
            Assert.Equal("a tall guard", stored["short"].AsString);
            Assert.Equal(2, stored["version"].ToInt32());

            using (var ann = new PlayerSession(_core, "Nora", Password))
            {
                Assert.Equal(LoginResult.Success, ann.Result);
                Assert.Contains("You clone a tall guard (vt.guard, version 2)", ann.Type("clone npc vt.guard"));
            }

            var deleted = admin.DeleteNpcTemplate(new NpcTemplateIdRequest { Token = token, Id = "vt.guard" });
            Assert.Equal(AdminResult.Ok, deleted.Result);
            Assert.Equal(0, Collection("npc_template").CountDocuments(new BsonDocument("_id", "vt.guard")));
            Assert.False(admin.GetNpcTemplate(new NpcTemplateIdRequest { Token = token, Id = "vt.guard" }).Found);
        }

        // ---- AS-50: the real $set of a changed password ----

        [RealMongoFact]
        public void AS50_ChangedPassword_IsWrittenWithAFieldLevelSetAndUsedAtTheNextLogin()
        {
            PrepareFiles();
            _core.RestartCore(importOnStartup: true);
            _core.SeedPlayer("Pwdy", Password, "default.hall");
            var before = _core.Player("Pwdy");
            using (var session = new PlayerSession(_core, "Pwdy", Password))
            {
                Assert.Equal(LoginResult.Success, session.Result);
                Assert.Contains("Current password:", session.Type("chpwd"));
                Assert.Contains("New password:", session.Type(Password));
                Assert.Contains("Confirm new password:", session.Type("second-password-9"));
                Assert.Contains("Your password has been changed.", session.Type("second-password-9"));
                Assert.DoesNotContain("second-password-9", session.Everything);
                WaitFor(() => _core.Player("Pwdy")["Password"].AsString == "second-password-9");
                var after = _core.Player("Pwdy");
                _output.WriteLine(Json(after));
                Assert.Equal("second-password-9", after["Password"].AsString);
                Assert.Equal(before["_id"], after["_id"]);
                Assert.Equal(before["NameKey"], after["NameKey"]);
                Assert.Equal(before["roles"], after["roles"]);
                session.Type("quit");
            }
            Assert.Equal(LoginResult.BadCredentials, new PlayerSession(_core, "Pwdy", Password).Result);
            using (var again = new PlayerSession(_core, "Pwdy", "second-password-9"))
            {
                Assert.Equal(LoginResult.Success, again.Result);
                again.Type("quit");
            }
            _core.RestartCore(importOnStartup: false);   // and the new password is what the restarted core finds
            using (var restarted = new PlayerSession(_core, "Pwdy", "second-password-9")) { Assert.Equal(LoginResult.Success, restarted.Result); restarted.Type("quit"); }
        }

        // ---- IE-30 to IE-34: area import and export against the real repositories ----

        [RealMongoFact]
        public void IE30_to_IE34_ImportAndExportAgainstTheRealRoomStore()
        {
            PrepareFiles();
            _core.RestartCore(importOnStartup: true);
            _core.SeedPlayer("Ivy", Password, "ie.a");
            _core.SeedPlayer("Bella", Password, "vt.bank");
            var roomA = _core.Db.GetCollection<BsonDocument>("room").Find(new BsonDocument("_id", "ie.a")).First();
            _output.WriteLine(Json(roomA));
            Assert.Equal("room a", roomA["ShortDescription"].AsString);

            using (var ivy = new PlayerSession(_core, "Ivy", Password))
            {
                Assert.Equal(LoginResult.Success, ivy.Result);
                // IE-30: an item on the floor and a changed file; the import keeps the item and refreshes the room Ivy stands in.
                Assert.Contains("You clone", ivy.Type("clone item default.stiletto"));
                Assert.Contains("You drop", ivy.Type("drop stiletto"));
                WaitFor(() => Collection("room").Find(new BsonDocument("_id", "ie.a")).First()["Items"].AsBsonArray.Count == 1);
                _core.WriteAreaFile("ie", ImportArea("Second text of room a.", "plain"));
                string imported = ivy.Type("import ie", 1200);
                _output.WriteLine(imported);
                Assert.Contains("1 updated", imported);
                roomA = Collection("room").Find(new BsonDocument("_id", "ie.a")).First();
                _output.WriteLine(Json(roomA));
                Assert.Equal("Second text of room a.", roomA["LongDescription"].AsString);
                Assert.Equal(1, roomA["Items"].AsBsonArray.Count);
                Assert.Contains("Second text of room a.", ivy.Type("look"));
                Assert.Contains("0 inserted, 0 updated, 2 unchanged", ivy.Type("import ie", 1200));

                // IE-31: the admin API export over the wire and the typed export.
                var admin = _core.ConnectAdmin();
                string token = admin.WebAuthenticate(new WebAuthRequest { Name = "Ivy", Password = Password, RemoteKey = "realmongo" }).Token;
                var export = admin.ExportArea(new ExportAreaRequest { Token = token, Area = "ie" });
                _output.WriteLine(export.Yaml);
                Assert.True(export.Found);
                Assert.Equal(2, export.RoomCount);
                Assert.Contains("Second text of room a.", export.Yaml);
                Assert.DoesNotContain("stiletto", export.Yaml);
                Assert.Contains("Not overwriting existing file", ivy.Type("export area ie", 1200));
                Assert.Contains("key: a", ivy.Type("export room ie.a", 1200));

                // IE-32 (the part that needs no generated map): NPC template from the file, and a shop that gets its starting stock from a file.
                var imp = Collection("npc_template").Find(new BsonDocument("_id", "ie.imp")).First();
                Assert.Equal("parry", imp["stance"].AsString);
                Assert.Contains("npcs:", export.Yaml);
                _core.WriteAreaFile("ie", ImportArea("Second text of room a.", "shop"));
                string kind = ivy.Type("import ie", 1200);
                _output.WriteLine(kind);
                Assert.Contains("Room type changed", kind);
                var roomB = Collection("room").Find(new BsonDocument("_id", "ie.b")).First();
                _output.WriteLine(Json(roomB));
                Assert.Equal("ShopRoom", roomB["_t"].IsBsonArray ? roomB["_t"].AsBsonArray.Last().AsString : roomB["_t"].AsString);
                Assert.Equal(2, roomB["stock"].AsBsonArray.Count);
                Assert.Equal(120, roomB["sellPercent"].ToInt32());
            }

            // IE-34: a bank holding money does not become a room.
            using (var bella = new PlayerSession(_core, "Bella", Password))
            {
                Assert.Equal(LoginResult.Success, bella.Result);
                var admin = _core.ConnectAdmin();
                string token = admin.WebAuthenticate(new WebAuthRequest { Name = "Bella", Password = Password, RemoteKey = "realmongo" }).Token;
                var coins = GiveCoins(admin, token, "bella", 100);
                Assert.Equal(AdminResult.Ok, coins.Result);
                Assert.Contains("deposit", bella.Type("deposit 30").ToLowerInvariant());
                WaitFor(() => Collection("room").Find(new BsonDocument("_id", "vt.bank")).First().Contains("vault") && Collection("room").Find(new BsonDocument("_id", "vt.bank")).First()["vault"].AsBsonArray.Count > 0);
                var bank = Collection("room").Find(new BsonDocument("_id", "vt.bank")).First();
                _output.WriteLine(Json(bank));
                Assert.Equal(30, bank["vault"].AsBsonArray[0]["count"].ToInt32());
                var bellaId = _core.Player("bella")["_id"].ToString(); Assert.Equal(1, bank["balances"].AsBsonArray.Count); Assert.Equal(bellaId, bank["balances"][0]["k"].ToString()); Assert.Equal(30, bank["balances"][0]["v"].ToInt32());
                _core.WriteAreaFile("vt", VaultArea.Replace("    type: bank\n", string.Empty));
                using (var ivy = new PlayerSession(_core, "Ivy", Password))
                {
                    string refused = ivy.Type("import vt", 1200);
                    _output.WriteLine(refused);
                    Assert.Contains("the bank holds 30 gold", refused);
                    Assert.Contains("nothing was written", refused);
                }
                bank = Collection("room").Find(new BsonDocument("_id", "vt.bank")).First();
                Assert.Contains("BankRoom", Json(bank));
                Assert.Equal(30, bank["vault"].AsBsonArray[0]["count"].ToInt32());
            }
        }

        // ---- write-through saves of items (get, drop, put) and the stored shape of the purse ----

        [RealMongoFact]
        public void GDI_CON_Persistence_GetDropAndPutAreWrittenThroughAndSurviveARestart()
        {
            PrepareFiles();
            _core.RestartCore(importOnStartup: true);
            _core.SeedPlayer("Gus", Password, "default.hall");
            var admin = _core.ConnectAdmin();
            string token = admin.WebAuthenticate(new WebAuthRequest { Name = "Gus", Password = Password, RemoteKey = "realmongo" }).Token;
            var pouch = admin.CreateItemTemplate(new SaveItemTemplateRequest { Token = token, Template = new ItemTemplateRecord { Id = "vt.pouch", Area = "vt", Short = "a leather pouch", Long = "A pouch.", Kind = "pouch", Capacity = 8000, Weight = 100, Handles = { "pouch" } } });
            Assert.Equal(AdminResult.Ok, pouch.Result);
            using (var gus = new PlayerSession(_core, "Gus", Password))
            {
                Assert.Equal(LoginResult.Success, gus.Result);
                gus.Type("clone item vt.pouch");
                gus.Type("clone item default.stiletto");
                gus.Type("clone item default.hunting_knife");
                // Player.Save is written through by get and drop: no `save` is typed anywhere in this test.
                WaitFor(() => Json(_core.Player("Gus")).Contains("stiletto"));
                var stored = _core.Player("Gus");
                _output.WriteLine(Json(stored));
                Assert.Contains("stiletto", Json(stored));
                Assert.Contains("You drop", gus.Type("drop knife"));
                WaitFor(() => Collection("room").Find(new BsonDocument("_id", "default.hall")).First()["Items"].AsBsonArray.Count == 1);
                var hall = Collection("room").Find(new BsonDocument("_id", "default.hall")).First();
                _output.WriteLine(Json(hall["Items"]));
                Assert.Equal(1, hall["Items"].AsBsonArray.Count);
                Assert.Contains("knife", Json(hall["Items"]));
                WaitFor(() => !Json(_core.Player("Gus")).Contains("hunting"));
                Assert.DoesNotContain("hunting", Json(_core.Player("Gus")));
                Assert.Contains("You put", gus.Type("put stiletto in pouch"));
                WaitFor(() => Json(_core.Player("Gus")["Inventory"]).Contains("Contents"));
                stored = _core.Player("Gus");
                _output.WriteLine(Json(stored["Inventory"]));
                Assert.Equal(1, stored["Inventory"].AsBsonArray.Count);
                Assert.Contains("stiletto", Json(stored["Inventory"][0]["contents"]));
                Assert.Contains("You get", gus.Type("get knife"));
                WaitFor(() => Collection("room").Find(new BsonDocument("_id", "default.hall")).First()["Items"].AsBsonArray.Count == 0);
                Assert.Equal(0, Collection("room").Find(new BsonDocument("_id", "default.hall")).First()["Items"].AsBsonArray.Count);
                gus.Type("drop knife");
                gus.Type("save");
            }
            _core.RestartCore(importOnStartup: false);
            using (var gus = new PlayerSession(_core, "Gus", Password))
            {
                Assert.Equal(LoginResult.Success, gus.Result);
                string look = gus.Type("look");
                _output.WriteLine(look);
                Assert.Contains("knife", look);
                string inventory = gus.Type("inventory");
                _output.WriteLine(inventory);
                Assert.Contains("pouch", inventory);
                Assert.Contains("You get", gus.Type("get stiletto from pouch"));
            }
        }

        // ---- the stored shape of the purse, a shop's stock and a bank's vault and balances ----

        [RealMongoFact]
        public void PurseShopAndBank_StoredShapeAfterASaveAndAReload()
        {
            PrepareFiles();
            _core.RestartCore(importOnStartup: true);
            _core.SeedPlayer("Hana", Password, "default.general_store");
            _core.SeedPlayer("Bob", Password, "vt.bank");
            var admin = _core.ConnectAdmin();
            string token = admin.WebAuthenticate(new WebAuthRequest { Name = "Hana", Password = Password, RemoteKey = "realmongo" }).Token;
            var stockBefore = Collection("room").Find(new BsonDocument("_id", "default.general_store")).First()["stock"].AsBsonArray.Count;
            _output.WriteLine("stock before: " + stockBefore);
            Assert.True(stockBefore > 0);

            using (var hana = new PlayerSession(_core, "Hana", Password))
            {
                Assert.Equal(AdminResult.Ok, GiveCoins(admin, token, "hana", 500).Result);
                string bought = hana.Type("buy cap", 1200);
                _output.WriteLine(bought);
                hana.Type("save");
                WaitFor(() => Json(_core.Player("Hana")).Contains("purse"));
                var stored = _core.Player("Hana");
                _output.WriteLine(Json(stored));
                Assert.True(stored.Contains("purse"), "no purse stored: " + Json(stored));
                var shop = Collection("room").Find(new BsonDocument("_id", "default.general_store")).First();
                _output.WriteLine(Json(shop["stock"]).Substring(0, Math.Min(600, Json(shop["stock"]).Length)));
                Assert.Equal(stockBefore - 1, shop["stock"].AsBsonArray.Count);
                Assert.Contains("startingStock", Json(shop));
            }
            using (var bob = new PlayerSession(_core, "Bob", Password))
            {
                string token2 = admin.WebAuthenticate(new WebAuthRequest { Name = "Bob", Password = Password, RemoteKey = "realmongo" }).Token;
                Assert.Equal(AdminResult.Ok, GiveCoins(admin, token2, "bob", 80).Result);
                bob.Type("deposit 50");
                bob.Type("save");
                WaitFor(() => Collection("room").Find(new BsonDocument("_id", "vt.bank")).First().Contains("balances"));
            }
            var bank = Collection("room").Find(new BsonDocument("_id", "vt.bank")).First();
            _output.WriteLine(Json(bank));
            var bobEntry = bank["balances"].AsBsonArray.Single(e => e["k"].ToString() == _core.Player("bob")["_id"].ToString()); Assert.Equal(50, bobEntry["v"].ToInt32());
            Assert.Equal(bank["balances"].AsBsonArray.Sum(e => e["v"].ToInt32()), bank["vault"].AsBsonArray.Sum(c => c["count"].ToInt32()));   // the vault holds the sum of the balances

            _core.RestartCore(importOnStartup: false);
            using (var bob = new PlayerSession(_core, "Bob", Password))
            {
                string balance = bob.Type("balance", 1000);
                _output.WriteLine(balance);
                Assert.Contains("50", balance);
                string coins = bob.Type("coins", 1000);
                _output.WriteLine(coins);
                Assert.Contains("30", coins);
            }
            using (var hana = new PlayerSession(_core, "Hana", Password))
            {
                string coins = hana.Type("coins", 1000);
                _output.WriteLine(coins);
                Assert.DoesNotContain("You have no coins", coins);
                string list = hana.Type("list", 1200);
                Assert.DoesNotContain("leather cap", list.Replace("leather_cap", ""));
            }
            // A restart with the startup import never restocks the shop (the starting stock is applied once).
            _core.RestartCore(importOnStartup: true);
            Assert.Equal(stockBefore - 1, Collection("room").Find(new BsonDocument("_id", "default.general_store")).First()["stock"].AsBsonArray.Count);
        }

        // ---- ST-F1 and SK-F1: stored fields that return to their default are removed by a real save ----

        [RealMongoFact]
        public void STF1_SKF1_StanceAndExpiredModifier_AreRemovedFromTheStoredPlayer()
        {
            PrepareFiles();
            _core.RestartCore(importOnStartup: true);
            _core.SeedPlayer("Stan", Password, "default.hall");
            Collection("player").UpdateOne(new BsonDocument("NameKey", "stan"), new BsonDocument("$set", new BsonDocument
            {
                { "skills", new BsonDocument("dodging", 100) },
                { "modifiers", new BsonArray { new BsonDocument { { "source", "Nebulosity" }, { "skill", "dodging" }, { "amount", 100 }, { "remaining", 2 } } } },
            }));
            using (var stan = new PlayerSession(_core, "Stan", Password))
            {
                Assert.Equal(LoginResult.Success, stan.Result);
                Assert.Contains("block", stan.Type("stance block"));
                stan.Type("save");
                WaitFor(() => _core.Player("Stan").Contains("stance"));
                var stored = _core.Player("Stan");
                _output.WriteLine(Json(stored));
                Assert.Equal("block", stored["stance"].AsString);
                Assert.True(stored.Contains("modifiers"), "the modifier should still be stored (it has not run out yet): " + Json(stored));

                Assert.Contains("dodge", stan.Type("stance dodge"));
                // wait for the world's real heartbeat to run the modifier out
                WaitFor(() => !stan.Type("skills", 300).Contains("200"), 60000);
                stan.Type("save");
                WaitFor(() => !_core.Player("Stan").Contains("stance") && !_core.Player("Stan").Contains("modifiers"), 8000);
                stored = _core.Player("Stan");
                _output.WriteLine(Json(stored));
                Assert.False(stored.Contains("stance"), "ST-F1: the stored stance is still there: " + Json(stored));
                Assert.False(stored.Contains("modifiers"), "SK-F1: the stored modifiers are still there: " + Json(stored));
                Assert.Equal(100, stored["skills"]["dodging"].ToInt32());
            }
            _core.RestartCore(importOnStartup: false);
            using (var stan = new PlayerSession(_core, "Stan", Password))
            {
                Assert.Contains("dodge", stan.Type("stance"));
                Assert.DoesNotContain("200", stan.Type("skills"));
            }
        }
    }
}
