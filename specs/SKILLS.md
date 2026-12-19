# Skills, mastery and knowledge

Status: **skills (section 3) are built (card 2 of 4, t_b5f91be0). Mastery (section 4) is built (card 3 of 4, t_eb0a8181). Knowledge (section 5) is built (card 4 of 4, t_d1a1e831).**
Written by card t_7adfcac2. Wording marked **(chosen)** is the spec author's decision, not the owner's; everything else is the owner's decision
or a plain consequence of the repo as it is. Section 9 lists what is unclear.

## 1. Owner decisions (2026-12-11, in substance)

Three separate systems.

1. **MASTERY**: how well a living knows ONE SPECIFIC ACTION. It would map to special commands or spells (nothing is mapped yet: the owner has no
   list). Each mastery has a SCORE up to 1000, where 1000 means fully mastered. The owner INTENDS a rule that a living can have only so many
   mastery commands or spells in progress at once, and that getting one completely mastered (1000) drops it out of that count (example: you cannot
   start working on lock picking until pick pocketing is mastered to the point of muscle memory). That limit and any prerequisites are NOT being
   built now: no number was given and there is no list of masteries (section 8).
2. **SKILLS**: much more general, covering things outside of commands or spells. A skill is just a NUMERICAL LEVEL from 0 on up, with no cap in
   the data (getting a skill over 1000 should be astonishingly rare). Bands in words: up to 300 beginner, 300 to 600 expert, 600 and above a
   great master. FOR NOW ONLY these combat skills: Piercing, Slashing, Cleaving, Blunt, the fighting styles Unarmed, Single weapon, Dual wielding, Weapon and Shield, Two-handed, Polearm (replacing the size skills Small, One-Handed, Two-Handed, Polearm, 2026-12-17, section 3.7; the defensive skills Dodging, Parrying and Shields were added 2026-12-13, section 3.1). Weapons will use
   some combination of these when fighting, but that is NOT being built now (the attack roll, Fight and Blow are not touched).
3. **KNOWLEDGE**: things a living KNOWS rather than things it has to practice. The PLAYER object has a list of knowledge items. Each item is
   stored with a GUID identifier and a combination of TAGS and AMOUNTS: for example 10 points of alchemy knowledge from a given source, the source
   being identified by the guid. A knowledge item with a given guid can be added ONLY ONCE. Because items use guids, the game could later produce
   books carrying knowledge of certain things (NOT built now). Tags are plain STRINGS: the owner has no list of things yet, so no fixed list.

Not in these cards: no way for scores, levels or knowledge to be gained in play, no display command, no website page, no admin API fields, no use
of skills in combat, no books, no mastery limit, no prerequisites. Data model, rules of the numbers, storage and tests only.

## 2. Who has what

| System | On | Decision |
|---|---|---|
| Skills | `Living` (players, NPCs, every other living) | **(chosen)** The owner's list is combat skills and NPC fighting will use skills later, so an NPC needs them. `Living` already carries the other numbers (vitals, ability scores, wounds), which is where this fits. |
| Mastery | `Living` | **(chosen)** The owner did not say. Same reason as skills: an NPC may later use a special command or spell, and its mastery would be read the same way. |
| Knowledge | `Player` only | The owner said "the PLAYER object has a list of knowledge items". **(chosen)** Taken literally: an NPC does not get one. Moving it to `Living` later is possible (Open point 5). |

The three systems share no data and no code: a skill level never changes a mastery score or a knowledge total.

## 3. Skills

### 3.1 The skill list

Stored keys are **(chosen)** lowercase, with hyphens between words.

| Stored key | Display name |
|---|---|
| `piercing` | Piercing |
| `slashing` | Slashing |
| `cleaving` | Cleaving |
| `blunt` | Blunt |
| `unarmed` | Unarmed |
| `single-weapon` | Single weapon |
| `dual-wielding` | Dual wielding |
| `weapon-and-shield` | Weapon and Shield |
| `two-handed` | Two-handed |
| `polearm` | Polearm |
| `dodging` | Dodging |
| `parrying` | Parrying |
| `shields` | Shields |

