# Item kinds and item capabilities (interfaces: holdable, wearable, container, usable)

Cards t_1a0579a8 (the first spec), t_5e70c0bb (the core types, built), t_76ede07d (the website, built) and, for this revision, t_5d0d1528 (card 1 of 3:
this spec), t_9e909f59 (card 2 of 3: core) and t_df22b3a7 (card 3 of 3: website). Status: **the item kinds of PRs 223 and 224 are built; this revision
(owner decisions of 2026-12-15) is BUILT IN CORE by card 2 (t_9e909f59; section 15 says what it did and where reality differs from the text below);
the website (card 3, t_df22b3a7) is BUILT: see section 8.** Where this file says "today" it describes the code on `hermes` at commit 4390071, before card 2; where it says
"after" it describes what card 2 built.

Owner direction 2026-12-13: "I don't think we have separate weapon, armor, clothing classes in the core code do we? ... it would make sense to have
dedicated classes." Then: "Dedicated item classes."

Owner revision 2026-12-14: wound bands belong to **Weapon only** (there is no "wound bands on any held item").

**Owner revision 2026-12-15 (supersedes everything below it in this file and in the other specs where they differ).** In the owner's words as the card
gives them: capabilities are interfaces and not base classes; there is no generic holdable item; creators pick a concrete class and never a checklist of
interfaces; containers (a pouch, a knapsack) hold items up to a capacity measured in weight; the weight of a container is its own weight plus what is in
it, worked out when asked and counted once; what is inside a container is not immediately accessible. Section 1 lists the decisions as they were given;
sections 2 to 12 specify them.

Wording marked **(concierge)** is a reading of the card, not the owner's. Wording marked **(chosen)** is a sentence or a rule the concierge had to
choose because the owner gave none; the owner may change it. Everything else is the owner's decision or existing, built behavior.

## 1. The owner's decisions of 2026-12-15 (as given)

1. **Capabilities are interfaces.** `IHoldable` (replaces the `Holdable` base class; the flag `OwnsHands` becomes `this is IHoldable`), `IWearable`
   (`Armor`, `Clothing` and wearable containers; `OwnsWearing` becomes `is IWearable`), `IContainer` (new) and the existing `IUsable`. `Weapon`, `Shield`,
   `Wand` and a new `Torch` implement `IHoldable`. `Wand` also implements `IUsable`; `Food` implements only `IUsable`. `Armor` and `Clothing` implement
   `IWearable`. An interface can declare a property but cannot hold a field, so each implementing class declares the stored property with its own
   `[BsonElement]`; code asks the interface (`item is IHoldable holdable`). The duplication is limited to that one property per capability.
2. **No generic holdable item.** The class `Holdable` is removed. A torch is its own class `Torch : InventoryItem, IHoldable` (kind word `torch`, hands 1,
   no other fields). A tool can be added later.
3. **Creators pick a concrete class.** The item template page keeps ONE dropdown of the basic objects (the Kind select) and it lists every concrete
   class: plain item, food, wand, weapon, shield, torch, armor, clothing, pouch, knapsack, coins. Creators cannot mix interfaces into a new class.
