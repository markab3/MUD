using System;
using System.Linq;
using Grpc.Core;
using MongoDB.Bson;
using MongoDB.Driver;
using MUD.Contracts;
using MUD.CoreApi;
using Xunit;
using Xunit.Abstractions;

namespace MUD.Tests.RealMongo
{
    /// <summary>
    /// Integration tests of the Admin service over the REAL gRPC wire against a REAL Mongo (docs/integration-tests/admin-api-round-trips.md; ids AW-nn).
    /// The website's technique (`Admin.AdminClient` over frontends.sock) against a real core process with a throwaway mongod; what the call says is checked
    /// against what Mongo stored and what `ListAudit` returns. Run with MUD_REALMONGO=1 dotnet test MUD.Tests --filter Category=RealMongo ; without
    /// MUD_REALMONGO=1 every test here is skipped (so the CI run, which has no Mongo, skips them).
    /// </summary>
    [Collection("RealMongo")]
    [Trait("Category", "RealMongo")]
    public class AdminApiWireTests
    {
        private const string Password = "pw-wire-1";
        private readonly RealMongoCore _core;
        private readonly ITestOutputHelper _output;

        public AdminApiWireTests(RealMongoCore core, ITestOutputHelper output) { _core = core; _output = output; }

        private static void WaitFor(Func<bool> condition, int milliseconds = 8000)
        {
            for (int waited = 0; waited < milliseconds && !condition(); waited += 100) { System.Threading.Thread.Sleep(100); }
        }

        private IMongoCollection<BsonDocument> Collection(string name) => _core.Db.GetCollection<BsonDocument>(name);

        private Admin.AdminClient StartAndConnect()
        {
            _core.RestartCore(importOnStartup: true);
            return _core.ConnectAdmin();
        }

        private static string Login(Admin.AdminClient admin, string name, string password = Password, string key = null)
        {
            var reply = admin.WebAuthenticate(new WebAuthRequest { Name = name, Password = password, RemoteKey = key ?? "wire-" + name });
            Assert.True(reply.Result == AuthResult.AuthOk, "login of " + name + " answered " + reply.Result);
            Assert.False(string.IsNullOrEmpty(reply.Token));
            return reply.Token;
        }

        private static StatusCode CodeOf(Action call)
        {
            var thrown = Assert.Throws<RpcException>(call);
            return thrown.StatusCode;
        }

        /// <summary>A seeded character who is a creator but not an admin (seed-admin gives both; the admin flag is removed before the core loads the character).</summary>
        private void SeedCreatorOnly(string name)
        {
            _core.SeedPlayer(name, Password, "default.hall");
            Collection("player").UpdateOne(new BsonDocument("NameKey", name.ToLowerInvariant()), new BsonDocument("$set", new BsonDocument("roles.admin", false)));
        }

        private static UpdatePlayerRequest PlayerEdit(string token, string nameKey, string shortText, AdminRole? role = null, bool? retired = null)
        {
            var request = new UpdatePlayerRequest
            {
                Token = token, NameKey = nameKey, ShortDescription = shortText, LongDescription = "", Race = "human", Gender = "female", Class = "fighter", Guild = "",
            };
            if (role.HasValue) { request.Role = role.Value; }
            if (retired.HasValue) { request.Retired = retired.Value; }
            return request;
        }

        // ---- AW-01 to AW-06: login, token, roles and status codes over the wire ----

