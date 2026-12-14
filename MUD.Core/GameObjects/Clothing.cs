namespace MUD.Core.GameObjects
{
    // Clothing (specs/ITEM_KINDS.md): worn, with the slots it takes, and nothing else. It protects nothing: combat never reads it. Always wearable.
    public class Clothing : InventoryItem
    {
        public const string KindName = "clothing";

        public Clothing() { Wearable = true; }

        public override string Kind { get { return KindName; } }

        public override bool OwnsWearing { get { return true; } }

        public override ItemProperties Owned(ItemProperties properties)
        {
            ItemProperties wearing = properties.Copy();
            wearing.Wearable = true;
            return base.Owned(wearing);
        }
    }
}
