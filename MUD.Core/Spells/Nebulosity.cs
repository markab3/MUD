using System.Collections.Generic;
using MUD.Core.GameObjects;
using MUD.Core.Skills;

namespace MUD.Core.Spells
{
    // Nebulosity (specs/SPELLS.md section 9): a mist about the caster makes them hard to see and so to hit. Adds a timed bonus to the caster's dodging skill level.
    public sealed class Nebulosity : Spell
    {
        public const string KeyName = "nebulosity";

        // The bonus to the dodging level and how many heartbeats it lasts (chosen).
        public const int DodgingBonus = 100;
        public const int DurationBeats = 60;

        private static readonly SpellStep[] AllSteps =
        {
            new SpellStep("You murmur a word and a pale mist begins to rise about you.", "{caster} murmurs a word and a pale mist begins to rise.", 0),
            new SpellStep("The mist thickens until you are hard to see.", "The mist thickens until {caster} is hard to see.", 1),
        };

        public override string Key { get { return KeyName; } }
        public override string DisplayName { get { return "Nebulosity"; } }
        public override int BaseCost { get { return 100; } }
        public override int MinimumCost { get { return 50; } }
        public override int MaximumCost { get { return 100; } }
        public override SpellTargetRule TargetRule { get { return SpellTargetRule.None; } }
        public override IReadOnlyList<SpellStep> Steps { get { return AllSteps; } }

        public override void Effect(Living caster, GameObject target)
        {
            caster.AddSkillModifier(DisplayName, Skill.Dodging, DodgingBonus, DurationBeats);
        }
    }
}
