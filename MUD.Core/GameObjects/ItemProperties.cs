using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MUD.Core.GameObjects
{
    // What an item is as a physical thing a living can carry, wield or wear (specs/ITEM_TEMPLATES.md "Item properties"). The one home of
    // these four fields and their rules: an InventoryItem, an ItemTemplate and an area-file item definition each carry the fields and
    // read or take them as one ItemProperties value.
    //   Weight   - units of 0.1 oz (40 = 4 oz), 0..short.MaxValue, default 0.
    //   Hands    - 0 cannot be wielded, 1 one-handed, 2 two-handed (occupies both hands).
    //   Wearable - can be worn.
    //   Slots    - names of the body slots a worn item covers; only meaningful when Wearable. A wearable item with no slots is allowed.
    public sealed class ItemProperties
    {
        public const int MaxHands = 2;
        public const int MaxSlots = 8;
        public const int MaxSlotLength = 30;

        private static readonly Regex SlotName = new Regex("^[a-z]+([ _][a-z]+)*$", RegexOptions.CultureInvariant);

        private List<string> _slots = new List<string>();

        public int Weight { get; set; }

        public int Hands { get; set; }

        public bool Wearable { get; set; }

        // Never null.
        public List<string> Slots { get { return _slots; } set { _slots = value ?? new List<string>(); } }

        // Null when the properties may be stored, otherwise the first rule broken (a fixed sentence, nothing echoed). Slots given for an
        // item that is not wearable are not an error: Normalised() drops them.
        public string Check()
        {
            if (Weight < 0) { return "weight cannot be negative."; }
            if (Weight > short.MaxValue) { return "weight must be at most " + short.MaxValue + " (units of 0.1 oz)."; }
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
            return null;
        }

        // The properties as they are stored: slots are cleared when the item is not wearable.
        public ItemProperties Normalised()
        {
            return new ItemProperties { Weight = Weight, Hands = Hands, Wearable = Wearable, Slots = Wearable ? new List<string>(Slots) : new List<string>() };
        }

        public ItemProperties Copy()
        {
            return new ItemProperties { Weight = Weight, Hands = Hands, Wearable = Wearable, Slots = new List<string>(Slots) };
        }
    }
}
