using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.GameObjects
{
    // A stack of gold coins (specs/ITEM_KINDS.md, Coins): ONE item holds Count coins, each worth 1 gold. Each coin weighs 1 unit (0.1 oz), so the stack
    // weighs Count, worked out when asked and never stored. The descriptions are made from the count. Stacks merge wherever they are added (AddTo),
    // and a count can be split off a stack (Portion, TakeOut).
    public class Coins : InventoryItem
    {
        public const string KindName = "coins";

        // The only kind of coin: the gold coin, worth 1 gold.
        public const string CoinName = "gold";

        // The weight of one coin, in units of 0.1 oz.
        public const int CoinWeight = 1;

        public Coins() { Describe(); }

        public Coins(int count)
        {
            _count = count;
            Describe();
        }

        public override string Kind { get { return KindName; } }

        private int _count = 1;

        // How many coins are in the stack: 1 or more.
        [BsonElement("count")]
        public int Count { get { return _count; } set { _count = value; Describe(); } }

        public override int TotalWeight { get { return Count * CoinWeight; } }

        public override string NameWithArticle { get { return ShortDescription; } }

        // A coin item has no weight of its own to store: the weight is the count.
        public override ItemProperties Owned(ItemProperties properties)
        {
            ItemProperties copy = base.Owned(properties);
            copy.Weight = 0;
            return copy;
        }

        // '1 gold coin' / '12 gold coins'.
        [BsonIgnore]
        public string CountedText { get { return Text(_count); } }

        // '1 gold coin' / '12 gold coins' for any number of coins.
        public static string Text(int count) { return count + " " + CoinName + (count == 1 ? " coin" : " coins"); }

        // The refusal for a count the player typed that this stack cannot give (verb: get, drop, put), or null when the count is fine.
        public string CountProblem(int typed, string verb)
        {
            if (typed < 1) { return string.Format("You can't {0} {1} coins.", verb, typed); }
            return typed > Count ? string.Format("You can't {0} {1} coins: there are only {2}.", verb, typed, CountedText) : null;
        }

        // 'a gold coin' / '12 gold coins', and a sentence.
        public void Describe()
        {
            ShortDescription = _count == 1 ? "a " + CoinName + " coin" : CountedText;
            LongDescription = _count == 1 ? "A single " + CoinName + " coin." : "A pile of " + _count + " " + CoinName + " coins.";
        }

        // 'coins', 'coin', 'gold', 'gold coin', 'gold coins' and the short description match; the handles of a template are not used.
        public override bool IsMatchForString(string input)
        {
            string word = (input ?? string.Empty).Trim().ToLowerInvariant();
            return word == "coin" || word == "coins" || word == CoinName || word == CoinName + " coin" || word == CoinName + " coins" || word == ShortDescription.ToLowerInvariant();
        }

        // A stack is matched as one thing, so a count in front of the words is the player's count of coins and not a count of stacks.
        public override bool IsPluralMatchForString(string input) { return false; }

        // The whole number typed in front of the words ('5 coins'), or null when there is none.
        public static int? CountTyped(string requested)
        {
            Match typed = Regex.Match((requested ?? string.Empty).Trim(), "^(\\d+) .+$");
            return typed.Success && int.TryParse(typed.Groups[1].Value, out int count) ? count : (int?)null;
        }

        // A stack of count coins when count is smaller than this stack (this one is not changed), otherwise this stack.
        public override InventoryItem Portion(int? count)
        {
            return count == null || count.Value >= Count ? this : new Coins(count.Value);
        }

        // Takes the portion (made by Portion) out of the place: the whole stack leaves it, or the stack gets smaller.
        public override bool TakeOut(List<InventoryItem> place, InventoryItem portion)
        {
            if (!place.Contains(this)) { return false; }
            if (ReferenceEquals(portion, this)) { return place.Remove(this); }
            Count -= ((Coins)portion).Count;
            return true;
        }

        // Adds the coins to the stack already in the place, or as a stack of their own.
        public override void AddTo(List<InventoryItem> place)
        {
            foreach (InventoryItem item in place)
            {
                if (item is Coins stack) { stack.Count += Count; return; }
            }
            place.Add(this);
        }
    }
}
