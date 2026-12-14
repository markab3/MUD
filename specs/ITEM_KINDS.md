# Item kinds (holdable, weapon, shield, wand, armor, clothing, food)

Cards t_1a0579a8 (the first spec) and t_5e70c0bb (card 2 of 3: the core types, built). Card 3 is the website. Status: **built in core**
(MUD.Core, the admin API and the area file) and in the website (card t_76ede07d): the admin record's `usable` (15) is removed and the item template pages use `kind`.

Owner direction 2026-12-13: "I don't think we have separate weapon, armor, clothing classes in the core code do we? ... it would make sense to have
dedicated classes." Then: "Dedicated item classes."

**Owner revision 2026-12-14 (supersedes the first version of this spec where they differ):** "It would make sense to have a class for holdable
items of which weapon, shield, and wand are subclasses. Only weapon has wound bands." This answers the old open point 1: wound bands belong to
**Weapon only**; there is no "wound bands on any held item".

Wording marked **(concierge)** or **(card 2)** is a reading of the card, not the owner's.

## 1. The classes

```
InventoryItem            plain item; owns none of the fields below
+-- Holdable             held in the hand: owns hands (1 or 2)
|    +-- Weapon          + woundBands, handling, damage
|    +-- Shield          hands always 1; no other fields
|    +-- Wand            + uses, maxUses (and is IUsable)
+-- Armor                wearable (always), slots, armor, covers
+-- Clothing             wearable (always), slots
+-- Food                 uses, maxUses (IUsable); not held
```

| Kind word | Class | Fields it owns (besides the common ones) |
|---|---|---|
| none (a plain item) | `InventoryItem` | none |
| `holdable` | `Holdable` | `hands` (1 or 2) |
| `weapon` | `Weapon` | `hands` (1 or 2), `woundBands`, `handling`, `damage` |
| `shield` | `Shield` | `hands` (always 1) |
| `wand` | `Wand` | `hands`, `uses`, `maxUses` |
| `armor` | `Armor` | `wearable` (always true), `slots`, `armor`, `covers` |
| `clothing` | `Clothing` | `wearable` (always true), `slots` |
| `food` | `Food` | `uses`, `maxUses` |

Common to every kind (stay on `InventoryItem`): short, long, handles, adjectives, plurals, components, behaviors, `weight`, `templateId`,
`templateVersion`.

- **Holdable** (card 2) is the plain held item: a torch, a lantern. A plain `InventoryItem` no longer owns `hands`.
- **Weapon.** `hands` 1 or 2; `woundBands` as before (specs/WOUNDS.md 7.3); `handling` one of `small`, `one-handed`, `two-handed`, `polearm`; `damage`
  one of `piercing`, `slashing`, `cleaving`, `blunt` (specs/SKILLS.md 3.1). Stored as the key strings, empty = not set. Nothing reads `handling` and
  `damage` in combat yet.
- **Shield.** Held in one hand. **It has no numbers: the owner has not said what a shield does, and none are invented.** The later stance card adds
  its fields.
- **Wand.** Held, usable (uses, maxUses, verbs `zap` and `use`), as in specs/ITEM_TEMPLATES.md "Usable items". It has no wound bands.
- **Armor, Clothing.** Always wearable. Armor has the armor value and covers; Clothing has neither and protects nothing. An Armor with armor 0
  and no covers is allowed.
- **Food.** Unchanged, and not holdable.

**How Wand is both holdable and usable (card 2).** C# has one base class. `Wand : Holdable` and `Food : InventoryItem` both implement the interface
**`IUsable`** (uses, maxUses, verb, `EmptyText`, `SuppliedCommand`, `RunOut`, and `Use`, which spends a use and raises `item.used`). This replaces the
abstract class `UsableItem`, which could not be the base of both. `Use` is written once, on the interface; Living and the commands list ask for
`IUsable`.

**What "not owned" means.** A field a kind does not own is **cleared on save** (not stored, not copied by `ToItem`, not an error), the pattern that
already existed for slots on a non-wearable item. Each class says what it owns (`OwnsHands`, `OwnsWearing`, `OwnsArmor`, `OwnsWoundBands`) and
`Owned(properties)` applies it. A **plain item owns none**: a stored plain item of the old shape still loads (the fields are read into the object)
but is written without them, so it must be migrated first (section 6).

