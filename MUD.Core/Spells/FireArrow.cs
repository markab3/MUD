using System.Collections.Generic;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;

namespace MUD.Core.Spells
{
    // Fire Arrow (specs/SPELLS.md section 9): shoots an arrow of fire at a living in the room. The effect is one attack resolved by the existing Fight
    // (the same roll, miss line, body part, armor and deflection as a blow) with the spell's own burn bands instead of a weapon's.
    public sealed class FireArrow : Spell
    {
        public const string KeyName = "fire-arrow";

        // The burn tiers by the adjusted roll, on any body part (chosen; the miss line is Fight.MissBelow, so these start there).
        private static readonly List<WoundBand> Bands = new List<WoundBand>
        {
            new WoundBand { From = 30, To = 49, Wound = "singe" },
            new WoundBand { From = 50, To = 74, Wound = "burn" },
            new WoundBand { From = 75, To = 92, Wound = "deep_burn" },
            new WoundBand { From = 93, To = 100, Wound = "immolation" },
        };

        private static readonly SpellStep[] AllSteps =
        {
            new SpellStep("You hold out a hand and flame gathers in your palm.", "{caster} holds out a hand and flame gathers in it.", 0),
            new SpellStep("The flame stretches into an arrow aimed at {target}.", "The flame in {caster}'s hand stretches into an arrow.", 1),
        };

        public override string Key { get { return KeyName; } }
        public override string DisplayName { get { return "Fire Arrow"; } }
        public override int BaseCost { get { return 150; } }
        public override int MinimumCost { get { return 75; } }
        public override int MaximumCost { get { return 150; } }
        public override SpellTargetRule TargetRule { get { return SpellTargetRule.Living; } }
        public override IReadOnlyList<SpellStep> Steps { get { return AllSteps; } }

        public override void Effect(Living caster, GameObject target)
        {
            var victim = (Living)target;
            new Fight(caster, victim).Resolve(caster, caster.World.Combat.Dice, " with a fire arrow", Bands).Apply();
        }
    }
}
