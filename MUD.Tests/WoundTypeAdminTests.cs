using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // The wound type calls of the Admin service (specs/ADMIN_API.md "Wound types"): list, get, create, update, delete, the refusal of a delete while
    // another type or an item template's bands use the type, the audit, the roles, and the library refresh after a write.
    [Collection("World construction")]
    public class WoundTypeAdminTests
    {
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
            public bool FailInsert;
            public void Insert(IReadOnlyList<AuditRecord> rows) { if (FailInsert) { throw new InvalidOperationException("audit down"); } Rows.AddRange(rows); }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { foreach (var r in Rows.Where(r => ids.Contains(r.Id))) { r.Applied = applied; r.Rejected = !applied; } }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = Rows, Total = Rows.Count }; }
        }

        private class WoundTypeAdminPerson : Player
        {
            public WoundTypeAdminPerson(string name, IPlayerRepository repository) : base(null, null, repository)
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
            public FakeWoundTypeRepository Types = new FakeWoundTypeRepository();
            public FakeItemTemplateRepository Items = new FakeItemTemplateRepository();
            public WoundLibrary Library;
            public List<string> Log = new List<string>();
            public AdminApi Api;

            public Fixture(bool withStore = true)
            {
                Library = new WoundLibrary(Types);
                Types.Items["scratch"] = new WoundType { Id = "scratch", Name = "scratch", DamageType = "slashing", Health = -10, Duration = 15 };
                Types.Items["blood_loss"] = new WoundType { Id = "blood_loss", Name = "blood loss", DamageType = "bleeding", Health = -30, Fatigue = -40, Duration = 15 };
                Types.Items["nasty_slash"] = new WoundType { Id = "nasty_slash", Name = "nasty slash", DamageType = "slashing", Health = -300, Duration = 20, PerHeartbeat = "blood_loss" };
                Api = new AdminApi(Host, Players, Rooms, Audit, Sessions, new FakeClock(), Log.Add, max => 0, null, null, null, null, null, withStore ? Items : null, null, null, null, null,
                    withStore ? Types : null, Library);
            }

            public string Login(string name, bool creator = false, bool admin = false)
            {
                var person = new WoundTypeAdminPerson(name, Players);
                person.Roles.Creator = creator || admin;
                person.Roles.Admin = admin;
                Players.Live.Add(person);
                Players.Stored[person.Id] = person.ToBsonDocument();
                return Api.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
            }

            public string Creator() { return Login("Cora", creator: true); }
        }

        private static WoundTypeRecord Record(string id = "bruise", string name = "bruise", int health = -20, int duration = 30)
        {
            return new WoundTypeRecord { Id = id, Name = name, Health = health, Duration = duration, DamageType = "slashing" };
        }

        private static SaveWoundTypeRequest Save(string token, WoundTypeRecord record) { return new SaveWoundTypeRequest { Token = token, WoundType = record }; }

        private static AdminCallException Throws(Action call) { return Assert.Throws<AdminCallException>(call); }

        // ---------------------------------------------------------------- reads

        [Fact]
        public void List_ReturnsTheTypesById_WithEffectsDurationBleedAndTexts()
        {
            var f = new Fixture();
            f.Types.Items["gash"] = new WoundType { Id = "gash", Name = "gash", Health = -100, Fatigue = -50, Alacrity = -2, Duration = 45, Messages = new WoundMessages { InflictedActor = "You gash {target}.", Healed = "Your gash heals." } };

            var reply = f.Api.ListWoundTypes(new TokenRequest { Token = f.Creator() });

            Assert.Equal(new[] { "blood_loss", "gash", "nasty_slash", "scratch" }, reply.WoundTypes.Select(t => t.Id));
            var gash = reply.WoundTypes.Single(t => t.Id == "gash");
            Assert.Equal((-100, -50, -2, 45, "You gash {target}.", "Your gash heals."), (gash.Health, gash.Fatigue, gash.Alacrity, gash.Duration, gash.InflictedActor, gash.Healed));
            Assert.Equal("blood_loss", reply.WoundTypes.Single(t => t.Id == "nasty_slash").PerHeartbeat);
            Assert.Equal(string.Empty, gash.PerHeartbeat);
        }

        [Fact]
        public void List_WithNoStore_IsEmpty_AndGetSaysNotFound()
        {
            var f = new Fixture(withStore: false);
            var token = f.Creator();
            Assert.Empty(f.Api.ListWoundTypes(new TokenRequest { Token = token }).WoundTypes);
            Assert.False(f.Api.GetWoundType(new WoundTypeIdRequest { Token = token, Id = "scratch" }).Found);
        }

        [Fact]
        public void Get_ReturnsTheRecord_OrNotFound()
        {
            var f = new Fixture();
            var token = f.Creator();
            var found = f.Api.GetWoundType(new WoundTypeIdRequest { Token = token, Id = " scratch " });
            Assert.True(found.Found);
            Assert.Equal((-10, 15), (found.WoundType.Health, found.WoundType.Duration));
            Assert.False(f.Api.GetWoundType(new WoundTypeIdRequest { Token = token, Id = "nope" }).Found);
        }

        [Fact]
        public void ADatabaseFailureOnARead_IsUnavailable()
        {
            var f = new Fixture();
            var token = f.Creator();
            f.Types.FailReads = true;
            Assert.Equal(AdminFailure.Unavailable, Throws(() => f.Api.ListWoundTypes(new TokenRequest { Token = token })).Failure);
        }

        // ---------------------------------------------------------------- roles

        [Fact]
        public void CreatorYes_AdminYes_PlayerNo_NoSessionNo()
        {
            var f = new Fixture();
            var player = f.Login("Pat");
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Api.ListWoundTypes(new TokenRequest { Token = player })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Api.GetWoundType(new WoundTypeIdRequest { Token = player, Id = "scratch" })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Api.CreateWoundType(Save(player, Record()))).Failure);
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Api.UpdateWoundType(Save(player, Record("scratch")))).Failure);
            Assert.Equal(AdminFailure.Forbidden, Throws(() => f.Api.DeleteWoundType(new WoundTypeIdRequest { Token = player, Id = "scratch" })).Failure);
            Assert.Equal(AdminFailure.Unauthenticated, Throws(() => f.Api.CreateWoundType(Save("nope", Record()))).Failure);
            Assert.Empty(f.Audit.Rows);
            Assert.False(f.Types.Items.ContainsKey("bruise"));

            Assert.Equal(AdminResult.Ok, f.Api.CreateWoundType(Save(f.Creator(), Record())).Result);
            Assert.Equal(AdminResult.Ok, f.Api.CreateWoundType(Save(f.Login("Ada", admin: true), Record("cut", "cut"))).Result);
        }

        // ---------------------------------------------------------------- create

        [Fact]
        public void Create_StoresVersion1_AuditsFirstWithTheWholeDocument_AndRefreshesTheLibrary()
        {
            var f = new Fixture();
            var token = f.Creator();
            Assert.Null(f.Library.Get("bruise"));

            var reply = f.Api.CreateWoundType(Save(token, new WoundTypeRecord { Id = "bruise", Name = " bruise ", Health = -20, Fatigue = -5, Alacrity = -1, Duration = 30, PerHeartbeat = "scratch", InflictedTarget = "You are bruised.", Version = 99, DamageType = "Slashing" }));

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(("bruise", "bruise", 1, "scratch"), (reply.WoundType.Id, reply.WoundType.Name, reply.WoundType.Version, reply.WoundType.PerHeartbeat));
            var stored = f.Types.Items["bruise"];
            Assert.Equal((-20, -5, -1, 30, "scratch", "Cora"), ((int)stored.Health, (int)stored.Fatigue, (int)stored.Alacrity, stored.Duration, stored.PerHeartbeat, stored.UpdatedBy));
            Assert.Equal("You are bruised.", stored.Messages.InflictedTarget);
            var row = Assert.Single(f.Audit.Rows);
            Assert.Equal(("wound_type", "bruise", "*create*", true, "Cora"), (row.Entity, row.EntityId, row.Field, row.Applied, row.ActorName));
            Assert.Equal(-20, row.New.AsBsonDocument["health"].AsInt32);
            // the game's snapshot sees the new type at once
            Assert.NotNull(f.Library.Get("bruise"));
        }

        [Fact]
        public void Create_AnIdThatExists_IsAlreadyExists_AndWritesNothing()
        {
            var f = new Fixture();
            var reply = f.Api.CreateWoundType(Save(f.Creator(), Record("scratch")));
            Assert.Equal(AdminResult.AlreadyExists, reply.Result);
            Assert.Equal(AdminApi.WoundTypeAlreadyExistsMessage, reply.Message);
            Assert.Equal(-10, f.Types.Items["scratch"].Health);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void Create_BrokenRules_AreInvalid_WithTheFieldsNamed_AndNothingIsAuditedOrWritten()
        {
            var f = new Fixture();
            var token = f.Creator();
            var reply = f.Api.CreateWoundType(Save(token, new WoundTypeRecord { Id = "Bad Id", Name = "", Health = 40000, Fatigue = -40000, Alacrity = 0, Duration = 0 }));

            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(new[] { "Id", "Name", "DamageType", "Health", "Fatigue", "Duration" }, reply.Errors.Select(e => e.Field));
            Assert.Empty(f.Audit.Rows);
            Assert.Equal(3, f.Types.Items.Count);
            Assert.Equal("Name", f.Api.CreateWoundType(Save(token, Record("long", new string('x', 65)))).Errors.Single().Field);
            Assert.Equal("record", f.Api.CreateWoundType(new SaveWoundTypeRequest { Token = token }).Errors.Single().Field);
        }

        [Fact]
        public void Create_ThePerHeartbeatWound_MustBeAnotherExistingType()
        {
            var f = new Fixture();
            var token = f.Creator();
            var missing = Record(); missing.PerHeartbeat = "nope";
            var itself = Record(); itself.PerHeartbeat = "bruise";
            Assert.Equal("PerHeartbeat", f.Api.CreateWoundType(Save(token, missing)).Errors.Single().Field);
            Assert.Equal("PerHeartbeat", f.Api.CreateWoundType(Save(token, itself)).Errors.Single().Field);
            Assert.False(f.Types.Items.ContainsKey("bruise"));
        }

        // ---------------------------------------------------------------- update

        [Fact]
        public void Update_ChangesTheFields_BumpsTheVersion_AuditsTheChangedFieldsOnly_AndRefreshesTheLibrary()
        {
            var f = new Fixture();
            var token = f.Creator();
            Assert.Equal(-10, f.Library.Get("scratch").Health);

            var edited = Record("scratch", "scratch", health: -15, duration: 15);
            var reply = f.Api.UpdateWoundType(Save(token, edited));

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(2, reply.WoundType.Version);
            Assert.Equal(-15, f.Types.Items["scratch"].Health);
            Assert.Equal(new[] { "health", "version" }, f.Audit.Rows.Select(r => r.Field));
            Assert.All(f.Audit.Rows, r => Assert.Equal(("wound_type", "scratch", true), (r.Entity, r.EntityId, r.Applied)));
            Assert.Equal(-15, f.Library.Get("scratch").Health);
        }

        [Fact]
        public void Update_AnEditedSeededDefault_StaysEdited_WhenTheSeederRunsAgain()
        {
            var f = new Fixture();
            f.Api.UpdateWoundType(Save(f.Creator(), Record("scratch", "scratch", health: -15, duration: 15)));

            int inserted = WoundTypeSeeder.Run(f.Types, WoundTypeSeeder.ReadEmbedded(), null);

            // the 15 types this fixture lacks are inserted (18 shipped, 3 present); scratch, blood_loss and nasty_slash exist and are left alone
            Assert.Equal(15, inserted);
            Assert.Equal(-15, f.Types.Items["scratch"].Health);
            Assert.Equal(2, f.Types.Items["scratch"].Version);
        }

        [Fact]
        public void Update_NothingChanged_IsNoChange_NoAuditNoWrite()
        {
            var f = new Fixture();
            var same = Record("scratch", "scratch", health: -10, duration: 15);
            var reply = f.Api.UpdateWoundType(Save(f.Creator(), same));
            Assert.Equal(AdminResult.NoChange, reply.Result);
            Assert.Equal(1, f.Types.Items["scratch"].Version);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void Update_AnUnknownId_IsNotFound()
        {
            var f = new Fixture();
            Assert.Equal(AdminResult.NotFound, f.Api.UpdateWoundType(Save(f.Creator(), Record("nope"))).Result);
        }

        [Fact]
        public void DamageType_IsStoredLowerCase_TrimmedAndRoundTrips_OnListGetCreateAndUpdate()
        {
            var f = new Fixture();
            var token = f.Creator();
            var made = Record("thump", "thump"); made.DamageType = "  Blunt_2 ";

            var created = f.Api.CreateWoundType(Save(token, made));

            Assert.Equal(AdminResult.Ok, created.Result);
            Assert.Equal("blunt_2", created.WoundType.DamageType);
            Assert.Equal("blunt_2", f.Types.Items["thump"].DamageType);
            Assert.Equal("blunt_2", f.Api.GetWoundType(new WoundTypeIdRequest { Token = token, Id = "thump" }).WoundType.DamageType);
            Assert.Equal("blunt_2", f.Api.ListWoundTypes(new TokenRequest { Token = token }).WoundTypes.Single(t => t.Id == "thump").DamageType);

            var edited = Record("thump", "thump"); edited.DamageType = "piercing";
            Assert.Equal(AdminResult.Ok, f.Api.UpdateWoundType(Save(token, edited)).Result);
            Assert.Equal("piercing", f.Types.Items["thump"].DamageType);
            Assert.Equal(new[] { "damageType", "version" }, f.Audit.Rows.Where(r => r.Field != "*create*").Select(r => r.Field));
        }

        [Fact]
        public void DamageType_Required_AtMost30_LettersDigitsUnderscores_WithFixedSentences()
        {
            var f = new Fixture();
            var token = f.Creator();
            string Problem(string value)
            {
                var r = Record(); r.DamageType = value;
                var reply = f.Api.CreateWoundType(Save(token, r));
                Assert.Equal(AdminResult.Invalid, reply.Result);
                var error = reply.Errors.Single();
                Assert.Equal("DamageType", error.Field);
                return error.Message;
            }

            Assert.Equal("The damage type is required.", Problem(""));
            Assert.Equal("The damage type is required.", Problem("   "));
            Assert.Equal("The damage type is at most 30 characters.", Problem(new string('a', 31)));
            Assert.Equal("The damage type may only use letters, digits and underscores.", Problem("two words"));
            Assert.Equal("The damage type may only use letters, digits and underscores.", Problem("cut-it"));
            Assert.Empty(f.Audit.Rows);
            var edge = Record("edge"); edge.DamageType = new string('a', 30);
            Assert.Equal(AdminResult.Ok, f.Api.CreateWoundType(Save(token, edge)).Result);
        }

        [Fact]
        public void Update_ClearingThePerHeartbeatWound_Works()
        {
            var f = new Fixture();
            var reply = f.Api.UpdateWoundType(Save(f.Creator(), Record("nasty_slash", "nasty slash", health: -300, duration: 20)));
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Null(f.Types.Items["nasty_slash"].PerHeartbeat);
            Assert.Equal("perHeartbeat", f.Audit.Rows.First().Field);
        }

        // ---------------------------------------------------------------- audit and failures

        [Fact]
        public void AFailedAudit_StopsTheWrite()
        {
            var f = new Fixture();
            var token = f.Creator();
            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.CreateWoundType(Save(token, Record())).Result);
            Assert.False(f.Types.Items.ContainsKey("bruise"));
            Assert.Equal(AdminResult.AuditFailed, f.Api.DeleteWoundType(new WoundTypeIdRequest { Token = token, Id = "scratch" }).Result);
            Assert.True(f.Types.Items.ContainsKey("scratch"));
        }

        [Fact]
        public void AFailedWrite_IsFailed_WithAFixedMessage_AndTheAuditRowIsNotApplied()
        {
            var f = new Fixture();
            var token = f.Creator();
            f.Types.FailWrites = true;
            var reply = f.Api.CreateWoundType(Save(token, Record()));
            Assert.Equal(AdminResult.Failed, reply.Result);
            Assert.Equal(AdminApi.WoundTypeWriteFailedMessage, reply.Message);
            Assert.False(f.Audit.Rows.Single().Applied);
            Assert.DoesNotContain("db down", string.Join("|", f.Log));
        }

        [Fact]
        public void WithNoStore_WritesAreRefused()
        {
            var f = new Fixture(withStore: false);
            var token = f.Creator();
            Assert.Equal(AdminResult.Refused, f.Api.CreateWoundType(Save(token, Record())).Result);
            Assert.Equal(AdminResult.Refused, f.Api.DeleteWoundType(new WoundTypeIdRequest { Token = token, Id = "scratch" }).Result);
        }

        // ---------------------------------------------------------------- delete

        [Fact]
        public void Delete_AnUnusedType_RemovesIt_AuditsTheWholeDocument_AndRefreshesTheLibrary()
        {
            var f = new Fixture();
            var token = f.Creator();
            Assert.NotNull(f.Library.Get("scratch"));

            var reply = f.Api.DeleteWoundType(new WoundTypeIdRequest { Token = token, Id = "scratch" });

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.False(f.Types.Items.ContainsKey("scratch"));
            var row = Assert.Single(f.Audit.Rows);
            Assert.Equal(("*delete*", true), (row.Field, row.Applied));
            Assert.Equal(-10, row.Old.AsBsonDocument["health"].AsInt32);
            Assert.Null(f.Library.Get("scratch"));
        }

        [Fact]
        public void Delete_AnUnknownId_IsNotFound()
        {
            var f = new Fixture();
            Assert.Equal(AdminResult.NotFound, f.Api.DeleteWoundType(new WoundTypeIdRequest { Token = f.Creator(), Id = "nope" }).Result);
        }

        [Fact]
        public void Delete_ATypeAnotherTypeAddsEachHeartbeat_IsRefused_NamingTheUser()
        {
            var f = new Fixture();
            var reply = f.Api.DeleteWoundType(new WoundTypeIdRequest { Token = f.Creator(), Id = "blood_loss" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal("This wound type is still used by: wound type nasty_slash. Nothing was changed.", reply.Message);
            Assert.True(f.Types.Items.ContainsKey("blood_loss"));
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void Delete_ATypeAnItemTemplatesBandsUse_IsRefused_NamingTheTemplates()
        {
            var f = new Fixture();
            var sword = new ItemTemplate { Id = "t.sword", Area = "t", Short = "a sword", Long = "l" };
            sword.WoundBands.Add(new MUD.Core.Fighting.WoundBand { Part = "torso", From = 30, To = 50, Wound = "scratch" });
            f.Items.Items["t.sword"] = sword;
            f.Items.Items["t.axe"] = new ItemTemplate { Id = "t.axe", Area = "t", Short = "an axe", Long = "l" };
            var dagger = new ItemTemplate { Id = "t.dagger", Area = "t", Short = "a dagger", Long = "l" };
            dagger.WoundBands.Add(new MUD.Core.Fighting.WoundBand { Part = "any", From = 51, To = 70, Wound = "scratch" });
            f.Items.Items["t.dagger"] = dagger;

            var reply = f.Api.DeleteWoundType(new WoundTypeIdRequest { Token = f.Creator(), Id = "scratch" });

            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal("This wound type is still used by: item template t.dagger, item template t.sword. Nothing was changed.", reply.Message);
            Assert.True(f.Types.Items.ContainsKey("scratch"));
        }

        [Fact]
        public void Delete_ATypeUsedByBoth_NamesBothKinds()
        {
            var f = new Fixture();
            var sword = new ItemTemplate { Id = "t.sword", Area = "t", Short = "a sword", Long = "l" };
            sword.WoundBands.Add(new MUD.Core.Fighting.WoundBand { Part = "torso", From = 71, To = 100, Wound = "blood_loss" });
            f.Items.Items["t.sword"] = sword;
            var reply = f.Api.DeleteWoundType(new WoundTypeIdRequest { Token = f.Creator(), Id = "blood_loss" });
            Assert.Equal("This wound type is still used by: item template t.sword, wound type nasty_slash. Nothing was changed.", reply.Message);
        }

        [Fact]
        public void Delete_TheTypeThatUsesAnother_IsNotBlockedByItsOwnBleed()
        {
            var f = new Fixture();
            Assert.Equal(AdminResult.Ok, f.Api.DeleteWoundType(new WoundTypeIdRequest { Token = f.Creator(), Id = "nasty_slash" }).Result);
        }
    }
}
