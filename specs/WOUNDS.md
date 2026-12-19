# Wounds: combat by wounds, derived vitals, body parts, armor, death and the wound library

Status: **cards 2 (wounds core), 3 (combat rounds, section 10b), 4 (death, section 10c) and 5 (website wound library, section 8) are built; card 6 (website item fields, section 8) is built.** Written by card t_c0717acb (card 1 of 6), amended by card 2 where reality
differs (marked **Built**). The build cards are, in merge order:
2 wounds core, derived vitals, library repository, `condition`, a test wound command; 3 combat rounds, body parts, armor, weapon wound
bands in items; 4 death, corpse, `raise`; 5 website wound library; 6 website item fields for armor and weapon wounds.

How to read this document. Everything under **Owner decisions** is the owner's, stated 2026-12-04 and recorded in substance.
Everything marked **(chosen)** was chosen by the author of this spec because the owner gave no value or no rule; the owner may change
it. Anything unclear is in **Open points**; nothing there is decided.

The existing documents stay valid and are pointed here: specs/COMBAT.md (fights, `attack`, `yield`, the tick), specs/LIVING_STATS.md
(Health, Stamina, Alacrity, equipment), specs/ITEM_TEMPLATES.md (item properties, slots).

> **Revision pending (2026-12-17/18, not built).** specs/COMBAT.md section "Resolution revision" replaces the roll procedure of this file once built: a roll 0..99 plus the attacker's skill / 10 minus the defender's stance defence, a miss line per weapon instead of the global 30, armor as a percent chance to save (reduced by weapon penetration) instead of a number subtracted from the roll, and the stance command. Decisions 6 to 8 below, section 6, section 9 item 2 and section 11 items 1 and 2 are superseded by it when it is built; until then the text of this file describes the built game. The wound library, body parts and weights, death and everything else here are unchanged.

## 1. Owner decisions

1. All damage is **indirect**. It comes only from **wounds**. A hit never subtracts a number from health.
2. A wound has a **type**. Each type has effects on health, fatigue and alacrity, lasts a set time, then heals. Fatigue is the stored
   `Stamina` value (`score` already calls it Fatigue). The size of a wound is the same whatever the level or skill of the one wounded.
3. **Current vitals = the maximum minus the sum of the effects of all active wounds** (derived, never below 0).
4. Starting wound library (effects are the owner's, durations are not, see section 2):
   - SCRATCH: health -10.
   - GASH: health -100, fatigue -50.
   - NASTY SLASH: health -300, plus a bleed: each heartbeat while the slash lasts it applies one more wound of the type BLOOD LOSS.
   - BLOOD LOSS: health -30, fatigue -40. Blood loss wounds can be applied many times: they stack, each lasts its own time.
5. Combat happens in **rounds**, every so many heartbeats (the existing `Combat.HeartbeatsPerRound`, 3). In a round each fighter attacks.
6. **Attack roll**: an integer 0..100. Below 30 is a **miss**. Otherwise a **body part** is picked at random, weighted (extra weight to
   torso and limbs). Body parts: head, neck, torso, left arm, right arm, hands, legs, feet.
7. **Armor**: the armor values of all worn items that cover that body part add up (clothing stacks on the same part).
   **Adjusted roll = roll minus total armor.** An adjusted roll below 30 (for a roll that was not a miss) is **deflected** by the armor.
   Otherwise the adjusted roll picks the wound: the attacker's **weapon** has wound bands over 0..100 (for example scratch 30-50, gash
   51-70, nasty slash 71-100), and the wound **also depends on the body part hit**. 71 is not a limit on armor: more armor simply
   deflects more.
8. **Not now**: skill and level do not enter the roll; only the first weapon is used. See section 11 (Deferred).
9. Wounds are **not** listed in `score` or `look`. A new command `condition` lists a living's wounds (and eventually status effects).
10. The **wound library**: the wound types are data that the owner edits on the website (like terrain types and seed maps), stored in
    Mongo with defaults seeded from the repo.
11. **Death**: health reaching 0 is death. A dead living shows (dead) after its name. When a player dies a corpse is created in the room;
    an NPC that dies is replaced by the corpse on the ground. The corpse is a simple item named corpse with no special properties. A
    creator command `raise` removes the death effect.

## 2. The starting wound library

Seeded from the repo (section 8). Effects are negative numbers subtracted from the maximum (section 4). The duration is counted in
heartbeats (one heartbeat is 2 seconds: a tick is 100 ms and a heartbeat every 20 ticks).

| id | name | health | fatigue | alacrity | duration (heartbeats) | each heartbeat applies |
|---|---|---|---|---|---|---|
| `scratch` | scratch | -10 | 0 | 0 | 15 (30 s), chosen, owner may change | nothing |
| `gash` | gash | -100 | -50 | 0 | 45 (90 s), chosen, owner may change | nothing |
| `nasty_slash` | nasty slash | -300 | 0 | 0 | 20 (40 s), chosen, owner may change | `blood_loss` |
| `blood_loss` | blood loss | -30 | -40 | 0 | 15 (30 s), chosen, owner may change | nothing |

