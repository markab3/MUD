using System;
using System.Collections.Generic;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Wounds
{
    // ONE-TIME start-up step, run next to WoundTypeSeeder and meant to be deleted by a later card once every live record has a damage type.
    // The wound types stored before the field "damageType" existed have none, and the seeder never overwrites, so this sets ONLY the damage type
    // of each stored wound type that has none, from the value of the same id in the embedded wound-types.json. Nothing else of the record changes
    // (not the version, not the numbers, not the texts: website edits stay); the write is stamped by "startup". A stored type with no damage type
    // and no entry in the file gets nothing and is logged. Idempotent: a record that has a damage type is not touched.
    public static class WoundDamageTypeBackfill
    {
        // Returns how many stored wound types were given a damage type.
        public static int Run(IWoundTypeRepository store, string json, Action<string> log, string by = "startup")
        {
            log = log ?? (_ => { });
            if (store == null || json == null) { return 0; }
            var shipped = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (BsonValue entry in BsonDocument.Parse(json)["woundTypes"].AsBsonArray)
            {
                WoundType type = BsonSerializer.Deserialize<WoundType>(entry.AsBsonDocument);
                shipped[type.Id] = type.DamageType;
            }
            int set = 0;
            foreach (WoundType stored in store.List())
            {
                if (stored.DamageType.Length > 0) { continue; }
                string damageType;
                if (!shipped.TryGetValue(stored.Id, out damageType) || damageType.Length == 0)
                {
                    log("Wound types: '" + stored.Id + "' has no damage type and the shipped file has none for it; left as it is.");
                    continue;
                }
                stored.DamageType = damageType;
                if (store.Replace(stored, by))
                {
                    set++;
                    log("Wound types: '" + stored.Id + "' given the damage type '" + damageType + "'.");
                }
            }
            return set;
        }
    }
}
