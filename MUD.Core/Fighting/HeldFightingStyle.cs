using System.Collections.Generic;
using System.Linq;
using MUD.Core.GameObjects;
using MUD.Core.Skills;

namespace MUD.Core.Fighting
{
    /// <summary>
    /// The fighting style of a living at the moment of an attack, decided by what it holds (specs/SKILLS.md 3.7). Nothing is stored: it is worked out
    /// from the living's held items each time it is asked.
    /// </summary>
    public sealed class HeldFightingStyle
    {
        private readonly Living _living;

        public HeldFightingStyle(Living living)
        {
            _living = living;
        }

        /// <summary>The weapons the living holds, in the order of its held items. A held item that is not a weapon is not in the list.</summary>
        public IReadOnlyList<Weapon> Weapons
        {
            get { return _living.HeldItems.Where(h => h != null && h.Item is Weapon).Select(h => (Weapon)h.Item).ToList(); }
        }

        /// <summary>The first held weapon, the one that attacks as the main hand; null when no weapon is held.</summary>
        public Weapon MainHand { get { return Weapons.FirstOrDefault(); } }

        /// <summary>The second held weapon, the offhand; null unless the style is dual wielding.</summary>
        public Weapon OffHand { get { return Style == Skill.DualWielding ? Weapons[1] : null; } }

        public Skill Style
        {
            get
            {
                IReadOnlyList<Weapon> weapons = Weapons;
                if (weapons.Count == 0) { return Skill.Unarmed; }
                if (weapons.Count >= 2) { return Skill.DualWielding; }
                Weapon weapon = weapons[0];
                if (weapon.Hands == 2) { return weapon.Polearm ? Skill.Polearm : Skill.TwoHanded; }
                if (_living.HeldItems.Any(h => h != null && h.Item is Shield)) { return Skill.WeaponAndShield; }
                return Skill.SingleWeapon;
            }
        }

        /// <summary>
        /// The attack skill value of an attack with the weapon (null = unarmed): the weapon's damage skill level and the style skill level averaged, as a whole
        /// number rounded down. The offhand weapon of a dual wielder counts the dual wielding level twice: (damage + 2 x style) / 3. A weapon with no damage
        /// skill set, and an unarmed attack (no innate weapon exists), count a damage skill level of 0.
        /// </summary>
        public int AttackSkillValue(Weapon weapon)
        {
            Skill damage = weapon == null ? null : Skill.Find(weapon.Damage);
            long damageLevel = damage == null ? 0 : _living.EffectiveSkill(damage);
            long styleLevel = _living.EffectiveSkill(Style);
            if (weapon != null && ReferenceEquals(weapon, OffHand)) { return (int)((damageLevel + 2 * styleLevel) / 3); }
            return (int)((damageLevel + styleLevel) / 2);
        }

        /// <summary>The attack skill value of an unarmed attack with an innate weapon: its damage skill level and the unarmed level averaged, rounded down (specs/COMBAT.md R1).</summary>
        public int InnateAttackSkillValue(InnateWeapon weapon)
        {
            Skill damage = Skill.Find(weapon.Damage);
            long damageLevel = damage == null ? 0 : _living.EffectiveSkill(damage);
            return (int)((damageLevel + _living.EffectiveSkill(Skill.Unarmed)) / 2);
        }
    }
}