        [RealMongoFact]
        public void AW01_to_AW06_LoginTokenRolesAndStatusCodes()
        {
            _core.RestartCore(importOnStartup: true);
            _core.SeedPlayer("Wadm", Password, "default.hall");
            SeedCreatorOnly("Wcre");
            _core.SeedPlayer("Wplay", Password, "default.hall", creator: false);
            var admin = _core.ConnectAdmin();

            // AW-01 a good login: token, name and the role
            var ok = admin.WebAuthenticate(new WebAuthRequest { Name = "  WADM ", Password = Password, RemoteKey = "wire-a" });
            Assert.Equal(AuthResult.AuthOk, ok.Result);
            Assert.Equal("Wadm", ok.PlayerName);
            Assert.Equal(AdminRole.Admin, ok.Role);
            Assert.True(ok.Token.Length >= 40, "token: " + ok.Token.Length + " characters");
            Assert.Equal(AdminRole.Creator, admin.WebAuthenticate(new WebAuthRequest { Name = "Wcre", Password = Password, RemoteKey = "wire-b" }).Role);
            Assert.Equal(AdminRole.Player, admin.WebAuthenticate(new WebAuthRequest { Name = "Wplay", Password = Password, RemoteKey = "wire-c" }).Role);

            // AW-02 bad credentials: no token, the same answer for a wrong password and an unknown name
            var wrong = admin.WebAuthenticate(new WebAuthRequest { Name = "Wadm", Password = "nope", RemoteKey = "wire-d" });
            var unknown = admin.WebAuthenticate(new WebAuthRequest { Name = "Nobodyhere", Password = Password, RemoteKey = "wire-d" });
            Assert.Equal(AuthResult.AuthBadCredentials, wrong.Result);
            Assert.Equal(AuthResult.AuthBadCredentials, unknown.Result);
            Assert.Equal(string.Empty, wrong.Token);
            Assert.Equal(string.Empty, unknown.Token);

            // AW-03 no token, an invented token: Unauthenticated, on a read and on a write
            Assert.Equal(StatusCode.Unauthenticated, CodeOf(() => admin.GetSession(new TokenRequest { Token = "" })));
            Assert.Equal(StatusCode.Unauthenticated, CodeOf(() => admin.GetSession(new TokenRequest { Token = "not-a-token" })));
            Assert.Equal(StatusCode.Unauthenticated, CodeOf(() => admin.ListRooms(new TokenRequest { Token = "not-a-token" })));
            Assert.Equal(StatusCode.Unauthenticated, CodeOf(() => admin.UpdatePlayer(PlayerEdit("not-a-token", "wplay", "Hacked"))));
            Assert.NotEqual("Hacked", _core.Player("Wplay")["ShortDescription"].AsString);

            // AW-04 GetSession and GetOwnPlayer
            string adminToken = Login(admin, "Wadm"), creatorToken = Login(admin, "Wcre"), playerToken = Login(admin, "Wplay");
            var session = admin.GetSession(new TokenRequest { Token = playerToken });
            Assert.Equal("Wplay", session.PlayerName);
            Assert.Equal(AdminRole.Player, session.Role);
            var own = admin.GetOwnPlayer(new TokenRequest { Token = creatorToken });
            Assert.Equal("Wcre", own.Name);
            Assert.Equal(AdminRole.Creator, own.Role);
            Assert.DoesNotContain(Password, own.ToString());

            // AW-05 the role table: player (nothing but own data), creator (rooms, not players or audit), admin (everything)
            Assert.Equal(StatusCode.PermissionDenied, CodeOf(() => admin.ListRooms(new TokenRequest { Token = playerToken })));
            Assert.Equal(StatusCode.PermissionDenied, CodeOf(() => admin.ListAreas(new TokenRequest { Token = playerToken })));
            Assert.Equal(StatusCode.PermissionDenied, CodeOf(() => admin.ListPlayers(new ListPlayersRequest { Token = playerToken })));
            Assert.Equal(StatusCode.PermissionDenied, CodeOf(() => admin.ListAudit(new ListAuditRequest { Token = playerToken })));
            Assert.NotEmpty(admin.ListRooms(new TokenRequest { Token = creatorToken }).Rooms);
            Assert.NotEmpty(admin.ListAreas(new TokenRequest { Token = creatorToken }).Areas);
            Assert.Equal(StatusCode.PermissionDenied, CodeOf(() => admin.ListPlayers(new ListPlayersRequest { Token = creatorToken })));
            Assert.Equal(StatusCode.PermissionDenied, CodeOf(() => admin.ListAudit(new ListAuditRequest { Token = creatorToken })));
            Assert.Equal(StatusCode.PermissionDenied, CodeOf(() => admin.UpdatePlayer(PlayerEdit(creatorToken, "wplay", "By a creator"))));
            Assert.Equal(StatusCode.PermissionDenied, CodeOf(() => admin.ListModules(new TokenRequest { Token = playerToken })));
            Assert.Equal(StatusCode.PermissionDenied, CodeOf(() => admin.StartModule(new ModuleRequest { Token = creatorToken, Name = "desert" })));
            Assert.Equal(1, admin.ListPlayers(new ListPlayersRequest { Token = adminToken, NameFilter = "wplay", Page = 1, PageSize = 50 }).Items.Count());
            Assert.NotNull(admin.ListAudit(new ListAuditRequest { Token = adminToken }));

            // AW-06 Logout ends that token only; a second Logout and a Logout of a token that never existed are fine
            Assert.NotNull(admin.Logout(new TokenRequest { Token = playerToken }));
            Assert.Equal(StatusCode.Unauthenticated, CodeOf(() => admin.GetSession(new TokenRequest { Token = playerToken })));
            Assert.NotNull(admin.Logout(new TokenRequest { Token = playerToken }));
            Assert.NotNull(admin.Logout(new TokenRequest { Token = "never-existed" }));
            Assert.Equal("Wcre", admin.GetSession(new TokenRequest { Token = creatorToken }).PlayerName);
        }

