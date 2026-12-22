using System;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Repositories
{
    /// <summary>
    /// ONE-TIME START-UP STEP, to be deleted by a later card once it has run on the live database (specs/ITEM_TEMPLATES.md "Item values").
    /// The weapon and armor templates were seeded before they had a value. This gives each already-stored default-area template the value of the
    /// seed file (weapon-templates.json, armor-templates.json) when its value is 0 and nobody has edited it (version still 1). A template a creator
    /// gave a value, or edited, is left alone. Idempotent: a template that has its value is not written again. Stored templates only.
    /// </summary>
    public sealed class DefaultItemValueMigration
    {
        public const string WriterName = "DefaultItemValueMigration";

        private readonly IItemTemplateRepository _templates;
        private readonly Action<string> _log;

        public DefaultItemValueMigration(IItemTemplateRepository templates, Action<string> log)
        {
            _templates = templates ?? throw new ArgumentNullException(nameof(templates));
            _log = log ?? (_ => { });
        }

        /// <summary>Templates given a value by the last Run.</summary>
        public int Updated { get; private set; }

        public void Run()
        {
            Updated = 0;
            foreach (string json in new[] { WeaponTemplateSeeder.ReadEmbedded(), ArmorTemplateSeeder.ReadEmbedded(), WeaponTemplateSeeder.ReadEmbedded("general-templates.json") })
            {
                if (json == null) { continue; }
                foreach (BsonValue entry in BsonDocument.Parse(json)["itemTemplates"].AsBsonArray)
                {
                    ItemTemplate seeded = BsonSerializer.Deserialize<ItemTemplate>(entry.AsBsonDocument);
                    ItemTemplate stored = _templates.Get(seeded.Id);
                    if (stored == null || stored.Value != 0 || stored.Version != 1 || seeded.Value <= 0) { continue; }
                    stored.Value = seeded.Value;
                    if (_templates.Replace(stored, WriterName)) { Updated++; }
                }
            }
            if (Updated > 0) { _log(WriterName + ": gave a value to " + Updated + " item template(s)."); }
        }
    }
}
