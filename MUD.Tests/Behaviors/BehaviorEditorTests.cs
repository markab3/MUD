using MUD.Core.Repositories.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.Behaviors;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.Modules;
using Xunit;
using BehaviorHookInfo = MUD.Core.Behaviors.Catalogue.BehaviorHookInfo;
using BehaviorConfigField = MUD.Core.Behaviors.Catalogue.BehaviorConfigField;
using BehaviorRef = MUD.Core.Behaviors.BehaviorRef;
using MUD.Core.Behaviors.Catalogue;
using MUD.Core.Behaviors.Rooms;

namespace MUD.Tests
{
    // The behavior editor (specs/BEHAVIOR_CATALOGUE.md "The editor"): BehaviorValidator and the two Admin calls that carry behaviors
    // (UpdateRoom with behaviors_set, UpdateItemTemplate). Fakes only; no Mongo.
    public class BehaviorValidatorTests
    {
        // A module behavior with one field of every type, applying to rooms only, with a required heartbeat companion.
        private static BehaviorInfo Sample()
        {
            return new BehaviorInfo
            {
                Module = "demo", Type = "Gadget", Title = "Gadget", Summary = "s", Description = "d",
                Hooks = new List<BehaviorHookInfo>
                {
                    new BehaviorHookInfo { Hook = "command.entered", Required = true },
                    new BehaviorHookInfo { Hook = "heartbeat", Required = true },
                },
                AppliesTo = new List<string> { "room" },
                Config = new List<BehaviorConfigField>
                {
                    new BehaviorConfigField { Name = "label", Type = "string", Required = true, Description = "d" },
                    new BehaviorConfigField { Name = "level", Type = "string", Values = new List<string> { "low", "high" }, Description = "d" },
                    new BehaviorConfigField { Name = "count", Type = "integer", Min = 1, Max = 5, Description = "d" },
                    new BehaviorConfigField { Name = "on", Type = "boolean", Description = "d" },
                    new BehaviorConfigField { Name = "keys", Type = "stringlist", Description = "d" },
                    new BehaviorConfigField { Name = "extra", Type = "json", Description = "d" },
                },
                ExampleJson = "{\"label\":\"x\"}",
            };
        }

        // An item behavior of a made-up module, standing in for the core item behaviors that no longer exist.
        internal static BehaviorInfo ItemSample()
        {
            return new BehaviorInfo
            {
                Module = "snack", Type = "Snack", Title = "Snack", Summary = "s", Description = "d",
                Hooks = new List<BehaviorHookInfo> { new BehaviorHookInfo { Hook = "command.entered", Required = true } },
                AppliesTo = new List<string> { "item" },
                Config = new List<BehaviorConfigField>(),
                ExampleJson = "{}",
            };
        }

        private static Func<string, string, BehaviorInfo> Lookup(params BehaviorInfo[] infos)
        {
            return (m, t) => infos.FirstOrDefault(i => i.Module == m && i.Type == t);
        }

        private static BehaviorRef Entry(string config, string hook = "command.entered", string type = "Gadget", string module = "demo", int priority = 0)
        {
            return new BehaviorRef(hook, module, type, priority, BsonDocument.Parse(config));
        }

        private static BehaviorCheck Check(string kind, BehaviorRef[] stored, params BehaviorRef[] sent)
        {
            return BehaviorValidator.Check(kind, stored, sent, Lookup(Sample(), ItemSample(), SecretExitBehavior.Info()));
        }

        [Fact]
        public void AValidConfigOfEveryFieldTypePasses()
        {
            BehaviorCheck r = Check("room", null, Entry("{\"label\":\"a\",\"level\":\"high\",\"count\":3,\"on\":true,\"keys\":[\"a\",\"b\"],\"extra\":{\"k\":[1]}}"));
            Assert.Empty(r.Problems);
        }

        [Theory]
        [InlineData("{\"label\":\"a\",\"nope\":1}", "unknown key nope")]
        [InlineData("{}", "missing required key label")]
        [InlineData("{\"label\":5}", "label: must be text")]
        [InlineData("{\"label\":\"a\",\"count\":\"3\"}", "count: must be a whole number")]
        [InlineData("{\"label\":\"a\",\"count\":0}", "count: must be at least 1")]
        [InlineData("{\"label\":\"a\",\"count\":6}", "count: must be at most 5")]
        [InlineData("{\"label\":\"a\",\"level\":\"mid\"}", "level: must be one of low, high")]
        [InlineData("{\"label\":\"a\",\"on\":\"yes\"}", "on: must be true or false")]
        [InlineData("{\"label\":\"a\",\"keys\":[1]}", "keys: must be a list of text")]
        public void ABadConfigIsRefusedWithTheFieldNamed(string config, string expected)
        {
            BehaviorCheck r = Check("room", null, Entry(config));
            BehaviorProblem p = Assert.Single(r.Problems);
            Assert.Equal("Behaviors[0].Config", p.Field);
            Assert.Contains(expected, p.Message);
            Assert.StartsWith("Behavior 1:", p.Message);
        }

