using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.GameObjects
{
    // Armor (specs/ITEM_KINDS.md): worn, with the slots it takes, an armor value and the body parts it covers (specs/WOUNDS.md 7.3). Always wearable.
    public class Armor : InventoryItem, IWearable
    {
        public const string KindName = "armor";

        public Armor() { Wearable = true; }

        public override string Kind { get { return KindName; } }

        [BsonElement("wearable")]
        [BsonDefaultValue(false)]
        [BsonIgnoreIfDefault]
        public bool Wearable { get { return Properties.Wearable; } set { Properties.Wearable = value; } }

        [BsonElement("slots")]
        public List<string> Slots { get { return Properties.Slots; } set { Properties.Slots = value; } }

        public bool ShouldSerializeSlots() { return Wearable && Slots.Count > 0; }

        public override bool OwnsArmor { get { return true; } }

        public override ItemProperties Owned(ItemProperties properties)
        {
            ItemProperties wearing = properties.Copy();
            wearing.Wearable = true;
            return base.Owned(wearing);
        }
    }
}
