using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // Reads a book of spells the issuer has on the person (specs/SPELLS.md section 6): each spell in it that the reader does not know is learned. The book is
    // not used up and a spell the reader already knows is not learned twice. There was no other read command.
    public class ReadCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "read" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Read a book of spells you are carrying, holding or wearing. You learn each spell in it that you do not know yet.\r\n \r\nSyntax: read <book>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string requested = (string)commandArgs[0];
            if (string.IsNullOrWhiteSpace(requested))
            {
                commandIssuer.ReceiveMessage("Read what? Syntax: read <book>");
                return;
            }
            Book book = Living.MatchAmong(requested, commandIssuer.ItemsOnPerson().OfType<Book>()).OfType<Book>().FirstOrDefault();
            if (book == null)
            {
                commandIssuer.ReceiveMessage(string.Format("You aren't carrying any {0} to read.", requested));
                return;
            }

            // A key the world has no spell for is skipped: there is nothing to learn from it.
            var learned = book.Spells.Where(key => commandIssuer.World.Spells.Get(key) != null && commandIssuer.World.Spells.Get(key).TeachTo(commandIssuer)).ToList();
            if (learned.Count == 0)
            {
                commandIssuer.ReceiveMessage(string.Format("You read {0} {1} but learn nothing new.", book.ShortDescription.GetArticle(), book.ShortDescription));
                return;
            }
            (commandIssuer as Player)?.Save(true);
            string names = learned.Select(key => commandIssuer.World.Spells.Get(key).DisplayName).GetListText();
            commandIssuer.ReceiveMessage(string.Format("You read {0} {1} and learn {2}.", book.ShortDescription.GetArticle(), book.ShortDescription, names));
        }
    }
}