4. **Containers.** `IContainer` (the items inside; a capacity in WEIGHT units like item weight, 0.1 oz). Two concrete classes (names are the
   concierge's choice, the owner may change them): `Pouch : InventoryItem, IContainer` (carried, not wearable) and `Knapsack : InventoryItem,
   IContainer, IWearable` (wearable, takes the slots its template gives it). A shop that is also a room is **built by specs/SHOPS.md** (card t_f4484e07); only
   make sure `Room` could implement `IContainer` later without a change to the interface.
5. **Weight of a container** is its own weight plus the total weight of everything inside it, recursively, worked out when asked, never stored, counted
   once. A 1 lb backpack holding 30 lb weighs 31 lb and that 31 lb counts against the carry limit (`Living.MaxCarriedWeight` 6400).
   `Living.CarriedWeight` and `CanCarryMore` use the total weight of each top-level carried, held and worn item. The stored `weight` stays the item's own
   weight. The total can exceed the short range of one item's weight: int. **Capacity** is a weight limit on the CONTENTS; an item or container that
   would push the contents over it is refused. Capacity 0 means it holds nothing. The template needs a capacity for a container kind.
6. **Contents are not immediately accessible.** Items inside a container are not found by name matching, are not on the person (a wand in a pack
   supplies no `zap`, bread in a pouch is not eaten, armor in a pack is not worn), are not in `ItemsOnPerson`, supply no commands, and cannot be worn,
   wielded, eaten or used: the living takes them out first. New commands `put <item> in <container>` and `get <item> from <container>`; the contents are
   listed when a living looks at the container. A container inside a container is allowed; a container cannot be put inside itself or inside something
   it contains. Open, closed and locked are not built.

## 2. The interfaces and the classes

```
InventoryItem            plain item: weight and the common fields only; implements nothing
+-- Weapon               IHoldable                  + woundBands, polearm, damage
+-- Shield               IHoldable                  hands always 1; no other fields
+-- Wand                 IHoldable, IUsable         + uses, maxUses
+-- Torch                IHoldable                  hands always 1; no other fields   (new; replaces Holdable)
+-- Armor                IWearable                  + armor, covers
+-- Clothing             IWearable                  nothing besides slots
+-- Food                 IUsable                    uses, maxUses; not held, not worn
+-- Pouch                IContainer                 carried; NOT wearable                (new)
+-- Knapsack             IContainer, IWearable      worn in the slots its template gives (new)
```

There is no `Holdable` class and no class between `InventoryItem` and the ten. Every concrete class derives directly from `InventoryItem` (one level).

| Interface | Declares (the property each implementing class stores) | Implemented by | A class that implements it can |
|---|---|---|---|
| `IHoldable` | `Hands` (1 or 2) | `Weapon`, `Shield`, `Wand`, `Torch` | be wielded (held in the hand or hands) |
| `IWearable` | `Wearable` (always true), `Slots` | `Armor`, `Clothing`, `Knapsack` | be worn |
| `IContainer` | `Contents` (the items inside), `Capacity` (weight units) | `Pouch`, `Knapsack` (later possibly `Room`, section 11) | hold other items |
| `IUsable` (exists) | `Uses`, `MaxUses`, verb, `EmptyText`, `SuppliedCommand`, `RunOut`, `Use` | `Food`, `Wand` | be used up, supply a command |

| Concrete class | Kind word | IHoldable | IWearable | IContainer | IUsable | Fields it owns (besides the common ones) |
|---|---|---|---|---|---|---|
| `InventoryItem` | none (plain item) | | | | | none |
| `Food` | `food` | | | | yes | `uses`, `maxUses` |
| `Wand` | `wand` | yes | | | yes | `hands`, `uses`, `maxUses` |
| `Weapon` | `weapon` | yes | | | | `hands` (1 or 2), `woundBands`, `polearm`, `damage` |
| `Shield` | `shield` | yes | | | | `hands` (always 1) |
| `Torch` | `torch` | yes | | | | `hands` (always 1) |
| `Armor` | `armor` | | yes | | | `wearable` (always true), `slots`, `armor`, `covers` |
| `Clothing` | `clothing` | | yes | | | `wearable` (always true), `slots` |
| `Pouch` | `pouch` | | | yes | | `contents`, `capacity` |
| `Knapsack` | `knapsack` | | yes | yes | | `wearable` (always true), `slots`, `contents`, `capacity` |

The list of kind words, in the order of the dropdown (section 8): none (plain item), `food`, `wand`, `weapon`, `shield`, `torch`, `armor`, `clothing`,
`pouch`, `knapsack`, `coins` (section 16). **The word `holdable` is gone.**

Common to every class (stay on `InventoryItem`): short, long, handles, adjectives, plurals, components, behaviors, `weight` (the item's OWN weight),
`templateId`, `templateVersion`.

- **Weapon.** `hands` 1 or 2; `woundBands` (specs/WOUNDS.md 7.3); `polearm` (a boolean, default false, not stored when false; a polearm needs `hands` 2, so a polearm differs from a two-handed weapon, which is `hands` 2 and `polearm` false); `damage`
  one of `piercing`, `slashing`, `cleaving`, `blunt` (specs/SKILLS.md 3.1). The old field `handling` (small, one-handed, two-handed, polearm) is gone (card t_174f45a7; FightingStylesMigration moved it: polearm to `polearm` true and hands 2, two-handed to hands 2, one-handed and small to hands 1). The fighting style is not stored on the weapon: it comes from what the living holds (specs/SKILLS.md 3.7).
- **Weapon (combat resolution, specs/COMBAT.md R5, R8).** Also `missLine` (whole number 0 to 100, default 30, the net roll below which an attack misses) and `penetration` (whole number 0 or more, default 0, subtracted from every armor save chance). Each is stored flat, only for a Weapon, and omitted when it is the default.
- **Shield.** Held in one hand. It has one number, `scaling` (whole percent, 0 or more, default 100, omitted when 100; specs/COMBAT.md R3): the block defence of a living in the `block` stance is its shields skill / 10 x scaling / 100, using the first held Shield. Stored flat, only for a Shield. Shield fatigue is deferred (COMBAT.md R11).
- **Armor.** Its `armor` value is the percent chance to save a blow that would wound, minus the weapon's penetration, floor 0, ceiling 95 (COMBAT.md R4); it never lowers a wound tier.
- **Wand.** Held and usable (verbs `zap`, `use`), unchanged (specs/ITEM_TEMPLATES.md "Usable items"). No wound bands.
- **Torch** (new). Held in one hand. **It has no other fields and does nothing**: no light, no fuel, no lit state (the owner described none).
- **Armor, Clothing.** Always wearable; unchanged. **Food.** Unchanged; not holdable, not wearable.
- **Pouch, Knapsack** (new): section 3 to 7. The names are the concierge's choice; the owner may change them (open point 1).

**How Wand is both holdable and usable.** Unchanged in substance: `IUsable` is an interface (it replaced the abstract class `UsableItem`); `Use` is
written once, on the interface. After: `Wand` has one base class (`InventoryItem`) and two interfaces (`IHoldable`, `IUsable`). The file that holds
`IUsable` is still called `UsableItem.cs` today.

**What "not owned" means (unchanged rule, new spelling).** A field a class does not own is **cleared on save** (not stored, not copied by `ToItem`, not
an error). Today each class says what it owns with the flags `OwnsHands`, `OwnsWearing`, `OwnsArmor`, `OwnsWoundBands`; `Owned(properties)` applies them.
After, which flag goes and which stays (owner: replace "where workable"):

| Flag today | After | Why |
|---|---|---|
| `OwnsHands` (Holdable) | **removed**: `this is IHoldable` | the capability is an interface |
| `OwnsWearing` (Armor, Clothing) | **removed**: `this is IWearable` | the capability is an interface |
| `OwnsArmor` (Armor) | **stays** | one class owns armor and covers. An interface with one implementer would be a capability nobody asked for; and a base class asking `this is Armor` would make the base know its subclass. |
| `OwnsWoundBands` (Weapon) | **stays** | the same reason: only `Weapon` owns the bands |
| `OwnsUses` (only in the web record `ItemKindChoice`; core already asks `Prototype is IUsable`) | **no change** | it is already an interface check |
| `ItemKindChoice.OwnsHands`, `OwnsSlots` and the other web flags | **stay, their value is read from the classes** | `ItemKindChoice` describes a row of the dropdown, not an item; the web project references MUD.Core and can ask the interfaces (card 3) |

Two flags go, two stay (the reason given), the web row flags are not item flags. **Nothing new is added to replace a flag**: `Owned(properties)` reads
`this is IHoldable`, `this is IWearable` where it read the flags.

**Where each stored field lives, and how many copies.** The flat fields stay flat, with the same names and the same omit-when-default rules, so the
stored shape of an existing class does not change (except the discriminator list, section 4).

| Stored field | Declared on | Copies of the property | Notes |
|---|---|---|---|
| `weight` | `InventoryItem` | 1 | the item's OWN weight, still a short |
| `hands` | `Weapon`, `Shield`, `Wand`, `Torch` | **4** | the one property of `IHoldable`. Today there is 1 (on `InventoryItem`). |
| `wearable` | `Armor`, `Clothing`, `Knapsack` | **3** | always true; see open point 3 (it is redundant with `is IWearable`) |
| `slots` | `Armor`, `Clothing`, `Knapsack` | **3** | |
| `contents` | `Pouch`, `Knapsack` | **2** | the one property of `IContainer` that is stored items |
| `capacity` | `Pouch`, `Knapsack` | **2** | |
| `uses`, `maxUses` | `Food`, `Wand` | 2 each | already so today (`IUsable`) |
| `armor`, `covers` | `InventoryItem` (flat, as today) | 1 | read only when `OwnsArmor`; unchanged |
| `woundBands` | `InventoryItem` (flat, as today) | 1 | read only when `OwnsWoundBands`; unchanged |
| `polearm`, `damage` | `Weapon` | 1 | as today |

Each copy of `hands`, `wearable` and `slots` is **one property whose value is read from and written to the item's existing `ItemProperties` bundle**
(`InventoryItem.Properties` stays: it is what templates and the importer use as the flat value type). So the duplication is one short property per class
per capability and **no logic is copied**. Total copies of per-capability properties added or moved by this revision: 4 (hands) + 3 (wearable) + 3 (slots)
+ 2 (contents) + 2 (capacity) = 14, of which the 4 + 3 + 3 = 10 replace the 3 that sit on `InventoryItem` today. Card 2 states the real count in the PR.

The types the interfaces declare equal the stored types today (`Hands` is a byte, `Wearable` a bool, `Slots` a list of strings, `Capacity` an int,
`Contents` a list of `InventoryItem`) **(concierge)**, so no stored value changes type.

**Interfaces have no discriminator.** Only concrete classes are stored by name (section 4). Asking `is IHoldable` is a type test and costs no storage.

## 3. Container rules (decisions 4 to 6)

Numbered, each with an example. Units are weight units of 0.1 oz: 1 lb = 160, 30 lb = 4800, the carry limit 6400 = 40 lb.

1. **What a container is.** An `IContainer` has `Contents` (a list of the `InventoryItem`s inside it, in the order they were put in) and `Capacity` (an
   int, a limit on the weight of the CONTENTS in weight units). `Pouch` and `Knapsack` implement it. A new container is empty.
2. **Own weight and total weight.** `weight` (stored) is the item's own weight. The **total weight** of an item is its own weight plus, for a container,
   the total weight of each item in `Contents`, recursively. It is **worked out each time it is asked** (a read-only value that is not stored and not
   cached) and it is an **int** (a short cannot hold a pack of heavy items: ten items of 4000 are 40000, over 32767).
   *Example: a backpack of weight 160 (1 lb) with 4800 (30 lb) inside has total weight 4960 (31 lb); its stored `weight` is still 160.*
3. **Counted once.** An item is in exactly one place: on the floor, or carried, or held, or worn, or in the `Contents` of exactly one container. A
   living's carried weight is the sum of the total weights of the **top-level** carried, held and worn items only; an item inside a container is counted
   through its container and never also as an item on the person. *Example: a living carries a knapsack (own 160) that holds a pouch (own 40) that holds a
   dagger (400): total of the knapsack = 160 + (40 + 400) = 600; `CarriedWeight` = 600 (not 600 + 440 + 400).*
4. **The carry limit uses the total.** `CarriedWeight` is the sum in rule 3 and `CanCarryMore(item)` is true when `CarriedWeight + item.TotalWeight` does
   not exceed `MaxCarriedWeight` (6400), so a full container counts all it holds. *Example: a living carrying 1500 gets a knapsack off the floor whose
   total is 4960 (own 160, contents 4800): 1500 + 4960 = 6460 is over 6400, so `get` refuses it with the existing sentence "You can't carry any more: ...
   is too heavy." A knapsack holding 4000 (total 4160) is taken: 5660.*
5. **Moving an item between top-level places of the same living does not change the carried weight.** `put` and `get ... from` move an item between
   the living's carried items and the contents of a container the living has on the person, so the living's `CarriedWeight` is the same before and
   after; **neither command checks the carry limit**. Only the capacity (rule 6) can refuse a `put`; a `get ... from` is never refused for weight.
6. **Capacity limits the contents, not the container.** An item may be added to a container when `ContentsWeight + item.TotalWeight` is **not more than**
   `Capacity` (equal is allowed), where `ContentsWeight` is the sum of the total weights of the items already inside (the container's own weight is not
   part of it). A container put into a container counts with everything it holds. Otherwise it is refused. *Example: a pouch of capacity 800 holding a
   dagger of 400: a 300 rope fits (700); a 500 hammer does not (900 over 800); a 400 sword fits exactly (800).* **Capacity is not re-checked** afterwards
   (changing a template's capacity later does not remove anything from an existing pouch; there is no safeguard for it).
7. **Capacity 0 holds nothing.** A container whose capacity is 0 refuses every item whose total weight is above 0, and an item of total weight 0 is
   not refused by the weight rule (0 is not more than 0) **(concierge: this is what the rule gives; the owner may want "holds nothing" to refuse all, open
   point 4)**. A template of a container kind needs a capacity (section 8).
8. **Containers nest.** A container may be put inside another container (a pouch inside a knapsack). Its total weight (rule 2) counts toward the outer
   container's capacity (rule 6) and toward the carried weight once (rule 3). *Example: a knapsack of capacity 1000 holds a pouch (own 40) holding a
   dagger (400): the pouch counts 440 of the 1000. A second pouch of total 600 is refused (440 + 600 = 1040 is over 1000); one of total 560 fits
   exactly (440 + 560 = 1000).* No limit on the depth is written here (no new safeguard); the stored nesting is limited only by the driver (section 4).
9. **A container cannot be put inside itself or inside something it contains.** Putting a container into itself is refused. Putting a container into
   a container that is (at any depth) inside it is refused. Both are refused by the `IContainer` operation of adding, whoever calls it, so no command or
   behavior can create a cycle. **Through the commands only the first case can happen**: what is inside a container is not found by name (rule 10), so
   the living cannot name a container that is inside the one they hold; to put A into B, B has to be on the person and not inside A.
10. **Contents are not accessible.** Items inside a container:
    - are not found by name matching (`Living.MatchObjects`, `MatchAmong`, `get`, `drop`, `look`, `wield`, `wear`, `eat`, `zap` ... none finds them);
    - are not in `ItemsOnPerson()` (so they are not "on the person" and `IsOnPerson` is false for them), and therefore supply no commands (a wand in a pack
      supplies no `zap`; `Living.GetItemCommandSource` reads `ItemsOnPerson`), take no part in the `command.entered` event parties built from the person,
      and are not worn (armor in a pack adds nothing in combat, which reads the worn items) or held;
    - cannot be worn, wielded, eaten or used while inside.
    The living takes them out first (`get <item> from <container>`). **Nothing else is added**: no new check anywhere. The rule holds because the
    contents are simply not in the lists the commands read.
11. **Only a container on the person is used by the commands.** `put` and `get ... from` find the container among the living's carried, held and worn
    items (open point 5: a container on the floor is not covered).
12. **A container's contents travel with it.** What is inside a container moves, drops, is saved and is lost with it (a dead NPC's belongings go to the
    room as top-level items, today `NPC` puts `ItemsOnPerson()` on the floor: a pouch lands with its contents inside it). Nothing is listed or counted
    separately.
13. **No open, closed or locked.** A container can always be put into and taken from (while on the person). These states are deferred (section 11).

## 4. Stored shape, the class name list `_t`, and old documents

Flat fields stay flat. Contents are an **embedded array of items inside the container's own document**, each with its own `_t`:

```
{ shortDescription: "pouch", weight: 40, capacity: 800,
  contents: [ { shortDescription: "dagger", weight: 400, hands: 1, _t: ["Entity","GameObject","InventoryItem","Weapon"] } ],
  _t: ["Entity","GameObject","InventoryItem","Pouch"] }
{ shortDescription: "knapsack", weight: 160, wearable: true, slots: ["back"], capacity: 4800,
  contents: [ { ..., _t: [..., "InventoryItem","Pouch"] } ],
  _t: ["Entity","GameObject","InventoryItem","Knapsack"] }
{ shortDescription: "torch", weight: 100, hands: 1, _t: ["Entity","GameObject","InventoryItem","Torch"] }
{ shortDescription: "a sabre", weight: 400, hands: 1, damage: "slashing",
  woundBands: [ { part: "any", from: 30, to: 50, wound: "scratch" } ], _t: ["Entity","GameObject","InventoryItem","Weapon"] }
{ shortDescription: "a breastplate", wearable: true, slots: ["torso armor"], armor: 20, covers: ["torso"], _t: [..., "InventoryItem","Armor"] }
{ shortDescription: "a robe", wearable: true, slots: ["torso"], _t: [..., "InventoryItem","Clothing"] }
{ shortDescription: "a round shield", hands: 1, _t: [..., "InventoryItem","Shield"] }
{ shortDescription: "a wand", hands: 1, uses: 3, maxUses: 3, _t: [..., "InventoryItem","Wand"] }
```

(The slot word `back` is only an example of a slot name; the owner has not listed the knapsack's slots, the template gives them.) `contents` is omitted
when empty; `capacity` is omitted when 0 (a stored document without them loads as empty and 0). Fields a class does not own are not stored. Interfaces
never appear in `_t`.

**The class name list `_t`.** The driver writes the chain of classes from the root to the concrete class (`Entity`, `GameObject`, `InventoryItem`, the
concrete class). Because every concrete class is one level under `InventoryItem`, an item's list ends in its own class name and that last name is the
**only** name the driver uses to find the class when it reads (probe below). After this revision no item's list contains `Holdable`.

**EVERY concrete class name must be unique across the whole solution, including the test projects (and the modules).** The stored name is the simple
class name without its namespace; the class maps of all `Entity` classes are registered together (`MongoDBClassMapManager.RegisterEntityClasses` scans
the assemblies), and two classes with the same simple name break it: a duplicate simple name in the test projects broke CI once, with the exception
**"Ambiguous discriminator"** (fixed by commit a69d53f, which renamed the duplicate test entity classes). So:
- the new classes `Torch`, `Pouch` and `Knapsack` must not share a simple name with any class in `MUD.Core`, `MUD.Tests`, `MUD.Web.Tests`, the
  modules or any other project (including a class nested inside a test class, and a test double);
- checked by the concierge on `hermes` at commit 4390071, 2026-12-15, by a search of all `*.cs` for the names `Torch`, `Pouch`, `Knapsack`, `IContainer`,
  `IHoldable`, `IWearable`: **no class or interface of those names exists today**. Card 2 repeats the check before it adds them and again after;
- a test (the existing class-map registration in the test projects) is what would fail, so the rule is already enforced by CI; this revision adds no check.

**Nested items through the driver.** The nested items are a `List<InventoryItem>` inside an `InventoryItem`, the same polymorphic list shape that
`Living.Inventory` already stores, with each element carrying its own `_t`. This is **expected to round-trip** (including a container whose contents
include a container); it is **not verified here** (no code runs in this card): card 2 proves it with a golden-document test for a container, for a
container inside a container, and for a container inside a player's document. **Depth:** the spec sets none. The driver has its own maximum document
nesting (expected: a depth of 100; not verified), and each container level adds two (the item and its `contents` array); card 2 reports the depth it
tested and the driver's limit it found.

**How an old stored document that lists `Holdable` loads after the class is gone.** Verified by a probe outside the solution (a scratch project with
`MongoDB.Bson` 2.30.0, the version `MUD.Data` uses; it is NOT the solution's code and does not replace card 2's test):

| Stored `_t` | Result in the probe |
|---|---|
| `[..., "InventoryItem", "Holdable", "Weapon"]` (an old Weapon, Shield or Wand) | **loads** as the `Weapon`, and is written back without `Holdable`. The driver resolves the class by the **last** name of the array and ignores the earlier ones, as it already did for an old Food whose list had `UsableItem`. |
| `[..., "InventoryItem", "Holdable"]` (an old plain held item, the thing the class was) | **fails**: `BsonSerializationException: Unknown discriminator value 'Holdable'`. Nothing in the driver falls back to the parent class. |
| the same, after `BsonSerializer.RegisterDiscriminator(typeof(Torch), "Holdable")` | **loads** as the `Torch` (hands read as stored), and is written back as `Torch`. Registering the same pair twice is harmless. |

What matters is the second row. A player document with such an item **cannot be loaded at all** (the whole `Player` or `Room` document fails, so that
player cannot log in or that room cannot load), and the failure is at read time, long after any start-up step.

**Proposed smallest safe fix (concierge, the owner decides): a one-line alias**, `RegisterDiscriminator(typeof(Torch), "Holdable")`, placed where the
class maps are registered (`World`, in the one-time block that runs `RegisterEntityClasses`), with a comment saying it is the old name of a plain held
item. Reasons: it is one line and needs no start-up step, no repository access and no test fixture; it is idempotent; it makes an old plain
`Holdable` (a torch or a lantern, the only thing the class was) a `Torch`, which is what the owner decided it becomes; and it removes nothing when
the live database has no `Holdable` (the concierge's read-only check on 2026-12-14: one plain item, one Food, 16 weapon templates and 3 other templates;
no Holdable, Shield or Wand). It can be deleted when the owner is sure that no database, backup or fixture holds the old name.
- **The alternative, a one-time migration** (rewrite the last `_t` name `Holdable` to `Torch` in players, rooms and templates) is cheap because the live
  database has none, but it is another one-time class with its own wiring and tests, in the same change that deletes `ItemKindMigration` (section 10); it
  is **not** proposed.
- **The alternative, nothing**, is safe only if the owner is sure no other database exists; it is not proposed because the failure kills a whole document.
- **A stored hands value of 2** on an old `Holdable` loads as a `Torch` with hands 2 until the next save through `ToItem`/`Owned`, which sets 1. This is
  a loophole of one item that does not exist in the live database; not handled (open point 6).
- **Item templates** whose `kind` word is `holdable` are not read by the alias (it is a word and not a discriminator). None exist in the live database;
  the kind rule then refuses the word like any unknown word (section 8). No alias for the word.
- Card 2 **verifies the alias by test**: a stored plain-`Holdable` document loads as a `Torch`; a stored Weapon with `Holdable` in the middle loads as a
  `Weapon` and saves without it. If the owner prefers the migration, that card does the migration instead and tests it the same way.

## 5. Where a kind is tested: one spot per question

- Each concrete class has `KindName`; the base has `PlainKindName` = `"none"`; `item.Kind` returns it. `InventoryItem.Create(word)` is the one factory
  from a kind word to a new item, `InventoryItem.Kinds` the one list of words, `InventoryItem.KindOfClass(className)` the one map back from a stored
  class name (the area exporter and `ToItem` use them). After: the ten words of section 2, no `holdable`.
- **A capability is asked of the interface**: `item is IHoldable holdable` (hands), `item is IWearable wearable`, `item is IContainer container`,
  `item is IUsable usable`. After: `WieldCommand` asks `IHoldable` where it read `Hands`; `WearCommand` asks `IWearable` where it read `Wearable`;
  `PutCommand` and `GetCommand` ask `IContainer`. Today these commands read the flat values and do not ask the kind (the old section 8 of this
  file said so); the owner's decision replaces that.
- Combat asks `i.Kind == Weapon.KindName` and `i.Kind == Armor.KindName` as now. **Combat does not change**: the weapon is the first held `Weapon`; armor
  is the defender's worn `Armor` whose `Covers` contain the part (specs/WOUNDS.md section 6). A `Torch`, a `Shield` and a `Wand` are skipped as
  before; a `Knapsack` (worn) is not `Armor` and protects nothing.

## 6. Weight and the carry limit

- `InventoryItem` gets a read-only **total weight** (int, rule 2): its own weight plus the contents' totals; for an item that is not an `IContainer` it
  equals its own weight. It is not stored (`[BsonIgnore]`).
- `Living.CarriedWeight` sums the total weights of `ItemsOnPerson()` (top-level carried, held and worn items; `ItemsOnPerson` does not include contents, so
  nothing is counted twice) and `CanCarryMore(item)` adds `item.TotalWeight`.
- Everywhere weight of an item is read today: a search of `MUD.Core` finds two reads of an item's weight, both in `Living` (`CarriedWeight`,
  `CanCarryMore`). Nothing else (the `Room`, `DescribeBelongings`, the area exporter and the admin API) reads an item's weight to count it: the area file and
  the admin template carry the item's **own** `weight` and keep doing so (a template has no contents, its total equals its own weight).
- `get` (from the room) uses `CanCarryMore(item)`, so a container off the floor is checked with all it holds (rule 4 example).

## 7. Commands (Commands/Living)

**No registered keyword is shared.** The command dispatcher (`CommandSource.GetCommandFromInput`) matches the first word of the input and the
dictionary refuses a second command with the same keyword, so `get <item> from <container>` cannot be a separate class with the keyword `get`. After:

- **`put`** is a new command `PutCommand` (keyword `put`).
- **`get <item> from <container>`** is the existing `GetCommand` with a second form: its argument parsing splits the argument at ` from ` and, when
  that is present, it takes the item out of a container; `get <object>` keeps its meaning for the room, unchanged **(chosen: one command word, one
  class)**. An item whose name contains the word "from" cannot be taken from the room by that name (open point 7).

**Finding things.** `put <item> in <container>` splits at the **last** ` in ` **(chosen)**. The item is looked for among the living's **carried** items
(the existing `drop` rule: an item that is held or worn is refused with the "lower it first / remove it first" sentence). The container is looked for
among the living's carried, held and worn items by the usual name matching (`MatchAmong`); contents of other containers are not found (rule 10). If the
item and the container resolve to the same object, that is the "inside itself" refusal. **Like `get` and `drop`, every item the name matches is moved,
in the order matched, and each is checked against the capacity in turn (chosen; open point 8).** `get <item> from <container>` finds the container the
same way and the item among the **direct** contents of that container (not the contents of a container inside it); the items taken are put in the living's
carried items. Both write through: `(commandIssuer as Player)?.Save(true)` after a change, as `get` and `drop` do (the container is part of the player's
document; no room is touched). **No `item.take` or `item.drop` event is raised** by `put` and `get ... from` (the items do not enter or leave the
living's possession; open point 9).

**The sentences.** Item and container are named in the text exactly as `get` and `drop` name an item (the `ShortDescription` of the item, as in "You get
{item}."); `{requested}` is what the player typed. **All of these are chosen by the concierge** (the style follows the existing get, drop and eat
sentences), the owner may reword any:

| When | Sentence |
|---|---|
| `put` with nothing, or no ` in ` | `Put what? Syntax: put <object> in <container>` |
| `put`: the item is not carried | `You don't have any {requested} to put away.` |
| `put`: the item is held or worn | `You are {holding\|wearing} {a/an item}: {lower\|remove} it first.` (as `drop` says it) |
| `put`: no such container | `You don't have any {requested container} to put things in.` |
| `put`: the target is not a container | `You can't put anything in {container}: it is not a container.` |
| `put`: the item and the container are the same | `You can't put {item} inside itself.` |
| `put`: the container is inside the item (the model's rule 9, second case) | `You can't put {item} inside {container}: {container} is inside {item}.` |
| `put`: over the capacity (also capacity 0) | `{container} can't hold {item}: it would hold more than its capacity.` |
| `put`: done | to the living `You put {item} in {container}.`, to the room `{name} puts {item} in {container}.` |
| `get ... from` with nothing, or nothing before or after ` from ` | `Get what from what? Syntax: get <object> from <container>` |
| `get ... from`: no such container | `You don't have any {requested container} to get things from.` |
| `get ... from`: the target is not a container | `You can't get anything from {container}: it is not a container.` |
| `get ... from`: no such item inside | `There is no {requested} in {container}.` (also when the container is empty) |
| `get ... from`: done | to the living `You get {item} from {container}.`, to the room `{name} gets {item} from {container}.` |
| `get` with nothing (unchanged) | `Get what? Syntax: get <object>` |

Every refusal has its own sentence (not found, not a container, too heavy for the capacity, inside itself, inside what it contains). The help text of
`get` gains the second syntax line and `put` has its own help text.

**The contents line when looking at a container (the concierge's addition: contents could not be seen otherwise; flagged for the owner).** When a living
looks at a container (`look <container>`, `Examine`), the long description is followed by one more line **(chosen)**:
- `It contains: {item}, {item} and {item}.` listing the **direct** contents by name, with the same list wording as `get` ("a, b and c"); or
- `It is empty.`

A container inside it is named, **not opened** (its own contents are not listed). Looking at the living (`DescribeBelongings`) and the `inventory` list
are unchanged: they name the containers only. The line is shown for any container the living can see (carried, held, worn or on the floor); looking is
not "accessing" (the owner asked for it).

## 8. The template field `kind` and the website

`ItemTemplate.kind`: `food`, `wand`, `weapon`, `shield`, `torch`, `armor`, `clothing`, `pouch`, `knapsack`, or absent for a plain template. **`holdable` is
removed.** `uses`/`maxUses` are read for `food` and `wand`; `polearm`/`damage` for `weapon`; **`capacity` for `pouch` and `knapsack`**. A template stores
only the fields its kind owns (the "not owned" rule). `ToItem()`, `clone` and a search reward copied from a template make an item of the kind: a
container is made **empty** (a template has no contents). `slots` is read for `armor`, `clothing` and `knapsack`; `hands` for `weapon` and `wand`;
`torch` and `shield` fix hands at 1.

Rules (`ItemTemplateRules`), fixed sentences:

- kind: `kind must be empty, food, wand, weapon, shield, torch, armor, clothing, pouch, knapsack, coins.` (`coins` added by section 16) (was: ..., holdable, ...)
- capacity (new, **chosen**): `capacity cannot be negative.` and `a pouch or knapsack needs a capacity above 0 (units of 0.1 oz).`
- the other rules are unchanged (uses, weapon hands/polearm/damage).

A capacity on a template of another kind is **not an error**: it is cleared, as any field a kind does not own. **Reading of "the template needs a capacity
for a container kind"** (the card does not say more): a template of a container kind must carry a capacity above 0; capacity 0 as a stored item value
(section 3, rule 7) is the empty, new or cleared case. Whether a template may have capacity 0 on purpose is open point 4.

**Admin API.** `ItemTemplateRecord` gets the additive field **`capacity` = 24** (the next number: `kind` is 23, the last); `INVALID` field `Capacity`
carries the two sentences above; the audit lists `capacity`. `kind` accepts `torch`, `pouch`, `knapsack` and no longer `holdable`. The admin API's
`weight` stays the item's own weight.

**Area file.** There is **no `capacity` key** for an inline reward in this revision (the card asks for none): an inline reward with `kind: pouch` or
`knapsack` therefore has capacity 0 and holds nothing (open point 10). A `template:` reward copies the template's capacity. The area file exporter writes the
kind of a reward whose class is a kind (`KindOfClass`) and, as today, does not write what it has no key for; a container's contents are runtime state and
are not exported.

**Website (card 3, built).** The Kind select is the one dropdown of decision 3, listing: **Plain item, Food, Wand, Weapon, Shield, Torch, Armor, Clothing, Pouch,
Knapsack** (the entry "Holdable item" is gone). It shows only the fields of the chosen class: hands for Weapon and Wand (Shield and Torch fix 1), slots for Armor,
Clothing and Knapsack, a **capacity** number input (min 1, step 1, required, full width, units of 0.1 oz, with the pound-and-ounce hint of the weight) for Pouch
and Knapsack, in the Equipment section. Creators cannot pick interfaces. The presenter applies the capacity sentences before sending, like the others: a
capacity of 0 or none is refused on the page with `Capacity: a pouch or knapsack needs a capacity above 0 (units of 0.1 oz); a capacity of 0 holds nothing.`
Changing the kind drops the fields the new kind does not own (the note names `capacity` when a container becomes something else). The list shows the kind as
plain text. Details of the existing page stay in specs/WEB_BLAZOR.md.

## 9. Combat, equipment and the other commands

- **Combat**: unchanged (section 5).
- **Wield** refuses an item that is not an `IHoldable` (the existing sentence for an item that cannot be held); **wear** refuses an item that is not an
  `IWearable` (the existing sentence). Today they read `Hands` and `Wearable` from the flat values; the results for all existing items are the same.
- **Eat, zap, use**: unchanged; they read `ItemsOnPerson()`, which excludes contents, so bread in a pouch is not eaten and a wand in a pack supplies no
  `zap` (rule 10).
- **Worked examples (rules 3 to 10 in play).**
  - *The backpack.* A living carries a knapsack (own 160, capacity 4800) holding 4800 of items: `CarriedWeight` is 4960 (rule 4). Another 1500 off the floor:
    4960 + 1500 = 6460 is over 6400 and `get` refuses it ("You can't carry any more: ..."). `put` of the 4800 into the knapsack changed nothing in
    `CarriedWeight` (rule 5).
  - *A pouch inside a knapsack.* `put pouch in knapsack`: the pouch (own 40, holding a dagger of 400, total 440) is carried and the knapsack has capacity
    1000 with 200 inside: 200 + 440 = 640 is not over 1000: "You put pouch in knapsack." The knapsack's total is 160 + 200 + 440 = 800 and
    `CarriedWeight` is 800 (it was 800 before the put too: the pouch was already counted at top level; rule 3 and 5). To reach the dagger the living takes
    the pouch out first: the dagger is not found by name while inside either container.
  - *Over capacity.* A pouch (capacity 800) with 700 inside, `put sword in pouch` with a sword of 400: 700 + 400 = 1100 is over 800: "pouch can't hold
    sword: it would hold more than its capacity." and nothing moves.
  - *Put and get.* `put dagger in pouch` ("You put dagger in pouch."; the room sees "Aldo puts dagger in pouch."); `look pouch` shows the description and
    "It contains: dagger."; `get dagger from pouch` ("You get dagger from pouch."); `look pouch` then shows "It is empty."
  - *A wand inside a pack.* The living has a wand in a pack: `zap wand` is not a command they have (the wand is not on the person), `wield wand` finds no
    wand, `eat` and `wear` find nothing. After `get wand from pack` the wand is a carried item: `wield wand`, then `zap` works.
  - *A container into itself.* `put pack in pack`: the item and the container resolve to the same object: "You can't put pack inside itself." Nothing moves.
    Putting a pouch into a pack that is inside that pouch cannot be typed (the inner pack is not found by name); the rule is held by the container's add
    operation for any other caller (rule 9).

## 10. The one-time migration `ItemKindMigration`: has run, to be deleted in card 2

`MUD.Core/Repositories/ItemKindMigration.cs` is a one-time start-up step that gave stored items and templates their kind. **It has run on the live
database**: the live item templates carry kinds (the concierge's read-only check, 2026-12-14), so it is **deleted in card 2**. It also **names
`Holdable`** (rule 6 made a plain held item a `Holdable`; the class list `KindClasses`; the log line "Holdable(s)"; the `Holdable.KindName` references), so it
cannot compile once the class is gone: deleting it is part of removing the class.

What goes, exactly (facts from `hermes` 4390071):
1. **The file** `MUD.Core/Repositories/ItemKindMigration.cs` (the class `ItemKindMigration`, its `WriterName`, `Items`, `Templates`, `Listed`, `Made`).
2. **The call in `MUD.Main/Program.cs`**: the `try { ... new MUD.Core.Repositories.ItemKindMigration(...).Run(); } catch ... "ItemKindMigration failed"` block and
   its comment ("One-time step (ItemKindMigration): delete it, and this call, once it has run on the live database"), lines 248 to 256.
3. **Its tests in `MUD.Tests/ItemKindTests.cs`**: the `Stores` helper class (`Run`, `Carried`, ...), `Player(...)`, `LastType(...)` and the `[Fact]`s
   `AnItemWithBandsBecomesAWeaponWithItsSkillsAndThePlaceholderIsRemoved`, `AWearableWithArmorOrCoversBecomesArmor_AnyOtherWearableBecomesClothing`,
   `APlainItemWithHandsAndNoBandsBecomesAHoldableAndIsLogged_AnythingElseStaysPlain`, `AnItemThatFitsTwoKindsBecomesAWeaponAndIsLogged`,
   `AWeaponWithoutSkillsOrHandsIsListed`, `FoodAndWandStayAndAreListedWhenTheyCarryWhatTheyDoNotOwn`, `RoomItemsRewardsAndHeldItemsAreVisitedToo`,
   `TemplatesBecomeKindsAndTheOldUsableFieldIsRenamed`, `TheSixteenShippedWeaponTemplatesOfTheOldShapeBecomeWeaponsWithTheirSkills`,
   `AnotherRunChangesNothing`. The other tests of that file (stored shape, template rules, `ToItem`, kind words) **stay** and are updated for the
   interfaces. Nothing else in `MUD.Tests` or `MUD.Web.Tests` names `ItemKindMigration`.
4. **Repository members only it used: NONE.** The members it called (`IPlayerRepository.ListStoredItems`, `IRoomRepository.ListStoredItems`,
   `UpdateFields`, `IItemTemplateRepository.List` and `Replace`) are also used by `UsableItemMigration` (which stays), and `UpdateFields`, `List` and `Replace`
   by the admin API, `Room` and `Player` saves and `ThievesGuildHideMigration`. **They stay.** (The card expected some to go; the evidence says none do.)
5. **Comments that name it**: `InventoryItem.cs` (the comments on `Kind` and on the old "plain item owns all of them" note) and the layout
   document, `specs/PROJECT_LAYOUT.md` (the table row naming `MUD.Core/Repositories/ItemKindMigration.cs`; `MUD.Tests/ProjectLayoutTests.cs` fails when a
   path written in backticks there no longer exists, so card 2 must edit that row and the row that names `MUD.Core/GameObjects/Holdable.cs` in the same
   commit that deletes the files). Specs that mention it (this file, ITEM_TEMPLATES, ARCHITECTURE_V2) were amended by card 2 to say it was deleted.
6. **What does NOT go**: `ItemTemplate.LegacyUsable` (the old field `usable`). Its comment says it goes with this migration, but **`UsableItemMigration`
   still reads it** (`ConvertTemplate`: `template.Kind != null || template.LegacyUsable != null`) and its tests set it. Deleting `LegacyUsable` means
   changing or deleting `UsableItemMigration` too, which this card does not order (open point 11). `WeaponTemplateSeeder` and `weapon-templates.json` stay
   (the file already carries `kind: weapon`).

The start-up order after: `ThievesGuildHideMigration`, `UsableItemMigration`, and later the weapon template seeder (no `ItemKindMigration`).

## 11. Deferred (not built, not decided)

- **Shops.** Built: specs/SHOPS.md (gold, `value`, a `ShopRoom` (a kind of room) that implements `IContainer`, `list`, `buy`, `sell`, `value`).
- **Room as a container.** Only this is guaranteed: `Room` could implement `IContainer` later **without a change to the interface**. The interface declares
  `Contents` and `Capacity` only; it has no weight member (a room has no weight) and no ban on a huge capacity. A room would expose its existing `Items` as
  `Contents` (not stored twice) and answer an unlimited `Capacity` (for example the largest int; the interface needs no "unlimited" flag because the
  comparison in rule 6 can be written so that it cannot overflow: the item's total is compared with `Capacity` minus `ContentsWeight`). Not built and
  not part of cards 2 and 3.
- **Open, closed and locked** states of a container. Not built.
- **Tool** (a further holdable class). Can be added later as a new concrete class with `IHoldable`.
- **Creators mixing interfaces** into a new class. Decided against (decision 3): creators pick one concrete class.
- **Volume** (a limit by size as well as weight). Not asked; capacity is weight only.
- **Built (card t_3630b108):** the shield's `scaling` and the `stance` command (specs/COMBAT.md R2, R3). Shield fatigue is still not built.
- **`polearm` and `damage`** are stored. The fighting style comes from what is held (specs/SKILLS.md 3.7); `damage` picks the skill in the attack skill value, which combat reads (specs/COMBAT.md R1).
- A **container on the floor** and **liquids**, **keys**, a **lantern that gives light**: not mentioned by the owner, not built.

## 12. Decisions of this revision (card 1 of 3), for the PR

**Owner's (given):** interfaces, not base classes; `IHoldable`, `IWearable`, `IContainer`, `IUsable`; `Holdable` removed; `Torch`; one dropdown of concrete
classes; `Pouch` and `Knapsack` (names are the concierge's); capacity in weight; total weight worked out and counted once; contents not accessible;
`put` and `get ... from`; no open/closed/locked; Room as a container not built.

**Concierge's (made here; the owner may change any):**
1. Every concrete class is one level under `InventoryItem` (there is no intermediate class).
2. The names `Torch`, `Pouch`, `Knapsack` and the kind words `torch`, `pouch`, `knapsack` (the card says the class names are the concierge's choice).
3. Flags: `OwnsHands` and `OwnsWearing` are removed; `OwnsArmor` and `OwnsWoundBands` stay, with the reasons in section 2.
4. The interfaces declare the types the stored fields have today; the stored property per implementing class reads and writes the existing
   `ItemProperties` bundle; 14 property copies in total (section 2).
5. `Wearable` stays a stored, always-true field on `Armor`, `Clothing` and `Knapsack` (shape unchanged); a redundant field, open point 3.
6. `Torch`'s hands are fixed at 1 like `Shield`'s; a torch does nothing (no light).
7. Total weight is the name of the worked-out value; an int; not stored.
8. `put` and `get ... from`: the container must be on the person; the item to put must be carried; all matches move; split at the last ` in `; no
   hooks raised; `get ... from` is a second form of `GetCommand` (a keyword cannot be shared) and `put` is a new `PutCommand`; neither checks the carry limit.
9. All the sentences in section 7, including the contents line.
10. A template of a container kind needs a capacity above 0; capacity is cleared on other kinds; the admin API field number 24; no area-file key.
11. An old stored `Holdable` is handled by a one-line alias to `Torch`; no migration; card 2 tests it.
12. `ItemKindMigration` is deleted whole; no repository member goes; `LegacyUsable` stays.
13. A container's total weight appears nowhere on screen; only the contents line is added to look.

## 13. Open points

1. **Class names.** `Pouch`, `Knapsack`, `Torch`: the owner may rename; a rename changes the stored class name, so decide before card 2.
2. **The old plain-`Holdable` alias** (section 4): one line in `World`. The owner may prefer a one-time migration or nothing.
3. **`wearable` is redundant.** With `IWearable`, "worn" is `is IWearable`; the stored `wearable: true` and its three property copies add nothing. Dropping it
   would change the stored shape of Armor and Clothing (a stored extra field is ignored on read: `Entity` ignores extra elements) and save 3 copies.
   Not done (the card says the stored shape does not change except where the spec says); one line from the owner decides.
4. **Capacity 0 and weight 0.** "Capacity 0 holds nothing": by the weight rule an item of total weight 0 still fits a container of capacity 0. And can a
   template have capacity 0 on purpose, or must it be above 0 (section 8, the concierge's reading)?
5. **A container on the floor** (a pouch left in the room) is not covered by `put` or `get ... from`; the living picks it up first. The shop idea
   (a room that holds items) would need this.
6. **A two-handed old `Holdable`** would load as a `Torch` with hands 2 until saved (none exists live).
7. **`get <item> from <container>` shares the `get` keyword**, so an item whose name contains " from " cannot be got from the room by its full name.
8. **All matches move** (as `get` and `drop`) rather than the first match only; with a capacity some of them are moved and some refused in one command.
9. **No `item.take` / `item.drop` events** for put and get-from. A behavior that wants to stop an item being put in a pouch cannot yet.
10. **Area file**: no `capacity` key; an inline `kind: pouch` reward holds nothing.
11. **`LegacyUsable` and `UsableItemMigration`** (the older step) still exist; the owner may want them deleted in a later card.
12. **Nesting depth** of stored containers: no limit set; the driver's own limit is expected to be 100 levels and is verified in card 2.
13. **The contents line** lists direct contents only and is shown to any viewer of a container, including one on the floor.
14. **Unknown, not decided:** what happens to a container's contents when it is destroyed or when a template's capacity is lowered later (nothing happens;
    no rule is written); the slots a knapsack takes (the template gives them); whether `inventory` should mark a container as holding something.

## 15. Built by card 2 (core): what reality differs in, and the decisions taken

Everything in sections 2 to 10 is built in `MUD.Core` as written, except as listed here. The text above is kept as the spec; this section wins where they differ.

**Differences from the text above**
1. **Section 4, nesting depth.** Tested: a chain of 20 containers, each holding the next, with an item at the bottom, round-trips through the driver
   (`ContainerTests.NestingTwentyContainersDeepRoundTripsThroughTheDriver`). No limit is set in the code (no new safeguard). The driver's own maximum
   document nesting was **not** looked up or tested beyond 20 containers (about 40 levels of document).
2. **Section 4, how a nested item is written.** In the test, an item inside a container's `contents` array is written with `_t` as a **single class name**
   (`"Pouch"`, `"Weapon"`), not the array `["Entity","GameObject","InventoryItem","Weapon"]` shown in the examples. That is what the driver wrote when the
   item was serialized as an `InventoryItem` (the declared type of the list); the reason is not investigated. Both forms are read (the last name decides).
   The golden-document test pins the written form.
3. **Section 4, the alias.** `RegisterDiscriminator(typeof(Torch), "Holdable")` is in `World`, in the one-time class-map block, after `RegisterEntityClasses`.
4. **Interface members.** `IContainer` declares `Contents` and `Capacity`; the rules are **default interface members** written once on the interface:
   `ContentsWeight`, `Holds(item)`, `Add(item)` (returns `ContainerAddResult`: `Added`, `TooHeavy`, `InsideItself`, `InsideWhatItHolds`) and `DescribeContents()`.
   A default interface member is reached through the interface, so code (and tests) write `((IContainer)pouch).Add(item)`. `IHoldable` declares `Hands`
   (byte); `IWearable` declares `Wearable` and `Slots`.
5. **`Hands`, `Wearable` and `Slots` are gone from `InventoryItem`.** Each implementing class declares its own stored property over its `Properties` bundle.
   Code that held an `InventoryItem` and read `item.Hands` now asks `item is IHoldable holdable`. A plain item has no `Hands` property: **a stored
   `hands` value on an old plain item is no longer read** (it was read and then dropped on the next save; now it is dropped on read). The live database
   has no such item (section 4). `Properties` stays on `InventoryItem` (templates and the importer use it).
6. **Copies of per-capability properties (the count the card asked for).** `Hands` 4 (`Weapon`, `Shield`, `Wand`, `Torch`), `Wearable` 3 and `Slots` 3
   (`Armor`, `Clothing`, `Knapsack`), `Contents` 2 and `Capacity` 2 (`Pouch`, `Knapsack`): **14**, as section 2 predicted. Each is a one-line property over the
   bundle (no logic is copied), except `Contents` and `Capacity` which are plain stored members; `Armor`, `Clothing` and `Knapsack` also carry the
   same `ShouldSerializeSlots` line (3 more one-line copies, not counted in the 14).
7. **Flags.** Removed: `OwnsHands`, `OwnsWearing` (replaced by `this is IHoldable`, `this is IWearable` in `Owned`, and `Prototype is IHoldable/IWearable` in
   `ItemTemplate`). Kept: `OwnsArmor`, `OwnsWoundBands` (one class each owns them; reasons in section 2). `ItemKindChoice` (web) is untouched (card 3).
8. **`Knapsack.Owned` and `Torch.Owned`** fix wearable true and hands 1 like `Armor`, `Clothing` and `Shield` do.
9. **Template.** `ItemTemplate.Capacity` (stored `capacity`, only for a container kind, cleared on other kinds). `ItemTemplateRules.CheckCapacity` gives
   `capacity cannot be negative.`; the needs-a-capacity sentence is `ItemTemplateRules.ContainerNeedsCapacity`. The admin API field is `capacity = 24`; the
   audit lists `capacity`. A capacity on a `torch`, `weapon` etc. template is cleared, not an error. `ToItem()` makes a container empty with the capacity.
10. **Area file.** No `capacity` key for an inline reward (as specified); a `template:` reward copies the template's capacity (`ItemDefinition.Capacity`, set by the importer, not exported).
11. **Commands.** `PutCommand` (new) and the second form of `GetCommand` as specified. `put` splits at the last ` in `; `get ... from` splits at the first
    ` from `. `put` finds the item among all items on the person and then refuses a held or worn one with the `drop` sentence; the container is the first match.
    `get ... from` moves every match; neither writes the room. The contents line is `InventoryItem.Examine(examiner)` (any viewer, any container, direct contents only).
12. **`ItemKindMigration`** (file, call in `MUD.Main/Program.cs`, its tests) is deleted; no repository member went (section 10 item 4); `LegacyUsable` stays,
    its comment now says `UsableItemMigration` reads it.

**Decisions taken by the card (listed in the PR as well)**
- The rules of adding live on `IContainer` (default members) and not in a command, so `Room` can implement the interface later and every caller gets them.
- `ContainerAddResult` is a named type for the one answer of `Add`, instead of a bool plus a second question for the reason.
- `TotalWeight` is on `InventoryItem` (an int, `[BsonIgnore]`); for a non-container it is the own weight.
- The capacity comparison is `item.TotalWeight > Capacity - ContentsWeight`, so a huge capacity cannot overflow.
- `InventoryItem.Examine(Living)` is overridden for the contents line (the one place every `look` goes through).
- Existing tests changed only where the types they used no longer exist: `Holdable` became `Torch` (`CombatRoundTests`, `EquipmentTests`, `ItemPropertiesTests`,
  `ItemKindTests`); reads of `item.Hands/Wearable/Slots` on an `InventoryItem` became `Properties.*` or an interface cast (`DeathTests`, `EquipmentTests`,
  `ItemPropertiesTests`, `TemplateReferenceTests`, `TweakCommandTests`); the `holdable` template theory case became `torch` and the kind sentence changed.
  `EquipmentTests.LookDropAndVerbsFindHeldAndWornItems` no longer types `wear bread` (a `Food` is not an `IWearable`, so it cannot be worn any more); the
  bread is placed in the worn list by the test instead, and its other assertions are unchanged. No combat assertion changed.
- Tests removed: the ten `ItemKindMigration` tests and their helpers (as section 10 lists). No flaky test was removed.

**Not verified.** Nothing ran against a real MongoDB (none is available in the sandbox): the driver round trips are the driver's `ToBsonDocument` /
`BsonSerializer.Deserialize` in process, not a stored collection. The website (card 3) was not run: `ItemKindChoice` still lists `holdable`, which core now
refuses, until card 3. The driver's maximum nesting depth was not found. A live database was not read.

## 16. Coins (card t_8d248a2b, card 1 of 2): gold coins as stackable items

Owner request 2026-12-21, revised the same day: coins are items that can be picked up, dropped and put in containers, with descriptions and weight; and
"Keep it all one denomination, but do the rest of it regarding the coins being items." So there is ONE kind of coin, the **gold coin, worth 1 gold**
(**chosen** name: gold, because prices, `score` and the shops already say gold). There is no denomination type and no change-making. This card is the item;
the purse slot, the `coins` command and money through coins are card 2 (section 17; item `value` stays in gold). Wording marked **(chosen)** is a rule the card had to choose.

- **Class and kind.** `Coins` (`MUD.Core/GameObjects/Coins.cs`), kind word `coins`, derives from `InventoryItem` like the other kinds, stored with its class
  discriminator `Coins`. It is no `IHoldable`, `IWearable`, `IContainer` or `IUsable`. `InventoryItem.Kinds` ends with `coins` (the kind rule now reads
  `kind must be empty, food, wand, weapon, shield, torch, armor, clothing, pouch, knapsack, coins.`).
- **One stack is one item (chosen).** A `Coins` item holds a `Count` (a whole number, 1 or more) of gold coins: ONE stack per place, not one item per coin.
  The value of a stack is its count in gold. Stored flat as `count`; `weight` is never stored for it (a `Coins` item owns no weight).
- **Weight (chosen).** Each coin weighs 1 unit (0.1 oz); `TotalWeight` of a stack is `Count`, worked out when asked and never stored. A stack counts once in a
  container's contents (section 3) and in the carry rule (section 6).
- **Descriptions (chosen)** are made from the count (set again whenever it changes, so what a template or a file says is replaced): short `a gold coin` for
  one and `12 gold coins` for more; long `A single gold coin.` / `A pile of 12 gold coins.` The article is part of the short description of one coin, so
  `InventoryItem.NameWithArticle` (the carried-items lines, the search reward line and the "too heavy" line use it) is the short description for a stack and
  `a`/`an` plus the short description for every other item.
- **Matching.** A stack matches by name: `coin`, `coins`, `gold`, `gold coin`, `gold coins` and its short description; a stack is never a plural match, so a
  number before the words is the player's count of coins and never a count of stacks.
- **Merging.** The one place an item goes into a place is `InventoryItem.AddTo(place)`: a plain item is added to the list, a `Coins` stack adds its count to
  the stack already in the list (and is added as a stack of its own when there is none). `IContainer.Add` (so `put`, and a container's or a shop's contents),
  the room floor (`drop`), the carried items (`get`, `get ... from`, and a search reward) all use it; the commands do not copy the merge. The capacity and
  carry checks work on the portion that moves, so a merge changes no weight rule.
- **Counts.** `get 5 coins`, `drop 20 coins`, `put 3 coins in satchel`, `get 4 coins from satchel`: a whole number in front of the words, **only meaningful
  for coins** (for anything else the existing quantity rule of `Living.Match` is unchanged). `InventoryItem.Portion(count)` is the part that moves (the stack
  itself when the count is the whole stack or more, otherwise a new smaller stack), `TakeOut(place, portion)` takes it out of the place. `get coins` takes
  the whole stack. Refusals (one plain sentence each, nothing moves): `You can't <get|drop|put> <n> coins.` for a count below 1, and `You can't
  <get|drop|put> <n> coins: there are only <m> gold coin(s).` for more than the stack holds. A count that makes the stack too heavy to carry is refused by
  the existing `You can't carry any more: ... is too heavy.` line, and the stack stays where it is. Coins inside a container follow section 3: not found
  until taken out.
- **Template (section 8).** Kind `coins` adds the template field `count` (default 1), stored only for the kind; `ToItem` makes a `Coins` of it. Rule: `count
  must be 1 or more.`; the admin API names the field `Count` in its field error and audits `count`; `ItemTemplateRecord` gains `count` (30) (additive). The
  website kind select lists **Coins** and shows a **Coins** section (`#it-coins-section` with a number input `#it-count`, min 1). Area file: a reward of
  `kind: coins` takes `count` (default 1) and a `template:` reward copies it; the key is refused for any other kind and with `template:`; the exporter writes
  `kind: coins` and `count`, and an export imports again unchanged.
- **Seeded template.** `MUD.Core/ItemTemplates/coin-templates.json` holds `default.gold_coin` (count 1), seeded once per id by `CoinTemplateSeeder` with its own
  marker document `coin_templates`, never overwriting and never bringing back a deleted one (the pattern of the weapon seeder).
- **Shops do not take coins (chosen).** `sell` refuses a stack with `The shop does not buy coins.`; a shop's starting stock skips a coins template
  (`ShopRoom.StockFrom`); an area file whose shop `stock` names a coins template is an import error (`a shop does not stock coins.`) and so is a room edit
  through the admin API (`A shop does not stock coins.` on `Shop`). The General Store's stock list in `default.yaml` names no coin template (the coin
  template is in its own seed file, so the "one of every template" stock of the store card is unchanged).
- **Not built here.** The purse slot, the `coins` command, paying and being paid in coins (card 2, section 17). A stored `Coins` document with a count of 0 is not
  repaired. Nothing was run against MongoDB.

## 17. The purse, the `coins` command and money through coins (card t_98f7aac0, card 2 of 2)

Owner revision 2026-12-21: one coin kind (the gold coin, 1 gold), no denominations, no change-making; item and template `value` stays in gold, not rescaled.
Wording marked **(chosen)** is a rule the card had to choose.

- **The purse.** Every living (player and NPC) has `Living.Purse` (`MUD.Core/GameObjects/Purse.cs`), a built-in container in a slot of its own: it is not an
  item (it cannot be dropped, worn, sold, matched by name or listed in the belongings), it implements `IContainer`, holds **only `Coins`** (any other item is
  answered `ContainerAddResult.NotCoins`), has no capacity limit, and its stacks merge into one. `Purse.Total` is the number of coins; `Add(n)`, `Take(n)`
  (false and no change when it holds fewer) and `SetTotal(n)`. Stored on the living as the embedded list `purse` of coin stacks (`Living.StoredPurse`), omitted
  when empty. A dead NPC drops its purse coins in the room with its other things.
- **Weight.** The weight of the purse coins counts once in `Living.CarriedWeight` (the carry rule); coins inside other containers count through those containers.
- **Where coins go.** `get <coins>` and `get <coins> from <container>` put the coins in the purse, merging into the stack there **(chosen: coins always go to the
  purse unless the player says `put <coins> in <container>`)**. `drop <coins>` and `put <coins> in <container>` take from the purse first and, when it has none that
  match, from the carried items as before. Coins already inside other containers stay there. Counts work as in section 16.
- **The `coins` command** (`MUD.Core/Commands/Living/CoinsCommand.cs`, default category): one line for the purse when it holds coins, then one line for every
  container on the person (carried, held or worn; a container inside a container is its own line) that **directly** holds coins, then a total line:
  `In your purse you have 12 gold coins.` / `In your satchel, you have 7 gold coins.` / `All together, you have 19 gold coins.` One coin is `1 gold coin`. A
  container is named by its short description **without a leading article (chosen)**: `a leather satchel` is `In your leather satchel, ...`. With no coins at all:
  `You have no coins.` **(chosen)**. With coins in the purse only the total line is still shown **(chosen)**. `Living.ContainersWithCoins()` and
  `Living.CoinsAltogether()` give the places and the total; `score` ends with `Coins: <total as above>` or `Coins: none`.
- **Shops** pay and are paid in the purse (specs/SHOPS.md): `buy` takes the price in coins from the purse only, `sell` adds the payment to it.
- **Admin API and website.** `PlayerDetail.coins` / `UpdatePlayerRequest.coins` (the former `gold`, field 13) set the total, replacing the purse contents (audit
  row `coins`, old and new total); the player editor has the **Coins** field.
- **One-time migration** `GoldToCoinsMigration` (read the live database first, then run at start-up and delete later): the stored `gold` number n becomes a
  purse of n gold coins and `gold` is set to 0. Idempotent. Item and template values are not changed.
- **Not built.** An optional purse list for NPC templates; coins in a shop; change-making. A coin stack that is already in a living's carried items (before
  this card, `get` put it there) is still found and used by `drop`, `put` and `sell`, but is not part of `purse` and not counted by `buy`; it is counted
  by `coins` only inside containers. Nothing was run against MongoDB.

## 14. History (earlier versions of this spec, kept for the stored examples they gave)

- **First version (card t_1a0579a8):** dedicated classes Weapon, Armor, Clothing, Shield from flags; a migration. Built by cards t_5e70c0bb and t_76ede07d.
- **Revision 2026-12-14:** the `Holdable` base class with Weapon, Shield, Wand under it; `IUsable` replaced the abstract `UsableItem`; wound bands on Weapon only;
  the template field `usable` became `kind`; the admin record `kind` = 23, `handling` = 21, `damage` = 22; the area file got inline reward keys `kind`,
  `handling`, `damage`; Armor and Clothing always wearable, Shield always hands 1; a template keeps `handling`, `damage` and `uses` only for the kind that
- **Revision 2026-12-17 (card t_174f45a7):** the weapon field `handling` is removed; a weapon states `hands` (1 or 2) and `polearm` (boolean). The admin record `handling` = 21 is reserved and `polearm` = 25 is new; the area file reward key `handling` became `polearm: true|false`. `FightingStylesMigration` moved stored data (specs/SKILLS.md 3.7).
  owns them; the old `ItemKindMigration` rules (wound bands to Weapon, armor/covers to Armor, other wearable to Clothing, a plain held item to Holdable).
  **Superseded by this revision where they differ:** the base class `Holdable`, the kind word `holdable`, the flags `OwnsHands` and `OwnsWearing`, the
  migration (done, to be deleted), the old section "Deferred: equipment commands do not ask the kind".
