using System;
using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Skills
{
    // A living's skill levels (specs/SKILLS.md 3.2 and 3.3). Only skills that were given a level are held; a skill never given reads 0.
    // A level is a whole number 0 or more; the only ceiling is the int32 limit of the storage type.
    public sealed class SkillLevels
    {
        private readonly Dictionary<Skill, int> _levels = new Dictionary<Skill, int>();

        public bool IsEmpty { get { return _levels.Count == 0; } }

        /// <summary>True when the skill was given a level (0 included); false when it was never given and only reads 0.</summary>
        public bool Has(Skill skill) { return _levels.ContainsKey(skill); }

        public int Get(Skill skill)
        {
            int level;
            return _levels.TryGetValue(skill, out level) ? level : 0;
        }

        /// <summary>Sets the level, clamped to 0..int.MaxValue. Setting 0 stores 0.</summary>
        public void Set(Skill skill, long level)
        {
            _levels[skill] = Clamp(level);
        }

        /// <summary>Adds a signed whole number to the level; the result is clamped the same way, so it cannot go below 0 or overflow.</summary>
        public void Add(Skill skill, long amount)
        {
            _levels[skill] = Clamp((long)Get(skill) + amount);
        }

        public SkillBand Band(Skill skill) { return SkillBand.ForLevel(Get(skill)); }

        /// <summary>The stored form: skill key to level, for the skills that were given a level.</summary>
        public Dictionary<string, int> ToStored()
        {
            return _levels.ToDictionary(e => e.Key.Key, e => e.Value);
        }

        /// <summary>Reads the stored form. A stored level outside the range is clamped; a key that is not a skill is ignored. Null reads as empty.</summary>
        public static SkillLevels FromStored(IDictionary<string, int> stored)
        {
            var levels = new SkillLevels();
            if (stored == null) { return levels; }
            foreach (KeyValuePair<string, int> entry in stored)
            {
                Skill skill = Skill.Find(entry.Key);
                if (skill != null) { levels.Set(skill, entry.Value); }
            }
            return levels;
        }

        private static int Clamp(long level) { return level < 0 ? 0 : level > int.MaxValue ? int.MaxValue : (int)level; }
    }
}
