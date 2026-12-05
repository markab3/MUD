using System;

namespace MUD.Core.Fighting
{
    public sealed class RandomDice : IDice
    {
        public int Next(int maxInclusive)
        {
            return Random.Shared.Next(maxInclusive + 1);
        }
    }
}