The first ten are the combat skills: four damage skills and six fighting styles (owner decision 2026-12-17, section 3.7; they replaced the size skills
Small, One-Handed, Two-Handed and Polearm). The last three, Dodging, Parrying and Shields, are DEFENSIVE skills (owner request 2026-12-13): they
behave exactly like the others (3.2 to 3.5), but nothing uses them yet (the attack roll, Fight and Blow do not read them). "Defensive" is prose
only: there is no category type or flag in the code. The list is closed: **(chosen)** a key not in this table is not a skill, and setting or adding to it is refused (nothing changes). The list grows
only by editing this spec and the code. The display name is the owner's capitalisation from section 1.

### 3.2 Stored shape

Field `skills` **(chosen name, lowercase like `wounds` and `guild`)** on the living's document: a document (map) from skill key to level, the level
a whole number (BSON int32). Only skills that have been given a level are stored; a skill with no stored entry has level 0. Omitted when the
living has no entries (like `guild`), so an NPC or player that never trained anything stores nothing.

```
{ _id: "...", PlayerName: "Brand", ...,
  skills: { "slashing": 120, "single-weapon": 340, "polearm": 5 } }
```

### 3.3 Number rules

- A level is a whole number, **0 or more**. There is **no maximum in the data** (owner). The type's own limit (int32, 2147483647) is the only
  ceiling **(chosen)**; it is a limit of the storage type, not a game cap.
- **Set** to a value below 0 gives 0 (clamp, like the vitals). Set to a value above the type limit gives the type limit.
- **Add** (a signed whole number is added to the current level): the result is clamped the same way, so adding a negative number cannot go below
  0, and adding past the type limit stops at the limit. Add never overflows.
- A skill read with no stored entry is 0. **(chosen)** Setting a level to 0 stores `0`; an entry is never removed.
- **Present versus absent.** A skill is **present** when the stored `skills` document has an entry for it (`SkillLevels.Has`), at any level
  including 0; it is **absent** when there is no entry, and then it only reads 0. `Living.StoredSkills` writes every held entry, a 0 too
  (`ShouldSerializeStoredSkills` is false only when no skill is held at all), so a 0 that was added reloads present. The website's player
  editor shows the two apart (section 3.6).
- Nothing raises a level in play (section 8).

### 3.4 Bands

