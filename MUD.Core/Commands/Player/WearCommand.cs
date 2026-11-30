using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class WearCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "wear" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }

        public string HelpText { get => "Wear an item you are carrying. It is refused if something you are wearing already covers any of the same body slots.\r\n \r\nSyntax: wear <item>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string requested = (string)commandArgs[0];
            if (string.IsNullOrWhiteSpace(requested))
            {
                commandIssuer.ReceiveMessage("Wear what? Syntax: wear <item>");
                return;
            }
            var matched = Living.MatchAmong(requested, commandIssuer.Inventory).OfType<InventoryItem>().ToList();
            if (matched.Count == 0)
            {
                commandIssuer.ReceiveMessage(string.Format("You aren't carrying any {0} to wear.", requested));
                return;
            }

            bool changed = false;
            foreach (InventoryItem item in matched)
            {
                string name = item.ShortDescription.GetArticle() + " " + item.ShortDescription;
                EquipResult result = commandIssuer.Wear(item);
                switch (result.Outcome)
                {
                    case EquipOutcome.Done:
                        changed = true;
                        commandIssuer.ReceiveMessage(string.Format("You wear {0}.", name));
                        commandIssuer.CurrentLocation?.TellRoom(string.Format("{0} wears {1}.", commandIssuer.ShortDescription, name), new Living[] { commandIssuer });
                        break;
                    case EquipOutcome.SlotTaken:
                        commandIssuer.ReceiveMessage(string.Format("You can't wear {0}: {1} {2} already covers {3}.", name, result.Blocker.ShortDescription.GetArticle(), result.Blocker.ShortDescription, result.Slot));
                        break;
                    default:
                        commandIssuer.ReceiveMessage("That can't be worn.");
                        break;
                }
            }
            if (changed) { (commandIssuer as Player)?.Save(true); }
        }
    }
}