        // ---- AW-07: the audit trail of a room round trip, in Mongo and through ListAudit ----

        [RealMongoFact]
        public void AW07_RoomRoundTrip_ChangesTheStoreWritesAuditRowsAndDeleteRemovesTheRoom()
        {
            var admin = StartAndConnect();
            _core.SeedPlayer("Wrooms", Password, "default.hall");
            string token = Login(admin, "Wrooms");

            var create = new RoomEditRequest { Token = token, Key = "default.wirecell", ShortDescription = "a wire cell", LongDescription = "A cell made over the wire.", Area = "default", X = 40, Y = 40, Z = 0 };
            var created = admin.CreateRoom(create);
            Assert.Equal(AdminResult.Ok, created.Result);
            var stored = _core.Room("default.wirecell");
            _output.WriteLine(stored?.ToJson() ?? "<no document>");
            Assert.NotNull(stored);
            Assert.Equal("a wire cell", stored["ShortDescription"].AsString);
            Assert.True(admin.GetRoom(new GetRoomRequest { Token = token, Key = "default.wirecell" }).Found);
            Assert.Equal(AdminResult.AlreadyExists, admin.CreateRoom(create).Result);

            var edit = create.Clone();
            edit.ShortDescription = "a changed wire cell";
            var updated = admin.UpdateRoom(edit);
            Assert.Equal(AdminResult.Ok, updated.Result);
            Assert.Equal("a changed wire cell", admin.GetRoom(new GetRoomRequest { Token = token, Key = "default.wirecell" }).Room.ShortDescription);
            Assert.Equal(AdminResult.NoChange, admin.UpdateRoom(edit).Result);   // the same edit again changes nothing and is not audited

            // the audit rows: one per changed field, applied, with the actor, the source and the old and new value
            var rows = admin.ListAudit(new ListAuditRequest { Token = token, Entity = "room", EntityId = "default.wirecell", PageSize = 50 });
            foreach (var row in rows.Items) { _output.WriteLine(row.Field + ": " + row.OldValue + " -> " + row.NewValue + " applied=" + row.Applied + " rejected=" + row.Rejected + " source=" + row.Source + " actor=" + row.ActorName + "/" + row.ActorRole); }
            var shortRow = Assert.Single(rows.Items, r => r.Field == "ShortDescription" && r.NewValue.Contains("a changed wire cell"));
            Assert.Contains("a wire cell", shortRow.OldValue);
            Assert.Contains("a changed wire cell", shortRow.NewValue);
            Assert.True(shortRow.Applied);
            Assert.False(shortRow.Rejected);
            Assert.Equal("web", shortRow.Source);
            Assert.Equal("Wrooms", shortRow.ActorName);
            Assert.True(shortRow.AtUnixMs > 0);
            Assert.Equal(rows.Items.Count, rows.Total);

            // the filter by entity id narrows, the paging is clamped
            Assert.Empty(admin.ListAudit(new ListAuditRequest { Token = token, EntityId = "default.no_such_room" }).Items);
            Assert.Single(admin.ListAudit(new ListAuditRequest { Token = token, Entity = "room", EntityId = "default.wirecell", Page = 1, PageSize = 1 }).Items);

            // an edit the rules refuse is INVALID with a field error and writes nothing
            var bad = edit.Clone();
            bad.ShortDescription = "";
            var refused = admin.UpdateRoom(bad);
            Assert.Equal(AdminResult.Invalid, refused.Result);
            Assert.NotEmpty(refused.Errors);
            Assert.Equal("a changed wire cell", _core.Room("default.wirecell")["ShortDescription"].AsString);

            // delete: the room is gone from the store and the default room can never be deleted
            Assert.Equal(AdminResult.Ok, admin.DeleteRoom(new DeleteRoomRequest { Token = token, Key = "default.wirecell" }).Result);
            Assert.Null(_core.Room("default.wirecell"));
            Assert.False(admin.GetRoom(new GetRoomRequest { Token = token, Key = "default.wirecell" }).Found);
            Assert.Equal(AdminResult.NotFound, admin.DeleteRoom(new DeleteRoomRequest { Token = token, Key = "default.wirecell" }).Result);
            Assert.Equal(AdminResult.Refused, admin.DeleteRoom(new DeleteRoomRequest { Token = token, Key = "default.hall" }).Result);
            Assert.NotNull(_core.Room("default.hall"));
        }

