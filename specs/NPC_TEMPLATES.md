# NPC templates

Status: a data library and a placeholder website page. The one thing that reads an NPC template is the creator command `clone npc` ("Spawning" below).

The owner's area model: areas have terrain types, item templates, rooms, and NPC templates. This card adds the NPC template entity,
its admin API and a read-only placeholder page. The editor is a later card.

## Entity

Collection `npc_template` (entity `MUD.Core/NpcTemplates/NpcTemplate.cs`, repository `MUD.Core/Repositories/NpcTemplateRepository.cs`, `NpcTemplateRules.cs`). Built by copying the item template pattern
(`specs/ITEM_TEMPLATES.md`).

| field | rule |
|---|---|
| `_id` (id) | `<area>.<local>`; area prefix grammar, then `^[a-z0-9_]+$`; the area must have an area record; immutable |
| `area` | must equal the id prefix |
| `version` | 1 on create, +1 on every update that changes something; read-only for callers |
| `short`, `long` | the room text rules (`RoomRules.CheckShort`, `CheckLong`) |
| `handles`, `adjectives`, `plurals` | null-safe lists (null = empty, stored as empty), words, at most 32 each, no repeats |
| `maxHealth`, `maxStamina`, `maxAlacrity` | optional integer, 0-1000 (Living default 1000) |
| `experience` | optional long, 0 or more (Living default 0) |
| `strength`, `dexterity`, `intelligence`, `wisdom`, `constitution`, `charisma` | optional integer, 0-255 (Living default 10) |
| `knownSpells` | optional list of spell keys (specs/SPELLS.md 5.1): copied to the NPC's `KnownSpells` by `ToNpc`. An empty list is not stored. Each key is only checked for its form (`NpcTemplateRules.CheckSpellKey`), not against the spell library; `INVALID` on field `KnownSpells`. |
| `stance` | optional starting stance: `dodge`, `parry` or `block` (any case on input, stored lower-case; specs/COMBAT.md R2). Not set = dodge. `dodge` is the default and is not stored (as a living omits it), so an explicit `dodge` reads as not set. `ToNpc` sets the NPC's stored stance (`Living.Stance`, the same `stance` a `stance` command sets), so `clone npc` carries it; the fallback to dodge when no Shield / Weapon is held stays as COMBAT.md R2 says (checked at each attack, the stored stance is not changed). `INVALID` on field `Stance`, "Stance must be dodge, parry or block."; a change is audited as the field `stance`. |
| `innateWeapons` | optional list of `{ name, damage, woundBands }` (`MUD.Core.Fighting.InnateWeapon`, specs/COMBAT.md "Innate weapons"): the NPC's own weapons, one attack each per round while it holds no weapon. When set it REPLACES the default fist and foot; an empty list is not stored (it reads as not set). A weapon needs a name, a `damage` of piercing, slashing, cleaving or blunt, and bands as a weapon's (`WoundBand.Check`); `INVALID` on field `InnateWeapons`, "Innate weapon N: ..." (the wound type id is not checked, as for item templates). `ToNpc` copies the list to the NPC; `clone npc` therefore carries it. |

A stat that is not set is not stored and is not on the wire (`optional` in the proto). Not set means "the default of `Living` applies when
something later uses the template"; the defaults are `NpcTemplateRules.Default*`. 0 is a value, not "not set". The bounds equal those of
`Living` (vitals 0-1000, ability scores byte, experience >= 0); a test pins them to `Living`'s constants.

## Spawning (`clone`)

The creator command `clone` (`MUD.Core/Commands/Creator/CloneCommand.cs`, still one command) makes an NPC from a template:

- `clone npc <id>` makes an NPC. `clone item <id>` is the explicit item form (`specs/ITEM_TEMPLATES.md`). `clone <id>` keeps cloning an item
  template; with no prefix the id is looked up in both libraries: only an item template has it -> the item; only an NPC template has it ->
  the NPC; both -> nothing happens and the creator is told `Both an item template and an NPC template have that id. Use clone item <id> or
  clone npc <id>.`; neither -> `No such item or NPC template.` (`clone item <id>` says `No such item template.`, `clone npc <id>` says
  `No such NPC template.`). A library that cannot be read is reported without details (`The NPC template library could not be read (...)`);
  a bare id reads the item library first, then the NPC library, and stops at the first failure.
- The NPC is made by `NpcTemplate.ToNpc(World)` (beside `ItemTemplate.ToItem()`) and placed in the creator's current room through
  `Room.EnterRoom`, so every occupant rule applies (`look` lists it, `look <handle>` finds it). A creator who is in no room is told `You are
  not anywhere to put it.` and nothing is made (an item clone does not need a room).
- The NPC gets the template's short, long, handles, adjectives and plurals; max health, stamina and alacrity, experience and the six ability
  scores where the template sets them, the `Living` defaults (`NpcTemplateRules.Default*`) where it does not (0 is a value). Current health,
  stamina and alacrity start at their maxima. It has no inventory, no behaviors and no components. `Living` still clamps a maximum to
  1..1000, so a template maximum of 0 gives 1.