The owner's words: "up to 300 beginner, 300 to 600 expert, 600 and above a great master". "Up to 300" and "300 to 600" share their edges, so the
boundary rule is **(chosen)**: **300 itself is expert and 600 itself is great master** (a band starts at its lower number; 600 follows the
owner's "600 and above" exactly). Flagged as Open point 2.

| Band | Level |
|---|---|
| beginner | 0 to 299 |
| expert | 300 to 599 |
| great master | 600 and above |

A level of 0 is **(chosen)** in the beginner band; no word for it is added, because the owner gave none (Open point 3). Band names are English
words shown to a person; no band name is stored.

### 3.6 The website's player editor (admin only)

The player edit page has a collapsible section Skills (closed unless a level is not 0 or a problem names a skill). It lists first the skills
the player HAS (present, level 0 included), each with a number box and the band word of the typed level (`SkillBand.ForLevel`); then the group
Skills not yet known: the absent ones, in the order of `Skill.All`, each with a full-width Add button. Add moves the skill into the first group
at level 0 in the form only; the page's Save stores it (a present skill at 0). An absent skill has no number box. The admin API carries only
the present skills (`PlayerDetail.skills`); the update carries the whole list the player will have (`UpdatePlayerRequest.skills`, key and
level as typed text). A skill in the list that the player does not have is added, even at 0 (audit row `skills.<key>`, old absent, new
`added, level N`); a changed level is audited old and new (`skills.<key>`); a skill left out of the list is left as stored. **Removing a
skill is not built**: a present skill cannot be taken away on the page. Level text must be a whole number from 0 to 2147483647 or the edit is
refused with a sentence naming the skill; an unknown key is refused with `Skill.Refusal`. Skills are written as the whole `skills` document
the player will have (field-level `$set`, same shape as `StoredSkills`); the live player follows at once, so a later `Player.Save` (which writes
the whole snapshot, `skills` included) keeps the edit.

### 3.5 Display: the `skills` command

`skills` (`MUD.Core/Commands/Living/SkillsCommand.cs`, a default command, so any living can issue it) shows the issuer's skills. It takes no
arguments; arguments are ignored, as `score` ignores them. The header names the living as `score` does (a player's name, with the dead mark; a
living without one, an NPC, by its short description), then one line per skill, all thirteen, in the order of 3.1, including those at 0:

```
Skills for ann
  Piercing: 0 (beginner)
  Slashing: 120 (beginner)
  Cleaving: 0 (beginner)
  Blunt: 0 (beginner)
  Unarmed: 0 (beginner)
  Single weapon: 340 (expert)
  Dual wielding: 0 (beginner)
  Weapon and Shield: 0 (beginner)
  Two-handed: 0 (beginner)
  Polearm: 950 (great master)
  Dodging: 0 (beginner)
  Parrying: 0 (beginner)
  Shields: 0 (beginner)
```

The band word is from 3.4, so **(chosen)** level 0 shows `beginner` (the spec puts 0 in the beginner band and gives no other word for it). The
line layout (two spaces, `Name: level (band)`) is **(chosen)**. Nothing else is shown: no mastery, no knowledge. `score` is unchanged.

### 3.7 Fighting styles and the attack skill value (owner decisions 2026-12-17; card t_174f45a7)

Owner: the weapon size skills became fighting styles, the damage skills stay, and "average the damage type of the weapon with the style being used".
The style depends on what is held. `MUD.Core.Fighting.HeldFightingStyle` (one per living, nothing stored) decides it at the moment of an attack from the
living's held items. A held item that is not a weapon (a torch, a wand) is not a weapon for this purpose; a held `Shield` counts for the shield rule.

| Held | Style |
|---|---|
| no weapon (nothing, or only non-weapons) | `unarmed` |
| one weapon needing two hands (`hands` 2) and `polearm` | `polearm` |
| one weapon needing two hands, not a polearm | `two-handed` |
| one one-handed weapon and a held shield | `weapon-and-shield` |
| two weapons | `dual-wielding` |
| otherwise one weapon | `single-weapon` |

Rule order is the owner's: unarmed, then polearm, two-handed, weapon and shield, dual wielding, single weapon. Two weapons means two held weapon entries
(one in each hand: a two-handed weapon is one entry, so it never makes two). **(chosen)** A two-handed weapon cannot be held with a shield, so the
shield rule only meets one-handed weapons. **(chosen)** More than two held weapons cannot happen (two hands); if it did, the style is still dual wielding.
**(chosen)** Two weapons and a shield cannot be held either, so the table has no combined row.

**Main hand and offhand (chosen reading).** The main hand weapon is the FIRST held weapon in the living's held-items order (the order the items were
wielded in, which is what attacks used before this card); the offhand weapon is the SECOND held weapon, and exists only for a dual wielder.

**Attack skill value** (`HeldFightingStyle.AttackSkillValue(weapon)`): (the living's level in the weapon's own damage skill + its level in the style skill) / 2,
a whole number rounded down. The damage skill is the weapon's `damage` field (piercing, slashing, cleaving or blunt); a weapon with no `damage` set
counts a damage level of 0 **(chosen)**. For an unarmed attack (no weapon given) the damage skill of the innate weapon is used: innate weapons exist now (specs/COMBAT.md "Innate weapons", card t_81fa50ab; the default fist and foot are `blunt`), but `AttackSkillValue` still takes a held `Weapon` and an unarmed call still counts a damage level of 0 **(chosen: not changed here; combat does not read the value, so a later card that makes the roll use skills passes the innate weapon's `damage`)**; the value is the unarmed level / 2. Skills do NOT change the hit roll: Combat does not read this value (deferred in
specs/COMBAT.md; the owner said skills in the roll come later). The method exists and is tested.

