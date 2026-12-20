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
    // The Admin service tests for module listing, logs, start, stop, restart and hand-over.
    public partial class AdminApiTests
    {
        // ------------------------------------------------------------------ modules

        private static Fixture ModuleFixture(out string anonymous, out string player, out string creator, out string admin)
        {
            var f = new Fixture();
            f.AddPlayer("Pat");
            f.AddPlayer("Cris", creator: true);
            f.AddPlayer("Adam", admin: true);
            f.Modules.Add("alpha", ModuleState.Ready)
                .Add("beta", ModuleState.Stopped)
                .Add("core-ish", ModuleState.Connected, required: true)
                .Add("broken", ModuleState.Failed, detail: "the process exited (exit code 1)")
                .Add("old", ModuleState.Stopped, problem: "contract version mismatch");
            anonymous = "no-such-token";
            player = f.Login("pat");
            creator = f.Login("cris");
            admin = f.Login("adam");
            return f;
        }

        [Fact]
        public void ListModulesIncludesStoppedAndNeverStartedModulesWithDerivedRunning()
        {
            Fixture f = ModuleFixture(out _, out _, out string creator, out _);
            ListModulesReply reply = f.Api.ListModules(new TokenRequest { Token = creator });
            Assert.Equal(new[] { "alpha", "beta", "core-ish", "broken", "old" }, reply.Modules.Select(m => m.Name).ToArray());
            Assert.True(reply.Modules.Single(m => m.Name == "alpha").Running);
            Assert.True(reply.Modules.Single(m => m.Name == "core-ish").Running);
            Assert.True(reply.Modules.Single(m => m.Name == "core-ish").Required);
            ModuleInfo beta = reply.Modules.Single(m => m.Name == "beta");
            Assert.False(beta.Running);
            Assert.Equal(ModuleRunState.Stopped, beta.State);
            Assert.Equal("1.0", beta.Version);
            ModuleInfo broken = reply.Modules.Single(m => m.Name == "broken");
            Assert.False(broken.Running);
            Assert.Equal(ModuleRunState.Failed, broken.State);
            Assert.Equal("the process exited (exit code 1)", broken.LastFailure);
            Assert.Equal("contract version mismatch", reply.Modules.Single(m => m.Name == "old").LastFailure);
        }

        [Fact]
        public void ListModulesIsEmptyWhenTheSupervisorIsNotRunning()
        {
            Fixture f = ModuleFixture(out _, out _, out string creator, out _);
            f.Modules.Running = false;
            Assert.Empty(f.Api.ListModules(new TokenRequest { Token = creator }).Modules);
        }

        private static ModuleLog FillLog(Fixture f, string name, int lines, string text = "line")
        {
            var log = new ModuleLog(1000);
            for (int i = 1; i <= lines; i++) { log.Append(i % 2 == 0 ? ModuleLogSource.Err : ModuleLogSource.Out, text + " " + i); }
            f.Modules.Logs[name] = log;
            return log;
        }

        [Fact]
        public void GetModuleLogAnswersTheNewestLinesOldestFirst_WithIdsSourcesAndTimes()
        {
            Fixture f = ModuleFixture(out _, out _, out string creator, out _);
            FillLog(f, "alpha", 300);
            ModuleLogReply reply = f.Api.GetModuleLog(new ModuleLogRequest { Token = creator, Name = "alpha" });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(200, reply.Lines.Count);                    // the default
            Assert.Equal(101, reply.Lines[0].Id);
            Assert.Equal(300, reply.Lines[199].Id);
            Assert.Equal("out", reply.Lines[0].Source);
            Assert.Equal("err", reply.Lines[1].Source);
            Assert.Equal("line 101", reply.Lines[0].Text);
            Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$", reply.Lines[0].Time);
            Assert.True(reply.HasOlder);
        }

        [Fact]
        public void GetModuleLogSinceAnIdAnswersOnlyWhatCameAfter_AndNothingWhenCaughtUp()
        {
            Fixture f = ModuleFixture(out _, out _, out string creator, out _);
            ModuleLog log = FillLog(f, "alpha", 10);
            ModuleLogReply reply = f.Api.GetModuleLog(new ModuleLogRequest { Token = creator, Name = "alpha", SinceId = 7 });
            Assert.Equal(new long[] { 8, 9, 10 }, reply.Lines.Select(l => l.Id).ToArray());
            Assert.False(reply.HasOlder);
            Assert.Empty(f.Api.GetModuleLog(new ModuleLogRequest { Token = creator, Name = "alpha", SinceId = 10 }).Lines);
            log.Append(ModuleLogSource.Out, "new");
            Assert.Equal(new long[] { 11 }, f.Api.GetModuleLog(new ModuleLogRequest { Token = creator, Name = "alpha", SinceId = 10 }).Lines.Select(l => l.Id).ToArray());
        }

        [Fact]
        public void GetModuleLogHonoursMaxLines_AndNeverAnswersMoreThan1000()
        {
            Fixture f = ModuleFixture(out _, out _, out string creator, out _);
            FillLog(f, "alpha", 1000);
            Assert.Equal(5, f.Api.GetModuleLog(new ModuleLogRequest { Token = creator, Name = "alpha", MaxLines = 5 }).Lines.Count);
            Assert.Equal(1000, f.Api.GetModuleLog(new ModuleLogRequest { Token = creator, Name = "alpha", MaxLines = 50000 }).Lines.Count);
        }

        [Fact]
        public void GetModuleLogKeepsAReplyUnderAbout200KB_DroppingTheOldestLines()
        {
            Fixture f = ModuleFixture(out _, out _, out string creator, out _);
            FillLog(f, "alpha", 500, new string('x', 1500));        // 500 lines of about 1.5 KB = 750 KB
            ModuleLogReply reply = f.Api.GetModuleLog(new ModuleLogRequest { Token = creator, Name = "alpha", MaxLines = 1000 });
            Assert.True(reply.Lines.Sum(l => l.Text.Length) <= AdminApi.MaxModuleLogReplyCharacters);
            Assert.True(reply.Lines.Count > 100 && reply.Lines.Count < 500);
            Assert.Equal(500, reply.Lines[reply.Lines.Count - 1].Id);   // the newest lines are the ones kept
            Assert.True(reply.HasOlder);
        }

        [Fact]
        public void GetModuleLogOfAnUnknownModuleIsNotFound_AndWithNoSupervisorIsRefused()
        {
            Fixture f = ModuleFixture(out _, out _, out string creator, out _);
            FillLog(f, "alpha", 3);
            ModuleLogReply unknown = f.Api.GetModuleLog(new ModuleLogRequest { Token = creator, Name = "nobody" });
            Assert.Equal(AdminResult.NotFound, unknown.Result);
            Assert.Empty(unknown.Lines);
            f.Modules.Running = false;
            Assert.Equal(AdminResult.Refused, f.Api.GetModuleLog(new ModuleLogRequest { Token = creator, Name = "alpha" }).Result);
        }

        [Fact]
        public void GetModuleLogIsForCreatorOrAdmin_ReadOnly_AndWritesNoAuditRow()
        {
            Fixture f = ModuleFixture(out string anonymous, out string player, out string creator, out string admin);
            FillLog(f, "alpha", 3);
            Assert.Equal(AdminFailure.Unauthenticated, Refused(() => f.Api.GetModuleLog(new ModuleLogRequest { Token = anonymous, Name = "alpha" })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.GetModuleLog(new ModuleLogRequest { Token = player, Name = "alpha" })).Failure);
            Assert.Equal(3, f.Api.GetModuleLog(new ModuleLogRequest { Token = creator, Name = "alpha" }).Lines.Count);
            Assert.Equal(3, f.Api.GetModuleLog(new ModuleLogRequest { Token = admin, Name = "alpha" }).Lines.Count);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void ModuleAuthorizationMatrix()
        {
            Fixture f = ModuleFixture(out string anonymous, out string player, out string creator, out string admin);
            // list: creator or admin
            Assert.Equal(AdminFailure.Unauthenticated, Refused(() => f.Api.ListModules(new TokenRequest { Token = anonymous })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.ListModules(new TokenRequest { Token = player })).Failure);
            Assert.Equal(5, f.Api.ListModules(new TokenRequest { Token = creator }).Modules.Count);
            Assert.Equal(5, f.Api.ListModules(new TokenRequest { Token = admin }).Modules.Count);
            // start, stop and restart: admin only
            foreach (string token in new[] { anonymous, player, creator })
            {
                AdminFailure expected = token == anonymous ? AdminFailure.Unauthenticated : AdminFailure.Forbidden;
                Assert.Equal(expected, Refused(() => f.Api.StartModule(new ModuleRequest { Token = token, Name = "beta" })).Failure);
                Assert.Equal(expected, Refused(() => f.Api.StopModule(new ModuleRequest { Token = token, Name = "alpha" })).Failure);
                Assert.Equal(expected, Refused(() => f.Api.RestartModule(new ModuleRequest { Token = token, Name = "alpha" })).Failure);
            }
            Assert.Empty(f.Modules.Starts);
            Assert.Empty(f.Modules.Stops);
            Assert.Empty(f.Modules.Restarts);
            Assert.Empty(f.Audit.Rows);
            Assert.Equal(AdminResult.Ok, f.Api.StartModule(new ModuleRequest { Token = admin, Name = "beta" }).Result);
            Assert.Equal(AdminResult.Ok, f.Api.RestartModule(new ModuleRequest { Token = admin, Name = "alpha" }).Result);
        }

        [Fact]
        public void ModuleRoleIsReReadPerCall()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            f.Players.Live.Single(p => p.NameKey == "adam").Roles.Admin = false;
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.StartModule(new ModuleRequest { Token = admin, Name = "beta" })).Failure);
            Assert.Empty(f.Modules.Starts);
        }

        [Fact]
        public void StartQueuesTheStartOnTheSupervisorAndAudits()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            ModuleActionReply reply = f.Api.StartModule(new ModuleRequest { Token = admin, Name = "beta" });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("beta", reply.Module.Name);
            Assert.Equal(new[] { "beta" }, f.Modules.Starts);
            Assert.Empty(f.Modules.Stops);
            AuditRecord row = f.Audit.Rows.Single();
            Assert.Equal("module", row.Entity);
            Assert.Equal("beta", row.EntityId);
            Assert.Equal("Adam", row.ActorName);
            Assert.Equal("Action", row.Field);
            Assert.Equal("start", row.New.AsString);
            Assert.Equal("web", row.Source);
            Assert.True(row.Applied);
        }

        [Fact]
        public void StartOfAFailedModuleIsAllowed()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            Assert.Equal(AdminResult.Ok, f.Api.StartModule(new ModuleRequest { Token = admin, Name = "broken" }).Result);
            Assert.Equal(new[] { "broken" }, f.Modules.Starts);
        }

        [Fact]
        public void StopQueuesTheStopOnTheSupervisorAndAudits()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            ModuleActionReply reply = f.Api.StopModule(new ModuleRequest { Token = admin, Name = "alpha" });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(new[] { "alpha" }, f.Modules.Stops);
            AuditRecord row = f.Audit.Rows.Single();
            Assert.Equal("alpha", row.EntityId);
            Assert.Equal("stop", row.New.AsString);
            Assert.Equal("Adam", row.ActorName);
            Assert.True(row.Applied);
        }

        [Fact]
        public void UnknownModuleIsNotFoundAndNothingIsAudited()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            Assert.Equal(AdminResult.NotFound, f.Api.StartModule(new ModuleRequest { Token = admin, Name = "nope" }).Result);
            Assert.Equal(AdminResult.NotFound, f.Api.StopModule(new ModuleRequest { Token = admin, Name = "" }).Result);
            ModuleActionReply restart = f.Api.RestartModule(new ModuleRequest { Token = admin, Name = "nope" });
            Assert.Equal(AdminResult.NotFound, restart.Result);
            Assert.Equal(AdminApi.ModuleNotFoundMessage, restart.Message);
            Assert.Empty(f.Modules.Starts);
            Assert.Empty(f.Modules.Stops);
            Assert.Empty(f.Modules.Restarts);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void StoppingARequiredModuleIsAllowedAndAudited()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            ModuleActionReply reply = f.Api.StopModule(new ModuleRequest { Token = admin, Name = "core-ish" });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.True(reply.Module.Required);
            Assert.Equal(new[] { "core-ish" }, f.Modules.Stops);
            AuditRecord row = f.Audit.Rows.Single();
            Assert.Equal("core-ish", row.EntityId);
            Assert.Equal("stop", row.New.AsString);
        }

        [Fact]
        public void RestartingARequiredModuleIsAllowed()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            Assert.Equal(AdminResult.Ok, f.Api.RestartModule(new ModuleRequest { Token = admin, Name = "core-ish" }).Result);
            Assert.Equal(new[] { "core-ish" }, f.Modules.Restarts);
        }

        [Fact]
        public void RestartQueuesTheRestartOnTheSupervisorAndAudits()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            ModuleActionReply reply = f.Api.RestartModule(new ModuleRequest { Token = admin, Name = "alpha" });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(AdminApi.ModuleRestartQueuedMessage, reply.Message);
            Assert.Equal("alpha", reply.Module.Name);
            Assert.Equal(new[] { "alpha" }, f.Modules.Restarts);
            Assert.Empty(f.Modules.Starts);
            Assert.Empty(f.Modules.Stops);
            AuditRecord row = f.Audit.Rows.Single();
            Assert.Equal("module", row.Entity);
            Assert.Equal("alpha", row.EntityId);
            Assert.Equal("Adam", row.ActorName);
            Assert.Equal("Action", row.Field);
            Assert.Equal("restart", row.New.AsString);
            Assert.Equal("web", row.Source);
            Assert.True(row.Applied);
        }

        [Fact]
        public void RestartOfAStoppedModuleIsAStart()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            ModuleActionReply reply = f.Api.RestartModule(new ModuleRequest { Token = admin, Name = "beta" });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(AdminApi.ModuleStartQueuedMessage, reply.Message);
            Assert.Equal(new[] { "beta" }, f.Modules.Starts);
            Assert.Empty(f.Modules.Restarts);
            Assert.Equal("start", f.Audit.Rows.Single().New.AsString);
        }

        [Fact]
        public void RestartOfAFailedModuleIsAllowedButOneThatCannotStartIsRefused()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            Assert.Equal(AdminResult.Ok, f.Api.RestartModule(new ModuleRequest { Token = admin, Name = "broken" }).Result);
            Assert.Equal(new[] { "broken" }, f.Modules.Restarts);
            f.Modules.Statuses.Single(s => s.Name == "old").State = ModuleState.Ready;
            ModuleActionReply reply = f.Api.RestartModule(new ModuleRequest { Token = admin, Name = "old" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Contains("contract version mismatch", reply.Message);
            Assert.Equal(new[] { "broken" }, f.Modules.Restarts);
        }

        // ---- module hand-over (MODULES 5.3b) ----

        [Fact]
        public void HandOverIsAdminOnlyAndANonAdminStartsNothing()
        {
            Fixture f = ModuleFixture(out string anonymous, out string player, out string creator, out string admin);
            foreach (string token in new[] { anonymous, player, creator })
            {
                AdminFailure expected = token == anonymous ? AdminFailure.Unauthenticated : AdminFailure.Forbidden;
                Assert.Equal(expected, Refused(() => f.Api.StartModuleHandOver(new ModuleRequest { Token = token, Name = "alpha" })).Failure);
            }
            Assert.Empty(f.Modules.Prepared);
            Assert.Empty(f.Modules.Begun);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void HandOverWritesTheAuditRowBeforeItStartsAndMarksItApplied()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            int rowsWhenBegun = -1;
            f.Modules.OnBegin = () => rowsWhenBegun = f.Audit.Rows.Count;
            ModuleActionReply reply = f.Api.StartModuleHandOver(new ModuleRequest { Token = admin, Name = "alpha" });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(AdminApi.ModuleHandOverQueuedMessage, reply.Message);
            Assert.Equal(1, rowsWhenBegun);                                           // the row existed when the hand-over began
            AuditRecord row = Assert.Single(f.Audit.Rows);
            Assert.Equal("module", row.Entity);
            Assert.Equal("alpha", row.EntityId);
            Assert.Equal("handover", row.Field);
            Assert.Equal("1.0", row.Old.ToString());
            Assert.Equal("2.0", row.New.ToString());
            Assert.True(f.Audit.Outcomes[row.Id]);
            Assert.Equal(new[] { "alpha" }, f.Modules.Begun);
            Assert.Empty(f.Modules.Cancelled);
        }

        [Fact]
        public void HandOverAuditFailureRefusesCancelsTheReservationAndStartsNothing()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.StartModuleHandOver(new ModuleRequest { Token = admin, Name = "alpha" }).Result);
            Assert.Empty(f.Modules.Begun);
            Assert.Equal(new[] { "alpha" }, f.Modules.Cancelled);                     // the one slot is given back
        }

        [Theory]
        [InlineData(HandOverPlanResult.Refused, AdminResult.Refused)]
        [InlineData(HandOverPlanResult.NoChange, AdminResult.NoChange)]
        [InlineData(HandOverPlanResult.NotFound, AdminResult.NotFound)]
        public void HandOverRefusalsAndNoChangeAreAnsweredWithTheFixedMessageAndWriteNoAuditRow(HandOverPlanResult plan, AdminResult expected)
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            f.Modules.Plan = new HandOverPlanInfo { Result = plan, Message = HandOverPlanner.BuildOnlyMessage };
            ModuleActionReply reply = f.Api.StartModuleHandOver(new ModuleRequest { Token = admin, Name = "alpha" });
            Assert.Equal(expected, reply.Result);
            if (plan != HandOverPlanResult.NotFound) { Assert.Equal(HandOverPlanner.BuildOnlyMessage, reply.Message); }
            Assert.Empty(f.Audit.Rows);
            Assert.Empty(f.Modules.Begun);
        }

        [Fact]
        public void HandOverOfAnUnknownNameIsNotFoundAndNeverReachesTheSupervisorCheck()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            foreach (string name in new[] { "nope", "", "../alpha", "alpha; rm -rf /" })
            {
                Assert.Equal(AdminResult.NotFound, f.Api.StartModuleHandOver(new ModuleRequest { Token = admin, Name = name }).Result);
            }
            Assert.Empty(f.Modules.Prepared);                                         // only a name the supervisor already knows is ever passed on
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void HandOverIsRefusedWhenTheSupervisorIsNotRunningAndTheReservationIsReleasedWhenTheGameThreadIsDown()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            f.Modules.Running = false;
            ModuleActionReply reply = f.Api.StartModuleHandOver(new ModuleRequest { Token = admin, Name = "alpha" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(AdminApi.ModulesUnavailableMessage, reply.Message);
            f.Modules.Running = true;
            f.Host.GameThreadAvailable = false;
            Assert.Equal(AdminFailure.Unavailable, Refused(() => f.Api.StartModuleHandOver(new ModuleRequest { Token = admin, Name = "alpha" })).Failure);
            Assert.Empty(f.Modules.Begun);
            Assert.Equal(new[] { "alpha" }, f.Modules.Cancelled);                     // the check had reserved the slot: it is given back
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void TheHandOverRequestCarriesOnlyAModuleName()
        {
            // The message type has no field that could name a folder, a release, a path or a command: token and name only.
            string[] fields = ModuleRequest.Descriptor.Fields.InFieldNumberOrder().Select(x => x.Name).ToArray();
            Assert.Equal(new[] { "token", "name" }, fields);
        }

        [Fact]
        public void RestartAuditFailureRefusesAndNothingIsQueued()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.RestartModule(new ModuleRequest { Token = admin, Name = "alpha" }).Result);
            Assert.Empty(f.Modules.Restarts);
        }

        [Fact]
        public void RestartIsRefusedWhenTheSupervisorIsNotRunningAndUnavailableWhenTheGameThreadIsDown()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            f.Modules.Running = false;
            ModuleActionReply reply = f.Api.RestartModule(new ModuleRequest { Token = admin, Name = "alpha" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Equal(AdminApi.ModulesUnavailableMessage, reply.Message);
            Assert.Empty(f.Audit.Rows);
            f.Modules.Running = true;
            f.Host.GameThreadAvailable = false;
            Assert.Equal(AdminFailure.Unavailable, Refused(() => f.Api.RestartModule(new ModuleRequest { Token = admin, Name = "alpha" })).Failure);
            Assert.Empty(f.Modules.Restarts);
        }

        [Fact]
        public void AlreadyRunningAndAlreadyStoppedAreNoChangeWithAMessage()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            ModuleActionReply running = f.Api.StartModule(new ModuleRequest { Token = admin, Name = "alpha" });
            Assert.Equal(AdminResult.NoChange, running.Result);
            Assert.Equal(AdminApi.ModuleAlreadyRunningMessage, running.Message);
            ModuleActionReply stopped = f.Api.StopModule(new ModuleRequest { Token = admin, Name = "beta" });
            Assert.Equal(AdminResult.NoChange, stopped.Result);
            Assert.Equal(AdminApi.ModuleAlreadyStoppedMessage, stopped.Message);
            Assert.Empty(f.Modules.Starts);
            Assert.Empty(f.Modules.Stops);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void AModuleThatCannotBeStartedIsRefusedWithItsProblem()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            ModuleActionReply reply = f.Api.StartModule(new ModuleRequest { Token = admin, Name = "old" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.Contains("contract version mismatch", reply.Message);
            Assert.Empty(f.Modules.Starts);
        }

        [Fact]
        public void AuditFailureRefusesTheModuleActionAndNothingIsQueued()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.StartModule(new ModuleRequest { Token = admin, Name = "beta" }).Result);
            Assert.Equal(AdminResult.AuditFailed, f.Api.StopModule(new ModuleRequest { Token = admin, Name = "alpha" }).Result);
            Assert.Empty(f.Modules.Starts);
            Assert.Empty(f.Modules.Stops);
        }

        [Fact]
        public void ModuleActionsAreRefusedWhenTheSupervisorIsNotRunning()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            f.Modules.Running = false;
            Assert.Equal(AdminResult.Refused, f.Api.StartModule(new ModuleRequest { Token = admin, Name = "beta" }).Result);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void ModuleActionsAreUnavailableWhenTheGameThreadDoesNotRun()
        {
            Fixture f = ModuleFixture(out _, out _, out _, out string admin);
            f.Host.GameThreadAvailable = false;
            Assert.Equal(AdminFailure.Unavailable, Refused(() => f.Api.StopModule(new ModuleRequest { Token = admin, Name = "alpha" })).Failure);
            Assert.Empty(f.Modules.Stops);
        }
    }
}
