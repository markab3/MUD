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
    // Where map texts come from. Everything that reads a map (genmap, regen and update of generated rooms, the legend colours of the World page,
    // the map-area reader) goes through this, so the website, the commands and regen all see the same text.
    public interface IMapSource
    {
        // Every known map name, ordered (ordinal).
        IReadOnlyList<string> Names();
        // The map text, or null when there is no such map (or the name is not a valid map name).
        string ReadText(string name);
        // The area (generator.prefix) of the map, or null when there is no such map or it has no valid prefix.
        string AreaOf(string name);
    }

}
