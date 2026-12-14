using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MUD.Core.Behaviors;

namespace MUD.Core.GameObjects
{
    public class InventoryItem : GameObject, IBehaviorHolder
    {
        public InventoryItem() {}

        // The word of the kind of this item (specs/ITEM_KINDS.md): "none" for a plain item; each kind class says its own. The one place an item says what it
        // is: combat, the item templates, the importer, the admin API and ItemKindMigration all ask here and not their own tests of flags.
        public const string PlainKindName = "none";

        [BsonIgnore]
        public virtual string Kind { get { return PlainKindName; } }

        // The words for the kinds in an item template (field "kind"), besides the plain item.
        public static readonly IReadOnlyList<string> Kinds = new[] { Food.KindName, Wand.KindName, Holdable.KindName, Weapon.KindName, GameObjects.Armor.KindName, Clothing.KindName, Shield.KindName };

        // A new item of the kind, or null for an unknown kind (and for the plain word: a plain item is `new InventoryItem()`).
        public static InventoryItem Create(string kind)
        {
            if (kind == Food.KindName) { return new Food(); }
            if (kind == Wand.KindName) { return new Wand(); }
            if (kind == Holdable.KindName) { return new Holdable(); }
            if (kind == Weapon.KindName) { return new Weapon(); }
            if (kind == GameObjects.Armor.KindName) { return new GameObjects.Armor(); }
            if (kind == Clothing.KindName) { return new Clothing(); }
            if (kind == Shield.KindName) { return new Shield(); }
            return null;
        }

        // The kind word of a stored class discriminator name (the last entry of "_t"), or null for a plain item and for a name that is no kind.
        public static string KindOfClass(string className)
        {
            foreach (string kind in Kinds)
            {
                InventoryItem made = Create(kind);
                if (made.GetType().Name == className) { return kind; }
            }
            return null;
        }

        // Which of the flat fields this kind owns. A field a kind does not own is not stored (cleared on save). A plain item owns all of them,
        // as before the kinds existed, so a stored item of the old shape loads and saves unchanged until ItemKindMigration has made it a kind.
        [BsonIgnore]
        public virtual bool OwnsHands { get { return false; } }

        // wearable and slots.
        [BsonIgnore]
        public virtual bool OwnsWearing { get { return false; } }

        // armor and covers.
        [BsonIgnore]
        public virtual bool OwnsArmor { get { return false; } }

        [BsonIgnore]
        public virtual bool OwnsWoundBands { get { return false; } }

        // The properties as this kind stores them: the fields the kind does not own are cleared. A kind that fixes a value does it here.
        public virtual ItemProperties Owned(ItemProperties properties)
        {
            ItemProperties copy = properties.Normalised();
            if (!OwnsHands) { copy.Hands = 0; }
            if (!OwnsWearing) { copy.Wearable = false; copy.Slots = new List<string>(); }
            if (!OwnsArmor) { copy.Armor = 0; copy.Covers = new List<string>(); }
            if (!OwnsWoundBands) { copy.WoundBands = new List<MUD.Core.Fighting.WoundBand>(); }
            return copy;
        }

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

        public bool ShouldSerializeHands() { return OwnsHands && Hands != 0; }

        [BsonElement("wearable")]
        [BsonDefaultValue(false)]
        [BsonIgnoreIfDefault]
        public bool Wearable { get { return _properties.Wearable; } set { _properties.Wearable = value; } }

        public bool ShouldSerializeWearable() { return OwnsWearing && Wearable; }

        [BsonElement("slots")]
        public List<string> Slots { get { return _properties.Slots; } set { _properties.Slots = value; } }

        // Driver convention: slots are written only for a wearable item that has some.
        public bool ShouldSerializeSlots() { return OwnsWearing && Wearable && Slots.Count > 0; }

        // Armor, the covered body parts and the weapon's wound bands (specs/WOUNDS.md 7.3), stored flat like the others and omitted when
        // default. Armor and covers are not stored for an item that is not wearable.
        [BsonElement("armor")]
        public int Armor { get { return _properties.Armor; } set { _properties.Armor = value; } }

        public bool ShouldSerializeArmor() { return OwnsArmor && Wearable && Armor != 0; }

        [BsonElement("covers")]
        public List<string> Covers { get { return _properties.Covers; } set { _properties.Covers = value; } }

        public bool ShouldSerializeCovers() { return OwnsArmor && Wearable && Covers.Count > 0; }

        [BsonElement("woundBands")]
        public List<MUD.Core.Fighting.WoundBand> WoundBands { get { return _properties.WoundBands; } set { _properties.WoundBands = value; } }

        public bool ShouldSerializeWoundBands() { return OwnsWoundBands && WoundBands.Count > 0; }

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