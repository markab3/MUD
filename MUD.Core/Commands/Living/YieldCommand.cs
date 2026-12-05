using System.Linq;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class YieldCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "yield" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Yield to end a fight. Either side yielding stops the fight for both.\r\n \r\nSyntax: yield [target]\r\nWith no target, every fight you are in ends."; }

        private readonly World _world;

        public YieldCommand(World world)
        {
            _world = world;
        }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string name = commandArgs == null || commandArgs.Length != 1 ? null : (string)commandArgs[0];
            Fight[] fights = _world.Combat.FightsOf(commandIssuer).ToArray();
            if (fights.Length == 0)
            {
                commandIssuer.ReceiveMessage("You are not fighting anyone.");
                return;
            }

            if (!string.IsNullOrWhiteSpace(name))
            {
                Living chosen = Living.MatchAmong(name.ToLower(), fights.Select(f => f.OtherSide(commandIssuer))).OfType<Living>().FirstOrDefault();
                if (chosen == null)
                {
                    commandIssuer.ReceiveMessage(string.Format("You are not fighting {0}.", name));
                    return;
                }
                fights = fights.Where(f => ReferenceEquals(f.OtherSide(commandIssuer), chosen)).ToArray();
            }

            foreach (Fight fight in fights)
            {
                Living partner = fight.OtherSide(commandIssuer);
                _world.Combat.End(fight);
                commandIssuer.ReceiveMessage(string.Format("You yield to {0}.", partner.DisplayName));
                partner.ReceiveMessage(string.Format("{0} yields.", commandIssuer.SentenceDisplayName));
                if (commandIssuer.CurrentLocation != null)
                {
                    commandIssuer.CurrentLocation.TellRoom(string.Format("{0} yields to {1}.", commandIssuer.SentenceDisplayName, partner.DisplayName), new Living[] { commandIssuer, partner });
                }
            }
        }
    }
}
