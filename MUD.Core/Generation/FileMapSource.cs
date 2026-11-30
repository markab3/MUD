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
    // <contentDirectory>/maps/*.map.yaml. After a deploy this directory is the release's copy of the repository files: only the seed of the
    // seed_map collection and the fallback of StoreMapSource, never a place the website writes to.
    public sealed class FileMapSource : IMapSource
    {
        public const string Suffix = ".map.yaml";
        private readonly string _contentDirectory;

        public FileMapSource(string contentDirectory) { _contentDirectory = contentDirectory; }

        private string Directory_ { get { return string.IsNullOrWhiteSpace(_contentDirectory) ? null : Path.Combine(_contentDirectory, MapFileService.MapSubdirectory); } }

        public IReadOnlyList<string> Names()
        {
            string dir = Directory_;
            if (dir == null || !Directory.Exists(dir)) { return new List<string>(); }
            try
            {
                return Directory.GetFiles(dir, "*" + Suffix)
                    .Select(p => Path.GetFileName(p)).Select(f => f.Substring(0, f.Length - Suffix.Length))
                    .OrderBy(n => n, StringComparer.Ordinal).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return new List<string>(); }
        }

        public string ReadText(string name)
        {
            string dir = Directory_;
            if (dir == null || string.IsNullOrWhiteSpace(name) || !AreaParser.PrefixPattern.IsMatch(name)) { return null; }
            string path = Path.Combine(dir, name + Suffix);
            try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        public string AreaOf(string name) { return MapAreaReader.Read(ReadText(name))?.Prefix; }
    }

}
