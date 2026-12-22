using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.GameObjects
{
    // The purse of a living (specs/ITEM_KINDS.md, Coins): a built-in container in its own slot. It is not an item: it cannot be dropped, worn, sold or
    // listed, and it holds only Coins. It has no capacity limit; the weight of its coins is counted once, by Living.CarriedWeight. The stacks merge into one.
    public class Purse : IContainer
    {
        // The coin stacks inside (at most one, as they merge). Never null.
        public List<InventoryItem> Contents { get { return _contents ?? (_contents = new List<InventoryItem>()); } set { _contents = value; } }
        private List<InventoryItem> _contents;

        // No limit.
        [BsonIgnore]
        public int Capacity { get { return int.MaxValue; } set { } }

        // How many coins the purse holds.
        [BsonIgnore]
        public int Total { get { return Contents.OfType<Coins>().Sum(stack => stack.Count); } }

        // Only coins go in; a purse takes no other item.
        ContainerAddResult IContainer.Add(InventoryItem item)
        {
            if (!(item is Coins)) { return ContainerAddResult.NotCoins; }
            item.AddTo(Contents);
            return ContainerAddResult.Added;
        }

        // Puts count coins in (merging into the stack there).
        public void Add(int count)
        {
            if (count > 0) { new Coins(count).AddTo(Contents); }
        }

        // Takes count coins out. False, and nothing changes, when the purse holds fewer.
        public bool Take(int count)
        {
            if (count > Total) { return false; }
            foreach (Coins stack in Contents.OfType<Coins>().ToList())
            {
                int taken = Math.Min(count, stack.Count);
                if (taken == stack.Count) { Contents.Remove(stack); } else { stack.Count -= taken; }
                count -= taken;
            }
            return true;
        }

        // Makes the purse hold exactly count coins.
        public void SetTotal(int count)
        {
            Contents.Clear();
            Add(count);
        }
    }
}
