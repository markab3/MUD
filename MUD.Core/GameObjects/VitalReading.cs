using System;

namespace MUD.Core.GameObjects
{
    /// <summary>
    /// One vital (health, stamina or alacrity) as it stands: the current value against its maximum. It says how full the vital is as a
    /// whole percentage and how it reads on the score sheet, e.g. "640/1000 (64%)".
    /// </summary>
    public readonly struct VitalReading
    {
        public int Current { get; }
        public int Max { get; }

        public VitalReading(int current, int max)
        {
            Current = current;
            Max = max;
        }

        /// <summary>Current as a percentage of Max, rounded to the nearest whole number (halves go up). 0 when Max is 0 or less.</summary>
        public int Percent
        {
            get { return Max <= 0 ? 0 : (int)Math.Round(Current * 100.0 / Max, MidpointRounding.AwayFromZero); }
        }

        public override string ToString()
        {
            return Current + "/" + Max + " (" + Percent + "%)";
        }
    }
}
