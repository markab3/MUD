using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.GameObjects
{
    // A book of spells (specs/SPELLS.md section 6): carried, never a container. It holds spell keys; `read` teaches the reader each one it does not know.
    // Not an item template kind yet (a template has no field for the spell keys), so a book is made in code or stored directly.
    public class Book : InventoryItem
    {
        public const string KindName = "book";

        public override string Kind { get { return KindName; } }

        // The keys of the spells inscribed in the book, in order. Stored as "spells", omitted when empty.
        [BsonElement("spells")]
        public List<string> Spells { get { return _spells ?? (_spells = new List<string>()); } set { _spells = value; } }
        private List<string> _spells;

        public bool ShouldSerializeSpells() { return Spells.Count > 0; }
    }
}
