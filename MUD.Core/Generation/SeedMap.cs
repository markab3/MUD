using System.Text;
using System.Text.RegularExpressions;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Data;

namespace MUD.Core.Generation
{
    // A seed map (collection "seed_map"): the generator's ASCII map file (specs/TERRAIN_GENERATORS.md), stored in MongoDB so that edits made on the
    // website survive a deploy. The id is the map name (the file name stem); the area is the map's generator.prefix. Name rules are below.
    public sealed class SeedMap : AuthoredEntity
    {
        public const string SourceFile = "file";   // seeded from a repository file and never edited
        public const string SourceWeb = "web";     // created or edited through the Admin API

        public const int MaxYamlBytes = 200 * 1024;
        public const int MaxName = RoomRules.MaxLocalKey;
        public static readonly Regex NamePattern = new Regex("^[a-z0-9_]+$");

        private string _area = string.Empty;
        private string _yaml = string.Empty;
        private string _source = SourceWeb;

        [BsonElement("area", Order = 1)]
        public string Area { get { return _area; } set { _area = value ?? string.Empty; } }

        [BsonElement("yaml", Order = 2)]
        public string Yaml { get { return _yaml; } set { _yaml = value ?? string.Empty; } }

        [BsonElement("version", Order = 3)]
        public int Version { get; set; } = 1;

        [BsonElement("source", Order = 4)]
        public string Source { get { return _source; } set { _source = value ?? SourceWeb; } }

        public static string CheckName(string name)
        {
            if (string.IsNullOrEmpty(name)) { return "The name is required."; }
            if (name.Length > MaxName) { return "The name is at most " + MaxName + " characters."; }
            if (!NamePattern.IsMatch(name)) { return "The name may only contain lowercase letters, digits and '_'."; }
            return null;
        }

        public static bool IsTooLarge(string yaml) { return Encoding.UTF8.GetByteCount(yaml ?? string.Empty) > MaxYamlBytes; }
    }
}
