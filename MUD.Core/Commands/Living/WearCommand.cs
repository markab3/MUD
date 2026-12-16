using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class WearCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "wear" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Wear an item you are carrying. It is refused if something you are wearing already covers any of the same body slots.\r\n \r\nSyntax: wear <item>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        // The rules of wearing (specs/LIVING_STATS.md "Equipment"): the item must be carried and wearable, and is refused when any worn
        // item already covers any of its slots (the first conflicting worn item and the slot are reported). Never produces text.
        internal EquipResult Apply(Living wearer, InventoryItem item)
        {
            if (!wearer.Inventory.Contains(item)) { return EquipResult.Failed(EquipOutcome.NotAvailable, item); }
            if (!(item is IWearable wearable) || !wearable.Wearable) { return EquipResult.Failed(EquipOutcome.NotWearable, item); }
            foreach (string slot in wearable.Slots)
            {
                InventoryItem covering = wearer.WornItems.FirstOrDefault(worn => worn is IWearable wornWearable && wornWearable.Slots.Contains(slot));
                if (covering != null) { return EquipResult.SlotBlocked(item, covering, slot); }
            }
            wearer.Inventory.Remove(item);
            wearer.WornItems.Add(item);
            return EquipResult.Done(item);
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
                EquipResult result = Apply(commandIssuer, item);
                switch (result.Outcome)
                {
                    case EquipOutcome.Done:
                        changed = true;
                        commandIssuer.ReceiveMessage(string.Format("You wear {0}.", name));
                        commandIssuer.CurrentLocation?.TellRoom(string.Format("{0} wears {1}.", commandIssuer.DisplayName, name), new Living[] { commandIssuer });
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