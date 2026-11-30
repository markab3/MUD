using MUD.Contracts;

namespace MUD.Web.Components.Pages;

// The Check preview of a seed map grid as coloured text: the grid cut into runs of identical characters, each run with the legend colour of its glyph.
// A run has no colour when its glyph has no legend entry, the entry has no colour, the colour is not #RRGGBB (SeedMapListPresenter.SafeColor) or the
// character is a line break. Joining the run texts gives back the grid exactly, so the page text selects and copies as the plain grid.
public sealed record GridRun(string Text, string? Color)
{
    public static IReadOnlyList<GridRun> Of(string grid, IEnumerable<SeedMapLegendEntry> legend)
    {
        var colors = new Dictionary<char, string>();
        foreach (var entry in legend)
        {
            var color = SeedMapListPresenter.SafeColor(entry.Color);
            // The first entry of a glyph decides; only a single-character glyph can colour a grid character.
            if (color != null && entry.Glyph.Length == 1 && entry.Glyph[0] != '\n' && entry.Glyph[0] != '\r') { colors.TryAdd(entry.Glyph[0], color); }
        }
        var runs = new List<GridRun>();
        var start = 0;
        for (var i = 1; i <= grid.Length; i++)
        {
            if (i < grid.Length && grid[i] == grid[start]) { continue; }
            runs.Add(new GridRun(grid.Substring(start, i - start), colors.GetValueOrDefault(grid[start])));
            start = i;
        }
        return runs;
    }
}
