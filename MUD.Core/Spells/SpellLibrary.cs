using System;
using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Spells
{
    // The spells of the game, registered in code (specs/SPELLS.md section 5): the world reads them once at start. Keys are unique; a second spell with
    // the same key is an error when the library is built. Like WoundLibrary it is read, never edited while the game runs.
    public sealed class SpellLibrary
    {
        private readonly Dictionary<string, Spell> _byKey = new Dictionary<string, Spell>(StringComparer.Ordinal);

        // The library of the code-defined spells.
        public SpellLibrary() : this(CodeDefined()) { }

        public SpellLibrary(IEnumerable<Spell> spells)
        {
            foreach (Spell spell in spells ?? new Spell[0])
            {
                if (_byKey.ContainsKey(spell.Key)) { throw new ArgumentException("Two spells have the key '" + spell.Key + "'."); }
                _byKey[spell.Key] = spell;
            }
        }

        // The one place a code-defined spell is registered: add `new TheSpell()` to this list.
        private static Spell[] CodeDefined()
        {
            return new Spell[] { new FireArrow(), new Nebulosity() };
        }

        public IEnumerable<Spell> All { get { return _byKey.Values; } }

        // The spell with this key, or null.
        public Spell Get(string key)
        {
            Spell spell;
            return key != null && _byKey.TryGetValue(key, out spell) ? spell : null;
        }
    }
}
