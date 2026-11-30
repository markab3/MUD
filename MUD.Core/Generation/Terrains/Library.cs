using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Data;

namespace MUD.Core.Generation.Terrains
{
    // Library entities (specs/TERRAIN_GENERATORS.md section 6.1). Every entity is scoped to EXACTLY ONE terrain type:
    // Terrain is the id of a terrain type ("<area>.<local>", see TerrainType). There is no unscoped entity and no entity shared
    // by several terrains (owner decision 2026-11-27: shared entries are one copy per terrain).
    public interface ITerrainScoped
    {
        string Id { get; set; }
        // The terrain type id. Empty only on a stored document that has no `terrain` field;
        // the generators never see such an entity.
        string Terrain { get; set; }
    }

    // A library entity: an authored record (id chosen by the author, stamped with updatedAt/updatedBy on every write) that belongs to
    // exactly one terrain type. Fragments, feature templates and neighbour phrases all are this.
    public abstract class TerrainScopedEntity : AuthoredEntity, ITerrainScoped
    {
        private string _terrain = string.Empty;

        [BsonElement("terrain", Order = 1)]
        public string Terrain { get { return _terrain; } set { _terrain = value ?? string.Empty; } }
    }

    // Collection "terrain_fragments".
    public class DescriptionFragment : TerrainScopedEntity
    {
        private string _slot = string.Empty;
        private string _text = string.Empty;
        private List<string> _tags = new List<string>();

        [BsonElement("slot", Order = 2)]
        public string Slot { get { return _slot; } set { _slot = value ?? string.Empty; } }

        [BsonElement("text", Order = 3)]
        public string Text { get { return _text; } set { _text = value ?? string.Empty; } }

        // Weight 0 = never picked (the weighted pick excludes weight <= 0).
        [BsonElement("weight", Order = 4)]
        public int Weight { get; set; } = 1;

        [BsonElement("tags", Order = 5)]
        public List<string> Tags { get { return _tags; } set { _tags = value ?? new List<string>(); } }
    }

    // Collection "terrain_features".
    public class FeatureTemplate : TerrainScopedEntity
    {
        private string _short = string.Empty;
        private string _long = string.Empty;
        private string _roomLine;
        private List<string> _handles = new List<string>();
        private List<string> _adjectives = new List<string>();
        private List<string> _tags = new List<string>();

        [BsonElement("short", Order = 2)]
        public string Short { get { return _short; } set { _short = value ?? string.Empty; } }

        [BsonElement("long", Order = 3)]
        public string Long { get { return _long; } set { _long = value ?? string.Empty; } }

        [BsonElement("handles", Order = 4)]
        public List<string> Handles { get { return _handles; } set { _handles = value ?? new List<string>(); } }

        [BsonElement("adjectives", Order = 5)]
        public List<string> Adjectives { get { return _adjectives; } set { _adjectives = value ?? new List<string>(); } }

        // Null when the feature has no room line. The stored document holds an empty string in that case (as it always did).
        [BsonIgnore]
        public string RoomLine { get { return _roomLine; } set { _roomLine = string.IsNullOrEmpty(value) ? null : value; } }

        [BsonElement("roomLine", Order = 6)]
        public string StoredRoomLine { get { return _roomLine ?? string.Empty; } set { RoomLine = value; } }

        [BsonElement("weight", Order = 7)]
        public int Weight { get; set; } = 1;

        [BsonElement("chance", Order = 8)]
        public double Chance { get; set; } = 1.0;

        [BsonElement("version", Order = 9)]
        public int Version { get; set; } = 1;

        [BsonElement("tags", Order = 10)]
        public List<string> Tags { get { return _tags; } set { _tags = value ?? new List<string>(); } }
    }

    // Collection "terrain_neighbor_phrases". Terrain is the ROOM terrain (terrain type id) the phrase appears in.
    public class NeighborPhrase : TerrainScopedEntity
    {
        private string _neighborTerrain = string.Empty;
        private string _text = string.Empty;

        // The terrain type id of the neighbouring cell that triggers the phrase. Always in the same area as Terrain.
        [BsonElement("neighborTerrain", Order = 2)]
        public string NeighborTerrain { get { return _neighborTerrain; } set { _neighborTerrain = value ?? string.Empty; } }

        // Contains the {dir} placeholder.
        [BsonElement("text", Order = 3)]
        public string Text { get { return _text; } set { _text = value ?? string.Empty; } }

        [BsonElement("weight", Order = 4)]
        public int Weight { get; set; } = 1;

        // True: several sides with the same neighbour terrain become one sentence ("north and east").
        [BsonElement("merge", Order = 5)]
        public bool Merge { get; set; } = true;
    }

    // Read-only snapshot of the terrain library. Every query is per terrain type id ("<area>.<local>"); an entity is returned only when
    // its Terrain equals the requested id. Results are ordered by Id (ordinal) for stable draws.
    public interface ILibrary
    {
        int Version { get; }
        IReadOnlyList<DescriptionFragment> Fragments(string terrainTypeId, string slot);
        IReadOnlyList<FeatureTemplate> Features(string terrainTypeId);
        IReadOnlyList<NeighborPhrase> Phrases(string roomTerrainTypeId, string neighborTerrainTypeId);
        FeatureTemplate FeatureById(string id);
    }

    public class InMemoryLibrary : ILibrary
    {
        public int Version { get; set; } = 1;
        public List<DescriptionFragment> FragmentList { get; } = new List<DescriptionFragment>();
        public List<FeatureTemplate> FeatureList { get; } = new List<FeatureTemplate>();
        public List<NeighborPhrase> PhraseList { get; } = new List<NeighborPhrase>();

        public IReadOnlyList<DescriptionFragment> Fragments(string terrainTypeId, string slot)
        {
            return FragmentList.Where(f => Is(f.Terrain, terrainTypeId) && f.Slot == slot)
                .OrderBy(f => f.Id, StringComparer.Ordinal).ToList();
        }

        public IReadOnlyList<FeatureTemplate> Features(string terrainTypeId)
        {
            return FeatureList.Where(f => Is(f.Terrain, terrainTypeId)).OrderBy(f => f.Id, StringComparer.Ordinal).ToList();
        }

        public IReadOnlyList<NeighborPhrase> Phrases(string roomTerrainTypeId, string neighborTerrainTypeId)
        {
            return PhraseList.Where(p => Is(p.Terrain, roomTerrainTypeId) && p.NeighborTerrain == neighborTerrainTypeId)
                .OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
        }

        public FeatureTemplate FeatureById(string id)
        {
            return FeatureList.FirstOrDefault(f => f.Id == id);
        }

        private static bool Is(string entityTerrain, string wanted)
        {
            return !string.IsNullOrEmpty(entityTerrain) && entityTerrain == wanted;
        }
    }
}
