# Item kinds (weapon, armor, clothing, shield)

Card t_1a0579a8 (card 1 of 3: this spec; no code). Status: **specified, not built.**

Owner direction 2026-12-13: "I don't think we have separate weapon, armor, clothing classes in the core code do we? All items are just items and
there are flags for wearable or whatever? Seems like we are getting into some pretty specific stuff and it would make sense to have dedicated
classes." Then: "Dedicated item classes. Will answer more later."

Wording marked **(concierge)** is the concierge's recommendation or this card's reading, not the owner's. The owner has not answered the open
point in section 10 (point 1); everything is written so that the answer changes little (section 3).

## 1. What exists (facts, hermes 38f4c0f)

- `InventoryItem` (MUD.Core/GameObjects) is the one item class. Its subclasses are `UsableItem` (abstract) with `Food` and `Wand`
  (specs/ITEM_TEMPLATES.md "Usable items"). Food and Wand are told apart by the stored class discriminator `_t` and by the const `KindName`
  (`"food"`, `"wand"`) with the `Kind` property on `UsableItem`; the item template field `usable` holds the same word.
- Weight, hands, wearable, slots, armor, covers and woundBands sit flat on `InventoryItem` and on `ItemTemplate`, grouped by the `ItemProperties`
  value type. Rules today: slots are cleared on save when the item is not wearable; armor and covers likewise (ITEM_TEMPLATES.md "Item properties").
- The code infers what an item is: `Fight.Resolve` takes the weapon as "the first held item with wound bands" and armor as the worn items whose
  `Covers` contain the body part (it sums `Armor` over them). Nothing says "weapon" or "armor" on the item. A shield does not exist.
- The 16 weapon templates of the default area keep their skill pair in `components.weaponSkills { handling, damage }`, a placeholder that nothing
  reads and that this chain replaces (ITEM_TEMPLATES.md "Weapon templates").

## 2. The kinds

An item is **exactly one kind (concierge; see Open point 1)**. A kind is a class. The plain class is the base.

| Kind | Class | Template `kind` | Fields it owns (besides the common ones) | Not valid on it |
|---|---|---|---|---|
| plain | `InventoryItem` | absent or `none` | none | uses, maxUses, wounds, armor, covers, handling, damage |
| Food | `Food` (`UsableItem`) | `food` | `uses`, `maxUses` | wearable, slots, armor, covers, woundBands, handling, damage |
| Wand | `Wand` (`UsableItem`) | `wand` | `uses`, `maxUses` | same as Food |
| Weapon | `Weapon` (new) | `weapon` | `hands` (1 or 2), `woundBands`, `handling`, `damage` | wearable, slots, armor, covers, uses, maxUses |
| Armor | `Armor` (new) | `armor` | `wearable` (always true), `slots`, `armor`, `covers` | hands, woundBands, handling, damage, uses, maxUses |
| Clothing | `Clothing` (new) | `clothing` | `wearable` (always true), `slots` | hands, armor, covers, woundBands, handling, damage, uses, maxUses |
| Shield | `Shield` (new) | `shield` | `hands` (always 1) | wearable, slots, armor, covers, woundBands, handling, damage, uses, maxUses |

Common to every kind (stay on `InventoryItem`): short, long, handles, adjectives, plurals, components, behaviors, `weight`, `templateId`,
`templateVersion`.

Details:

- **Plain.** The loaf is a Food; a rock or a lamp stays plain. Today a plain item can have `hands` above 0 (a torch). After the migration a
  wearable plain item is Armor or Clothing and one with wound bands is a Weapon (section 6), but a plain item with `hands` above 0 and no wound
  bands is **left plain with its `hands` kept**, so it can still be held. `hands` therefore stays valid on a plain item; the table's "not valid"
  column lists only the fields that have an owning kind. See Open point 6.