Owner numbers: the effects, and the bleed rule. Chosen: the ids, the alacrity column being 0 (the owner named no alacrity effect), and all
four durations. Consequence of the chosen durations (arithmetic, not a rule): a nasty slash applies one blood loss per heartbeat for its
20 heartbeats and each blood loss lasts 15, so up to 15 blood losses are active at once: health -450 and fatigue -600 from the bleed,
on top of the slash's -300 (health -750 in all at the peak, from a maximum of 1000). The slash alone is not lethal at default maximums;
a slash plus further wounds can be.

## 3. Body parts and their weights

The body part names are the owner's. The weights are **chosen, owner may change**: torso and limbs heavier.

| body part (stored name) | weight |
|---|---|
| `head` | 2 |
| `neck` | 1 |
| `torso` | 4 |
| `left arm` | 3 |
| `right arm` | 3 |
| `hands` | 2 |
| `legs` | 4 |
| `feet` | 2 |
| total | 21 |

A part is picked with probability weight / 21. Names are lower-case with a single space between words, like slot names. `hands`, `legs`
and `feet` are one part each (no left/right split): the owner listed them so. The set of body parts is fixed (not part of the library).

## 4. Derived vitals

- A living's stored maximums (`MaxHealth`, `MaxStamina`, `MaxAlacrity`) are unchanged. Wounds never change a maximum.
- **Current Health = MaxHealth minus the sum of the health effects of all the living's active wounds, never below 0.** Fatigue (the
  `Stamina` value) and Alacrity likewise with the fatigue and alacrity effects.
- Active wounds are the wounds stored on the living (section 7). When a wound's remaining heartbeats reach 0 it is removed and its effect
  ends: that is healing. There is no other healing and no regeneration (none is decided).
- Because the vitals are derived, a hit never writes a vital. **Built (Open point 1 settled by card 2):** `Health`, `Stamina` and `Alacrity`
  are read-only properties of `Living` and are not stored. A stored document that still carries them loads (extra elements are ignored) and
  they are dropped when it is next written. Nothing can set a current vital; only wounds change it.
- **Spent alacrity (specs/SPELLS.md 3.2).** Casting spends alacrity, so the derived Alacrity is also lowered by `Living.AlacritySpent` (stored, comes back 10 per heartbeat), never below 0. Health and Stamina are unchanged.
- Wounds are not listed by `score` or `look` (decision 9). `score` and `status` show the derived vitals, since they read the vitals.

## 5. The wound clock

Wounds age on heartbeats. **(chosen)** Each heartbeat, for every active wound of the living, in this order: (1) if its type names a
per-heartbeat wound, one wound of that type is added to the living with that type's full duration; (2) its remaining heartbeats go down
by 1; (3) a wound at 0 remaining is removed. A wound added in step (1) is not aged in the same heartbeat. So a nasty slash of duration 20
applies blood loss on each of its 20 heartbeats, including the last, and a blood loss of duration 15 is present for 15 heartbeats after
the one that applied it.

The heartbeat today reaches only players (specs/ARCHITECTURE_V2.md, `World.doHeartbeat`); `Combat.Heartbeat()` already runs for fights
with NPCs. NPCs carry wounds too (decision 2 applies to a living), so the wound clock must run for NPCs.

**Built:** `Living.AgeWounds()` is the clock, called from `Living.DoHeartbeat` (so for every player on the world heartbeat). NPCs have no
heartbeat entry, so `World.WoundedNpcs` (runtime only) holds the NPCs that carry wounds; `Living.AddWound` adds an NPC to it, and
`World.doHeartbeat` calls `AgeWounds` on each member, after `Combat.Heartbeat`, dropping an NPC when its last wound has ended. `NPC.RemoveFromWorld`
also drops it. The order is as specified: the bleed wound is added before the ticking wound is aged, and a wound added this way is not aged in
that heartbeat. A wound whose type is missing from the library is removed without a message.
When a wound heals, its type's `healed` text (if any) goes to the living. An NPC would only be aged if it was given a wound in this run: no NPC
is stored today, so an NPC loaded with stored wounds is not in the set (Open point 4 for NPCs is therefore only the runtime case).

## 6. The roll procedure

Run once per fighter per fight round (section 9). "Attacker" and "defender" are the two fighters of one fight; the same procedure
applies to both.

1. **Roll.** The attacker rolls an integer 0..100 (both ends possible). Skill and level play no part (section 11).
2. **Miss.** If the roll is below 30, it is a miss. Nothing else happens.
3. **Body part.** Otherwise pick one body part of the defender at random using the weights of section 3.
4. **Armor.** Total armor = the sum of the armor values of every item the defender is wearing whose coverage list contains that body part
   (section 7.3). Worn items that do not cover it add nothing.
5. **Adjusted roll** = roll minus total armor. It may be negative.
6. **Deflected.** If the adjusted roll is below 30, the armor deflected the blow. Nothing else happens.
7. **Weapon.** The weapon is the attacker's first held weapon (section 7.3, Open point 5). With none held, the attacker attacks once with EACH of its innate weapons (specs/COMBAT.md "Innate weapons"; a fist and a foot unless an NPC template gives its own), each running steps 1-8 on its own and using its own wound bands; a held weapon replaces them (section 9.2).
8. **Wound.** Look in the weapon's bands for the body part hit (section 7.3) for the band that contains the adjusted roll (band edges
   are inclusive). If there is one, the wound type named by that band is **inflicted** on the defender: a wound of that type with its
   full duration is added to the defender's wounds. If the weapon has no band for that body part, or none contains the adjusted roll,
   no wound is inflicted.