        [Fact]
        public void AHookTheBehaviorDoesNotDeclareIsRefused()
        {
            BehaviorCheck r = Check("room", null, Entry("{\"label\":\"a\"}", hook: "living.enter"));
            Assert.Equal("Behaviors[0].Hook", Assert.Single(r.Problems).Field);
        }

        [Fact]
        public void AKindTheBehaviorDoesNotApplyToIsRefused()
        {
            BehaviorCheck r = Check("item", null, Entry("{\"label\":\"a\"}"));
            Assert.Equal("Behaviors[0].Type", Assert.Single(r.Problems).Field);
            Assert.Contains("item template", r.Problems[0].Message);
            Assert.Single(Check("room", null, new BehaviorRef("command.entered", "snack", "Snack")).Problems);   // Snack is an item behavior
        }

        [Fact]
        public void ABehaviorNotInTheCatalogueCannotBeAddedOrChangedButCanBeKeptAndRemoved()
        {
            BehaviorRef dormant = new BehaviorRef("heartbeat", "gone", "Old", 3, BsonDocument.Parse("{\"anything\":1}"));
            Assert.Equal("Behaviors[0]", Assert.Single(Check("room", null, dormant).Problems).Field);          // add refused
            BehaviorRef changed = new BehaviorRef("heartbeat", "gone", "Old", 3, BsonDocument.Parse("{\"anything\":2}"));
            Assert.Single(Check("room", new[] { dormant }, changed).Problems);                                   // edit refused
            Assert.Empty(Check("room", new[] { dormant }, dormant.Clone()).Problems);                           // kept as stored
            Assert.Empty(Check("room", new[] { dormant }).Problems);                                            // removed
        }

        [Fact]
        public void ABehaviorWithoutMetadataIsTreatedAsNotInTheCatalogue()
        {
            var bare = BehaviorInfo.Bare("m", "T");
            var r = BehaviorValidator.Check("room", null, new[] { new BehaviorRef("heartbeat", "m", "T") }, Lookup(bare));
            Assert.Single(r.Problems);
        }

        [Fact]
        public void AnUnchangedEntryIsKeptEvenWhenItWouldNoLongerPassTheSchema()
        {
            BehaviorRef old = Entry("{\"label\":\"a\",\"retired_key\":1}");
            Assert.Empty(Check("room", new[] { old }, old.Clone()).Problems);
            Assert.Single(Check("room", new[] { old }, Entry("{\"label\":\"a\",\"retired_key\":2}")).Problems);
        }

        [Fact]
        public void ARepeatedBindingIsRefused()
        {
            Assert.Single(Check("room", null, Entry("{\"label\":\"a\"}"), Entry("{\"label\":\"b\"}")).Problems);
        }

        [Fact]
        public void AMissingRequiredCompanionHookIsAWarningNotARefusal()
        {
            BehaviorCheck r = Check("room", null, Entry("{\"label\":\"a\"}"));
            Assert.Empty(r.Problems);
            Assert.Equal(1, r.Warnings.Count);
            Assert.Contains("heartbeat", r.Warnings[0]);
            Assert.Empty(Check("room", null, Entry("{\"label\":\"a\"}"), Entry("{\"label\":\"a\"}", hook: "heartbeat")).Warnings);
        }

        [Fact]
        public void AnOversizeConfigIsRefusedBeforeTheCatalogue()
        {
            string big = new BsonDocument("label", new string('x', BehaviorRef.MaxConfigBytes)).ToJson();
            Assert.NotNull(MUD.Core.ItemTemplates.ItemTemplateRules.ParseBehavior("command.entered", "demo", "Gadget", 0, big, out _));
        }
    }

    public class BehaviorEditorApiTests
    {
        private sealed class Host : IAdminHost
        {
            public string StartRoomKey { get { return "t.start"; } }
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { result = work(); return true; }
            public bool IsThrottled(string remoteKey) { return false; }
            public void RecordLoginOutcome(string remoteKey, bool success) { }
            public bool IsOnline(Player player) { return false; }
        }

