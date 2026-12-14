using System.Linq;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class EatCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { Food.VerbWord }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Eat one serving of a food item you are carrying, holding or wearing. The last serving finishes the item.\r\n \r\nSyntax: eat <item>"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string requested = (string)commandArgs[0];
            if (string.IsNullOrWhiteSpace(requested))
            {
                commandIssuer.ReceiveMessage("Eat what? Syntax: eat <object>");
                return;
            }
            Food food = Living.MatchAmong(requested, commandIssuer.ItemsOnPerson().OfType<Food>()).OfType<Food>().FirstOrDefault();
            if (food == null)
            {
                commandIssuer.ReceiveMessage(string.Format("You aren't carrying any {0} to {1}.", requested, Food.VerbWord));
                return;
            }
            if (food.Uses <= 0)
            {
                commandIssuer.ReceiveMessage(food.EmptyText());
                return;
            }

            string name = food.ShortDescription;
            int left = ((IUsable)food).Use(commandIssuer);
            commandIssuer.ReceiveMessage(string.Format("You eat some of the {0}.", name));
            commandIssuer.CurrentLocation?.TellRoom(string.Format("{0} eats some of the {1}.", commandIssuer.DisplayName, name), new Living[] { commandIssuer });
            if (left <= 0)
            {
                // The last serving: the item is gone, and the player is saved so it stays gone.
                food.RunOut(commandIssuer);
                (commandIssuer as Player)?.Save(true);
            }
        }
    }
}
