using System.Collections.Generic;
using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // put <item> in <container> (specs/ITEM_KINDS.md section 7): moves carried items into a container the living has on the person. The rules of what
    // fits are the container's (IContainer.Add); this command finds the things and says the sentences. Moving between places of the same living does
    // not change the carried weight, so the carry limit is not checked.
    public class PutCommand : ICommand
    {
        private const string Separator = " in ";

        public string[] CommandKeywords { get => new string[] { "put" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Put an item you are carrying into a container you have on you (carried, held or worn). The container holds only up to its capacity. What is inside a container is not available until you take it out with get <object> from <container>.\r\n \r\nSyntax: put <object> in <container>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            string remaining = this.StripKeyword(input).Trim();
            string padded = " " + remaining + " ";
            int at = padded.ToLower().LastIndexOf(Separator);
            if (at < 0 || remaining.Length == 0) { return new object[] { string.Empty, string.Empty }; }
            string item = padded.Substring(0, at).Trim();
            string container = padded.Substring(at + Separator.Length).Trim();
            return new object[] { item, container };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string requested = (string)commandArgs[0];
            string requestedContainer = (string)commandArgs[1];
            if (string.IsNullOrWhiteSpace(requested) || string.IsNullOrWhiteSpace(requestedContainer))
            {
                commandIssuer.ReceiveMessage("Put what? Syntax: put <object> in <container>");
                return;
            }

            var onPerson = commandIssuer.ItemsOnPerson().ToList();
            // Coins named are taken from the purse first.
            var items = Living.MatchAmong(requested, commandIssuer.Purse.Contents).OfType<InventoryItem>().ToList();
            if (items.Count == 0) { items = Living.MatchAmong(requested, onPerson).OfType<InventoryItem>().ToList(); }
            if (items.Count == 0)
            {
                commandIssuer.ReceiveMessage(string.Format("You don't have any {0} to put away.", requested));
                return;
            }
            // The item is carried: one that is held or worn is refused as drop refuses it.
            foreach (InventoryItem notCarried in items.Where(i => !commandIssuer.Inventory.Contains(i) && !commandIssuer.Purse.Contents.Contains(i)).ToList())
            {
                commandIssuer.ReceiveMessage(string.Format("You are {0} {1} {2}: {3} it first.", commandIssuer.WornItems.Contains(notCarried) ? "wearing" : "holding", notCarried.ShortDescription.GetArticle(), notCarried.ShortDescription, commandIssuer.WornItems.Contains(notCarried) ? "remove" : "lower"));
            }
            items = items.Where(i => commandIssuer.Inventory.Contains(i) || commandIssuer.Purse.Contents.Contains(i)).ToList();
            if (items.Count == 0) { return; }

            InventoryItem target = Living.MatchAmong(requestedContainer, onPerson).OfType<InventoryItem>().FirstOrDefault();
            if (target == null)
            {
                commandIssuer.ReceiveMessage(string.Format("You don't have any {0} to put things in.", requestedContainer));
                return;
            }
            var container = target as IContainer;
            if (container == null)
            {
                commandIssuer.ReceiveMessage(string.Format("You can't put anything in {0}: it is not a container.", target.ShortDescription));
                return;
            }

            // A count typed in front of coins ('put 3 silver in satchel') puts that many from the first stack.
            int? count = null;
            if (items[0] is Coins stack && Coins.CountTyped(requested) is int typed)
            {
                string problem = stack.CountProblem(typed, "put");
                if (problem != null) { commandIssuer.ReceiveMessage(problem); return; }
                items = new List<InventoryItem> { stack };
                count = typed;
            }

            var moved = new List<InventoryItem>();
            foreach (InventoryItem carried in items)
            {
                InventoryItem item = carried.Portion(count);
                switch (container.Add(item))
                {
                    case ContainerAddResult.Added:
                        carried.TakeOut(commandIssuer.Purse.Contents.Contains(carried) ? commandIssuer.Purse.Contents : commandIssuer.Inventory, item);
                        moved.Add(item);
                        break;
                    case ContainerAddResult.InsideItself:
                        commandIssuer.ReceiveMessage(string.Format("You can't put {0} inside itself.", item.ShortDescription));
                        break;
                    case ContainerAddResult.InsideWhatItHolds:
                        commandIssuer.ReceiveMessage(string.Format("You can't put {0} inside {1}: {1} is inside {0}.", item.ShortDescription, target.ShortDescription));
                        break;
                    default:
                        commandIssuer.ReceiveMessage(string.Format("{0} can't hold {1}: it would hold more than its capacity.", target.ShortDescription, item.ShortDescription));
                        break;
                }
            }
            if (moved.Count == 0) { return; }

            (commandIssuer as Player)?.Save(true);
            string itemList = moved.Select(i => i.ShortDescription).GetListText();
            commandIssuer.ReceiveMessage(string.Format("You put {0} in {1}.", itemList, target.ShortDescription));
            commandIssuer.CurrentLocation?.TellRoom(string.Format("{0} puts {1} in {2}.", commandIssuer.DisplayName, itemList, target.ShortDescription), new Living[] { commandIssuer });
        }
    }
}
