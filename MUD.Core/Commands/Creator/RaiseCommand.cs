using System;
using System.Linq;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    /// <summary>
    /// 'raise &lt;player&gt;': a creator command that removes a dead player's death effect: the dead flag goes and all the player's wounds are
    /// cleared, so Health is full again (specs/WOUNDS.md section 10).
    /// </summary>
    public class RaiseCommand : ICommand
    {
        public const string Usage = "Syntax: raise <player>";

        public string[] CommandKeywords { get => new string[] { "raise" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Creator; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText
        {
            get => "Raise a dead player: the player is no longer dead and all wounds are cleared.\r\n \r\n" + Usage + "\r\n \r\n" +
                "The player must be online (named exactly, ignoring case).";
        }

        private readonly World _world;

        public RaiseCommand(World world)
        {
            _world = world;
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

            string name = ((commandArgs != null && commandArgs.Length > 0 ? commandArgs[0] as string : null) ?? string.Empty).Trim();
            if (name.Length == 0) { commandIssuer.ReceiveMessage(Usage); return; }

            Player player = _world.Players.ToList().FirstOrDefault(p => string.Equals(p.PlayerName, name, StringComparison.OrdinalIgnoreCase));
            if (player == null)
            {
                commandIssuer.ReceiveMessage("You cannot find '" + name + "'.");
                return;
            }
            if (!player.Dead)
            {
                commandIssuer.ReceiveMessage(player.PlayerName + " is not dead.");
                return;
            }

            player.Dead = false;
            player.Wounds.Clear();
            commandIssuer.ReceiveMessage("You raise " + player.PlayerName + ".");
            player.ReceiveMessage("You are raised.");
        }
    }
}