## 2. Where a kind is tested: one spot per question

- Each class has `KindName` (`Holdable.KindName` ... `Food.KindName`; the base has `PlainKindName` = `"none"`). `item.Kind` returns it.
- `InventoryItem.Create(word)` is the one factory from a kind word to a new item and `InventoryItem.Kinds` the one list of words;
  `InventoryItem.KindOfClass(className)` the one map back from a stored class name. The importer, `ToItem`, the admin API and the migration ask these.
- Combat asks `i.Kind == Weapon.KindName` and `i.Kind == Armor.KindName`. Nothing else guesses a kind from `WoundBands.Count`, `Wearable` or `Covers`.

## 3. Stored shape

Flat fields stay flat. The class discriminator `_t` names the class, as Food and Wand did (the array the driver writes, ending in the class):

```
{ shortDescription: "a sabre", weight: 400, hands: 1, handling: "one-handed", damage: "slashing",
  woundBands: [ { part: "any", from: 30, to: 50, wound: "scratch" } ], _t: ["Entity","GameObject","InventoryItem","Holdable","Weapon"] }
{ shortDescription: "a breastplate", wearable: true, slots: ["torso armor"], armor: 20, covers: ["torso"], _t: [..., "InventoryItem","Armor"] }
{ shortDescription: "a robe", wearable: true, slots: ["torso"], _t: [..., "InventoryItem","Clothing"] }
{ shortDescription: "a round shield", hands: 1, _t: [..., "Holdable","Shield"] }
{ shortDescription: "a wand", hands: 1, uses: 3, maxUses: 3, _t: [..., "Holdable","Wand"] }
```

`handling` and `damage` are stored only for a Weapon and when not empty. A previous build cannot read the new classes; the migration runs once at
start-up and a rollback is not supported **(concierge)**. A Food stored before this card (`..., "UsableItem", "Food"`) still loads, since the driver
resolves the class by the last name of the array.

## 4. The template field `kind`

`ItemTemplate` replaces `usable` by **`kind`**: `food`, `wand`, `holdable`, `weapon`, `shield`, `armor`, `clothing`, or absent for a plain template.
`uses`/`maxUses` are read for `food` and `wand`; `handling`/`damage` for `weapon`. The template stores only the fields its kind owns (like an item).
`ToItem()`, `clone` and a search reward copied from a template make an item of the kind.

Rules (`ItemTemplateRules`, `Weapon.Check`), fixed sentences:

- kind: "kind must be empty, food, wand, holdable, weapon, armor, clothing, shield."
- uses: "uses and maximum uses cannot be negative." / "uses cannot be more than the maximum uses."
- weapon: "a weapon is held: hands must be 1 (one-handed) or 2 (two-handed)." / "handling must be empty or one of: small, one-handed, two-handed,
  polearm." / "damage must be empty or one of: piercing, slashing, cleaving, blunt."

A field a kind does not own is **not an error** (an armor value on a clothing template is not stored); it is cleared, as above.

**An old stored `usable` is read** into the transitional member `ItemTemplate.LegacyUsable` and the migration renames it to `kind`. There is **no
other read-time fallback**: the migration must run before the world starts.

## 5. Combat

`Fight.Resolve` (specs/WOUNDS.md section 6) changes only two lookups: the weapon is the attacker's first held item that **is a Weapon**; armor is
the defender's worn items that **are Armor** whose `Covers` contain the part. Clothing, plain items, a Shield and a Holdable never count.

## 6. The one-time migration `ItemKindMigration`

