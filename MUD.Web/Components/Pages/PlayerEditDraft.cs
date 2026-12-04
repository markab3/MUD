using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

// The editable fields of the player form kept in the browser while editing (WEB_BLAZOR.md 6.4). No secret is in here: the player edit form has none.
public sealed class PlayerEditDraft
{
    public string? Short { get; set; }
    public string? Long { get; set; }
    public string? Race { get; set; }
    public string? Gender { get; set; }
    public string? Class { get; set; }
    public string? Guild { get; set; }
    public string? KnownCommands { get; set; }
    public bool Retired { get; set; }
    public AccountRole Role { get; set; }

    public bool SameAs(PlayerEditDraft other) =>
        System.Text.Json.JsonSerializer.Serialize(this) == System.Text.Json.JsonSerializer.Serialize(other);

    public static PlayerEditDraft From(PlayerEditPresenter p) => new()
    {
        Short = p.Short, Long = p.Long, Race = p.Race, Gender = p.Gender, Class = p.Class, Guild = p.Guild, KnownCommands = p.KnownCommands,
        Retired = p.Retired, Role = p.Role,
    };
}
