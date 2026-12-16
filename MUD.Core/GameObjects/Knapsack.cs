using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.GameObjects
{
    // A knapsack (specs/ITEM_KINDS.md section 3): worn in the slots its template gives it, and holds items up to its capacity. Capacity 0 holds nothing.
    public class Knapsack : InventoryItem, IContainer, IWearable
    {
        public const string KindName = "knapsack";

        public Knapsack() { Wearable = true; }

        public override string Kind { get { return KindName; } }

        [BsonElement("wearable")]
        [BsonDefaultValue(false)]
        [BsonIgnoreIfDefault]
        public bool Wearable { get { return Properties.Wearable; } set { Properties.Wearable = value; } }

        [BsonElement("slots")]
        public List<string> Slots { get { return Properties.Slots; } set { Properties.Slots = value; } }

        public bool ShouldSerializeSlots() { return Wearable && Slots.Count > 0; }

        // Embedded in this item's own document, each with its own class discriminator; omitted when empty.
        [BsonElement("contents")]
        public List<InventoryItem> Contents { get { return _contents ?? (_contents = new List<InventoryItem>()); } set { _contents = value; } }

        private List<InventoryItem> _contents;

        public bool ShouldSerializeContents() { return Contents.Count > 0; }

        [BsonElement("capacity")]
        [BsonDefaultValue(0)]
        [BsonIgnoreIfDefault]
        public int Capacity { get; set; }

        public override ItemProperties Owned(ItemProperties properties)
        {
            ItemProperties wearing = properties.Copy();
            wearing.Wearable = true;
            return base.Owned(wearing);
        }
    }
}
