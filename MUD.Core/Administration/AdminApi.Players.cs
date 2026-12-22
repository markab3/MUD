using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Components;
using MUD.Core.GameObjects;
using MUD.Core.Generation.Terrains;
using MUD.Core.Modules;
using MUD.Core.Repositories;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Skills;
using MUD.Data;

namespace MUD.Core.Administration
{
    // Listing and editing players.
    public sealed partial class AdminApi
    {
        public const string PlayerDescriptionChangedMessage = "Something about you feels different...";
        public const string PlayerRolesChangedMessage = "Your status has changed.";

        public ListPlayersReply ListPlayers(ListPlayersRequest request)
        {
            Authorize(request.Token, AdminRole.Admin);
            int pageSize = request.PageSize <= 0 ? DefaultPageSize : Math.Min(request.PageSize, MaxPageSize);
            int page = Math.Max(1, request.Page);
            int total;
            List<BsonDocument> documents = _players.ListSummaries(request.NameFilter, request.Descending, page, pageSize, out total);
            var reply = new ListPlayersReply { Total = total, Page = page, PageSize = pageSize };
            foreach (BsonDocument document in documents) { reply.Items.Add(SummaryFrom(document)); }
            return reply;
        }

        public GetPlayerReply GetPlayer(GetPlayerRequest request)
        {
            Authorize(request.Token, AdminRole.Admin);
            Player player = FindByNameKey(Normalize(request.NameKey));
            return player == null ? new GetPlayerReply { Found = false } : new GetPlayerReply { Found = true, Player = DetailFrom(player) };
        }

        public UpdatePlayerReply UpdatePlayer(UpdatePlayerRequest request)
        {
            return Mutate(request.Token, AdminRole.Admin, actor =>
            {
                try { return SavePlayer(actor, request); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Generic result: no exception text, no values.
                    _log("Player save failed (" + ex.GetType().Name + ").");
                    return new UpdatePlayerReply { Result = AdminResult.Failed };
                }
            });
        }

