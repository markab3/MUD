using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.GameObjects
{
    // Clothing (specs/ITEM_KINDS.md): worn, with the slots it takes, and nothing else. It protects nothing: combat never reads it. Always wearable.
    public class Clothing : InventoryItem, IWearable
    {
        public const string KindName = "clothing";

        public Clothing() { Wearable = true; }

        public override string Kind { get { return KindName; } }

        [BsonElement("wearable")]
        [BsonDefaultValue(false)]
        [BsonIgnoreIfDefault]
        public bool Wearable { get { return Properties.Wearable; } set { Properties.Wearable = value; } }

        [BsonElement("slots")]
        public List<string> Slots { get { return Properties.Slots; } set { Properties.Slots = value; } }

        public bool ShouldSerializeSlots() { return Wearable && Slots.Count > 0; }

        public override ItemProperties Owned(ItemProperties properties)
        {
            ItemProperties wearing = properties.Copy();
            wearing.Wearable = true;
            return base.Owned(wearing);
        }
    }
}
