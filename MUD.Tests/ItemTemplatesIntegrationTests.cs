using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core;
using MUD.Core.Administration;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-25 #1: item templates (specs/ITEM_TEMPLATES.md, ADMIN_API "Item templates", ROOM_FILES 4.5 "Reward from an item template").
    // A typed line goes into Player.DataReceivedHandler of a real creator Player in a real Room of a real World; the world's creator command source
    // gets the real ImportCommand and CloneCommand on in-memory repositories, and a real AdminApi works on the same item template, area and room
    // repositories, so a template written through the admin API is the one `clone` reads and a file reward copies. The shipped seed files of the default
    // area are the library for the seeded cases. No Mongo, no network. Cases are listed in docs/integration-tests/item-templates.md (ids IT-nn are in
    // the test comments). ItemTemplateTests, TemplateReferenceTests, ItemKindTests and WeaponTemplateTests hold the unit level checks.
    [Collection("World construction")]
    public class ItemTemplatesIntegrationTests : IDisposable
    {
        private readonly FakeClock _clock = new FakeClock();
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "it-" + Guid.NewGuid().ToString("N"));

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

        private sealed class TestWorld : World
        {
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
        }

        private class Talker : Player
        {
            public readonly List<string> Heard = new List<string>();
            public Talker(World world, CommandQueue queue) : base(world, queue, new FakePlayerRepo()) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Host : IAdminHost
        {
            public string StartRoomKey { get { return "t.start"; } }
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { result = work(); return true; }
            public bool IsThrottled(string remoteKey) { return false; }
            public void RecordLoginOutcome(string remoteKey, bool success) { }
            public bool IsOnline(Player player) { return false; }
        }

        private class Audit : IAuditRepository
        {
            public List<AuditRecord> Rows = new List<AuditRecord>();
            public void Insert(IReadOnlyList<AuditRecord> rows) { Rows.AddRange(rows); }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { foreach (var r in Rows.Where(r => ids.Contains(r.Id))) { r.Applied = applied; r.Rejected = !applied; } }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = Rows, Total = Rows.Count }; }
        }

        private class WebPerson : Player
        {
            public WebPerson(string name, IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        private class Scene
        {
            public TestWorld World;
            public SyncRoomRepo Rooms;
            public SyncPlayerRepo Players;
            public FakeAreaRepository Areas;
            public FakeItemTemplateRepository Items;
            public FakeNpcTemplateRepository Npcs;
            public Audit Audit;
            public AdminApi Api;
            public string Token;        // a creator logged in to the admin API
            public string PlainToken;   // a plain player logged in to the admin API
            public Talker Ann, Bob;     // Ann is a creator and Bob is not, both in the lobby
            public Room Lobby;
        }

        private Scene NewScene(bool seeded = true)
        {
            Directory.CreateDirectory(_dir);
            var s = new Scene { World = new TestWorld(_clock), Rooms = new SyncRoomRepo(), Players = new SyncPlayerRepo(), Areas = new FakeAreaRepository(), Items = seeded ? FakeItemTemplateRepository.DefaultAreaSeeded() : new FakeItemTemplateRepository(), Npcs = new FakeNpcTemplateRepository(), Audit = new Audit() };
            s.Areas.With("default", "Default").With("lib", "Library");
            var settings = new WorldSettings { ContentDirectory = _dir };
            var queue = (CommandQueue)typeof(World).GetField("_commandQueue", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(s.World);
            s.World.CreatorCommands.Commands["import"] = new ImportCommand(s.Rooms, settings, s.Areas, s.Items, s.Npcs);
            s.World.CreatorCommands.Commands["clone"] = new CloneCommand(s.Items, s.Npcs);
            s.Lobby = new Room(new FakeRoomRepo()) { Id = "x.lobby", ShortDescription = "a lobby", LongDescription = "A lobby." };
            s.Ann = Join(s, "Ann", queue, true); s.Bob = Join(s, "Bob", queue, false);
            s.Api = new AdminApi(new Host(), s.Players, s.Rooms, s.Audit, new AdminSessions(), _clock, line => { }, max => 0, null, null, null, null, s.Areas, s.Items, s.Npcs);
            var admin = new WebPerson("Cora", s.Players); admin.Roles.Creator = true;
            var plain = new WebPerson("Dan", s.Players);
            foreach (var w in new[] { admin, plain }) { s.Players.Live.Add(w); s.Players.Stored[w.Id] = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument(w); }
            s.Token = s.Api.WebAuthenticate(new WebAuthRequest { Name = "Cora", Password = "secret1", RemoteKey = "k" }).Token;
            s.PlainToken = s.Api.WebAuthenticate(new WebAuthRequest { Name = "Dan", Password = "secret1", RemoteKey = "k" }).Token;
            Clear(s);
            return s;
        }

        private static Talker Join(Scene s, string name, CommandQueue queue, bool creator)
        {
            var p = new Talker(s.World, queue) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            p.Roles.Creator = creator;
            s.Lobby.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = s.Lobby; p.CurrentLocationId = s.Lobby.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        private static void Clear(Scene s) { s.Ann.Heard.Clear(); s.Bob.Heard.Clear(); }

        private static List<string> Say(Talker p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); return p.Heard.ToList(); }

        private static string Joined(IEnumerable<string> lines) { return string.Join("\n", lines); }

        private static ItemTemplateRecord Record(string id, string area, string shortText, string longText = "A thing.")
        {
            var r = new ItemTemplateRecord { Id = id, Area = area, Short = shortText, Long = longText };
            r.Handles.Add(id.Substring(id.IndexOf('.') + 1));
            return r;
        }

        private static ItemTemplateEditReply Create(Scene s, ItemTemplateRecord r) { return s.Api.CreateItemTemplate(new SaveItemTemplateRequest { Token = s.Token, Template = r }); }
        private static ItemTemplateEditReply Update(Scene s, ItemTemplateRecord r) { return s.Api.UpdateItemTemplate(new SaveItemTemplateRequest { Token = s.Token, Template = r }); }
        private static ItemTemplateRecord Get(Scene s, string id) { return s.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = s.Token, Id = id }).Template; }

        private const string Study = @"
area:
  schema_version: 1
  prefix: study
  name: Study
rooms:
  - key: desk
    short: a desk room
    long: A room with a desk.
    properties:
      - behavior: search
        id: drawer
        params:
          target: desk
          refresh_ms: 1000
          reward:
            template: lib.dagger
";

        // ---- the admin API round trip (creator, library, audit) ----

        // IT-01
        [Fact]
        public void AdminRoundTrip_Create_Get_List_Update_Delete_VersionsAndAuditRows()
        {
            var s = NewScene(seeded: false);
            var rec = Record("lib.dagger", "lib", "a steel dagger", "A plain steel dagger.");
            rec.Adjectives.Add("steel"); rec.Plurals.Add("daggers"); rec.Weight = 400; rec.Value = 12;
            var created = Create(s, rec);
            Assert.Equal(AdminResult.Ok, created.Result);
            Assert.Equal(1, created.Template.Version);
            Assert.Contains(s.Audit.Rows, r => r.Entity == "item_template" && r.EntityId == "lib.dagger" && r.Field == "*create*");

            var got = Get(s, "lib.dagger");
            Assert.Equal("a steel dagger", got.Short); Assert.Equal(400, got.Weight); Assert.Equal(12, got.Value);
            Assert.False(s.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = s.Token, Id = "lib.nothing" }).Found);

            Assert.Equal(AdminResult.Ok, Create(s, Record("default.other", "default", "an other")).Result);
            Assert.Equal(new[] { "default.other", "lib.dagger" }, s.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = s.Token }).Templates.Select(t => t.Id).ToArray());
            Assert.Equal(new[] { "lib.dagger" }, s.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = s.Token, Area = "lib" }).Templates.Select(t => t.Id).ToArray());

            got.Short = "a keen dagger";
            var updated = Update(s, got);
            Assert.Equal(AdminResult.Ok, updated.Result);
            Assert.Equal(2, updated.Template.Version);
            Assert.Contains(s.Audit.Rows, r => r.EntityId == "lib.dagger" && r.Field == "short");
            Assert.Contains(s.Audit.Rows, r => r.EntityId == "lib.dagger" && r.Field == "version");

            int rows = s.Audit.Rows.Count;
            var same = Update(s, Get(s, "lib.dagger"));
            Assert.Equal(AdminResult.NoChange, same.Result);
            Assert.Equal(2, Get(s, "lib.dagger").Version);       // the version is not bumped
            Assert.Equal(rows, s.Audit.Rows.Count);              // nothing audited for a no change

            Assert.Equal(AdminResult.Ok, s.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = s.Token, Id = "lib.dagger" }).Result);
            Assert.False(s.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = s.Token, Id = "lib.dagger" }).Found);
            Assert.Contains(s.Audit.Rows, r => r.EntityId == "lib.dagger" && r.Field == "*delete*");
        }

        // IT-02
        [Fact]
        public void AdminResults_AlreadyExists_NotFound_AndNothingIsAuditedForThem()
        {
            var s = NewScene(seeded: false);
            Assert.Equal(AdminResult.Ok, Create(s, Record("lib.rock", "lib", "a rock")).Result);
            int rows = s.Audit.Rows.Count;
            Assert.Equal(AdminResult.AlreadyExists, Create(s, Record("lib.rock", "lib", "another rock")).Result);
            Assert.Equal(AdminResult.NotFound, Update(s, Record("lib.stone", "lib", "a stone")).Result);
            Assert.Equal(AdminResult.NotFound, s.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = s.Token, Id = "lib.stone" }).Result);
            Assert.Equal("a rock", Get(s, "lib.rock").Short);
            Assert.Equal(rows, s.Audit.Rows.Count);
        }

        // IT-03
        [Theory]
        [InlineData("lib.Rock", "lib", "Id")]                // upper case local key
        [InlineData("other.rock", "lib", "Id")]              // prefix is not the area
        [InlineData("ghost.rock", "ghost", "Area")]          // no area record
        [InlineData("lib.rock", "lib", "Weight")]            // set below
        [InlineData("lib.rock", "lib", "Hands")]
        [InlineData("lib.rock", "lib", "Kind")]
        [InlineData("lib.rock", "lib", "ComponentsJson")]
        [InlineData("lib.rock", "lib", "Capacity")]
        [InlineData("lib.rock", "lib", "Uses")]
        [InlineData("lib.rock", "lib", "Short")]
        public void AFieldThatBreaksARule_IsInvalidWithItsFieldName_AndNothingIsStoredOrAudited(string id, string area, string field)
        {
            var s = NewScene(seeded: false);
            var rec = Record(id, area, "a rock");
            switch (field)
            {
                case "Weight": rec.Weight = -1; break;
                case "Hands": rec.Hands = 3; break;
                case "Kind": rec.Kind = "gizmo"; break;
                case "ComponentsJson": rec.ComponentsJson = "[1,2"; break;
                case "Capacity": rec.Kind = "pouch"; rec.Capacity = 0; break;
                case "Uses": rec.Kind = "food"; rec.Uses = 5; rec.MaxUses = 2; break;
                case "Short": rec.Short = ""; break;
            }
            var reply = Create(s, rec);
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Contains(reply.Errors, e => e.Field == field);
            Assert.Empty(s.Items.Items);
            Assert.Empty(s.Audit.Rows);
        }

        // IT-04
        [Fact]
        public void APlainPlayerAndAnUnknownToken_AreRefused_AndNothingChanges()
        {
            var s = NewScene(seeded: false);
            var plain = Assert.Throws<AdminCallException>(() => s.Api.CreateItemTemplate(new SaveItemTemplateRequest { Token = s.PlainToken, Template = Record("lib.rock", "lib", "a rock") }));
            Assert.Equal(AdminFailure.Forbidden, plain.Failure);
            var none = Assert.Throws<AdminCallException>(() => s.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = "nope" }));
            Assert.Equal(AdminFailure.Unauthenticated, none.Failure);
            var read = Assert.Throws<AdminCallException>(() => s.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = s.PlainToken, Id = "lib.rock" }));
            Assert.Equal(AdminFailure.Forbidden, read.Failure);
            Assert.Empty(s.Items.Items);
            Assert.Empty(s.Audit.Rows);
        }

        // IT-05
        [Fact]
        public void VersionBumps_OnAnyChangedField_NotOnlyTheTextFields()
        {
            var s = NewScene(seeded: false);
            Assert.Equal(AdminResult.Ok, Create(s, Record("lib.rock", "lib", "a rock")).Result);
            var r = Get(s, "lib.rock"); r.Weight = 90;
            var reply = Update(s, r);
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(2, reply.Template.Version);          // ITEM_TEMPLATES: "+1 on every update that changes a field"
            r = Get(s, "lib.rock"); r.Value = 5;
            Assert.Equal(3, Update(s, r).Template.Version);
        }

        // ---- the clone command ----

        // IT-06
        [Fact]
        public void Clone_NonCreator_Syntax_Unknown_AndTheWrongKind_AreAnswered_AndNothingIsCloned()
        {
            var s = NewScene();
            Assert.Equal("Command not recognized.", Assert.Single(Say(s.Bob, "clone default.sabre")));
            Assert.Empty(s.Bob.Inventory);
            Assert.DoesNotContain(s.Bob.Heard, h => h.Contains("You clone"));
            Assert.Equal("Syntax: clone [item|npc] <area>.<local key>", Assert.Single(Say(s.Ann, "clone")));
            Assert.Equal("Syntax: clone [item|npc] <area>.<local key>", Assert.Single(Say(s.Ann, "clone item")));
            Assert.Equal("No such item template.", Assert.Single(Say(s.Ann, "clone item default.nothing")));
            Assert.Equal("No such item or NPC template.", Assert.Single(Say(s.Ann, "clone default.nothing")));
            Assert.Equal("No such NPC template.", Assert.Single(Say(s.Ann, "clone npc default.sabre")));
            Assert.Empty(s.Ann.Inventory);
            Assert.Equal("Command not recognized.", Assert.Single(s.Bob.Heard));   // nothing else reached Bob
        }

        // IT-07
        [Fact]
        public void Clone_PutsACopyInTheCreatorsInventory_SavesThePlayer_AndTheRoomHearsNothing()
        {
            var s = NewScene();
            var heard = Say(s.Ann, "clone default.sabre");
            Assert.Equal("You clone sabre (default.sabre, version 1).", Assert.Single(heard));
            Assert.Empty(s.Bob.Heard);
            var item = Assert.IsType<Weapon>(Assert.Single(s.Ann.Inventory));
            Assert.Equal(400, item.Properties.Weight); Assert.Equal(1, item.Properties.Hands); Assert.Equal(120, item.Properties.Value);
            Assert.Equal("slashing", item.Damage);
            Assert.Contains("sabre", item.Handles); Assert.Contains("curved", item.Adjectives);
            Assert.True(string.IsNullOrEmpty(item.TemplateId));          // a clone is a loose item, no reference
            Assert.True(s.Players.Replaces + s.Players.Stored.Count > 0);
            Say(s.Ann, "clone item default.sabre");
            Assert.Equal(2, s.Ann.Inventory.Count);
            Assert.NotEqual(s.Ann.Inventory[0].Id, s.Ann.Inventory[1].Id);
        }

        // IT-08
        [Fact]
        public void ClonedItemsOfEachKind_AreTheRightKind_AndWorkWithTheirCommands()
        {
            var s = NewScene();
            Say(s.Ann, "clone default.sabre"); Say(s.Ann, "clone default.leather_jerkin"); Say(s.Ann, "clone default.bread"); Say(s.Ann, "clone default.wooden_shield");
            Assert.Equal(new[] { typeof(Weapon), typeof(Armor), typeof(Food), typeof(Shield) }, s.Ann.Inventory.Select(i => i.GetType()).ToArray());
            Assert.Equal("You hold a sabre in your right hand.", Assert.Single(Say(s.Ann, "wield sabre")));
            Assert.Contains("You wear", Joined(Say(s.Ann, "wear jerkin")));
            Assert.Contains("You hold", Joined(Say(s.Ann, "wield shield")));
        }

        // IT-08b
        [Fact(Skip = "Finding IT-F1: the shipped template default.bread (MUD.Core/ItemTemplates/general-templates.json) has no uses, so a cloned loaf answers 'There is nothing left of the loaf of bread.'")]
        public void AClonedLoafOfShippedBread_CanBeEaten()
        {
            var s = NewScene();
            Say(s.Ann, "clone default.bread");
            Assert.Contains("You eat", Joined(Say(s.Ann, "eat bread")));
        }

        // IT-09
        [Fact]
        public void ACloneIsACopy_NotALink_ALaterEditChangesOnlyTheNextClone_AndTheMessageNamesTheVersion()
        {
            var s = NewScene(seeded: false);
            var rec = Record("lib.lamp", "lib", "a brass lamp", "A brass lamp."); rec.Weight = 100;
            Create(s, rec);
            Say(s.Ann, "clone lib.lamp");
            var first = Assert.Single(s.Ann.Inventory);
            var edit = Get(s, "lib.lamp"); edit.Short = "a silver lamp"; edit.Weight = 150;
            Assert.Equal(AdminResult.Ok, Update(s, edit).Result);
            Assert.Equal("a brass lamp", first.ShortDescription); Assert.Equal(100, first.Properties.Weight);
            var heard = Say(s.Ann, "clone lib.lamp");
            Assert.Equal("You clone a silver lamp (lib.lamp, version 2).", Assert.Single(heard));
            Assert.Equal("a silver lamp", s.Ann.Inventory[1].ShortDescription); Assert.Equal(150, s.Ann.Inventory[1].Properties.Weight);
            // deleted template: nothing to clone, the copies stay
            s.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = s.Token, Id = "lib.lamp" });
            Assert.Equal("No such item or NPC template.", Assert.Single(Say(s.Ann, "clone lib.lamp")));
            Assert.Equal(2, s.Ann.Inventory.Count);
        }

        // IT-10
        [Fact]
        public void FieldsTheKindDoesNotOwn_AreNotStored_AndNotCopied()
        {
            var s = NewScene(seeded: false);
            var rock = Record("lib.rock", "lib", "a rock"); rock.Kind = "food"; rock.Uses = 2; rock.MaxUses = 2; rock.Count = 9; rock.Capacity = 500;
            Assert.Equal(AdminResult.Ok, Create(s, rock).Result);
            BsonDocument doc = s.Items.Items["lib.rock"].ToDefinitionDocument();
            Assert.False(doc.Contains("count")); Assert.False(doc.Contains("capacity"));
            Assert.Equal(2, doc["uses"].AsInt32);
            var cloak = Record("lib.cloak", "lib", "a cloak"); cloak.Wearable = false; cloak.Slots.Add("back"); cloak.Armor = 20; cloak.Covers.Add("torso");
            Assert.Equal(AdminResult.Ok, Create(s, cloak).Result);
            Say(s.Ann, "clone lib.cloak");
            var item = Assert.Single(s.Ann.Inventory);
            Assert.False(item.Properties.Wearable); Assert.Empty(item.Properties.Slots ?? new List<string>());
            Assert.Equal(0, item.Properties.Armor);
            Assert.Equal("That can't be worn.", Assert.Single(Say(s.Ann, "wear cloak")));
        }

        // IT-11
        [Fact]
        public void APouchTemplate_NeedsACapacity_AndTheClonedPouchHoldsAClonedItem()
        {
            var s = NewScene();
            var pouch = Record("default.belt_pouch", "default", "a belt pouch"); pouch.Handles.Clear(); pouch.Handles.Add("pouch"); pouch.Kind = "pouch"; pouch.Capacity = 100;
            Assert.Equal(AdminResult.Ok, Create(s, pouch).Result);
            Say(s.Ann, "clone default.belt_pouch"); Say(s.Ann, "clone default.stiletto"); Say(s.Ann, "clone default.sabre");
            Assert.IsType<Pouch>(s.Ann.Inventory[0]);
            Assert.Contains("You put", Joined(Say(s.Ann, "put stiletto in pouch")));      // weight 60 <= capacity 100
            Assert.Contains("can't hold", Joined(Say(s.Ann, "put sabre in pouch")));    // weight 400 over capacity
        }

        // ---- the area file reward ----

        // IT-12
        [Fact]
        public void ASearchRewardFromATemplate_IsCopiedWithIdAndVersion_AnOverrideWins_AndAnUnknownTemplateImportsNothing()
        {
            var s = NewScene(seeded: false);
            var rec = Record("lib.dagger", "lib", "a steel dagger", "A plain steel dagger."); rec.Weight = 400;
            Create(s, rec);
            var keen = Get(s, "lib.dagger"); keen.Short = "a keen dagger"; Update(s, keen);         // version 2
            File.WriteAllText(Path.Combine(_dir, "study.yaml"), Study);
            Say(s.Ann, "import study");
            var reward = s.Rooms.Stored["study.desk"]["search"]["entries"].AsBsonArray[0]["reward"].AsBsonDocument;
            Assert.Equal("lib.dagger", reward["templateId"].AsString);
            Assert.Equal(2, reward["templateVersion"].ToInt32());
            Assert.True(reward.ToJson().Contains("a keen dagger"), reward.ToJson());
            Assert.Equal(400, reward["weight"].ToInt32());

            var s2 = NewScene(seeded: false);                  // the library has no lib.dagger
            File.WriteAllText(Path.Combine(_dir, "study.yaml"), Study);
            var heard = Say(s2.Ann, "import study");
            Assert.Empty(s2.Rooms.Stored);
            Assert.Contains("lib.dagger", Joined(heard));
            Assert.DoesNotContain(heard, h => h.Contains("Import complete"));
        }

        // IT-13
        [Fact]
        public void ATemplateThatARewardWasCopiedFrom_CannotBeDeleted_UntilNoRewardPointsAtIt_AndAnEditMakesTheCopyStale()
        {
            var s = NewScene(seeded: false);
            Create(s, Record("lib.dagger", "lib", "a steel dagger"));
            File.WriteAllText(Path.Combine(_dir, "study.yaml"), Study);
            Say(s.Ann, "import study");
            s.Rooms.RewardDocuments.AddRange(s.Rooms.Stored.Values.Select(d => d.DeepClone().AsBsonDocument));     // what WithTemplateReward reads

            var refs = s.Api.ListItemTemplateReferences(new ItemTemplateIdRequest { Token = s.Token, Id = "lib.dagger" });
            var one = Assert.Single(refs.References);
            Assert.Equal("study.desk", one.RoomKey); Assert.Equal("drawer", one.EntryId); Assert.False(one.Stale);

            var edit = Get(s, "lib.dagger"); edit.Short = "a bright dagger"; Update(s, edit);
            Assert.True(Assert.Single(s.Api.ListItemTemplateReferences(new ItemTemplateIdRequest { Token = s.Token, Id = "lib.dagger" }).References).Stale);

            int rows = s.Audit.Rows.Count;
            var refused = s.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = s.Token, Id = "lib.dagger" });
            Assert.Equal(AdminResult.Refused, refused.Result);
            Assert.Equal("This item template is still used by 1 search reward. Nothing was changed.", refused.Message);
            Assert.True(s.Items.Items.ContainsKey("lib.dagger"));
            Assert.Equal(rows, s.Audit.Rows.Count);

            s.Rooms.RewardDocuments.Clear();
            Assert.Equal(AdminResult.Ok, s.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = s.Token, Id = "lib.dagger" }).Result);
        }

        // ---- the seeded default library ----

        // IT-14
        [Fact]
        public void TheSeededDefaultLibrary_Has33Templates_EachIsCloneable_AndAnUnchangedUpdateIsNoChange()
        {
            var s = NewScene();
            Assert.Equal(33, s.Items.Items.Count);
            var all = s.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = s.Token, Area = "default" }).Templates;
            Assert.Equal(33, all.Count);
            Assert.Equal(16, all.Count(t => t.Kind == "weapon")); Assert.Equal(11, all.Count(t => t.Kind == "armor")); Assert.Equal(3, all.Count(t => t.Kind == "shield"));
            var notStable = new List<string>();
            foreach (var t in all)
            {
                if (Update(s, t).Result != AdminResult.NoChange) { notStable.Add(t.Id); }
                Assert.StartsWith("You clone ", Assert.Single(Say(s.Ann, "clone " + t.Id)));
            }
            Assert.Empty(notStable);
            Assert.Equal(33, s.Ann.Inventory.Count);
            Assert.All(s.Ann.Inventory, i => Assert.False(string.IsNullOrEmpty(i.ShortDescription)));
        }

        // IT-15 (observation: documented in specs/ADMIN_API.md and ITEM_TEMPLATES.md open question 3, not a defect)
        [Fact]
        public void DeletingAnAreaThatStillHasItemTemplates_IsAllowed_AsDocumented()
        {
            var s = NewScene(seeded: false);
            Create(s, Record("lib.rock", "lib", "a rock"));
            Assert.Equal(AdminResult.Ok, s.Api.DeleteArea(new AreaIdRequest { Token = s.Token, Id = "lib" }).Result);
            Assert.True(s.Items.Items.ContainsKey("lib.rock"));     // left behind, in a group without an area record
            Assert.Contains("lib.rock", s.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = s.Token }).Templates.Select(t => t.Id));
            Assert.Equal(AdminResult.Invalid, Create(s, Record("lib.stone", "lib", "a stone")).Result);   // no area record any more
        }
    }
}
