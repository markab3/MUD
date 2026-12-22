# Living stats: vitals, experience and ability scores

## Vitals and conditions

**Status: the maximums are stored; the current values are derived from wounds (specs/WOUNDS.md, built by the wounds core card).** There is
no exhaustion, stun or unconsciousness behaviour and no regeneration (death is built). The readers are the `status` command and the `score` command
(below); `condition` lists the wounds.

**Derived current values (specs/WOUNDS.md, built):** Health, Stamina (Fatigue) and Alacrity are the maximum minus the sum of the effects of the
living's active wounds, kept within 0..the maximum, computed each time they are read. They are read-only and are **not stored**. Damage comes only
from wounds. Health reaching 0 as death is built (specs/WOUNDS.md section 10c).

Meanings the owner has set (for the future behaviour):

- **Health** works as HP does. Health at 0 means **death**: the living gets the stored `dead` flag, shows `(dead)` after its name and leaves a corpse (specs/WOUNDS.md section 10c). The flag is separate from the derived Health; only `raise` clears it.
- **Stamina** is how physically tired the living is at that moment; **Alacrity** is how mentally tired it is.
  - Stamina and Alacrity both at 0: completely worn out and **UNCONSCIOUS**.
  - Stamina at 0 alone: **EXHAUSTED**.
  - Alacrity at 0 alone: **STUNNED**.

## Fields (on `Living`, so Players, NPCs and every other Living have them)

| Field | Type | Range and default |
|---|---|---|
| `Health`, `Stamina`, `Alacrity` | `short`, read-only, not stored | The Max minus the effects of the active wounds, within 0..its Max. With no wounds: its Max |
| `Wounds` | list of `{ type, remaining }`, stored as `wounds` | The active wounds (specs/WOUNDS.md 7.2). Default: none |
| `MaxHealth`, `MaxStamina`, `MaxAlacrity` | `short` | 1..1000. Default 1000 |
| `Experience` | `long` | 0 or more. Default 0 |
| `Purse` | `Purse` (coin stacks) | the coins, in a slot of their own (specs/ITEM_KINDS.md section 17). Stored as the list `purse`, omitted from the snapshot when empty. Default empty |
| `Strength`, `Dexterity`, `Intelligence`, `Wisdom`, `Constitution`, `Charisma` | `byte` | 0..255 by type. Default 10 |

Assumptions the owner accepted: the vitals are on a 0-1000 scale (essentially percentages with no decimals) with a
default maximum of 1000; experience is a `long`; the six ability scores are bytes defaulting to 10 (a neutral mid value, easy to change).

## Invariants and persistence

- Setters clamp instead of throwing. A Max is kept within 1..1000; experience below 0 becomes 0. There is no setter for a current value: only
  wounds change it, so lowering or raising a Max moves the current value with it (it is the Max minus the wound effects).
- Stored as plain fields of the player or NPC document (`MaxHealth`, ..., `Experience`, `Strength`, ..., and `wounds`). `short` and `byte`
  are BSON int32, `Experience` is int64; no custom serializer. The current values `Health`, `Stamina` and `Alacrity` are `[BsonIgnore]`: a
  stored document that still carries them loads (extra elements are ignored) and they are dropped when the document is next written.
- A stored document that lacks the fields loads with the defaults above (not zero, which would mean everyone is dead): each
  property carries `[BsonDefaultValue]`. Extra elements are still ignored (`BsonIgnoreExtraElements`, unchanged).
- The Admin API and the website do not carry these fields yet; showing them on the Character page and in the player editor is follow-up work.

The `skills` command shows the thirteen skill levels with their bands (specs/SKILLS.md 3.5); `score` does not. Skills, mastery and knowledge (numbers a living has that are not vitals or ability scores) are specified in specs/SKILLS.md. The eleven skills (eight combat, three defensive) are built: `Living.Skills` (`SkillLevels`), stored as the optional document `skills` (skill key to int32 level, omitted when none was given). Mastery is built: `Living.Mastery` (`MasteryScores`), stored as the optional document `mastery` (mastery key to int32 score 0..1000, omitted when none was given), with the active count (keys above 0 and below 1000) and a mastered query (1000); no limit or prerequisite is enforced. Spells are built (specs/SPELLS.md): `Living.KnownSpells`, `Living.AlacritySpent` (casting lowers the derived Alacrity) and a runtime `Casting`. Knowledge is built on the player only: `Player.Knowledge` (`KnowledgeList`), stored as the optional list `knowledge` (items `{ guid, tags: { tag: amount } }`, omitted when empty); an item with a guid already in the list is refused, and a tag's total is the sum over the items.

## Guild