        // ---- AW-08, AW-09: players, roles and retirement against the live session table ----

        [RealMongoFact]
        public void AW08_AW09_PlayerEdits_RoleChangesApplyToTheSameTokenAndRetirementEndsSessions()
        {
            var admin = StartAndConnect();
            _core.SeedPlayer("Wboss", Password, "default.hall");
            _core.SeedPlayer("Wpup", Password, "default.hall", creator: false);
            _core.SeedPlayer("Wold", Password, "default.hall", creator: false);
            string boss = Login(admin, "Wboss"), pup = Login(admin, "Wpup"), old = Login(admin, "Wold");

            // AW-08 an edit is stored with a field-level change and audited; the stored password is untouched and never in the audit
            var edited = admin.UpdatePlayer(PlayerEdit(boss, "wpup", "Pup the second"));
            Assert.Equal(AdminResult.Ok, edited.Result);
            Assert.Equal("Pup the second", _core.Player("Wpup")["ShortDescription"].AsString);
            Assert.Equal(Password, _core.Player("Wpup")["Password"].AsString);
            Assert.Equal("Pup the second", admin.GetPlayer(new GetPlayerRequest { Token = boss, NameKey = "wpup" }).Player.ShortDescription);
            Assert.Equal(AdminResult.NoChange, admin.UpdatePlayer(PlayerEdit(boss, "wpup", "Pup the second")).Result);
            Assert.DoesNotContain(Password, string.Join("|", admin.ListAudit(new ListAuditRequest { Token = boss, PageSize = 200 }).Items.Select(r => r.OldValue + r.NewValue)));
            Assert.False(admin.GetPlayer(new GetPlayerRequest { Token = boss, NameKey = "nobody-here" }).Found);

            // a promotion applies to the next call with the same token (the role is read on every call)
            Assert.Equal(StatusCode.PermissionDenied, CodeOf(() => admin.ListRooms(new TokenRequest { Token = pup })));
            Assert.Equal(AdminResult.Ok, admin.UpdatePlayer(PlayerEdit(boss, "wpup", "Pup the second", role: AdminRole.Creator)).Result);
            Assert.NotEmpty(admin.ListRooms(new TokenRequest { Token = pup }).Rooms);
            Assert.Equal(AdminRole.Creator, admin.GetSession(new TokenRequest { Token = pup }).Role);
            Assert.True(_core.Player("Wpup")["roles"]["creator"].AsBoolean);

            // a demotion ends that player's sessions (ADMIN_API: lowering a role revokes all sessions)
            Assert.Equal(AdminResult.Ok, admin.UpdatePlayer(PlayerEdit(boss, "wpup", "Pup the second", role: AdminRole.Player)).Result);
            Assert.Equal(StatusCode.Unauthenticated, CodeOf(() => admin.GetSession(new TokenRequest { Token = pup })));
            Assert.False(_core.Player("Wpup")["roles"]["creator"].AsBoolean);
            Assert.Equal("Wboss", admin.GetSession(new TokenRequest { Token = boss }).PlayerName);

            // AW-09 retirement: the token of the retired player dies, the right password then answers AUTH_RETIRED, a wrong one looks like any bad login
            Assert.Equal(AuthResult.AuthOk, admin.WebAuthenticate(new WebAuthRequest { Name = "Wold", Password = Password, RemoteKey = "wire-old" }).Result);
            Assert.Equal(AdminResult.Ok, admin.UpdatePlayer(PlayerEdit(boss, "wold", "Wold", retired: true)).Result);
            Assert.Equal(StatusCode.Unauthenticated, CodeOf(() => admin.GetSession(new TokenRequest { Token = old })));
            Assert.True(_core.Player("Wold")["Retired"].AsBoolean);
            var retired = admin.WebAuthenticate(new WebAuthRequest { Name = "Wold", Password = Password, RemoteKey = "wire-old2" });
            Assert.Equal(AuthResult.AuthRetired, retired.Result);
            Assert.Equal(string.Empty, retired.Token);
            Assert.Equal(AuthResult.AuthBadCredentials, admin.WebAuthenticate(new WebAuthRequest { Name = "Wold", Password = "wrong", RemoteKey = "wire-old3" }).Result);
            using (var telnet = new PlayerSession(_core, "Wold", Password)) { Assert.NotEqual(LoginResult.Success, telnet.Result); }   // the game refuses a retired character too

            // the audit rows of the role change and the retirement
            var audit = admin.ListAudit(new ListAuditRequest { Token = boss, Entity = "player", PageSize = 200 }).Items;
            foreach (var row in audit) { _output.WriteLine(row.EntityName + " " + row.Field + ": " + row.OldValue + " -> " + row.NewValue + " applied=" + row.Applied); }
            Assert.Contains(audit, r => r.EntityName == "Wpup" && r.Field.ToLowerInvariant().Contains("role") && r.Applied);
            Assert.Contains(audit, r => r.EntityName == "Wold" && r.Field.ToLowerInvariant().Contains("retired") && r.Applied);
        }

