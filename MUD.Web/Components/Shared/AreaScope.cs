using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Shared;

// The area an area-scoped list page (items, NPC templates, terrain types, seed maps) is limited to, resolved against the area records.
// A missing or unknown area is not an error page: the page answers 200 with an "Unknown area" notice and a link to the areas hub.
public sealed record AreaScope(string? Requested, AreaRecord? Area)
{
    public const string UnknownText = "Unknown area";

    public bool Requested_ => !string.IsNullOrWhiteSpace(Requested);
    public bool IsKnown => Area != null;
    public string Name => Area == null ? Requested ?? string.Empty : string.IsNullOrWhiteSpace(Area.Name) ? Area.Id : Area.Name;

    public static AreaScope Resolve(IEnumerable<AreaRecord> areas, string? requested)
    {
        var id = string.IsNullOrWhiteSpace(requested) ? null : requested.Trim();
        return new AreaScope(id, id == null ? null : areas.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal)));
    }
}
