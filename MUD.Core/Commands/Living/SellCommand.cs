using System;
using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // sell <item> (specs/SHOPS.md): gives a carried item (not worn or held) to the shop this room is for value x buy percent gold; the shop adds it to its stock.
    public class SellCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "sell" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Sell an item you are carrying to the shop you are in. Items you wear or hold must be taken off first. See value for what the shop pays.\r\n \r\nSyntax: sell <item>"; }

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
            if (requested.Length == 0) { commandIssuer.ReceiveMessage("Sell what? Syntax: sell <item>"); return; }

            // The coins of the purse are matched too, so they can be refused.
            var matched = Living.MatchAmong(requested, commandIssuer.Purse.Contents.Concat(commandIssuer.ItemsOnPerson())).OfType<InventoryItem>().ToList();
            if (matched.Count == 0) { commandIssuer.ReceiveMessage(string.Format("You don't have any {0} to sell.", requested)); return; }
            if (matched.Any(item => item is Coins))
            {
                commandIssuer.ReceiveMessage("The shop does not buy coins.");
                matched = matched.Where(item => !(item is Coins)).ToList();
            }
            // The item is carried: one that is held or worn is refused as drop refuses it.
            foreach (InventoryItem notCarried in matched.Where(item => !commandIssuer.Inventory.Contains(item)))
            {
                commandIssuer.ReceiveMessage(string.Format("You are {0} {1} {2}: {3} it first.", commandIssuer.WornItems.Contains(notCarried) ? "wearing" : "holding", notCarried.ShortDescription.GetArticle(), notCarried.ShortDescription, commandIssuer.WornItems.Contains(notCarried) ? "remove" : "lower"));
            }
            var carried = matched.Where(item => commandIssuer.Inventory.Contains(item)).ToList();
            foreach (InventoryItem worthless in carried.Where(item => shop.PaymentFor(item) <= 0))
            {
                commandIssuer.ReceiveMessage(string.Format("The shop will not buy {0}: it is worth nothing.", worthless.ShortDescription));
            }
            var sold = carried.Where(item => shop.PaymentFor(item) > 0).ToList();
            if (sold.Count == 0) { return; }

            long payment = sold.Sum(item => (long)shop.PaymentFor(item));
            foreach (InventoryItem item in sold)
            {
                commandIssuer.Inventory.Remove(item);
                shop.Contents.Add(item);
            }
            commandIssuer.Purse.Add((int)Math.Min(int.MaxValue - commandIssuer.Purse.Total, payment));
            // Write-through. Room first, then player: a crash between the two duplicates the item rather than losing it.
            room.SaveState();
            (commandIssuer as Player)?.Save(true);
            string itemList = sold.Select(item => item.ShortDescription).GetListText();
            commandIssuer.ReceiveMessage(string.Format("You sell {0} for {1}.", itemList, Coins.Text((int)payment)));
            room.TellRoom(string.Format("{0} sells {1}.", commandIssuer.DisplayName, itemList), new Living[] { commandIssuer });
        }
    }
}
