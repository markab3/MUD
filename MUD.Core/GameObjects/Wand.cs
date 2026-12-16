using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.Commands;

namespace MUD.Core.GameObjects
{
    // A wand: held, and each use is a charge. A wand with no charges left stays with its holder and fizzles.
    public class Wand : InventoryItem, IHoldable, IUsable
    {
        public const string KindName = "wand";
        public const string VerbWord = "zap";

        public override string Kind { get { return KindName; } }

        [BsonElement("hands")]
        [BsonDefaultValue((byte)0)]
        [BsonIgnoreIfDefault]
        public byte Hands { get { return (byte)Properties.Hands; } set { Properties.Hands = value; } }

        [BsonElement("uses")]
        public int Uses { get; set; }

        [BsonElement("maxUses")]
        public int MaxUses { get; set; }

        [BsonIgnore]
        public string Verb { get { return VerbWord; } }

        public string EmptyText()
        {
            return string.Format("The {0} fizzles; it has no charges left.", ShortDescription);
        }

        public void RunOut(Living user) { }

        // The command the wand supplies while it is on a living (Living.ResolveCommand). Built from the wand, never registered.
        public ICommand SuppliedCommand()
        {
            return new WandCommand(this);
        }

        InventoryItem IUsable.Item { get { return this; } }

    }
}
