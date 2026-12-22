using System.Collections.Generic;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // coins (specs/ITEM_KINDS.md, Coins): one line for the purse, one for each container on the person that directly holds coins, then the total.
    public class CoinsCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "coins" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Show the coins you have: those in your purse, those in each container you have on you, and the total.\r\n \r\nSyntax: coins"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            var lines = new List<string>();
            if (commandIssuer.Purse.Total > 0) { lines.Add("In your purse you have " + Coins.Text(commandIssuer.Purse.Total) + "."); }
            foreach (KeyValuePair<InventoryItem, int> place in commandIssuer.ContainersWithCoins())
            {
                lines.Add("In your " + NameWithoutArticle(place.Key) + ", you have " + Coins.Text(place.Value) + ".");
            }
            if (lines.Count == 0) { commandIssuer.ReceiveMessage("You have no coins."); return; }
            lines.Add("All together, you have " + Coins.Text(commandIssuer.CoinsAltogether()) + ".");
            commandIssuer.ReceiveMessage(string.Join("\r\n", lines));
        }

        // The short description without its leading article (chosen): 'a leather satchel' is 'your leather satchel'.
        private static string NameWithoutArticle(InventoryItem item)
        {
            string name = item.ShortDescription ?? string.Empty;
            foreach (string article in new[] { "a ", "an ", "the " })
            {
                if (name.StartsWith(article, System.StringComparison.OrdinalIgnoreCase)) { return name.Substring(article.Length); }
            }
            return name;
        }
    }
}
