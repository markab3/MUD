# Spells

**Status: the framework is built (card t_967a5834); the first two spells, Fire Arrow and Nebulosity, are built (card t_609d18b6, section 9).** Spells are defined in code, not in the
database, and there is no website editor for them. Spell SKILLS are not built (owner unsure: left out). Combat interplay is only the effect API
(section 3.5); stances are not built.

Standing rule for this document: **(owner)** marks what the owner decided on 2026-12-17; **(chosen)** marks what the card had to decide because the owner
did not say. Read specs/SKILLS.md (mastery, section 4), specs/WOUNDS.md (derived Alacrity) and specs/COMBAT.md alongside.

## 1. The Spell class (`MUD.Core/Spells/`)

`Spell` is an abstract class **(owner)**. A subclass declares:

| Member | Meaning |
|---|---|
| `Key` | unique among spells **(owner)**; also the mastery key, so it has the form of specs/SKILLS.md 4.1 (`^[a-z0-9]+(-[a-z0-9]+)*$`, at most 40 characters) **(chosen: the form)**, e.g. `fire-arrow`. It is what `KnownSpells`, a book and a template hold |
| `DisplayName` | the name typed after `cast` and shown by `spells`, e.g. `Fire Arrow`; matched ignoring case **(chosen)** |
| `BaseCost`, `MinimumCost`, `MaximumCost` | the alacrity costs: the base is the cost at mastery 0 before the clamp. The parent class owns the range **(owner)** |
| `TargetRule` | `None`, `Living` or `Item` (section 2) **(owner: none, one living, an item)** |
| `Components` | list of `SpellComponent(TemplateKey, Consumed)` (section 4); empty by default |
| `Steps` | ordered list of `SpellStep(CasterMessage, RoomMessage, DelayBeats)` (section 3.2) |
| `Effect(caster, target)` | abstract; runs after the last step |

