namespace MUD.Web.Services;

// The room map moved from /creator/map to /creator/world (the owner calls the live room map "World"). Bookmarks and old Export YAML
// links keep working: both old paths answer 308 (permanent, method kept) to the new path with the query string unchanged.
public static class LegacyRedirects
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet(WebRoutes.LegacyMap, (HttpContext http) => Results.Redirect(WebRoutes.World + http.Request.QueryString, permanent: true, preserveMethod: true));
        app.MapGet(WebRoutes.LegacyMapExport, (HttpContext http) => Results.Redirect(WebRoutes.WorldExport + http.Request.QueryString, permanent: true, preserveMethod: true));
    }
}
