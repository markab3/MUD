using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;
using MUD.Core.Skills;
using MUD.Core.Wounds;

namespace MUD.Core.Fighting
{
    /// <summary>
    /// One fight between two livings (specs/COMBAT.md). A fight is mutual: each side fights the other. It exists only at runtime.
    /// </summary>
    public class Fight
    {
        /// <summary>The highest chance an armor item can have to save (specs/COMBAT.md R4).</summary>
        public const int HighestSaveChance = 95;

        public Living Attacker { get; }

        public Living Defender { get; }

        /// <summary>Heartbeats the two have spent in the same room since the last round of messages.</summary>
        public int BeatsTogether { get; set; }

        public Fight(Living attacker, Living defender)
        {
            Attacker = attacker;
            Defender = defender;
        }

        public bool Involves(Living living)
        {
            return ReferenceEquals(Attacker, living) || ReferenceEquals(Defender, living);
        }

        /// <summary>The living on the other side of this fight from the given one.</summary>
        public Living OtherSide(Living living)
        {
            return ReferenceEquals(Attacker, living) ? Defender : Attacker;
        }

        /// <summary>
        /// One attack of one side against the other (specs/WOUNDS.md section 6). Works out what happens and changes nothing: the caller
        /// applies the returned blow once both sides have resolved.
        /// </summary>
        public List<Blow> ResolveRound(Living attacker, IDice dice)
        {
            HeldFightingStyle held = new HeldFightingStyle(attacker);
            // No weapon held: one attack for each innate weapon (a held weapon replaces them, the hands are full). A living whose innate list is
            // empty makes the one weaponless attack, as before innate weapons existed.
            if (held.MainHand == null && attacker.InnateWeapons.Count > 0) { return attacker.InnateWeapons.Select(w => Resolve(attacker, dice, w)).ToList(); }
            if (held.Style != Skill.DualWielding) { return new List<Blow> { Resolve(attacker, dice) }; }
            // Main hand is the first held weapon, offhand the second, in the order of the living's held items.
            return new List<Blow> { Resolve(attacker, dice, held.MainHand, true), Resolve(attacker, dice, held.OffHand, true) };
        }

        public Blow Resolve(Living attacker, IDice dice)
        {
            // The first weapon the attacker holds: the first held item that is a Weapon.
            return Resolve(attacker, dice, attacker.HeldItems.Where(h => h != null && h.Item != null).Select(h => h.Item).FirstOrDefault(i => i.Kind == Weapon.KindName), false);
        }

        /// <summary>One attack with the given weapon (null = none). When named, each text says which weapon struck (a dual wielder attacks with two).</summary>
        public Blow Resolve(Living attacker, IDice dice, InventoryItem weapon, bool named)
        {
            var held = weapon as Weapon;
            int offence = new HeldFightingStyle(attacker).AttackSkillValue(held) / 10;
            return Resolve(attacker, dice, named && weapon != null ? " with " + weapon.ShortDescription : string.Empty, weapon == null ? null : weapon.WoundBands,
                weapon == null ? ItemProperties.DefaultMissLine : weapon.MissLine, weapon == null ? 0 : weapon.Penetration, offence);
        }

        /// <summary>One attack with an innate weapon of the attacker. The texts always name it: " with a fist", " with a bite".</summary>
        public Blow Resolve(Living attacker, IDice dice, InnateWeapon weapon)
        {
            int offence = new HeldFightingStyle(attacker).InnateAttackSkillValue(weapon) / 10;
            return Resolve(attacker, dice, " with " + weapon.Name.GetArticle() + " " + weapon.Name, weapon.WoundBands, weapon.MissLine, weapon.Penetration, offence);
        }

        // The attack itself (specs/COMBAT.md R10): the weapon is only its text (" with ..." or empty), its wound bands (null = none), its miss line and its
        // penetration; offence is the attacker's attack skill value divided by 10. Public so a spell (specs/SPELLS.md) can attack with its own bands.
        // Dice: the roll Next(99), then the body part, then one draw per armor item that can save, in worn order, stopping at the first save.
        public Blow Resolve(Living attacker, IDice dice, string with, List<WoundBand> bands, int missLine, int penetration, int offence)
        {
            Living defender = OtherSide(attacker);
            string you = attacker.SentenceDisplayName, target = defender.DisplayName;

            int net = dice.Next(99) + offence - defender.Stance.Defence(defender);
            if (net < missLine)
            {
                return new Blow(attacker, defender, null, "You miss " + target + with + ".", you + " misses you" + with + ".", you + " misses " + target + with + ".");
            }

            BodyPart part = BodyPart.Pick(dice);
            int banded = net > WoundBand.HighestRoll ? WoundBand.HighestRoll : net;
            WoundBand band = bands == null ? null : bands.FirstOrDefault(b => b.Matches(part, banded));
            WoundType wound = band == null || attacker.World.WoundTypes == null ? null : attacker.World.WoundTypes.Get(band.Wound);
            if (wound == null)
            {
                return new Blow(attacker, defender, null,
                    "You hit " + target + "'s " + part.Name + with + ", but wound nothing.",
                    you + " hits your " + part.Name + with + ", but wounds nothing.",
                    you + " hits " + target + "'s " + part.Name + with + ", but wounds nothing.");
            }

            // Armor is a save, never a step down: each worn Armor item covering the part rolls once, its armor value minus the penetration as the percent chance
            // (floor 0, ceiling 95); an item with a chance of 0 asks no dice; the first save stops the blow.
            foreach (InventoryItem item in defender.WornItems.Where(i => i.Kind == Armor.KindName && i.Covers.Contains(part.Name)))
            {
                int chance = Math.Min(Math.Max(item.Armor - penetration, 0), HighestSaveChance);
                if (chance > 0 && dice.Next(99) < chance)
                {
                    string armor = item.ShortDescription;
                    return new Blow(attacker, defender, null,
                        "Your blow at " + target + "'s " + part.Name + " is deflected by " + armor + with + ".",
                        you + "'s blow at your " + part.Name + " is deflected by " + armor + with + ".",
                        you + "'s blow at " + target + "'s " + part.Name + " is deflected by " + armor + with + ".");
                }
            }
            return new Blow(attacker, defender, wound,
                "You inflict a " + wound.Name + " on " + target + "'s " + part.Name + with + ".",
                you + " inflicts a " + wound.Name + " on your " + part.Name + with + ".",
                you + " inflicts a " + wound.Name + " on " + target + "'s " + part.Name + with + ".");
        }

        public bool IsBetween(Living one, Living other)
        {
            return Involves(one) && Involves(other) && !ReferenceEquals(one, other);
        }

        /// <summary>The room both are in, or null when they are apart (or either is nowhere).</summary>
        public Room SharedRoom
        {
            get
            {
                Room room = Attacker.CurrentLocation;
                return room != null && ReferenceEquals(room, Defender.CurrentLocation) ? room : null;
            }
        }
    }
}
