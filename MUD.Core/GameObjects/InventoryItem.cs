using System.Collections.Generic;
using MUD.Core.Formatting;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MUD.Core.Behaviors;

namespace MUD.Core.GameObjects
{
    public class InventoryItem : GameObject, IBehaviorHolder
    {
        public InventoryItem() {}

        // The word of the kind of this item (specs/ITEM_KINDS.md): "none" for a plain item; each kind class says its own. The one place an item says what it
        // is: combat, the item templates, the importer, the admin API all ask here and not their own tests of flags.
        public const string PlainKindName = "none";

        [BsonIgnore]
        public virtual string Kind { get { return PlainKindName; } }

        // The words for the kinds in an item template (field "kind"), besides the plain item.
        public static readonly IReadOnlyList<string> Kinds = new[] { Food.KindName, Wand.KindName, Weapon.KindName, Shield.KindName, Torch.KindName, GameObjects.Armor.KindName, Clothing.KindName, Pouch.KindName, Knapsack.KindName, Coins.KindName };

        // A new item of the kind, or null for an unknown kind (and for the plain word: a plain item is `new InventoryItem()`).
        public static InventoryItem Create(string kind)
        {
            if (kind == Food.KindName) { return new Food(); }
            if (kind == Wand.KindName) { return new Wand(); }
            if (kind == Weapon.KindName) { return new Weapon(); }
            if (kind == Shield.KindName) { return new Shield(); }
            if (kind == Torch.KindName) { return new Torch(); }
            if (kind == GameObjects.Armor.KindName) { return new GameObjects.Armor(); }
            if (kind == Clothing.KindName) { return new Clothing(); }
            if (kind == Pouch.KindName) { return new Pouch(); }
            if (kind == Knapsack.KindName) { return new Knapsack(); }
            if (kind == Coins.KindName) { return new Coins(); }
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

        // Which of the flat fields this kind owns. A field a kind does not own is not stored (cleared on save). Hands are owned by an IHoldable and
        // wearable and slots by an IWearable (specs/ITEM_KINDS.md section 2), so those two are asked of the interfaces and are no flags.

        // armor and covers.
        [BsonIgnore]
        public virtual bool OwnsArmor { get { return false; } }

        [BsonIgnore]
        public virtual bool OwnsWoundBands { get { return false; } }

        // The properties as this kind stores them: the fields the kind does not own are cleared. A kind that fixes a value does it here.
        public virtual ItemProperties Owned(ItemProperties properties)
        {
            ItemProperties copy = properties.Normalised();
            if (!(this is IHoldable)) { copy.Hands = 0; }
            if (!(this is IWearable)) { copy.Wearable = false; copy.Slots = new List<string>(); }
            if (!OwnsArmor) { copy.Armor = 0; copy.Covers = new List<string>(); }
            if (!OwnsWoundBands) { copy.WoundBands = new List<MUD.Core.Fighting.WoundBand>(); }
            if (!(this is Weapon)) { copy.MissLine = ItemProperties.DefaultMissLine; copy.Penetration = 0; }
            if (!(this is Shield)) { copy.Scaling = ItemProperties.DefaultScaling; }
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
        // Hands are stored by the IHoldable classes, wearable and slots by the IWearable classes (each declares its own property over this bundle).
        // The rules live on ItemProperties.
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

        // What the item is worth in gold (specs/SHOPS.md), stored as "value" and omitted when 0.
        [BsonElement("value")]
        [BsonDefaultValue(0)]
        [BsonIgnoreIfDefault]
        public int Value { get { return _properties.Value; } set { _properties.Value = value; } }

        // The weight of this item and of everything inside it, recursively (specs/ITEM_KINDS.md section 3, rules 2 and 3): worked out each time it is
        // asked, never stored. An item that is not an IContainer weighs its own weight. An int: a pack of heavy items exceeds a short.
        [BsonIgnore]
        public virtual int TotalWeight { get { return Weight + (this is IContainer container ? container.ContentsWeight : 0); } }

        // The name with its article, as the carried-items lines and messages say it. A stack of coins has the article in its description already.
        [BsonIgnore]
        public virtual string NameWithArticle { get { return ShortDescription.GetArticle() + " " + ShortDescription; } }

        // Moving items between places (a room's floor, a container, a living's carried items). For every item but a stack of coins the whole item
        // moves; Coins says how a count is split off a stack and how a stack merges (specs/ITEM_KINDS.md, Coins).
        // The part of this item that moves when the player gave a count: this item.
        public virtual InventoryItem Portion(int? count) { return this; }

        // Takes the portion out of the place; false when this item is not in it.
        public virtual bool TakeOut(List<InventoryItem> place, InventoryItem portion) { return place.Remove(this); }

        // Puts this item in the place.
        public virtual void AddTo(List<InventoryItem> place) { place.Add(this); }

        // The description, then (for a container) what is inside it.
        public override string Examine(Living examiner)
        {
            return this is IContainer container ? Examine() + "\r\n" + container.DescribeContents() : Examine();
        }

        // Armor, the covered body parts and the weapon's wound bands (specs/WOUNDS.md 7.3), stored flat like the others and omitted when
        // default. Armor and covers are not stored for an item that is not wearable.
        [BsonElement("armor")]
        public int Armor { get { return _properties.Armor; } set { _properties.Armor = value; } }

        public bool ShouldSerializeArmor() { return OwnsArmor && _properties.Wearable && Armor != 0; }

        [BsonElement("covers")]
        public List<string> Covers { get { return _properties.Covers; } set { _properties.Covers = value; } }

        public bool ShouldSerializeCovers() { return OwnsArmor && _properties.Wearable && Covers.Count > 0; }

        [BsonElement("woundBands")]
        public List<MUD.Core.Fighting.WoundBand> WoundBands { get { return _properties.WoundBands; } set { _properties.WoundBands = value; } }

        public bool ShouldSerializeWoundBands() { return OwnsWoundBands && WoundBands.Count > 0; }

        // A weapon's miss line and penetration, and a shield's scaling percent (specs/COMBAT.md R5, R3): stored flat, only by the kind that owns them and
        // only when not the default, so a stored item without them loads with the defaults 30, 0 and 100.
        [BsonElement("missLine")]
        public int MissLine { get { return _properties.MissLine; } set { _properties.MissLine = value; } }

        public bool ShouldSerializeMissLine() { return this is Weapon && MissLine != ItemProperties.DefaultMissLine; }

        [BsonElement("penetration")]
        public int Penetration { get { return _properties.Penetration; } set { _properties.Penetration = value; } }

        public bool ShouldSerializePenetration() { return this is Weapon && Penetration != 0; }

        [BsonElement("scaling")]
        public int Scaling { get { return _properties.Scaling; } set { _properties.Scaling = value; } }

        public bool ShouldSerializeScaling() { return this is Shield && Scaling != ItemProperties.DefaultScaling; }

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