using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.Components;
using MUD.Core.GameObjects;
using MUD.Data;
using MUD.Core.Behaviors;

namespace MUD.Core.ItemTemplates
{
    // An item template (specs/ITEM_TEMPLATES.md, collection "item_template"): a reusable item definition kept in the library. The id is
    // "<area>.<local>" like a room key, so the area is the key prefix. Lists are never null. Field rules are ItemTemplateRules.
    public sealed class ItemTemplate : TemplateEntity
    {
        private List<BehaviorRef> _behaviors = new List<BehaviorRef>();

        // Free component data; null = none (nothing stored).
        [BsonElement("components", Order = 7)]
        [BsonIgnoreIfNull]
        public BsonDocument Components { get; set; }

        [BsonElement("behaviors", Order = 8)]
        public List<BehaviorRef> Behaviors { get { return _behaviors; } set { _behaviors = value ?? new List<BehaviorRef>(); } }

        // Item properties (specs/ITEM_TEMPLATES.md "Item properties"), the same four fields and rules as an InventoryItem; defaults are not
        // stored, and slots of a template that is not wearable are not stored.
        [BsonIgnore]
        public ItemProperties Properties
        {
            get { return _properties; }
            set { _properties = value ?? new ItemProperties(); }
        }

        private ItemProperties _properties = new ItemProperties();

        [BsonElement("weight", Order = 9)]
        [BsonDefaultValue((short)0)]
        [BsonIgnoreIfDefault]
        public short Weight { get { return (short)_properties.Weight; } set { _properties.Weight = value; } }

        [BsonElement("hands", Order = 10)]
        [BsonDefaultValue((byte)0)]
        [BsonIgnoreIfDefault]
        public byte Hands { get { return (byte)_properties.Hands; } set { _properties.Hands = value; } }

        [BsonElement("wearable", Order = 11)]
        [BsonDefaultValue(false)]
        [BsonIgnoreIfDefault]
        public bool Wearable { get { return _properties.Wearable; } set { _properties.Wearable = value; } }

        [BsonElement("slots", Order = 12)]
        public List<string> Slots { get { return _properties.Slots; } set { _properties.Slots = value; } }

        public bool ShouldSerializeSlots() { return Wearable && Slots.Count > 0; }

        // Armor, covered body parts and weapon wound bands (specs/WOUNDS.md 7.3), as on an InventoryItem.
        [BsonElement("armor", Order = 16)]
        public int Armor { get { return _properties.Armor; } set { _properties.Armor = value; } }

        public bool ShouldSerializeArmor() { return Wearable && Armor != 0; }

        [BsonElement("covers", Order = 17)]
        public List<string> Covers { get { return _properties.Covers; } set { _properties.Covers = value; } }

        public bool ShouldSerializeCovers() { return Wearable && Covers.Count > 0; }

        [BsonElement("woundBands", Order = 18)]
        public List<MUD.Core.Fighting.WoundBand> WoundBands { get { return _properties.WoundBands; } set { _properties.WoundBands = value; } }

        public bool ShouldSerializeWoundBands() { return WoundBands.Count > 0; }

        // Usable items (specs/ITEM_TEMPLATES.md "Usable items"): "food" or "wand"; null = an ordinary item. Uses and maxUses are not stored
        // when 0 (and are only meant for a usable template).
        [BsonElement("usable", Order = 13)]
        [BsonIgnoreIfNull]
        public string Usable { get; set; }

        [BsonElement("uses", Order = 14)]
        [BsonDefaultValue(0)]
        [BsonIgnoreIfDefault]
        public int Uses { get; set; }

        [BsonElement("maxUses", Order = 15)]
        [BsonDefaultValue(0)]
        [BsonIgnoreIfDefault]
        public int MaxUses { get; set; }

        // A new item (new id) holding a copy of everything the template defines (specs/ITEM_TEMPLATES.md "References"). Used by the importer
        // (reward) and the clone command. The copy is independent of the template afterwards. A usable template makes a Food or a Wand.
        public InventoryItem ToItem()
        {
            InventoryItem item = UsableItem.Create(Usable) ?? new InventoryItem();
            var usable = item as UsableItem;
            if (usable != null) { usable.Uses = Uses; usable.MaxUses = MaxUses; }
            item.ShortDescription = Short;
            item.LongDescription = Long;
            item.Handles = new List<string>(Handles);
            item.Adjectives = new List<string>(Adjectives);
            item.Plurals = new List<string>(Plurals);
            item.Components = ComponentsForItem();
            item.Behaviors = BehaviorsForItem();
            item.Properties = Properties.Normalised();
            return item;
        }

        // The free component object read in the GameObject shape { module: { name: { ... } } }. Entries that do not fit that shape (not an object,
        // or an object whose members are not objects) cannot be stored on an item and are skipped.
        public Dictionary<string, Dictionary<string, BsonDocument>> ComponentsForItem()
        {
            var result = new Dictionary<string, Dictionary<string, BsonDocument>>();
            if (Components == null) { return result; }
            foreach (BsonElement module in Components)
            {
                if (!module.Value.IsBsonDocument || !ComponentName.IsValidPart(module.Name)) { continue; }
                var named = new Dictionary<string, BsonDocument>();
                foreach (BsonElement part in module.Value.AsBsonDocument)
                {
                    if (part.Value.IsBsonDocument && ComponentName.IsValidPart(part.Name)) { named[part.Name] = part.Value.AsBsonDocument.DeepClone().AsBsonDocument; }
                }
                if (named.Count > 0) { result[module.Name] = named; }
            }
            return result;
        }

        public List<BehaviorRef> BehaviorsForItem()
        {
            return Behaviors.Where(b => b != null).Select(b => b.Clone()).ToList();
        }
    }
}
