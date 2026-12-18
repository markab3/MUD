using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Repositories
{
    /// <summary>
    /// ONE-TIME START-UP STEP, to be deleted by a later card once it has run on the live database (specs/SKILLS.md 3.7, specs/ITEM_KINDS.md).
    /// The size skills became fighting styles and a weapon's "handling" became hands plus a polearm flag. This step converts:
    ///   - the stored skills of every player: small and one-handed become single-weapon (the higher level when both are stored; an already stored
    ///     single-weapon level counts too); two-handed and polearm stay; the old keys are dropped;
    ///   - every stored weapon (players: carried, held, worn, inside containers; rooms: items on the floor and search rewards) and every item template
    ///     with a "handling" field: polearm becomes polearm true (hands 2), two-handed becomes hands 2, one-handed and small become hands 1; the field is removed.
    ///     The free component weaponSkills placeholder is not touched (none is stored or written by this code).
    /// Idempotent: a converted document has no old key left, so a second run finds nothing and writes nothing. It reads and writes stored documents only
    /// (it runs before the world has players online); a failure is logged and the next start tries again.
    /// </summary>
    public sealed class FightingStylesMigration
    {
        public const string WriterName = "FightingStylesMigration";

        private static readonly string[] SizeSkillsToSingleWeapon = { "small", "one-handed" };

        private readonly IPlayerRepository _players;
        private readonly IRoomRepository _rooms;
        private readonly IItemTemplateRepository _templates;
        private readonly Action<string> _log;

        public FightingStylesMigration(IPlayerRepository players, IRoomRepository rooms, IItemTemplateRepository templates, Action<string> log)
        {
            _players = players ?? throw new ArgumentNullException(nameof(players));
            _rooms = rooms ?? throw new ArgumentNullException(nameof(rooms));
            _templates = templates ?? throw new ArgumentNullException(nameof(templates));
            _log = log ?? (_ => { });
        }

        /// <summary>Players whose stored skills the last Run converted.</summary>
        public int PlayersWithSkills { get; private set; }

        /// <summary>Stored weapons (on players, in rooms) converted by the last Run.</summary>
        public int Weapons { get; private set; }

        /// <summary>Item templates converted by the last Run.</summary>
        public int Templates { get; private set; }

        public void Run()
        {
            PlayersWithSkills = 0;
            Weapons = 0;
            Templates = 0;

            foreach (BsonDocument stored in _players.ListStoredSkills())
            {
                string id = IdOf(stored);
                if (id == null) { continue; }
                if (!ConvertSkills(stored)) { continue; }
                PlayersWithSkills++;
                if (!_players.UpdateFields(id, new BsonDocument("skills", stored["skills"]))) { _log(WriterName + ": player " + id + " could not be updated; it is tried again at the next start."); }
            }

            foreach (BsonDocument stored in _players.ListStoredItems())
            {
                string id = IdOf(stored);
                if (id == null) { continue; }
                var set = new BsonDocument();
                foreach (string field in new[] { "Inventory", "WornItems" })
                {
                    if (ConvertAll(stored.GetValue(field, BsonNull.Value))) { set[field] = stored[field]; }
                }
                BsonValue held = stored.GetValue("HeldItems", BsonNull.Value);
                if (held.IsBsonArray && held.AsBsonArray.Select(entry => entry.IsBsonDocument ? entry.AsBsonDocument.GetValue("Item", BsonNull.Value) : BsonNull.Value).Count(item => ConvertItem(item)) > 0)
                {
                    set["HeldItems"] = held;
                }
                if (set.ElementCount > 0 && !_players.UpdateFields(id, set)) { _log(WriterName + ": player " + id + " could not be updated; it is tried again at the next start."); }
            }

            foreach (BsonDocument stored in _rooms.ListStoredItems())
            {
                string id = IdOf(stored);
                if (id == null) { continue; }
                var set = new BsonDocument();
                if (ConvertAll(stored.GetValue("Items", BsonNull.Value))) { set["Items"] = stored["Items"]; }
                BsonValue search = stored.GetValue("search", BsonNull.Value);
                BsonValue entries = search.IsBsonDocument ? search.AsBsonDocument.GetValue("entries", BsonNull.Value) : BsonNull.Value;
                if (entries.IsBsonArray && entries.AsBsonArray.Select(entry => entry.IsBsonDocument ? entry.AsBsonDocument.GetValue("reward", BsonNull.Value) : BsonNull.Value).Count(item => ConvertItem(item)) > 0)
                {
                    set["search"] = search;
                }
                if (set.ElementCount > 0 && !_rooms.UpdateFields(id, set)) { _log(WriterName + ": room " + id + " could not be updated; it is tried again at the next start."); }
            }

            foreach (ItemTemplate template in _templates.List())
            {
                if (!ConvertTemplate(template)) { continue; }
                if (_templates.Replace(template, WriterName)) { Templates++; }
                else { _log(WriterName + ": item template " + template.Id + " could not be updated; it is tried again at the next start."); }
            }

            if (PlayersWithSkills > 0 || Weapons > 0 || Templates > 0)
            {
                _log(WriterName + ": converted the skills of " + PlayersWithSkills + " player(s), " + Weapons + " stored weapon(s) and " + Templates + " item template(s).");
            }
        }

        private static string IdOf(BsonDocument stored)
        {
            return stored.GetValue("_id", BsonNull.Value).IsString ? stored["_id"].AsString : null;
        }

        // The stored skills document of a player, changed in place. False when it has no old key.
        private static bool ConvertSkills(BsonDocument stored)
        {
            BsonValue value = stored.GetValue("skills", BsonNull.Value);
            if (!value.IsBsonDocument) { return false; }
            BsonDocument skills = value.AsBsonDocument;
            if (!SizeSkillsToSingleWeapon.Any(skills.Contains)) { return false; }

            int single = LevelOf(skills, "single-weapon");
            foreach (string old in SizeSkillsToSingleWeapon)
            {
                single = Math.Max(single, LevelOf(skills, old));
                skills.Remove(old);
            }
            skills["single-weapon"] = single;
            return true;
        }

        private static int LevelOf(BsonDocument skills, string key)
        {
            BsonValue level = skills.GetValue(key, BsonNull.Value);
            return level.IsNumeric ? Math.Max(0, level.ToInt32()) : 0;
        }

        private bool ConvertAll(BsonValue items)
        {
            return items.IsBsonArray && items.AsBsonArray.Count(item => ConvertItem(item)) > 0;
        }

        // One stored item document (and what it contains), changed in place. True when it or an item inside it changed.
        private bool ConvertItem(BsonValue value)
        {
            if (!value.IsBsonDocument) { return false; }
            BsonDocument item = value.AsBsonDocument;
            bool changed = false;
            if (item.Contains("handling"))
            {
                BsonValue handling = item["handling"];
                string word = handling.IsString ? handling.AsString : string.Empty;
                if (word == "polearm") { item["polearm"] = true; }
                if (word == "polearm" || word == "two-handed") { item["hands"] = 2; }
                else if (word == "one-handed" || word == "small") { item["hands"] = 1; }
                item.Remove("handling");
                Weapons++;
                changed = true;
            }
            if (ConvertAll(item.GetValue("contents", BsonNull.Value))) { changed = true; }
            return changed;
        }

        // The item template converted in place; false when it has no handling.
        private static bool ConvertTemplate(ItemTemplate template)
        {
            if (template.LegacyHandling == null) { return false; }
            string word = template.LegacyHandling;
            if (word == "polearm") { template.Polearm = true; }
            if (word == "polearm" || word == "two-handed") { template.Hands = 2; }
            else if (word == "one-handed" || word == "small") { template.Hands = 1; }
            template.LegacyHandling = null;
            return true;
        }
    }
}
