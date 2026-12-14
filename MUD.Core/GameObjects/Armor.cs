namespace MUD.Core.GameObjects
{
    // Armor (specs/ITEM_KINDS.md): worn, with the slots it takes, an armor value and the body parts it covers (specs/WOUNDS.md 7.3). Always wearable.
    public class Armor : InventoryItem
    {
        public const string KindName = "armor";

        public Armor() { Wearable = true; }

        public override string Kind { get { return KindName; } }

        public override bool OwnsWearing { get { return true; } }

        public override bool OwnsArmor { get { return true; } }

        public override ItemProperties Owned(ItemProperties properties)
        {
            ItemProperties wearing = properties.Copy();
            wearing.Wearable = true;
            return base.Owned(wearing);
        }
    }
}
