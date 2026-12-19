namespace MUD.Web.Services;

// Every internal link of the Blazor UI is built from here (WEB_BLAZOR.md 2.2). Until the cutover, while the Razor Pages owned the real URLs, the Blazor
// components lived under Prefix; the cutover emptied it (Prefix is now ""). The @page directives are literals (Razor needs that), so a route
// table test pins each one against these constants.
public static class WebRoutes
{
    public const string Prefix = "";

    public const string Home = "/";
    public const string Login = Prefix + "/login";
    public const string Logout = Prefix + "/logout";
    public const string AccessDenied = Prefix + "/access-denied";
    public const string Character = Prefix + "/character";
    public const string Password = Prefix + "/account/password";

    public const string Creator = Prefix + "/creator";
    // The live room map of the game world (the owner calls it "World"). The old /creator/map and /creator/map/export redirect here.
    public const string World = Prefix + "/creator/world";
    public const string WorldExport = World + "/export";
    public const string LegacyMap = Prefix + "/creator/map";
    public const string LegacyMapExport = LegacyMap + "/export";

    // The download endpoint, for the button. The area is a validated prefix, escaped anyway.
    public static string WorldExportFor(string area) => WorldExport + "?area=" + Uri.EscapeDataString(area);

    // Back to the map after a failed export: ?export=<kind> and at most MapExportEndpoint.MaxErrors core error lines (e=, each cut to MaxErrorLength);
    // the page shows fixed text for the kind and lists the lines.
    public static string WorldExportNotice(string? area, string kind, IEnumerable<string>? errors = null)
    {
        var url = World + "?area=" + Uri.EscapeDataString(area ?? string.Empty) + "&export=" + Uri.EscapeDataString(kind);
        var list = (errors ?? Array.Empty<string>()).ToList();
        if (list.Count > 0) { url += "&errors=" + list.Count; }
        foreach (var e in list.Take(MapExportEndpoint.MaxErrors))
        {
            url += "&e=" + Uri.EscapeDataString(e.Length > MapExportEndpoint.MaxErrorLength ? e.Substring(0, MapExportEndpoint.MaxErrorLength) : e);
        }
        return url;
    }

    // gx/gy: the X,Y a level switch started from (the map shows a dashed "No room here" square there if that level has no room at it).
    // center: a room key to centre the map on; created: the page then also says "Created <key>" (after Create room).
    public static string WorldFor(string area, int? z, int? gx = null, int? gy = null, string? center = null, bool created = false) =>
        World + "?area=" + Uri.EscapeDataString(area) + (z.HasValue ? "&z=" + z.Value : string.Empty)
        + (gx.HasValue && gy.HasValue ? "&gx=" + gx.Value + "&gy=" + gy.Value : string.Empty)
        + (string.IsNullOrEmpty(center) ? string.Empty : "&center=" + Uri.EscapeDataString(center))
        + (created ? "&created=1" : string.Empty);

