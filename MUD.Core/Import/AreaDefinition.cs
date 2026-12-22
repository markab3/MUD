using System.Linq;
using System.Collections.Generic;

namespace MUD.Core.Import
{
    // Parsed, defaults-resolved form of an area file (specs/ROOM_FILES.md section 4).
    public class AreaDefinition
    {
        public string Prefix { get; set; }

        public string Name { get; set; }

        // Optional one-line description from the area header; stored on the area record when the importer creates it (never overwrites).
        public string Description { get; set; }

        public List<RoomDefinition> Rooms { get; set; } = new List<RoomDefinition>();

        // The NPC templates of the file's 'npcs' list (specs/ROOM_FILES.md). Each is the stored entity itself: its id is the prefix, a dot and the file's key.
        public List<MUD.Core.NpcTemplates.NpcTemplate> Npcs { get; set; } = new List<MUD.Core.NpcTemplates.NpcTemplate>();
    }

    public class RoomDefinition
    {
        public string LocalKey { get; set; }

        public string FullKey { get; set; }

        public string Short { get; set; }

        public string Long { get; set; }

        // The room's night text; null when it has none. Same rules as Long.
        public string NightDescription { get; set; }

        // Light level 0 to 255 (file key 'light'). 120 when absent.
        public byte Light { get; set; } = MUD.Core.GameObjects.Room.DefaultLight;

        // Open to the sky (file key 'outside'). False when absent.
        public bool Outside { get; set; }

        // Own sunset and sunrise texts (file keys 'sunsetMessage', 'sunriseMessage'); null means the default.
        public string SunsetMessage { get; set; }

        public string SunriseMessage { get; set; }

        public List<string> Handles { get; set; } = new List<string>();

        public List<string> Adjectives { get; set; } = new List<string>();

        public List<string> Plurals { get; set; } = new List<string>();

        public int? X { get; set; }

        public int? Y { get; set; }

        public int? Z { get; set; }

        public List<ExitDefinition> Exits { get; set; } = new List<ExitDefinition>();

        public List<FeatureDefinition> Features { get; set; } = new List<FeatureDefinition>();

        // The kind of the room (file key 'type', specs/ROOM_FILES.md section 4a): a word of Room.Kinds. 'room' when the file says nothing.
        public string Kind { get; set; } = MUD.Core.GameObjects.Room.PlainKindName;

        // The shop this room is (file key 'shop'): percents and the STARTING stock (specs/SHOPS.md); null unless the kind is shop.
        public MUD.Core.GameObjects.ShopRoom Shop { get; set; }

        public List<SearchPropertyDefinition> Properties { get; set; } = new List<SearchPropertyDefinition>();

        // Behavior entries from the 'behaviors:' list (owner decisions D5, D53). Features carry none (D14).
        public List<MUD.Core.Behaviors.BehaviorRef> Behaviors { get; set; } = new List<MUD.Core.Behaviors.BehaviorRef>();

        // Generator provenance from the room's 'x-gen' key (specs/TERRAIN_GENERATORS.md section 5.1). Null for authored rooms.
        public GenInfo Gen { get; set; }
    }

    public class GenInfo
    {
        public string Map { get; set; }

        public string Terrain { get; set; }

        public string Seed { get; set; }

        public int? LibVersion { get; set; }
    }

    public class ExitDefinition
    {
        public string Dir { get; set; }

        // Resolved full room key.
        public string To { get; set; }

        // Reverse exit name; consumed by reverse expansion, null afterwards.
        public string Reverse { get; set; }
    }

    public class FeatureDefinition
    {
        public string Short { get; set; }

        public string Long { get; set; }

        // The feature's night look text; null when it has none.
        public string NightDescription { get; set; }

        // Text appended to the room description. Null when the feature adds nothing.
        public string RoomLine { get; set; }

        public List<string> Handles { get; set; } = new List<string>();

        public List<string> Adjectives { get; set; } = new List<string>();

        public List<string> Plurals { get; set; } = new List<string>();

        // From the feature's 'x-gen' key: the library template this feature was generated from (section 5.2). Null when none.
        public string TemplateId { get; set; }

        public int? TemplateVersion { get; set; }
    }

    // The only room-file behavior today: "search" -> an entry of the room's search component.
    public class SearchPropertyDefinition
    {
        public string Id { get; set; }

        public string Target { get; set; }

        public int RefreshMs { get; set; }

        public ItemDefinition Reward { get; set; }

        // Optional: the entry grants a per-player flag instead of, or as well as, a reward.
        public DiscoveryDefinition Discovery { get; set; }
    }

    public class DiscoveryDefinition
    {
        public string Id { get; set; }

        public string Found { get; set; }

        public string Again { get; set; }
    }

