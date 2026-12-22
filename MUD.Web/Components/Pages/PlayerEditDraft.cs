using MUD.Core.Skills;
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
    public string? Coins { get; set; }
    public string? KnownCommands { get; set; }
    // The skills the player has (stored, level 0 included), as typed; a skill with no entry is one the player does not have.
    public List<PlayerSkillEntry> Skills { get; set; } = new();
    public bool Retired { get; set; }
    public AccountRole Role { get; set; }

    public bool SameAs(PlayerEditDraft other) =>
        System.Text.Json.JsonSerializer.Serialize(this) == System.Text.Json.JsonSerializer.Serialize(other);

    public static PlayerEditDraft From(PlayerEditPresenter p) => new()
    {
        Short = p.Short, Long = p.Long, Race = p.Race, Gender = p.Gender, Class = p.Class, Guild = p.Guild, Coins = p.Coins, KnownCommands = p.KnownCommands,
        Skills = p.Skills.Select(s => new PlayerSkillEntry { Key = s.Key, Level = s.Level }).ToList(),
        Retired = p.Retired, Role = p.Role,
    };
}
