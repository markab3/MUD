using System.Linq;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // The command a Wand supplies to the living who has it on their person (Wand.SuppliedCommand, read by Living.ResolveCommand).
    // It is never registered: not in World.AllCommands or any command set, not scanned, never taught. It exists only for as long as
    // the wand is carried, held or worn. The keywords are the wand's, "zap" and "use". Like the other commands it acts on the
    // wands the issuer has that match the name typed, so two wands answer to the same word.
    public class WandCommand : ICommand
    {
        private readonly Wand _wand;

        public WandCommand(Wand wand)
        {
            _wand = wand;
        }

        // The wand that supplies this command.
        public Wand Supplier { get => _wand; }

        public string[] CommandKeywords { get => new string[] { Wand.VerbWord, "use" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Zap a wand you are carrying, holding or wearing, spending one charge. A wand with no charges left fizzles and stays with you.\r\n \r\nSyntax: zap <item>   (or: use <item>)"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string requested = (string)commandArgs[0];
            if (string.IsNullOrWhiteSpace(requested))
            {
                commandIssuer.ReceiveMessage("Use what? Syntax: zap <object>");
                return;
            }
            Wand wand = Living.MatchAmong(requested, commandIssuer.ItemsOnPerson().OfType<Wand>()).OfType<Wand>().FirstOrDefault();
            if (wand == null)
            {
                commandIssuer.ReceiveMessage(string.Format("You aren't carrying any {0} to {1}.", requested, Wand.VerbWord));
                return;
            }
            if (wand.Uses <= 0)
            {
                commandIssuer.ReceiveMessage(wand.EmptyText());
                return;
            }

            ((IUsable)wand).Use(commandIssuer);
            commandIssuer.ReceiveMessage(string.Format("You zap the {0}. Nothing happens.", wand.ShortDescription));
        }
    }
}
