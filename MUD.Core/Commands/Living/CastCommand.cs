using System;
using System.Linq;
using MUD.Core.GameObjects;
using MUD.Core.Spells;

namespace MUD.Core.Commands
{
    // Casts a spell the issuer knows (specs/SPELLS.md section 3). A default command, so players and NPCs use the same one. Syntax: cast <spell name> [at <target>].
    public class CastCommand : ICommand
    {
        public const string Usage = "Syntax: cast <spell name> [at <target>]";
        public const string TooLittleAlacrity = "You can't seem to focus on this spell right now.";

        public string[] CommandKeywords { get => new string[] { "cast" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Cast a spell you know. The spell name comes first, then 'at' and a target when the spell needs one. Casting costs alacrity, takes a few heartbeats, and is interrupted if you move or take hold of something meanwhile.\r\n \r\n" + Usage + "\r\n        cast fire arrow at wolf"; }

        // The arguments: the typed words after 'cast' (the spell is found in DoCommand, where the spell library is known).
        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            string typed = ((string)commandArgs[0] ?? string.Empty).Trim();
            if (typed.Length == 0)
            {
                commandIssuer.ReceiveMessage("Cast what? " + Usage);
                return;
            }

            // The spell: the longest known spell name that starts the words. What follows must be nothing or 'at <target>'.
            string[] words = typed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            Spell spell = null;
            int nameWords = 0;
            foreach (Spell known in commandIssuer.KnownSpells.Select(key => commandIssuer.World.Spells.Get(key)).Where(s => s != null))
            {
                string[] nameParts = known.DisplayName.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (nameParts.Length > nameWords && nameParts.Length <= words.Length && nameParts.Zip(words, (n, w) => string.Equals(n, w, StringComparison.OrdinalIgnoreCase)).All(same => same))
                {
                    spell = known;
                    nameWords = nameParts.Length;
                }
            }
            if (spell == null)
            {
                commandIssuer.ReceiveMessage(string.Format("You don't know a spell called {0}.", typed));
                return;
            }

            string[] rest = words.Skip(nameWords).ToArray();
            string targetText = rest.Length >= 1 && string.Equals(rest[0], "at", StringComparison.OrdinalIgnoreCase) ? string.Join(" ", rest.Skip(1)) : string.Empty;

            if (commandIssuer.Casting != null)
            {
                commandIssuer.ReceiveMessage(string.Format("You are already casting {0}.", commandIssuer.Casting.Spell.DisplayName));
                return;
            }

            GameObject target = null;
            if (spell.TargetRule == SpellTargetRule.Living)
            {
                if (targetText.Length == 0) { commandIssuer.ReceiveMessage(string.Format("Cast {0} at whom? {1}", spell.DisplayName, Usage)); return; }
                target = commandIssuer.MatchObjects(targetText, false, false, true, false).OfType<Living>().FirstOrDefault();
                if (target == null) { commandIssuer.ReceiveMessage(string.Format("You don't see any {0} here.", targetText)); return; }
            }
            else if (spell.TargetRule == SpellTargetRule.Item)
            {
                if (targetText.Length == 0) { commandIssuer.ReceiveMessage(string.Format("Cast {0} at what? {1}", spell.DisplayName, Usage)); return; }
                target = commandIssuer.MatchObjects(targetText, true, true, false, false).OfType<InventoryItem>().FirstOrDefault();
                if (target == null) { commandIssuer.ReceiveMessage(string.Format("You don't see any {0} here.", targetText)); return; }
            }

            foreach (SpellComponent component in spell.Components)
            {
                if (!commandIssuer.ItemsOnPerson().Any(i => i.TemplateId == component.TemplateKey))
                {
                    commandIssuer.ReceiveMessage(string.Format("You lack a component for {0}: {1}.", spell.DisplayName, component.TemplateKey));
                    return;
                }
            }

            int cost = spell.CostFor(commandIssuer.Mastery.Get(spell.Key));
            if (commandIssuer.Alacrity < cost)
            {
                commandIssuer.ReceiveMessage(TooLittleAlacrity);
                return;
            }

            commandIssuer.CastState.SpendAlacrity(cost);
            commandIssuer.CastState.BeginCasting(spell, target);
        }
    }
}
