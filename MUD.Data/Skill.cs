using System;
using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Skills
{
    // One of the skills (specs/SKILLS.md 3.1). The list is closed: these thirteen are the only skills.
    public sealed class Skill
    {
        public static readonly Skill Piercing = new Skill("piercing", "Piercing");
        public static readonly Skill Slashing = new Skill("slashing", "Slashing");
        public static readonly Skill Cleaving = new Skill("cleaving", "Cleaving");
        public static readonly Skill Blunt = new Skill("blunt", "Blunt");
        public static readonly Skill Unarmed = new Skill("unarmed", "Unarmed");
        public static readonly Skill SingleWeapon = new Skill("single-weapon", "Single weapon");
        public static readonly Skill DualWielding = new Skill("dual-wielding", "Dual wielding");
        public static readonly Skill WeaponAndShield = new Skill("weapon-and-shield", "Weapon and Shield");
        public static readonly Skill TwoHanded = new Skill("two-handed", "Two-handed");
        public static readonly Skill Polearm = new Skill("polearm", "Polearm");
        public static readonly Skill Dodging = new Skill("dodging", "Dodging");
        public static readonly Skill Parrying = new Skill("parrying", "Parrying");
        public static readonly Skill Shields = new Skill("shields", "Shields");

        public static readonly IReadOnlyList<Skill> All = new[] { Piercing, Slashing, Cleaving, Blunt, Unarmed, SingleWeapon, DualWielding, WeaponAndShield, TwoHanded, Polearm, Dodging, Parrying, Shields };

        /// <summary>The stored key: lowercase, hyphens between words.</summary>
        public string Key { get; }

        /// <summary>The name shown to a person.</summary>
        public string Name { get; }

        private Skill(string key, string name) { Key = key; Name = name; }

        /// <summary>Finds the skill whose key or display name is the text (ignoring case and surrounding spaces). Null when there is none.</summary>
        public static Skill Find(string text)
        {
            string wanted = (text ?? "").Trim();
            return All.FirstOrDefault(s => string.Equals(s.Key, wanted, StringComparison.OrdinalIgnoreCase) || string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The sentence that refuses an unknown skill name and lists the valid ones.</summary>
        public static string Refusal(string text)
        {
            return "There is no skill called '" + (text ?? "").Trim() + "'. The skills are: " + string.Join(", ", All.Select(s => s.Name)) + ".";
        }

        public override string ToString() { return Name; }
    }
}