        // ---- AW-10: the last admin ----

        [RealMongoFact]
        public void AW10_TheLastAdminCannotBeDemoted()
        {
            // other tests of the shared database leave admins behind: take the admin role from everyone first, then seed the one admin
            Collection("player").UpdateMany(new BsonDocument(), new BsonDocument("$set", new BsonDocument("roles.admin", false)));
            _core.SeedPlayer("Wsole", Password, "default.hall");
            var admin = StartAndConnect();
            string token = Login(admin, "Wsole");
            Assert.Equal(AdminResult.LastAdmin, admin.UpdatePlayer(PlayerEdit(token, "wsole", "Wsole", role: AdminRole.Player)).Result);
            Assert.Equal(AdminResult.LastAdmin, admin.UpdatePlayer(PlayerEdit(token, "wsole", "Wsole", role: AdminRole.Creator)).Result);
            Assert.Equal(AdminRole.Admin, admin.GetSession(new TokenRequest { Token = token }).Role);
            Assert.True(_core.Player("Wsole")["roles"]["admin"].AsBoolean);
        }

        // AW-10b: the sole admin retires themselves. ADMIN_API says an admin may retire themselves "only while another admin exists" (test name in
        // AdminApiTests.Players.cs) and the last admin is guarded, but the code guards only a lowered role: the call answers OK and nobody can log in as an admin.
        [RealMongoFact(Skip = "AW-F1: the last admin can be retired (UpdatePlayer retired=true answers OK); see docs/integration-tests/admin-api-round-trips.md")]
        public void AW10b_TheLastAdminCannotBeRetired()
        {
            Collection("player").UpdateMany(new BsonDocument(), new BsonDocument("$set", new BsonDocument("roles.admin", false)));
            _core.SeedPlayer("Wsole2", Password, "default.hall");
            var admin = StartAndConnect();
            string token = Login(admin, "Wsole2");
            var retire = admin.UpdatePlayer(PlayerEdit(token, "wsole2", "Wsole2", retired: true));
            Assert.NotEqual(AdminResult.Ok, retire.Result);
            Assert.Equal(AdminRole.Admin, admin.GetSession(new TokenRequest { Token = token }).Role);
            Assert.False(_core.Player("Wsole2").Contains("Retired") && _core.Player("Wsole2")["Retired"].AsBoolean);
        }

        // ---- AW-11: ChangePassword ----

