using System.Text;
using Microsoft.AspNetCore.Authorization;

namespace MUD.Web.Services;

// GET /creator/seed-maps/download?name=<id>: the seed map's YAML as <id>.map.yaml (Blazor Server cannot set Content-Disposition from a component).
// Read-only, so no antiforgery. Anonymous -> challenge (login redirect); a signed-in player -> 403; never cacheable. The file name is the id
// of the map core returned, never the query text. An unknown map is 404; core unreachable is 503; core refusing the session is 403.
public static class SeedMapDownloadEndpoint
{
    public const string ContentType = "text/yaml; charset=utf-8";

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet(WebRoutes.SeedMapDownload, HandleAsync);
    }

    public static async Task<IResult> HandleAsync(HttpContext http, ISeedMapClient seedMaps, IAuthorizationService authorization, string? name)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";

        if (http.User.Identity?.IsAuthenticated != true) { return Results.Challenge(authenticationSchemes: new[] { SessionAuthentication.Scheme }); }
        var allowed = await authorization.AuthorizeAsync(http.User, WebPolicies.CreatorOrAdmin);
        if (!allowed.Succeeded) { return Results.StatusCode(StatusCodes.Status403Forbidden); }

        var token = SessionAuthentication.TokenFrom(http.Request);
        if (token.Length == 0) { token = http.User.FindFirst(SessionAuthentication.TokenClaim)?.Value ?? string.Empty; }

        MUD.Contracts.GetSeedMapReply? reply;
        try { reply = await seedMaps.GetSeedMapAsync(token, name ?? string.Empty, http.RequestAborted); }
        catch (CoreUnavailableException) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
        catch (CoreRefusedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }

        if (reply == null || !reply.Found || reply.SeedMap == null) { return Results.NotFound(); }
        return Results.File(new UTF8Encoding(false).GetBytes(reply.SeedMap.Yaml), ContentType, reply.SeedMap.Name + ".map.yaml");
    }
}
