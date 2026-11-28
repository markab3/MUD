using MUD.Contracts;

namespace MUD.Web.Services;

public enum AreaNavStatus { NotLoaded, Ok, Empty, Unavailable }

// The areas of the side menu's Areas section, for one circuit (scoped). Loaded through ListAreas (creator or admin), cached, refreshed when the
// drawer opens and the cache is older than StaleAfter, and invalidated (event) by the Areas pages after they create, edit or delete an area.
// Also keeps which area entries are expanded, so the state survives page changes within the circuit (not a reload: no localStorage, the
// DraftStore pattern needs a render-time JS round trip that is not trivial in the shell; skipped on purpose).
// A failure never throws: the status says Unavailable and the menu shows "Areas unavailable".
public sealed class AreaNavService
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(30);

    private readonly IAdminClient _core;
    private readonly Func<DateTime> _now;
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private DateTime _loadedAt = DateTime.MinValue;
    private string _token = string.Empty;

    public AreaNavService(IAdminClient core) : this(core, () => DateTime.UtcNow) { }

    public AreaNavService(IAdminClient core, Func<DateTime> now)
    {
        _core = core;
        _now = now;
    }

    public IReadOnlyList<AreaRecord> Areas { get; private set; } = Array.Empty<AreaRecord>();
    public AreaNavStatus Status { get; private set; } = AreaNavStatus.NotLoaded;
    public int LoadCount { get; private set; }

    // Raised by Invalidate: the shell reloads and re-renders.
    public event Action? Invalidated;

    public bool IsStale => Status == AreaNavStatus.NotLoaded || _now() - _loadedAt > StaleAfter;

    // Loads when never loaded, stale or forced. True when the list was fetched (the caller re-renders).
    public async Task<bool> LoadAsync(string token, bool force = false, CancellationToken cancellation = default)
    {
        if (token.Length > 0) { _token = token; }
        if (!force && !IsStale) { return false; }
        LoadCount++;
        try
        {
            Areas = (await _core.ListAreasAsync(_token, cancellation)).ToList();
            Status = Areas.Count == 0 ? AreaNavStatus.Empty : AreaNavStatus.Ok;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Core down, session refused, anything else: the heading row stays, the list says it is unavailable.
            Areas = Array.Empty<AreaRecord>();
            Status = AreaNavStatus.Unavailable;
        }
        _loadedAt = _now();
        return true;
    }

    // An Areas page created, edited or deleted an area: the next load is forced and the shell is told.
    public void Invalidate()
    {
        _loadedAt = DateTime.MinValue;
        Invalidated?.Invoke();
    }

    public bool IsExpanded(string area) => _expanded.Contains(area);

    // Returns the new state (true = expanded).
    public bool Toggle(string area)
    {
        if (!_expanded.Remove(area)) { _expanded.Add(area); return true; }
        return false;
    }

    public void Expand(string area) => _expanded.Add(area);
}
