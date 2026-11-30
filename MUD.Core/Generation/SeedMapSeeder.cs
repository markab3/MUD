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
    public sealed class SeedMapSeedResult
    {
        public int Inserted, Existing, Invalid, AreasCreated;
    }

    // Startup step next to the library seeding: every <contentDirectory>/maps/*.map.yaml with no seed_map record of that name is inserted (source
    // "file"). An existing record is NEVER overwritten (web edits win, the same rule as the area records); an invalid file is skipped and logged.
    // The area of the file's generator block is created when it has no record. Idempotent.
    public static class SeedMapSeeder
    {
        public static SeedMapSeedResult Run(ISeedMapRepository store, IAreaRepository areas, IMapSource files, Action<string> log, string by = "startup")
        {
            log = log ?? (_ => { });
            var result = new SeedMapSeedResult();
            if (store == null || areas == null || files == null) { return result; }
            foreach (string name in files.Names())
            {
                if (store.Get(name) != null) { result.Existing++; continue; }
                string problem = SeedMap.CheckName(name);
                string text = problem == null ? files.ReadText(name) : null;
                MapAreaInfo info = null;
                if (problem == null && text == null) { problem = "the file could not be read"; }
                else if (problem == null && SeedMap.IsTooLarge(text)) { problem = "the file is larger than " + (SeedMap.MaxYamlBytes / 1024) + " KB"; }
                else if (problem == null)
                {
                    info = MapAreaReader.Read(text);
                    if (info == null) { problem = "it has no valid generator block (generator.prefix)"; }
                }
                if (problem != null)
                {
                    result.Invalid++;
                    log("Seed maps: map file '" + name + "' skipped: " + problem + ".");
                    continue;
                }
                if (areas.Insert(new Area { Id = info.Prefix, Name = info.Name, Description = info.Description }, by))
                {
                    result.AreasCreated++;
                    log("Seed maps: area '" + info.Prefix + "' created from the map file '" + name + "'.");
                }
                if (store.Insert(new SeedMap { Id = name, Area = info.Prefix, Yaml = text, Version = 1, Source = SeedMap.SourceFile }, by))
                {
                    result.Inserted++;
                    log("Seed maps: '" + name + "' seeded from its file (area '" + info.Prefix + "').");
                }
                else { result.Existing++; }
            }
            return result;
        }
    }
}
