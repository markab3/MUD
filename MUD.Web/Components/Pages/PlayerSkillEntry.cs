using MUD.Core.Skills;

namespace MUD.Web.Components.Pages;

// A skill the player has, as the form holds it: the skill and the level as typed (core judges the text). A skill that has no entry in the
// form is one the player does not have; adding it makes an entry at level 0.
public sealed class PlayerSkillEntry
{
    public string Key { get; set; } = string.Empty;
    public string Level { get; set; } = "0";

    // The band word for the level as typed; nothing while the text is not a level yet.
    public string BandWord => int.TryParse(Level?.Trim(), out var level) && level >= 0 ? SkillBand.ForLevel(level).Name : string.Empty;

    public bool IsNonZero => Level?.Trim() != "0";
}
