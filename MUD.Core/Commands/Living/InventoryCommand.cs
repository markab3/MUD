using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class InventoryCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "inventory", "i", "eq", "equipment" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "See what you are holding, wearing and carrying.\r\n \r\nSyntax: inventory"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string belongings = commandIssuer.DescribeBelongings();
            commandIssuer.ReceiveMessage(belongings.Length == 0 ? "You have nothing.\r\n" : belongings + "\r\n");
        }
    }
}