using System.Linq;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // value <item> (specs/SHOPS.md): what the shop this room is would pay for an item you are carrying (value x buy percent).
    public class ValueCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "value" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Ask the shop you are in what it would pay for an item you are carrying.\r\n \r\nSyntax: value <item>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            Shop shop = commandIssuer.CurrentLocation == null ? null : commandIssuer.CurrentLocation.Shop;
            if (shop == null) { commandIssuer.ReceiveMessage("There is no shop here."); return; }
            string requested = ((string)commandArgs[0] ?? string.Empty).Trim();
            if (requested.Length == 0) { commandIssuer.ReceiveMessage("Value what? Syntax: value <item>"); return; }

            InventoryItem item = Living.MatchAmong(requested, commandIssuer.Inventory).OfType<InventoryItem>().FirstOrDefault();
            if (item == null) { commandIssuer.ReceiveMessage(string.Format("You are not carrying any {0}.", requested)); return; }
            int payment = shop.PaymentFor(item);
            commandIssuer.ReceiveMessage(payment <= 0
                ? string.Format("The shop will not buy {0}: it is worth nothing.", item.ShortDescription)
                : string.Format("The shop would pay {0} gold for {1}.", payment, item.ShortDescription));
        }
    }
}
