using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.GameObjects;
using MUD.Core.Skills;

namespace MUD.Core.Fighting
{
    // A weapon that is part of a living (specs/COMBAT.md "Innate weapons"): fists, feet, teeth, claws. Not an item: it is never in an inventory, held,
    // dropped, worn, weighed, listed or matched by a command. It carries what combat needs of a weapon: the name used in messages, the damage skill
    // (piercing, slashing, cleaving or blunt) and the wound bands. Stored as { name, damage, woundBands }.
    [BsonIgnoreExtraElements]
    public sealed class InnateWeapon
    {
        public const string Fist = "fist";
        public const string Foot = "foot";

        [BsonElement("name")]
        public string Name { get; set; } = string.Empty;

        [BsonElement("damage")]
        public string Damage { get; set; } = string.Empty;

        [BsonElement("woundBands")]
        public List<WoundBand> WoundBands { get; set; } = new List<WoundBand>();

        // The innate weapons of every living that has none of its own: a fist and a foot. The one place the default is defined; a future race
        // replaces this list. Both are blunt and use only the existing blunt wounds (specs/WOUNDS.md 11c): a fist the smallest tier (bruise), a foot one tier
        // more (bruise and contusion). Neither can inflict a serious or a catastrophic wound. The bands start at the global miss line (30).
        public static List<InnateWeapon> CreateDefaults()
        {
            return new List<InnateWeapon>
            {
                new InnateWeapon
                {
                    Name = Fist, Damage = Skill.Blunt.Key,
                    WoundBands = new List<WoundBand> { new WoundBand { Part = WoundBand.AnyPart, From = 30, To = 100, Wound = "bruise" } },
                },
                new InnateWeapon
                {
                    Name = Foot, Damage = Skill.Blunt.Key,
                    WoundBands = new List<WoundBand>
                    {
                        new WoundBand { Part = WoundBand.AnyPart, From = 30, To = 70, Wound = "bruise" },
                        new WoundBand { Part = WoundBand.AnyPart, From = 71, To = 100, Wound = "contusion" },
                    },
                },
            };
        }

        public InnateWeapon Copy()
        {
            return new InnateWeapon { Name = Name, Damage = Damage, WoundBands = WoundBands.Select(b => b.Copy()).ToList() };
        }

        // Null when the weapon may be stored, otherwise the first rule broken (a fixed sentence, nothing echoed). Whether a wound type exists is not looked at.
        public string Check()
        {
            if (string.IsNullOrWhiteSpace(Name)) { return "an innate weapon needs a name."; }
            if (!Weapon.Damages.Contains(Damage ?? string.Empty)) { return "an innate weapon's damage must be one of: " + string.Join(", ", Weapon.Damages) + "."; }
            foreach (WoundBand band in WoundBands)
            {
                string problem = band.Check();
                if (problem != null) { return problem; }
            }
            return null;
        }
    }
}
