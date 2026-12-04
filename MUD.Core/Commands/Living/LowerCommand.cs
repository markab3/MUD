using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class LowerCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "lower", "unwield", "unhold" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Lower an item you are currently holding. It goes back to what you are carrying.\r\n \r\nSyntax: lower <item>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        // The rules of lowering: the item must be held; it goes back to what the living is carrying. Never produces text.
        internal EquipResult Apply(Living holder, InventoryItem item)
        {
            HeldItem held = holder.HeldItems.FirstOrDefault(h => h != null && ReferenceEquals(h.Item, item));
            if (held == null) { return EquipResult.Failed(EquipOutcome.NotAvailable, item); }
            holder.HeldItems.Remove(held);
            holder.Inventory.Add(item);
            return EquipResult.Done(item);
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string requested = (string)commandArgs[0];
            if (string.IsNullOrWhiteSpace(requested))
            {
                commandIssuer.ReceiveMessage("Lower what? Syntax: lower <item>");
                return;
            }
            var heldItems = commandIssuer.HeldItems.Where(h => h != null && h.Item != null).Select(h => h.Item);
            var matched = Living.MatchAmong(requested, heldItems).OfType<InventoryItem>().ToList();
            if (matched.Count == 0)
            {
                commandIssuer.ReceiveMessage("You aren't holding that.");
                return;
            }

            bool changed = false;
            foreach (InventoryItem item in matched)
            {
                string name = item.ShortDescription.GetArticle() + " " + item.ShortDescription;
                if (Apply(commandIssuer, item).Succeeded)
                {
                    changed = true;
                    commandIssuer.ReceiveMessage(string.Format("You lower {0}.", name));
                    commandIssuer.CurrentLocation?.TellRoom(string.Format("{0} lowers {1}.", commandIssuer.ShortDescription, name), new Living[] { commandIssuer });
                }
            }
            if (changed) { (commandIssuer as Player)?.Save(true); }
        }
    }
}