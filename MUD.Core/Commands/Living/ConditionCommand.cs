using System.Linq;
using MUD.Core.GameObjects;
using MUD.Core.Wounds;

namespace MUD.Core.Commands
{
    /// <summary>Lists the issuer's wounds, each with its name and the time left (specs/WOUNDS.md). Wounds are not shown by score or look.</summary>
    public class ConditionCommand : ICommand
    {
        public const string Header = "Your condition:";
        public const string NoWounds = "You have no wounds.";

        public string[] CommandKeywords { get => new string[] { "condition" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "List your wounds and how long each has left.\r\n \r\nSyntax: condition"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            WoundLibrary library = commandIssuer.World == null ? null : commandIssuer.World.WoundTypes;
            var lines = commandIssuer.Wounds.ToList()
                .Select(wound => new { Type = library == null ? null : library.Get(wound.Type), Wound = wound })
                .Where(entry => entry.Type != null)
                .Select(entry => "  " + entry.Type.Name + ": " + TimeLeft(entry.Wound.Remaining))
                .ToList();
            if (lines.Count == 0) { commandIssuer.ReceiveMessage(NoWounds); return; }
            commandIssuer.ReceiveMessage(Header + "\r\n" + string.Join("\r\n", lines));
        }

        // A heartbeat is 2 seconds (GameLoop.HeartbeatEvery ticks of GameLoop.TickInterval).
        private static string TimeLeft(int heartbeats)
        {
            int seconds = (int)(heartbeats * GameLoop.TickInterval.TotalSeconds * GameLoop.HeartbeatEvery);
            int minutes = seconds / 60;
            int rest = seconds % 60;
            string minutesText = minutes == 1 ? "1 minute" : minutes + " minutes";
            string secondsText = rest == 1 ? "1 second" : rest + " seconds";
            if (minutes == 0) { return secondsText + " left"; }
            return (rest == 0 ? minutesText : minutesText + " " + secondsText) + " left";
        }
    }
}
