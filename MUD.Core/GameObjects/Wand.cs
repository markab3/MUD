using MUD.Core.Commands;

namespace MUD.Core.GameObjects
{
    // A wand: each use is a charge. A wand with no charges left stays with its holder and fizzles.
    public class Wand : UsableItem
    {
        public const string KindName = "wand";
        public const string VerbWord = "zap";

        public override string Kind { get { return KindName; } }

        public override string Verb { get { return VerbWord; } }

        public override string EmptyText()
        {
            return string.Format("The {0} fizzles; it has no charges left.", ShortDescription);
        }

        public override void RunOut(Living user) { }

        // The command the wand supplies while it is on a living (Living.ResolveCommand). Built from the wand, never registered.
        public override ICommand SuppliedCommand()
        {
            return new WandCommand(this);
        }
    }
}