**The cost for a mastery score** `CostFor(mastery)` **(owner's curve)**: `BaseCost x (1 - 0.5 x mastery / 1000)`, then
1. rounded to the nearest whole number, halves away from zero **(chosen)**: base 100 at mastery 30 gives 98.5, so 99;
2. **clamped: the result is never below `MinimumCost` and never above `MaximumCost`** (`Math.Max(Minimum, Math.Min(Maximum, cost))`), whatever the base and the mastery.
A mastery outside 0..1000 is read as the nearest edge **(chosen)**. At mastery 0 the cost is the base (within the range); at 1000 it is half the base (within the range).

`SpellLibrary` (`MUD.Core/Spells/SpellLibrary.cs`) is the registry, like `WoundLibrary`: the world builds it once at start (`World.Spells`) and only reads it.
Code-defined spells are registered in ONE place, the private list `SpellLibrary.CodeDefined()` (Fire Arrow and Nebulosity, section 9). Two spells with one key make the
constructor throw `ArgumentException` **(owner: keys are unique)**; the constructor also takes a list, which the tests use for their test doubles.

## 2. Target rules

- `None`: no target; anything typed after the spell name is ignored **(chosen)**.
- `Living`: `at <target>` names a living in the caster's room whom the caster can see (the matching of `Living.MatchObjects`: handles, adjectives, ordinals).
- `Item`: `at <target>` names an item on the caster's person or lying in the caster's room **(chosen: both places)**.

## 3. Casting

### 3.1 The `cast` command (`Commands/Living/CastCommand.cs`, a default command, so players and NPCs use the same one **(owner)**)

`cast <spell name> [at <target>]`. The spell is the **longest known spell name that starts the words** **(owner)**: with `Test Bolt` and `Test Bolt Storm`
known, `cast test bolt storm` casts the storm. Only spells the caster knows are looked at. What is left must be nothing or `at <target>`. The checks run in this
order and each refusal has its own sentence; **a refusal spends nothing**:

| Refusal | Sentence |
|---|---|
| nothing typed | `Cast what? Syntax: cast <spell name> [at <target>]` |
| no known spell starts the words (a spell the world has but the caster lacks too) | `You don't know a spell called <the words typed>.` |
| already casting | `You are already casting <name>.` **(chosen)** |
| a `Living` or `Item` spell without a target | `Cast <name> at whom?` / `Cast <name> at what?` plus the syntax line |
| the target is not here | `You don't see any <typed target> here.` |
| a component is not on the person | `You lack a component for <name>: <template key>.` |
| too little alacrity | `You can't seem to focus on this spell right now.` **(owner, exact)** |

"Too little" means the caster's current `Alacrity` is below the cost for their mastery of the spell **(chosen reading)**.

### 3.2 Alacrity, steps and the busy caster

- **Alacrity is spent at the start** **(owner)**, after every check. Alacrity was derived only (MaxAlacrity minus wound effects); spending needs a stored amount,
  so `Living.AlacritySpent` **(chosen name)** is stored as `alacritySpent` (omitted at 0) and the derived `Alacrity` is `max(0, MaxAlacrity - wound effects - AlacritySpent)`.
  It comes back **10 per heartbeat** (`CastingState.AlacrityRecoveredPerHeartbeat`, **chosen**; the owner gave no recovery rate), on the wound clock (section 3.4).
- **Steps** **(owner)**: each step has a message to the caster, a message to the others in the room (the caster is excluded) and a delay in heartbeats. The
  step is shown when its delay has passed counted from the previous step (from the start of the cast for the first step); delay 0 shows it at once, so a first
  step with delay 0 is shown by the `cast` command itself. `{caster}` (the caster's name, capitalised) and `{target}` (the target's name) in a text are filled when shown **(chosen)**;
  an empty text is not sent. The effect runs when the last step has been shown; a spell with no steps runs its effect at once.
- **The caster is busy until the steps finish** **(owner)**: `Living.Casting` holds the cast in progress, and a second `cast` is refused meanwhile (3.1). **(chosen reading of "busy")**: other
  commands still run, because the owner's rule that moving or holding something interrupts the cast needs those commands to run; the command queue's busy timer (`NextActionAt`) is not used.
- **Mastery rises by 5 per finished cast** (`Spell.MasteryGainPerCast`, **chosen**: 200 casts reach 1000). It is added after the effect, through the existing
  `MasteryScores.Add` (clamped at 1000). An interrupted cast adds nothing.

### 3.3 Interruption **(owner)**

A cast ends at once, with `Your <name> spell is interrupted because <reason>.` to the caster, when the caster:
- **moves** to another room (`Living.CommitMove`, the one place a move happens: `... because you moved.`);
- **picks something up**: `get` (from the room or out of a container) that took something (`... because you picked something up.`);
- **wields** something: `wield` / `hold` that held an item (`... because you took hold of something.`).

**Nothing is refunded** **(chosen)**: the alacrity stays spent, and because the components are taken only when the last step has run (section 4) none was taken. The effect
does not run and the mastery does not rise. An interruption with no cast in progress says nothing. Anything else (dropping, wearing, being hit) does not interrupt: the owner named only holding and moving.
Any move goes through `CommitMove`, so a living moved by someone else (`trans`) is interrupted too (a consequence of there being one move path, not a separate rule).

### 3.4 The clock

A player's `DoHeartbeat` calls `CastState.AgeAlacrity` and `CastState.AgeCasting` (`CastingState`, the casting state the living holds) after the modifiers. An NPC is not visited by the world's heartbeat, so an NPC that is casting or has spent alacrity is
tracked in `World.WoundedNpcs` (`CastingState.SpendAlacrity` and `BeginCasting` track it) and its `Heartbeat` calls the same two methods; the NPC leaves the set when it has no wounds,
no modifiers, no spent alacrity and no cast **(chosen: the set is the one list of NPCs with something to age, the name is older than this use)**.

### 3.5 The effect API

`Spell.Effect(Living caster, GameObject target)` is all a spell gets; it may use anything on `Living` (wounds, `AddSkillModifier`, ...). The framework adds nothing for combat (no roll,
no stances) **(owner: not required)**.

## 4. Components **(owner)**

A `SpellComponent` is the id of an item template (`InventoryItem.TemplateId`, the template the item was copied from) and a flag `Consumed`. The caster needs, for each component, an
item with that `TemplateId` on the person (carried, held or worn) **(chosen: on the person; a pouch's contents are not)**; the check is made before alacrity is spent. A consumed component is taken
(`Living.RemoveFromPerson`, one item per component) **when the last step has run** (just before the effect). A component that is not consumed stays. An item that is no longer there at the end
is not replaced and does not stop the effect **(chosen)**.

## 5. Knowing spells and teaching

- **`Living.KnownSpells`** (string array of spell keys, in the order learned **(owner: like KnownCommands)**). Stored with the living as `knownSpells`, omitted when empty; a stored
  document without it loads empty. `Spell.TeachTo(living)` appends and says false for a repeat. A key the world has no spell for stays in the list and is ignored by `cast` and `spells` **(chosen)**.
- **Mastery** of a spell is the existing mastery score (specs/SKILLS.md section 4) keyed by the spell key.
- **`teach <player> <word>`** teaches a spell as well as a command. **How it tells them apart (chosen):** a word that is a learned command teaches the command (as before, so a command wins if a
  word were both); otherwise a word that is the key of a registered spell teaches the spell (`You have learned the <name> spell.` / `already knows the <key> spell.`); otherwise `There is no learned command called <word>.` as before.
  The help text says so.
- **`spells`** (`Commands/Living/SpellsCommand.cs`, default, like `skills`) lists the known spells that exist, `  <name>: <score>/1000` or `mastered` at 1000, under `Spells you know`; none: `You know no spells.`
- The website's player editor and the player admin API do **not** edit `KnownSpells` in this card (the card names the NPC template editor only); use `teach`, a book or `tweak`.

### 5.1 NPCs and NPC templates

NPCs know spells the same way and cast with the same command **(owner)**. An NPC template has an optional list `knownSpells` (`NpcTemplate.KnownSpells`; omitted when empty, an empty list reads as not set, as `innateWeapons`):
copied to the NPC by `ToNpc`; YAML `knownSpells: ["fire-arrow"]` in the `npcs:` list of an area file (importer and exporter, specs/ROOM_FILES.md 4.7); admin API `NpcTemplateRecord.known_spells = 20`
(additive; keys trimmed and lower-cased, blanks and repeats dropped, order kept; each key only checked for its FORM, `NpcTemplateRules.CheckSpellKey`, error on field `KnownSpells`, not against the library: the website does not have the code-defined list **(chosen)**;
a change is audited as the field `knownSpells`). The NPC template editor has a collapsible **Known spells** section: a plain text list, one key per line, like Known commands on the player editor.

## 6. Books **(shapes chosen)**

`Book` (`MUD.Core/GameObjects/Book.cs`) is a new item class, kind word `book`, **not a container** (`IContainer` is not used). It holds `Spells`, a list of spell keys (stored as `spells`, omitted when empty).
It is not holdable, wearable or usable.

- **`read <book>`** (`Commands/Living/ReadCommand.cs`, default; there was no `read` command before) finds a book on the person (matching as `wield` does) and teaches each spell in it that the reader does not know
  and that the world has: `You read a <book> and learn <names>.`; nothing new: `You read a <book> but learn nothing new.`; no book: `You aren't carrying any <what> to read.`; nothing typed: `Read what? Syntax: read <book>`.
  Each spell is learned once (a repeat read learns nothing); the book is **not** used up; a player is saved.
- **Not an item template kind yet** **(chosen)**: an item template has no field for the keys, and "no website editor" was the owner's. `InventoryItem.Kinds` and the website's kind list are unchanged, so a book can be
  made in code or stored directly until a later card adds a template field. This is a gap to settle with the owner.
- The existing knowledge items (specs/SKILLS.md section 5) are unchanged.

## 7. What is not built

- Any spell other than Fire Arrow and Nebulosity. No book or teacher for them: nobody knows them until taught (section 9).
- Spell skills, stances, a combat roll for spells, spell failure chances, spell range, cooldowns.
- A website editor for spells, books as item templates, `KnownSpells` on the player editor and admin API, teaching in a room by an NPC.
- Real alacrity effects at 0 (STUNNED, specs/LIVING_STATS.md): nothing yet stops an action when Alacrity is 0 other than `cast` itself.

## 8. Tests

`MUD.Tests/SpellTests.cs`: the cost curve and the clamp at both ends, rounding, duplicate keys; each refusal; steps with caster and room messages and the effect after the last; spent alacrity and its return;
longest name; interruption by moving, by `get` and by `wield`, with nothing refunded and no component taken; consumed and kept components; `teach` (a spell and a command); a book (once, not used up, not a container);
`spells`; an NPC casting through the same command on the wound clock; mastery gain; the stored shape of `knownSpells`, `alacritySpent` and a book; an NPC template with `knownSpells` (document, `ToNpc`, YAML parse).
`MUD.Tests/NpcTemplateTests.cs` (admin API) and `MUD.Web.Tests/.../NpcTemplateEditTests.cs` (the editor). The spells in these tests are test doubles; the two real ones are tested in `FireSpellTests.cs` (section 9).

## 9. The first two spells (card t_609d18b6)

Owner (2026-12-17): "Fire Arrow - shoots an arrow of fire at a target. Syntax: cast fire arrow at wolf. If it hits, apply a burn wound." "Nebulosity - makes the caster difficult to see and therefore hit. Apply a temporary bonus to your dodging skill level." Both are registered in `SpellLibrary.CodeDefined()`. **Nobody knows them by default and there is no book or teacher**; teach one with the creator command `teach <player> fire-arrow` (the key, section 5), or `tweak`, or the NPC template's `knownSpells` (editor or YAML). Everything below not marked **(owner)** is **(chosen)**.

### 9.1 Fire Arrow (`MUD.Core/Spells/FireArrow.cs`, key `fire-arrow`)
- Target rule `Living` **(owner: a target)**; no components. Alacrity base 150, range 75..150. Steps: now `You hold out a hand and flame gathers in your palm.` / `{caster} holds out a hand and flame gathers in it.`; one heartbeat later `The flame stretches into an arrow aimed at {target}.` / `The flame in {caster}'s hand stretches into an arrow.`
- **Effect: one attack resolved by the existing `Fight`** (`new Fight(caster, target).Resolve(caster, dice, " with a fire arrow", bands)`; the attack that was private in `Fight` is made public, the roll is not copied): the dice are `World.Combat.Dice`; the net roll (roll `Next(99)` plus an offence of 0, minus the target's stance defence; spell skills are deferred) below the miss line 20 misses (`You miss wolf with a fire arrow.`); a random body part; the net roll picks the wound from the **spell's own bands** (any part): 20-44 `singe`, 45-74 `burn`, 75-94 `deep_burn`, 95-100 `immolation`; then each worn armor item covering the part saves with its armor value minus the spell's penetration of 60 (COMBAT.md R4, R6) (the four burn tiers, specs/WOUNDS.md 11d). The texts are the blow texts of Fight (`You inflict a burn on wolf's arm with a fire arrow.`). **(owner: "if it hits, apply a burn wound")**
- **The target's defence is NOT factored in**: the owner said defence is to factor in for attacks, but stances are not built, so nothing defensive applies (no dodging, parrying or shield, and the caster's own skill is not in the roll either; spell skills are not built). Armor works because `Fight` already does it. Fire is therefore a bare roll today; flagged for the owner.
- The spell does not start a fight and does not check that the target is still in the room when the effect runs (the framework resolves the target when `cast` starts; section 3.5). If the target has left, the attack is still resolved against it. Flagged, not fixed.

### 9.2 Nebulosity (`MUD.Core/Spells/Nebulosity.cs`, key `nebulosity`)
- Target rule `None` **(owner: the caster)**; anything typed after the name is ignored (section 2). No components. Alacrity base 100, range 50..100. Steps: now `You murmur a word and a pale mist begins to rise about you.` / `{caster} murmurs a word and a pale mist begins to rise.`; one heartbeat later `The mist thickens until you are hard to see.` / `The mist thickens until {caster} is hard to see.`
- **Effect:** `caster.AddSkillModifier("Nebulosity", Skill.Dodging, 100, 60)` (specs/SKILLS.md 3.8): **+100 to the dodging level for 60 heartbeats** (about two minutes), the amounts being `Nebulosity.DodgingBonus` and `DurationBeats`. **(owner: a temporary bonus to dodging)**; the amount and duration are chosen. A second cast adds a second modifier (modifiers stack, 3.8), so the bonus stacks. No message when it ends. Nothing reads the dodging level in combat yet (stances are not built), so for now it shows in `skills` only.

### 9.3 Tests
`MUD.Tests/FireSpellTests.cs` (fixed dice, fake clock, through the `cast` command): the registry; nobody knows them by default; Fire Arrow's refusals, cost, steps, miss, a wound at each tier edge, armor lowering and deflecting, an NPC caster; Nebulosity raising the effective dodging (the stored level unchanged), expiring after 60 heartbeats, an NPC caster; the seeder adding the burn wounds and leaving existing records alone.
