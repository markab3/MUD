using Microsoft.AspNetCore.WebUtilities;
using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Pages;

public sealed record NavItem(string Label, string Href, bool ExactMatch = false);

// Id names the heading element (mud-nav-<Id>) that the section's list is labelled by.
// The Areas section (IsAreas) has no fixed items: its heading is a link (HeadingHref), it has a plus button (Action) at the right of the
// heading row, and the shell lists one collapsible entry per area under it (NavMenu.AreaEntries).
public sealed record NavSection(string Id, string Heading, IReadOnlyList<NavItem> Items, string? HeadingHref = null, NavItem? Action = null, bool IsAreas = false);

// One link under an area. MatchPaths: the page paths on which the link is the current page.
public sealed record AreaNavLink(string Label, string Href, IReadOnlyList<string> MatchPaths);

// One collapsible entry of the Areas section: the label (name; the id is shown muted beside it when it differs) and the four links.
public sealed record AreaNavEntry(string Id, string Name, bool ShowId, IReadOnlyList<AreaNavLink> Links);

// The pull-out menu: which links it holds and whether it is open (WEB_BLAZOR.md 5.2). Free of the renderer so the rules are testable.
// Log out is not an item: it is a POST form with an antiforgery token, rendered by the shell after the links.
public sealed class NavMenu
{
    // Four sections in this order: Player (every signed-in user), Creator (CreatorOrAdmin), Areas (CreatorOrAdmin), Admin (admins only).
    // A section with no visible items is left out (the Areas section is kept: its heading row and plus always show), so the menu never shows an empty heading.
    // The Players link is under Admin only, and the player pages are authorised for AdminOnly.
    public static IReadOnlyList<NavSection> SectionsFor(bool creatorOrAdmin, bool admin)
    {
        var sections = new List<NavSection>
        {
            new("player", "Player", new[]
            {
                new NavItem("Character", WebRoutes.Character),
                new NavItem("Change password", WebRoutes.Password),
            }),
        };
        if (creatorOrAdmin)
        {
            sections.Add(new("creator", "Creator", new[]
            {
                new NavItem("World", WebRoutes.World),
                new NavItem("Behaviors", WebRoutes.Behaviors),
                new NavItem("Modules", WebRoutes.Modules),
                new NavItem("Create room", WebRoutes.Creator, ExactMatch: true),
            }));
            sections.Add(new("areas", "Areas", Array.Empty<NavItem>(), HeadingHref: WebRoutes.Areas, Action: new NavItem("New area", WebRoutes.AreaNew), IsAreas: true));
        }
        if (admin)
        {
            sections.Add(new("admin", "Admin", new[] { new NavItem("Players", WebRoutes.Players), new NavItem("Update", WebRoutes.Update) }));
        }
        return Sorted(sections);
    }

    // Drops empty sections and orders each section's items by visible label (case-insensitive ordinal), so a link added later lands in order
    // by itself. The sections keep their order. The Areas section is never dropped.
    public static IReadOnlyList<NavSection> Sorted(IEnumerable<NavSection> sections) =>
        sections.Where(s => s.Items.Count > 0 || s.IsAreas)
            .Select(s => s with { Items = s.Items.OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase).ToList() })
            .ToList();

    // The per-area links, in the owner's fixed order (NOT alphabetical): Item Templates, NPC Templates, Terrain Types, Seed Maps.
    public static IReadOnlyList<AreaNavLink> AreaLinks(string area) => new[]
    {
        new AreaNavLink("Item Templates", WebRoutes.ItemTemplatesFor(area), new[] { WebRoutes.ItemTemplates }),
        new AreaNavLink("NPC Templates", WebRoutes.NpcTemplatesFor(area), new[] { WebRoutes.NpcTemplates }),
        // The terrain page (one terrain type's own sections) belongs to Terrain Types: the list is its parent.
        new AreaNavLink("Terrain Types", WebRoutes.TerrainTypesFor(area), new[] { WebRoutes.TerrainTypes, WebRoutes.Terrain }),
        new AreaNavLink("Seed Maps", WebRoutes.SeedMapsFor(area), new[] { WebRoutes.SeedMaps }),
    };

    // One entry per area, alphabetical by id (case-insensitive ordinal). The name is shown, and the id muted beside it when they differ.
    public static IReadOnlyList<AreaNavEntry> AreaEntries(IEnumerable<AreaRecord> areas) =>
        areas.OrderBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
            .Select(a =>
            {
                var hasName = !string.IsNullOrWhiteSpace(a.Name);
                return new AreaNavEntry(a.Id, hasName ? a.Name : a.Id, hasName && a.Name != a.Id, AreaLinks(a.Id));
            })
            .ToList();

    private static readonly string[] ScopedPaths =
    {
        WebRoutes.ItemTemplates, WebRoutes.NpcTemplates, WebRoutes.Terrain, WebRoutes.TerrainTypes, WebRoutes.SeedMaps,
    };

    // The area the page at this address belongs to (the area-scoped pages carry ?area=; the edit-area page ?id=), or null, and the
    // lower-cased path without a trailing slash. Accepts an absolute URI or a path with query.
    public static (string? Area, string Path) Locate(string uriOrPath)
    {
        var text = uriOrPath;
        var hashAt = text.IndexOf('#');
        if (hashAt >= 0) { text = text.Substring(0, hashAt); }
        var q = text.IndexOf('?');
        var query = q >= 0 ? text.Substring(q) : string.Empty;
        var path = q >= 0 ? text.Substring(0, q) : text;
        var scheme = path.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            var slash = path.IndexOf('/', scheme + 3);
            path = slash >= 0 ? path.Substring(slash) : "/";
        }
        path = path.TrimEnd('/').ToLowerInvariant();
        if (path.Length == 0) { path = "/"; }
        var values = QueryHelpers.ParseQuery(query);
        string? area = null;
        if (ScopedPaths.Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal)) && values.TryGetValue("area", out var a)) { area = a.ToString(); }
        else if (path == WebRoutes.AreaEditPage && values.TryGetValue("id", out var id)) { area = id.ToString(); }
        return (string.IsNullOrWhiteSpace(area) ? null : area, path);
    }

    public static bool IsCurrent(AreaNavLink link, string path) =>
        link.MatchPaths.Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal));

    public bool IsOpen { get; private set; }

    // True when the state changed (the shell re-renders and moves focus only then).
    public bool Open() { var changed = !IsOpen; IsOpen = true; return changed; }

    public bool Close() { var changed = IsOpen; IsOpen = false; return changed; }

    public void Toggle() => IsOpen = !IsOpen;
}
