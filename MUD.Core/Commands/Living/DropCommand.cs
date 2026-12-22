using System.Collections.Generic;
using System.Linq;
using System.Text;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;
using MUD.Core.Behaviors;

namespace MUD.Core.Commands
{
    public class DropCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "drop" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Drop an item in your inventory.\r\n \r\nSyntax: drop <object>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            if (string.IsNullOrWhiteSpace((string)commandArgs[0]))
            {
                commandIssuer.ReceiveMessage("Drop what? Syntax: drop <object>");
                return;
            }
            // Resolve the object(s) given the player's context.
            // Coins named are taken from the purse first.
            GameObject[] matchedObjects = Living.MatchAmong(((string)commandArgs[0]).ToLower(), commandIssuer.Purse.Contents);
            if (matchedObjects.Length == 0) { matchedObjects = commandIssuer.MatchObjects(((string)commandArgs[0]).ToLower(), true, false, false, false); }
            if (matchedObjects != null && matchedObjects.Length > 0)
            {
                // The items go through the item.drop hook (a Before chain only when something is hooked, D3, D54); the
                // commit below is the move as it always was.
                var candidates = matchedObjects.OfType<InventoryItem>().Where(item => commandIssuer.Inventory.Contains(item) || commandIssuer.Purse.Contents.Contains(item)).ToList();
                foreach (InventoryItem notCarried in matchedObjects.OfType<InventoryItem>().Except(candidates))
                {
                    commandIssuer.ReceiveMessage(string.Format("You are {0} {1} {2}: {3} it first.", commandIssuer.WornItems.Contains(notCarried) ? "wearing" : "holding", notCarried.ShortDescription.GetArticle(), notCarried.ShortDescription, commandIssuer.WornItems.Contains(notCarried) ? "remove" : "lower"));
                }
                if (candidates.Count == 0) { return; }
                string requested = (string)commandArgs[0];
                // A count typed in front of coins ('drop 20 brass') drops that many from the first stack.
                int? count = null;
                if (candidates[0] is Coins stack && Coins.CountTyped(requested) is int typed)
                {
                    string problem = stack.CountProblem(typed, "drop");
                    if (problem != null) { commandIssuer.ReceiveMessage(problem); return; }
                    candidates = new List<InventoryItem> { stack };
                    count = typed;
                }
                new ItemMove(commandIssuer, BehaviorHooks.ItemDrop, "drop", candidates, allowed =>
                {
                    // Only move items that were actually removed from the inventory.
                    var movedObjects = new List<GameObject>();
                    foreach (InventoryItem currentItem in allowed)
                    {
                        InventoryItem portion = currentItem.Portion(count);
                        if (currentItem.TakeOut(commandIssuer.Purse.Contents.Contains(currentItem) ? commandIssuer.Purse.Contents : commandIssuer.Inventory, portion))
                        {
                            portion.AddTo(commandIssuer.CurrentLocation.Items);
                            movedObjects.Add(portion);
                        }
                    }

                    if (movedObjects.Count > 0)
                    {
                        // Write-through. Room first, then player: a crash between the two duplicates the item rather than losing it.
                        commandIssuer.CurrentLocation.SaveState();
                        (commandIssuer as Player)?.Save(true);

                        string itemList = movedObjects.Select(ob => ob.ShortDescription).GetListText();
                        commandIssuer.ReceiveMessage(string.Format("You drop {0}.", itemList));
                        commandIssuer.CurrentLocation.TellRoom(string.Format("{0} drops {1}.", commandIssuer.DisplayName, itemList), new Living[] { commandIssuer });
                    }
                    else
                    {
                        commandIssuer.ReceiveMessage(string.Format("You don't have any {0} to drop.", requested));
                    }
                    return movedObjects;
                }).Run();
            }
            else
            {
                commandIssuer.ReceiveMessage(string.Format("You don't have any {0} to drop.", (string)commandArgs[0]));
            }
        }
    }
}