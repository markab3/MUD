using System;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Data;

namespace MUD.Core.Generation.Terrains
{
    // The library's meta document (collection "terrain_meta", _id "library"): the version counter every library write bumps,
    // and when the library was seeded.
    public sealed class LibraryMeta : Entity
    {
        public const string LibraryId = "library";

        public LibraryMeta() { Id = LibraryId; }

        [BsonElement("version", Order = 1)]
        public int Version { get; set; }

        [BsonElement("seededAt", Order = 2)]
        public DateTime SeededAt { get; set; }
    }
}
