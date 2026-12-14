namespace MUD.Core.GameObjects
{
    // An item that is wielded or held in the hand (specs/ITEM_KINDS.md): it owns hands, 1 (one hand) or 2 (both). The base of Weapon, Shield and Wand;
    // a Holdable of its own is a held thing with no further fields (a torch). Only Weapon has wound bands.
    public class Holdable : InventoryItem
    {
        public const string KindName = "holdable";

        public override string Kind { get { return KindName; } }

        public override bool OwnsHands { get { return true; } }
    }
}
