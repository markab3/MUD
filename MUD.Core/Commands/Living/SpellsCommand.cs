using System.Linq;
using MUD.Core.GameObjects;
using MUD.Core.Mastery;

namespace MUD.Core.Commands
{
    /// <summary>Shows the issuer's known spells, each with its mastery score out of 1000 (specs/SPELLS.md section 3).</summary>
    public class SpellsCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "spells" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Show the spells you know, each with your mastery of it.\r\n \r\nSyntax: spells"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            var lines = commandIssuer.KnownSpells
                .Select(key => commandIssuer.World.Spells.Get(key))
                .Where(spell => spell != null)
                .Select(spell => "  " + spell.DisplayName + ": " + (commandIssuer.Mastery.IsMastered(spell.Key) ? "mastered" : commandIssuer.Mastery.Get(spell.Key) + "/" + MasteryScores.Mastered))
                .ToList();
            commandIssuer.ReceiveMessage(lines.Count == 0 ? "You know no spells." : "Spells you know\r\n" + string.Join("\r\n", lines));
        }
    }
}