- **Weapon.** Held, `hands` 1 or 2 (a Weapon with `hands` 0 is not valid; section 6 says what the migration does). `woundBands` as today
  (specs/WOUNDS.md 7.3: a list of `{ part, from, to, wound }`). `handling` is one of the stored skill keys `small`, `one-handed`, `two-handed`,
  `polearm`; `damage` is one of `piercing`, `slashing`, `cleaving`, `blunt` (specs/SKILLS.md 3.1). They are real fields, stored as the key strings,
  and may be empty (not set) after migration. They are the weapon's two skills; **nothing reads them in combat yet** (section 9). The 16 default
  templates become Weapons with these two fields set from `components.weaponSkills`.
- **Armor.** Wearable, `slots` (wear conflicts as today), `armor` (0 or more; a whole number) and `covers` (the eight body part names). An Armor
  with `armor` 0 and no covers is allowed (it is just a worn item that does nothing): this is not checked **(concierge)**.
- **Clothing.** Wearable with `slots` only. A robe is Clothing. It protects nothing; combat never reads it.
- **Shield.** Held in one hand (`hands` 1), not wearable. **It has no numbers: the owner has not said what a shield does, and none are invented
  here.** The later stance card adds its fields (section 9).
- **Food and Wand.** Unchanged (ITEM_TEMPLATES.md "Usable items"). They still extend `UsableItem`, which still extends `InventoryItem`.

**What "not valid" means.** It follows the rule that already exists for slots, armor and covers: a field the kind does not own is **cleared on
save** (not stored, not copied by `ToItem`, not an error), and ignored on read. The property setters are unchanged; the kind decides at save time
which fields are written. The admin API and the website do not refuse a field a kind does not own; they do not send it (section 8). **(concierge)**
This is the existing pattern, not a new safeguard.

## 3. Where a kind is tested: one spot per question

The owner may change the exclusive-kind answer later, so every place that asks "what is this item" asks the item, in one place each.

- Each kind class has `public const string KindName` (as `Food.KindName` and `Wand.KindName` today): `Weapon.KindName = "weapon"`,
  `Armor.KindName = "armor"`, `Clothing.KindName = "clothing"`, `Shield.KindName = "shield"`. The base `InventoryItem` has a virtual
  `Kind` returning `"none"` (this lifts `UsableItem.Kind` up to the base; `UsableItem` keeps overriding it). The word in the template field and
  in `Kind` is the one word.
- The stored class discriminator is also named in one place: the item type that creates an item of a kind from its word (today
  `UsableItem.Create(kind)` for Food and Wand). It moves to the base `InventoryItem` as the one factory from a kind word to a new item (and
  the one list of kind words, today `UsableItem.Kinds`), so the importer, `ToItem`, the admin API and the migration all ask it, not each their own `if`.
- Combat asks `item.Kind == Weapon.KindName` / `Armor.KindName` (or `item is Weapon`); nothing else in the game tests for `WoundBands.Count > 0`,
  `Wearable` or `Covers` to guess a kind after this chain. If the owner later lets any held item carry wound bands (Open point 1), the change is the
  one place Fight asks for the weapon, plus where `woundBands` is owned (it moves up to the base).

## 4. Stored shape

Flat fields stay flat. The class discriminator `_t` names the kind, exactly as Food and Wand do today (the array form the driver writes:
`["Entity", "GameObject", "InventoryItem", ..., "<Class>"]`). A plain item has no `_t` kind entry and stores as before.

```
// a sabre (weapon, one-handed, slashing)
{ _id: "...", shortDescription: "a sabre", weight: 400, hands: 1,
  handling: "one-handed", damage: "slashing",
  woundBands: [ { part: "any", from: 30, to: 50, wound: "scratch" }, { part: "any", from: 51, to: 70, wound: "gash" } ],
  _t: ["Entity", "GameObject", "InventoryItem", "Weapon"] }

// a breastplate (armor)
{ _id: "...", shortDescription: "a breastplate", weight: 2400, wearable: true, slots: ["torso armor"],
  armor: 20, covers: ["torso"],
  _t: ["Entity", "GameObject", "InventoryItem", "Armor"] }

// a robe (clothing: no armor, no covers)
{ _id: "...", shortDescription: "a robe", weight: 300, wearable: true, slots: ["torso"],
  _t: ["Entity", "GameObject", "InventoryItem", "Clothing"] }

// a round shield (shield: held in one hand, no numbers)
{ _id: "...", shortDescription: "a round shield", weight: 900, hands: 1,
  _t: ["Entity", "GameObject", "InventoryItem", "Shield"] }

// a loaf (unchanged)
{ _id: "...", shortDescription: "a loaf", uses: 3, maxUses: 3,
  _t: ["Entity", "GameObject", "InventoryItem", "UsableItem", "Food"] }
```

