using System;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Generation.Terrains
{
    // The terrain library as one thing (specs/TERRAIN_GENERATORS.md section 6.3): its four entity collections and the meta document whose
    // version counter every library write bumps. The repositories are the persistence; this is the concept that ties them to one version.
    public class TerrainLibraryRepositories
    {
        public TerrainLibraryRepositories(IDescriptionFragmentRepository fragments, IFeatureTemplateRepository features, INeighborPhraseRepository phrases,
            ITerrainTypeRepository terrainTypes, ILibraryMetaRepository meta)
        {
            Fragments = fragments ?? throw new ArgumentNullException(nameof(fragments));
            Features = features ?? throw new ArgumentNullException(nameof(features));
            Phrases = phrases ?? throw new ArgumentNullException(nameof(phrases));
            TerrainTypes = terrainTypes ?? throw new ArgumentNullException(nameof(terrainTypes));
            Meta = meta ?? throw new ArgumentNullException(nameof(meta));
        }

        public IDescriptionFragmentRepository Fragments { get; }
        public IFeatureTemplateRepository Features { get; }
        public INeighborPhraseRepository Phrases { get; }
        // Terrain types (collection terrain_type): the owners of the three entity kinds above.
        public ITerrainTypeRepository TerrainTypes { get; }
        public ILibraryMetaRepository Meta { get; }

        // Index on terrain for each entity collection (section 6.3). Index creation is idempotent.
        public void CreateIndexes()
        {
            Fragments.CreateTerrainIndex();
            Features.CreateTerrainIndex();
            Phrases.CreateTerrainIndex();
        }
    }
}
