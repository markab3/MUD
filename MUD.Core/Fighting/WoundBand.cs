using System.Linq;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.Fighting
{
    // One wound band of a weapon (specs/WOUNDS.md 7.3): when a blow lands on Part (a body part name, or "any" for every part) with an
    // adjusted roll from From to To (both ends included), the wound of type Wound is inflicted. Stored as { part, from, to, wound }.
    [BsonIgnoreExtraElements]
    public sealed class WoundBand
    {
        public const string AnyPart = "any";
        public const int LowestRoll = 0;
        public const int HighestRoll = 100;

        [BsonElement("part")]
        public string Part { get; set; } = AnyPart;

        [BsonElement("from")]
        public int From { get; set; }

        [BsonElement("to")]
        public int To { get; set; }

        [BsonElement("wound")]
        public string Wound { get; set; } = string.Empty;

        public bool Matches(BodyPart part, int adjustedRoll)
        {
            return (Part == AnyPart || Part == part.Name) && adjustedRoll >= From && adjustedRoll <= To;
        }

        public WoundBand Copy()
        {
            return new WoundBand { Part = Part, From = From, To = To, Wound = Wound };
        }

        // Null when the band may be stored, otherwise the rule broken. Whether the wound type exists is not looked at here.
        public string Check()
        {
            if (Part != AnyPart && BodyPart.Named(Part) == null) { return "each wound band must name a body part (" + string.Join(", ", BodyPart.All.Select(p => p.Name)) + ") or 'any'."; }
            if (From < LowestRoll || From > HighestRoll || To < LowestRoll || To > HighestRoll) { return "wound band rolls must be from " + LowestRoll + " to " + HighestRoll + "."; }
            if (From > To) { return "a wound band's first roll cannot be above its last roll."; }
            return null;
        }
    }
}
