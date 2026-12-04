using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Repositories
{
    /// <summary>
    /// ONE-TIME START-UP STEP, to be deleted by a later card once it has run on the live database (MODULES 5.4, MODULE_THIEVESGUILD.md).
    /// Hide used to be a command.entered behavior (ThievesGuildHide) on each guild member plus a check of the guild string. It is now a learned command
    /// of the thievesguild module, which a living can use when "hide" is in its known commands. This step moves the stored players over:
    ///   - every player whose guild is "Thieves Guild" (exactly that text) is taught "hide" (appended to KnownCommands unless already there);
    ///   - every ThievesGuildHide behavior entry is removed from every player.
    /// Idempotent: a second run finds nothing to do and writes nothing. It reads and writes stored documents only (it is meant to run before the world
    /// has players online); a failure is logged and the next start tries again.
    /// </summary>
    public sealed class ThievesGuildHideMigration
    {
        public const string GuildName = "Thieves Guild";
        public const string HideWord = "hide";
        public const string RetiredBehaviorType = "ThievesGuildHide";

        private readonly IPlayerRepository _players;
        private readonly Action<string> _log;

        public ThievesGuildHideMigration(IPlayerRepository players, Action<string> log)
        {
            _players = players ?? throw new ArgumentNullException(nameof(players));
            _log = log ?? (_ => { });
        }

        /// <summary>Players taught hide by the last Run.</summary>
        public int Taught { get; private set; }

        /// <summary>Players whose ThievesGuildHide entries the last Run removed.</summary>
        public int Cleaned { get; private set; }

        public void Run()
        {
            Taught = 0;
            Cleaned = 0;
            foreach (BsonDocument stored in _players.ListGuildCommandsAndBehaviors())
            {
                string id = stored.GetValue("_id", BsonNull.Value).IsString ? stored["_id"].AsString : null;
                if (id == null) { continue; }

                var set = new BsonDocument();

                BsonValue guild = stored.GetValue("guild", BsonNull.Value);
                if (guild.IsString && guild.AsString == GuildName)
                {
                    List<string> known = KnownCommandsOf(stored);
                    if (!known.Contains(HideWord))
                    {
                        known.Add(HideWord);
                        set["KnownCommands"] = new BsonArray(known);
                        Taught++;
                    }
                }

                BsonValue behaviors = stored.GetValue("behaviors", BsonNull.Value);
                if (behaviors.IsBsonArray)
                {
                    List<BsonValue> kept = behaviors.AsBsonArray.Where(entry => !IsRetired(entry)).ToList();
                    if (kept.Count != behaviors.AsBsonArray.Count)
                    {
                        set["behaviors"] = new BsonArray(kept);
                        Cleaned++;
                    }
                }

                if (set.ElementCount == 0) { continue; }
                if (!_players.UpdateFields(id, set)) { _log("ThievesGuildHideMigration: player " + id + " could not be updated; it is tried again at the next start."); }
            }
            if (Taught > 0 || Cleaned > 0) { _log("ThievesGuildHideMigration: taught hide to " + Taught + " player(s) and removed the ThievesGuildHide behavior from " + Cleaned + " player(s)."); }
        }

        private static List<string> KnownCommandsOf(BsonDocument stored)
        {
            BsonValue known = stored.GetValue("KnownCommands", BsonNull.Value);
            if (!known.IsBsonArray) { return new List<string>(); }
            return known.AsBsonArray.Where(word => word.IsString).Select(word => word.AsString).ToList();
        }

        private static bool IsRetired(BsonValue entry)
        {
            return entry.IsBsonDocument && entry.AsBsonDocument.GetValue("type", BsonNull.Value).IsString
                && entry.AsBsonDocument["type"].AsString == RetiredBehaviorType;
        }
    }
}
