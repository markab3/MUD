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
            // The living's learned commands come first, each with its mastery score (specs/SKILLS.md 4.4): "hide (340/1000)", "hide (mastered)" at 1000.
            // A learned command with no mastery entry reads 0. Masteries of words the living does not know are not shown.
            var learnedCommandList = commandIssuer.KnownCommands
                .Select(c => commandIssuer.Mastery.IsMastered(c) ? c + " (mastered)" : c + " (" + commandIssuer.Mastery.Get(c) + "/1000)").ToArray();
            if (learnedCommandList.Length > 0)
            {
                returnString += string.Format("Learned Commands:\r\n\r\n{0}\r\n\r\n", learnedCommandList.GetListText());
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