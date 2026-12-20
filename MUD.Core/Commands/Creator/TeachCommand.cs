using System;
using System.Linq;
using MUD.Core.GameObjects;
using MUD.Core.Repositories;

namespace MUD.Core.Commands
{
    // Teaches an online player a command of the category Learned: the word goes on the end of the player's KnownCommands and the player is saved.
    // The same command teaches a spell: a word that is not a learned command but is the key of a registered spell goes on the end of KnownSpells.
    public class TeachCommand : ICommand
    {
        private const string Usage = "Syntax: teach <player name> <command word>";

        public string[] CommandKeywords { get => new string[] { "teach" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Creator; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText
        {
            get => "Teach an online player a learned command.\r\n \r\n" + Usage + "\r\n \r\n" +
                "The word is added to the commands the player knows and the player is saved. Only commands of the category Learned can be taught. A spell is taught by its key (for example fire-arrow) and goes on the list of spells the player knows.\r\n" +
                "The player must be online (names match exactly, ignoring case). The website's player page edits the list of an offline player.";
        }

        private World _world;

        /// <summary>Adds a command word at the end of the target's KnownCommands. A word already in the list is left alone. True when it was added.</summary>
        public static bool AddKnownCommand(Living target, string word)
        {
            if (target.KnownCommands.Contains(word)) { return false; }
            target.KnownCommands = target.KnownCommands.Concat(new[] { word }).ToArray();
            return true;
        }

        public TeachCommand(World world)
        {
            _world = world;
        }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            var remainder = this.StripKeyword(input);
            if (string.IsNullOrWhiteSpace(remainder)) { return null; }

            var tokens = remainder.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length != 2) { return null; }

            return tokens.Cast<object>().ToArray();
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            if (commandArgs == null || commandArgs.Length != 2)
            {
                commandIssuer.ReceiveMessage(Usage);
                return;
            }

            string typedName = (string)commandArgs[0];
            string word = ((string)commandArgs[1]).ToLowerInvariant();

            string nameKey = PlayerAccounts.Normalize(typedName);
            Player target = _world.Players.FirstOrDefault(p => p.NameKey == nameKey);
            if (target == null)
            {
                commandIssuer.ReceiveMessage(string.Format("{0} is not online. Only online players can be taught.", typedName));
                return;
            }

            // A word that is a learned command teaches the command (it wins if a word were both); otherwise a word that is the key of a registered spell teaches the spell.
            if (!_world.AllCommands.LearnedKeywords().Contains(word) && _world.Spells?.Get(word) != null)
            {
                if (!_world.Spells.Get(word).TeachTo(target))
                {
                    commandIssuer.ReceiveMessage(string.Format("{0} already knows the {1} spell.", target.PlayerName, word));
                    return;
                }
                target.Save(true);
                target.ReceiveMessage(string.Format("You have learned the {0} spell.", _world.Spells.Get(word).DisplayName));
                commandIssuer.ReceiveMessage(string.Format("{0} has learned the {1} spell.", target.PlayerName, word));
                return;
            }

            if (!_world.AllCommands.LearnedKeywords().Contains(word))
            {
                commandIssuer.ReceiveMessage(string.Format("There is no learned command called {0}.", word));
                return;
            }

            if (!AddKnownCommand(target, word))
            {
                commandIssuer.ReceiveMessage(string.Format("{0} already knows the {1} command.", target.PlayerName, word));
                return;
            }

            target.Save(true);
            target.ReceiveMessage(string.Format("You have learned the {0} command.", word));
            commandIssuer.ReceiveMessage(string.Format("{0} has learned the {1} command.", target.PlayerName, word));
        }
    }
}
