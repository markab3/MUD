using System.Collections.Generic;
using System.Linq;
using MUD.Core.GameObjects;
using MUD.Core.Skills;

namespace MUD.Core.Fighting
{
    // How a living defends (specs/COMBAT.md R2, R3): dodge, parry or block, each with its defensive skill. A living stores the word of its stance; at each
    // attack the stance is asked for the defence number, and a parry with no held Weapon or a block with no held Shield falls back to dodge.
    public sealed class Stance
    {
        public static readonly Stance Dodge = new Stance("dodge", Skill.Dodging);
        public static readonly Stance Parry = new Stance("parry", Skill.Parrying);
        public static readonly Stance Block = new Stance("block", Skill.Shields);

        public static readonly IReadOnlyList<Stance> All = new[] { Dodge, Parry, Block };

        public string Name { get; }

        public Skill Skill { get; }

        private Stance(string name, Skill skill)
        {
            Name = name;
            Skill = skill;
        }

        // The stance with this word (any case), or null.
        public static Stance Find(string word)
        {
            return All.FirstOrDefault(s => string.Equals(s.Name, word, System.StringComparison.OrdinalIgnoreCase));
        }

        // The defence number of the defender when it takes this stance now (R2, R3): the skill divided by 10, rounded down; for block the skill times the first held
        // Shield's scaling percent divided by 1000, one rounding at the end. A parry with no held Weapon and a block with no held Shield defend as dodge.
        public int Defence(Living defender)
        {
            var held = defender.HeldItems.Where(h => h != null && h.Item != null).Select(h => h.Item).ToList();
            if (this == Block)
            {
                Shield shield = held.OfType<Shield>().FirstOrDefault();
                if (shield != null) { return (int)((long)defender.EffectiveSkill(Skill) * shield.Scaling / 1000); }
            }
            if (this == Parry && held.OfType<Weapon>().Any()) { return defender.EffectiveSkill(Skill) / 10; }
            return defender.EffectiveSkill(Dodge.Skill) / 10;
        }
    }
}
