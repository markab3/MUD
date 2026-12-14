namespace MUD.Core.GameObjects
{
    // A shield (specs/ITEM_KINDS.md): held in one hand. It has no numbers: the owner has not said what a shield does, and the later stance card adds
    // its fields.
    public class Shield : Holdable
    {
        public new const string KindName = "shield";

        public Shield() { Hands = 1; }

        public override string Kind { get { return KindName; } }

        public override ItemProperties Owned(ItemProperties properties)
        {
            ItemProperties holding = properties.Copy();
            holding.Hands = 1;
            return base.Owned(holding);
        }
    }
}
