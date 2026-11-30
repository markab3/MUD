using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.GameObjects
{
    // One entry of a living's held items: the item and the grip it is held with. A two-handed item is one entry with the grip
    // Both, never two entries. Stored as { Grip: "Right"|"Left"|"Both", Item: { ... } }.
    [BsonIgnoreExtraElements]
    public class HeldItem
    {
        public HeldItem() { }

        public HeldItem(InventoryItem item, Grip grip)
        {
            Item = item;
            Grip = grip;
        }

        [BsonRepresentation(MongoDB.Bson.BsonType.String)]
        public Grip Grip { get; set; }

        public InventoryItem Item { get; set; }

        // True when this entry occupies the given hand (a Both grip occupies each).
        public bool Occupies(Hand hand)
        {
            return Grip == Grip.Both || (Grip == Grip.Right && hand == Hand.Right) || (Grip == Grip.Left && hand == Hand.Left);
        }
    }
}