9. A wound inflicted in step 8 is not applied at once: all of a round's wounds are applied together after both fighters have resolved
   (section 9.1).

A band starts at 30 or above in practice because an adjusted roll below 30 never reaches step 8. The adjusted roll never exceeds 100
minus the total armor, so more armor makes the top bands unreachable.

### Worked examples

Weapon used in all three (an example, not a library): a sword with these bands on `torso`: scratch 30-50, gash 51-70, nasty slash 71-100.

**Example A: a miss.** Roll 22. 22 is below 30: miss. No body part is picked, no armor counted. Nothing is inflicted.

**Example B: a deflection by stacked armor.** Roll 64. Not a miss. The body part picked is the torso. The defender wears a shirt (armor
10, covers torso) and a breastplate (armor 40, covers torso): total armor 10 + 40 = 50. Adjusted roll = 64 - 50 = 14. 14 is below 30:
deflected. Nothing is inflicted. (Without the breastplate the adjusted roll would be 54, a gash.)

**Example C: a slash on the torso.** Roll 88. Not a miss. The body part picked is the torso. The defender wears only the shirt (armor
10): adjusted roll = 88 - 10 = 78. The sword's torso bands: 78 falls in 71-100, nasty slash. The defender (MaxHealth 1000, no other
wounds) gets a nasty slash: Health 1000 - 300 = 700. Each heartbeat for the next 20 a blood loss is added: after the first, Health
700 - 30 = 670 and Fatigue (MaxStamina 1000) 1000 - 40 = 960; after the second, Health 640, Fatigue 920; they keep falling until blood
losses begin to expire (section 2).

## 7. Stored shapes the later cards add

Names are the chosen field names, in the style of existing documents; card 2, 3 and 6 build them. Nothing here changes a stored shape
today.

### 7.1 Wound type document (the library, card 2)

Collection **(chosen)** `wound_type`, one document per type.

| field | meaning |
|---|---|
| `id` (`_id`) | string, never changes; the seed ids of section 2 |
| `name` | display name |
| `damageType` | string, required, lower case, letters, digits and `_`, at most 30; no fixed list (section 11c). Absent in a record stored before it existed |
| `health`, `fatigue`, `alacrity` | the effects, integers; a negative number lowers the vital; default 0 |
| `duration` | heartbeats the wound lasts when inflicted, 1 or more |
| `perHeartbeat` | optional id of another wound type added each heartbeat while this wound lasts (the bleed); absent = none |
| `messages` | texts for this type, see below |
| `version` | integer, 1 on create, +1 on each update that changes a field (like item templates) |

`messages` **(chosen)**: `inflictedActor` (to the attacker), `inflictedTarget` (to the one wounded), `inflictedRoom` (to the rest of the
room) and `healed` (to the one wounded when it heals). The owner asked only for "messages"; this set is the spec author's reading.
**Built:** all four are text, an empty text is not sent, and the placeholders are `{actor}` and `{target}` (the names of the two livings). The
seed words them (for example gash: "You gash {target}." / "You are gashed!" / "{target} is gashed." / "Your gash heals."); blood loss has no
texts, because it is added every heartbeat. `effects` are stored as `health`, `fatigue`, `alacrity` (int16 values, BSON int32), `duration` as int32.

### 7.2 Wound on a living (card 2)

A living stores its active wounds as a list, each entry `{ type, remaining }`: `type` the wound type id and `remaining` the heartbeats left.
Absent or empty = no wounds, so stored livings load unchanged. A wound stores no effect numbers: the effects are read from the library, so
an edit of a type changes every wound of it already on a living (Open point 3).

### 7.3 Item: armor, coverage, weapon bands (cards 3 and 6)

> Since specs/ITEM_KINDS.md: **armor** means an item of the class `Armor` (worn; only it has `armor` and `covers`), and **weapon** an item of the class `Weapon` (held; only it has the bands). Clothing, plain items, containers and the other holdable classes (`Shield`, `Wand`, `Torch`) are neither. Combat is unchanged by the 2026-12-15 revision (specs/ITEM_KINDS.md section 5): a worn `Knapsack` is not `Armor`, and an item inside a container is not worn or held, so it counts for nothing.

