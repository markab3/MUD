using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Wounds
{
    // The wound types as the game reads them: a snapshot of the wound_type collection, read on first use and again on Refresh (call it after
    // the library is edited), so reading a living's vitals does not go to the database.
    public sealed class WoundLibrary
    {
        private readonly IWoundTypeRepository _store;
        private volatile Dictionary<string, WoundType> _snapshot;

        public WoundLibrary(IWoundTypeRepository store)
        {
            _store = store ?? throw new ArgumentNullException("store");
        }

        public void Refresh()
        {
            _snapshot = _store.List().ToDictionary(t => t.Id, StringComparer.Ordinal);
        }

        // The wound type with this id, or null.
        public WoundType Get(string id)
        {
            if (id == null) { return null; }
            if (_snapshot == null) { Refresh(); }
            WoundType type;
            return _snapshot.TryGetValue(id, out type) ? type : null;
        }

        // The wound type whose id or name is this text (case does not matter), or null.
        public WoundType Find(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) { return null; }
            if (_snapshot == null) { Refresh(); }
            text = text.Trim();
            return _snapshot.Values.FirstOrDefault(t => string.Equals(t.Id, text, StringComparison.OrdinalIgnoreCase) || string.Equals(t.Name, text, StringComparison.OrdinalIgnoreCase));
        }
    }
}
