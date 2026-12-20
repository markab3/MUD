using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using MUD.Core.Modules;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // The Admin service tests for rooms: list, edit, create, move, delete, the world clock fields, features, behaviors and searches.
    public partial class AdminApiTests
    {
        // ------------------------------------------------------------------ rooms

        [Fact]
        public void ListAndGetRoomReturnDefinitionFields()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.Rooms.Cache["t.hall"].X = 3;
            string token = f.Login("cris");
            GetRoomReply got = f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" });
            Assert.True(got.Found);
            Assert.Equal("room t.hall", got.Room.ShortDescription);
            Assert.True(got.Room.HasX);
            Assert.Equal(3, got.Room.X);
            Assert.False(got.Room.HasY); // unplaced stays unplaced, never 0
            Assert.Equal("t.start", got.Room.Exits.Single().To);
            Assert.False(f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.nowhere" }).Found);
            Assert.Equal(new[] { "t.hall", "t.start" }, f.Api.ListRooms(new TokenRequest { Token = token }).Rooms.Select(r => r.Key).OrderBy(k => k).ToArray());
        }

        [Fact]
        public void UpdatingARoomChangesTheLiveRoomTheStoreAndWritesOneAuditRowPerChangedField()
        {
            var f = new Fixture();
            AdminApiPerson cris = f.AddPlayer("Cris", creator: true);
            var occupant = f.AddPlayer("Pat");
            f.Rooms.Cache["t.hall"].Occupants.Add(occupant);
            string token = f.Login("cris");
            RoomEditRequest edit = Fixture.Edit(token, "t.hall", "a grand hall", "A very long and grand hall.", "t", "north", "t.start");
            edit.X = 4;
            RoomEditReply reply = f.Api.UpdateRoom(edit);

            Assert.Equal(AdminResult.Ok, reply.Result);
            Room live = f.Rooms.Cache["t.hall"];
            Assert.Equal("a grand hall", live.ShortDescription);
            Assert.Equal(4, live.X);
            Assert.Null(live.Y);
            Assert.Equal("north", live.Exits.Single().Name);
            Assert.Equal("a grand hall", f.Rooms.Stored["t.hall"]["ShortDescription"].AsString);
            Assert.Equal("north", f.Rooms.Stored["t.hall"]["Exits"][0]["Name"].AsString);
            Assert.Contains("Something feels different...", occupant.Messages);

            Assert.Equal(new[] { "Exits", "LongDescription", "ShortDescription", "X" }, f.Audit.Rows.Select(r => r.Field).OrderBy(x => x).ToArray());
            Assert.All(f.Audit.Rows, r =>
            {
                Assert.Equal("room", r.Entity);
                Assert.Equal("t.hall", r.EntityId);
                Assert.Equal(cris.Id, r.ActorId);
                Assert.Equal("Cris", r.ActorName);
                Assert.Equal("Creator", r.ActorRole);
                Assert.Equal("web", r.Source);
                Assert.True(f.Audit.Outcomes[r.Id]);
            });
            AuditRecord shortRow = f.Audit.Rows.Single(r => r.Field == "ShortDescription");
            Assert.Equal("room t.hall", shortRow.Old.AsString);
            Assert.Equal("a grand hall", shortRow.New.AsString);
        }

        [Fact]
        public void TwoEditsInARowBothWinBecauseThereIsNoRevisionNumber()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.AddPlayer("Cleo", creator: true);
            string cris = f.Login("cris"), cleo = f.Login("cleo");
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(Fixture.Edit(cris, "t.hall", "first short", "first long", "t", "back", "t.start")).Result);
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(Fixture.Edit(cleo, "t.hall", "second short", "second long", "t", "back", "t.start")).Result);
            Assert.Equal("second short", f.Rooms.Cache["t.hall"].ShortDescription);
            Assert.Equal("second short", f.Rooms.Stored["t.hall"]["ShortDescription"].AsString);
            Assert.False(f.Rooms.Stored["t.hall"].Contains("Rev") && f.Rooms.Stored["t.hall"]["Rev"].AsInt32 != 0);
            // The history of both edits is in the audit.
            Assert.Equal(2, f.Audit.Rows.Count(r => r.Field == "ShortDescription"));
        }

        [Fact]
        public void AnUnchangedRoomIsNoChangeAndWritesNoAudit()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Room hall = f.Rooms.Cache["t.hall"];
            RoomEditRequest same = Fixture.Edit(token, "t.hall", hall.ShortDescription, hall.LongDescription, "t", hall.Exits[0].Name, "t.start");
            Assert.Equal(AdminResult.NoChange, f.Api.UpdateRoom(same).Result);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void InvalidRoomEditsAreRejectedByTheSharedRulesAndChangeNothing()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditReply reply = f.Api.UpdateRoom(Fixture.Edit(token, "t.hall", "", "ok long", "t"));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Contains(reply.Errors, e => e.Field == "Short");
            reply = f.Api.UpdateRoom(Fixture.Edit(token, "t.hall", "ok", "ok", "t", "bad dir1", "t.start"));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Contains(reply.Errors, e => e.Field == "Exits[0].Dir");
            reply = f.Api.UpdateRoom(Fixture.Edit(token, "t.hall", "ok", "ok", "wrong"));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Contains(reply.Errors, e => e.Field == "Area");
            Assert.Equal("room t.hall", f.Rooms.Cache["t.hall"].ShortDescription);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void AnExitToAMissingRoomNeedsConfirmation()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditRequest edit = Fixture.Edit(token, "t.hall", "ok", "ok", "t", "up", "t.missing");
            RoomEditReply reply = f.Api.UpdateRoom(edit);
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Contains(reply.Errors, e => e.Field == "ConfirmDangling");
            edit.ConfirmDangling = true;
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(edit).Result);
        }

        [Fact]
        public void UpdatingAMissingRoomIsNotFound()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Assert.Equal(AdminResult.NotFound, f.Api.UpdateRoom(Fixture.Edit(token, "t.nowhere")).Result);
        }

        [Fact]
        public void IfTheAuditCannotBeWrittenTheEditIsRefusedAndNothingChanges()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            f.Audit.FailInsert = true;
            RoomEditReply reply = f.Api.UpdateRoom(Fixture.Edit(token, "t.hall", "new short", "new long", "t", "back", "t.start"));
            Assert.Equal(AdminResult.AuditFailed, reply.Result);
            Assert.Equal("room t.hall", f.Rooms.Cache["t.hall"].ShortDescription);
            Assert.Equal("room t.hall", f.Rooms.Stored["t.hall"]["ShortDescription"].AsString);
        }

        [Fact]
        public void IfTheDatabaseRefusesTheWriteTheAuditRowsAreMarkedRejectedAndTheLiveRoomIsUntouched()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            f.Rooms.Stored.Remove("t.hall"); // UpdateFields now reports no stored document
            RoomEditReply reply = f.Api.UpdateRoom(Fixture.Edit(token, "t.hall", "new short", "new long", "t", "back", "t.start"));
            Assert.Equal(AdminResult.Failed, reply.Result);
            Assert.Equal("room t.hall", f.Rooms.Cache["t.hall"].ShortDescription);
            Assert.NotEmpty(f.Audit.Rows);
            Assert.All(f.Audit.Rows, r => Assert.False(f.Audit.Outcomes[r.Id]));
        }

        [Fact]
        public void CreatingARoomStoresItCachesItAndAuditsEveryField()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditRequest create = Fixture.Edit(token, "t.cellar", "a cellar", "A damp cellar.", "t", "up", "t.hall");
            create.X = 0;
            RoomEditReply reply = f.Api.CreateRoom(create);
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("t.cellar", reply.Room.Key);
            Assert.NotNull(f.Rooms.Cache["t.cellar"]);
            Assert.Equal("a cellar", f.Rooms.Stored["t.cellar"]["ShortDescription"].AsString);
            Assert.Equal(7, f.Audit.Rows.Count(r => r.EntityId == "t.cellar"));
            Assert.Equal(0, f.Rooms.Cache["t.cellar"].X); // an explicit 0 is a placement, blank is not
            Assert.Null(f.Rooms.Cache["t.cellar"].Y);
        }

        [Fact]
        public void CreatingARoomNeedsAnAuthoredKeyAndRefusesAnExistingOne()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Invalid, f.Api.CreateRoom(Fixture.Edit(token, "cellar", "a cellar", "A cellar.", "")).Result);
            Assert.Equal(AdminResult.Invalid, f.Api.CreateRoom(Fixture.Edit(token, "t.Bad Key", "a cellar", "A cellar.", "t")).Result);
            Assert.Equal(AdminResult.AlreadyExists, f.Api.CreateRoom(Fixture.Edit(token, "t.hall", "x", "y", "t")).Result);
            Assert.False(f.Rooms.Cache.ContainsKey("cellar"));
        }

        [Fact]
        public void DeletingARoomMovesEveryoneToANeighbourStripsExitsToItAndAudits()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            Room cellar = f.AddRoom("t.cellar", "t.hall");
            f.Rooms.Cache["t.hall"].Exits.Add(new Exit { Name = "down", DestinationId = "t.cellar" });
            f.Rooms.Stored["t.hall"] = f.Rooms.Cache["t.hall"].ToBsonDocument();
            cellar.Occupants.Add(pat);
            pat.CurrentLocation = cellar;
            pat.CurrentLocationId = "t.cellar";
            string token = f.Login("cris");

            RoomEditReply reply = f.Api.DeleteRoom(new DeleteRoomRequest { Token = token, Key = "t.cellar" });

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.False(f.Rooms.Stored.ContainsKey("t.cellar"));
            Assert.False(f.Rooms.Cache.ContainsKey("t.cellar"));
            Assert.Equal("t.hall", pat.CurrentLocationId);
            Assert.Contains(pat, f.Rooms.Cache["t.hall"].Occupants);
            Assert.Contains(pat.Messages, m => m.Contains("A sudden draft of magical wind deposits"));
            Assert.DoesNotContain(f.Rooms.Cache["t.hall"].Exits, e => e.DestinationId == "t.cellar");
            Assert.DoesNotContain(f.Rooms.Stored["t.hall"]["Exits"].AsBsonArray, e => e["DestinationId"].AsString == "t.cellar");
            Assert.Equal(7, f.Audit.Rows.Count(r => r.EntityId == "t.cellar"));
            Assert.Single(f.Audit.Rows.Where(r => r.EntityId == "t.hall" && r.Field == "Exits"));
            Assert.All(f.Audit.Rows, r => Assert.True(f.Audit.Outcomes[r.Id]));
        }

        [Fact]
        public void TheAdminApiStillSeesAHiddenOccupantWhenItMovesEveryoneOutOfADeletedRoom()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            Room cellar = f.AddRoom("t.cellar", "t.hall");
            cellar.Occupants.Add(pat);
            pat.CurrentLocation = cellar;
            pat.CurrentLocationId = "t.cellar";
            pat.Hide();
            string token = f.Login("cris");

            Assert.Equal(AdminResult.Ok, f.Api.DeleteRoom(new DeleteRoomRequest { Token = token, Key = "t.cellar" }).Result);

            Assert.Contains(pat, f.Rooms.Cache["t.hall"].Occupants); // hidden is a view rule, not a removal from the room
            Assert.Equal("t.hall", pat.CurrentLocationId);
        }

        [Fact]
        public void TheDefaultRoomIsNeverDeletedAndAMissingDefaultSettingRefusesDeletes()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditReply reply = f.Api.DeleteRoom(new DeleteRoomRequest { Token = token, Key = "t.start" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(AdminApi.DefaultRoomCannotBeDeletedMessage, reply.Message);
            Assert.True(f.Rooms.Stored.ContainsKey("t.start"));

            f.Host.StartRoomKey = null;
            Assert.Equal(AdminResult.Refused, f.Api.DeleteRoom(new DeleteRoomRequest { Token = token, Key = "t.hall" }).Result);
            Assert.True(f.Rooms.Stored.ContainsKey("t.hall"));
        }

        [Fact]
        public void ARoomWithNowhereToSendItsContentsIsNotDeleted()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.Rooms.Cache.Remove("t.start");
            f.Rooms.Stored.Remove("t.start"); // no default room, and the island has no exit
            f.AddRoom("t.island");
            string token = f.Login("cris");
            RoomEditReply reply = f.Api.DeleteRoom(new DeleteRoomRequest { Token = token, Key = "t.island" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(AdminApi.NothingCouldBeMovedMessage, reply.Message);
            Assert.True(f.Rooms.Stored.ContainsKey("t.island"));
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void DeletingAMissingRoomIsNotFound()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Assert.Equal(AdminResult.NotFound, f.Api.DeleteRoom(new DeleteRoomRequest { Token = token, Key = "t.nowhere" }).Result);
        }

        // ------------------------------------------------------------------ move

        [Fact]
        public void MovingARoomRekeysItAndRepointsExitsPlayersAndContents()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.AddRoom("t.cellar", "t.hall");
            f.Rooms.Cache["t.hall"].Exits.Add(new Exit { Name = "down", DestinationId = "t.cellar" });
            f.Rooms.Stored["t.hall"] = f.Rooms.Cache["t.hall"].ToBsonDocument();
            AdminApiPerson pat = f.AddPlayer("Pat");
            Room cellar = f.Rooms.Cache["t.cellar"];
            cellar.Occupants.Add(pat);
            pat.CurrentLocation = cellar;
            pat.CurrentLocationId = "t.cellar";
            AdminApiPerson away = f.AddPlayer("Away");
            away.CurrentLocationId = "t.cellar";
            string token = f.Login("cris");

            RoomEditReply reply = f.Api.MoveRoom(new MoveRoomRequest { Token = token, Key = "t.cellar", NewArea = "u", NewLocalKey = "vault" });

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("u.vault", reply.Room.Key);
            Assert.Equal("u", reply.Room.Area);
            Assert.False(f.Rooms.Stored.ContainsKey("t.cellar"));
            Assert.True(f.Rooms.Stored.ContainsKey("u.vault"));
            Assert.Contains(f.Rooms.Cache["t.hall"].Exits, e => e.DestinationId == "u.vault");
            Assert.DoesNotContain(f.Rooms.Cache["t.hall"].Exits, e => e.DestinationId == "t.cellar");
            Assert.Equal("u.vault", pat.CurrentLocationId);
            Assert.Contains(pat, f.Rooms.Cache["u.vault"].Occupants);
            Assert.Equal("u.vault", away.CurrentLocationId);
            Assert.Contains(f.Audit.Rows, r => r.EntityId == "t.cellar" && r.Field == "Key" && r.Applied);
            Assert.All(f.Audit.Rows, r => Assert.True(f.Audit.Outcomes[r.Id]));
        }

        [Fact]
        public void MovingOntoAnExistingKeyOrTheDefaultRoomIsRefused()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Assert.Equal(AdminResult.AlreadyExists, f.Api.MoveRoom(new MoveRoomRequest { Token = token, Key = "t.hall", NewArea = "t", NewLocalKey = "start" }).Result);
            RoomEditReply start = f.Api.MoveRoom(new MoveRoomRequest { Token = token, Key = "t.start", NewArea = "u", NewLocalKey = "x" });
            Assert.Equal(AdminResult.Refused, start.Result);
            Assert.Equal(AdminApi.DefaultRoomCannotBeMovedMessage, start.Message);
            Assert.True(f.Rooms.Stored.ContainsKey("t.start"));
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void MoveValidatesTheNewKeyAndReportsMissingRoomsAndNoChange()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Invalid, f.Api.MoveRoom(new MoveRoomRequest { Token = token, Key = "t.hall", NewArea = "Bad Area", NewLocalKey = "x" }).Result);
            Assert.Equal(AdminResult.Invalid, f.Api.MoveRoom(new MoveRoomRequest { Token = token, Key = "t.hall", NewArea = "u", NewLocalKey = "a.b" }).Result);
            Assert.Equal(AdminResult.NotFound, f.Api.MoveRoom(new MoveRoomRequest { Token = token, Key = "t.nowhere", NewArea = "u", NewLocalKey = "x" }).Result);
            Assert.Equal(AdminResult.NoChange, f.Api.MoveRoom(new MoveRoomRequest { Token = token, Key = "t.hall", NewArea = "t", NewLocalKey = "hall" }).Result);
            Assert.True(f.Rooms.Stored.ContainsKey("t.hall"));
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void MoveNeedsACreatorAndAnAuditRow()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.AddPlayer("Pat");
            string player = f.Login("pat");
            Refused(() => f.Api.MoveRoom(new MoveRoomRequest { Token = player, Key = "t.hall", NewArea = "u", NewLocalKey = "x" }));
            string token = f.Login("cris");
            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.MoveRoom(new MoveRoomRequest { Token = token, Key = "t.hall", NewArea = "u", NewLocalKey = "x" }).Result);
            Assert.True(f.Rooms.Stored.ContainsKey("t.hall"));
            Assert.False(f.Rooms.Stored.ContainsKey("u.x"));
        }

        // ---- room features (card: Admin API room features)

        private static RoomFeature Feat(string shortText, string longText = "a long text", string roomLine = "", params string[] handles)
        {
            var f = new RoomFeature { Short = shortText, Long = longText, RoomLine = roomLine };
            f.Handles.AddRange(handles);
            return f;
        }

        private static RoomEditRequest WithFeatures(Fixture f, string token, params RoomFeature[] features)
        {
            Room hall = f.Rooms.Cache["t.hall"];
            RoomEditRequest request = Fixture.Edit(token, "t.hall", hall.ShortDescription, hall.LongDescription, "t", hall.Exits[0].Name, "t.start");
            request.FeaturesPresent = true;
            request.Features.AddRange(features);
            return request;
        }

        // ---- the world clock fields: outside, night description, sunset and sunrise texts ----

        [Fact]
        public void TheRoomRecordCarriesTheOutsideFlagTheNightTextsAndTheMessages()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            Room hall = f.Rooms.Cache["t.hall"];
            hall.Outside = true;
            hall.NightDescription = "A dark hall.";
            hall.SunsetMessage = "Dusk.";
            hall.SunriseMessage = "Dawn.";
            hall.Features.Add(new Feature { Id = "t.hall#a table", ShortDescription = "a table", LongDescription = "A table.", NightDescription = "A dim table." });
            string token = f.Login("cris");
            RoomDetail got = f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room;
            Assert.True(got.Outside);
            Assert.Equal("A dark hall.", got.NightDescription);
            Assert.Equal("Dusk.", got.SunsetMessage);
            Assert.Equal("Dawn.", got.SunriseMessage);
            Assert.Equal("A dim table.", got.Features.Single().NightDescription);
            Assert.False(f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.start" }).Room.Outside);
        }

        [Fact]
        public void UpdatingARoomSetsAndClearsTheFlagAndTheTexts_StoredAndLive_WithOneAuditRowEach()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditRequest edit = WithFeatures(f, token);
            edit.FeaturesPresent = false;
            edit.Outside = true;
            edit.NightDescription = "A dark hall.";
            edit.SunsetMessage = "Dusk.";
            edit.SunriseMessage = "Dawn.";
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(edit).Result);

            Room live = f.Rooms.Cache["t.hall"];
            Assert.True(live.Outside);
            Assert.Equal("A dark hall.", live.NightDescription);
            Assert.Equal("Dusk.", live.SunsetMessage);
            Assert.Equal("Dawn.", live.SunriseMessage);
            Assert.True(f.Rooms.Stored["t.hall"]["Outside"].AsBoolean);
            Assert.Equal("A dark hall.", f.Rooms.Stored["t.hall"]["NightDescription"].AsString);
            Assert.Equal(new[] { "NightDescription", "Outside", "SunriseMessage", "SunsetMessage" }, f.Audit.Rows.Select(r => r.Field).OrderBy(x => x).ToArray());

            // Empty clears the three texts, false clears the flag.
            RoomEditRequest clear = WithFeatures(f, token);
            clear.FeaturesPresent = false;
            clear.Outside = false;
            clear.NightDescription = "";
            clear.SunsetMessage = "";
            clear.SunriseMessage = "";
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(clear).Result);
            Assert.False(live.Outside);
            Assert.Null(live.NightDescription);
            Assert.Null(live.SunsetMessage);
            Assert.Null(live.SunriseMessage);
            Assert.True(f.Rooms.Stored["t.hall"]["NightDescription"].IsBsonNull);
        }

        [Fact]
        public void ACallerThatDoesNotSendTheNewFieldsLeavesThemAlone()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            Room hall = f.Rooms.Cache["t.hall"];
            hall.Outside = true;
            hall.NightDescription = "A dark hall.";
            hall.SunsetMessage = "Dusk.";
            string token = f.Login("cris");
            RoomEditRequest edit = WithFeatures(f, token);
            edit.ShortDescription = "a new short";
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(edit).Result);
            Assert.True(hall.Outside);
            Assert.Equal("A dark hall.", hall.NightDescription);
            Assert.Equal("Dusk.", hall.SunsetMessage);
        }

        [Fact]
        public void ANightDescriptionOverTheLongLimitIsRefusedWithTheLongRuleAndNothingIsChanged()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditRequest edit = WithFeatures(f, token);
            edit.NightDescription = new string('x', RoomRules.MaxLong + 1);
            RoomEditReply reply = f.Api.UpdateRoom(edit);
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Contains(reply.Errors, e => e.Field == "NightDescription");
            Assert.Null(f.Rooms.Cache["t.hall"].NightDescription);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void ANewRoomCanBeCreatedOutsideWithNightTexts()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditRequest create = Fixture.Edit(token, "t.glade", "a glade", "A glade.", "t");
            create.Outside = true;
            create.NightDescription = "A dark glade.";
            Assert.Equal(AdminResult.Ok, f.Api.CreateRoom(create).Result);
            Assert.True(f.Rooms.Stored["t.glade"]["Outside"].AsBoolean);
            Assert.Equal("A dark glade.", f.Rooms.Stored["t.glade"]["NightDescription"].AsString);
        }

        [Fact]
        public void TheRoomRecordCarriesTheLight_120WhenNothingIsStored()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.Rooms.Cache["t.hall"].Light = 7;
            string token = f.Login("cris");
            Assert.Equal(7, f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room.Light);
            Assert.Equal(120, f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.start" }).Room.Light);
        }

        [Fact]
        public void UpdatingARoomSetsTheLightStoredAndLive_WithOneAuditRow_AndALeftOutLightChangesNothing()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditRequest edit = WithFeatures(f, token);
            edit.FeaturesPresent = false;
            edit.Light = 255;
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(edit).Result);
            Assert.Equal(255, f.Rooms.Cache["t.hall"].Light);
            Assert.Equal(255, f.Rooms.Stored["t.hall"]["Light"].ToInt32());
            Assert.Equal(new[] { "Light" }, f.Audit.Rows.Select(r => r.Field).ToArray());

            RoomEditRequest none = WithFeatures(f, token);
            none.FeaturesPresent = false;
            Assert.Equal(AdminResult.NoChange, f.Api.UpdateRoom(none).Result);
            Assert.Equal(255, f.Rooms.Cache["t.hall"].Light);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(256)]
        public void ALightOutside0To255IsRefusedWithAPlainSentence_AndNothingChanges(int light)
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditRequest edit = WithFeatures(f, token);
            edit.FeaturesPresent = false;
            edit.Light = light;
            RoomEditReply reply = f.Api.UpdateRoom(edit);
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal("Light", reply.Errors.Single().Field);
            Assert.Equal("Light level must be a whole number from 0 to 255.", reply.Errors.Single().Message);
            Assert.Equal(120, f.Rooms.Cache["t.hall"].Light);
        }

        [Fact]
        public void ANewRoomIsCreatedWithTheSentLight_OrWith120()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomEditRequest dim = Fixture.Edit(token, "t.cave", "a cave", "A cave.", "t");
            dim.Light = 5;
            Assert.Equal(AdminResult.Ok, f.Api.CreateRoom(dim).Result);
            Assert.Equal(5, f.Rooms.Stored["t.cave"]["Light"].ToInt32());
            Assert.Equal(AdminResult.Ok, f.Api.CreateRoom(Fixture.Edit(token, "t.plain", "a plain", "A plain.", "t")).Result);
            Assert.False(f.Rooms.Stored["t.plain"].Contains("Light"));
        }

        [Fact]
        public void AFeaturesNightDescriptionIsSavedStoredAndLive_AndOverTheLimitIsRefused()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            RoomFeature table = Feat("a table", "A table.", "", "table");
            table.NightDescription = "A dim table.";
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token, table)).Result);
            Assert.Equal("A dim table.", f.Rooms.Cache["t.hall"].Features.Single().NightDescription);
            Assert.Equal("A dim table.", f.Rooms.Stored["t.hall"]["Features"][0]["NightDescription"].AsString);

            RoomFeature tooLong = Feat("a table", "A table.", "", "table");
            tooLong.NightDescription = new string('x', RoomRules.MaxLong + 1);
            RoomEditReply reply = f.Api.UpdateRoom(WithFeatures(f, token, tooLong));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Contains(reply.Errors, e => e.Field == "Features[0].NightDescription");

            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token, Feat("a table", "A table.", "", "table"))).Result);
            Assert.Null(f.Rooms.Cache["t.hall"].Features.Single().NightDescription);
        }

        private static Feature LiveFeature(string shortText, string roomLine = null, params string[] handles)
        {
            return new Feature { Id = "t.hall#" + shortText.ToLowerInvariant(), ShortDescription = shortText, LongDescription = "long " + shortText, RoomLine = roomLine, Handles = handles.ToList() };
        }

        [Fact]
        public void FeaturesCanBeAddedEditedRemovedAndReordered()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Room hall = f.Rooms.Cache["t.hall"];

            // add (an empty room_line is stored as null)
            RoomEditReply added = f.Api.UpdateRoom(WithFeatures(f, token, Feat("a table", "A table.", "", "table"), Feat("a statue", "A statue.", "A statue stands here.", "statue")));
            Assert.Equal(AdminResult.Ok, added.Result);
            Assert.Equal(new[] { "a table", "a statue" }, hall.Features.Select(x => x.ShortDescription).ToArray());
            Assert.Null(hall.Features[0].RoomLine);
            Assert.Equal("A statue stands here.", hall.Features[1].RoomLine);
            Assert.Equal(new[] { "table" }, hall.Features[0].Handles.ToArray());
            Assert.Equal(new[] { "a table", "a statue" }, added.Room.Features.Select(x => x.Short).ToArray());
            Assert.Equal(2, f.Rooms.Stored["t.hall"]["Features"].AsBsonArray.Count);
            Assert.True(f.Rooms.Stored["t.hall"]["Features"][0]["RoomLine"].IsBsonNull);

            // edit (matched case-insensitively by short, so the live object is kept)
            Feature tableObject = hall.Features[0];
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token, Feat("A TABLE", "A big table.", "", "table", "desk"), Feat("a statue", "A statue.", "A statue stands here.", "statue"))).Result);
            Assert.Same(tableObject, hall.Features[0]);
            Assert.Equal("A big table.", hall.Features[0].LongDescription);
            Assert.Equal(new[] { "table", "desk" }, hall.Features[0].Handles.ToArray());

            // reorder
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token, Feat("a statue", "A statue.", "A statue stands here.", "statue"), Feat("A TABLE", "A big table.", "", "table", "desk"))).Result);
            Assert.Equal(new[] { "a statue", "A TABLE" }, hall.Features.Select(x => x.ShortDescription).ToArray());
            Assert.Equal("a statue", f.Rooms.Stored["t.hall"]["Features"][0]["ShortDescription"].AsString);

            // remove one, then all (present with an empty list)
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token, Feat("a statue", "A statue.", "A statue stands here.", "statue"))).Result);
            Assert.Single(hall.Features);
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token)).Result);
            Assert.Empty(hall.Features);
            Assert.Empty(f.Rooms.Stored["t.hall"]["Features"].AsBsonArray);
        }

        [Fact]
        public void AFeatureEditNeverTouchesItemsOrOccupantsAndAuditsOldAndNew()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            Room hall = f.Rooms.Cache["t.hall"];
            hall.Occupants.Add(pat);
            hall.Items.Add(new InventoryItem());
            string token = f.Login("cris");

            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token, Feat("a table", "A table.", "", "table"))).Result);
            Assert.Single(hall.Occupants);
            Assert.Single(hall.Items);
            Assert.Contains("Something feels different...", pat.Messages);

            AuditRecord row = f.Audit.Rows.Single();
            Assert.Equal("Features", row.Field);
            Assert.Equal("room", row.Entity);
            Assert.Equal("t.hall", row.EntityId);
            Assert.True(row.Old.IsBsonArray && row.Old.AsBsonArray.Count == 0);
            Assert.Equal("a table", row.New[0]["Short"].AsString);
            Assert.True(f.Audit.Outcomes[row.Id]);

            // a second edit records the old list too
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token, Feat("a table", "A new table.", "", "table"))).Result);
            AuditRecord second = f.Audit.Rows.Last();
            Assert.Equal("A table.", second.Old[0]["Long"].AsString);
            Assert.Equal("A new table.", second.New[0]["Long"].AsString);
        }

        [Fact]
        public void ANoOpFeatureListIsNoChange()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token, Feat("a table", "A table.", "", "table"))).Result);
            int rows = f.Audit.Rows.Count;
            Assert.Equal(AdminResult.NoChange, f.Api.UpdateRoom(WithFeatures(f, token, Feat("a table", "A table.", "", "table"))).Result);
            Assert.Equal(rows, f.Audit.Rows.Count);
        }

        [Fact]
        public void AnOlderCallerThatSendsNoFeaturesLeavesThemUnchanged()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            Room hall = f.Rooms.Cache["t.hall"];
            hall.Features.Add(LiveFeature("a table", "A table here.", "table"));
            f.Rooms.Stored["t.hall"] = hall.ToBsonDocument();
            string token = f.Login("cris");

            RoomEditRequest request = Fixture.Edit(token, "t.hall", "a grand hall", hall.LongDescription, "t", hall.Exits[0].Name, "t.start");
            Assert.False(request.FeaturesPresent);
            RoomEditReply reply = f.Api.UpdateRoom(request);
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("a table", hall.Features.Single().ShortDescription);
            Assert.Single(f.Rooms.Stored["t.hall"]["Features"].AsBsonArray);
            Assert.DoesNotContain(f.Audit.Rows, r => r.Field == "Features");
            Assert.Equal("a table", reply.Room.Features.Single().Short);
        }

        [Fact]
        public void FeatureBehaviorAndComponentConfigSurvivesAnEditByShort()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            Room hall = f.Rooms.Cache["t.hall"];
            Feature storm = LiveFeature("a wall of sand", "Sand swirls.", "sand");
            storm.SetComponent("desert.storm", new BsonDocument("endsAt", 99));
            hall.Features.Add(storm);
            f.Rooms.Stored["t.hall"] = hall.ToBsonDocument();
            string token = f.Login("cris");

            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token, Feat("A Table", "A table.", "", "table"), Feat("a wall of sand", "Sand, edited.", "Sand swirls.", "sand", "wall"))).Result);
            Assert.Same(storm, hall.Features[1]);
            Assert.Equal(99, hall.Features[1].Components["desert"]["storm"]["endsAt"].AsInt32);
            Assert.Equal("Sand, edited.", hall.Features[1].LongDescription);
            BsonDocument stored = f.Rooms.Stored["t.hall"]["Features"][1].AsBsonDocument;
            Assert.Equal(99, stored["components"]["desert"]["storm"]["endsAt"].AsInt32);
            Assert.Equal("Sand, edited.", stored["LongDescription"].AsString);
            Assert.Equal("t.hall#a wall of sand", stored["_id"].ToString());
        }

        [Fact]
        public void InvalidFeaturesAreRefusedWithFieldErrorsAndChangeNothing()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Room hall = f.Rooms.Cache["t.hall"];

            var cases = new Dictionary<string, RoomFeature[]>
            {
                ["Features[0].Short"] = new[] { Feat("", "long") },
                ["Features[0].Long"] = new[] { Feat("a table", "  ") },
                ["Features[0].RoomLine"] = new[] { Feat("a table", "long", new string('x', 4001)) },
                ["Features[0].Handles"] = new[] { Feat("a table", "long", "", "") },
                ["Features"] = new[] { Feat("a table"), Feat("A TABLE") }
            };
            foreach (var pair in cases)
            {
                RoomEditReply reply = f.Api.UpdateRoom(WithFeatures(f, token, pair.Value));
                Assert.Equal(AdminResult.Invalid, reply.Result);
                Assert.Contains(reply.Errors, e => e.Field == pair.Key);
            }
            RoomFeature tooLong = Feat(new string('s', 101));
            Assert.Equal(AdminResult.Invalid, f.Api.UpdateRoom(WithFeatures(f, token, tooLong)).Result);
            Assert.Empty(hall.Features);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void FeatureTextIsNormalisedAndTrailingWhitespaceIsDropped()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(WithFeatures(f, token, Feat("a table  ", "Line one.  \r\nLine two.  \r\n", "   ", "table"))).Result);
            Feature table = f.Rooms.Cache["t.hall"].Features.Single();
            Assert.Equal("a table", table.ShortDescription);
            Assert.Equal("Line one.\nLine two.", table.LongDescription);
            Assert.Null(table.RoomLine);
        }

        [Fact]
        public void GetRoomAndListRoomsCarryTheFeatures()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.Rooms.Cache["t.hall"].Features.Add(LiveFeature("a table", "Here.", "table"));
            f.Rooms.Stored["t.hall"] = f.Rooms.Cache["t.hall"].ToBsonDocument();
            string token = f.Login("cris");
            Assert.Equal("a table", f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room.Features.Single().Short);
            Assert.Equal("Here.", f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room.Features.Single().RoomLine);
            Assert.Equal("table", f.Api.ListRooms(new TokenRequest { Token = token }).Rooms.Single(r => r.Key == "t.hall").Features.Single().Handles.Single());
        }

        private static void AddBehaviorsAndSearch(Fixture f)
        {
            Room hall = f.Rooms.Cache["t.hall"];
            hall.Behaviors.Add(new MUD.Core.Behaviors.BehaviorRef("room.entered", "desert", "Trap", 3, new BsonDocument { { "damage", 5 }, { "name", "a \"quoted\" \u00e9" }, { "tags", new BsonArray { "a", 1.5 } } }));
            hall.Behaviors.Add(new MUD.Core.Behaviors.BehaviorRef("room.tick", "desert", "Plain"));
            hall.Search.Entries.Add(new MUD.Core.Components.SearchEntry { EntryId = "table", Target = "table", RefreshMilliseconds = 60000, Reward = new InventoryItem { ShortDescription = "a coin", LongDescription = "secret reward detail" } });
            hall.Search.Entries.Add(new MUD.Core.Components.SearchEntry { EntryId = "rug", Target = "rug", RefreshMilliseconds = 5 });
            f.Rooms.Stored["t.hall"] = hall.ToBsonDocument();
        }

        private static void AssertBehaviorsAndSearch(RoomDetail room)
        {
            Assert.Equal(2, room.Behaviors.Count);
            Assert.Equal("room.entered", room.Behaviors[0].Hook);
            Assert.Equal("desert", room.Behaviors[0].Module);
            Assert.Equal("Trap", room.Behaviors[0].Type);
            Assert.Equal(3, room.Behaviors[0].Priority);
            Assert.Equal("{\"damage\":5,\"name\":\"a \\u0022quoted\\u0022 \\u00E9\",\"tags\":[\"a\",1.5]}", room.Behaviors[0].ConfigJson);
            Assert.Equal("room.tick", room.Behaviors[1].Hook);
            Assert.Equal("{}", room.Behaviors[1].ConfigJson);
            Assert.Equal(2, room.Searches.Count);
            Assert.Equal(("table", "table", 60000, "a coin"), (room.Searches[0].Id, room.Searches[0].Target, room.Searches[0].RefreshMs, room.Searches[0].RewardShort));
            Assert.Equal(("rug", "rug", 5, ""), (room.Searches[1].Id, room.Searches[1].Target, room.Searches[1].RefreshMs, room.Searches[1].RewardShort));
            Assert.DoesNotContain("secret", room.ToString());
        }

        [Fact]
        public void GetRoomAndListRoomsCarryTheBehaviorsAndSearchEntriesFromALiveRoom()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AddBehaviorsAndSearch(f);
            string token = f.Login("cris");
            AssertBehaviorsAndSearch(f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room);
            AssertBehaviorsAndSearch(f.Api.ListRooms(new TokenRequest { Token = token }).Rooms.Single(r => r.Key == "t.hall"));
            RoomDetail start = f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.start" }).Room;
            Assert.Empty(start.Behaviors);
            Assert.Empty(start.Searches);
        }

        [Fact]
        public void ListRoomsCarriesTheBehaviorsAndSearchEntriesFromAStoredDocument()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AddBehaviorsAndSearch(f);
            f.Rooms.Cache.Remove("t.hall"); // not loaded: ListRooms reads the stored document
            string token = f.Login("cris");
            AssertBehaviorsAndSearch(f.Api.ListRooms(new TokenRequest { Token = token }).Rooms.Single(r => r.Key == "t.hall"));
        }

        [Fact]
        public void ARoomWithoutTheCreatorRoleCannotReadBehaviors()
        {
            var f = new Fixture();
            f.AddPlayer("Pat");
            AddBehaviorsAndSearch(f);
            string token = f.Login("pat");
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.ListRooms(new TokenRequest { Token = token })).Failure);
        }

        private static void AddDiscoverySearches(Fixture f)
        {
            Room hall = f.Rooms.Cache["t.hall"];
            hall.Search.Entries.Add(new MUD.Core.Components.SearchEntry { EntryId = "floor", Target = "floor", RefreshMilliseconds = 600000, Discovery = new MUD.Core.Components.SearchDiscovery { FlagId = "hidden_button", Found = "You press a button.", Again = "Nothing new." } });
            hall.Search.Entries.Add(new MUD.Core.Components.SearchEntry { EntryId = "chest", Target = "chest", RefreshMilliseconds = 1000, Reward = new InventoryItem { ShortDescription = "a key" }, Discovery = new MUD.Core.Components.SearchDiscovery { FlagId = "chest_seen" } });
            f.Rooms.Stored["t.hall"] = hall.ToBsonDocument();
        }

        private static void AssertDiscoverySearches(RoomDetail room)
        {
            Assert.Equal(2, room.Searches.Count);
            RoomSearchEntry floor = room.Searches[0];
            Assert.Equal(("floor", "floor", 600000, ""), (floor.Id, floor.Target, floor.RefreshMs, floor.RewardShort));
            Assert.Equal(("hidden_button", "You press a button.", "Nothing new."), (floor.Discovery.Id, floor.Discovery.Found, floor.Discovery.Again));
            RoomSearchEntry chest = room.Searches[1];
            Assert.Equal("a key", chest.RewardShort);
            Assert.Equal(("chest_seen", "", ""), (chest.Discovery.Id, chest.Discovery.Found, chest.Discovery.Again));
        }

        [Fact]
        public void SearchEntriesCarryTheirDiscoveryFromALiveRoomAndAStoredDocument()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AddDiscoverySearches(f);
            string token = f.Login("cris");
            AssertDiscoverySearches(f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room);
            AssertDiscoverySearches(f.Api.ListRooms(new TokenRequest { Token = token }).Rooms.Single(r => r.Key == "t.hall"));
        }

        [Fact]
        public void EntriesWithoutADiscoveryLeaveItUnset()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AddBehaviorsAndSearch(f);
            RoomDetail room = f.Api.GetRoom(new GetRoomRequest { Token = f.Login("cris"), Key = "t.hall" }).Room;
            Assert.All(room.Searches, s => Assert.Null(s.Discovery));
        }

        [Fact]
        public void UpdateRoomKeepsDiscoverySearchEntries()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AddDiscoverySearches(f);
            Room hall = f.Rooms.Cache["t.hall"];
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(Fixture.Edit(token, "t.hall", "edited short", hall.LongDescription, "t", hall.Exits[0].Name, "t.start")).Result);
            AssertDiscoverySearches(f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room);
            Assert.Equal("hidden_button", f.Rooms.Stored["t.hall"]["search"]["entries"][0]["discovery"]["id"].AsString);
        }

        [Fact]
        public void UpdateRoomIgnoresSentBehaviorsAndSearchesAndKeepsTheStoredOnes()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            AddBehaviorsAndSearch(f);
            Room hall = f.Rooms.Cache["t.hall"];
            string token = f.Login("cris");
            RoomEditRequest request = Fixture.Edit(token, "t.hall", "edited short", hall.LongDescription, "t", hall.Exits[0].Name, "t.start");
            // The request message has no behaviors or searches field; the web form sends the whole room, so only the editable fields count.
            Assert.Equal(AdminResult.Ok, f.Api.UpdateRoom(request).Result);

            Assert.Equal("edited short", hall.ShortDescription);
            Assert.Equal(2, hall.Behaviors.Count);
            Assert.Equal(2, hall.Search.Entries.Count);
            BsonDocument stored = f.Rooms.Stored["t.hall"];
            Assert.Equal(2, stored["behaviors"].AsBsonArray.Count);
            Assert.Equal(5, stored["behaviors"][0]["config"]["damage"].AsInt32);
            Assert.Equal(2, stored["search"]["entries"].AsBsonArray.Count);
            RoomDetail after = f.Api.GetRoom(new GetRoomRequest { Token = token, Key = "t.hall" }).Room;
            AssertBehaviorsAndSearch(after);
            Assert.DoesNotContain(f.Audit.Rows, r => r.Field != null && (r.Field.Contains("ehavior") || r.Field.Contains("earch")));
        }

        [Fact]
        public void ACallerWithoutTheCreatorRoleCannotEditFeatures()
        {
            var f = new Fixture();
            f.AddPlayer("Pat");
            string token = f.Login("pat");
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.UpdateRoom(WithFeatures(f, token, Feat("a table")))).Failure);
            Assert.Empty(f.Rooms.Cache["t.hall"].Features);
        }
    }
}