- `armor`: integer 0 or more, the item's armor value; absent = 0. Armor counts only while the item is **worn**.
- `covers`: list of body part names (section 3), no repeats; absent = none. **A new list, separate from `slots`.**
- `wounds` (the weapon's bands): a map from body part name to a list of bands, each band `{ from, to, wound }` with `from` and `to` integers
  in 0..100, `from` not above `to`, and `wound` a wound type id. Bands for one part do not overlap. Absent = the item is not a weapon.
  An example:

  ```
  wounds:
    torso:
      - { from: 30, to: 50,  wound: scratch }
      - { from: 51, to: 70,  wound: gash }
      - { from: 71, to: 100, wound: nasty_slash }
    head:
      - { from: 51, to: 100, wound: gash }
  ```

  This sword inflicts nothing on a part it lists no bands for (the arm, say), and on the head nothing below 51.
- Whether an item is a weapon at all is whether it has wound bands; held items are the weapon candidates (Open point 5).
- Item templates (specs/ITEM_TEMPLATES.md) carry the same fields; `ToItem()` copies them like the other item properties. The website
  fields are card 6 (section 8, built).

### 7.4 Armor coverage versus Slots

**Slots stay exactly as they are**: free-text names that decide only **wear conflicts** (`WearCommand` refuses an item when a worn item has
any of the same slot names). Coverage is **separate**: `covers` says which body parts an item protects and plays no part in wear
conflicts; `slots` play no part in armor. The reason: a shirt in slot `torso` and a breastplate in slot `torso armor` are different slots
and can be worn together, and both cover the torso, so both armor values count there (Example B). An item may have slots and no
coverage (a ring), or coverage and no slots. Neither is derived from the other.

## 8. The wound library on the website and in Mongo

- **Storage.** Mongo collection `wound_type` (7.1), with a repository (`IWoundTypeRepository`, an in-memory fake in tests), like the
  other libraries.
- **Seeding.** **(chosen)** The four starting types are an embedded file in the repo (`MUD.Core/Wounds/wound-types.json`), never overwriting
  later edits, so the owner's website edits survive restarts. **Built (a decision of card 2):** it follows the seed maps (`SeedMapSeeder`), not the
  terrain library: at each start every type of the file that has no record with its id is inserted, and an existing record is never touched. The
  terrain library seeds only a fresh install (a meta document); the per-record rule was taken because the wound types are a handful of records the
  owner edits, so a seed map style "insert what is missing" is idempotent without a meta document. A type the owner deletes comes back at the
  next start. The core reads the library into a snapshot (`WoundLibrary`) at start and on `Refresh()`. **Built (card 5):** the Admin API calls below
  call `Refresh()` after a create, update or delete, so a website edit takes effect in the game without a restart.
- **Website (card 5, built).** The owner edits wound types on the website: a list page, create, edit and delete of a wound type, with the fields
  of 7.1 (id fixed after creation; the per-heartbeat wound chosen from the existing types). The pages follow the website UI guidelines
  (specs/WEB_BLAZOR.md and the standing owner rules: pinned Save bar, save returns to the parent list, native `<select>` for choosing
  an existing record, collapsible sections). The admin calls need a creator or admin, audited first, as for the other libraries
  (card 5 follows the existing Admin API pattern).
  **Built (card 5):** the Admin API `ListWoundTypes`, `GetWoundType`, `CreateWoundType`, `UpdateWoundType`, `DeleteWoundType` (specs/ADMIN_API.md
  "Wound types") and the pages `/creator/wound-types` (list with a live filter over id and name) and `/creator/wound-types/edit` (specs/WEB.md
  "Wound types pages"), with a menu entry **Wound types** in the Creator section next to Behaviors and Commands. Decisions of card 5:
  the id is typed once (lowercase letters, digits, `_`, at most 64) and then read-only; the name is required, at most 64 characters; each effect is
  a whole number from -32768 to 32767 (the stored `short`); the duration is a whole number of 1 or more; the per-heartbeat wound is a native
  `<select>` of the other types (a type cannot name itself), and core refuses an id that is not a type of the library; the four texts are trimmed
  and may be empty. A seeded default that was edited stays edited because the seeder never overwrites an existing record (section 8 above); an edit
  raises `version` by 1.
  **Delete (settles Open point 7 for the types and the item templates):** a type is refused, with the names of the users in the message, while
  another wound type names it as its per-heartbeat wound (listed as `wound type <id>`) or an item template's wound bands name it (listed as
  `item template <id>`). Nothing else is scanned: weapons that are already items in rooms, on players or in NPC inventories, and wounds of this type
  already on livings, are not looked at (a wound whose type is missing is removed without a message, section 5).
- **Item fields (card 6, built).** The item template edit page (`/creator/items/edit`) has an **Armor** section, shown only while the template is
  wearable (armor value as a number field, 0 or more; a checkbox for each of the eight body parts for covers), and a **Weapon wounds** section for
  every template (a list of bands; each row has a body part `<select>` with `any` and the eight parts, a first and a last roll, and a wound type
  `<select>` filled from the wound library via `ListWoundTypes`; Add wound band and Remove band buttons). They round trip through the
  `armor`, `covers` and `wound_bands` fields of `ItemTemplateRecord` (specs/ADMIN_API.md). Decisions of card 6: a new band starts as `any`, 0 to
  100 and the first type of the library; the order of the rows is kept (the first matching band wins); a band whose wound type is not in the library
  (core does not check it when storing) stays selected and is labelled "(not in the library)"; when the wound library cannot be read the page still
  loads and the selects offer only the types already on bands; armor and covers are not sent, and their problems not judged, while the template is
  not wearable (as core does not store them then); the page shows the rules' sentences before sending (`Armor: ...`, `Covers: ...`,
  `Wound band N: ...` on the row and in the list at the top) and core's own `Armor`, `Covers` and `WoundBands` field errors the same way.
- Out of this scope: nothing about who may use which wound type; the delete check is the one described above and no more.

