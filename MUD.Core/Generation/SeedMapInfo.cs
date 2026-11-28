using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace MUD.Core.Generation
{
    public sealed class SeedMapLegendInfo
    {
        public string Glyph { get; set; }
        public string Terrain { get; set; }
        // "#RRGGBB" upper case, or empty.
        public string Color { get; set; }
    }

    // What the list and the preview show of a map text, read without the terrain library and without running the generator: the grid rows
    // (trimmed the way the generator trims them), the legend and the number of cells that become rooms. Null from Read when the text is not a map
    // mapping at all; a map with a broken part just shows less (the generator's validation is the authority on errors).
    public sealed class SeedMapInfo
    {
        private static readonly Regex ColorPattern = new Regex("^#[0-9A-Fa-f]{6}$");

        public List<string> Rows { get; private set; } = new List<string>();
        public List<SeedMapLegendInfo> Legend { get; private set; } = new List<SeedMapLegendInfo>();
        public int Width { get { return Rows.Count == 0 ? 0 : Rows.Max(r => r.Length); } }
        public int Height { get { return Rows.Count; } }
        // Grid cells whose legend template is walkable (the generator makes a room of each). Overrides that add cells are not counted here.
        public int RoomCount { get; private set; }

        public static SeedMapInfo Read(string yaml)
        {
            YamlMappingNode root;
            try
            {
                var stream = new YamlStream();
                stream.Load(new StringReader(yaml ?? string.Empty));
                root = stream.Documents.Count == 0 ? null : stream.Documents[0].RootNode as YamlMappingNode;
            }
            catch (YamlException) { return null; }
            if (root == null) { return null; }

            var info = new SeedMapInfo();
            var gridNode = Child(root, "grid");
            var lines = new List<string>();
            if (gridNode is YamlScalarNode scalar) { lines.AddRange((scalar.Value ?? string.Empty).Replace("\r\n", "\n").Split('\n')); }
            else if (gridNode is YamlSequenceNode seq) { foreach (var c in seq.Children.OfType<YamlScalarNode>()) { lines.Add(c.Value ?? string.Empty); } }
            lines = lines.Select(l => l.TrimEnd()).ToList();
            while (lines.Count > 0 && lines[0].Length == 0) { lines.RemoveAt(0); }
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) { lines.RemoveAt(lines.Count - 1); }
            info.Rows = lines;

            var walkable = new Dictionary<string, bool>(StringComparer.Ordinal);
            if (Child(root, "templates") is YamlMappingNode templates)
            {
                foreach (var pair in templates.Children)
                {
                    string name = (pair.Key as YamlScalarNode)?.Value;
                    if (name == null) { continue; }
                    string w = ((pair.Value as YamlMappingNode) == null ? null : Child((YamlMappingNode)pair.Value, "walkable") as YamlScalarNode)?.Value;
                    walkable[name] = !string.Equals(w, "false", StringComparison.OrdinalIgnoreCase);
                }
            }
            var byGlyph = new Dictionary<char, bool>();
            if (Child(root, "legend") is YamlMappingNode legend)
            {
                foreach (var pair in legend.Children)
                {
                    string glyph = (pair.Key as YamlScalarNode)?.Value;
                    if (string.IsNullOrEmpty(glyph) || glyph.Length != 1) { continue; }
                    string template;
                    string color = string.Empty;
                    if (pair.Value is YamlScalarNode s) { template = s.Value; }
                    else if (pair.Value is YamlMappingNode m)
                    {
                        template = (Child(m, "template") as YamlScalarNode)?.Value;
                        string c = (Child(m, "color") as YamlScalarNode)?.Value;
                        if (c != null && ColorPattern.IsMatch(c)) { color = c.ToUpperInvariant(); }
                    }
                    else { continue; }
                    if (string.IsNullOrEmpty(template)) { continue; }
                    info.Legend.Add(new SeedMapLegendInfo { Glyph = glyph, Terrain = template, Color = color });
                    byGlyph[glyph[0]] = !walkable.TryGetValue(template, out var w) || w;
                }
            }
            foreach (string row in info.Rows)
            {
                foreach (char ch in row) { if (ch != ' ' && byGlyph.TryGetValue(ch, out var isWalkable) && isWalkable) { info.RoomCount++; } }
            }
            return info;
        }

        private static YamlNode Child(YamlMappingNode m, string key)
        {
            return m != null && m.Children.TryGetValue(new YamlScalarNode(key), out var n) ? n : null;
        }
    }
}
