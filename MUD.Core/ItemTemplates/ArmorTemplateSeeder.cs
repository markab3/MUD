using System;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.ItemTemplates
{
    // Seeds the armor and shield templates of the embedded file armor-templates.json the way WeaponTemplateSeeder seeds the weapons (once per id,
    // never overwriting, never bringing back a deleted one); its seeded ids are kept in the document "armor_templates" of the library meta collection.
    public static class ArmorTemplateSeeder
    {
        public const string ResourceName = "armor-templates.json";
        public const string MarkerId = "armor_templates";

        public static string ReadEmbedded() { return WeaponTemplateSeeder.ReadEmbedded(ResourceName); }

        // Returns how many item templates were inserted.
        public static int Run(IItemTemplateRepository store, ILibraryMetaRepository marker, string json, Action<string> log, string by = "startup")
        {
            return WeaponTemplateSeeder.Run(store, marker, json, log, MarkerId, by);
        }
    }
}