## 9. Fight rounds, simultaneity, unarmed attacks

Fights themselves (the `Fight` concept, `attack`, `yield`, the counter and the silent state when the two are in different rooms) are as
in specs/COMBAT.md and do not change.

1. **A round.** Every `Combat.HeartbeatsPerRound` heartbeats (3), each fight whose two are in the same room has a round (the existing
   counter). In a round **both fighters attack in the same round**: each runs the roll procedure of section 6 against the other (a dual wielder runs it twice, once per held weapon: specs/COMBAT.md, specs/SKILLS.md 3.7). The
   wounds either one inflicts are **applied only after both have resolved**, so a fighter who is dealt a deadly wound still attacks
   in that round, and **both can die in the same round**. The order of the two attacks does not matter to the result.
2. **No weapon held (revised 2026-12-18, card t_81fa50ab).** A fighter that holds no weapon attacks with its **innate weapons**, one attack
   each (specs/COMBAT.md "Innate weapons"). An innate weapon has wound bands like a weapon (7.3) and its own damage skill; the default pair is
   a `fist` (band: 30-100 `bruise`) and a `foot` (30-70 `bruise`, 71-100 `contusion`), both blunt and never `crushed_ribs` or `pulverized`; an NPC
   template may list its own (a wolf's bite and claws). Earlier: no weapon inflicted no wound. Only a living whose innate list is empty still
   inflicts nothing (the attack reaches step 7 and ends with "wound nothing").
3. **No matching band.** A weapon with no band for the adjusted roll on the body part hit inflicts no wound.
4. A round replaces the existing "continues fighting" lines; the messages for a miss, a deflection and an inflicted wound are for card 3
   (the inflicted ones come from the wound type, 7.1; Open point 6).

## 10. Death

1. **Health 0 is death.** When a living's derived Health is 0 (checked after a round's wounds are applied) it is dead.
2. **The dead flag.** The living stays where it is and carries a dead flag. It shows **(dead)** after its name **wherever a name is shown**.
3. **Fights end.** All the fights of a dead living end (`Combat.EndFightsOf`).
4. **Not attackable.** A dead living cannot be attacked: `attack` answers `<name> is already dead.`
5. **A player's death** creates a **corpse** item in the room the player is in.
6. **An NPC's death** removes the NPC and puts the corpse on the ground of its room.
7. **The corpse** is a simple item named corpse with no special properties.
8. **`raise <player>`** is a creator command. It removes the dead flag **and clears all the player's wounds**. This clearing is the
   concierge's reading, **not the owner's: flagged for the owner**. The reason: if only the flag were removed, the wounds that caused
   the death would still hold Health at 0 and the player would die again at once.
9. **Nothing else about death is decided**: no loss of items or experience, no respawn, and a dead player may still type commands.

## 10b. The combat round (card 3, built)

**Built** by card t_a9736984. Where it settles what the spec left open:

- `BodyPart` (MUD.Core/Fighting/BodyPart.cs) is the one home of the eight names and the weights of section 3. A part is picked with one dice
  call `Next(20)` (0..total weight - 1), the parts taking consecutive runs of that number in the order head, neck, torso, left arm, right arm,
  hands, legs, feet.
- `IDice.Next(max)` returns 0..max inclusive. A round asks, per attack: the roll `Next(100)`, then (not for a miss) the part `Next(20)`.
- `Fight.Resolve` (one attack, nothing changed) and `Blow.Apply` (the texts and the wound) are the round; `Combat.Heartbeat` calls both
  Resolves, then both Applies. The attacker of the fight resolves and applies first; the order does not change the result.
- Armor counts the worn items (`Living.WornItems`) whose `covers` list has the part; the deflection text names the one with the most armor.
- The weapon is the first entry of `HeldItems` whose item has wound bands (Open point 5 read as written in 5). Within the weapon, the first
  band in list order whose part is the part hit (or `any`) and whose range holds the adjusted roll. Bands for a specific part and `any` bands
  are not ranked against each other; list order decides.
- A band naming a wound type that is not in the library inflicts nothing, and the message is the no-wound one.
- The texts are in specs/COMBAT.md. Open point 6 (messages) is settled for miss, deflection and no wound as listed there; the
  wound type's inflicted messages are not used by a round.
- Item fields: section 7.3 as built is in specs/ITEM_TEMPLATES.md. Wound bands are stored as a **list of `{ part, from, to, wound }`**
  (with `part` a body part name or `any`), not the map of 7.3, so that an `any` entry fits; this is a decision of this card.
- Death after a round is card 4 (section 10c).

## 10c. Death (card 4, built)

**Built** by card t_a3ed3a82. Where it settles what section 10 left open:

