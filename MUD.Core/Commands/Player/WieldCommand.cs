using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class WieldCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "wield", "hold" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }

        public string HelpText { get => "Hold an item you are carrying: one item per hand, and a two-handed item takes both. Without a side it goes in your dominant hand if that is free, otherwise the other hand.\r\n \r\nSyntax: wield <item> [left|right]"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            string remaining = this.StripKeyword(input).Trim();
            Hand? side = null;
            if (remaining.EndsWith(" left", System.StringComparison.OrdinalIgnoreCase)) { side = Hand.Left; remaining = remaining.Substring(0, remaining.Length - 5).Trim(); }
            else if (remaining.EndsWith(" right", System.StringComparison.OrdinalIgnoreCase)) { side = Hand.Right; remaining = remaining.Substring(0, remaining.Length - 6).Trim(); }
            return new object[] { remaining, side };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string requested = (string)commandArgs[0];
            Hand? side = (Hand?)commandArgs[1];
            if (string.IsNullOrWhiteSpace(requested))
            {
                commandIssuer.ReceiveMessage("Wield what? Syntax: wield <item> [left|right]");
                return;
            }
            var matched = Living.MatchAmong(requested, commandIssuer.Inventory).OfType<InventoryItem>().ToList();
            if (matched.Count == 0)
            {
                commandIssuer.ReceiveMessage(string.Format("You aren't carrying any {0} to wield.", requested));
                return;
            }

            bool changed = false;
            foreach (InventoryItem item in matched)
            {
                string name = item.ShortDescription.GetArticle() + " " + item.ShortDescription;
                EquipResult result = commandIssuer.Wield(item, side);
                switch (result.Outcome)
                {
                    case EquipOutcome.Done:
                        changed = true;
                        string where = result.Grip == Grip.Both ? "both hands" : "your " + (result.Grip == Grip.Right ? "right" : "left") + " hand";
                        commandIssuer.ReceiveMessage(string.Format("You hold {0} in {1}.", name, where));
                        commandIssuer.CurrentLocation?.TellRoom(string.Format("{0} holds {1}.", commandIssuer.ShortDescription, name), new Living[] { commandIssuer });
                        break;
                    case EquipOutcome.HandsBusy:
                        commandIssuer.ReceiveMessage(string.Format("Your hands are full: you are holding {0} {1}.", result.Blocker.ShortDescription.GetArticle(), result.Blocker.ShortDescription));
                        break;
                    default:
                        commandIssuer.ReceiveMessage("That can't be wielded.");
                        break;
                }
            }
            if (changed) { (commandIssuer as Player)?.Save(true); }
        }
    }
}