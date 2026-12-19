namespace MUD.Core.Spells
{
    // What a spell is cast at (specs/SPELLS.md section 2): a Spell subclass declares one.
    public enum SpellTargetRule
    {
        // No target: the spell acts on the caster or on the room. Anything typed after 'at' is ignored.
        None,
        // One living in the caster's room that the caster can see.
        Living,
        // One item the caster has on the person or that lies in the caster's room.
        Item
    }
}
