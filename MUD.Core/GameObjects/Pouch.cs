using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.GameObjects
{
    // A pouch (specs/ITEM_KINDS.md section 3): carried, not worn, and holds items up to its capacity. Capacity 0 holds nothing.
    public class Pouch : InventoryItem, IContainer
    {
        public const string KindName = "pouch";

        public override string Kind { get { return KindName; } }

        // Embedded in this item's own document, each with its own class discriminator; omitted when empty.
        [BsonElement("contents")]
        public List<InventoryItem> Contents { get { return _contents ?? (_contents = new List<InventoryItem>()); } set { _contents = value; } }

        private List<InventoryItem> _contents;

        public bool ShouldSerializeContents() { return Contents.Count > 0; }

        [BsonElement("capacity")]
        [BsonDefaultValue(0)]
        [BsonIgnoreIfDefault]
        public int Capacity { get; set; }
    }
}
