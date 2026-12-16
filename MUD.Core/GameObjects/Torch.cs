using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.GameObjects
{
    // A torch (specs/ITEM_KINDS.md): held in one hand. It has no other fields and does nothing: no light, no fuel, no lit state.
    public class Torch : InventoryItem, IHoldable
    {
        public const string KindName = "torch";

        public Torch() { Hands = 1; }

        public override string Kind { get { return KindName; } }

        [BsonElement("hands")]
        [BsonDefaultValue((byte)0)]
        [BsonIgnoreIfDefault]
        public byte Hands { get { return (byte)Properties.Hands; } set { Properties.Hands = value; } }

        public override ItemProperties Owned(ItemProperties properties)
        {
            ItemProperties holding = properties.Copy();
            holding.Hands = 1;
            return base.Owned(holding);
        }
    }
}