**Offhand attacks (owner revision 2026-12-17).** "Offhand attacks should be made with dual wield skill counting twice instead of once." Reading **(chosen)**:
for the OFFHAND attack of a dual wielder the style level enters the average twice: (damage skill of the offhand weapon + 2 x dual-wielding level) / 3,
rounded down. The main hand attack of a dual wielder uses the normal (damage + style) / 2. Each is a separate attack in the combat round
(specs/COMBAT.md "The tick").

Migration of stored levels: `FightingStylesMigration` (start-up step, delete later): small and one-handed become `single-weapon` (the higher of the two,
and of an already stored single-weapon level); `two-handed` and `polearm` keep their level; the old keys are dropped.

**Skills in the attack roll (spec, not built).** specs/COMBAT.md "Resolution revision" (owner 2026-12-17/18) makes the attack skill value of this section enter the roll as value / 10, and the defensive skills (dodging, parrying, shields; section 3.1) the defence for the defender's stance (`dodge`, `parry`, `block`), shields scaled by a stored percent factor on the Shield. Until it is built, combat reads no skill (as stated above).

### 3.8 Timed skill modifiers (owner need 2026-12-17; card t_def16dc7)

Owner: the Nebulosity spell "applies a temporary bonus to your dodging skill level". Nothing casts it yet; this is the mechanism.

- A living holds a list of modifiers (`Living.SkillModifiers`, type `MUD.Core.Skills.SkillModifier`): `source` (a name), `skill` (the skill key), `amount` (a signed whole number) and `remaining` (heartbeats left).
- **Add**: `Living.AddSkillModifier(source, skill, amount, beats)` is the one entry point. Every add is its own entry, so modifiers stack, from the same source too.
- **Read**: `Living.EffectiveSkill(skill)` is the one read: the stored level plus the sum of the amounts of the modifiers for that skill, never below 0 (and clamped to the int32 limit). The stored level (`Living.Skills`) is never changed by a modifier. `SkillsCommand` (3.5) and `HeldFightingStyle.AttackSkillValue` (3.7) read `EffectiveSkill`; nothing else reads a level for an effect. `Skills.Get` stays for storage and the website editor.
- **Clock**: the wound clock. `Living.AgeSkillModifiers` runs right after `AgeWounds` in `Living.DoHeartbeat` (players), and `World.WoundedNpcs.Heartbeat` calls it for NPCs; `AddSkillModifier` puts an NPC in that set, and the set drops an NPC when it has no wounds and no modifiers. There is no second timer. Each heartbeat `remaining` goes down by one; at 0 or less the modifier is removed, so a modifier added with N beats is in force until N heartbeats have passed (N of 0 or less is removed at the first). No message is sent when one expires.
- **Persistence (chosen, following wounds)**: stored with the living as the list `modifiers` of `{ source, skill, amount, remaining }`, omitted when empty, exactly as `wounds` are, so they survive logout and restart as wounds do. A stored modifier whose skill key is not a skill adds nothing (it is not matched by any skill).
- **Website**: the admin player editor and API read and write only the stored level (`Living.Skills`), never the effective level, and do not show or edit modifiers (checked: `AdminApi` uses `Skills.Has/Get/Set` only).
- Not built: anything that casts a modifier (Nebulosity), a command or website view listing modifiers, a message on expiry, removal of a modifier before it runs out.

## 4. Mastery

### 4.1 The mastery key

A mastery key is a string naming one command or spell. There is no list of masteries (owner), so **no key is checked against a list**. A valid
key **(chosen)** is: 1 to 40 characters, lowercase letters, digits and single hyphens between them (`^[a-z0-9]+(-[a-z0-9]+)*$`), for example
`pick-pocket` or `fireball`. Anything else is refused. When commands or spells are mapped later, the key will be the command word or the spell
name in that form; that mapping is not decided here (Open point 4).

