using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MUD.Core.Areas;
using MUD.Core.Generation.Terrains;
using MUD.Core.Import;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Generation
{
    // The seed_map collection first; the fallback (the file directory) only for a name that has no record. A database failure is not hidden by the
    // fallback: it throws, so a regen never runs on stale file text while the real text is unreachable.
    public sealed class StoreMapSource : IMapSource
    {
        private readonly ISeedMapRepository _store;
        private readonly IMapSource _fallback;

        public StoreMapSource(ISeedMapRepository store, IMapSource fallback)
        {
            _store = store ?? throw new ArgumentNullException("store");
            _fallback = fallback;
        }

        public IReadOnlyList<string> Names()
        {
            var names = new HashSet<string>(_store.List().Select(m => m.Id), StringComparer.Ordinal);
            if (_fallback != null) { foreach (string n in _fallback.Names()) { names.Add(n); } }
            return names.OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        public string ReadText(string name)
        {
            var record = Find(name);
            if (record != null) { return record.Yaml; }
            return _fallback?.ReadText(name);
        }

        public string AreaOf(string name)
        {
            var record = Find(name);
            if (record != null) { return string.IsNullOrEmpty(record.Area) ? null : record.Area; }
            return _fallback?.AreaOf(name);
        }

        private SeedMap Find(string name)
        {
            return string.IsNullOrWhiteSpace(name) || !SeedMap.NamePattern.IsMatch(name) ? null : _store.Get(name);
        }
    }

}
