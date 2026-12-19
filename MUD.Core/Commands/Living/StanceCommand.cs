using MUD.Core.Fighting;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // The stance command (specs/COMBAT.md R2): shows or sets how the living defends, dodge (default), parry or block. Any living issues it, NPCs the same way.
    // Parry with no held Weapon and block with no held Shield are accepted; the defence falls back to dodge at each attack.
    public class StanceCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "stance" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Choose how you defend: dodge, parry or block. Dodge uses your dodging skill, parry your parrying skill (it needs a held weapon) and block your shields skill (it needs a held shield); without the item you dodge instead. With no word it shows your stance.\r\n \r\nSyntax: stance [dodge|parry|block]"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input).Trim() };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string word = commandArgs == null || commandArgs.Length != 1 ? string.Empty : (string)commandArgs[0];
            if (word.Length == 0)
            {
                commandIssuer.ReceiveMessage("Your stance is " + commandIssuer.Stance.Name + ".");
                return;
            }

            Stance chosen = Stance.Find(word);
            if (chosen == null)
            {
                commandIssuer.ReceiveMessage("Syntax: stance <dodge|parry|block>");
                return;
            }

            commandIssuer.Stance = chosen;
            commandIssuer.ReceiveMessage("You take a " + chosen.Name + " stance.");
        }
    }
}
