using System;
using System.IO;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.ItemTemplates
{
    // Startup step like WoundTypeSeeder: every item template of the embedded file weapon-templates.json (the stored shape, section "itemTemplates")
    // is inserted once. An existing template is NEVER overwritten (website edits win), and a template that was seeded once is never seeded again, so
    // one deleted on the website stays deleted. The ids already seeded are kept in the document "weapon_templates" of the library meta collection
    // (field "seeded", a list of template ids). Idempotent. Run it after the default area exists.
    public static class WeaponTemplateSeeder
    {
        public const string ResourceName = "weapon-templates.json";
        public const string MarkerId = "weapon_templates";
        public const string MarkerField = "seeded";

        public static string ReadEmbedded() { return ReadEmbedded(ResourceName); }

        public static string ReadEmbedded(string resourceName)
        {
            Assembly assembly = typeof(WeaponTemplateSeeder).Assembly;
            string name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(resourceName, StringComparison.Ordinal));
            if (name == null) { return null; }
            using (var reader = new StreamReader(assembly.GetManifestResourceStream(name))) { return reader.ReadToEnd(); }
        }

        // Returns how many item templates were inserted.
        public static int Run(IItemTemplateRepository store, ILibraryMetaRepository marker, string json, Action<string> log, string by = "startup")
        {
            return Run(store, marker, json, log, MarkerId, by);
        }

        // The same seeding with its own document of seeded ids (the armor templates keep theirs apart).
        public static int Run(IItemTemplateRepository store, ILibraryMetaRepository marker, string json, Action<string> log, string markerId, string by)
        {
            log = log ?? (_ => { });
            if (store == null || marker == null || json == null) { return 0; }
            BsonDocument stored = marker.GetRawDocument(markerId);
            BsonArray seeded = stored != null && stored.Contains(MarkerField) ? stored[MarkerField].AsBsonArray : new BsonArray();
            int inserted = 0;
            foreach (BsonValue entry in BsonDocument.Parse(json)["itemTemplates"].AsBsonArray)
            {
                ItemTemplate template = BsonSerializer.Deserialize<ItemTemplate>(entry.AsBsonDocument);
                if (seeded.Contains(template.Id)) { continue; }
                if (store.Get(template.Id) == null && store.Insert(template, by))
                {
                    inserted++;
                    log("Item templates: '" + template.Id + "' seeded.");
                }
                seeded.Add(template.Id);
                marker.UpsertFields(markerId, new BsonDocument(MarkerField, seeded), new BsonDocument());
            }
            return inserted;
        }
    }
}