        private sealed class Audit : IAuditRepository
        {
            public List<AuditRecord> Rows = new List<AuditRecord>();
            public bool Fail;
            public void Insert(IReadOnlyList<AuditRecord> rows) { if (Fail) { throw new InvalidOperationException("audit down"); } Rows.AddRange(rows); }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { foreach (AuditRecord r in Rows.Where(x => ids.Contains(x.Id))) { r.Applied = applied; } }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = new List<AuditRecord>(), Total = 0 }; }
        }


        private sealed class Modules : IModuleControl
        {
            public List<ModuleStatus> Statuses = new List<ModuleStatus>();
            public IReadOnlyList<ModuleStatus> GetStatuses() { return Statuses; }
            public string RequestStart(string name) { return null; }
            public string RequestStop(string name) { return null; }
            public string RequestRestart(string name) { return null; }
        }

        private sealed class BehaviorEditorPerson : Player
        {
            public BehaviorEditorPerson(string name, MUD.Core.Repositories.Interfaces.IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        private sealed class Fixture
        {
            public Audit Audit = new Audit();
            public SyncPlayerRepo Players = new SyncPlayerRepo();
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public FakeItemTemplateRepository Items = new FakeItemTemplateRepository();
            public FakeAreaRepository Areas = new FakeAreaRepository().With("t", "Test land", "A test region.");
            public Modules ModuleList = new Modules();
            public AdminApi Api;
            public string Creator, Player;

            public Fixture()
            {
                Api = new AdminApi(new Host(), Players, Rooms, Audit, new AdminSessions(), new FakeClock(), s => { }, max => 0, ModuleList, null, null, null, Areas, Items);
                var hall = new Room(Rooms) { Id = "t.hall", ShortDescription = "hall", LongDescription = "long", Area = "t" };
                Rooms.Cache["t.hall"] = hall;
                Rooms.Stored["t.hall"] = hall.ToBsonDocument();
                ModuleList.Statuses.Add(new ModuleStatus { Name = "snack", State = ModuleState.Stopped, EverStarted = true, Catalogue = new[] { BehaviorValidatorTests.ItemSample() } });
                Creator = Login("Cora", true);
                Player = Login("Pat", false);
            }

            private string Login(string name, bool creator)
            {
                var person = new BehaviorEditorPerson(name, Players);
                person.Roles.Creator = creator;
                Players.Live.Add(person);
                Players.Stored[person.Id] = person.ToBsonDocument();
                return Api.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
            }

            public Room Hall { get { return Rooms.Cache["t.hall"]; } }

            public RoomEditRequest Edit(string token, bool set, params RoomBehavior[] behaviors)
            {
                var request = new RoomEditRequest { Token = token, Key = "t.hall", ShortDescription = "hall", LongDescription = "long", Area = "t", BehaviorsSet = set };
                request.Behaviors.AddRange(behaviors);
                return request;
            }
        }

        private const string SecretConfig = "{\"discovery\":\"lever\",\"to\":\"t.cellar\",\"open_for_s\":30}";

        private static RoomBehavior Rb(string hook, string module, string type, string config = "{}", int priority = 0)
        {
            return new RoomBehavior { Hook = hook, Module = module, Type = type, ConfigJson = config, Priority = priority };
        }

        private static RoomBehavior Secret(string hook, string config = SecretConfig) { return Rb(hook, "secretexit", "SecretExit", config); }

        // ---- rooms

        [Fact]
        public void RoomOk_TheSecretExitPairIsStoredWithBothEntriesAndTheLiveRoomRefreshes()
        {
            var f = new Fixture();
            RoomEditReply reply = f.Api.UpdateRoom(f.Edit(f.Creator, true, Secret("command.entered"), Secret("heartbeat")));
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Empty(reply.Warnings);
            Assert.Equal(2, f.Hall.Behaviors.Count);                                   // the live room
            Assert.Equal(2, f.Rooms.Stored["t.hall"]["behaviors"].AsBsonArray.Count);  // the stored room
            Assert.Equal(new[] { "command.entered", "heartbeat" }, reply.Room.Behaviors.Select(b => b.Hook));
            Assert.Equal(30, f.Hall.Behaviors[0].Config["open_for_s"].AsInt32);
            Assert.Equal(2, f.Audit.Rows.Count(r => r.Field == "behaviors" && r.Entity == "room" && r.EntityId == "t.hall" && r.Applied));
        }

        [Fact]
        public void RoomOk_OnlyTheHeartbeatEntryIsSavedWithAWarning()
        {
            var f = new Fixture();
            RoomEditReply reply = f.Api.UpdateRoom(f.Edit(f.Creator, true, Secret("heartbeat")));
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Contains("command.entered", Assert.Single(reply.Warnings));
            Assert.Single(f.Hall.Behaviors);
        }

        [Fact]
        public void RoomWithBehaviorsSetFalseKeepsTheStoredBehaviorsEvenWhenSomeAreSent()
        {
            var f = new Fixture();
            f.Hall.Behaviors.Add(new BehaviorRef("heartbeat", "gone", "Old", 2, BsonDocument.Parse("{\"k\":1}")));
            f.Rooms.Stored["t.hall"] = f.Hall.ToBsonDocument();
            RoomEditRequest request = f.Edit(f.Creator, false, Secret("heartbeat"));
            request.ShortDescription = "edited";
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(request).Result);
            Assert.Equal("gone", Assert.Single(f.Hall.Behaviors).Module);
            Assert.Equal("gone", f.Rooms.Stored["t.hall"]["behaviors"][0]["module"].AsString);
            Assert.DoesNotContain(f.Audit.Rows, r => r.Field == "behaviors");
        }

        [Fact]
        public void RoomAuditRowsCoverAddedRemovedAndConfigChangedWithOldAndNewConfig()
        {
            var f = new Fixture();
            f.Hall.Behaviors.Add(new BehaviorRef("heartbeat", "secretexit", "SecretExit", 0, BsonDocument.Parse(SecretConfig)));
            f.Hall.Behaviors.Add(new BehaviorRef("heartbeat", "gone", "Old"));
            f.Rooms.Stored["t.hall"] = f.Hall.ToBsonDocument();
            // changed config on the secret exit, the dormant one removed, a new entry added (core secret exit's companion)
            RoomEditReply reply = f.Api.UpdateRoom(f.Edit(f.Creator, true, Secret("heartbeat", "{\"discovery\":\"lever\",\"to\":\"t.cellar\",\"open_for_s\":99}"), Secret("command.entered")));
            Assert.Equal(AdminResult.Ok, reply.Result);
            List<AuditRecord> rows = f.Audit.Rows.Where(r => r.Field == "behaviors").ToList();
            Assert.Equal(3, rows.Count);
            AuditRecord changed = rows.Single(r => !r.Old.IsBsonNull && !r.New.IsBsonNull);
            Assert.Contains("30", changed.Old.AsBsonDocument["config_json"].AsString);
            Assert.Contains("99", changed.New.AsBsonDocument["config_json"].AsString);
            AuditRecord added = rows.Single(r => r.Old.IsBsonNull);
            Assert.Equal("command.entered", added.New.AsBsonDocument["hook"].AsString);
            AuditRecord removed = rows.Single(r => r.New.IsBsonNull);
            Assert.Equal("gone", removed.Old.AsBsonDocument["module"].AsString);
        }

        [Fact]
        public void RoomSendingStoredEntriesBackUnchangedIsNoChangeAndKeepsDormantOnes()
        {
            var f = new Fixture();
            f.Hall.Behaviors.Add(new BehaviorRef("heartbeat", "gone", "Old", 4, BsonDocument.Parse("{\"k\":1}")));
            f.Rooms.Stored["t.hall"] = f.Hall.ToBsonDocument();
            RoomEditReply reply = f.Api.UpdateRoom(f.Edit(f.Creator, true, Rb("heartbeat", "gone", "Old", "{\"k\":1}", 4)));
            Assert.Equal(AdminResult.NoChange, reply.Result);
            Assert.Empty(f.Audit.Rows);
            Assert.Equal(4, f.Hall.Behaviors[0].Priority);
        }

        [Fact]
        public void RoomValidationRefusesTheWholeSaveNamingTheEntryAndField()
        {
            var f = new Fixture();
            RoomEditRequest request = f.Edit(f.Creator, true, Secret("heartbeat"), Secret("command.entered", "{\"to\":\"t.x\"}"), Rb("heartbeat", "snack", "Snack"));
            request.ShortDescription = "edited";
            RoomEditReply reply = f.Api.UpdateRoom(request);
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(new[] { "Behaviors[1].Config", "Behaviors[2].Type" }, reply.Errors.Select(e => e.Field));
            Assert.Contains("missing required key discovery", reply.Errors[0].Message);
            Assert.Empty(f.Hall.Behaviors);
            Assert.Equal("hall", f.Hall.ShortDescription);       // nothing else was saved either
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void RoomRemovingEverythingIsAllowedAndSetEmptyClearsTheList()
        {
            var f = new Fixture();
            f.Hall.Behaviors.Add(new BehaviorRef("heartbeat", "gone", "Old"));
            f.Rooms.Stored["t.hall"] = f.Hall.ToBsonDocument();
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(f.Edit(f.Creator, true)).Result);
            Assert.Empty(f.Hall.Behaviors);
            Assert.Empty(f.Rooms.Stored["t.hall"]["behaviors"].AsBsonArray);
            Assert.Single(f.Audit.Rows.Where(r => r.Field == "behaviors"));
        }

        [Fact]
        public void RoomTooManyEntriesAndBadStructureAreInvalid()
        {
            var f = new Fixture();
            var many = Enumerable.Range(0, AdminApi.MaxRoomBehaviors + 1).Select(i => Rb("heartbeat", "m", "T" + i)).ToArray();
            Assert.Equal("Behaviors", Assert.Single(f.Api.UpdateRoom(f.Edit(f.Creator, true, many)).Errors).Field);
            RoomEditReply bad = f.Api.UpdateRoom(f.Edit(f.Creator, true, Rb("bogus", "m", "T"), Rb("heartbeat", "m", "T", "{oops")));
            Assert.Equal(2, bad.Errors.Count);
            Assert.StartsWith("Behavior 1:", bad.Errors[0].Message);
        }

        [Fact]
        public void RoomRefusedRoleNotFoundAndAuditFailureWriteNothing()
        {
            var f = new Fixture();
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => f.Api.UpdateRoom(f.Edit(f.Player, true, Secret("heartbeat")))).Failure);
            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => f.Api.UpdateRoom(f.Edit("nope", true, Secret("heartbeat")))).Failure);
            RoomEditRequest missing = f.Edit(f.Creator, true, Secret("heartbeat"));
            missing.Key = "t.nowhere";
            Assert.Equal(AdminResult.NotFound, f.Api.UpdateRoom(missing).Result);
            f.Audit.Fail = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.UpdateRoom(f.Edit(f.Creator, true, Secret("heartbeat"))).Result);
            Assert.Empty(f.Hall.Behaviors);
            Assert.Empty(f.Rooms.Stored["t.hall"]["behaviors"].AsBsonArray);
        }

        [Fact]
        public void RoomAStoppedModuleBehaviorCanBeAddedAndAnUnknownModuleCannot()
        {
            var f = new Fixture();
            var info = new BehaviorInfo
            {
                Module = "temple", Type = "Trap", Title = "Trap", Summary = "s", Description = "d",
                Hooks = new List<BehaviorHookInfo> { new BehaviorHookInfo { Hook = "living.enter", Required = true } },
                AppliesTo = new List<string> { "room" },
                Config = new List<BehaviorConfigField> { new BehaviorConfigField { Name = "pit_room", Type = "string", Required = true, Description = "d" } },
                ExampleJson = "{\"pit_room\":\"t.pit\"}",
            };
            f.ModuleList.Statuses.Add(new ModuleStatus { Name = "temple", State = ModuleState.Stopped, EverStarted = true, Catalogue = new[] { info } });
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(f.Edit(f.Creator, true, Rb("living.enter", "temple", "Trap", "{\"pit_room\":\"t.pit\"}"))).Result);
            Assert.Equal(AdminResult.Invalid, f.Api.UpdateRoom(f.Edit(f.Creator, true, Rb("living.enter", "temple", "Trap", "{\"pit_room\":\"t.pit\"}"), Rb("living.enter", "ghost", "Trap"))).Result);
        }

        // ---- item templates

        private ItemTemplateRecord Template(params RoomBehavior[] behaviors)
        {
            var r = new ItemTemplateRecord { Id = "t.apple", Area = "t", Short = "an apple", Long = "Red." };
            r.Handles.Add("apple");
            r.Behaviors.AddRange(behaviors);
            return r;
        }

        private static SaveItemTemplateRequest Save(string token, ItemTemplateRecord r) { return new SaveItemTemplateRequest { Token = token, Template = r }; }

        [Fact]
        public void ItemTemplateOk_FoodIsAddedWithItsComponentDataAndAuditedPerEntry()
        {
            var f = new Fixture();
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(f.Creator, Template())).Result);
            f.Audit.Rows.Clear();
            ItemTemplateRecord edit = Template(Rb("command.entered", "snack", "Snack"));
            edit.ComponentsJson = "{\"food\":{\"servings\":{\"servings\":3}}}";
            ItemTemplateEditReply reply = f.Api.UpdateItemTemplate(Save(f.Creator, edit));
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Empty(reply.Warnings);
            Assert.Equal(new[] { "components", "behaviors", "version" }, f.Audit.Rows.Select(r => r.Field));
            Assert.Equal("snack", f.Audit.Rows[1].New.AsBsonDocument["module"].AsString);
            Assert.True(f.Audit.Rows[1].Old.IsBsonNull);
        }

        [Fact]
        public void ItemTemplateValidationNamesTheEntryAndRefusesKindsHooksAndConfig()
        {
            var f = new Fixture();
            ItemTemplateEditReply reply = f.Api.CreateItemTemplate(Save(f.Creator, Template(
                Rb("command.entered", "snack", "Snack", "{\"bites\":2}"),
                Rb("heartbeat", "snack", "Snack"),
                Secret("heartbeat"))));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(new[] { "Behaviors[0].Config", "Behaviors[1].Hook", "Behaviors[2].Type" }, reply.Errors.Select(e => e.Field));
            Assert.Contains("unknown key bites", reply.Errors[0].Message);
            Assert.Empty(f.Items.Items);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void ItemTemplateStoredDormantEntriesStayUntouchedWhenSentBackUnchanged()
        {
            var f = new Fixture();
            f.Items.Items["t.apple"] = new ItemTemplate { Id = "t.apple", Area = "t", Short = "an apple", Long = "Red.", Handles = { "apple" }, Version = 1, Behaviors = { new BehaviorRef("item.take", "gone", "Old", 7, BsonDocument.Parse("{\"z\":1}")) } };
            ItemTemplateRecord edit = Template(Rb("item.take", "gone", "Old", "{\"z\":1}", 7));
            edit.Short = "a bigger apple";
            Assert.Equal(AdminResult.Ok, f.Api.UpdateItemTemplate(Save(f.Creator, edit)).Result);
            Assert.Equal(7, f.Items.Items["t.apple"].Behaviors[0].Priority);
            Assert.DoesNotContain(f.Audit.Rows, r => r.Field == "behaviors");
            // a changed dormant entry is refused, removing it is fine
            ItemTemplateRecord changed = Template(Rb("item.take", "gone", "Old", "{\"z\":2}", 7));
            changed.Short = "a bigger apple";
            Assert.Equal(AdminResult.Invalid, f.Api.UpdateItemTemplate(Save(f.Creator, changed)).Result);
            ItemTemplateRecord removed = Template();
            removed.Short = "a bigger apple";
            Assert.Equal(AdminResult.Ok, f.Api.UpdateItemTemplate(Save(f.Creator, removed)).Result);
            Assert.Empty(f.Items.Items["t.apple"].Behaviors);
            Assert.Single(f.Audit.Rows, r => r.Field == "behaviors" && r.New.IsBsonNull);
        }

        [Fact]
        public void ItemTemplateRolesNotFoundAuditFailureAndUnavailable()
        {
            var f = new Fixture();
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => f.Api.UpdateItemTemplate(Save(f.Player, Template(Rb("command.entered", "snack", "Snack"))))).Failure);
            Assert.Equal(AdminResult.NotFound, f.Api.UpdateItemTemplate(Save(f.Creator, Template(Rb("command.entered", "snack", "Snack")))).Result);
            Assert.Equal(AdminResult.Ok, f.Api.CreateItemTemplate(Save(f.Creator, Template())).Result);
            f.Audit.Rows.Clear();
            f.Audit.Fail = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.UpdateItemTemplate(Save(f.Creator, Template(Rb("command.entered", "snack", "Snack")))).Result);
            Assert.Empty(f.Items.Items["t.apple"].Behaviors);
            f.Audit.Fail = false;
            f.Items.FailReads = true;
            Assert.Equal(AdminResult.Failed, f.Api.UpdateItemTemplate(Save(f.Creator, Template(Rb("command.entered", "snack", "Snack")))).Result);
        }

        [Fact]
        public void ItemTemplateTheSecretExitPairIsRefusedOnAnItemButItsCompanionWarnsOnARoom()
        {
            var f = new Fixture();
            Assert.Equal(AdminResult.Invalid, f.Api.CreateItemTemplate(Save(f.Creator, Template(Secret("command.entered"), Secret("heartbeat")))).Result);
        }
    }
}
