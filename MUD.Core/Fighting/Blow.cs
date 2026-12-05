using MUD.Core.GameObjects;
using MUD.Core.Wounds;

namespace MUD.Core.Fighting
{
    // The outcome of one attack of one fighter in a round (specs/WOUNDS.md section 6), worked out but not yet applied. Applying it tells
    // the three audiences and adds the wound, if any, to the defender.
    public sealed class Blow
    {
        // To the attacker, to the defender, to the rest of the room.
        public string ActorText { get; }

        public string DefenderText { get; }

        public string RoomText { get; }

        public Living Attacker { get; }

        public Living Defender { get; }

        // Null when no wound is inflicted.
        public WoundType Wound { get; }

        public Blow(Living attacker, Living defender, WoundType wound, string actorText, string defenderText, string roomText)
        {
            Attacker = attacker;
            Defender = defender;
            Wound = wound;
            ActorText = actorText;
            DefenderText = defenderText;
            RoomText = roomText;
        }

        public void Apply()
        {
            Attacker.ReceiveMessage(ActorText);
            Defender.ReceiveMessage(DefenderText);
            if (Attacker.CurrentLocation != null) { Attacker.CurrentLocation.TellRoom(RoomText, new Living[] { Attacker, Defender }); }
            if (Wound != null) { Defender.AddWound(Wound); }
        }
    }
}
