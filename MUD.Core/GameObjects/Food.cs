namespace MUD.Core.GameObjects
{
    // Food: each use is a serving; the last serving removes the item from the eater.
    public class Food : UsableItem
    {
        public const string KindName = "food";
        public const string VerbWord = "eat";

        public override string Kind { get { return KindName; } }

        public override string Verb { get { return VerbWord; } }

        public override string EmptyText()
        {
            return string.Format("There is nothing left of the {0}.", ShortDescription);
        }

        public override void RunOut(Living user)
        {
            user.RemoveFromPerson(this);
            user.ReceiveMessage(string.Format("You finish the {0}.", ShortDescription));
        }
    }
}
