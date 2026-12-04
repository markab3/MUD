using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class QuitCommand : ICommand
    {

        public string[] CommandKeywords { get => new string[] { "quit" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Quits the game.\r\n \r\nSyntax: quit"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            ((Player)commandIssuer).Quit();
        }
    }
}