    // Create room, prefilled: area and coordinates only, never an exit. Parts that are null are left out.
    public static string CreatorAt(string? area, int? x, int? y, int? z)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(area)) { parts.Add("area=" + Uri.EscapeDataString(area)); }
        if (x.HasValue) { parts.Add("x=" + x.Value); }
        if (y.HasValue) { parts.Add("y=" + y.Value); }
        if (z.HasValue) { parts.Add("z=" + z.Value); }
        return Creator + (parts.Count == 0 ? string.Empty : "?" + string.Join("&", parts));
    }

    public static string RoomEdit(string key) => Prefix + "/creator/rooms/" + Uri.EscapeDataString(key);

    public const string Players = Prefix + "/creator/players";
    public const string Modules = Prefix + "/creator/modules";
    public const string Behaviors = Prefix + "/creator/behaviors";
    public const string Commands = Prefix + "/creator/commands";
    public const string WoundTypes = Prefix + "/creator/wound-types";
    public const string WoundTypeEditPage = WoundTypes + "/edit";
    // The edit page: no id = a new wound type; otherwise the wound type with that id.
    public static string WoundTypeEdit(string? id = null) =>
        WoundTypeEditPage + (!string.IsNullOrEmpty(id) ? "?id=" + Uri.EscapeDataString(id) : string.Empty);
    // The catalogue entry of one behavior (the room and item template pages link here). The id is built by BehaviorsPresenter.AnchorId.
    public static string BehaviorEntry(string module, string type) => Behaviors + "#" + MUD.Web.Components.Pages.BehaviorsPresenter.AnchorId(module, type);
    public const string Update = Prefix + "/admin/update";
    public const string Usage = Prefix + "/admin/usage";
    public const string StyleGuide = Prefix + "/admin/style-guide";
    public const string Areas = Prefix + "/creator/areas";
    public const string AreaNew = Areas + "/new";
    public const string AreaEditPage = Areas + "/edit";
    public static string AreaEdit(string id) => AreaEditPage + "?id=" + Uri.EscapeDataString(id);

    // The area-scoped list pages of the Areas menu section (area = the prefix; missing/unknown area shows an "Unknown area" notice).
    public const string TerrainTypes = Prefix + "/creator/terrain-types";
    // The terrain page with its "New terrain type" section open (the list's New button).
    public static string TerrainNewTypeFor(string area) => Terrain + "?area=" + Uri.EscapeDataString(area) + "&new=1";
    public static string TerrainTypesFor(string area) => TerrainTypes + "?area=" + Uri.EscapeDataString(area);
    public const string SeedMaps = Prefix + "/creator/seed-maps";
    public const string SeedMapEditPage = SeedMaps + "/edit";
    // The YAML file download of one seed map (the edit page's Download button).
    public const string SeedMapDownload = SeedMaps + "/download";
    public static string SeedMapDownloadFor(string name) => SeedMapDownload + "?name=" + Uri.EscapeDataString(name);
    // The edit page: a name opens that seed map; with no name and an area it starts a new seed map of that area.
    // The area is carried along for an existing map too, so the side menu keeps the area open.
    public static string SeedMapEdit(string? name = null, string? area = null) =>
        SeedMapEditPage + (!string.IsNullOrEmpty(name)
            ? "?name=" + Uri.EscapeDataString(name) + (string.IsNullOrEmpty(area) ? string.Empty : "&area=" + Uri.EscapeDataString(area))
            : !string.IsNullOrEmpty(area) ? "?area=" + Uri.EscapeDataString(area) : string.Empty);
    public static string SeedMapsFor(string area) => SeedMaps + "?area=" + Uri.EscapeDataString(area);
    public static string NpcTemplatesFor(string area) => NpcTemplates + "?area=" + Uri.EscapeDataString(area);
    public const string ItemTemplates = Prefix + "/creator/items";
    public const string ItemTemplateEditPage = ItemTemplates + "/edit";

    public const string NpcTemplates = Prefix + "/creator/npcs";
    public const string NpcTemplateEditPage = NpcTemplates + "/edit";

    // The NPC template edit page: no id = a new template; otherwise the template with that id. With no id and an area, a new template opens with that area chosen.
    public static string NpcTemplateEdit(string? id = null, string? area = null) =>
        NpcTemplateEditPage + (!string.IsNullOrEmpty(id) ? "?id=" + Uri.EscapeDataString(id) : !string.IsNullOrEmpty(area) ? "?area=" + Uri.EscapeDataString(area) : string.Empty);

    // The edit page: no id = a new template; otherwise the template with that id (query string only).
    // With no id and an area, a new template opens with that area chosen.
    public static string ItemTemplateEdit(string? id = null, string? area = null) =>
        ItemTemplateEditPage + (!string.IsNullOrEmpty(id) ? "?id=" + Uri.EscapeDataString(id) : !string.IsNullOrEmpty(area) ? "?area=" + Uri.EscapeDataString(area) : string.Empty);

    public static string PlayerEdit(string nameKey) => Players + "/" + Uri.EscapeDataString(nameKey);

    public const string Terrain = Prefix + "/creator/terrain";
    public const string TerrainEditPage = Terrain + "/edit";

    // kind and id travel in the query string only (an empty id means a new entry). area and terrain pre-fill the form of a NEW entry
    // (the list page's choice); an existing entry's area and terrain come from the stored entry.
    public static string TerrainEdit(string kind, string? id = null, string? area = null, string? terrain = null) =>
        TerrainEditPage + "?kind=" + Uri.EscapeDataString(kind) + (string.IsNullOrEmpty(id) ? string.Empty : "&id=" + Uri.EscapeDataString(id))
        + (string.IsNullOrEmpty(area) ? string.Empty : "&area=" + Uri.EscapeDataString(area))
        + (string.IsNullOrEmpty(terrain) ? string.Empty : "&terrain=" + Uri.EscapeDataString(terrain));

    // The terrain list page for an area (and optionally one terrain type of it).
    public static string TerrainFor(string area, string? terrain = null) =>
        Terrain + "?area=" + Uri.EscapeDataString(area) + (string.IsNullOrEmpty(terrain) ? string.Empty : "&terrain=" + Uri.EscapeDataString(terrain));

    // The item template list limited to one area.
    public static string ItemTemplatesFor(string area) => ItemTemplates + "?area=" + Uri.EscapeDataString(area);
}
