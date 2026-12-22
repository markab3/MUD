using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    /// <summary>Shows the issuer's name, race, guild, experience, ability scores and condition (owner request 2026-12-01). Fatigue is the stamina value.</summary>
    public class ScoreCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "score" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Show your race, guild, experience, ability scores and condition (health, fatigue and alacrity).\r\n \r\nSyntax: score"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            commandIssuer.ReceiveMessage(string.Format(
                "Score for {0}\r\n"
                + "Race: {1}\r\nGuild: {2}\r\nExperience: {3}\r\n"
                + "Strength: {4}  Dexterity: {5}  Intelligence: {6}\r\nWisdom: {7}  Constitution: {8}  Charisma: {9}\r\n"
                + "Condition:\r\n  Health: {10}\r\n  Fatigue: {11}\r\n  Alacrity: {12}\r\nCoins: {13}",
                Name(commandIssuer),
                string.IsNullOrWhiteSpace(commandIssuer.Race) ? "none" : commandIssuer.Race,
                string.IsNullOrWhiteSpace(commandIssuer.Guild) ? "none" : commandIssuer.Guild,
                commandIssuer.Experience,
                commandIssuer.Strength, commandIssuer.Dexterity, commandIssuer.Intelligence,
                commandIssuer.Wisdom, commandIssuer.Constitution, commandIssuer.Charisma,
                new VitalReading(commandIssuer.Health, commandIssuer.MaxHealth),
                new VitalReading(commandIssuer.Stamina, commandIssuer.MaxStamina),
                new VitalReading(commandIssuer.Alacrity, commandIssuer.MaxAlacrity),
                commandIssuer.CoinsAltogether() == 0 ? "none" : Coins.Text(commandIssuer.CoinsAltogether())));
        }

        // A player's name; a living without one (an NPC) by its short description.
        private static string Name(Living living)
        {
            var player = living as Player;
            return player != null && !string.IsNullOrEmpty(player.PlayerName) ? player.PlayerName + living.DeadMark : living.DisplayName;
        }
    }
}
