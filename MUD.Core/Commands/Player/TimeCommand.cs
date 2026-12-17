using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class TimeCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "time" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "See the game hour and whether it is day or night.\r\n \r\nSyntax: time"; }

        private World _world;

        public TimeCommand(World world)
        {
            _world = world;
        }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            commandIssuer.ReceiveMessage(string.Format("It is {0}:00 in the game, and it is {1}.", _world.WorldClock.Now.Hour, _world.WorldClock.IsNight ? "night" : "day"));
        }
    }
}