`MUD.Core/Repositories/ItemKindMigration.cs`, run at start-up by MUD.Main right after `UsableItemMigration`; same visits (players' carried, held and
worn items, rooms' floor items and search rewards, every item template), same log action, write stamped `ItemKindMigration`. Idempotent. To be deleted,
with its call, by a later card once it has run on the live database.

Rules, the first that fits wins:

1. A template's `usable` is renamed to `kind`.
2. An item that already is a kind stays. A Food or Wand that also has wound bands, armor, covers or wearable is **listed**; the next save drops them.
3. **Wound bands -> Weapon.** `handling` and `damage` come from `components.weaponSkills` when both are valid keys; then `weaponSkills` is removed.
   Otherwise the missing one is left empty and the item is **listed**; a Weapon whose `hands` is not 1 or 2 is **listed** ("cannot be held until a
   creator fixes it"). Wearable, slots, armor and covers on it are dropped and **listed**.
4. **Wearable with armor above 0 or covers -> Armor.**
5. **Any other wearable -> Clothing.**
6. **A plain item with `hands` above 0 and no wound bands -> Holdable** (keeps its hands), **listed** (owner revision: a plain item no longer owns hands).
7. Everything else stays plain.

Log: one line per listed item or template with where it was found, and one summary line with the counts.

Order at start-up: `ThievesGuildHideMigration`, `UsableItemMigration`, `ItemKindMigration`, and later the weapon template seeder. The seeder's file
`weapon-templates.json` now carries `kind: weapon`, `handling` and `damage` and no `weaponSkills`; the seed-once rule (the document
`weapon_templates`, field `seeded`) is unchanged, so a deleted template is not reseeded and one seeded earlier is migrated.

## 7. Area file and admin API

- **Area file (reward).** New optional keys `kind`, `handling`, `damage` on an inline reward (`kind` one of the words; `handling`/`damage` only for a
  weapon; a weapon needs `hands` 1 or 2). With `template:` the kind and its fields come from the template and the three keys are refused. The exporter
  writes them for a reward whose class is a kind, with the other keys (weight, hands, wearable, slots). Armor value, covers and wound bands still have
  no file key and are lost on an inline round trip; a template reward keeps its provenance (`x-gen`). `ItemDefinition.Usable` became
  `ItemDefinition.Kind`, plus `Handling` and `Damage`.
- **Admin API.** `ItemTemplateRecord.kind` = **23**, `handling` = 21, `damage` = 22 (additive). `usable` (15) was a transitional member and is
  **removed and reserved** (card 3; core no longer reads or fills it). `INVALID` field
  `Kind` (a word that is no kind), `Uses`, `Handling`, `Damage`, `Hands` (a weapon with hands other than 1 or 2). The audit lists `kind`, `handling`,
  `damage`, `uses`, `maxUses` (the field `usable` is gone from it).
- **Website (card 3 of 3, built).** The "Usable item" section became a **Kind** section (a native select: Plain item, Food, Wand, Holdable item, Weapon,
  Shield, Armor, Clothing) that shows only the fields of the chosen kind and sends only those. Changing the kind of a stored template says in a sentence
  what is dropped. The list shows the kind as plain text. Details: specs/WEB_BLAZOR.md "Item template pages".

## 8. Deferred

- The shield's numbers and the stance command (owner's next step). Not decided, none invented.
- `handling` and `damage` are stored but not read in combat (specs/SKILLS.md section 8).
- Equipment commands (wield, wear, remove) still read `hands`, `wearable` and `slots`; they do not ask the kind.
- `ItemProperties` stays as the flat value type; the classes sit on top of it.

## 9. Decisions of card 2

1. `Holdable` is a concrete class with the kind word `holdable`, so a plain held item (a torch) has a home; it is in the list of kind words.
2. The abstract class `UsableItem` is replaced by the interface `IUsable`, because Wand is a Holdable and Food is not (section 1).
3. A plain `InventoryItem` owns no `hands`, `wearable`, `slots`, `armor`, `covers` or `woundBands` (the owner's revision); old documents load and are
   migrated.
4. A held plain item with no bands migrates to Holdable and is listed (rule 6), not left plain.
5. Armor and Clothing are always wearable and Shield always has hands 1: the class fixes the value in `Owned`.
6. A template keeps `handling`, `damage` and `uses` only for the kind that owns them; another kind's value is dropped, not refused.
7. The old template field is read by `LegacyUsable` (never written) so the migration can rename it; no other read-time fallback.
8. The admin record's `usable` is read as `kind` when `kind` is empty; its error fields are now `Kind` and `Uses`, not `Usable`.
9. The area file gets `kind`, `handling` and `damage` keys on an inline reward (the first spec had none), because the card asks for round trip tests
   of per-kind keys.
10. Existing test fixtures that built plain items shaped like weapons, armor or wearables now build a `Weapon`, `Armor`, `Clothing` or `Holdable`.
