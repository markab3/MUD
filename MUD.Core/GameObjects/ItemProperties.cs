using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MUD.Core.Fighting;

namespace MUD.Core.GameObjects
{
    // What an item is as a physical thing a living can carry, wield or wear (specs/ITEM_TEMPLATES.md "Item properties"). The one home of
    // these four fields and their rules: an InventoryItem, an ItemTemplate and an area-file item definition each carry the fields and
    // read or take them as one ItemProperties value.
    //   Weight   - units of 0.1 oz (40 = 4 oz), 0..short.MaxValue, default 0.
    //   Hands    - 0 cannot be wielded, 1 one-handed, 2 two-handed (occupies both hands).
    //   Wearable - can be worn.
    //   Slots    - names of the body slots a worn item covers; only meaningful when Wearable. A wearable item with no slots is allowed.
    //   Armor    - whole number, 0 or more; only meaningful when Wearable (specs/WOUNDS.md 7.3).
    //   Covers   - names of the body parts (BodyPart) a worn item protects; only meaningful when Wearable. Separate from Slots.
    //   WoundBands - what a weapon inflicts (WoundBand); an item with none is not a weapon.
    //   MissLine - a weapon's miss line (specs/COMBAT.md R5), 0..100, default 30.
    //   Penetration - a weapon's penetration, 0 or more, default 0 (subtracted from every armor save chance).
    //   Scaling  - a shield's scaling in whole percent, 0 or more, default 100 (specs/COMBAT.md R3).
    public sealed class ItemProperties
    {
        public const int MaxHands = 2;
        public const int MaxSlots = 8;
        public const int MaxSlotLength = 30;
        public const int DefaultMissLine = 30;
        public const int MaxMissLine = 100;
        public const int DefaultScaling = 100;

        private static readonly Regex SlotName = new Regex("^[a-z]+([ _][a-z]+)*$", RegexOptions.CultureInvariant);

        private List<string> _slots = new List<string>();

        public int Weight { get; set; }

        // What the item is worth in gold (specs/SHOPS.md), 0 or more, default 0.
        public int Value { get; set; }

        public int Hands { get; set; }

        public bool Wearable { get; set; }

        public int Armor { get; set; }

        public int MissLine { get; set; } = DefaultMissLine;

        public int Penetration { get; set; }

        public int Scaling { get; set; } = DefaultScaling;

        private List<string> _covers = new List<string>();
        private List<WoundBand> _woundBands = new List<WoundBand>();

        // Never null.
        public List<string> Covers { get { return _covers; } set { _covers = value ?? new List<string>(); } }

        // Never null.
        public List<WoundBand> WoundBands { get { return _woundBands; } set { _woundBands = value ?? new List<WoundBand>(); } }

        // Never null.
        public List<string> Slots { get { return _slots; } set { _slots = value ?? new List<string>(); } }

        // Null when the properties may be stored, otherwise the first rule broken (a fixed sentence, nothing echoed). Slots given for an
        // item that is not wearable are not an error: Normalised() drops them.
        public string Check()
        {
            if (Weight < 0) { return "weight cannot be negative."; }
            if (Weight > short.MaxValue) { return "weight must be at most " + short.MaxValue + " (units of 0.1 oz)."; }
            if (Value < 0) { return "value cannot be negative."; }
            if (Hands < 0 || Hands > MaxHands) { return "hands must be 0 (not wieldable), 1 (one-handed) or 2 (two-handed)."; }
            if (Slots.Count > MaxSlots) { return "slots may have at most " + MaxSlots + " entries."; }
            foreach (string slot in Slots)
            {
                if (slot == null || slot.Length > MaxSlotLength || !SlotName.IsMatch(slot))
                {
                    return "each slot must be a lower-case name of at most " + MaxSlotLength + " characters, made of letters and single spaces or underscores.";
                }
            }
            if (Slots.Distinct().Count() != Slots.Count) { return "slots lists a slot twice."; }
            if (Armor < 0) { return "armor cannot be negative."; }
            if (MissLine < 0 || MissLine > MaxMissLine) { return "miss line must be from 0 to " + MaxMissLine + "."; }
            if (Penetration < 0) { return "penetration cannot be negative."; }
            if (Scaling < 0) { return "scaling cannot be negative."; }
            foreach (string part in Covers)
            {
                if (BodyPart.Named(part) == null) { return "each covered body part must be one of: " + string.Join(", ", BodyPart.All.Select(p => p.Name)) + "."; }
            }
            if (Covers.Distinct().Count() != Covers.Count) { return "covers lists a body part twice."; }
            foreach (WoundBand band in WoundBands)
            {
                string problem = band == null ? "a wound band is missing." : band.Check();
                if (problem != null) { return problem; }
            }
            return null;
        }

        // The properties as they are stored: slots, armor and covers are cleared when the item is not wearable.
        public ItemProperties Normalised()
        {
            return new ItemProperties
            {
                Weight = Weight, Value = Value, Hands = Hands, Wearable = Wearable, Slots = Wearable ? new List<string>(Slots) : new List<string>(),
                Armor = Wearable ? Armor : 0, Covers = Wearable ? new List<string>(Covers) : new List<string>(),
                WoundBands = WoundBands.Select(b => b.Copy()).ToList(),
                MissLine = MissLine, Penetration = Penetration, Scaling = Scaling,
            };
        }

        public ItemProperties Copy()
        {
            return new ItemProperties
            {
                Weight = Weight, Value = Value, Hands = Hands, Wearable = Wearable, Slots = new List<string>(Slots),
                Armor = Armor, Covers = new List<string>(Covers), WoundBands = WoundBands.Select(b => b.Copy()).ToList(),
                MissLine = MissLine, Penetration = Penetration, Scaling = Scaling,
            };
        }
    }
}
