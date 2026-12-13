using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MUD.Core.Mastery;

namespace MUD.Core.Knowledge
{
    // A player's knowledge (specs/SKILLS.md 5.2 and 5.3): items in the order they were added. An item with a guid already in the
    // list is refused. There is no remove and no edit. A tag's total is derived each time and not stored.
    public sealed class KnowledgeList
    {
        private static readonly Regex GuidForm = new Regex("^[0-9a-f]{32}$", RegexOptions.CultureInvariant);

        private readonly List<KnowledgeItem> _items = new List<KnowledgeItem>();

        public bool IsEmpty { get { return _items.Count == 0; } }

        public int Count { get { return _items.Count; } }

        public bool Contains(string guid) { return guid != null && _items.Any(item => item.Guid == guid); }

        /// <summary>
        /// Adds an item. Refused, with nothing changed, when the guid is not 32 lowercase hex digits or is already in the list,
        /// when there are no pairs, when a tag breaks the mastery key form (40 characters at most), when a tag is repeated, or
        /// when an amount is below 1 or above 2147483647.
        /// </summary>
        public KnowledgeResult Add(string guid, IEnumerable<KeyValuePair<string, long>> tags)
        {
            if (guid == null || !GuidForm.IsMatch(guid))
            {
                return KnowledgeResult.Refused(KnowledgeOutcome.GuidInvalid, "A knowledge guid is 32 lowercase hexadecimal digits.");
            }
            if (Contains(guid))
            {
                return KnowledgeResult.Refused(KnowledgeOutcome.GuidAlreadyAdded, "That knowledge was already added.");
            }
            List<KeyValuePair<string, long>> pairs = tags == null ? new List<KeyValuePair<string, long>>() : tags.ToList();
            if (pairs.Count == 0)
            {
                return KnowledgeResult.Refused(KnowledgeOutcome.NoTags, "A knowledge item needs at least one tag and amount.");
            }
            var stored = new Dictionary<string, int>();
            foreach (KeyValuePair<string, long> pair in pairs)
            {
                if (!MasteryKey.IsValid(pair.Key))
                {
                    return KnowledgeResult.Refused(KnowledgeOutcome.TagInvalid, "A knowledge tag is 1 to 40 lowercase letters or digits, with single hyphens between them.");
                }
                if (stored.ContainsKey(pair.Key))
                {
                    return KnowledgeResult.Refused(KnowledgeOutcome.TagRepeated, "A knowledge item may carry each tag only once.");
                }
                if (pair.Value < 1 || pair.Value > int.MaxValue)
                {
                    return KnowledgeResult.Refused(KnowledgeOutcome.AmountInvalid, "A knowledge amount is a whole number from 1 to 2147483647.");
                }
                stored[pair.Key] = (int)pair.Value;
            }
            _items.Add(new KnowledgeItem { Guid = guid, Tags = stored });
            return KnowledgeResult.Done();
        }

        /// <summary>The sum, over every item, of the amount that item carries for the tag. A tag no item carries totals 0. 64-bit, so it cannot overflow.</summary>
        public long Total(string tag)
        {
            if (tag == null) { return 0; }
            long total = 0;
            foreach (KnowledgeItem item in _items)
            {
                int amount;
                if (item.Tags.TryGetValue(tag, out amount)) { total += amount; }
            }
            return total;
        }

        /// <summary>The stored form: the items in the order they were added, as copies.</summary>
        public List<KnowledgeItem> ToStored()
        {
            return _items.Select(item => new KnowledgeItem { Guid = item.Guid, Tags = new Dictionary<string, int>(item.Tags) }).ToList();
        }

        /// <summary>Reads the stored form. An item that breaks the rules, or repeats a guid already read, is ignored. Null reads as empty.</summary>
        public static KnowledgeList FromStored(IEnumerable<KnowledgeItem> stored)
        {
            var list = new KnowledgeList();
            if (stored == null) { return list; }
            foreach (KnowledgeItem item in stored)
            {
                if (item == null || item.Tags == null) { continue; }
                list.Add(item.Guid, item.Tags.Select(t => new KeyValuePair<string, long>(t.Key, t.Value)));
            }
            return list;
        }
    }
}
