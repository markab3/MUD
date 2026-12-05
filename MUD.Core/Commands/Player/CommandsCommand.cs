using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class CommandsCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "commands" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Returns available commands.\r\n \r\nSyntax: commands"; }

        private World _world;

        public CommandsCommand(World world)
        {
            _world = world;
        }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string returnString = string.Empty;
            var knownCommandList = commandIssuer.KnownCommands.Length == 0 ? string.Empty : commandIssuer.KnownCommands.GetListText();
            if (!string.IsNullOrWhiteSpace(knownCommandList))
            {
                returnString += string.Format("Known Commands:\r\n\r\n{0}\r\n\r\n", knownCommandList);
            }

            // The verbs the items on the person supply, each shown with the item that supplies it.
            var itemCommandList = commandIssuer.ItemsOnPerson().OfType<UsableItem>()
                .Where(i => i.SuppliedCommand() != null)
                .Select(i => string.Join(", ", i.SuppliedCommand().CommandKeywords) + " (from the " + i.ShortDescription + ")").ToArray();
            if (itemCommandList.Length > 0)
            {
                returnString += string.Format("Item Commands:\r\n\r\n{0}\r\n\r\n", itemCommandList.GetListText());
            }

            var defaultCommandList = _world.DefaultCommands.Commands.Select(c => c.Value.CommandKeywords[0]).Distinct().ToArray().GetListText();
            if (defaultCommandList != null && defaultCommandList.Length > 0)
            {
                returnString = returnString + string.Format("Default Commands:\r\n\r\n{0}\r\n\r\n", defaultCommandList);
            }

            if (commandIssuer.Roles.Creator)
            {
                var creatorCommandList = _world.CreatorCommands.Commands.Select(c => c.Value.CommandKeywords[0]).Distinct().ToArray().GetListText();
                if (creatorCommandList != null && creatorCommandList.Length > 0)
                {
                    returnString = returnString + string.Format("Creator Commands:\r\n\r\n{0}\r\n\r\n", creatorCommandList);
                }
            }

            if (commandIssuer.Roles.Admin)
            {
                var adminCommandList = _world.AdminCommands.Commands.Select(c => c.Value.CommandKeywords[0]).Distinct().ToArray().GetListText();
                if (adminCommandList != null && adminCommandList.Length > 0)
                {
                    returnString = returnString + string.Format("Admin Commands:\r\n\r\n{0}\r\n\r\n", adminCommandList);
                }
            }

            commandIssuer.ReceiveMessage(returnString);
        }
    }
}