        private UpdatePlayerReply SavePlayer(Actor actor, UpdatePlayerRequest request)
        {
            Player target = FindByNameKey(Normalize(request.NameKey));
            if (target == null) { return new UpdatePlayerReply { Result = AdminResult.NotFound }; }
            AdminRole targetRole = RoleOf(target);
            PlayerDetail current = DetailFrom(target);

            // Defensive last-admin guard, ahead of the generic rule so it is reported as such.
            if (request.HasRole && AdminPlayerRules.WouldRemoveLastAdmin(targetRole, request.Role, _players.CountAdmins()))
            {
                return new UpdatePlayerReply { Result = AdminResult.LastAdmin, Player = current };
            }
            if (!AdminPlayerRules.CanEdit(actor.Role, targetRole)) { return new UpdatePlayerReply { Result = AdminResult.Forbidden, Player = current }; }

            AdminRole? roleChange = request.HasRole && request.Role != AdminRole.Unspecified && request.Role != targetRole ? request.Role : (AdminRole?)null;
            if (roleChange.HasValue && !AdminPlayerRules.CanSetRole(actor.Role, targetRole, roleChange.Value)) { return new UpdatePlayerReply { Result = AdminResult.Forbidden, Player = current }; }
            bool? retiredChange = request.HasRetired && request.Retired != target.Retired ? request.Retired : (bool?)null;
            if (retiredChange.HasValue && !AdminPlayerRules.CanSetRetired(actor.Role, targetRole)) { return new UpdatePlayerReply { Result = AdminResult.Forbidden, Player = current }; }

            AdminPlayerValidator.Result checkedPlayer = AdminPlayerValidator.Validate(request.ShortDescription, request.LongDescription, request.Race, request.Gender, request.Class, request.Guild);
            if (checkedPlayer.Errors.Count > 0)
            {
                var invalid = new UpdatePlayerReply { Result = AdminResult.Invalid, Player = current };
                invalid.Errors.AddRange(checkedPlayer.Errors);
                return invalid;
            }

            // The whole list of known commands comes with every edit: words are trimmed and lower-cased, blanks and repeats dropped (order kept).
            // Each must be a learned command.
            var requestedWords = new List<string>();
            var unknownWords = new List<string>();
            List<string> learned = _learnedCommands().ToList();
            foreach (string typed in request.KnownCommands)
            {
                string word = (typed ?? string.Empty).Trim().ToLowerInvariant();
                if (word.Length == 0 || requestedWords.Contains(word)) { continue; }
                requestedWords.Add(word);
                if (!learned.Contains(word)) { unknownWords.Add(word); }
            }
            if (unknownWords.Count > 0)
            {
                var unknown = new UpdatePlayerReply { Result = AdminResult.Invalid, Player = current };
                foreach (string word in unknownWords) { unknown.Errors.Add(AdminPlayerValidator.Error("KnownCommands", "There is no learned command called " + word + ".")); }
                return unknown;
            }

            // The whole list of skills the player will have comes with an edit. A level is typed text: a whole number, 0 or more, at most int.MaxValue.
            // A skill left out of the list is left as stored (nothing here removes a skill); for a repeated key the later entry wins.
            var requestedSkills = new Dictionary<Skill, int>();
            var skillErrors = new List<FieldError>();
            foreach (SkillSetting setting in request.Skills)
            {
                Skill skill = Skill.Find(setting.Key);
                if (skill == null) { skillErrors.Add(AdminPlayerValidator.Error("Skills", Skill.Refusal(setting.Key))); continue; }
                BigInteger level;
                if (!BigInteger.TryParse((setting.Level ?? string.Empty).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out level) || level < 0)
                {
                    skillErrors.Add(AdminPlayerValidator.Error("Skills", "The level of " + skill.Name + " must be a whole number, 0 or more."));
                }
                else if (level > int.MaxValue)
                {
                    skillErrors.Add(AdminPlayerValidator.Error("Skills", "The level of " + skill.Name + " cannot be more than " + int.MaxValue.ToString(CultureInfo.InvariantCulture) + "."));
                }
                else { requestedSkills[skill] = (int)level; }
            }
            if (skillErrors.Count > 0)
            {
                var badSkills = new UpdatePlayerReply { Result = AdminResult.Invalid, Player = current };
                badSkills.Errors.AddRange(skillErrors);
                return badSkills;
            }

            if (request.HasCoins && request.Coins < 0)
            {
                var badCoins = new UpdatePlayerReply { Result = AdminResult.Invalid, Player = current };
                badCoins.Errors.Add(AdminPlayerValidator.Error("Coins", "Coins must be a whole number, 0 or more."));
                return badCoins;
            }

            var set = new BsonDocument();
            var rows = new List<FieldChange>();
            FieldChange.OptionalText(PlayerFields.ShortDescription, target.ShortDescription, checkedPlayer.Short)?.Apply(rows, set);
            FieldChange.OptionalText(PlayerFields.LongDescription, target.LongDescription, checkedPlayer.Long)?.Apply(rows, set);
            FieldChange.OptionalText(PlayerFields.Race, target.Race, checkedPlayer.Race)?.Apply(rows, set);
            FieldChange.OptionalText(PlayerFields.Gender, target.Gender, checkedPlayer.Gender)?.Apply(rows, set);
            FieldChange.OptionalText(PlayerFields.Class, target.Class, checkedPlayer.Class)?.Apply(rows, set);
            FieldChange.OptionalText(PlayerFields.Guild, target.Guild, checkedPlayer.Guild)?.Apply(rows, set);
            bool textChanged = rows.Count > 0;
            // The coins replace the purse contents: the audit row shows the old and the new total, and the whole purse list is written.
            if (request.HasCoins && request.Coins != target.Purse.Total)
            {
                var newPurse = new Purse();
                newPurse.Add(request.Coins);
                rows.Add(new FieldChange(PlayerFields.Coins, target.Purse.Total, request.Coins));
                set[PlayerFields.Purse] = new BsonArray(newPurse.Contents.Select(stack => stack.ToBsonDocument(typeof(InventoryItem))));
            }
            bool knownChanged = !target.KnownCommands.SequenceEqual(requestedWords);
            if (knownChanged)
            {
                new FieldChange(PlayerFields.KnownCommands, new BsonArray(target.KnownCommands), new BsonArray(requestedWords)).Apply(rows, set);
            }
            // One audit row per skill that is added (old value absent, new "added, level N") or whose level differs (old level, new level).
            // The document written is the whole `skills` document the player will have, in the shape Living.StoredSkills stores.
            var newSkills = SkillLevels.FromStored(target.StoredSkills);
            var skillRows = new List<FieldChange>();
            foreach (Skill skill in Skill.All)
            {
                int level;
                if (!requestedSkills.TryGetValue(skill, out level)) { continue; }
                if (!target.Skills.Has(skill))
                {
                    skillRows.Add(new FieldChange("skills." + skill.Key, BsonNull.Value, "added, level " + level.ToString(CultureInfo.InvariantCulture)));
                }
                else if (target.Skills.Get(skill) != level)
                {
                    skillRows.Add(new FieldChange("skills." + skill.Key, target.Skills.Get(skill), level));
                }
                else { continue; }
                newSkills.Set(skill, level);
            }
            if (skillRows.Count > 0)
            {
                set[PlayerFields.Skills] = new BsonDocument(newSkills.ToStored().ToDictionary(e => e.Key, e => (object)e.Value));
                rows.AddRange(skillRows);
            }
            if (retiredChange.HasValue)
            {
                new FieldChange(PlayerFields.Retired, target.Retired, retiredChange.Value).Apply(rows, set);
            }
            Roles newRoles = null;
            if (roleChange.HasValue)
            {
                newRoles = new Roles { Creator = roleChange.Value >= AdminRole.Creator, Admin = roleChange.Value == AdminRole.Admin, CurrentDirectory = target.Roles.CurrentDirectory };
                set[PlayerFields.Roles] = newRoles.ToBsonDocument();
                rows.Add(new FieldChange("Role", targetRole.ToString(), roleChange.Value.ToString()));
            }
            if (rows.Count == 0) { return new UpdatePlayerReply { Result = AdminResult.NoChange, Player = current }; }

            List<AuditRecord> entries = BuildEntries(actor, "player", target.Id, target.PlayerName, rows);
            if (!TryAudit(entries)) { return new UpdatePlayerReply { Result = AdminResult.AuditFailed, Player = current }; }

            set[PlayerFields.WebUpdatedAt] = Now();
            bool written = _players.UpdateFields(target.Id, set);
            Finish(entries, written);
            if (!written) { return new UpdatePlayerReply { Result = AdminResult.Failed, Player = current }; }

            // Persisted; now the live object follows. Player.Save never writes these fields, so a later save cannot undo the edit.
            if (knownChanged) { target.KnownCommands = requestedWords.ToArray(); }
            // Player.Save writes the whole snapshot including `skills`, so the live object takes the new levels before any later save.
            foreach (Skill skill in Skill.All)
            {
                int level;
                if (requestedSkills.TryGetValue(skill, out level) && (!target.Skills.Has(skill) || target.Skills.Get(skill) != level)) { target.Skills.Set(skill, level); }
            }
            if (textChanged)
            {
                target.ShortDescription = checkedPlayer.Short;
                target.LongDescription = checkedPlayer.Long;
                target.Race = checkedPlayer.Race;
                target.Gender = checkedPlayer.Gender;
                target.Class = checkedPlayer.Class;
                target.Guild = checkedPlayer.Guild;
            }
            if (request.HasCoins) { target.Purse.SetTotal(request.Coins); }
            if (retiredChange.HasValue) { target.Retired = retiredChange.Value; }
            if (newRoles != null)
            {
                target.Roles.Creator = newRoles.Creator;
                target.Roles.Admin = newRoles.Admin;
            }

            bool online = _host.IsOnline(target);
            if (retiredChange == true)
            {
                // Retirement ends every web session at once, and an online player is told and logged out through the normal quit and save path.
                _sessions.RevokeAllFor(target.Id);
                if (online)
                {
                    target.ReceiveMessage(PlayerAccounts.RetiredMessage);
                    target.Quit();
                }
            }
            else if (online)
            {
                if (textChanged) { target.ReceiveMessage(PlayerDescriptionChangedMessage); }
                if (roleChange.HasValue) { target.ReceiveMessage(PlayerRolesChangedMessage); }
            }
            // A demotion ends the player's web sessions too (D31); the role is also re-read on every call, so nothing waits for this.
            if (roleChange.HasValue && roleChange.Value < targetRole) { _sessions.RevokeAllFor(target.Id); }
            return new UpdatePlayerReply { Result = AdminResult.Ok, Player = DetailFrom(target) };
        }

