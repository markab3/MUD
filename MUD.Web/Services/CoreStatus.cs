namespace MUD.Web.Services;

// Whether core answered the circuit's last session check (scoped: one per browser circuit). The revalidating authentication state provider sets it
// (WEB_BLAZOR.md 3.1); the shell shows the core-down banner while Unavailable.
public sealed class CoreStatus
{
    public bool Unavailable { get; private set; }

    // Raised when Unavailable changed.
    public event Action? Changed;

    public void Set(bool unavailable)
    {
        if (Unavailable == unavailable) { return; }
        Unavailable = unavailable;
        Changed?.Invoke();
    }
}
