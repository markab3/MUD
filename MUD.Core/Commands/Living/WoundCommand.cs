using System;
using System.Linq;
using MUD.Core.GameObjects;
using MUD.Core.Wounds;

namespace MUD.Core.Commands
{
    /// <summary>
    /// 'wound &lt;living&gt; &lt;wound type&gt;': a creator command that puts a wound of the library on a living in the room, or on a named online
    /// player, so wounds can be tried before combat inflicts them (specs/WOUNDS.md).
    /// </summary>
    public class WoundCommand : ICommand
    {
        public const string Usage = "Syntax: wound <living> <wound type>";

        public string[] CommandKeywords { get => new string[] { "wound" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Creator; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText
        {
            get => "Wound a living with a wound type from the wound library.\r\n \r\n" + Usage + "\r\n \r\n" +
                "The living is somebody in your room, or a player who is online (named exactly, ignoring case). The wound type is its id or its name, " +
                "for example: wound rat gash, wound ann nasty slash.";
        }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            if (!commandIssuer.Roles.Creator)
            {
                commandIssuer.ReceiveMessage("This is a creator only command. How did you get this?!");
                return;
            }

            string[] words = ((commandArgs != null && commandArgs.Length > 0 ? commandArgs[0] as string : null) ?? string.Empty)
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2) { commandIssuer.ReceiveMessage(Usage); return; }

            WoundLibrary library = commandIssuer.World == null ? null : commandIssuer.World.WoundTypes;

            // Both the living and the wound type may be several words ("a rat", "nasty slash"): the first split whose wound part names a wound type.
            WoundType type = null;
            string livingText = null;
            for (int split = 1; split < words.Length && type == null; split++)
            {
                type = library == null ? null : library.Find(string.Join(" ", words.Skip(split)));
                if (type != null) { livingText = string.Join(" ", words.Take(split)); }
            }
            if (type == null)
            {
                commandIssuer.ReceiveMessage("There is no wound type '" + string.Join(" ", words.Skip(1)) + "'.");
                return;
            }

            Living target = FindTarget(commandIssuer, livingText);
            if (target == null)
            {
                commandIssuer.ReceiveMessage("You cannot find '" + livingText + "'.");
                return;
            }

            target.AddWound(type);

            string targetName = target is Player named && !string.IsNullOrEmpty(named.PlayerName) ? named.PlayerName : target.ShortDescription;
            commandIssuer.ReceiveMessage("You give " + targetName + " a " + type.Name + ".");
            Tell(target, WoundMessages.Fill(type.Messages.InflictedTarget, commandIssuer.ShortDescription, targetName));
            if (commandIssuer.CurrentLocation != null && ReferenceEquals(commandIssuer.CurrentLocation, target.CurrentLocation) && type.Messages.InflictedRoom.Length > 0)
            {
                commandIssuer.CurrentLocation.TellRoom(WoundMessages.Fill(type.Messages.InflictedRoom, commandIssuer.ShortDescription, targetName), new Living[] { commandIssuer, target });
            }
        }

        private static void Tell(Living living, string text)
        {
            if (text.Length > 0) { living.ReceiveMessage(text); }
        }

        // A living in the room (hidden ones too, like the other creator tools), else an online player named exactly.
        private static Living FindTarget(Living commandIssuer, string text)
        {
            if (text.ToLowerInvariant() == "me") { return commandIssuer; }
            Living inRoom = commandIssuer.CurrentLocation == null ? null
                : commandIssuer.MatchObjects(text, false, false, true, false, true).OfType<Living>().FirstOrDefault();
            if (inRoom != null) { return inRoom; }
            World world = commandIssuer.World;
            return world == null || world.Players == null ? null
                : world.Players.ToList().FirstOrDefault(p => string.Equals(p.PlayerName, text, StringComparison.OrdinalIgnoreCase));
        }
    }
}
