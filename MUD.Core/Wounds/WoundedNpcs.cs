using System.Collections.Generic;
using MUD.Core.GameObjects;

namespace MUD.Core.Wounds
{
    // The NPCs that carry wounds or timed skill modifiers (the modifiers use the same clock). Players age their wounds in their own heartbeat; an NPC is not visited by the world's heartbeat, so the
    // world calls Heartbeat here, which ages the wounds of exactly these NPCs and drops an NPC from the set when its last wound has gone
    // (the same idea as Combat.Heartbeat, which also drives NPCs without an NPC heartbeat entry). Runtime only. Game thread only.
    public sealed class WoundedNpcs
    {
        private readonly List<NPC> _npcs = new List<NPC>();

        public int Count { get { return _npcs.Count; } }

        public void Track(NPC npc)
        {
            if (!_npcs.Contains(npc)) { _npcs.Add(npc); }
        }

        public void Untrack(NPC npc)
        {
            _npcs.Remove(npc);
        }

        public void Heartbeat()
        {
            foreach (NPC npc in _npcs.ToArray())
            {
                npc.AgeWounds();
                npc.AgeSkillModifiers();
                npc.CastState.AgeAlacrity();
                npc.CastState.AgeCasting();
                if (npc.Wounds.Count == 0 && npc.SkillModifiers.Count == 0 && npc.AlacritySpent == 0 && npc.Casting == null) { _npcs.Remove(npc); }
            }
        }
    }
}