- The NPC records `templateId` and `templateVersion` (fields of `NPC`, like `InventoryItem`). Nothing reads them yet. Copy, not link: a later
  change to the template does not change an NPC that exists.
- Messages: the creator sees `You clone <a short> (<id>, version N).`; the room (the creator included) sees `<Short> appears.`
- **Runtime only.** A spawned NPC is not stored anywhere. A core restart removes every spawned NPC. There is no respawn. Two spawns of one
  template are two NPCs with different generated ids.
- **Removal.** `NPC.RemoveFromWorld(message)` is the one path: the NPC leaves its room (`Room.ExitRoom`, which tells the room), is dropped from
  the heartbeat index and no longer has a room. Nothing calls it yet; a future `dismiss` command and the combat card's fight cleanup share it.
  Before this, nothing removed a non-player from `Room.Occupants` (only players leave through `World.RemovePlayer`). An NPC is referenced only
  by its room's occupant list (and the heartbeat index if it ever carries a heartbeat entry; it cannot now), so it does not stop a shutdown.

## Deliberately missing

None of the following exists, and none is to be added without the owner's decisions below:

- AI and behaviors (a template has no behavior list, unlike item templates; a spawned NPC has none)
- inventory and equipment, loot
- dialogue
- respawn, and any other way to spawn (room list, area table, timer): only the creator's `clone npc`
- persistence of a spawned NPC (a restart removes it)
- a command that removes a spawned NPC (`RemoveFromWorld` exists, nothing calls it)
- current values (health, stamina, alacrity) on a template: a template holds maxima only
- delete protection by references: nothing references an NPC template yet (spawned NPCs hold an id only for the future), so a delete is never
  refused for use. An area that still has NPC templates cannot be deleted (the area delete counts them, see `specs/ADMIN_API.md` "Areas").

## Open questions for the owner

1. **Spawn rules.** `clone npc` spawns by hand. What else spawns an NPC from a template: a room list, an area table, a timer? How many, how often, what happens on death? How is a spawned NPC removed (a `dismiss` command?)
2. **AI and behaviors.** Do NPC templates carry behavior entries the way item templates do (`BehaviorRef` with hooks), or something else? Which hooks exist for NPCs?
3. **Equipment and inventory.** Do NPCs start with items, by item template id? Loot on death?
4. **How rooms reference a template.** A field on the room, a spawn table owned by the area, or the spawner above? This decides what a delete of a template must refuse.
5. **How templates map to the `NPC` class.** One class for all NPCs with the template as data, or subclasses per template. (Now: one class, a copy of the template, plus a remembered `templateId` and `templateVersion`.)
6. **Stats beyond the six abilities.** Race, class, level, alignment, skills: wanted on a template?
7. **Copy or link.** When a template changes, do spawned NPCs follow it?

## Admin API and website

Backend: `specs/ADMIN_API.md` "NPC templates". Pages: `specs/WEB.md` "NPC templates page (`/creator/npcs`)" (the list, with links to create and edit) and "NPC template edit page (`/creator/npcs/edit`)" (all the fields above and the collapsible Innate weapons section). Area files: `npcs:` list, `specs/ROOM_FILES.md` 4.7 (import and export).

## The default area's templates

`MUD.Main/Content/default.yaml` carries an `npcs:` list, so three templates exist in area `default` after the startup import (`default.dire_wolf`, `default.giant_rat`, `default.goblin_scout`). Nothing places them in a room; spawn them with `clone npc`. Values are chosen (COMBAT.md R5/R6 rows scaled to the creature; a wound id is one of `wound-types.json`):

| template | health | innate weapons (miss line / penetration, bands) | stance |
|---|---|---|---|
| dire wolf (large wolf) | 800 | `bite` piercing 35 / 20: 45-64 `puncture`, 65-100 `deep_stab` (serious, no impalement); `claws` slashing 25 / 5: 25-59 `scratch`, 60-94 `gash`, 95-100 `nasty_slash` | dodge |
| giant rat (small) | 250 | `bite` piercing 40 / 0: 50-84 `prick`, 85-100 `puncture` (lowest tiers only) | dodge |
| goblin scout (humanoid) | 450 | none: keeps the default fist and foot (chosen over a crude blade; a blade would be an item) | dodge (not stored) |

The area file's `innateWeapons` entries now also take `missLine` and `penetration` (COMBAT.md R5; absent = 30 and 0); the exporter writes them when they differ from those defaults, so a template round-trips.

Import rule (section "4.7" of ROOM_FILES.md): the file wins for a template that is in it, so a website edit to one of these three is overwritten by the next startup import, and a deleted one comes back. Chosen (the importer already works this way for NPC templates); a seeder that never re-adds was not written.
