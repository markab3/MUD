using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson.Serialization.Options;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.GameObjects
{
    // A room that is a bank (specs/BANKS.md): a kind of room (specs/ROOM_FILES.md section 4a), stored with the class name BankRoom. It holds a VAULT of coins for
    // its depositors and implements IContainer for it (Contents is the vault, stored as "vault"; the capacity is unlimited). It is kept apart from the items lying
    // in the room (Room.Items). BALANCES say how many gold each depositor has here, keyed by the stored id of the player; they are local to this room. The vault
    // and the balances are both state: nothing of a bank is definition, and an area file never writes them. The vault holds at least the sum of the balances after
    // any deposit or withdrawal; nothing guards a room whose vault was edited to hold less.
    [BsonDiscriminator(Required = true)]
    public class BankRoom : Room, IContainer
    {
        public const string KindName = "bank";

        // The stored fields only a bank room owns. A room of another kind has none of them (a kind change drops them).
        public static readonly string[] OwnedFields = new[] { "vault", "balances" };

        public BankRoom(IRoomRepository roomRepository) : base(roomRepository) { }

        [BsonIgnore]
        public override string Kind { get { return KindName; } }

        // The coins in the vault (stacks of Coins, which merge into one); always stored.
        [BsonElement("vault")]
        public List<InventoryItem> Contents { get { return _contents ?? (_contents = new List<InventoryItem>()); } set { _contents = value; } }

        private List<InventoryItem> _contents;

        // A bank holds without limit.
        [BsonIgnore]
        public int Capacity { get { return int.MaxValue; } set { } }

        // Whole gold per depositor (the stored id of the player, or the id of an NPC); a depositor with nothing has no entry. Stored as a list of key and value
        // documents, because an id may hold characters a document key cannot.
        [BsonElement("balances")]
        [BsonDictionaryOptions(DictionaryRepresentation.ArrayOfDocuments)]
        public Dictionary<string, int> Balances { get { return _balances ?? (_balances = new Dictionary<string, int>()); } set { _balances = value; } }

        private Dictionary<string, int> _balances;

        // How many coins the vault holds.
        [BsonIgnore]
        public long VaultTotal { get { return Contents.OfType<Coins>().Sum(stack => (long)stack.Count); } }

        // How many depositors have a balance here.
        [BsonIgnore]
        public int Accounts { get { return Balances.Count(entry => entry.Value > 0); } }

        // The gold the depositor has here (0 when none).
        public int BalanceOf(string depositorId)
        {
            return depositorId != null && Balances.TryGetValue(depositorId, out int gold) ? gold : 0;
        }

        // Puts count coins in the vault (merging into the stack there).
        public void AddToVault(int count)
        {
            if (count > 0) { new Coins(count).AddTo(Contents); }
        }

        // Takes count coins out of the vault. False, and nothing changes, when it holds fewer.
        public bool TakeFromVault(int count)
        {
            if (count > VaultTotal) { return false; }
            foreach (Coins stack in Contents.OfType<Coins>().ToList())
            {
                int taken = Math.Min(count, stack.Count);
                if (taken == stack.Count) { Contents.Remove(stack); } else { stack.Count -= taken; }
                count -= taken;
            }
            return true;
        }

        // The vault and the balances are state: they are written with the items of the room.
        protected override void AddStateFields(MongoDB.Bson.BsonDocument state, MongoDB.Bson.BsonDocument whole)
        {
            state["vault"] = whole["vault"];
            state["balances"] = whole["balances"];
        }
    }
}
