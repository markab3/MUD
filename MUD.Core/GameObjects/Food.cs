using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.Commands;

namespace MUD.Core.GameObjects
{
    // Food: each use is a serving; the last serving removes the item from the eater. Not held.
    public class Food : InventoryItem, IUsable
    {
        public const string KindName = "food";
        public const string VerbWord = "eat";

        public override string Kind { get { return KindName; } }

        [BsonElement("uses")]
        public int Uses { get; set; }

        [BsonElement("maxUses")]
        public int MaxUses { get; set; }

        [BsonIgnore]
        public string Verb { get { return VerbWord; } }

        public string EmptyText()
        {
            return string.Format("There is nothing left of the {0}.", ShortDescription);
        }

        public ICommand SuppliedCommand() { return null; }

        public void RunOut(Living user)
        {
            user.RemoveFromPerson(this);
            user.ReceiveMessage(string.Format("You finish the {0}.", ShortDescription));
        }

        InventoryItem IUsable.Item { get { return this; } }

        public int Use(Living user) { return ((IUsable)this).Use(user); }
    }
}
