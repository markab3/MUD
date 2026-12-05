using System.Collections.Generic;
using MUD.Core.Fighting;

namespace MUD.Tests
{
    // The dice of a test: returns the given values in order, then starts again from the first. A roll is asked first, and a body part
    // only after a roll that was not a miss, so a test lists roll, part number, roll, part number for the two sides of a round.
    public sealed class FixedDice : IDice
    {
        private readonly int[] _values;
        private int _next;

        public readonly List<int> Asked = new List<int>();

        public FixedDice(params int[] values) { _values = values; }

        public int Next(int maxInclusive)
        {
            int value = _values[_next++ % _values.Length];
            Asked.Add(maxInclusive);
            return value;
        }
    }
}
