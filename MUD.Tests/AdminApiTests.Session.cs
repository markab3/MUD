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
    // The Admin service tests for sign-in, the session table, the per-call role check and the password change.
    public partial class AdminApiTests
    {
        // ------------------------------------------------------------------ session table

        [Fact]
        public void TokensAreOpaqueRandomAndNeverReused()
        {
            var sessions = new AdminSessions();
            var seen = new HashSet<string>();
            for (int i = 0; i < 200; i++)
            {
                AdminSession session = sessions.Issue("p.ann", "ann");
                Assert.True(session.Token.Length >= 40);
                Assert.Matches("^[A-Za-z0-9_-]+$", session.Token);
                Assert.True(seen.Add(session.Token));
            }
            Assert.Equal(200, sessions.Count);
        }

        [Fact]
        public void AnEmptyUnknownOrRevokedTokenFindsNothing()
        {
            var sessions = new AdminSessions();
            AdminSession session = sessions.Issue("p.ann", "ann");
            Assert.Null(sessions.Find(null));
            Assert.Null(sessions.Find(string.Empty));
            Assert.Null(sessions.Find("nope"));
            Assert.Same(session, sessions.Find(session.Token));
            Assert.True(sessions.Revoke(session.Token));
            Assert.False(sessions.Revoke(session.Token));
            Assert.Null(sessions.Find(session.Token));
        }

        [Fact]
        public void RevokeAllForEndsEverySessionOfOnePlayerOnly()
        {
            var sessions = new AdminSessions();
            AdminSession a1 = sessions.Issue("p.ann", "ann"), a2 = sessions.Issue("p.ann", "ann"), bob = sessions.Issue("p.bob", "bob");
            Assert.Equal(2, sessions.RevokeAllFor("p.ann"));
            Assert.Null(sessions.Find(a1.Token));
            Assert.Null(sessions.Find(a2.Token));
            Assert.Same(bob, sessions.Find(bob.Token));
        }

        // ------------------------------------------------------------------ WebAuthenticate / Logout

        [Fact]
        public void AGoodLoginReturnsATokenAndTheRoleAndClearsTheThrottle()
        {
            var f = new Fixture();
            f.AddPlayer("Ann", creator: true);
            WebAuthReply reply = f.Api.WebAuthenticate(new WebAuthRequest { Name = "  ANN ", Password = "secret1", RemoteKey = "9.9.9.9" });
            Assert.Equal(AuthResult.AuthOk, reply.Result);
            Assert.False(string.IsNullOrEmpty(reply.Token));
            Assert.Equal("Ann", reply.PlayerName);
            Assert.Equal(AdminRole.Creator, reply.Role);
            Assert.Equal(new[] { new KeyValuePair<string, bool>("9.9.9.9", true) }, f.Host.Outcomes);
            Assert.Equal(1, f.Sessions.Count);
        }

        [Theory]
        [InlineData("Ann", "wrong")]
        [InlineData("Nobody", "secret1")]
        [InlineData("", "secret1")]
        [InlineData("Ann", "")]
        public void ABadLoginIsRefusedWithoutATokenAndCountsAsAFailure(string name, string password)
        {
            var f = new Fixture();
            f.AddPlayer("Ann");
            WebAuthReply reply = f.Api.WebAuthenticate(new WebAuthRequest { Name = name, Password = password, RemoteKey = "k" });
            Assert.Equal(AuthResult.AuthBadCredentials, reply.Result);
            Assert.Equal(string.Empty, reply.Token);
            Assert.Equal(0, f.Sessions.Count);
            Assert.False(f.Host.Outcomes.Single().Value);
        }

        [Fact]
        public void ARetiredCharacterWithTheRightPasswordIsToldSoAndGetsNoToken()
        {
            var f = new Fixture();
            f.AddPlayer("Ann", retired: true);
            WebAuthReply reply = f.Api.WebAuthenticate(new WebAuthRequest { Name = "ann", Password = "secret1", RemoteKey = "k" });
            Assert.Equal(AuthResult.AuthRetired, reply.Result);
            Assert.Equal(string.Empty, reply.Token);
            Assert.Equal(0, f.Sessions.Count);
        }

        [Fact]
        public void ARetiredCharacterWithTheWrongPasswordLooksLikeAnyBadLogin()
        {
            var f = new Fixture();
            f.AddPlayer("Ann", retired: true);
            WebAuthReply reply = f.Api.WebAuthenticate(new WebAuthRequest { Name = "ann", Password = "wrong", RemoteKey = "k" });
            Assert.Equal(AuthResult.AuthBadCredentials, reply.Result);
        }

        [Fact]
        public void AThrottledKeyIsRefusedBeforeAnythingIsChecked()
        {
            var f = new Fixture();
            f.AddPlayer("Ann");
            f.Host.Throttled.Add("bad.key");
            WebAuthReply reply = f.Api.WebAuthenticate(new WebAuthRequest { Name = "ann", Password = "secret1", RemoteKey = "bad.key" });
            Assert.Equal(AuthResult.AuthThrottled, reply.Result);
            Assert.Empty(f.Host.Outcomes);
            Assert.Equal(0, f.Sessions.Count);
        }

        [Fact]
        public void AGameThreadThatDoesNotRunTheLoginAnswersTryAgainLater()
        {
            var f = new Fixture();
            f.AddPlayer("Ann");
            f.Host.GameThreadAvailable = false;
            WebAuthReply reply = f.Api.WebAuthenticate(new WebAuthRequest { Name = "ann", Password = "secret1", RemoteKey = "k" });
            Assert.Equal(AuthResult.AuthTryAgainLater, reply.Result);
            Assert.Equal(0, f.Sessions.Count);
            Assert.Empty(f.Host.Outcomes);
        }

        [Fact]
        public void LogoutEndsTheSessionAndAlsoSucceedsForATokenThatIsAlreadyGone()
        {
            var f = new Fixture();
            f.AddPlayer("Ann", creator: true);
            string token = f.Login("ann");
            Assert.True(f.Api.Logout(new TokenRequest { Token = token }).Ok);
            Assert.Equal(AdminFailure.Unauthenticated, Refused(() => f.Api.ListRooms(new TokenRequest { Token = token })).Failure);
            Assert.True(f.Api.Logout(new TokenRequest { Token = token }).Ok);
            Assert.True(f.Api.Logout(new TokenRequest { Token = "never issued" }).Ok);
        }

        [Fact]
        public void NothingASessionDoesEverLogsAPasswordOrAToken()
        {
            var f = new Fixture();
            f.AddPlayer("Ann", creator: true);
            string token = f.Login("ann");
            f.Api.WebAuthenticate(new WebAuthRequest { Name = "ann", Password = "wrongpass9", RemoteKey = "k" });
            f.Api.ChangePassword(new ChangePasswordRequest { Token = token, CurrentPassword = "secret1", NewPassword = "brandnew7", ConfirmPassword = "brandnew7" });
            f.Audit.FailInsert = true;
            f.Api.UpdateRoom(Fixture.Edit(token, "t.start"));
            string everything = string.Join("\n", f.Log) + string.Join("\n", f.Audit.Rows.Select(r => r.Old + " " + r.New));
            Assert.DoesNotContain("secret1", everything);
            Assert.DoesNotContain("wrongpass9", everything);
            Assert.DoesNotContain("brandnew7", everything);
            Assert.DoesNotContain(token, everything);
        }

        // ------------------------------------------------------------------ per-call role re-check and revocation (D31)

        [Fact]
        public void APlayerTokenIsRefusedForCreatorCallsAndACreatorTokenForAdminCalls()
        {
            var f = new Fixture();
            f.AddPlayer("Pat");
            f.AddPlayer("Cris", creator: true);
            string patToken = f.Login("pat"), crisToken = f.Login("cris");
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.ListRooms(new TokenRequest { Token = patToken })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.ListPlayers(new ListPlayersRequest { Token = patToken })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.UpdateRoom(Fixture.Edit(patToken, "t.start"))).Failure);
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.ListAudit(new ListAuditRequest { Token = crisToken })).Failure);
            Assert.Equal(2, f.Api.ListRooms(new TokenRequest { Token = crisToken }).Rooms.Count);
            Assert.Equal("Pat", f.Api.GetSession(new TokenRequest { Token = patToken }).PlayerName);
        }

        [Fact]
        public void ADemotionTakesEffectOnTheNextCallWithTheSameToken()
        {
            var f = new Fixture();
            AdminApiPerson cris = f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            Assert.Equal(AdminRole.Creator, f.Api.GetSession(new TokenRequest { Token = token }).Role);
            cris.Roles.Creator = false; // however the role is lowered (web edit, in-game demotion)
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.ListRooms(new TokenRequest { Token = token })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.UpdateRoom(Fixture.Edit(token, "t.start"))).Failure);
            Assert.Equal(AdminRole.Player, f.Api.GetSession(new TokenRequest { Token = token }).Role);
        }

        [Fact]
        public void APromotionAlsoTakesEffectOnTheNextCall()
        {
            var f = new Fixture();
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("pat");
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.ListRooms(new TokenRequest { Token = token })).Failure);
            pat.Roles.Creator = true;
            Assert.Equal(2, f.Api.ListRooms(new TokenRequest { Token = token }).Rooms.Count);
        }

        [Fact]
        public void ARetirementEndsTheSessionAtOnce()
        {
            var f = new Fixture();
            AdminApiPerson cris = f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            cris.Retired = true;
            Assert.Equal(AdminFailure.Unauthenticated, Refused(() => f.Api.ListRooms(new TokenRequest { Token = token })).Failure);
            Assert.Null(f.Sessions.Find(token)); // and the dead session is gone from the table
        }

        [Fact]
        public void ASessionWhosePlayerNoLongerExistsIsRefused()
        {
            var f = new Fixture();
            AdminApiPerson cris = f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            f.Players.Live.Remove(cris);
            Assert.Equal(AdminFailure.Unauthenticated, Refused(() => f.Api.GetSession(new TokenRequest { Token = token })).Failure);
        }

        [Fact]
        public void AMutatingCallIsRefusedWhenTheGameThreadDoesNotRunIt()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            string token = f.Login("cris");
            f.Host.GameThreadAvailable = false;
            Assert.Equal(AdminFailure.Unavailable, Refused(() => f.Api.UpdateRoom(Fixture.Edit(token, "t.start"))).Failure);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void ARetirementDoneThroughTheServiceRevokesEverySessionOfThatPlayerAndNobodyElses()
        {
            var f = new Fixture();
            f.AddPlayer("Adam", admin: true);
            f.AddPlayer("Cris", creator: true);
            string adam = f.Login("adam"), cris1 = f.Login("cris"), cris2 = f.Login("cris");
            UpdatePlayerReply reply = f.Api.UpdatePlayer(PlayerEdit(adam, "cris", retired: true));
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Null(f.Sessions.Find(cris1));
            Assert.Null(f.Sessions.Find(cris2));
            Assert.NotNull(f.Sessions.Find(adam));
            Assert.Equal(AdminFailure.Unauthenticated, Refused(() => f.Api.ListRooms(new TokenRequest { Token = cris1 })).Failure);
        }

        // ------------------------------------------------------------------ change password

        [Fact]
        public void AnyPlayerCanChangeTheirOwnPasswordWithTheCurrentOne()
        {
            var f = new Fixture();
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("pat");
            ChangePasswordReply reply = f.Api.ChangePassword(new ChangePasswordRequest { Token = token, CurrentPassword = "secret1", NewPassword = "another9", ConfirmPassword = "another9" });
            Assert.Equal(PasswordChangeOutcome.Changed, reply.Outcome);
            Assert.Equal("another9", pat.Password);
            Assert.Equal("another9", f.Players.Stored[pat.Id]["Password"].AsString);
        }

        [Theory]
        [InlineData("wrong", "another9", "another9", PasswordChangeOutcome.WrongCurrent)]
        [InlineData("secret1", "short", "short", PasswordChangeOutcome.Invalid)]
        [InlineData("secret1", "another9", "different", PasswordChangeOutcome.Mismatch)]
        [InlineData("secret1", "secret1", "secret1", PasswordChangeOutcome.Same)]
        public void AWrongOrUnacceptablePasswordChangeIsReportedAndChangesNothing(string current, string replacement, string confirm, PasswordChangeOutcome expected)
        {
            var f = new Fixture();
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("pat");
            ChangePasswordReply reply = f.Api.ChangePassword(new ChangePasswordRequest { Token = token, CurrentPassword = current, NewPassword = replacement, ConfirmPassword = confirm });
            Assert.Equal(expected, reply.Outcome);
            Assert.Equal("secret1", pat.Password);
            Assert.DoesNotContain(replacement, reply.Message);
        }
    }
}