### 4.2 Stored shape

Field `mastery` **(chosen name)** on the living's document: a document (map) from mastery key to score, the score a whole number (BSON int32).
A mastery with no stored entry is not started and reads 0. Omitted when empty.

```
{ _id: "...", PlayerName: "Brand", ...,
  mastery: { "pick-pocket": 1000, "lock-pick": 140 } }
```

### 4.3 Number rules

- A score is a whole number from **0 to 1000**. 1000 is fully mastered (owner).
- **Set** and **add** clamp to 0..1000 exactly as skills clamp to their range, with 1000 as the upper edge.
- **Active** (in progress) means started and not complete: a score **above 0 and below 1000** **(chosen reading)**. 1000 is mastered and no
  longer active (owner: it "drops out of that count"); a score of 0 is not started and is not active. The **active count** is the number of
  keys that are active. It is derived each time it is asked and not stored. Built as `MasteryScores.ActiveCount`; `MasteryScores.IsMastered(key)`
  says whether a key is at 1000. Nothing enforces a limit or a prerequisite: the limit is deferred (section 8).
- A key that breaks 4.1 is refused by set and add (they return false, nothing changes). A stored key that breaks 4.1 is ignored at load.
- Add bounds the added amount to the range before summing, so no amount can overflow.
- A finished spell cast raises the mastery of the spell's key by 5 (specs/SPELLS.md 3.2); nothing else raises a score in play. Spells are the first use of a mastery key; the spell key is the mastery key.

### 4.4 Display: learned commands in `commands`

