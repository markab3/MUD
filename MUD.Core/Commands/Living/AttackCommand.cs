using System.Linq;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public class AttackCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "attack" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Attack another living in the room to begin fighting it.\r\n \r\nSyntax: attack <target>"; }

        private readonly World _world;

        public AttackCommand(World world)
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
            if (string.IsNullOrWhiteSpace(name))
            {
                commandIssuer.ReceiveMessage("Attack whom? Syntax: attack <target>");
                return;
            }

            Room room = commandIssuer.CurrentLocation;
            Living[] matches = room == null ? new Living[0] : commandIssuer.MatchObjects(name.ToLower(), false, false, true, false).OfType<Living>().ToArray();
            Living target = matches.FirstOrDefault(l => !ReferenceEquals(l, commandIssuer));
            if (target == null && matches.Length > 0)
            {
                commandIssuer.ReceiveMessage("You can't attack yourself.");
                return;
            }
            if (target == null)
            {
                commandIssuer.ReceiveMessage(string.Format("There is no {0} here to attack.", name));
                return;
            }

            if (target.Dead)
            {
                commandIssuer.ReceiveMessage(string.Format("{0} is already dead.", target.SentenceName));
                return;
            }

            if (_world.Combat.Begin(commandIssuer, target) == null)
            {
                commandIssuer.ReceiveMessage(string.Format("You are already fighting {0}.", target.DisplayName));
                return;
            }

            commandIssuer.Reveal(); // attacking ends hiding, before the room hears the attack
            commandIssuer.ReceiveMessage(string.Format("You attack {0}.", target.DisplayName));
            target.ReceiveMessage(string.Format("{0} attacks you!", commandIssuer.SentenceDisplayName));
            room.TellRoom(string.Format("{0} attacks {1}.", commandIssuer.SentenceDisplayName, target.DisplayName), new Living[] { commandIssuer, target });
        }
    }
}