`Living.Guild` is a string: the name of the guild the living belongs to, null (none) when it has no guild. It is stored on players and NPCs as the
optional field `guild`, omitted when none, so documents written before it existed load unchanged. The setter trims and turns empty text into none.
A guild is only that name: there is no guild entity and no list of guilds. The rule for a name is `GuildName` (`MUD.Core/GameObjects/GuildName.cs`):
trimmed, at most 40 characters, letters, digits, spaces and hyphens; names are compared ignoring case and the owner's spelling is stored. The
admin API applies the rule when a guild is set. The only way to set a guild today is the website player edit page (admin only); there is no
in-game command to join or leave one.

`Experience` is the living's experience (the owner's "xp"); there is no second property and nothing accepts the name `xp`.

## The score command

`score` (`MUD.Core/Commands/Player/ScoreCommand.cs`, a default command) shows, in this fixed layout (owner may reword):

```
Score for <player name, or the short description for an NPC>
Race: <race, or none>
Guild: <guild, or none>
Experience: <n>
Strength: 10  Dexterity: 10  Intelligence: 10
Wisdom: 10  Constitution: 10  Charisma: 10
Condition:
  Health: 640/1000 (64%)
  Fatigue: 125/500 (25%)
  Alacrity: 800/800 (100%)
```

Fatigue is the Stamina value. Each vital is current/max and a whole-number percentage of max, rounded to nearest with halves up (`VitalReading`);
a max of 0 or less shows 0% (a stored max cannot be below 1, so this is only a guard). `status` is unchanged apart from its help text.

## Equipment: dominant hand, held, worn and carried items, and the weight limit

A `Living` (player or NPC) has three lists: `Inventory` (carried), `WornItems` and `HeldItems`. Item properties (`weight`, `hands`,
`wearable`, `slots`) are in specs/ITEM_TEMPLATES.md.

- **Dominant hand**: `Living.DominantHand`, `Right` or `Left`, stored as the string. A document without it loads as `Right`. No command or page changes it yet.
- **Held items**: `HeldItems` is a list of `HeldItem { Grip, Item }`, `Grip` being `Right`, `Left` or `Both`. A two-handed item is ONE entry with `Both`.
  Old documents had an empty list, which still loads.
- **Rules** live in the commands, not on `Living` (`Living` keeps only the data and the accessor `HeldIn(hand)`). Each command class has an
  `Apply` method that moves the item between the lists and returns an `EquipResult` with the outcome, item, blocking item and slot, never
  text; `DoCommand` words it. An NPC issues the same commands through `Living.ResolveCommand`:
  - `WearCommand`: item must be carried and `wearable`; refused when any worn item has any of its slots (exact name; the first conflicting worn item and the slot are reported). A wearable item with no slots always fits.
  - `RemoveCommand`: worn back to carried.
  - `WieldCommand` (item, side): item must be carried and `hands` 1 or 2. Two-handed needs both hands free (side ignored). One-handed goes to the named side, else the dominant hand if free, else the other; a busy hand refuses and names its item.
  - `LowerCommand`: held back to carried.
- **Weight**: carried weight is the sum over carried, held and worn items (no weight = 0). `Living.MaxCarriedWeight` = 6400 (40 lb, units of 0.1 oz). Only `get` enforces it, in the commit step after the item.take Before chain: an item that would take the total over 6400 stays ("You can't carry any more: a x is too heavy."); several items are taken in order, those that fit. Search rewards and the creator `clone` command bypass it.
- **On the living**: `MatchObjects` (look, get/drop matching), item verbs (eat; zap, which the wand supplies) and the command.entered snapshot cover carried, held and worn items. `drop` takes carried items only and tells the player to `lower` or `remove` a held or worn one.
- **Commands**: `wear <item>`, `remove|unwear <item>`, `wield|hold <item> [left|right]`, `lower|unwield|unhold <item>`. Each saves a player; the room is told in the third person. No new hooks or events.
- **Display** (`Living.DescribeBelongings()`, used by `inventory` and by looking at a living, which shows it after the description): lines `Holding:`, `Wearing:`, `Carrying:` in that order, each omitted when empty, using the existing list formatter (`a, b and c`, no serial comma). Holding entries end `(right hand)`, `(left hand)` or `(both hands)`. Nothing at all: `You have nothing.` for inventory, no extra lines when looking.
- Messages: `You wear <a x>.`, `You can't wear <a x>: <a y> already covers <slot>.`, `That can't be worn.`, `You remove <a x>.`, `You hold <a x> in your right|left hand.` / `in both hands.`, `That can't be wielded.`, `Your hands are full: you are holding <a y>.`, `You lower <a x>.`, `You aren't wearing that.`, `You aren't holding that.`