        [RealMongoFact]
        public void AW11_ChangePassword_RefusalsAndTheNewPasswordUsedByLoginAndByTelnet()
        {
            var admin = StartAndConnect();
            _core.SeedPlayer("Wpass", Password, "default.hall");
            string token = Login(admin, "Wpass");
            Func<string, string, string, ChangePasswordReply> change = (current, next, confirm) =>
                admin.ChangePassword(new ChangePasswordRequest { Token = token, CurrentPassword = current, NewPassword = next, ConfirmPassword = confirm });
            Assert.Equal(PasswordChangeOutcome.WrongCurrent, change("not-it", "second-wire-9", "second-wire-9").Outcome);
            Assert.Equal(PasswordChangeOutcome.Mismatch, change(Password, "second-wire-9", "different-9").Outcome);
            Assert.Equal(PasswordChangeOutcome.Same, change(Password, Password, Password).Outcome);
            var tooShort = change(Password, "a", "a");
            Assert.Equal(PasswordChangeOutcome.Invalid, tooShort.Outcome);
            Assert.NotEmpty(tooShort.Message);
            Assert.DoesNotContain("second-wire-9", tooShort.Message);
            Assert.Equal(Password, _core.Player("Wpass")["Password"].AsString);   // nothing was written by the refusals

            var changed = change(Password, "second-wire-9", "second-wire-9");
            Assert.Equal(PasswordChangeOutcome.Changed, changed.Outcome);
            WaitFor(() => _core.Player("Wpass")["Password"].AsString == "second-wire-9");   // the write goes through the persistence worker
            Assert.Equal("second-wire-9", _core.Player("Wpass")["Password"].AsString);
            Assert.Equal(AuthResult.AuthBadCredentials, admin.WebAuthenticate(new WebAuthRequest { Name = "Wpass", Password = Password, RemoteKey = "wire-pw" }).Result);
            Assert.Equal(AuthResult.AuthOk, admin.WebAuthenticate(new WebAuthRequest { Name = "Wpass", Password = "second-wire-9", RemoteKey = "wire-pw" }).Result);
            using (var telnet = new PlayerSession(_core, "Wpass", "second-wire-9")) { Assert.Equal(LoginResult.Success, telnet.Result); telnet.Type("quit"); }
            Assert.DoesNotContain("second-wire-9", string.Join("|", admin.ListAudit(new ListAuditRequest { Token = token, PageSize = 200 }).Items.Select(r => r.OldValue + r.NewValue)));
        }

        // ---- AW-12: the login throttle is per remote key ----

        [RealMongoFact]
        public void AW12_RepeatedBadLogins_ThrottleThatKeyOnlyAndTheThrottledKeyGetsNoTokenEvenWithTheRightPassword()
        {
            var admin = StartAndConnect();
            _core.SeedPlayer("Wthr", Password, "default.hall");
            AuthResult last = AuthResult.AuthOk;
            int attempts = 0;
            for (; attempts < 40; attempts++)
            {
                last = admin.WebAuthenticate(new WebAuthRequest { Name = "Wthr", Password = "wrong-" + attempts, RemoteKey = "wire-throttled" }).Result;
                if (last == AuthResult.AuthThrottled) { break; }
                Assert.Equal(AuthResult.AuthBadCredentials, last);
            }
            _output.WriteLine("throttled after " + attempts + " bad attempts");
            Assert.Equal(AuthResult.AuthThrottled, last);
            var right = admin.WebAuthenticate(new WebAuthRequest { Name = "Wthr", Password = Password, RemoteKey = "wire-throttled" });
            Assert.Equal(AuthResult.AuthThrottled, right.Result);
            Assert.Equal(string.Empty, right.Token);
            Assert.Equal(AuthResult.AuthOk, admin.WebAuthenticate(new WebAuthRequest { Name = "Wthr", Password = Password, RemoteKey = "wire-someone-else" }).Result);
        }

        // ---- AW-13: areas over the wire ----

