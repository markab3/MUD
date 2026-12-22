using System;
using System.Linq;
using System.Text.RegularExpressions;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // buy <item> [count] (specs/SHOPS.md): takes items out of the stock of the shop this room is and pays the price (value x sell percent) from the purse.
    public class BuyCommand : ICommand
    {
        private static readonly Regex WithCount = new Regex(@"^(?<item>.+?)\s+(?<count>\d+)$");

        public string[] CommandKeywords { get => new string[] { "buy" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Buy an item from the shop you are in, or several of it. The price is paid in gold coins from your purse; see list.\r\n \r\nSyntax: buy <item> [count]"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            Room room = commandIssuer.CurrentLocation;
            Shop shop = room == null ? null : room.Shop;
            if (shop == null) { commandIssuer.ReceiveMessage("There is no shop here."); return; }
            string requested = ((string)commandArgs[0] ?? string.Empty).Trim();
            if (requested.Length == 0) { commandIssuer.ReceiveMessage("Buy what? Syntax: buy <item> [count]"); return; }

            int count = 1;
            Match withCount = WithCount.Match(requested);
            if (withCount.Success)
            {
                requested = withCount.Groups["item"].Value;
                if (!int.TryParse(withCount.Groups["count"].Value, out count) || count < 1) { commandIssuer.ReceiveMessage("You must buy at least one."); return; }
            }

            InventoryItem first = Living.MatchAmong(requested, shop.Contents).OfType<InventoryItem>().FirstOrDefault();
            if (first == null) { commandIssuer.ReceiveMessage(string.Format("The shop has no {0} for sale.", requested)); return; }
            var wanted = shop.Contents.Where(item => item.ShortDescription == first.ShortDescription && item.Value == first.Value).ToList();
            if (count > wanted.Count)
            {
                commandIssuer.ReceiveMessage(string.Format("The shop has only {0} of {1}.", wanted.Count, first.ShortDescription));
                return;
            }
            wanted = wanted.Take(count).ToList();

            long total = wanted.Sum(item => (long)shop.PriceOf(item));
            if (total > commandIssuer.Purse.Total)
            {
                commandIssuer.ReceiveMessage(string.Format("You need {0} for that and you have only {1} in your purse.", Coins.Text((int)Math.Min(total, int.MaxValue)), Coins.Text(commandIssuer.Purse.Total)));
                return;
            }
            // The price leaves the purse, so its weight does not count against the carry rule.
            if (commandIssuer.CarriedWeight - total + wanted.Sum(item => (long)item.TotalWeight) > Living.MaxCarriedWeight)
            {
                commandIssuer.ReceiveMessage("You can't carry that much: it is too heavy.");
                return;
            }

            commandIssuer.Purse.Take((int)total);
            foreach (InventoryItem item in wanted)
            {
                shop.Contents.Remove(item);
                commandIssuer.Inventory.Add(item);
            }
            // Write-through. Player first, then room: a crash between the two duplicates the item rather than losing it.
            (commandIssuer as Player)?.Save(true);
            room.SaveState();
            string itemList = wanted.Select(item => item.ShortDescription).GetListText();
            commandIssuer.ReceiveMessage(string.Format("You buy {0} for {1}.", itemList, Coins.Text((int)total)));
            room.TellRoom(string.Format("{0} buys {1}.", commandIssuer.DisplayName, itemList), new Living[] { commandIssuer });
        }
    }
}
