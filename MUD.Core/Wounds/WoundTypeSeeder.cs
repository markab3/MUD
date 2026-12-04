using System;
using System.IO;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Wounds
{
    // Startup step like SeedMapSeeder: every wound type of the embedded file wound-types.json (the stored shape, section "woundTypes") that has
    // no record with its id is inserted. An existing record is NEVER overwritten, so edits made on the website survive. Idempotent.
    // A type deleted on the website is inserted again at the next start (the same as a deleted seed map).
    public static class WoundTypeSeeder
    {
        public const string ResourceName = "wound-types.json";

        public static string ReadEmbedded()
        {
            Assembly assembly = typeof(WoundTypeSeeder).Assembly;
            string name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(ResourceName, StringComparison.Ordinal));
            if (name == null) { return null; }
            using (var reader = new StreamReader(assembly.GetManifestResourceStream(name))) { return reader.ReadToEnd(); }
        }

        // Returns how many wound types were inserted.
        public static int Run(IWoundTypeRepository store, string json, Action<string> log, string by = "startup")
        {
            log = log ?? (_ => { });
            if (store == null || json == null) { return 0; }
            int inserted = 0;
            foreach (BsonValue entry in BsonDocument.Parse(json)["woundTypes"].AsBsonArray)
            {
                WoundType type = BsonSerializer.Deserialize<WoundType>(entry.AsBsonDocument);
                if (store.Get(type.Id) != null) { continue; }
                if (store.Insert(type, by))
                {
                    inserted++;
                    log("Wound types: '" + type.Id + "' seeded.");
                }
            }
            return inserted;
        }
    }
}
