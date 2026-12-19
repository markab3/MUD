namespace MUD.Core.Spells
{
    // One step of a spell's casting time (specs/SPELLS.md section 3): the message the caster sees, the message the others in the room see, and how many
    // heartbeats pass after the step before it (or after the start of the cast, for the first step) before this one is shown; 0 = at once.
    // The texts may hold {caster} (the caster's name, capitalised) and {target} (the target's name), filled in when the step is shown.
    // An empty text is not sent.
    public sealed class SpellStep
    {
        public string CasterMessage { get; }
        public string RoomMessage { get; }
        public int DelayBeats { get; }

        public SpellStep(string casterMessage, string roomMessage, int delayBeats)
        {
            CasterMessage = casterMessage ?? string.Empty;
            RoomMessage = roomMessage ?? string.Empty;
            DelayBeats = delayBeats < 0 ? 0 : delayBeats;
        }
    }
}