The `commands` command (`MUD.Core/Commands/Player/CommandsCommand.cs`) lists the issuer's learned commands (`Living.KnownCommands`) FIRST, before
Item, Default, Creator and Admin commands, under the heading `Learned Commands` **(chosen: the owner's word; it was `Known Commands`)**. Each word is
shown with its mastery score out of 1000, `hide (340/1000)`, or `hide (mastered)` at 1000 **(owner's examples)**, in the order taught, in the
usual list form (`GetListText`): `hide (340/1000) and pick-pocket (mastered)`. The mastery key is read as the command word itself, so a learned
command with no mastery entry shows `(0/1000)`. A mastery entry whose key is not one of the living's known commands is not shown (only learned
commands are listed here). A living with no learned commands gets no such section. Every other section and its order is unchanged, and `help <word>`
is unchanged. Nothing gains or limits mastery. Tests: `MUD.Tests/LearnedCommandTests.cs`.

## 5. Knowledge

### 5.1 The item

A knowledge item has:

- **`guid`**: its identifier. The repo has two forms: entity ids are ObjectId strings (`MUD.Data/Entity.cs`), and the one real `Guid` in the repo
  (`ModuleRegistry`) is written `Guid.NewGuid().ToString("N")`: 32 lowercase hex digits, no hyphens. **(chosen)** The knowledge guid is that
  form: a string of exactly 32 lowercase hex digits. The owner said "GUID", so a real Guid, not an ObjectId, is the reading. Anything else is
  refused.
- **`tags`**: one or more pairs of a tag and an amount.
  - A **tag** is a plain string with no fixed list (owner). The repo's other free-text keys are lowercase with no spaces (room, item and area
    keys `^[a-z0-9_]+$`). **(chosen)** A tag uses the same grammar as a mastery key (4.1): 1 to 40 characters, lowercase letters, digits and
    single hyphens between them, for example `alchemy`. It is stored as given; there is no list to look it up in.
  - An **amount** is a whole number of **1 or more** (owner's example: 10 points of alchemy). Its type is int32, so the largest amount is
    2147483647 **(chosen, the type's limit)**.
  - An item carries **several pairs** (owner). **(chosen)** A tag appears at most once in an item; the same tag twice is refused.
  - **(chosen)** An item has at least one pair; an item with none is refused.

### 5.2 Stored shape

Field `knowledge` **(chosen name)** on the **player's** document: a list of items, in the order they were added, each
`{ guid, tags }` with `tags` a document (map) from tag to amount. Omitted when empty.

```
{ _id: "...", PlayerName: "Brand", ...,
  knowledge: [
    { guid: "3f2a9c1e5b7d4a0e8c6f1d2b9a4e7c30", tags: { "alchemy": 10 } },
    { guid: "b81d0e47c2a94f3a95e6d7c1f0a2b3c4", tags: { "alchemy": 5, "herbs": 12 } }
  ] }
```

### 5.3 Rules

- **Add an item**: refused, with nothing changed, when the guid is already in the player's list. **Refused, not merged**: the amounts of the
  second item are not added to the first, and a changed set of tags under the same guid does not replace it (owner: added only once). Refused
  also for a guid, tag or amount that breaks 5.1. Otherwise the item is appended.
- **(chosen)** An amount below 1 is **refused, not clamped**. Clamping 0 up to 1 would hand out knowledge nobody gave. This is the one place the
  spec does not clamp (Open point 7).
- There is no remove and no edit of an item: the owner described only adding.
- **Total for a tag**: the sum, over every item of the player, of the amount that item carries for that tag; an item without the tag adds
  nothing; a tag no item carries totals 0. Example above: `alchemy` = 10 + 5 = 15, `herbs` = 12, `metallurgy` = 0. The total is derived each time
  it is asked and **not stored**. It is read as a 64-bit number so a sum of int32 amounts cannot overflow.
- Tags are compared exactly (they are stored in the one lowercase form).

## 6. How stored documents load

- A document without `skills`, `mastery` or `knowledge` loads with them empty: every skill level 0, every mastery 0, no knowledge. Every
  existing stored player and NPC has none of them, and they load unchanged. A stored null reads as empty too (as `KnownCommands` does). No
  migration is needed and nothing is written until a value is set.
- `BsonIgnoreExtraElements` is unchanged. An NPC document carrying a `knowledge` element ignores it.
- A stored value outside its range loads clamped into the range by section 3.3 or 4.3 **(chosen)**: the setters clamp, as the vitals do.
  Nothing more is checked at load.
- No stored field is renamed or removed, so the previous build reads a new document by ignoring the new fields.

## 7. What is built

Card 1 (spec): only `specs/SKILLS.md` and a link in `specs/LIVING_STATS.md`.

Card 2 (skills), namespace `MUD.Core.Skills` (the files `Skill.cs` and `SkillBand.cs` now live in `MUD.Data/` so the website, which references only `MUD.Data`, uses them instead of copying the names and band edges; `SkillLevels.cs` stays in `MUD.Core/Skills/`; `SkillLevels.Has(skill)` tells present from absent): `Skill` (the eleven skills as named instances: `Key`, `Name`, `All`, `Find(text)` by key or display name ignoring case, `Refusal(text)` the sentence for an unknown name that lists the valid ones), `SkillLevels` (a living's levels: `Get`, `Set`, `Add`, `Band`, and the stored form) and `SkillBand` (`ForLevel(level)`, the band word). `Living.Skills` is the `SkillLevels`; `Living.StoredSkills` is the stored `skills` document (omitted when empty; null or missing loads empty). A stored key that is not a skill is ignored at load. Nothing calls `Find`/`Refusal` yet: no command sets a skill (section 8). Tests: `MUD.Tests/SkillsTests.cs`. Combat is untouched.

The `skills` command (3.5): `SkillsCommand` in `MUD.Core/Commands/Living/`; tests `MUD.Tests/SkillsCommandTests.cs`.

Card 3 (mastery), in `MUD.Core/Mastery/`: `MasteryKey` (`IsValid(key)`, the form of 4.1) and `MasteryScores` (a living's scores: `Get`, `Set`, `Add`, `IsMastered`, `ActiveCount`, and the stored form). `Living.Mastery` is the `MasteryScores`; `Living.StoredMastery` is the stored `mastery` document (omitted when empty; null or missing loads empty). Nothing calls set or add in play. Tests: `MUD.Tests/MasteryTests.cs`.

Card 4 (knowledge), in `MUD.Core/Knowledge/`: `KnowledgeItem` (a guid and its tags; also the stored form), `KnowledgeList` (the player's items: `Add(guid, tag and amount pairs)`, `Contains`, `Count`, `Total(tag)` as a 64-bit number, and the stored form) and `KnowledgeResult` (what an add did, in the style of `EquipResult`: an outcome `Added`, `GuidInvalid`, `GuidAlreadyAdded`, `NoTags`, `TagInvalid`, `TagRepeated` or `AmountInvalid`, plus `Added` and, for a refusal, a plain `Refusal` sentence). `Player.Knowledge` is the `KnowledgeList`; `Player.StoredKnowledge` is the stored `knowledge` list (omitted when empty; null or missing loads empty). A save writes it with the other fields because `Player.SavedFields` sets every field except `_id`. The tag grammar is `MasteryKey`'s. An add is refused (nothing changes) for every breach of 5.1 and 5.3; a stored item that breaks the rules or repeats a guid is ignored at load. NPCs have no knowledge. Nothing calls `Add` in play. Tests: `MUD.Tests/KnowledgeTests.cs`.

## 8. Deferred (owner)

- **The mastery limit**: how many masteries a living may have in progress at once, and 1000 dropping a mastery out of that count. No number was
  given. Not built.
- **Prerequisites** between masteries (the lock picking / pick pocketing example). No list of masteries exists. Not built.
- **Gaining**: no way for skill levels, mastery scores or knowledge to be gained in play.
- **Display of mastery and knowledge**: mastery is shown only for learned commands, in `commands` (4.4); nothing else shows mastery or knowledge; `score` is unchanged. The concierge will ask the owner. (Skills are shown by `skills`, 3.5.)
- **Granting**: how a living is given knowledge or training. The concierge will ask the owner.
- **Weapons using skills**: the attack skill value exists (3.7) but the attack roll does not read it; the attack roll, Fight and Blow ignore skills.
- **Books** carrying knowledge by guid.
- Also not built, by the owner's list: a website page and admin API fields for mastery and knowledge (skill levels have them, 3.6). Not built for skills either: removing a skill from a player, the player list showing skills, a creator command to set them.

## 9. Open points

1. **Website player editor.** Skill levels are in the website's player editor and the admin API (3.6). Mastery and knowledge are still not:
   the shapes above can be carried later.
2. **Band boundaries.** "up to 300", "300 to 600" and "600 and above" overlap at the edges. Section 3.4 chose: 0 to 299 beginner, 300 to 599
   expert, 600 and above great master. If the owner meant 300 as beginner, the table moves by one.
3. **A word for level 0.** None given. Level 0 is in the beginner band and has no word; a word such as "untrained" would be added only if the owner wants one.
4. **What a mastery key is when commands are mapped.** Whether it is the command word, a spell name or a separate id is open until the owner
   lists the masteries. Section 4.1 only fixes what a valid string looks like.
5. **Knowledge on NPCs.** Section 2 follows the owner's "player object". If NPCs should hold knowledge it moves to `Living`.
6. **Is mastery 0 "in progress"?** Section 4.3 reads "in progress" as started and not complete (above 0, below 1000). If the owner wants a
   key that is stored at 0 to count, the reading changes. Moot until the limit is built.
7. **Knowledge amounts out of range.** Refused rather than clamped (5.3); the owner's general direction in these cards is to clamp.
8. **Tag and key grammar.** Lowercase letters, digits and hyphens, up to 40 characters, is a choice (the repo's keys use underscores; the owner's
   skill examples use hyphens). If the owner wants spaces or capitals in tags, the stored form changes.
9. **Items with no tags and the same tag twice** are refused (5.1). Not the owner's words.
10. **Closed skill list.** Unknown skill keys are refused (3.1); the owner said "for now only these".
