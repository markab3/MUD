namespace MUD.Web.Components.Pages;

// One kind of room as the website offers it (specs/ROOM_FILES.md section 4a): the stored word, the label, and whether the kind owns the Shop section of the edit page.
// Core is the judge of the stored word; this is the one list the edit page and the rooms list read. Every row is a concrete room class.
public sealed record RoomKindChoice(string Value, string Label, bool OwnsShop)
{
    // The choices in the order of the select.
    public static readonly IReadOnlyList<RoomKindChoice> All = new[]
    {
        new RoomKindChoice("room", "Plain room", false),
        new RoomKindChoice("shop", "Shop", true),
        new RoomKindChoice("bank", "Bank", false),
    };

    // The choice for a stored word (null or empty = plain room); null for a word that is not a kind.
    public static RoomKindChoice? Of(string? value) => All.FirstOrDefault(k => k.Value == (string.IsNullOrEmpty(value) ? "room" : value));
}
