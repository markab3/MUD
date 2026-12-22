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

        public string HelpText { get => "Get an object from your current surroundings, or take it out of a container you have on you.\r\n \r\nSyntax: get <object>\r\n        get <object> from <container>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        private const string FromSeparator = " from ";

        // get <object> from <container> (specs/ITEM_KINDS.md section 7): takes the matching items out of a container the living has on the person, into
        // the carried items. Moving between places of the same living does not change the carried weight, so the carry limit is not checked.
        private static void GetFromContainer(Living commandIssuer, string argument)
        {
            string padded = " " + argument + " ";
            int at = padded.ToLower().IndexOf(FromSeparator);
            string requested = padded.Substring(0, at).Trim();
            string requestedContainer = padded.Substring(at + FromSeparator.Length).Trim();
            if (requested.Length == 0 || requestedContainer.Length == 0)
            {
                commandIssuer.ReceiveMessage("Get what from what? Syntax: get <object> from <container>");
                return;
            }
            InventoryItem target = Living.MatchAmong(requestedContainer, commandIssuer.ItemsOnPerson()).OfType<InventoryItem>().FirstOrDefault();
            if (target == null)
            {
                commandIssuer.ReceiveMessage(string.Format("You don't have any {0} to get things from.", requestedContainer));
                return;
            }
            var container = target as IContainer;
            if (container == null)
            {
                commandIssuer.ReceiveMessage(string.Format("You can't get anything from {0}: it is not a container.", target.ShortDescription));
                return;
            }
            // Only the direct contents are found (not the contents of a container inside it).
            var found = Living.MatchAmong(requested, container.Contents).OfType<InventoryItem>().ToList();
            if (found.Count == 0)
            {
                commandIssuer.ReceiveMessage(string.Format("There is no {0} in {1}.", requested, target.ShortDescription));
                return;
            }
            // A count typed in front of coins ('get 4 gold from satchel') takes that many from the first stack.
            int? count = null;
            if (found[0] is Coins stack && Coins.CountTyped(requested) is int typed)
            {
                string problem = stack.CountProblem(typed, "get");
                if (problem != null) { commandIssuer.ReceiveMessage(problem); return; }
                found = new List<InventoryItem> { stack };
                count = typed;
            }
            var taken = new List<InventoryItem>();
            foreach (InventoryItem item in found)
            {
                InventoryItem portion = item.Portion(count);
                item.TakeOut(container.Contents, portion);
                portion.AddTo(portion is Coins ? commandIssuer.Purse.Contents : commandIssuer.Inventory);
                taken.Add(portion);
            }
            (commandIssuer as Player)?.Save(true);
            commandIssuer.InterruptCasting("you picked something up");
            string itemList = taken.Select(i => i.ShortDescription).GetListText();
            commandIssuer.ReceiveMessage(string.Format("You get {0} from {1}.", itemList, target.ShortDescription));
            commandIssuer.CurrentLocation?.TellRoom(string.Format("{0} gets {1} from {2}.", commandIssuer.DisplayName, itemList, target.ShortDescription), new Living[] { commandIssuer });
        }

        // The weight rule: what is carried (Living.CarriedWeight) plus the item's total weight must not pass Living.MaxCarriedWeight.
        internal bool CanCarryMore(Living carrier, InventoryItem item)
        {
            return carrier.CarriedWeight + item.TotalWeight <= Living.MaxCarriedWeight;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            if (string.IsNullOrWhiteSpace((string)commandArgs[0]))
            {
                commandIssuer.ReceiveMessage("Get what? Syntax: get <object>");
                return;
            }
            int from = (" " + (string)commandArgs[0] + " ").ToLower().IndexOf(FromSeparator);
            if (from >= 0)
            {
                GetFromContainer(commandIssuer, (string)commandArgs[0]);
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
                // A count typed in front of coins ('get 5 copper') takes that many from the first stack.
                int? count = null;
                if (candidates.FirstOrDefault() is Coins stack && Coins.CountTyped(requested) is int typed)
                {
                    string problem = stack.CountProblem(typed, "get");
                    if (problem != null) { commandIssuer.ReceiveMessage(problem); return; }
                    candidates = new List<InventoryItem> { stack };
                    count = typed;
                }
                new ItemMove(commandIssuer, BehaviorHooks.ItemTake, "get", candidates, allowed =>
                {
                    // Only move items that were actually removed from the room.
                    var movedObjects = new List<GameObject>();
                    // The weight limit is checked here, in the commit, after the Before chain: items that fit are taken in order.
                    var tooHeavy = new List<InventoryItem>();
                    foreach (InventoryItem currentItem in allowed)
                    {
                        if (!commandIssuer.CurrentLocation.Items.Contains(currentItem)) { continue; }
                        InventoryItem portion = currentItem.Portion(count);
                        if (!CanCarryMore(commandIssuer, portion)) { tooHeavy.Add(portion); continue; }
                        currentItem.TakeOut(commandIssuer.CurrentLocation.Items, portion);
                        // Coins always go to the purse (chosen); everything else is carried.
                        portion.AddTo(portion is Coins ? commandIssuer.Purse.Contents : commandIssuer.Inventory);
                        movedObjects.Add(portion);
                    }
                    foreach (InventoryItem heavy in tooHeavy)
                    {
                        commandIssuer.ReceiveMessage(string.Format("You can't carry any more: {0} is too heavy.", heavy.NameWithArticle));
                    }

                    if (movedObjects.Count > 0)
                    {
                        commandIssuer.InterruptCasting("you picked something up");
                        // Write-through. Player first, then room: a crash between the two duplicates the item rather than losing it.
                        (commandIssuer as Player)?.Save(true);
                        commandIssuer.CurrentLocation.SaveState();

                        string itemList = movedObjects.Select(ob => ob.ShortDescription).GetListText();
                        commandIssuer.ReceiveMessage(string.Format("You get {0}.", itemList));
                        commandIssuer.CurrentLocation.TellRoom(string.Format("{0} gets {1}.", commandIssuer.DisplayName, itemList), new Living[] { commandIssuer });
                    }
                    else if (tooHeavy.Count == 0)
                    {
                        commandIssuer.ReceiveMessage(string.Format("You can't get any {0}.", requested));
                    }
                    return movedObjects;
                }).Run();
            }
            else
            {
                commandIssuer.ReceiveMessage(string.Format("You can't get any {0}.", (string)commandArgs[0]));
            }
        }
    }
}