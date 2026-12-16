using System.Collections.Generic;

namespace MUD.Core.GameObjects
{
    // An item that can be worn, in the slots it takes (specs/ITEM_KINDS.md section 2). Implemented by Armor, Clothing and Knapsack; each declares the
    // stored properties. Wearable is always true on a class that implements this. Code asks the interface: `item is IWearable wearable`.
    public interface IWearable
    {
        bool Wearable { get; set; }

        List<string> Slots { get; set; }
    }
}