        [RealMongoFact]
        public void AW13_AreaRoundTrip_CreateUpdateDeleteWithTheRefusals()
        {
            var admin = StartAndConnect();
            _core.SeedPlayer("Warea", Password, "default.hall");
            string token = Login(admin, "Warea");
            Func<string, string, string, SaveAreaRequest> save = (id, name, description) => new SaveAreaRequest { Token = token, Area = new AreaRecord { Id = id, Name = name, Description = description } };

            Assert.Equal(AdminResult.Ok, admin.CreateArea(save("wirearea", "Wire area", "Made over the wire.")).Result);
            var storedArea = Collection("area").Find(new BsonDocument("_id", "wirearea")).FirstOrDefault();
            _output.WriteLine(storedArea?.ToJson() ?? "<no document>");
            Assert.NotNull(storedArea);
            Assert.Equal("Wire area", storedArea["name"].AsString);
            Assert.Equal(AdminResult.AlreadyExists, admin.CreateArea(save("wirearea", "Again", "")).Result);
            Assert.Equal(AdminResult.Invalid, admin.CreateArea(save("Bad Id!", "x", "")).Result);
            Assert.Equal(AdminResult.Ok, admin.UpdateArea(save("wirearea", "Wire area two", "Made over the wire.")).Result);
            Assert.Equal(AdminResult.NoChange, admin.UpdateArea(save("wirearea", "Wire area two", "Made over the wire.")).Result);
            Assert.Equal(AdminResult.NotFound, admin.UpdateArea(save("no_such_area", "x", "")).Result);
            Assert.Equal("Wire area two", Collection("area").Find(new BsonDocument("_id", "wirearea")).First()["name"].AsString);

            // a room in the area makes the delete refused; the default area is never deleted; an empty area is deleted
            Assert.Equal(AdminResult.Ok, admin.CreateRoom(new RoomEditRequest { Token = token, Key = "wirearea.one", ShortDescription = "room one", LongDescription = "Room one.", Area = "wirearea", X = 0, Y = 0, Z = 0 }).Result);
            Assert.Equal(1, admin.GetArea(new AreaIdRequest { Token = token, Id = "wirearea" }).Area.RoomCount);
            var refusedDelete = admin.DeleteArea(new AreaIdRequest { Token = token, Id = "wirearea" });
            Assert.Equal(AdminResult.Refused, refusedDelete.Result);
            Assert.Contains("1 room", refusedDelete.Message);
            Assert.Equal(AdminResult.Refused, admin.DeleteArea(new AreaIdRequest { Token = token, Id = "default" }).Result);
            Assert.NotNull(Collection("area").Find(new BsonDocument("_id", "default")).FirstOrDefault());
            Assert.Equal(AdminResult.Ok, admin.DeleteRoom(new DeleteRoomRequest { Token = token, Key = "wirearea.one" }).Result);
            Assert.Equal(AdminResult.Ok, admin.DeleteArea(new AreaIdRequest { Token = token, Id = "wirearea" }).Result);
            Assert.Null(Collection("area").Find(new BsonDocument("_id", "wirearea")).FirstOrDefault());

            var audit = admin.ListAudit(new ListAuditRequest { Token = token, Entity = "area", EntityId = "wirearea", PageSize = 50 }).Items;
            foreach (var row in audit) { _output.WriteLine(row.Field + ": " + row.OldValue + " -> " + row.NewValue + " applied=" + row.Applied); }
            Assert.Contains(audit, r => r.Field.Contains("create") && r.Applied);
            Assert.Contains(audit, r => r.Field == "name" && r.NewValue.Contains("Wire area two") && r.Applied);
            Assert.Contains(audit, r => r.Field.Contains("delete") && r.Applied);
        }

        // ---- AW-14: a live player is told when an admin changes the room; AW-15 tokens do not survive a core restart ----

        [RealMongoFact]
        public void AW14_AW15_ALivePlayerIsToldOfARoomEdit_AndEveryTokenDiesWithTheCoreProcess()
        {
            var admin = StartAndConnect();
            _core.SeedPlayer("Wedit", Password, "default.hall");
            _core.SeedPlayer("Wwatch", Password, "default.hall", creator: false);
            string token = Login(admin, "Wedit");
            using (var watcher = new PlayerSession(_core, "Wwatch", Password))
            {
                Assert.Equal(LoginResult.Success, watcher.Result);
                var room = admin.GetRoom(new GetRoomRequest { Token = token, Key = "default.hall" }).Room;
                var edit = new RoomEditRequest { Token = token, Key = room.Key, ShortDescription = room.ShortDescription, LongDescription = room.LongDescription + " A wire draught.", Area = room.Area, X = room.X, Y = room.Y, Z = room.Z };
                foreach (var exit in room.Exits) { edit.Exits.Add(exit); }
                Assert.Equal(AdminResult.Ok, admin.UpdateRoom(edit).Result);
                string heard = watcher.Type("look");
                _output.WriteLine(watcher.Everything);
                Assert.Contains("Something feels different", watcher.Everything);
                Assert.Contains("A wire draught.", heard);
                watcher.Type("quit");
            }

            _core.RestartCore(importOnStartup: false);
            var after = _core.ConnectAdmin();
            Assert.Equal(StatusCode.Unauthenticated, CodeOf(() => after.GetSession(new TokenRequest { Token = token })));
            Assert.Equal(AuthResult.AuthOk, after.WebAuthenticate(new WebAuthRequest { Name = "Wedit", Password = Password, RemoteKey = "wire-restart" }).Result);
            Assert.Contains("A wire draught.", _core.Room("default.hall")["LongDescription"].AsString);   // the edit itself survived the restart
        }
    }
}
