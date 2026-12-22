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

        // What an item made from this template is worth in gold (specs/SHOPS.md); not stored when 0.
        [BsonElement("value", Order = 29)]
        [BsonDefaultValue(0)]
        [BsonIgnoreIfDefault]
        public int Value { get { return _properties.Value; } set { _properties.Value = value; } }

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

        public bool ShouldSerializeSlots() { return Prototype is IWearable && Wearable && Slots.Count > 0; }

        // Armor, covered body parts and weapon wound bands (specs/WOUNDS.md 7.3), as on an InventoryItem.
        [BsonElement("armor", Order = 16)]
        public int Armor { get { return _properties.Armor; } set { _properties.Armor = value; } }

        public bool ShouldSerializeArmor() { return Prototype.OwnsArmor && Wearable && Armor != 0; }

        [BsonElement("covers", Order = 17)]
        public List<string> Covers { get { return _properties.Covers; } set { _properties.Covers = value; } }

        public bool ShouldSerializeCovers() { return Prototype.OwnsArmor && Wearable && Covers.Count > 0; }

        [BsonElement("woundBands", Order = 18)]
        public List<MUD.Core.Fighting.WoundBand> WoundBands { get { return _properties.WoundBands; } set { _properties.WoundBands = value; } }

        public bool ShouldSerializeWoundBands() { return Prototype.OwnsWoundBands && WoundBands.Count > 0; }

        // A weapon's miss line and penetration and a shield's scaling percent, as on an InventoryItem.
        [BsonElement("missLine", Order = 26)]
        public int MissLine { get { return _properties.MissLine; } set { _properties.MissLine = value; } }

        public bool ShouldSerializeMissLine() { return Prototype is Weapon && MissLine != ItemProperties.DefaultMissLine; }

        [BsonElement("penetration", Order = 27)]
        public int Penetration { get { return _properties.Penetration; } set { _properties.Penetration = value; } }

        public bool ShouldSerializePenetration() { return Prototype is Weapon && Penetration != 0; }

        [BsonElement("scaling", Order = 28)]
        public int Scaling { get { return _properties.Scaling; } set { _properties.Scaling = value; } }

        public bool ShouldSerializeScaling() { return Prototype is Shield && Scaling != ItemProperties.DefaultScaling; }

        public bool ShouldSerializeHands() { return Prototype is IHoldable && Hands != 0; }

        public bool ShouldSerializeWearable() { return Prototype is IWearable && Wearable; }

        // The kind of the item this template makes (specs/ITEM_KINDS.md section 5): food, wand, weapon, shield, torch, armor, clothing, pouch, knapsack or coins; null = a plain
        // item. Stored as "kind", omitted for a plain template. It replaces the field "usable" (see LegacyUsable).
        [BsonElement("kind", Order = 13)]
        [BsonIgnoreIfNull]
        public string Kind { get; set; }

        // TRANSITIONAL: the field "usable" of a template stored before the kinds. UsableItemMigration still reads it, and it is never written.
        [BsonElement("usable", Order = 19)]
        [BsonIgnoreIfNull]
        public string LegacyUsable { get; set; }

        // Uses and maxUses are not stored when 0 or when the kind is not a Food or a Wand.
        [BsonElement("uses", Order = 14)]
        public int Uses { get; set; }

        public bool ShouldSerializeUses() { return Prototype is IUsable && Uses != 0; }

        [BsonElement("maxUses", Order = 15)]
        public int MaxUses { get; set; }

        public bool ShouldSerializeMaxUses() { return Prototype is IUsable && MaxUses != 0; }

        // The capacity of a pouch or knapsack, in weight units; only for a container template and not stored when 0.
        [BsonElement("capacity", Order = 22)]
        public int Capacity { get; set; }

        public bool ShouldSerializeCapacity() { return Prototype is IContainer && Capacity != 0; }

        // A weapon's polearm flag; only for a weapon template and not stored when false.
        [BsonElement("polearm", Order = 20)]
        public bool Polearm { get; set; }

        public bool ShouldSerializePolearm() { return Prototype is Weapon && Polearm; }


        // How many coins the stack made from a coins template holds, 1 or more; only for a coins template.
        [BsonElement("count", Order = 30)]
        public int Count { get; set; } = 1;

        public bool ShouldSerializeCount() { return Prototype is Coins; }

        // TRANSITIONAL: the field "handling" of a template stored before the fighting styles. FightingStylesMigration still reads it, and it is never written.
        [BsonElement("handling", Order = 25)]
        [BsonIgnoreIfNull]
        public string LegacyHandling { get; set; }

        // A weapon's damage skill (a stored skill key); only for a weapon template and not stored when empty.

        [BsonElement("damage", Order = 21)]
        public string Damage { get; set; }

        public bool ShouldSerializeDamage() { return Prototype is Weapon && !string.IsNullOrEmpty(Damage); }

        // A new item of this template's kind with nothing copied yet; the plain item for no kind or a word that is no kind. What the template
        // asks the item about the fields it owns.
        [BsonIgnore]
        public InventoryItem Prototype { get { return InventoryItem.Create(Kind) ?? new InventoryItem(); } }

        // A new item (new id) holding a copy of everything the template defines (specs/ITEM_TEMPLATES.md "References"). Used by the importer
        // (reward) and the clone command. The copy is independent of the template afterwards. The item is of the template's kind.
        public InventoryItem ToItem()
        {
            InventoryItem item = Prototype;
            var usable = item as IUsable;
            if (usable != null) { usable.Uses = Uses; usable.MaxUses = MaxUses; }
            var weapon = item as Weapon;
            if (weapon != null) { weapon.Polearm = Polearm; weapon.Damage = Damage; }
            // A container is made empty: a template has no contents.
            var container = item as IContainer;
            if (container != null) { container.Capacity = Capacity; }
            item.ShortDescription = Short;
            item.LongDescription = Long;
            item.Handles = new List<string>(Handles);
            item.Adjectives = new List<string>(Adjectives);
            item.Plurals = new List<string>(Plurals);
            item.Components = ComponentsForItem();
            item.Behaviors = BehaviorsForItem();
            item.Properties = item.Owned(Properties);
            // The descriptions of a stack of coins are made from its count.
            if (item is Coins coins)
            {
                coins.Count = Count;
            }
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
