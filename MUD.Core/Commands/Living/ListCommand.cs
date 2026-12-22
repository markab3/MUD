using System.Linq;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // list (specs/SHOPS.md): the stock of the shop this room is, one line per kind of item: name, price, count.
    public class ListCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "list" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "See what the shop you are in has for sale: each item with its price in gold and how many are in stock.\r\n \r\nSyntax: list"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            Shop shop = commandIssuer.CurrentLocation == null ? null : commandIssuer.CurrentLocation.Shop;
            if (shop == null) { commandIssuer.ReceiveMessage("There is no shop here."); return; }
            if (shop.Contents.Count == 0) { commandIssuer.ReceiveMessage("There is nothing for sale here."); return; }
            var lines = shop.Contents
                .GroupBy(item => new { item.ShortDescription, Price = shop.PriceOf(item) })
                .Select(group => string.Format("{0} - {1} gold ({2})", group.Key.ShortDescription, group.Key.Price, group.Count()));
            commandIssuer.ReceiveMessage(string.Join("\r\n", lines));
        }
    }
}
