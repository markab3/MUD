using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.Commands;

namespace MUD.Core.GameObjects
{
    // A wand: held, and each use is a charge. A wand with no charges left stays with its holder and fizzles.
    public class Wand : Holdable, IUsable
    {
        public new const string KindName = "wand";
        public const string VerbWord = "zap";

        public override string Kind { get { return KindName; } }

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

        public int Use(Living user) { return ((IUsable)this).Use(user); }
    }
}
