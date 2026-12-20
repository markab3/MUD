using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Core.GameObjects;
using MUD.Core.Mastery;

namespace MUD.Core.Spells
{
    // The parent class of every code-defined spell (specs/SPELLS.md). A subclass declares its key, name, alacrity costs, target rule, components, steps
    // and the effect that runs after the last step. Spells are registered in SpellLibrary; nothing about a spell is stored.
    public abstract class Spell
    {
        // What one finished cast adds to the caster's mastery of the spell (chosen: 5, so 200 casts reach 1000).
        public const int MasteryGainPerCast = 5;

        // The key: unique among spells, and the mastery key of the spell, so in the form of specs/SKILLS.md 4.1 (e.g. "fire-arrow"). It is what a living's KnownSpells holds.
        public abstract string Key { get; }

        // The name the caster types after 'cast' and sees in `spells`, e.g. "Fire Arrow" (typed in any case).
        public abstract string DisplayName { get; }

        // The alacrity cost at mastery 0, before the clamp.
        public abstract int BaseCost { get; }

        // The cost never goes below the minimum or above the maximum, whatever the mastery.
        public abstract int MinimumCost { get; }
        public abstract int MaximumCost { get; }

        public abstract SpellTargetRule TargetRule { get; }

        // The components, in the order they are checked. None unless a subclass says.
        public virtual IReadOnlyList<SpellComponent> Components { get { return NoComponents; } }
        private static readonly SpellComponent[] NoComponents = new SpellComponent[0];

        // The steps in order. The effect runs when the last one has been shown (at once when there are none).
        public abstract IReadOnlyList<SpellStep> Steps { get; }

        // Runs after the last step. The target is null for the rule None, a Living for Living and an InventoryItem for Item.
        public abstract void Effect(Living caster, GameObject target);

        /// <summary>Adds this spell's key at the end of the learner's KnownSpells. A spell the learner already knows is left alone. True when it was added.</summary>
        public bool TeachTo(Living learner)
        {
            if (learner.KnownSpells.Contains(Key)) { return false; }
            learner.KnownSpells = learner.KnownSpells.Concat(new[] { Key }).ToArray();
            return true;
        }

        // The alacrity cost for a mastery score (specs/SPELLS.md section 1): BaseCost x (1 - 0.5 x mastery / 1000), rounded to the nearest whole
        // number (halves away from zero), then clamped: never below MinimumCost and never above MaximumCost. A mastery outside 0..1000 counts as the nearest edge.
        public int CostFor(int mastery)
        {
            int score = Math.Max(0, Math.Min(MasteryScores.Mastered, mastery));
            double raw = BaseCost * (1 - 0.5 * score / MasteryScores.Mastered);
            int cost = (int)Math.Round(raw, MidpointRounding.AwayFromZero);
            return Math.Max(MinimumCost, Math.Min(MaximumCost, cost));
        }
    }
}
