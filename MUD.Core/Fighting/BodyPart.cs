using System;
using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Fighting
{
    // One of the eight body parts of a living (specs/WOUNDS.md section 3) and how likely a blow is to land on it. The set is fixed and
    // lives here only: the names are lower case with single spaces, the weights are relative.
    public sealed class BodyPart
    {
        public static readonly BodyPart Head = new BodyPart("head", 2);
        public static readonly BodyPart Neck = new BodyPart("neck", 1);
        public static readonly BodyPart Torso = new BodyPart("torso", 4);
        public static readonly BodyPart LeftArm = new BodyPart("left arm", 3);
        public static readonly BodyPart RightArm = new BodyPart("right arm", 3);
        public static readonly BodyPart Hands = new BodyPart("hands", 2);
        public static readonly BodyPart Legs = new BodyPart("legs", 4);
        public static readonly BodyPart Feet = new BodyPart("feet", 2);

        public static readonly IReadOnlyList<BodyPart> All = new[] { Head, Neck, Torso, LeftArm, RightArm, Hands, Legs, Feet };

        public static int TotalWeight { get { return All.Sum(p => p.Weight); } }

        public string Name { get; }

        public int Weight { get; }

        private BodyPart(string name, int weight)
        {
            Name = name;
            Weight = weight;
        }

        // The part with this exact name, or null.
        public static BodyPart Named(string name)
        {
            return All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
        }

        // A part chosen by weight: the dice give a number 0..TotalWeight-1 and the parts take consecutive runs of it in the order of All.
        public static BodyPart Pick(IDice dice)
        {
            int number = dice.Next(TotalWeight - 1);
            foreach (BodyPart part in All)
            {
                if (number < part.Weight) { return part; }
                number -= part.Weight;
            }
            return All[All.Count - 1];
        }

        public override string ToString() { return Name; }
    }
}
