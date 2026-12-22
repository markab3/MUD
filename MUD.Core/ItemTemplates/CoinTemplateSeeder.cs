using System;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.ItemTemplates
{
    // Seeds the gold coin template of the embedded file coin-templates.json the way WeaponTemplateSeeder seeds the weapons (once per id, never
    // overwriting, never bringing back a deleted one); its seeded ids are kept in the document "coin_templates" of the library meta collection.
    public static class CoinTemplateSeeder
    {
        public const string ResourceName = "coin-templates.json";
        public const string MarkerId = "coin_templates";

        public static string ReadEmbedded() { return WeaponTemplateSeeder.ReadEmbedded(ResourceName); }

        // Returns how many item templates were inserted.
        public static int Run(IItemTemplateRepository store, ILibraryMetaRepository marker, string json, Action<string> log, string by = "startup")
        {
            return WeaponTemplateSeeder.Run(store, marker, json, log, MarkerId, by);
        }
    }
}
