using System.Linq;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class ZapCommand : ICommand
    {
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

            wand.Use(commandIssuer);
            commandIssuer.ReceiveMessage(string.Format("You zap the {0}. Nothing happens.", wand.ShortDescription));
        }
    }
}
