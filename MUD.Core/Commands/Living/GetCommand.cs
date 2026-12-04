using System.Collections.Generic;
using System.Linq;
using System.Text;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;
using MUD.Core.Behaviors;

namespace MUD.Core.Commands
{
    public class GetCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "get" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Get an object from your current surroundings.\r\n \r\nSyntax: get <object>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            if (string.IsNullOrWhiteSpace((string)commandArgs[0]))
            {
                commandIssuer.ReceiveMessage("Get what? Syntax: get <object>");
                return;
            }
            // Resolve the object(s) given the player's context.
            var matchedObjects = commandIssuer.MatchObjects(((string)commandArgs[0]).ToLower(), false, true, false, false);
            if (matchedObjects != null && matchedObjects.Length > 0)
            {
                // The items go through the item.take hook (a Before chain only when something is hooked, D3, D54); the
                // commit below is the move as it always was.
                var candidates = matchedObjects.OfType<InventoryItem>().ToList();
                string requested = (string)commandArgs[0];
                commandIssuer.MoveItemsThrough(BehaviorHooks.ItemTake, "get", candidates, allowed =>
                {
                    // Only move items that were actually removed from the room.
                    var movedObjects = new List<GameObject>();
                    // The weight limit is checked here, in the commit, after the Before chain: items that fit are taken in order.
                    var tooHeavy = new List<InventoryItem>();
                    foreach (InventoryItem currentItem in allowed)
                    {
                        if (!commandIssuer.CurrentLocation.Items.Contains(currentItem)) { continue; }
                        if (!commandIssuer.CanCarryMore(currentItem)) { tooHeavy.Add(currentItem); continue; }
                        commandIssuer.CurrentLocation.Items.Remove(currentItem);
                        commandIssuer.Inventory.Add(currentItem);
                        movedObjects.Add(currentItem);
                    }
                    foreach (InventoryItem heavy in tooHeavy)
                    {
                        commandIssuer.ReceiveMessage(string.Format("You can't carry any more: {0} {1} is too heavy.", heavy.ShortDescription.GetArticle(), heavy.ShortDescription));
                    }

                    if (movedObjects.Count > 0)
                    {
                        // Write-through. Player first, then room: a crash between the two duplicates the item rather than losing it.
                        (commandIssuer as Player)?.Save(true);
                        commandIssuer.CurrentLocation.SaveState();

                        string itemList = movedObjects.Select(ob => ob.ShortDescription).GetListText();
                        commandIssuer.ReceiveMessage(string.Format("You get {0}.", itemList));
                        commandIssuer.CurrentLocation.TellRoom(string.Format("{0} gets {1}.", commandIssuer.ShortDescription, itemList), new Living[] { commandIssuer });
                    }
                    else if (tooHeavy.Count == 0)
                    {
                        commandIssuer.ReceiveMessage(string.Format("You can't get any {0}.", requested));
                    }
                    return movedObjects;
                });
            }
            else
            {
                commandIssuer.ReceiveMessage(string.Format("You can't get any {0}.", (string)commandArgs[0]));
            }
        }
    }
}