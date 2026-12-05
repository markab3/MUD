using System.Text.RegularExpressions;
using MUD.Contracts;

namespace MUD.Web.Components.Pages;

public sealed record SeedMapCell(char Glyph, string? Color);

// The grid of a seed map as the painter shows and edits it. The rows and the legend are what core's own reading of the text returned
// (ValidateSeedMap's Preview and Legend: the rows trimmed the way the generator trims them), so the painter never parses the YAML itself.
// Painting changes the rows; WriteInto puts them back into the text as the `grid:` block. Colours come from GridRun, the same as the Check preview.
public sealed class SeedMapGrid
{
    // A space in the grid is "no room here"; it is the eraser of the palette.
    public const string EmptyGlyph = " ";

    private static readonly Regex GridLine = new("^grid\\s*:", RegexOptions.Compiled);

    private readonly List<string> _rows;

    public SeedMapGrid(string preview, IEnumerable<SeedMapLegendEntry> legend)
    {
        _rows = string.IsNullOrEmpty(preview) ? new List<string>() : preview.Split('\n').ToList();
        Legend = legend.ToList();
        // Only a single-character glyph can be painted into a cell.
        Palette = Legend.Where(l => l.Glyph.Length == 1 && l.Glyph != EmptyGlyph).ToList();
    }

    public IReadOnlyList<SeedMapLegendEntry> Legend { get; }
    public IReadOnlyList<SeedMapLegendEntry> Palette { get; }
    public int Height => _rows.Count;
    public int Width => _rows.Count == 0 ? 0 : _rows.Max(r => r.Length);

    public IEnumerable<SeedMapCell> CellsOf(int row)
    {
        foreach (var run in GridRun.Of(_rows[row].PadRight(Width), Legend))
        {
            foreach (var glyph in run.Text) { yield return new SeedMapCell(glyph, run.Color); }
        }
    }

    // False when the cell is outside the grid.
    public bool Paint(char glyph, int row, int col)
    {
        if (row < 0 || row >= _rows.Count || col < 0 || col >= Width) { return false; }
        _rows[row] = _rows[row].PadRight(col + 1).Remove(col, 1).Insert(col, glyph.ToString());
        return true;
    }

    // The text with its `grid:` block replaced by the rows (one double-quoted list item per row, rows trimmed on the right like the generator does).
    // The block is the `grid:` line at the left edge and the indented or dash lines after it; comments and blank lines after the last of those stay.
    // Null when the text has no `grid:` line.
    public string? WriteInto(string yaml)
    {
        var lines = yaml.Split('\n').ToList();
        var first = lines.FindIndex(l => GridLine.IsMatch(l));
        if (first < 0) { return null; }
        var last = first;
        for (var i = first + 1; i < lines.Count; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#') { continue; }
            if (line[0] == ' ' || line[0] == '\t' || line[0] == '-') { last = i; continue; }
            break;
        }
        var cr = yaml.Contains("\r\n") ? "\r" : string.Empty;
        var block = new List<string> { "grid:" + cr };
        block.AddRange(_rows.Select(r => "  - \"" + r.TrimEnd().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" + cr));
        lines.RemoveRange(first, last - first + 1);
        lines.InsertRange(first, block);
        return string.Join("\n", lines);
    }
}
