using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Data
{
    // A library template of one area (item templates, NPC templates): a reusable definition the creators keep, organised by area. The id is
    // "<area>.<local>" like a room key, so the area is the key prefix. Text is never null and lists are never null: assigning null stores
    // empty.
    public abstract class TemplateEntity : AuthoredEntity
    {
        private string _area = string.Empty;
        private string _short = string.Empty;
        private string _long = string.Empty;
        private List<string> _handles = new List<string>();
        private List<string> _adjectives = new List<string>();
        private List<string> _plurals = new List<string>();

        [BsonElement("area", Order = 1)]
        public string Area { get { return _area; } set { _area = value ?? string.Empty; } }

        [BsonElement("short", Order = 2)]
        public string Short { get { return _short; } set { _short = value ?? string.Empty; } }

        [BsonElement("long", Order = 3)]
        public string Long { get { return _long; } set { _long = value ?? string.Empty; } }

        [BsonElement("handles", Order = 4)]
        public List<string> Handles { get { return _handles; } set { _handles = value ?? new List<string>(); } }

        [BsonElement("adjectives", Order = 5)]
        public List<string> Adjectives { get { return _adjectives; } set { _adjectives = value ?? new List<string>(); } }

        [BsonElement("plurals", Order = 6)]
        public List<string> Plurals { get { return _plurals; } set { _plurals = value ?? new List<string>(); } }

        // 1 on create, +1 on every edit that changes something.
        [BsonElement("version", Order = 20)]
        public int Version { get; set; } = 1;
    }
}
