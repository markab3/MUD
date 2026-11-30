using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MUD.Data;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace MUD.Core.Generation.Terrains
{
    // Reads the area-relevant part of a map file: the generator block (prefix, name, description) and the legend template names.
    public static class MapAreaReader
    {
        // Null when the text is not a map file with a valid generator.prefix.
        public static MapAreaInfo Read(string mapYaml)
        {
            try
            {
                var stream = new YamlStream();
                stream.Load(new StringReader(mapYaml ?? string.Empty));
                var root = stream.Documents.Count == 0 ? null : stream.Documents[0].RootNode as YamlMappingNode;
                var gen = Child(root, "generator") as YamlMappingNode;
                string prefix = Scalar(gen, "prefix");
                if (prefix == null || RoomRules.CheckAreaPrefix(prefix) != null) { return null; }
                var info = new MapAreaInfo
                {
                    Prefix = prefix,
                    Name = RoomRules.NormalizeText(Scalar(gen, "name") ?? string.Empty),
                    Description = RoomRules.NormalizeText(Scalar(gen, "description") ?? string.Empty),
                };
                if (string.IsNullOrEmpty(info.Name)) { info.Name = AreaRules.ReadableName(prefix); }
                var legend = Child(root, "legend") as YamlMappingNode;
                if (legend != null)
                {
                    foreach (var pair in legend.Children)
                    {
                        string template = pair.Value is YamlScalarNode s ? s.Value : Scalar(pair.Value as YamlMappingNode, "template");
                        if (!string.IsNullOrEmpty(template) && !info.Terrains.Contains(template)) { info.Terrains.Add(template); }
                    }
                }
                return info;
            }
            catch (YamlException) { return null; }
        }

        // Every <contentDirectory>/maps/*.map.yaml, ordered by file name. Unreadable and invalid files are skipped. A prefix used by two
        // files is read once (the first file wins).
        public static List<MapAreaInfo> ReadDirectory(string contentDirectory)
        {
            return ReadSource(new FileMapSource(contentDirectory));
        }

        // The same over any map source (the seed_map collection with the file directory as fallback in production), ordered by map name.
        public static List<MapAreaInfo> ReadSource(IMapSource maps)
        {
            var result = new List<MapAreaInfo>();
            if (maps == null) { return result; }
            foreach (string name in maps.Names())
            {
                MapAreaInfo info;
                try { info = Read(maps.ReadText(name)); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                if (info != null && result.All(r => r.Prefix != info.Prefix)) { result.Add(info); }
            }
            return result;
        }

        private static YamlNode Child(YamlMappingNode m, string key)
        {
            YamlNode n;
            return m != null && m.Children.TryGetValue(new YamlScalarNode(key), out n) ? n : null;
        }

        private static string Scalar(YamlMappingNode m, string key) { return (Child(m, key) as YamlScalarNode)?.Value; }
    }
}
