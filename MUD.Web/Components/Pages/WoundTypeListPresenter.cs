using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

// The wound library list (/creator/wound-types): one card per wound type, a live filter over id, name and damage type, a New button and Open. Read-only here;
// the edit page changes and deletes. Free of the renderer.
public sealed class WoundTypeListPresenter
{
    public const string UnavailableError = "The game is not reachable right now. Please try again later.";
    public const string ForbiddenError = "You are not allowed to do that.";
    public const string FailedError = "The wound types could not be loaded. Please try again later.";
    public const string Help = "Wound types are the library of wounds a fight can inflict. Each has effects on health, fatigue and alacrity, lasts a number of heartbeats, "
        + "then heals, and may add another wound each heartbeat while it lasts (a bleed). The four starting types are seeded from the game; an edit made here is kept.";
    public const int MaxFilterLength = 100;

    private readonly IWoundTypeClient _client;
    private readonly string _token;
    private IReadOnlyList<WoundTypeRecord> _types = Array.Empty<WoundTypeRecord>();

    public WoundTypeListPresenter(IWoundTypeClient client, string token)
    {
        _client = client;
        _token = token;
    }

    public string? Error { get; private set; }
    public string? Notice { get; set; }

    // Case-insensitive text matched against the id, the name and the damage type. Empty = no filter.
    public string Filter { get; set; } = string.Empty;
    public bool Filtering => !string.IsNullOrWhiteSpace(Filter);
    public int Total => _types.Count;

    public IReadOnlyList<WoundTypeRecord> Matches => _types.Where(Matching).ToList();
    public int MatchCount => Matches.Count;

    public static string OpenUrl(WoundTypeRecord type) => WebRoutes.WoundTypeEdit(type.Id);

    // "health -100, fatigue -50" (only the effects that are not 0); "no effects" when all three are 0.
    public static string EffectsLine(WoundTypeRecord type)
    {
        var parts = new List<string>();
        if (type.Health != 0) { parts.Add("health " + type.Health); }
        if (type.Fatigue != 0) { parts.Add("fatigue " + type.Fatigue); }
        if (type.Alacrity != 0) { parts.Add("alacrity " + type.Alacrity); }
        return parts.Count == 0 ? "no effects" : string.Join(", ", parts);
    }

    public async Task<bool> LoadAsync(CancellationToken cancellation = default)
    {
        Error = null;
        try
        {
            _types = (await _client.ListWoundTypesAsync(_token, cancellation)).OrderBy(t => t.Id, StringComparer.Ordinal).ToList();
            return true;
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        _types = Array.Empty<WoundTypeRecord>();
        return false;
    }

    private bool Matching(WoundTypeRecord type)
    {
        if (!Filtering) { return true; }
        var needle = Filter.Trim();
        return type.Id.Contains(needle, StringComparison.OrdinalIgnoreCase) || type.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) || type.DamageType.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }
}
