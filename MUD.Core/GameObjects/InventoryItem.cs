using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MUD.Core.Behaviors;

namespace MUD.Core.GameObjects
{
    public class InventoryItem : GameObject, IBehaviorHolder
    {
        public InventoryItem() {}

        // Behavior entries (owner decisions D5, D53): stored as the embedded array "behaviors". Not dispatched yet.
        [BsonElement("behaviors")]
        public List<BehaviorRef> Behaviors
        {
            // Never null, including for a stored document that has no behaviors element.
            get { return _behaviors ?? (_behaviors = new List<BehaviorRef>()); }
            set { _behaviors = value; }
        }

        private List<BehaviorRef> _behaviors;

        // Gameplay properties (specs/ITEM_TEMPLATES.md "Item properties"). Stored flat as weight, hands, wearable and slots, each omitted
        // when it has its default, so a stored item without them loads as 0 / 0 / false / empty and an item with defaults stores as before.
        // Slots on an item that is not wearable are not stored (cleared on save). The rules live on ItemProperties.
        [BsonIgnore]
        public ItemProperties Properties
        {
            get { return _properties; }
            set { _properties = value ?? new ItemProperties(); }
        }

        private ItemProperties _properties = new ItemProperties();

        [BsonElement("weight")]
        [BsonDefaultValue((short)0)]
        [BsonIgnoreIfDefault]
        public short Weight { get { return (short)_properties.Weight; } set { _properties.Weight = value; } }

        [BsonElement("hands")]
        [BsonDefaultValue((byte)0)]
        [BsonIgnoreIfDefault]
        public byte Hands { get { return (byte)_properties.Hands; } set { _properties.Hands = value; } }

        [BsonElement("wearable")]
        [BsonDefaultValue(false)]
        [BsonIgnoreIfDefault]
        public bool Wearable { get { return _properties.Wearable; } set { _properties.Wearable = value; } }

        [BsonElement("slots")]
        public List<string> Slots { get { return _properties.Slots; } set { _properties.Slots = value; } }

        // Driver convention: slots are written only for a wearable item that has some.
        public bool ShouldSerializeSlots() { return Wearable && Slots.Count > 0; }

        // Armor, the covered body parts and the weapon's wound bands (specs/WOUNDS.md 7.3), stored flat like the others and omitted when
        // default. Armor and covers are not stored for an item that is not wearable.
        [BsonElement("armor")]
        public int Armor { get { return _properties.Armor; } set { _properties.Armor = value; } }

        public bool ShouldSerializeArmor() { return Wearable && Armor != 0; }

        [BsonElement("covers")]
        public List<string> Covers { get { return _properties.Covers; } set { _properties.Covers = value; } }

        public bool ShouldSerializeCovers() { return Wearable && Covers.Count > 0; }

        [BsonElement("woundBands")]
        public List<MUD.Core.Fighting.WoundBand> WoundBands { get { return _properties.WoundBands; } set { _properties.WoundBands = value; } }

        public bool ShouldSerializeWoundBands() { return WoundBands.Count > 0; }

        // The item template this item was copied from at import time (specs/ITEM_TEMPLATES.md "References"). Null when not copied from
        // a template. Gameplay never reads these; they let a creator see which copies are stale.
        [BsonElement("templateId")]
        [BsonIgnoreIfNull]
        public string TemplateId { get; set; }

        // The version of that template when it was copied.
        [BsonElement("templateVersion")]
        [BsonIgnoreIfNull]
        public int? TemplateVersion { get; set; }

    }
}