- `handling` and `damage` are stored only for a Weapon and only when not empty. A Weapon stores `hands` like any item that has it (never 0).
- `wearable` is stored for an Armor and a Clothing (always `true`, so it is simply written, not left to a default). `hands` for a Shield is
  stored as 1.
- A document with a class discriminator unknown to the running build (a future kind read by an older build) is not a case this spec handles.
- An older build reading a new document ignores the new discriminator names only if the driver is told; **the previous build cannot read a stored
  Weapon, Armor, Clothing or Shield.** That is the same position as when Food and Wand became stored types; the migration runs once at start-up
  (section 6) and a rollback is not supported **(concierge)**.

## 5. The template field `kind`

`ItemTemplate` replaces the field `usable` with the general field **`kind`**: `food`, `wand`, `weapon`, `armor`, `clothing`, `shield`, or absent /
`none` for a plain item. Stored as the string field `kind`, omitted for a plain template. Fields owned by the kind (section 2) are read, stored and
copied; the others are cleared on save. `uses` and `maxUses` stay template fields (read only for `food` and `wand`); `handling` and `damage` are new
template fields (read only for `weapon`). `ToItem()`, `clone` and a search reward copied from a template make an item of the kind.

**How an old stored `usable` becomes `kind`.** A stored item template with a `usable` field has the field renamed: `kind` takes the same word
(`food` or `wand`, which are already in the new list), and `usable` is removed. Nothing else about `uses` and `maxUses` changes. A template with both
`kind` and `usable` (not expected) keeps `kind` and drops `usable`. Reading: the template class reads `kind` only; the rename is done by the
migration in section 6 and not by a read-time fallback **(concierge)**, so the migration must run before the world starts, as `UsableItemMigration`
does.

Stored items keep their discriminator; they have no `usable` field, so nothing renames there.

## 6. The one-time migration

`ItemKindMigration` (MUD.Core/Repositories), run at start-up by MUD.Main right after `UsableItemMigration`, the same way as the earlier ones: it
reads and writes stored documents only, logs through the same log action, a failure is logged and the next start tries again, a write is stamped with
the migration's name. **Idempotent** (a converted document is a kind that has nothing left to decide) and **to be deleted, with its call, by a later
card once it has run on the live database**, like `ThievesGuildHideMigration` and `UsableItemMigration`.

**What it visits** (the same as `UsableItemMigration`): players' carried, held and worn items (`Inventory`, `HeldItems[].Item`, `WornItems`); rooms'
floor items (`Items`) and search rewards (`search.entries[].reward`); every item template.

**Rules, applied in this order to one item or template.** "Already a kind" means the stored item has a `_t` kind entry (`Food`, `Wand`, or a kind
from this card) or the template has `kind`.

1. The template's `usable` is renamed to `kind` (section 5). Nothing else is decided for it.
2. An item that already is **Food or Wand** stays. If it also has wound bands, armor, covers, or is wearable, it stays Food or Wand and is listed in
   the log (Open point 4); the fields it does not own are then cleared by the next save.
3. An item or template with **`woundBands`** becomes a **Weapon**: `handling` and `damage` are read from `components.weaponSkills.handling` and
   `.damage` when those are strings of the skill keys in section 2; the `weaponSkills` component is then removed (and the `components` object, when
   empty). Without it, `handling` and `damage` are left empty and the item or template is **listed in the log** with its id (and, for a stored
   item, where it was found). A key that is not one of the valid words is treated as missing.
