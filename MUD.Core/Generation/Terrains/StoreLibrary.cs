using System;
using System.Collections.Generic;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Generation.Terrains
{
    // ILibrary over the library repositories. Generators call ILibrary many times per run, so it reads one immutable snapshot (section 6.4:
    // "a single snapshot read at the start of a run") and keeps it until Refresh() is called (the admin API does after every write).
    public sealed class StoreLibrary : ILibrary
    {
        private readonly TerrainLibraryRepositories _store;
        private readonly object _gate = new object();
        private InMemoryLibrary _snapshot;

        public StoreLibrary(TerrainLibraryRepositories store)
        {
            _store = store ?? throw new ArgumentNullException("store");
        }

        // Reads the store now and replaces the cached snapshot.
        public ILibrary Refresh()
        {
            var fresh = new InMemoryLibrary { Version = _store.Meta.GetVersion() ?? 0 };
            // A document without a terrain is never returned: the InMemoryLibrary queries match on Terrain.
            fresh.FragmentList.AddRange(_store.Fragments.List());
            fresh.FeatureList.AddRange(_store.Features.List());
            fresh.PhraseList.AddRange(_store.Phrases.List());
            lock (_gate) { _snapshot = fresh; }
            return fresh;
        }

        private InMemoryLibrary Current()
        {
            lock (_gate) { if (_snapshot != null) { return _snapshot; } }
            Refresh();
            lock (_gate) { return _snapshot; }
        }

        public int Version { get { return Current().Version; } }
        public IReadOnlyList<DescriptionFragment> Fragments(string terrain, string slot) { return Current().Fragments(terrain, slot); }
        public IReadOnlyList<FeatureTemplate> Features(string terrain) { return Current().Features(terrain); }
        public IReadOnlyList<NeighborPhrase> Phrases(string roomTerrain, string neighborTerrain) { return Current().Phrases(roomTerrain, neighborTerrain); }
        public FeatureTemplate FeatureById(string id) { return Current().FeatureById(id); }
    }
}
