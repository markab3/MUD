using System;
using System.Linq;
using MongoDB.Bson;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    /// <summary>
    /// ONE-TIME START-UP STEP, to be deleted by a later card once it has run on the live database (specs/ITEM_KINDS.md, Coins).
    /// A living used to have a whole number "gold". It now has a purse of coins. This step turns every stored player's gold number n (above 0) into a
    /// purse of one stack of n gold coins (n gold = n coins) and sets the old number to 0, so a second run finds nothing to do and writes nothing
    /// (the repository can only set fields, so the old field stays stored as 0 and is never read again). Item and template values are NOT changed.
    /// It reads and writes stored documents only (it runs before the world has players online); a failure is logged and the next start tries again.
    /// </summary>
    public sealed class GoldToCoinsMigration
    {
        public const string WriterName = "GoldToCoinsMigration";

        private readonly IPlayerRepository _players;
        private readonly Action<string> _log;

        public GoldToCoinsMigration(IPlayerRepository players, Action<string> log)
        {
            _players = players ?? throw new ArgumentNullException(nameof(players));
            _log = log ?? (_ => { });
        }

        /// <summary>Players given a purse by the last Run.</summary>
        public int Converted { get; private set; }

        public void Run()
        {
            Converted = 0;
            foreach (BsonDocument stored in _players.ListStoredGold())
            {
                string id = stored.GetValue("_id", BsonNull.Value).IsString ? stored["_id"].AsString : null;
                BsonValue gold = stored.GetValue(PlayerFields.OldGold, BsonNull.Value);
                if (id == null || !gold.IsNumeric || gold.ToInt64() <= 0) { continue; }

                var purse = new Purse();
                purse.Add((int)Math.Min(int.MaxValue, gold.ToInt64()));
                var set = new BsonDocument
                {
                    { PlayerFields.Purse, new BsonArray(purse.Contents.Select(stack => stack.ToBsonDocument(typeof(InventoryItem)))) },
                    { PlayerFields.OldGold, 0 },
                };
                if (_players.UpdateFields(id, set)) { Converted++; }
                else { _log(WriterName + ": player " + id + " could not be updated; it is tried again at the next start."); }
            }
            if (Converted > 0) { _log(WriterName + ": gave " + Converted + " player(s) a purse in place of the gold number."); }
        }
    }
}