4. An item or template that is **wearable** with `armor` above 0 or with `covers` becomes **Armor**.
5. Any other **wearable** becomes **Clothing**.
6. Everything else stays **plain**. (A plain item with `hands` is left alone; there is no shield to infer, see Open point 6.)

- **An item that fits two kinds** is a wearable that also has wound bands. It is **listed in the log** and gets the **kind of its wound bands**
  (Weapon), per rule 3 taking precedence over 4 and 5. This is the concierge's reading. Its `wearable`, `slots`, `armor` and `covers` are then not
  owned by Weapon and are cleared by the next save; the log line says what they were so nothing is lost silently.
- A Weapon with `hands` 0 (wound bands on an item that cannot be held) becomes a Weapon with `hands` as stored and is **listed in the log**; it
  cannot be held until a creator fixes it. The migration invents no hands **(concierge)**.
- The 16 default weapon templates are Weapons with both fields set after the run; the log lists none of them.
- The migration changes the class discriminator (`_t`) and the template `kind` and the two new weapon fields, and removes `usable` and the
  `weaponSkills` component. It does not change `version` of a template (as `UsableItemMigration`).
- **Log:** one line per item or template that is listed, and a summary line: how many stored items and templates became each kind.

**Order at start-up.** `ThievesGuildHideMigration`, `UsableItemMigration`, then `ItemKindMigration`. The weapon template seeder
(`WeaponTemplateSeeder`, which runs when the default area is prepared, after the migrations) seeds the 16 templates with `kind: weapon`, `handling`
and `damage` set and no `weaponSkills` component; a template seeded earlier is migrated, not re-seeded (the seed-once rule is unchanged).
This changes `weapon-templates.json` (card 2).

## 7. How `Fight.Resolve` reads the kinds

specs/WOUNDS.md section 6 is unchanged apart from two lookups:

- **The weapon** is the first held item that **is a Weapon** (the attacker's `HeldItems` in order, `Kind == Weapon.KindName`), then its bands as
  today. A held item that is not a Weapon (a Shield, a plain torch) is skipped. No Weapon held: no wound, as today.
- **Armor** is the defender's worn items that **are Armor** whose `Covers` contain the body part; their `Armor` is summed as today. **Clothing and
  plain items never count**, whatever fields they hold.
- Nothing about the roll, miss threshold, deflection message or wound text changes. The skills `handling` and `damage` are not read (section 9).

## 8. Everywhere else a kind appears (prose)

- **Area file (YAML).** The key set of a search reward in a room file (`weight`, `hands`, `wearable`, `slots`, and `template:`) is unchanged. There
  is **no `kind` key** in the file form, as `usable` had none **(concierge)**: a reward gets its kind from the template it names (`template:` copies
  `kind` and the fields of the kind), and an inline reward is plain. The importer copies the template's kind with the rest; a template of an
  unknown `kind` is a phase 1 validation error naming the id. The exporter writes the same keys as before; a reward that was copied from a template
  exports inline as it does today and carries the provenance (`x-gen`), so re-importing the exported file keeps the template reference, and an
  inline reward whose item is a Weapon, Armor, Clothing or Shield exports its `weight`, `hands`, `wearable` and `slots` and **loses its kind and
  the kind's other fields** (as it loses armor, covers, bands and uses today). `ItemDefinition.Usable` becomes `ItemDefinition.Kind` (a word, the
  same copy from the template); `Uses`, `MaxUses` are unchanged; `Handling` and `Damage` are added beside them. This is the importer's carry only
  and is not a file key. (Whether the file form should get a `kind` key is Open point 5.)
- **Admin API.** `ItemTemplateRecord` replaces `usable` (string = 15) by `kind` (string = 15, the same number: the same field, now with the
  six words and empty for plain), and adds `handling` (string) and `damage` (string) with the next free field numbers; additive and wire compatible, as
  the earlier fields were (specs/ADMIN_API.md "Item templates"). `INVALID` with `FieldError` field `Kind` for a word that is not in the list (replacing
  field `Usable`), and `Handling` / `Damage` for a word that is not a skill key of the list in section 2; a Weapon with `hands` other than 1 or 2 is
  `INVALID` on `Hands`. A field the kind does not own is **not** an error and is not stored (section 2). Audit: the field `usable` becomes `kind`
  and `handling` and `damage` are added. A client that sends the old `usable` number sees it read as `kind` (same wire field).