    public class ItemDefinition
    {
        public string Short { get; set; }

        public string Long { get; set; }

        public List<string> Handles { get; set; } = new List<string>();

        public List<string> Adjectives { get; set; } = new List<string>();

        public List<string> Plurals { get; set; } = new List<string>();

        // Item properties as the file gives them (keys weight, hands, wearable, slots); null = the key is absent. With 'template:' an absent
        // key takes the template's value and a given key wins, as short and long do.
        public int? Weight { get; set; }

        // Gold value; null = the key is absent.
        public int? Value { get; set; }

        public int? Hands { get; set; }

        public bool? Wearable { get; set; }

        public List<string> Slots { get; set; }

        // A weapon's miss line and penetration and a shield's scaling percent (specs/COMBAT.md R8); null = the key is absent. Given with 'template:' a key wins over the template's.
        public int? MissLine { get; set; }

        public int? Penetration { get; set; }

        public int? Scaling { get; set; }

        // Armor, covered body parts and wound bands (specs/WOUNDS.md 7.3) have no file keys; they are carried from an item template only.
        public int Armor { get; set; }

        public List<string> Covers { get; set; } = new List<string>();

        public List<MUD.Core.Fighting.WoundBand> WoundBands { get; set; } = new List<MUD.Core.Fighting.WoundBand>();

        // The item properties these keys describe on top of base (null = none): each given key replaces the base value.
        public MUD.Core.GameObjects.ItemProperties PropertiesOver(MUD.Core.GameObjects.ItemProperties baseProperties)
        {
            var result = baseProperties == null ? new MUD.Core.GameObjects.ItemProperties() : baseProperties.Copy();
            if (Weight.HasValue) { result.Weight = Weight.Value; }
            if (Value.HasValue) { result.Value = Value.Value; }
            if (Hands.HasValue) { result.Hands = Hands.Value; }
            if (Wearable.HasValue) { result.Wearable = Wearable.Value; }
            if (Slots != null) { result.Slots = new List<string>(Slots); }
            if (MissLine.HasValue) { result.MissLine = MissLine.Value; }
            if (Penetration.HasValue) { result.Penetration = Penetration.Value; }
            if (Scaling.HasValue) { result.Scaling = Scaling.Value; }
            // No file key sets these: they come from the base (a template), or from this definition once the importer has stored them here.
            if (baseProperties == null)
            {
                result.Armor = Armor;
                result.Covers = new List<string>(Covers);
                result.WoundBands = WoundBands.Select(b => b.Copy()).ToList();
            }
            return result;
        }

        // Replaces the keys with the values of properties (every key given).
        public void SetProperties(MUD.Core.GameObjects.ItemProperties properties)
        {
            Weight = properties.Weight;
            Value = properties.Value;
            Hands = properties.Hands;
            Wearable = properties.Wearable;
            Slots = new List<string>(properties.Slots);
            MissLine = properties.MissLine;
            Penetration = properties.Penetration;
            Scaling = properties.Scaling;
            Armor = properties.Armor;
            Covers = new List<string>(properties.Covers);
            WoundBands = properties.WoundBands.Select(b => b.Copy()).ToList();
        }

        // 'template: <area>.<local>' in a search reward (specs/ROOM_FILES.md): the id to resolve at import time. Null for an inline reward.
        // While it is set, Short and Long are the file's overrides (null = take the template's).
        public string TemplateRef { get; set; }

        // Provenance recorded on the stored reward: set by the importer when it resolves TemplateRef, and read from 'x-gen' in an
        // exported file. Null when none.
        public string TemplateId { get; set; }

        public int? TemplateVersion { get; set; }

        // Copied from the template by the importer (a template of a kind makes a reward of that kind, specs/ITEM_KINDS.md section 8); null and 0 for an inline reward.
        public string Kind { get; set; }

        // The capacity of a pouch or knapsack copied from an item template; no file key sets it (specs/ITEM_KINDS.md section 8).
        public int Capacity { get; set; }

        // A Weapon template's polearm flag, copied from the template; null for any other kind or when the file does not say.
        public bool? Polearm { get; set; }

        // A Weapon template's damage skill, copied from the template; null for any other kind.

        public string Damage { get; set; }

        // A coins reward's number of coins (the file key 'count', or copied from a coins template).

        public int Count { get; set; } = 1;

        public int Uses { get; set; }

        public int MaxUses { get; set; }

        // Copied from the template by the importer; empty for an inline reward.
        public Dictionary<string, Dictionary<string, MongoDB.Bson.BsonDocument>> Components { get; set; }

        public List<MUD.Core.Behaviors.BehaviorRef> Behaviors { get; set; } = new List<MUD.Core.Behaviors.BehaviorRef>();
    }
}
