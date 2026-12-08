using System.Linq;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // Lets a creator remove an item (lying in the room or on the creator) or an NPC from the world. The rules (what can be removed, what is
    // refused, what is saved, who is told) live here. A removed instance can be made again from its template with clone.
    public class DestCommand : ICommand
    {
        private const string Usage = "Syntax: dest <target>";

        public string[] CommandKeywords { get => new string[] { "dest" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Creator; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText
        {
            get => "Remove an item or an NPC from the world.\r\n \r\n" + Usage + "\r\n \r\n" +
                "The target is the name of an item lying in this room, an item you carry, hold or wear, or an NPC in this room. Something that matches several things is refused: be more specific.\r\n" +
                "What an NPC carries is removed with it. Nothing is asked first. Players, rooms ('me' and 'here') and the features of a room cannot be removed.\r\n" +
                "An item or NPC made from a template is made again with clone; the template is not touched.\r\n \r\n" +
                "Example: dest bread";
        }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) ?? "" };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            if (!commandIssuer.Roles.Creator)
            {
                commandIssuer.ReceiveMessage("This is a creator only command. How did you get this?!");
                return;
            }

            var targetText = ((commandArgs != null && commandArgs.Length > 0 ? commandArgs[0] as string : null) ?? "").Trim();
            if (targetText.Length == 0) { commandIssuer.ReceiveMessage(Usage); return; }
            if (targetText == "me" || targetText == "here") { commandIssuer.ReceiveMessage("'me' and 'here' are not valid targets for dest."); return; }
            if (commandIssuer.CurrentLocation == null) { commandIssuer.ReceiveMessage("You are not in a room."); return; }

            var matches = commandIssuer.MatchObjects(targetText, true, true, true, true, true);
            if (matches.Length == 0) { commandIssuer.ReceiveMessage("You cannot find '" + targetText + "'."); return; }
            if (matches.Length > 1) { commandIssuer.ReceiveMessage("'" + targetText + "' matches more than one thing; be more specific."); return; }

            var target = matches[0];
            if (target is Player) { commandIssuer.ReceiveMessage("Players are not destroyed with dest."); return; }
            if (target is Feature) { commandIssuer.ReceiveMessage("Features belong to the room."); return; }

            var room = commandIssuer.CurrentLocation;
            if (target is NPC npc)
            {
                string name = npc.ShortDescription;
                // What the NPC carries, holds and wears goes with it (it is not dropped into the room). An NPC is not stored.
                npc.Inventory.Clear(); npc.WornItems.Clear(); npc.HeldItems.Clear();
                npc.RemoveFromWorld(char.ToUpper(name[0]) + name.Substring(1) + " vanishes.");
                commandIssuer.ReceiveMessage("You destroy " + name + ".");
                return;
            }

            var item = target as InventoryItem;
            if (item == null) { commandIssuer.ReceiveMessage("That cannot be destroyed with dest."); return; }

            if (room.Items.Remove(item))
            {
                room.SaveState();
            }
            else if (commandIssuer.RemoveFromPerson(item))
            {
                (commandIssuer as Player)?.Save(true);
            }
            commandIssuer.ReceiveMessage("You destroy " + item.ShortDescription + ".");
            room.TellRoom(commandIssuer.DisplayName + " destroys " + item.ShortDescription + ".", new Living[] { commandIssuer });
        }
    }
}
