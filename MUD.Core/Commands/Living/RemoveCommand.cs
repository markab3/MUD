using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class RemoveCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "remove", "unwear" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Remove an item you are currently wearing. It goes back to what you are carrying.\r\n \r\nSyntax: remove <item>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        // The rules of removing: the item must be worn; it goes back to what the living is carrying. Never produces text.
        internal EquipResult Apply(Living wearer, InventoryItem item)
        {
            if (!wearer.WornItems.Remove(item)) { return EquipResult.Failed(EquipOutcome.NotAvailable, item); }
            wearer.Inventory.Add(item);
            return EquipResult.Done(item);
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string requested = (string)commandArgs[0];
            if (string.IsNullOrWhiteSpace(requested))
            {
                commandIssuer.ReceiveMessage("Remove what? Syntax: remove <item>");
                return;
            }
            var matched = Living.MatchAmong(requested, commandIssuer.WornItems).OfType<InventoryItem>().ToList();
            if (matched.Count == 0)
            {
                commandIssuer.ReceiveMessage("You aren't wearing that.");
                return;
            }

            bool changed = false;
            foreach (InventoryItem item in matched)
            {
                string name = item.ShortDescription.GetArticle() + " " + item.ShortDescription;
                if (Apply(commandIssuer, item).Succeeded)
                {
                    changed = true;
                    commandIssuer.ReceiveMessage(string.Format("You remove {0}.", name));
                    commandIssuer.CurrentLocation?.TellRoom(string.Format("{0} removes {1}.", commandIssuer.ShortDescription, name), new Living[] { commandIssuer });
                }
            }
            if (changed) { (commandIssuer as Player)?.Save(true); }
        }
    }
}