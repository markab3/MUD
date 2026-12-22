using System.Collections.Generic;
using System.Linq;
using MUD.Core.Formatting;

namespace MUD.Core.GameObjects
{
    // An item that holds other items up to a capacity measured in weight (units of 0.1 oz) (specs/ITEM_KINDS.md section 3). Implemented by Pouch and
    // Knapsack. The interface declares the contents and the capacity only, so a Room could implement it later without a change: a room has no weight
    // and an unlimited capacity. The rules of adding and the weights are written here once, as members of the interface.
    public interface IContainer
    {
        // The items inside, in the order they were put in. Never null.
        List<InventoryItem> Contents { get; set; }

        // The most the CONTENTS may weigh (not the container's own weight). 0 holds nothing.
        int Capacity { get; set; }

        // The total weight of everything inside, each item with what it holds. Worked out when asked, never stored.
        int ContentsWeight { get { return Contents.Sum(item => item.TotalWeight); } }

        // True when the item is inside this container, directly or inside a container inside it.
        bool Holds(InventoryItem item)
        {
            foreach (InventoryItem inside in Contents)
            {
                if (ReferenceEquals(inside, item)) { return true; }
                if (inside is IContainer inner && inner.Holds(item)) { return true; }
            }
            return false;
        }

        // Puts the item inside, unless that makes a cycle or pushes the contents over the capacity (equal is allowed). Nothing changes when refused.
        ContainerAddResult Add(InventoryItem item)
        {
            if (ReferenceEquals(item, this)) { return ContainerAddResult.InsideItself; }
            if (item is IContainer itemContainer && this is InventoryItem self && itemContainer.Holds(self)) { return ContainerAddResult.InsideWhatItHolds; }
            // Compared as a difference so a huge capacity cannot overflow.
            if (item.TotalWeight > Capacity - ContentsWeight) { return ContainerAddResult.TooHeavy; }
            item.AddTo(Contents);
            return ContainerAddResult.Added;
        }

        // The line shown when the container is looked at: the direct contents by name, or that it is empty.
        string DescribeContents()
        {
            return Contents.Count == 0 ? "It is empty." : "It contains: " + Contents.Select(item => item.ShortDescription).GetListText() + ".";
        }
    }
}
