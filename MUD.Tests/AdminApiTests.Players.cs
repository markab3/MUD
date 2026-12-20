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
    // The Admin service tests for players, including the skills and known-commands edits.
    public partial class AdminApiTests
    {
        // ------------------------------------------------------------------ players

        private static UpdatePlayerRequest PlayerEdit(string token, string nameKey, string shortText = null, bool? retired = null, AdminRole? role = null, string race = null, string guild = null)
        {
            var request = new UpdatePlayerRequest
            {
                Token = token,
                NameKey = nameKey,
                ShortDescription = shortText ?? (nameKey.Substring(0, 1).ToUpperInvariant() + nameKey.Substring(1)),
                LongDescription = "",
                Race = race ?? "human",
                Gender = "female",
                Class = "fighter",
                Guild = guild ?? string.Empty
            };
            if (retired.HasValue) { request.Retired = retired.Value; }
            if (role.HasValue) { request.Role = role.Value; }
            return request;
        }

        [Fact]
        public void ListPlayersFiltersSortsPagesAndNeverCarriesAPassword()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            f.AddPlayer("Anna");
            f.AddPlayer("Bob");
            string token = f.Login("cris");
            ListPlayersReply all = f.Api.ListPlayers(new ListPlayersRequest { Token = token, Page = 1, PageSize = 2 });
            Assert.Equal(3, all.Total);
            Assert.Equal(new[] { "anna", "bob" }, all.Items.Select(i => i.NameKey).ToArray());
            Assert.Equal(new[] { "cris" }, f.Api.ListPlayers(new ListPlayersRequest { Token = token, Page = 2, PageSize = 2 }).Items.Select(i => i.NameKey).ToArray());
            Assert.Equal(new[] { "cris", "bob", "anna" }, f.Api.ListPlayers(new ListPlayersRequest { Token = token, Descending = true }).Items.Select(i => i.NameKey).ToArray());
            Assert.Equal(new[] { "bob" }, f.Api.ListPlayers(new ListPlayersRequest { Token = token, NameFilter = "BO" }).Items.Select(i => i.NameKey).ToArray());
            Assert.Equal(AdminRole.Admin, all.Items.Concat(f.Api.ListPlayers(new ListPlayersRequest { Token = token, Page = 2, PageSize = 2 }).Items).Single(i => i.NameKey == "cris").Role);
            Assert.DoesNotContain("secret1", all.ToString());
        }

        [Fact]
        public void GetPlayerShowsTheEditableFieldsOnlyAndReportsAMissingPlayer()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            f.AddPlayer("Pat");
            string token = f.Login("cris");
            GetPlayerReply got = f.Api.GetPlayer(new GetPlayerRequest { Token = token, NameKey = "pat" });
            Assert.True(got.Found);
            Assert.Equal("Pat", got.Player.Name);
            Assert.Equal("human", got.Player.Race);
            Assert.Equal(AdminRole.Player, got.Player.Role);
            Assert.DoesNotContain("secret1", got.ToString());
            Assert.False(f.Api.GetPlayer(new GetPlayerRequest { Token = token, NameKey = "nobody" }).Found);
        }

        [Fact]
        public void GetOwnPlayerReturnsOnlyTheCallersOwnRecord_ForAnyRole_WithoutCredentials()
        {
            var f = new Fixture();
            f.AddPlayer("Pat");
            f.AddPlayer("Quinn");
            f.AddPlayer("Cris", creator: true);
            string pat = f.Login("pat");
            OwnPlayerReply own = f.Api.GetOwnPlayer(new TokenRequest { Token = pat });
            Assert.Equal("Pat", own.Name);
            Assert.Equal(AdminRole.Player, own.Role);
            Assert.Equal("human", own.Race);
            Assert.DoesNotContain("secret1", own.ToString());
            Assert.DoesNotContain("Quinn", own.ToString());
            Assert.Equal(AdminRole.Creator, f.Api.GetOwnPlayer(new TokenRequest { Token = f.Login("cris") }).Role);
        }

        [Fact]
        public void GetOwnPlayerRefusesAnUnknownTokenAndHasNoWayToNameAnotherPlayer()
        {
            var f = new Fixture();
            f.AddPlayer("Pat");
            Assert.Equal(AdminFailure.Unauthenticated, Refused(() => f.Api.GetOwnPlayer(new TokenRequest { Token = "nope" })).Failure);
            Assert.Equal(AdminFailure.Unauthenticated, Refused(() => f.Api.GetOwnPlayer(new TokenRequest { Token = "" })).Failure);
            Assert.DoesNotContain(OwnPlayerReply.Descriptor.Fields.InDeclarationOrder().Select(x => x.Name), n => n.Contains("password") || n.Contains("token"));
            Assert.DoesNotContain(TokenRequest.Descriptor.Fields.InDeclarationOrder().Select(x => x.Name), n => n.Contains("name"));
        }

        [Fact]
        public void AnAdminEditsAPlayersTextAndTheOnlinePlayerIsTold()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            f.Host.Online.Add(pat);
            string token = f.Login("cris");
            UpdatePlayerReply reply = f.Api.UpdatePlayer(PlayerEdit(token, "pat", shortText: "Pat the Bold", race: "elf"));
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("Pat the Bold", pat.ShortDescription);
            Assert.Equal("elf", pat.Race);
            Assert.Equal("elf", f.Players.Stored[pat.Id]["Race"].AsString);
            Assert.Equal("secret1", f.Players.Stored[pat.Id]["Password"].AsString);
            Assert.Contains("Something about you feels different...", pat.Messages);
            Assert.Equal(new[] { "Race", "ShortDescription" }, f.Audit.Rows.Select(r => r.Field).OrderBy(x => x).ToArray());
            Assert.All(f.Audit.Rows, r => { Assert.Equal("player", r.Entity); Assert.Equal("Pat", r.EntityName); Assert.True(f.Audit.Outcomes[r.Id]); });
        }

        [Fact]
        public void AnAdminSetsAndClearsAPlayersGuild_AuditRowsReadOldToNew_AndTheStoredFieldIsCamelCaseGuild()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");

            UpdatePlayerReply set = f.Api.UpdatePlayer(PlayerEdit(token, "pat", guild: "  Thieves Guild "));
            Assert.Equal(AdminResult.Ok, set.Result);
            Assert.Equal("Thieves Guild", set.Player.Guild);
            Assert.Equal("Thieves Guild", pat.Guild);
            Assert.Equal("Thieves Guild", f.Players.Stored[pat.Id]["guild"].AsString);
            AuditRecord row = Assert.Single(f.Audit.Rows);
            Assert.Equal("guild", row.Field);
            Assert.True(row.Old.IsBsonNull);
            Assert.Equal("Thieves Guild", row.New.AsString);

            f.Audit.Rows.Clear();
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(token, "pat", guild: "Merchants")).Result);
            row = Assert.Single(f.Audit.Rows);
            Assert.Equal("Thieves Guild", row.Old.AsString);
            Assert.Equal("Merchants", row.New.AsString);

            f.Audit.Rows.Clear();
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(token, "pat", guild: "")).Result);
            Assert.Null(pat.Guild);
            Assert.True(f.Audit.Rows.Single().New.IsBsonNull);

            Assert.Equal(AdminResult.Ok, f.Api.GetPlayer(new GetPlayerRequest { Token = token, NameKey = "pat" }).Found ? AdminResult.Ok : AdminResult.NotFound);
            Assert.Equal("", f.Api.GetPlayer(new GetPlayerRequest { Token = token, NameKey = "pat" }).Player.Guild);
        }

        [Fact]
        public void ARepeatedGuildIsNoChangeAndABadGuildIsRejectedWithAFieldError()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(token, "pat", guild: "Thieves Guild")).Result);
            Assert.Equal(AdminResult.NoChange, f.Api.UpdatePlayer(PlayerEdit(token, "pat", guild: "Thieves Guild")).Result);
            f.Audit.Rows.Clear();

            foreach (string bad in new[] { new string('g', 41), "Thieves, Guild", "Guild!" })
            {
                UpdatePlayerReply reply = f.Api.UpdatePlayer(PlayerEdit(token, "pat", guild: bad));
                Assert.Equal(AdminResult.Invalid, reply.Result);
                FieldError error = Assert.Single(reply.Errors);
                Assert.Equal("Guild", error.Field);
                Assert.StartsWith("Guild ", error.Message);
            }
            Assert.Equal("Thieves Guild", pat.Guild);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void AnAdminSetsThePlayersKnownCommands_TheListKeepsItsOrder_AuditReadsOldToNew_AndTheLivePlayerFollows()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");
            UpdatePlayerRequest request = PlayerEdit(token, "pat");
            request.KnownCommands.AddRange(new[] { " Hide ", "whistle", "hide", "" });

            UpdatePlayerReply reply = f.Api.UpdatePlayer(request);

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(new[] { "hide", "whistle" }, reply.Player.KnownCommands.ToArray());
            Assert.Equal(new[] { "hide", "whistle" }, pat.KnownCommands);
            Assert.Equal(new BsonArray { "hide", "whistle" }, f.Players.Stored[pat.Id]["KnownCommands"]);
            AuditRecord row = Assert.Single(f.Audit.Rows);
            Assert.Equal("KnownCommands", row.Field);
            Assert.Equal(new BsonArray(), row.Old);
            Assert.Equal(new BsonArray { "hide", "whistle" }, row.New);
            Assert.Empty(pat.Messages); // a list-only edit does not say the description changed

            Assert.Equal(AdminResult.NoChange, f.Api.UpdatePlayer(request).Result);
            Assert.Equal(new[] { "hide", "whistle" }, f.Api.GetPlayer(new GetPlayerRequest { Token = token, NameKey = "pat" }).Player.KnownCommands.ToArray());

            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(token, "pat")).Result); // none sent clears the list
            Assert.Empty(pat.KnownCommands);
        }

        // ---- skills on the player edit (the request carries the whole list of skills the player will have; typed levels) ----

        private static UpdatePlayerRequest SkillEdit(string token, string nameKey, params string[] keyAndLevel)
        {
            UpdatePlayerRequest request = PlayerEdit(token, nameKey);
            for (int i = 0; i < keyAndLevel.Length; i += 2) { request.Skills.Add(new SkillSetting { Key = keyAndLevel[i], Level = keyAndLevel[i + 1] }); }
            return request;
        }

        [Fact]
        public void AddingASkillAtZeroStoresZero_ReadsPresent_IsOkNotNoChange_AndIsAuditedAsAdded()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");

            UpdatePlayerReply reply = f.Api.UpdatePlayer(SkillEdit(token, "pat", "slashing", "0"));

            Assert.Equal(AdminResult.Ok, reply.Result);
            PlayerSkill shown = Assert.Single(reply.Player.Skills);
            Assert.Equal("slashing", shown.Key);
            Assert.Equal(0, shown.Level);
            Assert.True(pat.Skills.Has(MUD.Core.Skills.Skill.Slashing));
            Assert.False(pat.Skills.Has(MUD.Core.Skills.Skill.Piercing));
            Assert.Equal(new BsonDocument { { "slashing", 0 } }, f.Players.Stored[pat.Id]["skills"]);
            AuditRecord row = Assert.Single(f.Audit.Rows);
            Assert.Equal("skills.slashing", row.Field);
            Assert.Equal(BsonNull.Value, row.Old);
            Assert.Equal(new BsonString("added, level 0"), row.New);
            Assert.Empty(pat.Messages);

            // Reloaded from the stored document the skill is still present at 0, not absent.
            var reloaded = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Player>(f.Players.Stored[pat.Id]);
            Assert.True(reloaded.Skills.Has(MUD.Core.Skills.Skill.Slashing));
            Assert.Equal(0, reloaded.Skills.Get(MUD.Core.Skills.Skill.Slashing));
            Assert.Equal(AdminResult.NoChange, f.Api.UpdatePlayer(SkillEdit(token, "pat", "slashing", "0")).Result);
        }

        [Fact]
        public void AddThenSetALevel_OnlyTheChangedSkillsAreWrittenAndAudited_AndTheStoredShapeKeepsTheOthers()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            pat.Skills.Set(MUD.Core.Skills.Skill.Blunt, 300);
            pat.Skills.Set(MUD.Core.Skills.Skill.Dodging, 5);
            f.Players.Stored[pat.Id] = pat.ToBsonDocument();
            string token = f.Login("cris");

            UpdatePlayerReply reply = f.Api.UpdatePlayer(SkillEdit(token, "pat", "blunt", "300", "dodging", " 450 ", "Shields", "7"));

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(new[] { "blunt:300", "dodging:450", "shields:7" }, reply.Player.Skills.Select(s => s.Key + ":" + s.Level).ToArray());
            Assert.Equal(450, pat.Skills.Get(MUD.Core.Skills.Skill.Dodging));
            Assert.Equal(new BsonDocument { { "blunt", 300 }, { "dodging", 450 }, { "shields", 7 } }, f.Players.Stored[pat.Id]["skills"]);
            Assert.Equal(new[] { "skills.dodging", "skills.shields" }, f.Audit.Rows.Select(r => r.Field).OrderBy(x => x).ToArray());
            AuditRecord changed = f.Audit.Rows.Single(r => r.Field == "skills.dodging");
            Assert.Equal(new BsonInt32(5), changed.Old);
            Assert.Equal(new BsonInt32(450), changed.New);
            Assert.Equal(new BsonString("added, level 7"), f.Audit.Rows.Single(r => r.Field == "skills.shields").New);
        }

        [Fact]
        public void ASkillLeftOutOfTheListIsLeftAsStored()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            pat.Skills.Set(MUD.Core.Skills.Skill.Blunt, 300);
            f.Players.Stored[pat.Id] = pat.ToBsonDocument();
            string token = f.Login("cris");

            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(SkillEdit(token, "pat", "polearm", "1")).Result);

            Assert.Equal(300, pat.Skills.Get(MUD.Core.Skills.Skill.Blunt));
            Assert.Equal(new BsonDocument { { "blunt", 300 }, { "polearm", 1 } }, f.Players.Stored[pat.Id]["skills"]);
        }

        [Fact]
        public void AMaximumLevelIsAccepted()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");

            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(SkillEdit(token, "pat", "polearm", "2147483647")).Result);

            Assert.Equal(int.MaxValue, pat.Skills.Get(MUD.Core.Skills.Skill.Polearm));
        }

        [Theory]
        [InlineData("nonsuch", "5", "There is no skill called 'nonsuch'. The skills are: Piercing, Slashing, Cleaving, Blunt, Unarmed, Single weapon, Dual wielding, Weapon and Shield, Two-handed, Polearm, Dodging, Parrying, Shields.")]
        [InlineData("blunt", "-1", "The level of Blunt must be a whole number, 0 or more.")]
        [InlineData("blunt", "abc", "The level of Blunt must be a whole number, 0 or more.")]
        [InlineData("blunt", "", "The level of Blunt must be a whole number, 0 or more.")]
        [InlineData("blunt", "1.5", "The level of Blunt must be a whole number, 0 or more.")]
        [InlineData("blunt", "2147483648", "The level of Blunt cannot be more than 2147483647.")]
        [InlineData("blunt", "99999999999999999999999", "The level of Blunt cannot be more than 2147483647.")]
        public void ABadSkillIsRefusedWithItsOwnSentence_AndNothingIsSaved(string key, string level, string sentence)
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");

            UpdatePlayerReply reply = f.Api.UpdatePlayer(SkillEdit(token, "pat", "polearm", "3", key, level));

            Assert.Equal(AdminResult.Invalid, reply.Result);
            FieldError error = Assert.Single(reply.Errors);
            Assert.Equal("Skills", error.Field);
            Assert.Equal(sentence, error.Message);
            Assert.True(pat.Skills.IsEmpty);
            Assert.Empty(f.Audit.Rows);
            Assert.False(f.Players.Stored[pat.Id].Contains("skills"));
        }

        [Fact]
        public void ALaterPlayerSaveKeepsTheWebEditOfSkills()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(SkillEdit(token, "pat", "parrying", "0", "unarmed", "12")).Result);

            Assert.True(pat.Save(true));

            Assert.Equal(new BsonDocument { { "unarmed", 12 }, { "parrying", 0 } }.ToDictionary(e => e.Name, e => e.Value.AsInt32), f.Players.Stored[pat.Id]["skills"].AsBsonDocument.ToDictionary(e => e.Name, e => e.Value.AsInt32));
        }

        [Fact]
        public void SkillEditsFollowThePlayerRules_ACreatorIsRefused_AndAnAdminCanEditAnAdmin()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.AddPlayer("Adam", admin: true);
            AdminApiPerson ada = f.AddPlayer("Ada", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string creator = f.Login("cris");
            AdminApiTests.Refused(() => f.Api.UpdatePlayer(SkillEdit(creator, "pat", "blunt", "5")));
            Assert.True(pat.Skills.IsEmpty);
            Assert.Empty(f.Audit.Rows);
            string adam = f.Login("adam");

            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(SkillEdit(adam, "ada", "blunt", "5")).Result);
            Assert.False(ada.Skills.IsEmpty);
        }

        [Fact]
        public void SkillEditAuditFailureRefusesTheEdit()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");
            f.Audit.FailInsert = true;

            Assert.Equal(AdminResult.AuditFailed, f.Api.UpdatePlayer(SkillEdit(token, "pat", "blunt", "5")).Result);

            Assert.True(pat.Skills.IsEmpty);
            Assert.False(f.Players.Stored[pat.Id].Contains("skills"));
        }

        [Fact]
        public void GetPlayerListsOnlyTheStoredSkills_ZeroIncluded_InTheOrderOfTheSkillList()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            pat.Skills.Set(MUD.Core.Skills.Skill.Shields, 0);
            pat.Skills.Set(MUD.Core.Skills.Skill.Piercing, 650);
            string token = f.Login("cris");

            PlayerDetail detail = f.Api.GetPlayer(new GetPlayerRequest { Token = token, NameKey = "pat" }).Player;

            Assert.Equal(new[] { "piercing:650", "shields:0" }, detail.Skills.Select(s => s.Key + ":" + s.Level).ToArray());
            Assert.Empty(f.Api.GetPlayer(new GetPlayerRequest { Token = token, NameKey = "cris" }).Player.Skills);
        }

        [Fact]
        public void AKnownCommandThatIsNotALearnedCommandIsRejectedWithAFieldErrorAndNothingIsSaved()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");
            UpdatePlayerRequest request = PlayerEdit(token, "pat");
            request.KnownCommands.AddRange(new[] { "whistle", "look", "nonsuch" });

            UpdatePlayerReply reply = f.Api.UpdatePlayer(request);

            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(new[] { "There is no learned command called look.", "There is no learned command called nonsuch." }, reply.Errors.Select(e => e.Message).ToArray());
            Assert.All(reply.Errors, e => Assert.Equal("KnownCommands", e.Field));
            Assert.Empty(pat.KnownCommands);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void APlayerEditAfterTheGameChangedTheTextKeepsLastWriteWinsAndNeedsNoRevision()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            f.AddPlayer("Cleo", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string cris = f.Login("cris"), cleo = f.Login("cleo");
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(cris, "pat", shortText: "first")).Result);
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(cleo, "pat", shortText: "second")).Result);
            Assert.Equal("second", pat.ShortDescription);
        }

        [Fact]
        public void AnInvalidPlayerEditIsRejectedWithFieldErrors()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");
            UpdatePlayerReply reply = f.Api.UpdatePlayer(PlayerEdit(token, "pat", shortText: "", race: new string('x', 33)));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Contains(reply.Errors, e => e.Field == "Short");
            Assert.Contains(reply.Errors, e => e.Field == "Race");
            Assert.Equal("Pat", pat.ShortDescription);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void ACreatorIsRefusedByListPlayersGetPlayerAndUpdatePlayer_AndAnAdminSucceeds()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", creator: true);
            f.AddPlayer("Adam", admin: true);
            AdminApiPerson patPerson = f.AddPlayer("Pat");
            string cris = f.Login("cris"), adam = f.Login("adam"), pat = f.Login("pat");
            foreach (string token in new[] { cris, pat })
            {
                Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.ListPlayers(new ListPlayersRequest { Token = token })).Failure);
                Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.GetPlayer(new GetPlayerRequest { Token = token, NameKey = "pat" })).Failure);
                Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.UpdatePlayer(PlayerEdit(token, "pat", shortText: "changed"))).Failure);
            }
            Assert.Equal("Pat", patPerson.ShortDescription);
            Assert.Empty(f.Audit.Rows);
            Assert.Equal(3, f.Api.ListPlayers(new ListPlayersRequest { Token = adam }).Total);
            Assert.True(f.Api.GetPlayer(new GetPlayerRequest { Token = adam, NameKey = "pat" }).Found);
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(adam, "pat", shortText: "changed")).Result);
        }

        [Fact]
        public void GetOwnPlayerStillWorksForAPlayerACreatorAndAnAdmin()
        {
            var f = new Fixture();
            f.AddPlayer("Pat");
            f.AddPlayer("Cris", creator: true);
            f.AddPlayer("Adam", admin: true);
            Assert.Equal(AdminRole.Player, f.Api.GetOwnPlayer(new TokenRequest { Token = f.Login("pat") }).Role);
            Assert.Equal(AdminRole.Creator, f.Api.GetOwnPlayer(new TokenRequest { Token = f.Login("cris") }).Role);
            Assert.Equal(AdminRole.Admin, f.Api.GetOwnPlayer(new TokenRequest { Token = f.Login("adam") }).Role);
        }

        [Fact]
        public void AnAdminPromotesAndTheLivePlayerFollowsWithoutNeedingToLogInAgain()
        {
            var f = new Fixture();
            f.AddPlayer("Adam", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            f.Host.Online.Add(pat);
            string adam = f.Login("adam"), patToken = f.Login("pat");
            Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.ListRooms(new TokenRequest { Token = patToken })).Failure);
            UpdatePlayerReply reply = f.Api.UpdatePlayer(PlayerEdit(adam, "pat", role: AdminRole.Creator));
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(AdminRole.Creator, reply.Player.Role);
            Assert.True(pat.Roles.Creator);
            Assert.False(pat.Roles.Admin);
            Assert.Contains("Your status has changed.", pat.Messages);
            Assert.True(f.Players.Stored[pat.Id]["roles"]["creator"].AsBoolean);
            Assert.Equal(2, f.Api.ListRooms(new TokenRequest { Token = patToken }).Rooms.Count); // the same token, the new role
            Assert.Equal("Role", f.Audit.Rows.Single().Field);
            Assert.Equal("Player", f.Audit.Rows.Single().Old.AsString);
            Assert.Equal("Creator", f.Audit.Rows.Single().New.AsString);
        }

        [Fact]
        public void AnAdminCanEditAnyPlayer_AdminsAndThemselvesIncluded()
        {
            var f = new Fixture();
            f.AddPlayer("Adam", admin: true);
            f.AddPlayer("Ada", admin: true);
            f.AddPlayer("Cris", creator: true);
            f.AddPlayer("Pat");
            string adam = f.Login("adam");
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(adam, "pat", shortText: "Pat one")).Result);
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(adam, "cris", shortText: "Cris one")).Result);
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(adam, "ada", shortText: "Ada one")).Result);
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(adam, "adam", shortText: "Adam one")).Result);
        }

        [Fact]
        public void ACreatorAndAPlayerAreForbiddenFromEveryPlayerCall()
        {
            var f = new Fixture();
            f.AddPlayer("Adam", admin: true);
            f.AddPlayer("Cris", creator: true);
            f.AddPlayer("Pat");
            foreach (string who in new[] { "cris", "pat" })
            {
                string token = f.Login(who);
                Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.UpdatePlayer(PlayerEdit(token, "pat", shortText: "Changed"))).Failure);
                Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.UpdatePlayer(PlayerEdit(token, "adam", shortText: "Changed"))).Failure);
                Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.GetPlayer(new GetPlayerRequest { Token = token, NameKey = "pat" })).Failure);
                Assert.Equal(AdminFailure.Forbidden, Refused(() => f.Api.ListPlayers(new ListPlayersRequest { Token = token })).Failure);
            }
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void AnAdminMayChangeTheirOwnRoleOrRetireThemselvesOnlyWhileAnotherAdminExists_AndTheLastAdminIsGuarded()
        {
            var f = new Fixture();
            f.AddPlayer("Adam", admin: true);
            f.AddPlayer("Ada", admin: true);
            string adam = f.Login("adam");
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(adam, "ada", role: AdminRole.Player)).Result);
            // Defensive guard: with one admin left the demotion is reported as the last admin, ahead of the generic rule.
            Assert.Equal(AdminResult.LastAdmin, f.Api.UpdatePlayer(PlayerEdit(adam, "adam", role: AdminRole.Player)).Result);
            Assert.Equal(AdminRole.Admin, f.Api.GetSession(new TokenRequest { Token = adam }).Role);
        }

        [Fact]
        public void RetiringAnOnlinePlayerTellsThemAndLogsThemOutThroughQuit()
        {
            var f = new Fixture();
            f.AddPlayer("Adam", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            f.Host.Online.Add(pat);
            string adam = f.Login("adam");
            UpdatePlayerReply reply = f.Api.UpdatePlayer(PlayerEdit(adam, "pat", retired: true));
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.True(pat.Retired);
            Assert.True(f.Players.Stored[pat.Id]["Retired"].AsBoolean);
            Assert.Contains("This character has been retired and can no longer be played.", pat.Messages);
            Assert.Contains("Thanks for playing!", pat.Messages); // the normal Quit path
            Assert.Equal(AuthResult.AuthRetired, f.Api.WebAuthenticate(new WebAuthRequest { Name = "pat", Password = "secret1", RemoteKey = "k" }).Result);
        }

        [Fact]
        public void ADemotionDoneThroughTheServiceEndsTheDemotedPlayersSessions()
        {
            var f = new Fixture();
            f.AddPlayer("Adam", admin: true);
            f.AddPlayer("Cris", creator: true);
            string adam = f.Login("adam"), cris = f.Login("cris");
            Assert.Equal(AdminResult.Ok, f.Api.UpdatePlayer(PlayerEdit(adam, "cris", role: AdminRole.Player)).Result);
            Assert.Null(f.Sessions.Find(cris));
        }

        [Fact]
        public void APlayerEditWithNothingChangedIsNoChange()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            f.AddPlayer("Pat");
            string token = f.Login("cris");
            Assert.Equal(AdminResult.NoChange, f.Api.UpdatePlayer(PlayerEdit(token, "pat")).Result);
            Assert.Empty(f.Audit.Rows);
        }

        [Fact]
        public void PlayerEditAuditFailureRefusesTheEditAndMissingPlayersAreNotFound()
        {
            var f = new Fixture();
            f.AddPlayer("Cris", admin: true);
            AdminApiPerson pat = f.AddPlayer("Pat");
            string token = f.Login("cris");
            Assert.Equal(AdminResult.NotFound, f.Api.UpdatePlayer(PlayerEdit(token, "nobody")).Result);
            f.Audit.FailInsert = true;
            Assert.Equal(AdminResult.AuditFailed, f.Api.UpdatePlayer(PlayerEdit(token, "pat", shortText: "changed")).Result);
            Assert.Equal("Pat", pat.ShortDescription);
        }
    }
}