        private static PlayerDetail DetailFrom(Player player)
        {
            return new PlayerDetail
            {
                NameKey = player.NameKey ?? string.Empty,
                Name = player.PlayerName ?? string.Empty,
                ShortDescription = player.ShortDescription ?? string.Empty,
                LongDescription = player.LongDescription ?? string.Empty,
                Race = player.Race ?? string.Empty,
                Gender = player.Gender ?? string.Empty,
                Class = player.Class ?? string.Empty,
                Guild = player.Guild ?? string.Empty,
                KnownCommands = { player.KnownCommands },
                Retired = player.Retired,
                Coins = player.Purse.Total,
                Role = RoleOf(player),
                Skills = { Skill.All.Where(skill => player.Skills.Has(skill)).Select(skill => new PlayerSkill { Key = skill.Key, Level = player.Skills.Get(skill) }) }
            };
        }

        private static PlayerSummary SummaryFrom(BsonDocument document)
        {
            return new PlayerSummary
            {
                NameKey = Text(document, "NameKey") ?? string.Empty,
                Name = Text(document, "PlayerName") ?? string.Empty,
                Race = Text(document, "Race") ?? string.Empty,
                Class = Text(document, "Class") ?? string.Empty,
                Gender = Text(document, "Gender") ?? string.Empty,
                Location = Text(document, "CurrentLocationId") ?? string.Empty,
                Role = RoleFrom(document),
                Retired = Flag(document, "Retired")
            };
        }

        // The role stored on a player document: the roles component, admin before creator (D45).
        public static AdminRole RoleFrom(BsonDocument document)
        {
            BsonValue roles;
            if (!document.TryGetValue(PlayerFields.Roles, out roles) || !roles.IsBsonDocument) { return AdminRole.Player; }
            if (Flag(roles.AsBsonDocument, "admin")) { return AdminRole.Admin; }
            if (Flag(roles.AsBsonDocument, "creator")) { return AdminRole.Creator; }
            return AdminRole.Player;
        }
    }
}
