using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Mastery
{
    // A living's masteries (specs/SKILLS.md 4.2 and 4.3): a mastery key to a score from 0 to 1000. A key never given reads 0.
    // 1000 is fully mastered. Only the queries the later limit rule needs are here; nothing enforces a limit or a prerequisite.
    public sealed class MasteryScores
    {
        public const int Mastered = 1000;

        private readonly Dictionary<string, int> _scores = new Dictionary<string, int>();

        public bool IsEmpty { get { return _scores.Count == 0; } }

        public int Get(string key)
        {
            int score;
            return key != null && _scores.TryGetValue(key, out score) ? score : 0;
        }

        /// <summary>Sets the score, clamped to 0..1000. A key that is not a valid mastery key is refused: false, nothing changes.</summary>
        public bool Set(string key, long score)
        {
            if (!MasteryKey.IsValid(key)) { return false; }
            _scores[key] = Clamp(score);
            return true;
        }

        /// <summary>Adds a signed whole number to the score; the result is clamped the same way. A key that is not valid is refused: false, nothing changes.</summary>
        public bool Add(string key, long amount)
        {
            if (!MasteryKey.IsValid(key)) { return false; }
            // An amount beyond the whole range gives the same result as the range's edge, so it is bounded first and the sum cannot overflow.
            _scores[key] = Clamp((long)Get(key) + System.Math.Clamp(amount, -Mastered, Mastered));
            return true;
        }

        /// <summary>True when the score is 1000.</summary>
        public bool IsMastered(string key) { return Get(key) == Mastered; }

        /// <summary>The number of masteries in progress: started (score above 0) and not complete (score below 1000).</summary>
        public int ActiveCount { get { return _scores.Values.Count(score => score > 0 && score < Mastered); } }

        /// <summary>The stored form: mastery key to score, for the keys that were given a score.</summary>
        public Dictionary<string, int> ToStored() { return new Dictionary<string, int>(_scores); }

        /// <summary>Reads the stored form. A stored score outside the range is clamped; a key that is not valid is ignored. Null reads as empty.</summary>
        public static MasteryScores FromStored(IDictionary<string, int> stored)
        {
            var scores = new MasteryScores();
            if (stored == null) { return scores; }
            foreach (KeyValuePair<string, int> entry in stored) { scores.Set(entry.Key, entry.Value); }
            return scores;
        }

        private static int Clamp(long score) { return score < 0 ? 0 : score > Mastered ? Mastered : (int)score; }
    }
}
