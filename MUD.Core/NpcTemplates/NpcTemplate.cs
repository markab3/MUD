using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.GameObjects;
using MUD.Data;

namespace MUD.Core.NpcTemplates
{
    // An NPC template (specs/NPC_TEMPLATES.md, collection "npc_template"): a reusable NPC definition kept in the library, organised by area. The only
    // reader is the creator command 'clone npc' (ToNpc). The id is "<area>.<local>" like a room key. A stat that is null is "not set": the default
    // applies (NpcTemplateRules.Default*), and nothing is stored for it. Field rules are NpcTemplateRules.
    public sealed class NpcTemplate : TemplateEntity
    {
        [BsonElement("maxHealth", Order = 7)] [BsonIgnoreIfNull] public int? MaxHealth { get; set; }
        [BsonElement("maxStamina", Order = 8)] [BsonIgnoreIfNull] public int? MaxStamina { get; set; }
        [BsonElement("maxAlacrity", Order = 9)] [BsonIgnoreIfNull] public int? MaxAlacrity { get; set; }
        [BsonElement("experience", Order = 10)] [BsonIgnoreIfNull] public long? Experience { get; set; }
        [BsonElement("strength", Order = 11)] [BsonIgnoreIfNull] public int? Strength { get; set; }
        [BsonElement("dexterity", Order = 12)] [BsonIgnoreIfNull] public int? Dexterity { get; set; }
        [BsonElement("intelligence", Order = 13)] [BsonIgnoreIfNull] public int? Intelligence { get; set; }
        [BsonElement("wisdom", Order = 14)] [BsonIgnoreIfNull] public int? Wisdom { get; set; }
        [BsonElement("constitution", Order = 15)] [BsonIgnoreIfNull] public int? Constitution { get; set; }
        [BsonElement("charisma", Order = 16)] [BsonIgnoreIfNull] public int? Charisma { get; set; }

        // The NPC's own innate weapons (a wolf: a bite and claws). They replace the default fists and feet. Null (not stored) = not set: the default applies.
        // An empty list is never stored: the admin API cannot tell it from not set, so both read as null.
        [BsonElement("innateWeapons", Order = 17)] [BsonIgnoreIfNull] public List<MUD.Core.Fighting.InnateWeapon> InnateWeapons { get; set; }

        // The keys of the spells the NPC knows (specs/SPELLS.md). Null (not stored) = none. An empty list is never stored: the admin API cannot tell it from not set.
        [BsonElement("knownSpells", Order = 18)] [BsonIgnoreIfNull] public List<string> KnownSpells { get; set; }

        // The stance the NPC starts in: "parry" or "block" (specs/COMBAT.md R2). Null (not stored) = not set: dodge. "dodge" is never stored, as a living omits it.
        [BsonElement("stance", Order = 19)] [BsonIgnoreIfNull] public string Stance { get; set; }

        // A new NPC (new id) holding a copy of what the template defines (specs/NPC_TEMPLATES.md "Spawning"). A stat that is not set gets
        // the Living default; the current vitals start at their maxima. No inventory, behaviors or components. The NPC is not placed
        // anywhere and not stored. Used by the clone command.
        public NPC ToNpc(World world)
        {
            var npc = new NPC(world)
            {
                ShortDescription = Short,
                LongDescription = Long,
                Handles = new List<string>(Handles),
                Adjectives = new List<string>(Adjectives),
                Plurals = new List<string>(Plurals),
                MaxHealth = (short)(MaxHealth ?? NpcTemplateRules.DefaultVital),
                MaxStamina = (short)(MaxStamina ?? NpcTemplateRules.DefaultVital),
                MaxAlacrity = (short)(MaxAlacrity ?? NpcTemplateRules.DefaultVital),
                Experience = Experience ?? NpcTemplateRules.DefaultExperience,
                Strength = (byte)(Strength ?? NpcTemplateRules.DefaultAbility),
                Dexterity = (byte)(Dexterity ?? NpcTemplateRules.DefaultAbility),
                Intelligence = (byte)(Intelligence ?? NpcTemplateRules.DefaultAbility),
                Wisdom = (byte)(Wisdom ?? NpcTemplateRules.DefaultAbility),
                Constitution = (byte)(Constitution ?? NpcTemplateRules.DefaultAbility),
                Charisma = (byte)(Charisma ?? NpcTemplateRules.DefaultAbility),
                TemplateId = Id,
                TemplateVersion = Version,
            };
            if (InnateWeapons != null && InnateWeapons.Count > 0) { npc.InnateWeapons = InnateWeapons.Select(w => w.Copy()).ToList(); }
            if (KnownSpells != null && KnownSpells.Count > 0) { npc.KnownSpells = KnownSpells.ToArray(); }
            if (Stance != null) { npc.Stance = MUD.Core.Fighting.Stance.Find(Stance) ?? MUD.Core.Fighting.Stance.Dodge; }
            return npc;
        }
    }
}