- **Website (card 3 of 3).** The item template edit page's "Usable item" section becomes a general **Kind** section (a native select: Plain item,
  Food, Wand, Weapon, Armor, Clothing, Shield) after Equipment, and shows only the fields of the chosen kind: uses and maximum uses for Food and
  Wand; for a Weapon the hands select (1 or 2), handling and damage selects (from the skill keys, with display names) and the Weapon wounds
  section; for an Armor the Armor section (armor value, covers) with the slots; for a Clothing the slots; a Shield only the hands note. The
  Equipment section keeps weight and, for kinds that own them, hands and slots. The list gets the kind in the muted line. The presenter applies
  the rules before sending, as it does today, and core's field errors are shown next to the section. Page rules follow specs/WEB_BLAZOR.md
  "Website UI guidelines".

## 9. Deferred (not built here)

- **The shield's numbers and the stance command** (owner's next step): what a shield does, any stance, and the fields the stance card adds to
  `Shield`. Not decided, not built, none invented here.
- **Skills used in combat**: `handling` and `damage` are stored but nothing reads them; the attack roll, `Fight` and `Blow` are untouched
  (specs/SKILLS.md section 8).
- Equipment commands (wield, wear, remove) keep reading `hands`, `wearable` and `slots` as they do today; making them ask the kind is not part of
  this chain unless card 2 finds it necessary.
- A rename or removal of the flat `ItemProperties` value type: it stays; the kinds sit on top.

## 10. Open points

1. **Exclusive kind, or wound bands on any held item?** (the owner has not answered; this spec takes the first). EXCLUSIVE (written here): one
   class per item, so an item cannot be both a Weapon and a Wand, or a Weapon and a shield that can bash. ALTERNATIVE: wound bands are allowed on
   any held item and `Weapon` is only a convenience for the common case; Fight would then ask "first held item with bands". Section 3 keeps the
   tests in one place so the switch is small, and migration rule 2 (Food and Wand with bands) and the wearable-with-bands case change with it.
2. **Fields a kind does not own** are cleared on save, as slots on a non-wearable item are today, rather than refused. If the owner wants a
   refusal (an error on the admin API and the website), the section 2 sentence changes.
3. **A Weapon with `hands` 0, and an Armor with no covers and armor 0**, are allowed and listed or ignored, not refused.
4. **Food or Wand carrying wound bands, wearable or armor** stays Food or Wand and loses the fields on the next save (migration rule 2). The
   live data may contain none; the log shows.
5. **A `kind` key in the area file reward** is not added; kinds reach a reward through templates. If inline rewards should be weapons or
   armor, a `kind` key and the kind's keys would be added to the file form (and the exporter).
6. **Plain items that are held or worn** (a torch with `hands` 1 and no bands; any plain wearable is Clothing by rule 5, so only held ones are
   left): they stay plain and keep `hands`. Whether `hands` should be owned by Weapon and Shield only (so a torch must be a Weapon or become a
   new kind) is not decided; there is no Shield inferred from the data.
7. **No read-time fallback** for an unmigrated `usable` field or an item that has no kind but has bands (section 5): the migration must run first.
   An old build cannot read the new documents.

## 11. What I could not decide

- Whether `hands` and `wearable` stay valid on a plain item (Open point 6), since removing them would break plain held items such as a torch.
- Whether a stored Weapon with `hands` 0 should get hands 1 (section 6) or be left as is; the card gave no rule, so it is left and listed.
- Whether the discriminator of a plain item (no `_t` kind) needs a name; kept as today (none).
- The next free field numbers for `handling` and `damage` on `ItemTemplateRecord` (the card that builds it reads `proto/` and takes the next free).