- `Living.Dead` is a stored flag (`dead`, omitted when false; a stored living without it is alive), on players and NPCs.
- `Living.CheckDeath()` is the one place that decides death: a living that is not dead and whose derived Health is 0 dies. It is called
  from `Living.AgeWounds` (so after the wound clock, for players on their heartbeat and for NPCs on the world's) and from `Combat.Heartbeat`
  after both blows of a round are applied, for both defenders (both can die in one round). A dead living is never checked again.
- `Living.Die()`: sets the flag, tells the living `You have died.`, tells the rest of its room `<Name> dies.`, ends its fights
  (`Combat.EndFightsOf`, which goes through `Combat.End`), and puts the corpse in its room (a new `InventoryItem` with the short
  description `corpse` and nothing else), then saves the room state. A player stays where it is and keeps everything it carries, holds and wears.
- `NPC.Die()` (override): after the above, everything the NPC carries, holds and wears is added to the room's items after the corpse, its
  own lists are emptied, and the NPC leaves the room and the world through `NPC.RemoveFromWorld`. **The items-dropped rule is the concierge's
  reading, not an owner decision: flagged for the owner.** `NPC.RemoveFromWorld` now also calls `Combat.EndFightsOf` (the removal path
  COMBAT.md said was missing).
- `attack` on a dead living answers `<Name> is already dead.` and begins no fight. Nothing else is blocked for a dead living (it may move, say,
  attack others, and so on); Open point 9 is therefore settled as: a dead living may attack.
- `(dead)` follows the name wherever a living's name is shown, through `Living.DisplayName` (short description plus ` (dead)`), `SentenceDisplayName`
  and `DeadMark`: the room's occupant list and arrival message, `look at` a living, the leave message, `say`, `tell` (both lines), `chat`, `who`,
  `score`'s header, the actor and target names in `attack`, `yield` and the blow texts of a round, and the room messages of get, drop, eat,
  wear, wield, lower, remove and search. A player's name in `who`, `chat` and `score` is `PlayerName` plus ` (dead)`. The name in the `You tell <name>`
  line and in `condition` lines is not otherwise changed. Not marked: the `<Name> dies.` message (sent at the moment of death, so it is
  built before the mark can show; this is a decision of this card), the `wound` command's messages and the website.
- `raise <player>` (creator, `Commands/Creator/RaiseCommand.cs`): the player is an online player named exactly (ignoring case). Refused:
  no name (`Syntax: raise <player>`), an unknown player (`You cannot find '<name>'.`), a player who is not dead (`<Name> is not dead.`).
  Otherwise the dead flag is cleared and all the player's wounds are removed (so Health is full), the creator is told `You raise <Name>.` and
  the player `You are raised.`. It does not remove the corpse and does not save the player (the flag and wounds are stored with the next save).
- A dead player whose wounds heal stays dead until raised (Open point 11 settled as written).

## 11. Deferred (owner TODO)

Not now, by the owner's decision, to be returned to (a parked card exists):

1. **Skill and level in the hit roll**, for the attacker and for the defender.
2. **Using more than the first weapon**: dual wield, and the weapon choice.

## 11b. The commands of card 2 (built)

- `condition` (default command, `Commands/Living/ConditionCommand.cs`): lists the issuer's wounds in the order they were added, each as
  `  <name>: <time left> left`, the time in plain words from the heartbeats left at 2 seconds each ("30 seconds", "1 minute", "1 minute 30
  seconds"), under the header `Your condition:`. With none (or only wounds whose type is gone) it says `You have no wounds.` Status effects are
  not invented; the header will be extended when the first exists.
- `wound <living> <wound type>` (creator command, `Commands/Living/WoundCommand.cs`): puts a wound of the library, with its full duration, on a
  living in the room (hidden ones too, `me` for the creator) or on an online player named exactly, tells the creator `You give <name> a <wound
  type>.`, the one wounded the type's `inflictedTarget` text and the rest of the room the `inflictedRoom` text. The wound type is its id or its
  name, either of which may be several words; an unknown type is refused (`There is no wound type '<text>'.`) and so is an unknown living. The same
  type can be given again and stacks. It does not save the player: the wounds are stored with the next save.

## 11c. Damage types (card t_46fa41ca)

Owner request (2026-12-13): "Wounds should be associated with a damage type - just keep damage type a string for now though. Make at least 4 wounds
for each damage type. One very small, one that's small but a step up, one that is a serious wound that would probably kill if not treated, and one
catastrophic."

**The field.** Every wound type has `damageType` (stored field, `WoundType.DamageType`, admin `damage_type`): a plain string, stored lower case, letters,
digits and underscores, at most 30 characters, required. It is NOT an enum and there is no registry and no fixed list in code; the owner said keep it a
string for now. A record stored before the field existed reads as an empty string. Nothing in combat, `condition`, `score` or the weapon templates reads it.

**Which damage types (concierge's reading, the owner named no list).** The four damage skills of specs/SKILLS.md: `piercing`, `slashing`, `cleaving`,
`blunt`. `scratch`, `gash` and `nasty_slash` are `slashing` (very small, small, serious). `blood_loss` is `bleeding` (concierge's reading: it is only ever
applied by another wound, never by a weapon; **flagged for the owner**). The new secondary `internal_injury` is `blunt` (the same kind of reading as
`blood_loss` for the cleaving, piercing and slashing wounds, but its parent is blunt, so it carries its parent's type; flagged for the owner).

**The tiers.** The tier is NOT stored (the owner asked for no tier field): the tests name the four ids of each damage type (`WoundDamageTypeTests.Tiers`)
and assert each tier's numbers from the data. The table is the spec of those ids.

**Every number below is chosen, owner may change** (the owner gave no numbers; the existing `scratch`, `gash`, `nasty_slash` and `blood_loss` are
unchanged). The scale is 0..1000, durations are heartbeats (2 seconds each).

### The peak arithmetic

The stacking rule is section 5: each heartbeat a wound with a per-heartbeat type adds one wound of that type with its full duration, and the secondary is not
aged in the heartbeat it was added. A parent of duration D adds a secondary of duration S on each of its D heartbeats. The first secondary is removed in
heartbeat S + 1 (added in heartbeat 1, not aged then, aged in heartbeats 2..S+1), so while D >= S + 1 at most S secondaries are active at once, reached after
heartbeat S, and the parent is still present then. **Peak combined health loss = the parent's health + S x the secondary's health** (taken with the signs
dropped); fatigue and alacrity are not part of the peak. Here S = 15 for every secondary and D is 20 or 25, so the peak is reached with 15 secondaries.
The test `ThePeaks_ComputedFromTheData_ByTheRealWoundClock_AreTheOnesTheSpecTableStates` computes the peak with `Living.AddWound` and `Living.AgeWounds`
from the shipped data and checks it against this table.

Aims chosen from the owner's words: serious = peak 700 to 1000 ("would probably kill if not treated": nothing treats wounds yet, they only run out);
catastrophic = immediate loss near or above 800 and a peak above 1000 (kills quickly). Health 0 is death and a living starts with 1000.

### The table

| id | name | damage type | tier | health | fatigue | alacrity | duration | each heartbeat applies | peak health loss |
|---|---|---|---|---|---|---|---|---|---|
| `prick` | prick | piercing | very small | -15 | 0 | 0 | 10 | nothing | 15 |
| `puncture` | puncture | piercing | small | -100 | -40 | 0 | 40 | nothing | 100 |
| `deep_stab` | deep stab | piercing | serious | -350 | 0 | 0 | 20 | `blood_loss` | 350 + 15 x 30 = **800** |
| `impalement` | impalement | piercing | catastrophic | -850 | 0 | 0 | 25 | `blood_loss` | 850 + 15 x 30 = **1300** |
| `scratch` | scratch | slashing | very small | -10 | 0 | 0 | 15 | nothing | 10 |
| `gash` | gash | slashing | small | -100 | -50 | 0 | 45 | nothing | 100 |
| `nasty_slash` | nasty slash | slashing | serious | -300 | 0 | 0 | 20 | `blood_loss` | 300 + 15 x 30 = **750** |
| `savage_slash` | savage slash | slashing | catastrophic | -800 | 0 | 0 | 20 | `blood_loss` | 800 + 15 x 30 = **1250** |
| `chip` | chip | cleaving | very small | -20 | 0 | 0 | 10 | nothing | 20 |
| `chop` | chop | cleaving | small | -120 | -60 | 0 | 45 | nothing | 120 |
| `deep_chop` | deep chop | cleaving | serious | -400 | 0 | 0 | 20 | `blood_loss` | 400 + 15 x 30 = **850** |
| `cleave` | cleave | cleaving | catastrophic | -900 | 0 | 0 | 20 | `blood_loss` | 900 + 15 x 30 = **1350** |
| `bruise` | bruise | blunt | very small | -12 | 0 | 0 | 12 | nothing | 12 |
| `contusion` | contusion | blunt | small | -80 | -80 | -20 | 50 | nothing | 80 |
| `crushed_ribs` | crushed ribs | blunt | serious | -300 | -100 | -50 | 20 | `internal_injury` | 300 + 15 x 35 = **825** |
| `pulverized` | pulverized | blunt | catastrophic | -800 | -200 | -100 | 20 | `internal_injury` | 800 + 15 x 35 = **1325** |
| `blood_loss` | blood loss | bleeding | secondary (not a tier) | -30 | -40 | 0 | 15 | nothing | |
| `internal_injury` | internal injury | blunt | secondary (not a tier) | -35 | -50 | -10 | 15 | nothing | |

Every number in the table marked "chosen, owner may change" except the existing `scratch`, `gash`, `nasty_slash` and `blood_loss` (unchanged, section 2).
The blunt wounds hurt fatigue and alacrity more than health, as the owner's concierge suggested; the piercing, cleaving and slashing serious and
catastrophic wounds bleed through `blood_loss`; the blunt ones through the new `internal_injury`, which is blunt, never inflicted by a weapon band, and
applies nothing itself (so there is no chain or loop). The texts follow the existing style (`You gash {target}.` / `You are gashed!` / `{target} is gashed.` /
`Your gash heals.`); `blood_loss` and `internal_injury` have none, as they are added every heartbeat.

**`nasty_slash` is not changed**, although its peak (750, by the same arithmetic) is under the 1000 of a catastrophic wound; it is the owner's
original serious wound, and the new `savage_slash` is the catastrophic slashing one. The weapon templates (specs/ITEM_TEMPLATES.md) still name only
`scratch`, `gash` and `nasty_slash`: **none of the 13 new weapon wounds is inflicted by any weapon yet** (the card changes no weapon template).

### The shipped file, the seeder and the one-time backfill

`wound-types.json` carries `damageType` on all 18 types and the 14 new ones (13 new tiered wounds and `internal_injury`). `WoundTypeSeeder` inserts a type
only when its id has no record, so the 14 new types are inserted at the next start and the four live records stay as stored. Those four have no
`damageType`, so `WoundDamageTypeBackfill` (`MUD.Core/Wounds/WoundDamageTypeBackfill.cs`, called in `World` right after the seeder) sets ONLY
`damageType` on each stored wound type that has none, from the shipped file's value for that id, stamped `startup`, and touches nothing else (not the
version, numbers, name or texts: website edits stay). A stored type with no `damageType` and no entry in the shipped file gets nothing and is logged.
It is idempotent (a record that has a damage type is not touched). **It is a one-time step: a later card deletes the class and its line in `World`** once
every live record has a damage type. A type created on the website must have a damage type (required), so no new record lacks one.

## 11d. Burn wounds, damage type fire (card t_609d18b6)

Owner (2026-12-17): Fire Arrow "if it hits, apply a burn wound"; the card asked for the same four tiers as the other damage types. A fifth damage type `fire` is added the way section 11c added the first four: in `wound-types.json`, inserted by `WoundTypeSeeder` for any id with no record (existing records are never touched, so the live database gets the new ones at the next start); every new type carries `damageType`, so `WoundDamageTypeBackfill` has nothing to do for them. The ids are those COMBAT.md proposed for the burn. **Every number is chosen, owner may change**; they copy the piercing tiers.

| id | name | damage type | tier | health | fatigue | alacrity | duration | each heartbeat applies | peak health loss |
|---|---|---|---|---|---|---|---|---|---|
| `singe` | singe | fire | very small | -15 | 0 | 0 | 10 | nothing | 15 |
| `burn` | burn | fire | small | -100 | -40 | 0 | 40 | nothing | 100 |
| `deep_burn` | deep burn | fire | serious | -350 | 0 | 0 | 20 | `scorching` | 350 + 15 x 30 = **800** |
| `immolation` | immolation | fire | catastrophic | -850 | 0 | 0 | 25 | `scorching` | 850 + 15 x 30 = **1300** |
| `scorching` | scorching | fire | secondary (not a tier) | -30 | -40 | 0 | 15 | nothing | |

`scorching` is chosen: the serious and catastrophic wounds need a per-heartbeat wound to reach the 700..1000 and over-1000 peaks of 11c (the same arithmetic), `blood_loss` is bleeding and would be wrong for a burn, so a fire secondary with the numbers of `blood_loss` is added; like `blood_loss` it has no texts and is never inflicted by a weapon band or spell. Texts follow the existing style (`You burn {target}.` / `You are burned!` / `{target} is burned.` / `Your burn heals.`). The shipped file now holds 23 types. Fire Arrow (specs/SPELLS.md 9.1) is the only thing that inflicts them; `condition`, `score` and weapon templates are unchanged.

## 12. Open points

Unclear in the owner's words; nothing here is decided and the build cards should not guess silently.

1. **Stored vitals.** *Settled by card 2:* the stored fields are ignored on read and removed on the next write (section 4).
2. **Fatigue and alacrity at 0.** specs/LIVING_STATS.md describes UNCONSCIOUS, EXHAUSTED and STUNNED for these values at 0. The owner
   did not say they now take effect; they are not part of this spec.
3. **Editing a wound type** changes wounds already on livings, since a wound stores only type and remaining time. Intended?
4. **Wounds on NPCs and offline players.** The heartbeat reaches only players. Do the wounds of a player who is not logged in age?
   (As stated they are stored with remaining heartbeats, so they would not.) How the NPC clock runs is for card 2.
5. **"The first weapon".** Since specs/ITEM_KINDS.md: the first entry of `HeldItems` that is a `Weapon` (only a Weapon has wound bands; a Shield, a Torch or a Wand is skipped; revised 2026-12-15: the class `Holdable` is gone, and `Weapon`, `Shield`, `Wand` and `Torch` implement the interface `IHoldable`, specs/ITEM_KINDS.md). Earlier it was read as the first held item with wound bands; the owner may mean the first held item at all
   (so a held lantern means no weapon). Weapons that are worn rather than held are not considered.
6. **Messages** for a miss, a deflection, a round with no wound and for a death are not decided (only the per-type wound messages are
   offered, 7.1).
7. **Deleting a wound type** that weapons, wounds or other types still name. *Settled by card 5 as the owner asked it:* refused, naming the other
   wound types and the item templates that use it (section 8). Items already stored and wounds already on livings are not checked.
8. **Maximum armor and band values** (the range of `armor`; whether a band may use values outside 30..100) are not limited here.
9. **Does a dead living still attack or take part in rounds?** Its fights end (section 10), so no round runs; whether a dead living
   may start one with `attack` is not decided (a dead living cannot be attacked, which says nothing of attacking).
10. **A corpse's contents.** The corpse has no special properties; what becomes of a dead player's carried, held and worn items and of
    an NPC's belongings is not decided.
11. **A dead player whose wounds heal** (health would rise above 0) stays dead until `raise`, as the dead flag is separate from the vitals.
    The owner did not say.
12. **Which body part names a weapon must list**: a weapon that lists only some parts never wounds on the others (section 7.3). A
    default band set for "any part" would be a convenience the owner did not ask for.
