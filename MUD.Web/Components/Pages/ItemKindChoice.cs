namespace MUD.Web.Components.Pages;

// One kind of item template as the website offers it (specs/ITEM_KINDS.md): the stored word, the label, and which fields of the edit page the kind
// owns. Core is the judge of the stored word; this is the one list the edit page and the list page read. Every row is a concrete class.
public sealed record ItemKindChoice(string Value, string Label, bool OwnsHands, int FixedHands, bool OwnsUses, bool OwnsWeapon, bool OwnsSlots, bool OwnsArmor, bool OwnsCapacity)
{
    // The choices in the order of the select. The empty value is a plain item.
    public static readonly IReadOnlyList<ItemKindChoice> All = new[]
    {
        new ItemKindChoice(string.Empty, "Plain item", false, 0, false, false, false, false, false),
        new ItemKindChoice("food", "Food", false, 0, true, false, false, false, false),
        new ItemKindChoice("wand", "Wand", true, 0, true, false, false, false, false),
        new ItemKindChoice("weapon", "Weapon", true, 0, false, true, false, false, false),
        new ItemKindChoice("shield", "Shield", false, 1, false, false, false, false, false),
        new ItemKindChoice("torch", "Torch", false, 1, false, false, false, false, false),
        new ItemKindChoice("armor", "Armor", false, 0, false, false, true, true, false),
        new ItemKindChoice("clothing", "Clothing", false, 0, false, false, true, false, false),
        new ItemKindChoice("pouch", "Pouch", false, 0, false, false, false, false, true),
        new ItemKindChoice("knapsack", "Knapsack", false, 0, false, false, true, false, true),
        new ItemKindChoice("coins", "Coins", false, 0, false, false, false, false, false),
    };

    // Coins own the count (specs/ITEM_KINDS.md, Coins).
    public bool OwnsCoins => Value == "coins";

    // A shield owns the scaling percent (specs/COMBAT.md R3).
    public bool OwnsShield => Value == "shield";

    // The choice for a stored word (null or empty = plain); null for a word that is not a kind.
    public static ItemKindChoice? Of(string? value) => All.FirstOrDefault(k => k.Value == (value ?? string.Empty));
}
