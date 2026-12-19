using System.Linq;
using MUD.Core.GameObjects;
using MUD.Core.Skills;

namespace MUD.Core.Commands
{
    /// <summary>Shows the issuer's skills, each with its level and band word (specs/SKILLS.md section 3.5). Mastery and knowledge are not shown.</summary>
    public class SkillsCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "skills" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Show your combat skills, each with its level and band (beginner, expert or great master).\r\n \r\nSyntax: skills"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            var lines = Skill.All.Select(skill => "  " + skill.Name + ": " + commandIssuer.EffectiveSkill(skill) + " (" + SkillBand.ForLevel(commandIssuer.EffectiveSkill(skill)) + ")");
            commandIssuer.ReceiveMessage("Skills for " + Name(commandIssuer) + "\r\n" + string.Join("\r\n", lines));
        }

        // Names a living as score does: a player's name (with the dead mark), a living without one (an NPC) by its short description.
        // Kept as a copy of ScoreCommand's private method; the shared concept (how a living is named in a heading) has no name in the model yet.
        private static string Name(Living living)
        {
            var player = living as Player;
            return player != null && !string.IsNullOrEmpty(player.PlayerName) ? player.PlayerName + living.DeadMark : living.DisplayName;
        }
    }
}
