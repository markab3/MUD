namespace MUD.Core.GameObjects
{
    // An item that can be wielded: held in one hand (1) or both (2) (specs/ITEM_KINDS.md section 2). Implemented by Weapon, Shield, Wand and Torch;
    // each declares the stored property (an interface cannot hold a field). Code asks the interface: `item is IHoldable holdable`.
    public interface IHoldable
    {
        byte Hands { get; set; }
    }
}
