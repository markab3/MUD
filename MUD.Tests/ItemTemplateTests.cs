using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.Areas;
using BehaviorHookInfo = MUD.Core.Behaviors.Catalogue.BehaviorHookInfo;
using BehaviorConfigField = MUD.Core.Behaviors.Catalogue.BehaviorConfigField;
using BehaviorInfo = MUD.Core.Behaviors.Catalogue.BehaviorInfo;
using MUD.Core.GameObjects;
using MUD.Core.Modules;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Item templates (collection "item_template"): rules, documents and the Admin calls. No database: an in-memory IItemTemplateRepository.
    // ItemTemplateRepository was NOT run here (no MongoDB in the sandbox); see specs/ADMIN_API.md "Not verified here".

    public class ItemTemplateRulesTests
    {
        [Theory]
        [InlineData("t.sword", "t")]
        [InlineData("a.b.sword_2", "a.b")]
        public void CheckId_AcceptsAreaDotLocal(string id, string area) { Assert.Null(ItemTemplateRules.CheckId(id, area)); }

        [Theory]
        [InlineData("t.sword", "")]            // no area
        [InlineData("t.sword", "Bad Area")]     // bad prefix grammar
        [InlineData("", "t")]                   // no id
        [InlineData("u.sword", "t")]            // prefix differs
        [InlineData("tsword", "t")]             // no dot
        [InlineData("t.Sword", "t")]            // local key grammar
        [InlineData("t.", "t")]                 // empty local key
        public void CheckId_RefusesBadIds(string id, string area) { Assert.NotNull(ItemTemplateRules.CheckId(id, area)); }

        [Fact]
        public void CheckId_RefusesTooLongIds()
        {
            Assert.NotNull(ItemTemplateRules.CheckId("t." + new string('a', RoomRules.MaxKey), "t"));
        }

        [Fact]
        public void CheckWords_NullIsEmpty_LimitsEntriesAndRefusesBlanksAndRepeats()
        {
            Assert.Null(ItemTemplateRules.CheckWords("handles", null));
            Assert.Null(ItemTemplateRules.CheckWords("handles", new string[0]));
            Assert.Null(ItemTemplateRules.CheckWords("handles", new[] { "sword", "blade" }));
            Assert.NotNull(ItemTemplateRules.CheckWords("handles", new[] { "sword", "" }));
            Assert.NotNull(ItemTemplateRules.CheckWords("handles", new[] { "sword", "sword" }));
            Assert.NotNull(ItemTemplateRules.CheckWords("handles", new[] { new string('x', RoomRules.MaxFeatureWord + 1) }));
            Assert.NotNull(ItemTemplateRules.CheckWords("handles", Enumerable.Range(0, ItemTemplateRules.MaxWords + 1).Select(i => "w" + i).ToList()));
            Assert.Null(ItemTemplateRules.CheckWords("handles", Enumerable.Range(0, ItemTemplateRules.MaxWords).Select(i => "w" + i).ToList()));
        }

        [Fact]
        public void ParseComponents_EmptyIsNone_ObjectIsKept_JunkAndOversizeAreRefused()
        {
            Assert.Null(ItemTemplateRules.ParseComponents(null, out var none)); Assert.Null(none);
            Assert.Null(ItemTemplateRules.ParseComponents("  ", out none)); Assert.Null(none);
            Assert.Null(ItemTemplateRules.ParseComponents("{\"weight\": 3}", out var ok)); Assert.Equal(3, ok["weight"].AsInt32);
            Assert.NotNull(ItemTemplateRules.ParseComponents("not json", out var bad)); Assert.Null(bad);
            Assert.NotNull(ItemTemplateRules.ParseComponents("[1,2]", out bad));
            string big = new BsonDocument("blob", new string('x', ItemTemplateRules.MaxComponentBytes)).ToJson();
            Assert.NotNull(ItemTemplateRules.ParseComponents(big, out bad)); Assert.Null(bad);
        }

        [Fact]
        public void ParseBehavior_ValidatesLikeBehaviorRef_AndParsesTheConfig()
        {
            Assert.Null(ItemTemplateRules.ParseBehavior("item.take", "desert", "Thing", 2, "{\"a\":1}", out var parsed));
            Assert.Equal((2, 1), (parsed.Priority, parsed.Config["a"].AsInt32));
            Assert.Null(ItemTemplateRules.ParseBehavior("item.take", "desert", "Thing", 0, "", out parsed));
            Assert.Equal(0, parsed.Config.ElementCount);
            Assert.NotNull(ItemTemplateRules.ParseBehavior("item.take", "desert", "Thing", 0, "{oops", out parsed)); Assert.Null(parsed);
            string unknown = ItemTemplateRules.ParseBehavior("nope", "desert", "Thing", 0, "{}", out parsed);
            Assert.NotNull(unknown); Assert.DoesNotContain("nope", unknown);
            Assert.NotNull(ItemTemplateRules.ParseBehavior("item.take", "has space", "Thing", 0, "{}", out parsed));
            Assert.NotNull(ItemTemplateRules.ParseBehavior("item.take", "desert", "", 0, "{}", out parsed));
            string big = new BsonDocument("blob", new string('x', MUD.Core.Behaviors.BehaviorRef.MaxConfigBytes)).ToJson();
            Assert.NotNull(ItemTemplateRules.ParseBehavior("item.take", "desert", "Thing", 0, big, out parsed));
        }

        [Fact]
        public void TheDocumentRoundTrips_AndToleratesMissingFields()
        {
            var entry = new ItemTemplate
            {
                Id = "t.sword", Area = "t", Short = "a sword", Long = "Sharp.", Handles = { "sword" }, Adjectives = { "iron" }, Plurals = { "swords" },
                Components = new BsonDocument("weight", 3), Version = 4,
                Behaviors = { new MUD.Core.Behaviors.BehaviorRef("item.take", "m", "T", 5, new BsonDocument("k", "v")) },
            };
            ItemTemplate back = BsonSerializer.Deserialize<ItemTemplate>(entry.ToBsonDocument());
            Assert.Equal(("t.sword", "t", "a sword", "Sharp.", 4), (back.Id, back.Area, back.Short, back.Long, back.Version));
            Assert.Equal(new[] { "sword" }, back.Handles);
            Assert.Equal(new[] { "iron" }, back.Adjectives);
            Assert.Equal(new[] { "swords" }, back.Plurals);
            Assert.Equal(3, back.Components["weight"].AsInt32);
            var b = Assert.Single(back.Behaviors);
            Assert.Equal(("item.take", "m", "T", 5, "v"), (b.Hook, b.Module, b.Type, b.Priority, b.Config["k"].AsString));

            ItemTemplate bare = BsonSerializer.Deserialize<ItemTemplate>(new BsonDocument("_id", "x.y"));
            Assert.Equal((string.Empty, string.Empty, string.Empty, 1), (bare.Area, bare.Short, bare.Long, bare.Version));
            Assert.Empty(bare.Handles); Assert.Empty(bare.Adjectives); Assert.Empty(bare.Plurals);
            Assert.Null(bare.Components);

            BsonDocument written = new ItemTemplate { Id = "a.b", Handles = null, Adjectives = null, Plurals = null, Behaviors = null }.ToBsonDocument();
            Assert.False(written.Contains("components"));
            Assert.Equal(0, written["handles"].AsBsonArray.Count);
        }
    }

    public class AdminItemTemplateApiTests
    {
        private class Host : IAdminHost
        {
            public bool Available = true;
            public string StartRoomKey { get { return "t.start"; } }
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { if (!Available) { result = default(T); return false; } result = work(); return true; }
            public bool IsThrottled(string remoteKey) { return false; }
            public void RecordLoginOutcome(string remoteKey, bool success) { }
            public bool IsOnline(Player player) { return false; }
        }

        // A module catalogue with one item behavior, standing in for the core item behaviors that no longer exist.
        private class SnackModule : IModuleControl
        {
            public IReadOnlyList<ModuleStatus> GetStatuses()
            {
                var info = new BehaviorInfo
                {
                    Module = "snack", Type = "Snack", Title = "Snack", Summary = "s", Description = "d",
                    Hooks = new List<BehaviorHookInfo> { new BehaviorHookInfo { Hook = "command.entered", Required = true } },
                    AppliesTo = new List<string> { "item" }, Config = new List<BehaviorConfigField>(), ExampleJson = "{}",
                };
                return new[] { new ModuleStatus { Name = "snack", State = ModuleState.Stopped, EverStarted = true, Catalogue = new[] { info } } };
            }
            public string RequestStart(string name) { return null; }
            public string RequestStop(string name) { return null; }
            public string RequestRestart(string name) { return null; }
        }

        private class Audit : IAuditRepository
        {
            public List<AuditRecord> Rows = new List<AuditRecord>();
            public bool FailInsert;
            public void Insert(IReadOnlyList<AuditRecord> rows) { if (FailInsert) { throw new InvalidOperationException("audit down"); } Rows.AddRange(rows); }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { foreach (var r in Rows.Where(r => ids.Contains(r.Id))) { r.Applied = applied; r.Rejected = !applied; } }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = Rows, Total = Rows.Count }; }
        }


        private class ItemTemplatePerson : Player
        {
            public ItemTemplatePerson(string name, IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        private class Fixture
        {
            public Host Host = new Host();
            public Audit Audit = new Audit();
            public SyncPlayerRepo Players = new SyncPlayerRepo();
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public AdminSessions Sessions = new AdminSessions();
            public FakeAreaRepository Areas = new FakeAreaRepository().With("t", "Test land", "A test region.").With("u");
            public FakeItemTemplateRepository Items = new FakeItemTemplateRepository();
            public List<string> Log = new List<string>();
            public AdminApi Api;

            public Fixture(bool withStore = true, bool withAreas = true)
            {
                Api = new AdminApi(Host, Players, Rooms, Audit, Sessions, new FakeClock(), Log.Add, max => 0, new SnackModule(), null, null, null,
                    withAreas ? Areas : null, withStore ? Items : null);
            }

            public string Login(string name, bool creator = false, bool admin = false, bool player = false)
            {
                var person = new ItemTemplatePerson(name, Players);
                person.Roles.Creator = !player && (creator || admin);
                person.Roles.Admin = !player && admin;
                Players.Live.Add(person);
                Players.Stored[person.Id] = person.ToBsonDocument();
                return Api.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
            }

            public string Creator() { return Login("Cora", creator: true); }
        }

        private static ItemTemplateRecord Record(string id = "t.sword", string area = "t", string shortText = "a sword", string longText = "A sharp sword.")
        {
            var r = new ItemTemplateRecord { Id = id, Area = area, Short = shortText, Long = longText };
            r.Handles.Add("sword");
            return r;
        }

        private static SaveItemTemplateRequest Save(string token, ItemTemplateRecord record) { return new SaveItemTemplateRequest { Token = token, Template = record }; }

        private static ItemTemplate Entry(string id, string area, string shortText = "s") { return new ItemTemplate { Id = id, Area = area, Short = shortText, Long = "l" }; }

        // ---------------------------------------------------------------- usable items (food and wand)

        [Fact]
        public void AFoodTemplateIsSavedWithItsUsesAndComesBackInTheRecord()
        {
            var f = new Fixture();
            ItemTemplateRecord record = Record("t.bread", shortText: "a loaf of bread");
            record.Kind = "food"; record.Uses = 3; record.MaxUses = 3;

            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(f.Creator(), record));

            Assert.Equal(AdminResult.Ok, reply.Result);
            ItemTemplate stored = f.Items.Items["t.bread"];
            Assert.Equal(("food", 3, 3), (stored.Kind, stored.Uses, stored.MaxUses));
            Assert.Equal(("food", 3, 3), (reply.Template.Kind, reply.Template.Uses, reply.Template.MaxUses));
        }

        [Fact]
        public void AWeaponTemplateStoresItsMissLineAndPenetration_AndAnAbsentMissLineIsTheDefault()
        {
            var f = new Fixture();
            ItemTemplateRecord record = Record("t.sabre", shortText: "a sabre");
            record.Kind = "weapon"; record.Hands = 1; record.MissLine = 25; record.Penetration = 10;

            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(f.Creator(), record));

            Assert.Equal(AdminResult.Ok, reply.Result);
            BsonDocument stored = f.Items.Items["t.sabre"].ToBsonDocument();
            Assert.Equal((25, 10), (stored["missLine"].AsInt32, stored["penetration"].AsInt32));
            Assert.Equal((25, 10), (reply.Template.MissLine, reply.Template.Penetration));
            Assert.False(stored.Contains("scaling"));

            ItemTemplateRecord plain = Record("t.knife", shortText: "a knife");
            plain.Kind = "weapon"; plain.Hands = 1;
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(f.Creator(), plain)).Result);
            BsonDocument bare = f.Items.Items["t.knife"].ToBsonDocument();
            Assert.False(bare.Contains("missLine")); Assert.False(bare.Contains("penetration"));
            Assert.Equal(30, f.Items.Items["t.knife"].MissLine);
        }

        [Fact]
        public void AShieldTemplateStoresItsScaling_AndOtherKindsStoreNoneOfTheNewFields()
        {
            var f = new Fixture();
            ItemTemplateRecord shield = Record("t.tower", shortText: "a tower shield");
            shield.Kind = "shield"; shield.Scaling = 120; shield.MissLine = 5; shield.Penetration = 9;
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(f.Creator(), shield));
            Assert.Equal(AdminResult.Ok, reply.Result);
            BsonDocument stored = f.Items.Items["t.tower"].ToBsonDocument();
            Assert.Equal(120, stored["scaling"].AsInt32);
            Assert.False(stored.Contains("missLine")); Assert.False(stored.Contains("penetration"));

            ItemTemplateRecord coat = Record("t.coat", shortText: "a coat");
            coat.Kind = "armor"; coat.Armor = 30; coat.Scaling = 90; coat.MissLine = 5; coat.Penetration = 9;
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(f.Creator(), coat)).Result);
            BsonDocument armor = f.Items.Items["t.coat"].ToBsonDocument();
            foreach (string name in new[] { "scaling", "missLine", "penetration" }) { Assert.False(armor.Contains(name), name); }
        }

        [Theory]
        [InlineData("weapon", 101, 0, 100, "MissLine", "Miss line must be from 0 to 100.")]
        [InlineData("weapon", 30, -1, 100, "Penetration", "Penetration cannot be negative.")]
        [InlineData("shield", 30, 0, -1, "Scaling", "Scaling cannot be negative.")]
        public void BadMissLinePenetrationAndScalingAreFieldErrors(string kind, int missLine, int penetration, int scaling, string field, string message)
        {
            var f = new Fixture();
            ItemTemplateRecord record = Record("t.bad", shortText: "a thing");
            record.Kind = kind; record.Hands = 1; record.MissLine = missLine; record.Penetration = penetration; record.Scaling = scaling;
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(f.Creator(), record));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            FieldError error = Assert.Single(reply.Errors);
            Assert.Equal((field, message), (error.Field, error.Message));
            Assert.False(f.Items.Items.ContainsKey("t.bad"));
        }

        [Fact]
        public void AnAdminTemplateUpdateThatChangesOnlyTheMissLine_IsAuditedAsThatField()
        {
            var f = new Fixture();
            string token = f.Creator();
            ItemTemplateRecord record = Record("t.sabre", shortText: "a sabre");
            record.Kind = "weapon"; record.Hands = 1;
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);
            record.Version = 1; record.MissLine = 40;
            Assert.Equal(AdminResult.Ok, f.Api.UpdateItemTemplate(Save(token, record)).Result);
            Assert.Contains(f.Audit.Rows, r => r.Field == "missLine");
            Assert.Equal(40, f.Items.Items["t.sabre"].MissLine);
        }

        [Fact]
        public void AnOrdinaryTemplateStoresNoUsableFieldsEvenIfUsesAreSent()
        {
            var f = new Fixture();
            ItemTemplateRecord record = Record();
            record.Uses = 5; record.MaxUses = 5;

            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(f.Creator(), record)).Result);

            BsonDocument stored = f.Items.Items["t.sword"].ToBsonDocument();
            Assert.False(stored.Contains("usable")); Assert.False(stored.Contains("uses")); Assert.False(stored.Contains("maxUses"));
        }

        [Theory]
        [InlineData("potion", 1, 1)]   // not a usable type
        [InlineData("wand", -1, 3)]    // negative
        [InlineData("wand", 1, -3)]
        [InlineData("wand", 4, 3)]     // uses above the maximum
        public void ABadUsableTypeOrUsesIsRefusedNamingTheField(string usable, int uses, int maxUses)
        {
            var f = new Fixture();
            ItemTemplateRecord record = Record();
            record.Kind = usable; record.Uses = uses; record.MaxUses = maxUses;

            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(f.Creator(), record));

            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(usable == "potion" ? "Kind" : "Uses", Assert.Single(reply.Errors).Field);
            Assert.Empty(f.Items.Items);
        }

        [Fact]
        public void ChangingTheUsesRaisesTheVersionAndIsAudited()
        {
            var f = new Fixture();
            string token = f.Creator();
            ItemTemplateRecord record = Record("t.wand", shortText: "a wand");
            record.Kind = "wand"; record.Uses = 2; record.MaxUses = 2;
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);
            f.Audit.Rows.Clear();

            record.Uses = 1;
            ItemTemplateEditReply reply = f.Api.UpdateItemTemplate(Save(token, record));

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(2, reply.Template.Version);
            Assert.Equal(new[] { "uses", "version" }, f.Audit.Rows.Select(r => r.Field));
        }

        [Fact]
        public void ToItemMakesAFoodOrAWandWithTheUsesAndAnOrdinaryItemOtherwise()
        {
            Food food = Assert.IsType<Food>(new ItemTemplate { Id = "t.b", Short = "bread", Long = "l", Kind = "food", Uses = 2, MaxUses = 3 }.ToItem());
            Assert.Equal((2, 3), (food.Uses, food.MaxUses));
            Wand wand = Assert.IsType<Wand>(new ItemTemplate { Id = "t.w", Short = "wand", Long = "l", Kind = "wand", Uses = 1, MaxUses = 4 }.ToItem());
            Assert.Equal((1, 4), (wand.Uses, wand.MaxUses));
            Assert.Equal(typeof(InventoryItem), new ItemTemplate { Id = "t.s", Short = "sword", Long = "l" }.ToItem().GetType());
        }

        [Fact]
        public void ATemplateGoldenDocumentWithUsableFieldsRoundTrips()
        {
            var golden = new BsonDocument
            {
                { "_id", "default.bread" }, { "area", "default" }, { "short", "loaf of bread" }, { "long", "A tasty loaf of fresh bread." },
                { "handles", new BsonArray { "bread", "loaf" } }, { "adjectives", new BsonArray() }, { "plurals", new BsonArray { "loaves" } },
                { "behaviors", new BsonArray() }, { "kind", "food" }, { "uses", 3 }, { "maxUses", 3 },
                { "version", 2 }, { "updatedAt", new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc) }, { "updatedBy", "Cora" },
            };

            ItemTemplate template = BsonSerializer.Deserialize<ItemTemplate>(golden);
            BsonDocument back = template.ToBsonDocument(typeof(ItemTemplate));

            Assert.Equal(("food", 3, 3), (template.Kind, template.Uses, template.MaxUses));
            Assert.Equal(golden.Names.OrderBy(n => n, StringComparer.Ordinal), back.Names.OrderBy(n => n, StringComparer.Ordinal));
            foreach (BsonElement e in golden) { Assert.Equal(e.Value, back[e.Name]); }
        }

        [Fact]
        public void AnOldTemplateDocumentWithoutUsableFieldsLoadsAsOrdinary()
        {
            ItemTemplate template = BsonSerializer.Deserialize<ItemTemplate>(new BsonDocument { { "_id", "a.b" }, { "area", "a" } });
            Assert.Equal((null, 0, 0), (template.Kind, template.Uses, template.MaxUses));
        }

        // ---------------------------------------------------------------- item kinds (specs/ITEM_KINDS.md)

        [Fact]
        public void AWeaponTemplateStoresKindPolearmAndDamage_AndGetReturnsThem()
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record();
            record.Kind = "weapon"; record.Hands = 2; record.Polearm = true; record.Damage = "piercing"; record.Uses = 5; record.Wearable = true; record.Armor = 4;
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);

            ItemTemplate stored = f.Items.Items["t.sword"];
            Assert.Equal(("weapon", true, "piercing", 2), (stored.Kind, stored.Polearm, stored.Damage, (int)stored.Hands));
            Assert.Equal((0, false, 0), (stored.Uses, stored.Wearable, stored.Armor));   // not owned by a weapon: not stored
            ItemTemplateRecord got = f.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" }).Template;
            Assert.Equal(("weapon", true, "piercing"), (got.Kind, got.Polearm, got.Damage));
        }

        [Theory]
        [InlineData(0, false, "", "Hands")]
        [InlineData(3, false, "", "Hands")]
        [InlineData(1, true, "", "Hands")]
        [InlineData(1, false, "fire", "Damage")]
        public void ABadWeaponIsRefusedNamingTheField(int hands, bool polearm, string damage, string field)
        {
            var f = new Fixture();
            var record = Record();
            record.Kind = "weapon"; record.Hands = hands; record.Polearm = polearm; record.Damage = damage;
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(f.Creator(), record));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(field, Assert.Single(reply.Errors).Field);
            Assert.Empty(f.Items.Items);
        }

        [Theory]
        [InlineData("armor")]
        [InlineData("clothing")]
        [InlineData("shield")]
        [InlineData("torch")]
        public void EachOtherKindIsStoredAndKeepsOnlyItsFields(string kind)
        {
            var f = new Fixture();
            var record = Record();
            record.Kind = kind; record.Hands = 2; record.Wearable = false; record.Armor = 6; record.Covers.Add("head"); record.Polearm = true;
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(f.Creator(), record)).Result);
            ItemTemplate stored = f.Items.Items["t.sword"];
            Assert.Equal(kind, stored.Kind);
            BsonDocument doc = stored.ToDefinitionDocument();
            Assert.False(doc.Contains("polearm"));
            Assert.Equal(kind == "armor", doc.Contains("armor") && doc.Contains("covers"));
            Assert.Equal(kind == "armor" || kind == "clothing", doc.Contains("wearable"));
            Assert.Equal(kind == "shield" || kind == "torch", doc.Contains("hands"));
        }

        [Theory]
        [InlineData("pouch")]
        [InlineData("knapsack")]
        public void AContainerTemplateNeedsACapacityAboveZero(string kind)
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record(); record.Kind = kind; record.Capacity = 0;
            var reply = f.Api.CreateItemTemplate(Save(token, record));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(("Capacity", "A pouch or knapsack needs a capacity above 0 (units of 0.1 oz)."), (Assert.Single(reply.Errors).Field, Assert.Single(reply.Errors).Message));
            record.Capacity = -5;
            Assert.Equal("Capacity cannot be negative.", f.Api.CreateItemTemplate(Save(token, record)).Errors.First().Message);
            Assert.Empty(f.Items.Items);
            record.Capacity = 800; record.Weight = 40;
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);
            Assert.Equal(800, f.Items.Items["t.sword"].Capacity);
            Assert.Equal(800, f.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = token }).Templates.Single().Capacity);
            Assert.Equal(40, f.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = token }).Templates.Single().Weight);   // the item's own weight
        }

        [Fact]
        public void ACapacityOnATemplateOfAnotherKindIsClearedAndAKnapsackKeepsItsSlots()
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record(); record.Kind = "weapon"; record.Hands = 1; record.Capacity = 800;
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);
            Assert.False(f.Items.Items["t.sword"].ToDefinitionDocument().Contains("capacity"));
            var sack = Record("t.sack"); sack.Kind = "knapsack"; sack.Capacity = 4800; sack.Wearable = true; sack.Slots.Add("back"); sack.Hands = 2;
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, sack)).Result);
            BsonDocument doc = f.Items.Items["t.sack"].ToDefinitionDocument();
            Assert.Equal(new[] { "back" }, doc["slots"].AsBsonArray.Select(v => v.AsString));
            Assert.False(doc.Contains("hands"));
            Assert.Equal(typeof(Knapsack), f.Items.Items["t.sack"].ToItem().GetType());
        }

        [Fact]
        public void ChangingTheKindIsAuditedAsKind()
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record(); record.Kind = "clothing"; record.Wearable = true;
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);
            f.Audit.Rows.Clear();
            record.Kind = "armor";
            Assert.Equal(AdminResult.Ok, f.Api.UpdateItemTemplate(Save(token, record)).Result);
            AuditRecord row = Assert.Single(f.Audit.Rows, r => r.Field == "kind");
            Assert.Equal(("clothing", "armor"), (row.Old.AsString, row.New.AsString));
        }

        // ---------------------------------------------------------------- roles and tokens

        [Fact]
        public void EveryCall_NeedsAGoodToken_AndACreatorOrAdmin()
        {
            var f = new Fixture();
            string player = f.Login("Pete", player: true);
            string admin = f.Login("Ada", admin: true);
            foreach (string token in new[] { "", "nope" })
            {
                Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => f.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = token })).Failure);
                Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => f.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.a" })).Failure);
                Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => f.Api.CreateItemTemplate(Save(token, Record()))).Failure);
                Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => f.Api.UpdateItemTemplate(Save(token, Record()))).Failure);
                Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.a" })).Failure);
            }
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => f.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = player })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => f.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = player, Id = "t.a" })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => f.Api.CreateItemTemplate(Save(player, Record()))).Failure);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => f.Api.UpdateItemTemplate(Save(player, Record()))).Failure);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = player, Id = "t.a" })).Failure);
            Assert.Empty(f.Items.Items);
            Assert.Empty(f.Audit.Rows);
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(admin, Record())).Result);   // an admin may do everything a creator may
        }

        [Fact]
        public void AWriteWhenTheGameThreadIsBusy_IsUnavailable()
        {
            var f = new Fixture();
            string token = f.Creator();
            f.Host.Available = false;
            Assert.Equal(AdminFailure.Unavailable, Assert.Throws<AdminCallException>(() => f.Api.CreateItemTemplate(Save(token, Record()))).Failure);
        }

        // ---------------------------------------------------------------- reads

        [Fact]
        public void List_IsSortedById_AndFiltersByArea_AndTrimsTheFilter()
        {
            var f = new Fixture();
            string token = f.Creator();
            f.Items.Items["u.b"] = Entry("u.b", "u"); f.Items.Items["t.z"] = Entry("t.z", "t"); f.Items.Items["t.a"] = Entry("t.a", "t");
            Assert.Equal(new[] { "t.a", "t.z", "u.b" }, f.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = token }).Templates.Select(t => t.Id));
            Assert.Equal(new[] { "t.a", "t.z" }, f.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = token, Area = " t " }).Templates.Select(t => t.Id));
            Assert.Empty(f.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = token, Area = "nothing" }).Templates);
        }

        [Fact]
        public void List_AndGet_WithoutAStore_AreEmpty_AndWhenTheDatabaseThrows_AreUnavailable()
        {
            var none = new Fixture(withStore: false);
            string t = none.Creator();
            Assert.Empty(none.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = t }).Templates);
            Assert.False(none.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = t, Id = "t.a" }).Found);

            var f = new Fixture();
            string token = f.Creator();
            f.Items.FailReads = true;
            Assert.Equal(AdminFailure.Unavailable, Assert.Throws<AdminCallException>(() => f.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = token })).Failure);
            Assert.Equal(AdminFailure.Unavailable, Assert.Throws<AdminCallException>(() => f.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.a" })).Failure);
            Assert.DoesNotContain(f.Log, l => l.Contains("db down"));
        }

        [Fact]
        public void Get_FoundAndNotFound_AndTheRecordCarriesEveryField()
        {
            var f = new Fixture();
            string token = f.Creator();
            var e = Entry("t.wand", "t", "a wand");
            e.Handles.Add("wand"); e.Adjectives.Add("oak"); e.Plurals.Add("wands"); e.Components = new BsonDocument("charges", 3); e.Version = 7;
            e.Behaviors.Add(new MUD.Core.Behaviors.BehaviorRef("item.take", "m", "Wand", 1, new BsonDocument("spell", "fire")));
            f.Items.Items["t.wand"] = e;
            GetItemTemplateReply reply = f.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = token, Id = " t.wand " });
            Assert.True(reply.Found);
            ItemTemplateRecord r = reply.Template;
            Assert.Equal(("t.wand", "t", "a wand", 7), (r.Id, r.Area, r.Short, r.Version));
            Assert.Equal(new[] { "wand" }, r.Handles); Assert.Equal(new[] { "oak" }, r.Adjectives); Assert.Equal(new[] { "wands" }, r.Plurals);
            Assert.Equal("{\"charges\":3}", r.ComponentsJson);
            Assert.Equal(("item.take", "m", "Wand", 1, "{\"spell\":\"fire\"}"), (r.Behaviors[0].Hook, r.Behaviors[0].Module, r.Behaviors[0].Type, r.Behaviors[0].Priority, r.Behaviors[0].ConfigJson));
            Assert.False(f.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.none" }).Found);
        }

        // ---------------------------------------------------------------- item properties (weight, hands, wearable, slots)

        [Fact]
        public void ItemProperties_CreateStoresThem_GetAndListReturnThem_AndTheCreateRowCarriesThem()
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record();
            record.Kind = "armor"; record.Weight = 350; record.Wearable = true;
            record.Slots.AddRange(new[] { " torso armor ", "arms" });
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);
            ItemTemplate stored = f.Items.Items["t.sword"];
            Assert.Equal((350, 0, true), (stored.Weight, stored.Hands, stored.Wearable));
            Assert.Equal(new[] { "torso armor", "arms" }, stored.Slots);
            ItemTemplateRecord got = f.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" }).Template;
            Assert.Equal((350, 0, true), (got.Weight, got.Hands, got.Wearable));
            Assert.Equal(new[] { "torso armor", "arms" }, got.Slots);
            Assert.Equal(350, f.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = token }).Templates.Single().Weight);
            Assert.Equal(350, Assert.Single(f.Audit.Rows).New.AsBsonDocument["weight"].AsInt32);
        }

        [Fact]
        public void ItemProperties_AnOldClientRecordWithoutThem_StoresDefaults_AndTheWireRecordParsesWithoutThem()
        {
            var f = new Fixture();
            string token = f.Creator();
            // Bytes of a record written before the fields existed: id and area only (field numbers 1 and 2).
            var old = ItemTemplateRecord.Parser.ParseFrom(new byte[] { 0x0A, 0x07, (byte)'t', (byte)'.', (byte)'s', (byte)'w', (byte)'o', (byte)'r', (byte)'d', 0x12, 0x01, (byte)'t' });
            Assert.Equal((0, 0, false), (old.Weight, old.Hands, old.Wearable));
            Assert.Empty(old.Slots);
            old.Short = "a sword"; old.Long = "Sharp.";
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, old)).Result);
            Assert.Equal((0, 0, false), (f.Items.Items["t.sword"].Weight, f.Items.Items["t.sword"].Hands, f.Items.Items["t.sword"].Wearable));
        }

        [Fact]
        public void ItemProperties_UpdateAuditsOneRowPerChangedProperty_OldToNew_AndBumpsTheVersion()
        {
            var f = WithSword(out string token);
            var edit = Record();
            edit.Kind = "armor"; edit.Weight = 40; edit.Wearable = true; edit.Slots.Add("hands armor");
            Assert.Equal(AdminResult.Ok, f.Api.UpdateItemTemplate(Save(token, edit)).Result);
            Assert.Equal(new[] { "weight", "wearable", "slots", "kind", "version" }, f.Audit.Rows.Select(r => r.Field));
            AuditRecord weight = f.Audit.Rows.First(r => r.Field == "weight");
            Assert.True(weight.Old.IsBsonNull);   // a default is not stored, so the old value is absent
            Assert.Equal(40, weight.New.AsInt32);
            f.Audit.Rows.Clear();
            var again = Record();
            again.Kind = "armor"; again.Weight = 41; again.Wearable = true; again.Slots.Add("hands armor");
            Assert.Equal(AdminResult.Ok, f.Api.UpdateItemTemplate(Save(token, again)).Result);
            AuditRecord changed = f.Audit.Rows.First(r => r.Field == "weight");
            Assert.Equal((40, 41), (changed.Old.AsInt32, changed.New.AsInt32));
            Assert.Equal(new[] { "weight", "version" }, f.Audit.Rows.Select(r => r.Field));
        }

        [Fact]
        public void ItemProperties_UpdateWithTheSameValues_IsNoChange()
        {
            var f = WithSword(out string token);
            var edit = Record(); edit.Weight = 5;
            Assert.Equal(AdminResult.Ok, f.Api.UpdateItemTemplate(Save(token, edit)).Result);
            var same = Record(); same.Weight = 5;
            Assert.Equal(AdminResult.NoChange, f.Api.UpdateItemTemplate(Save(token, same)).Result);
        }

        [Fact]
        public void ItemProperties_SlotsOfANonWearableTemplate_AreNotStored()
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record(); record.Slots.Add("feet");
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);
            Assert.Empty(f.Items.Items["t.sword"].Slots);
        }

        [Theory]
        [InlineData(-1, 0, "Weight")]
        [InlineData(32768, 0, "Weight")]
        [InlineData(0, 3, "Hands")]
        [InlineData(0, -1, "Hands")]
        public void ItemProperties_OutOfRangeWeightOrHands_IsInvalid_NamingTheField_AndNothingIsWritten(int weight, int hands, string field)
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record(); record.Weight = weight; record.Hands = hands;
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(token, record));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(field, Assert.Single(reply.Errors).Field);
            Assert.Empty(f.Items.Items);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void ItemProperties_BadSlots_AreInvalid_NamingSlots()
        {
            var f = new Fixture();
            string token = f.Creator();
            foreach (string[] slots in new[] { new[] { "Torso" }, new[] { "torso  armor" }, new[] { "" }, new[] { "a", "a" }, new[] { new string('x', 31) }, Enumerable.Range(0, 9).Select(i => "s" + new string((char)('a' + i), 1)).ToArray() })
            {
                var record = Record(); record.Wearable = true; record.Slots.AddRange(slots);
                ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(token, record));
                Assert.Equal(AdminResult.Invalid, reply.Result);
                Assert.Equal("Slots", Assert.Single(reply.Errors).Field);
            }
            Assert.Empty(f.Items.Items);
        }

        // ---------------------------------------------------------------- armor, covers and wound bands (specs/WOUNDS.md 7.3)

        private static WoundBandRecord BandRecord(string part, int first, int last, string wound)
        {
            return new WoundBandRecord { BodyPart = part, FirstRoll = first, LastRoll = last, WoundType = wound };
        }

        [Fact]
        public void Combat_CreateStoresArmorCoversAndBands_AndGetReturnsThem_AndTheCreateRowCarriesThem()
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record();
            record.Kind = "armor"; record.Wearable = true; record.Armor = 12; record.Covers.AddRange(new[] { " torso ", "left arm" });
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);
            ItemTemplate stored = f.Items.Items["t.sword"];
            Assert.Equal(12, stored.Armor);
            Assert.Equal(new[] { "torso", "left arm" }, stored.Covers);
            ItemTemplateRecord got = f.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" }).Template;
            Assert.Equal(12, got.Armor);
            Assert.Equal(new[] { "torso", "left arm" }, got.Covers);
            BsonDocument created = Assert.Single(f.Audit.Rows).New.AsBsonDocument;
            Assert.Equal(12, created["armor"].AsInt32);
        }

        [Fact]
        public void Combat_ArmorAndCoversOfANonWearableTemplateAreNotStored_ButWoundBandsAre()
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record(); record.Kind = "weapon"; record.Hands = 1; record.Armor = 5; record.Covers.Add("head"); record.WoundBands.Add(BandRecord("any", 30, 100, "gash"));
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);
            ItemTemplate stored = f.Items.Items["t.sword"];
            Assert.Equal(0, stored.Armor);
            Assert.Empty(stored.Covers);
            Assert.Single(stored.WoundBands);
        }

        [Fact]
        public void Combat_AnOldClientRecordWithoutThem_StoresDefaults()
        {
            var f = new Fixture();
            string token = f.Creator();
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, Record())).Result);
            ItemTemplate stored = f.Items.Items["t.sword"];
            Assert.Equal((0, 0, 0), (stored.Armor, stored.Covers.Count, stored.WoundBands.Count));
            BsonDocument doc = stored.ToDefinitionDocument();
            foreach (string name in new[] { "armor", "covers", "woundBands" }) { Assert.False(doc.Contains(name), name); }
        }

        [Fact]
        public void Combat_BadValuesAreInvalid_NamingTheField()
        {
            var f = new Fixture();
            string token = f.Creator();
            var negative = Record(); negative.Armor = -1;
            Assert.Equal("Armor", Assert.Single(f.Api.CreateItemTemplate(Save(token, negative)).Errors).Field);
            foreach (string[] covers in new[] { new[] { "tail" }, new[] { "Torso" }, new[] { "torso", "torso" }, new[] { "" } })
            {
                var record = Record(); record.Wearable = true; record.Covers.AddRange(covers);
                Assert.Equal("Covers", Assert.Single(f.Api.CreateItemTemplate(Save(token, record)).Errors).Field);
            }
            foreach (WoundBandRecord band in new[] { BandRecord("tail", 30, 50, "gash"), BandRecord("any", -1, 50, "gash"), BandRecord("any", 30, 101, "gash"), BandRecord("any", 60, 59, "gash") })
            {
                var record = Record(); record.WoundBands.Add(band);
                Assert.Equal("WoundBands", Assert.Single(f.Api.CreateItemTemplate(Save(token, record)).Errors).Field);
            }
            Assert.Empty(f.Items.Items);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void Combat_UpdateAuditsOneRowPerChangedField()
        {
            var f = WithSword(out string token);
            var edit = Record(); edit.Kind = "armor"; edit.Wearable = true; edit.Armor = 3; edit.Covers.Add("feet");
            Assert.Equal(AdminResult.Ok, f.Api.UpdateItemTemplate(Save(token, edit)).Result);
            Assert.Equal(new[] { "wearable", "armor", "covers", "kind", "version" }, f.Audit.Rows.Select(r => r.Field));
        }

        // ---------------------------------------------------------------- create

        [Fact]
        public void Create_Ok_StoresItAtVersion1_NormalizesText_AndAuditsFirst()
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record(" t.sword ", " t ", "  a sword  ", "Line one.   \r\nLine two.  ");
            record.Version = 99;   // ignored
            record.ComponentsJson = "{\"weight\": 3}";
            // A new entry must be in the catalogue (the editor card): a module behavior that takes no config keys.
            record.Behaviors.Add(new RoomBehavior { Hook = "command.entered", Module = "snack", Type = "Snack", Priority = 2, ConfigJson = "{}" });
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(token, record));
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(("t.sword", "t", "a sword", "Line one.\nLine two.", 1), (reply.Template.Id, reply.Template.Area, reply.Template.Short, reply.Template.Long, reply.Template.Version));
            ItemTemplate stored = f.Items.Items["t.sword"];
            Assert.Equal(1, stored.Version);
            Assert.Equal(3, stored.Components["weight"].AsInt32);
            Assert.Equal(("snack", 2), (Assert.Single(stored.Behaviors).Module, stored.Behaviors[0].Priority));
            AuditRecord row = Assert.Single(f.Audit.Rows);
            Assert.Equal((AdminApi.ItemTemplateEntity, "t.sword", "*create*", true, "Cora"), (row.Entity, row.EntityId, row.Field, row.Applied, row.ActorName));
        }

        [Fact]
        public void Create_NullListsAndNoOptionalParts_Work_AndStoreEmptyLists()
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = new ItemTemplateRecord { Id = "t.rock", Area = "t", Short = "a rock", Long = "Grey." };   // no handles, adjectives, plurals, components, behaviors
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, record)).Result);
            ItemTemplate stored = f.Items.Items["t.rock"];
            Assert.Empty(stored.Handles); Assert.Empty(stored.Adjectives); Assert.Empty(stored.Plurals); Assert.Empty(stored.Behaviors); Assert.Null(stored.Components);
            Assert.Equal(string.Empty, f.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.rock" }).Template.ComponentsJson);
        }

        [Fact]
        public void Create_ARecordWithNoWords_NullEntriesInTheStoredLists_AreRead()
        {
            // A stored document with null lists (older or hand-edited data) is returned as empty lists, never a NullReferenceException.
            var f = new Fixture();
            string token = f.Creator();
            f.Items.Items["t.old"] = new ItemTemplate { Id = "t.old", Area = "t", Short = "s", Long = "l", Handles = null, Adjectives = null, Plurals = null, Behaviors = null };
            ItemTemplateRecord r = f.Api.GetItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.old" }).Template;
            Assert.Empty(r.Handles); Assert.Empty(r.Adjectives); Assert.Empty(r.Plurals); Assert.Empty(r.Behaviors);
            Assert.Single(f.Api.ListItemTemplates(new ListItemTemplatesRequest { Token = token }).Templates);
        }

        [Fact]
        public void Create_Invalid_ListsEveryBrokenField_WritesNothing_AndEchoesNothing()
        {
            var f = new Fixture();
            string token = f.Creator();
            var record = Record("Bad Id", "t", "", "");
            record.Handles.Add("");
            record.Adjectives.Add("a"); record.Adjectives.Add("a");
            record.Plurals.Add(new string('p', 100));
            record.ComponentsJson = "nope";
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(token, record));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(new[] { "Id", "Short", "Long", "Handles", "Adjectives", "Plurals", "ComponentsJson" }, reply.Errors.Select(e => e.Field));
            Assert.DoesNotContain("Bad Id", string.Join("|", reply.Errors.Select(e => e.Message)));
            Assert.Empty(f.Items.Items);
            Assert.Empty(f.Audit.Rows);
            Assert.Equal(AdminResult.Invalid, f.Api.CreateItemTemplate(Save(token, null)).Result);
        }

        [Theory]
        [InlineData("u.sword", "t")]     // the id prefix is not the area
        [InlineData("t.sword", "")]      // no area
        [InlineData("t.sword", "Bad Area")]
        [InlineData("tsword", "t")]      // no dot
        public void Create_BadKeyPrefix_IsInvalidOnId(string id, string area)
        {
            var f = new Fixture();
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(f.Creator(), Record(id, area)));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Contains("Id", reply.Errors.Select(e => e.Field));
            Assert.Empty(f.Items.Items);
        }

        [Fact]
        public void Create_UnknownArea_IsInvalidOnArea_ButWithoutAnAreaStoreNothingIsChecked()
        {
            var f = new Fixture();
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(f.Creator(), Record("nowhere.sword", "nowhere")));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal("Area", Assert.Single(reply.Errors).Field);
            Assert.Empty(f.Items.Items);

            var none = new Fixture(withAreas: false);
            Assert.Equal(AdminResult.Ok, none.Api.CreateItemTemplate(Save(none.Creator(), Record("nowhere.sword", "nowhere"))).Result);

            var down = new Fixture();
            string token = down.Creator();
            down.Areas.FailReads = true;
            Assert.Equal(AdminFailure.Unavailable, Assert.Throws<AdminCallException>(() => down.Api.CreateItemTemplate(Save(token, Record()))).Failure);
        }

        [Fact]
        public void Create_OversizeComponentsAndConfig_AreInvalid()
        {
            var f = new Fixture();
            string token = f.Creator();
            string big = new BsonDocument("blob", new string('x', ItemTemplateRules.MaxComponentBytes)).ToJson();
            var a = Record(); a.ComponentsJson = big;
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(token, a));
            Assert.Equal(("ComponentsJson", AdminResult.Invalid), (Assert.Single(reply.Errors).Field, reply.Result));

            var b = Record();
            b.Behaviors.Add(new RoomBehavior { Hook = "item.take", Module = "m", Type = "T", ConfigJson = new BsonDocument("blob", new string('x', MUD.Core.Behaviors.BehaviorRef.MaxConfigBytes)).ToJson() });
            reply = f.Api.CreateItemTemplate(Save(token, b));
            Assert.Equal("Behaviors", Assert.Single(reply.Errors).Field);
            Assert.Contains("Behavior 1", reply.Errors[0].Message);
            Assert.Empty(f.Items.Items);
        }

        [Fact]
        public void Create_BadBehaviors_AreInvalid_NumberedPerEntry_AndTooManyAreRefused()
        {
            var f = new Fixture();
            string token = f.Creator();
            var r = Record();
            r.Behaviors.Add(new RoomBehavior { Hook = "item.take", Module = "m", Type = "T" });
            r.Behaviors.Add(new RoomBehavior { Hook = "bogus", Module = "m", Type = "T" });
            r.Behaviors.Add(new RoomBehavior { Hook = "item.take", Module = "m", Type = "T", ConfigJson = "{bad" });
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(token, r));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(2, reply.Errors.Count);
            Assert.StartsWith("Behavior 2:", reply.Errors[0].Message);
            Assert.StartsWith("Behavior 3:", reply.Errors[1].Message);
            Assert.DoesNotContain("bogus", reply.Errors[0].Message);

            var many = Record();
            for (int i = 0; i <= ItemTemplateRules.MaxBehaviors; i++) { many.Behaviors.Add(new RoomBehavior { Hook = "item.take", Module = "m", Type = "T" }); }
            Assert.Equal("Behaviors", Assert.Single(f.Api.CreateItemTemplate(Save(token, many)).Errors).Field);
        }

        [Fact]
        public void Create_DuplicateId_AlreadyExists_AlsoWhenSomeoneElseCreatedItInBetween()
        {
            var f = new Fixture();
            string token = f.Creator();
            f.Items.Items["t.sword"] = Entry("t.sword", "t", "mine");
            ItemTemplateEditReply dup = f.Api.CreateItemTemplate(Save(token, Record()));
            Assert.Equal((AdminResult.AlreadyExists, AdminApi.ItemTemplateAlreadyExistsMessage), (dup.Result, dup.Message));
            Assert.Equal("mine", f.Items.Items["t.sword"].Short);
            Assert.Empty(f.Audit.Rows);

            var race = new Fixture();
            string t2 = race.Creator();
            race.Items.RaceOnWrite = true;
            Assert.Equal(AdminResult.AlreadyExists, race.Api.CreateItemTemplate(Save(t2, Record())).Result);
            Assert.False(Assert.Single(race.Audit.Rows).Applied);
        }

        [Fact]
        public void Create_AuditFailed_Refused_Failed_AndAReadFailure()
        {
            var f = new Fixture();
            string token = f.Creator();
            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.CreateItemTemplate(Save(token, Record())).Result);
            Assert.Empty(f.Items.Items);
            f.Audit.FailInsert = false;

            f.Items.FailWrites = true;
            ItemTemplateEditReply failed = f.Api.CreateItemTemplate(Save(token, Record()));
            Assert.Equal((AdminResult.Failed, AdminApi.ItemTemplateWriteFailedMessage), (failed.Result, failed.Message));
            Assert.False(Assert.Single(f.Audit.Rows).Applied);
            Assert.DoesNotContain(f.Log, l => l.Contains("db down"));
            f.Items.FailWrites = false;

            f.Items.FailReads = true;
            Assert.Equal(AdminResult.Failed, f.Api.CreateItemTemplate(Save(token, Record())).Result);

            var none = new Fixture(withStore: false);
            ItemTemplateEditReply refused = none.Api.CreateItemTemplate(Save(none.Creator(), Record()));
            Assert.Equal((AdminResult.Refused, AdminApi.ItemTemplateUnavailableMessage), (refused.Result, refused.Message));
        }

        // ---------------------------------------------------------------- update

        private static Fixture WithSword(out string token)
        {
            var f = new Fixture();
            token = f.Creator();
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(token, Record())).Result);
            f.Audit.Rows.Clear();
            return f;
        }

        [Fact]
        public void Update_ChangedFields_BumpTheVersionByOne_AndAuditOneRowPerChangedField()
        {
            var f = WithSword(out string token);
            var edit = Record(shortText: "a fine sword");
            edit.Handles.Add("blade");
            edit.ComponentsJson = "{\"weight\":2}";
            ItemTemplateEditReply reply = f.Api.UpdateItemTemplate(Save(token, edit));
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(2, reply.Template.Version);
            Assert.Equal(2, f.Items.Items["t.sword"].Version);
            Assert.Equal(new[] { "short", "handles", "components", "version" }, f.Audit.Rows.Select(r => r.Field));
            Assert.All(f.Audit.Rows, r => Assert.True(r.Applied));
            Assert.Equal(AdminResult.Ok, f.Api.UpdateItemTemplate(Save(token, Record(shortText: "a finer sword"))).Result);
            Assert.Equal(3, f.Items.Items["t.sword"].Version);   // the second edit also dropped the handle and the components
        }

        [Fact]
        public void Update_TheAreaAndIdCannotChange_TheStoredAreaWinsNothing_InvalidWhenTheyDisagree()
        {
            var f = WithSword(out string token);
            // Area u with id prefix t is a bad key prefix: the id is the key and never changes.
            ItemTemplateEditReply reply = f.Api.UpdateItemTemplate(Save(token, Record("t.sword", "u")));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal("t", f.Items.Items["t.sword"].Area);
        }

        [Fact]
        public void Update_NoChange_NotFound_Invalid_AuditFailed_Failed_Race_Refused()
        {
            var f = WithSword(out string token);
            ItemTemplateEditReply same = f.Api.UpdateItemTemplate(Save(token, Record()));
            Assert.Equal((AdminResult.NoChange, AdminApi.ItemTemplateNothingChangedMessage), (same.Result, same.Message));
            Assert.Equal(1, same.Template.Version);
            Assert.Empty(f.Audit.Rows);

            Assert.Equal(AdminResult.NotFound, f.Api.UpdateItemTemplate(Save(token, Record("t.nothing"))).Result);
            Assert.Equal(AdminResult.Invalid, f.Api.UpdateItemTemplate(Save(token, Record(shortText: ""))).Result);

            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.UpdateItemTemplate(Save(token, Record(shortText: "x"))).Result);
            f.Audit.FailInsert = false;
            Assert.Equal(1, f.Items.Items["t.sword"].Version);

            f.Items.FailWrites = true;
            Assert.Equal(AdminResult.Failed, f.Api.UpdateItemTemplate(Save(token, Record(shortText: "x"))).Result);
            f.Items.FailWrites = false;
            Assert.Equal(1, f.Items.Items["t.sword"].Version);

            f.Items.FailReads = true;
            Assert.Equal(AdminResult.Failed, f.Api.UpdateItemTemplate(Save(token, Record(shortText: "x"))).Result);
            f.Items.FailReads = false;

            f.Items.RaceOnWrite = true;
            Assert.Equal(AdminResult.NotFound, f.Api.UpdateItemTemplate(Save(token, Record(shortText: "x"))).Result);

            var none = new Fixture(withStore: false);
            Assert.Equal(AdminResult.Refused, none.Api.UpdateItemTemplate(Save(none.Creator(), Record())).Result);
        }

        // ---------------------------------------------------------------- delete

        [Fact]
        public void Delete_Ok_AuditsTheOldDocument_NotFound_AuditFailed_Failed_Race_Refused()
        {
            var f = WithSword(out string token);
            Assert.Equal(AdminResult.NotFound, f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.none" }).Result);
            Assert.Equal(AdminResult.NotFound, f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = " " }).Result);

            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" }).Result);
            f.Audit.FailInsert = false;
            f.Items.FailWrites = true;
            Assert.Equal(AdminResult.Failed, f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" }).Result);
            f.Items.FailWrites = false;
            f.Items.FailReads = true;
            Assert.Equal(AdminResult.Failed, f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" }).Result);
            f.Items.FailReads = false;
            f.Items.RaceOnWrite = true;
            Assert.Equal(AdminResult.NotFound, f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" }).Result);
            f.Items.RaceOnWrite = false;
            Assert.Single(f.Items.Items);
            f.Audit.Rows.Clear();

            Assert.Equal(AdminResult.Ok, f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = " t.sword " }).Result);
            Assert.Empty(f.Items.Items);
            AuditRecord row = Assert.Single(f.Audit.Rows);
            Assert.Equal((AdminApi.ItemTemplateEntity, "t.sword", "*delete*", true), (row.Entity, row.EntityId, row.Field, row.Applied));

            var none = new Fixture(withStore: false);
            Assert.Equal(AdminResult.Refused, none.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = none.Creator(), Id = "t.sword" }).Result);
        }

        // ---------------------------------------------------------------- references: delete protection and the stale report

        private static BsonDocument RoomWithReward(string key, string entryId, string templateId, BsonValue version)
        {
            var reward = new BsonDocument { { "ShortDescription", "a sword" } };
            if (templateId != null) { reward["templateId"] = templateId; }
            if (version != null) { reward["templateVersion"] = version; }
            return new BsonDocument { { "_id", key }, { "search", new BsonDocument("entries", new BsonArray { new BsonDocument { { "id", entryId }, { "reward", reward } } }) } };
        }

        [Fact]
        public void Delete_IsRefusedWhileARewardCarriesTheTemplateId_NamingTheCount_AndChangesNothing()
        {
            var f = WithSword(out string token);
            f.Rooms.RewardDocuments.Add(RoomWithReward("t.a", "s1", "t.sword", 1));
            f.Rooms.RewardDocuments.Add(RoomWithReward("t.b", "s1", "t.sword", 1));
            f.Rooms.RewardDocuments.Add(RoomWithReward("t.c", "s1", "t.other", 1));

            var reply = f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" });

            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(AdminApi.ItemTemplateReferencedMessage(2), reply.Message);
            Assert.Contains("2 search rewards", reply.Message);
            Assert.Single(f.Items.Items);
            Assert.Empty(f.Audit.Rows);   // refused before anything is audited or written
        }

        [Fact]
        public void Delete_SaysSingularForOne_AndProceedsOnceNoRewardCarriesTheId()
        {
            var f = WithSword(out string token);
            f.Rooms.RewardDocuments.Add(RoomWithReward("t.a", "s1", "t.sword", 1));
            Assert.Contains("1 search reward.", f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" }).Message);

            f.Rooms.RewardDocuments.Clear();
            Assert.Equal(AdminResult.Ok, f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" }).Result);
            Assert.Empty(f.Items.Items);
        }

        [Fact]
        public void Delete_WhenTheRoomsCannotBeRead_IsFailedAndKeepsTheTemplate()
        {
            var f = WithSword(out string token);
            f.Rooms.FailRewardScan = true;
            Assert.Equal(AdminResult.Failed, f.Api.DeleteItemTemplate(new ItemTemplateIdRequest { Token = token, Id = "t.sword" }).Result);
            Assert.Single(f.Items.Items);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void References_ListCopiesInRoomOrder_AndMarkTheOnesBehindTheCurrentVersionStale()
        {
            var f = WithSword(out string token);
            var edit = Record(shortText: "a fine sword");
            Assert.Equal(AdminResult.Ok, f.Api.UpdateItemTemplate(Save(token, edit)).Result);          // version 2
            Assert.Equal(2, f.Items.Items["t.sword"].Version);
            f.Rooms.RewardDocuments.Add(RoomWithReward("t.b", "s2", "t.sword", 2));
            f.Rooms.RewardDocuments.Add(RoomWithReward("t.a", "s1", "t.sword", 1));
            f.Rooms.RewardDocuments.Add(RoomWithReward("t.c", "s1", "t.sword", null));                          // no version stored: counts as 0, stale
            f.Rooms.RewardDocuments.Add(RoomWithReward("t.d", "s1", null, 1));                                   // a plain reward: not a copy
            f.Rooms.RewardDocuments.Add(RoomWithReward("t.e", "s1", "t.other", 1));

            var reply = f.Api.ListItemTemplateReferences(new ItemTemplateIdRequest { Token = token, Id = " t.sword " });

            Assert.Equal(2, reply.CurrentVersion);
            Assert.Equal(new[] { "t.a", "t.b", "t.c" }, reply.References.Select(r => r.RoomKey));
            Assert.Equal(new[] { true, false, true }, reply.References.Select(r => r.Stale));
            Assert.Equal(new[] { 1, 2, 0 }, reply.References.Select(r => r.TemplateVersion));
            Assert.Equal(new[] { "s1", "s2", "s1" }, reply.References.Select(r => r.EntryId));
        }

        [Fact]
        public void References_AreEmptyForAnUnknownTemplate_BlankId_OrNoStore_AndNeedACreator()
        {
            var f = WithSword(out string token);
            f.Rooms.RewardDocuments.Add(RoomWithReward("t.a", "s1", "t.gone", 1));
            Assert.Empty(f.Api.ListItemTemplateReferences(new ItemTemplateIdRequest { Token = token, Id = "t.gone" }).References);
            Assert.Equal(0, f.Api.ListItemTemplateReferences(new ItemTemplateIdRequest { Token = token, Id = " " }).CurrentVersion);
            var none = new Fixture(withStore: false);
            Assert.Empty(none.Api.ListItemTemplateReferences(new ItemTemplateIdRequest { Token = none.Creator(), Id = "t.sword" }).References);

            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => f.Api.ListItemTemplateReferences(new ItemTemplateIdRequest { Token = "nope", Id = "t.sword" })).Failure);
            string player = f.Login("Pete", player: true);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => f.Api.ListItemTemplateReferences(new ItemTemplateIdRequest { Token = player, Id = "t.sword" })).Failure);
        }

        [Fact]
        public void References_WhenTheRoomsOrTheLibraryCannotBeRead_IsUnavailable()
        {
            var f = WithSword(out string token);
            f.Rooms.FailRewardScan = true;
            Assert.Equal(AdminFailure.Unavailable, Assert.Throws<AdminCallException>(() => f.Api.ListItemTemplateReferences(new ItemTemplateIdRequest { Token = token, Id = "t.sword" })).Failure);
            f.Rooms.FailRewardScan = false;
            f.Items.FailReads = true;
            Assert.Equal(AdminFailure.Unavailable, Assert.Throws<AdminCallException>(() => f.Api.ListItemTemplateReferences(new ItemTemplateIdRequest { Token = token, Id = "t.sword" })).Failure);
        }

        [Fact]
        public void TheScan_ToleratesMissingAndWronglyTypedFields_AndCanListEveryTemplate()
        {
            var rooms = new List<BsonDocument>
            {
                new BsonDocument("_id", "t.none"),
                new BsonDocument { { "_id", "t.s1" }, { "search", "x" } },
                new BsonDocument { { "_id", "t.s2" }, { "search", new BsonDocument("entries", "x") } },
                new BsonDocument { { "_id", "t.s3" }, { "search", new BsonDocument("entries", new BsonArray { 1, new BsonDocument("id", "a"), new BsonDocument { { "id", "b" }, { "reward", "x" } }, new BsonDocument { { "id", "c" }, { "reward", new BsonDocument("templateId", 5) } } }) } },
                RoomWithReward("t.ok", "k", "t.sword", 3),
                RoomWithReward("t.odd", "k", "t.axe", "three"),
            };
            Assert.Empty(ItemTemplateReferences.Scan(null, "t.sword"));
            var one = Assert.Single(ItemTemplateReferences.Scan(rooms, "t.sword"));
            Assert.Equal(("t.ok", "k", 3), (one.RoomKey, one.EntryId, one.TemplateVersion));
            var all = ItemTemplateReferences.Scan(rooms, null);
            Assert.Equal(new[] { "t.odd", "t.ok" }, all.Select(r => r.RoomKey));
            Assert.Equal(0, all[0].TemplateVersion);   // a non-numeric version counts as 0
        }
    }

    // The copy of a template into an item (clone command and importer share it).
    public class ItemTemplateToItemTests
    {
        [Fact]
        public void ToItem_CopiesEveryFieldIntoANewIndependentItem()
        {
            var template = new ItemTemplate
            {
                Id = "t.lamp", Area = "t", Short = "a lamp", Long = "A brass lamp.", Handles = { "lamp" }, Adjectives = { "brass" }, Plurals = { "lamps" }, Version = 3,
                Components = new BsonDocument("desert", new BsonDocument("fuel", new BsonDocument("amount", 5))),
                Behaviors = { new MUD.Core.Behaviors.BehaviorRef("item.take", "desert", "Lamp", 2, new BsonDocument("k", "v")) },
            };

            var a = (template).ToItem();
            var b = (template).ToItem();

            Assert.Equal(("a lamp", "A brass lamp."), (a.ShortDescription, a.LongDescription));
            Assert.Equal(new[] { "lamp" }, a.Handles);
            Assert.Equal(new[] { "brass" }, a.Adjectives);
            Assert.Equal(new[] { "lamps" }, a.Plurals);
            Assert.Equal(5, a.Components["desert"]["fuel"]["amount"].AsInt32);
            var behavior = Assert.Single(a.Behaviors);
            Assert.Equal(("item.take", "desert", "Lamp", 2, "v"), (behavior.Hook, behavior.Module, behavior.Type, behavior.Priority, behavior.Config["k"].AsString));
            Assert.NotEqual(a.Id, b.Id);
            Assert.Null(a.TemplateId);

            // Changing the copy leaves the template (and the other copy) alone.
            a.Handles.Add("torch"); a.Components["desert"]["fuel"]["amount"] = 1; a.Behaviors[0].Config["k"] = "changed";
            Assert.Equal(new[] { "lamp" }, template.Handles);
            Assert.Equal(5, template.Components["desert"]["fuel"]["amount"].AsInt32);
            Assert.Equal("v", template.Behaviors[0].Config["k"].AsString);
            Assert.Equal(5, b.Components["desert"]["fuel"]["amount"].AsInt32);
        }

        [Fact]
        public void ToItem_WithNoOptionalPartsGivesEmptyListsAndNoComponents()
        {
            var item = (new ItemTemplate { Id = "t.x", Short = "x", Long = "y", Handles = null, Adjectives = null, Plurals = null, Behaviors = null }).ToItem();
            Assert.Empty(item.Handles); Assert.Empty(item.Adjectives); Assert.Empty(item.Plurals); Assert.Empty(item.Behaviors); Assert.Empty(item.Components);
        }

        [Fact]
        public void Components_SkipWhatDoesNotFitTheModuleNameShape()
        {
            var template = new ItemTemplate
            {
                Id = "t.x",
                Components = new BsonDocument
                {
                    { "weight", 3 },                                                   // not an object
                    { "bad.module", new BsonDocument("n", new BsonDocument("a", 1)) },  // module name with a dot
                    { "m", new BsonDocument { { "plain", 1 }, { "bad.name", new BsonDocument("a", 1) }, { "ok", new BsonDocument("a", 2) } } },
                    { "empty", new BsonDocument("plain", 1) },                          // nothing usable inside: no entry
                },
            };
            var parts = template.ComponentsForItem();
            var module = Assert.Single(parts);
            Assert.Equal("m", module.Key);
            Assert.Equal(new[] { "ok" }, module.Value.Keys);
        }
    }
}
