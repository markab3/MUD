# Combat, first slice

> **Innate weapons are built** (card t_81fa50ab, section "Innate weapons" below). Where the unbuilt "Resolution revision" at the end speaks of innate weapons (R6 "Innate weapons", R8 `innate`, R9, Open point 3, R11), the owner decision of 2026-12-17 wins over it: every living has a LIST of innate weapons, each makes an attack each round when no weapon is held, the default is a fist and a foot, an NPC template defines its own; the `fists`/`feet` numbers there (miss line, penetration, bands) were never built and the built bands are the ones in "Innate weapons". The record `InnateWeaponRecord` has no `miss_line` or `penetration` (those fields do not exist on weapons yet).
>
> **Status.** Sections R1 to R10 ("Resolution revision" at the end) are **built** (card t_3630b108): they replace, in the built game, the global miss line of 30, armor as a deflection threshold and "skills do not change any roll" in the text from "The Fight concept" to "Deliberately missing", which is kept as the history of the first slice and still describes the fights, the command, the tick, ending and death. The rolls are as R1: `Next(99)`, offence and defence from the skills, a miss line per weapon, armor saves. The texts of the round are unchanged (a save uses the deflection sentences). Open points of R12 were built as the spec's chosen default, except as listed in the PR: an unarmed fighter attacks with every innate weapon each round (R12 point 3 is overridden by the owner decision above). Wound library and body parts stay as in specs/WOUNDS.md; the skills are in specs/SKILLS.md.

Purpose: the smallest start of combat. A living can `attack` another living, core remembers who fights whom, and while two fighters share a room core runs a combat round every few heartbeats (each fighter attacks once; the roll, body part, armor and wound rules are in specs/WOUNDS.md section 6). Damage is only by wounds.

## The Fight concept

`MUD.Core.Fighting.Fight` is one mutual fight between two livings (attacker and defender are only who started it; each fights the other). `MUD.Core.Fighting.Combat` owns all active fights of a world and is reached as `World.Combat`. A living may be in several fights. Fights are runtime only: not stored in any document, lost at restart, no stored shape changed.

`Combat.End(fight)` is the one place a fight is dropped; `Combat.EndFightsOf(living)` ends every fight of a living through it.

## The command

`attack <target>` (only that keyword). The target is found among the other visible living occupants of the room (a hidden living is not found).

| Case | Message to the actor |
|---|---|
| no argument | `Attack whom? Syntax: attack <target>` |
| no match | `There is no <x> here to attack.` |
| yourself | `You can't attack yourself.` |
| already fighting it (either of you began it) | `You are already fighting <name>.` |
| success | `You attack <name>.` |

On success, if the actor is hidden, core first reveals it through `Living.Reveal` (specs/STEALTH.md; it is told `You are no longer hidden.` once) so the room sees the attacker; then the attack messages follow. Refusals never reveal. On success the target (if it has output) sees `<Actor> attacks you!` and the rest of the room sees `<Actor> attacks <name>.`. Names are short descriptions; the capital is applied only at the start of a sentence (`Living.SentenceName`).

## The tick

`World.doHeartbeat` calls `Combat.Heartbeat()` after the players and the indexed heartbeats, so a fight with an NPC needs no NPC heartbeat entry. For each fight whose two are in the same room, a per-fight counter goes up by one. Every `Combat.HeartbeatsPerRound` (3, about 6 s) heartbeats the fight has a **round** and the counter restarts. In a round `Fight.Resolve` works out one attack for each side (a `Blow`: the texts and the wound, if any, changing nothing); only when both are resolved are both applied (texts sent, wounds added), so both can be wounded in the same round. The dice are `Combat.Dice` (an `IDice`, `RandomDice` in the game, a fixed fake in tests): first a roll 0..100, and only for a roll that is not a miss, a body part number (`BodyPart.Pick`). The procedure is specs/WOUNDS.md section 6; the first held item with wound bands is the weapon.

The texts of a round, one set per attack (attacker A, defender D, part P; the sentence capital is applied to A's name at the start of a line). To the attacker / to the defender / to the rest of the room:

| Outcome | To the attacker | To the defender | To the room |
|---|---|---|---|
| miss (roll below 30) | `You miss D.` | `A misses you.` | `A misses D.` |
| deflected (adjusted roll below 30) | `Your blow at D's P is deflected by <armor item>.` | `A's blow at your P is deflected by <armor item>.` | `A's blow at D's P is deflected by <armor item>.` |
| hit, no wound (no weapon at all, or no band matches) | `You hit D's P, but wound nothing.` | `A hits your P, but wounds nothing.` | `A hits D's P, but wounds nothing.` |
| wound inflicted | `You inflict a <wound> on D's P.` | `A inflicts a <wound> on your P.` | `A inflicts a <wound> on D's P.` |

`<armor item>` is the short description of the worn item covering P with the highest armor value (the first of them when equal). `<wound>` is the wound type's name. The wound type's own `inflicted` messages (WOUNDS.md 7.1) are not used by a round; only the `wound` creator command sends them. **Dual wielding (owner 2026-12-17, specs/SKILLS.md 3.7).** A fighter whose held items make the style dual wielding attacks with EACH held weapon in a round: the main hand weapon (the first held weapon) and then the offhand weapon (the second), each resolved separately by `Fight.Resolve` with its own roll and body part. Every other fighter attacks once, with the first held weapon, as before. Every text of a dual wielder's attack names the weapon, `You miss <D> with <weapon short description>.`, `<A> misses you with <weapon>.`, `Your blow at D's P is deflected by <armor> with <weapon>.`, `You hit D's P with <weapon>, but wound nothing.`, `You inflict a <wound> on D's P with <weapon>.` (the same for the defender and the room). All blows of the round (both sides) are applied, and only then does each defender's death check run. Dice are asked in the order: attacker's main hand, attacker's offhand, defender's attacks. Skills do not change any roll: the attack skill value (specs/SKILLS.md 3.7) is not read by combat.

**Innate weapons (owner 2026-12-17, built by card t_81fa50ab).** A fighter that holds no weapon makes ONE ATTACK PER INNATE WEAPON each round (below); a held weapon replaces them. Dice are asked in the order: attacker's attacks in the order of its weapons, then the defender's.

## Innate weapons

A living has a list of innate weapons: the weapons that are part of its body (fists, feet, teeth, claws). Owner: "Livings should have innate weapons associated with them based on their race. We don't have race yet so just default to fists and feet and being able to define others when needed (teeth and claws on wolves). Each weapon gets an attack each round."

- **Type (chosen).** `MUD.Core.Fighting.InnateWeapon`, a small plain type (`name`, `damage`, `woundBands`; stored as `{ name, damage, woundBands }`), kept on the living in its own list `Living.InnateWeapons`. NOT a `Weapon` item held in a hidden list: an innate weapon is never an `InventoryItem`, so it is never in the inventory, held, worn, dropped, weighed, listed (`inventory`, `look`) or matched by a command. `damage` is one of piercing, slashing, cleaving, blunt (as a weapon's); the bands are the `WoundBand` list of a weapon (WOUNDS.md 7.3). `InnateWeapon.Check()` is the rule: a name, a valid damage, valid bands.
- **The default (one definition).** `InnateWeapon.CreateDefaults()` is the only place the default exists: every living without its own list gets a fresh copy (a future race replaces this one method). Two weapons, both `blunt`, named `fist` and `foot` **(names owner; the bands chosen)**: the fist has one band, any part, roll 30-100, `bruise` (the smallest blunt tier only); the foot has `bruise` for 30-70 and `contusion` for 71-100 (one tier more). Neither has `crushed_ribs` or `pulverized` (serious or catastrophic). The bands start at 30, the global miss line (`Fight.MissBelow`), so every blow that lands has a wound or only the armor stops it.
- **NPC templates.** An NPC template may define its own list (`innateWeapons`, NPC_TEMPLATES.md); `NpcTemplate.ToNpc` gives the NPC copies of it, replacing the default completely. A template with none (not stored; an empty list reads as none) gives the default. The list is not stored with a living: a player always has the default, an NPC has its template's list (NPCs are runtime only). Example, a wolf (no wolf template is created by this card; it would be written in an area file, ROOM_FILES.md 4.7, as): `innateWeapons: [ { name: bite, damage: piercing, woundBands: [ { part: any, from: 30, to: 70, wound: puncture }, { part: any, from: 71, to: 100, wound: deep_stab } ] }, { name: claw, damage: slashing, woundBands: [ { part: any, from: 30, to: 100, wound: scratch } ] } ]`.
- **The round.** `Fight.ResolveRound(attacker)`: a held `Weapon` (the first held weapon; the second as well for a dual wielder) is the attack as before; with NO weapon held (nothing, or only a shield, torch or wand), one attack per innate weapon, in list order, each resolved separately by `Fight.Resolve` (its own roll, body part, armor and wound). **A held weapon replaces the innate ones: the hands are full and the two are never mixed (chosen).** A living whose innate list is empty makes the one weaponless attack of the first slice ("You hit D's P, but wound nothing."; chosen: kept so the assertions of the first slice stand).
- **Texts.** An innate attack always names the weapon: `You miss <D> with a fist.`, `<A> misses you with a foot.`, `You hit D's P with a fist, but wound nothing.`, `You inflict a bruise on D's P with a fist.`, `Your blow at D's P is deflected by <armor> with a fist.` (and the defender and room lines). The article is `GetArticle` of the weapon's name (`a fist`, `an arm`). A held weapon of a single-weapon fighter still has no suffix, a dual wielder's names the weapon, as above.
- **Death.** All blows of the round, both sides, are applied, and only then does each defender's death check run (as built).
- **Skills.** Combat still does not read the attack skill value; the innate weapon's `damage` is what the value will use for an unarmed attack (SKILLS.md 3.7).

While the two are in different rooms the fight is kept, silent, and the counter does not move; it continues from where it was when they meet again.

## Ending

A fight ends in two ways, both through `Combat.End(fight)`:

- **yield** (below): either side yielding ends the one mutual fight for both.
- **a living leaves the world**: `World.RemovePlayer` (which Quit and disconnect go through) calls `EndFightsOf`, and so does `NPC.RemoveFromWorld`, the NPC removal path (used when an NPC dies).
- **a living dies**: see Death below.

Ending a fight removes it from `World.Combat`; nothing else is kept, so the "continues fighting" lines stop.

## The yield command

`yield [target]` (only that keyword).

| Case | Message to the actor |
|---|---|
| no fight at all | `You are not fighting anyone.` |
| a target that is not a fight partner | `You are not fighting <x>.` |
| each fight ended | `You yield to <name>.` (one line per fight) |

With no words, every fight the actor is in ends. With a target, only the fight with that partner ends; the target is matched among the actor's fight partners with the usual handle matching. The partner (if it has output) sees `<Actor> yields.` and the rest of the actor's room sees `<Actor> yields to <name>.`. The partner need not be in the room. Yielding does not reveal a hidden living, changes no stat, has no cooldown or penalty, and a later `attack` begins a new fight normally.

## Death (card 4 of the wounds chain)

A living whose Health reaches 0 after a round is dead (specs/WOUNDS.md section 10c): its fights end through `Combat.End`, and `attack` on it answers `<Name> is already dead.` and begins no fight. `Combat.Heartbeat` checks both defenders after both blows of a round are applied. An NPC that dies is removed by `NPC.RemoveFromWorld`, which now calls `EndFightsOf` like `World.RemovePlayer`.

## Deliberately missing

Fleeing, Before/After hooks and events, NPC creation, surrender terms. `look`, `who`, `status` and the website do not show fights.

# Resolution revision (built, card t_3630b108)

Written by card t_681cf30d from the owner's decisions of 2026-12-17/18. Built by card t_3630b108; the decisions of that card are in its pull request. Marking: **Owner** = the owner's decision or a plain consequence of it; **(chosen)** = a number or rule the owner did not state, chosen by the spec author, the owner may change it; **(reading)** = my reading of an owner sentence that has more than one meaning, flagged again in Open points. What I could not decide is in "Open points" at the end. This revision supersedes, once built: specs/WOUNDS.md decision 6 to 8, section 6, section 9.2 and section 11 items 1 and 2; the text above (miss below 30, armor as a deflection threshold, "skills do not change any roll", dual wielding "dice are asked in the order...").

## R1. The attack roll (Owner)

For each attack (one per fighter per round; two for a dual wielder, R9):

1. **Roll** an integer **0 to 99** (100 values). The dice call is `Next(99)`; `IDice.Next(max)` already includes both ends.
2. **Attacker's offence** = the attack skill value of specs/SKILLS.md 3.7 **divided by 10, rounded down (chosen rounding)**. The attack skill value is (the weapon's damage skill + the style skill) / 2 rounded down, as built. For an unarmed attack the weapon is the innate weapon (R6) and its damage skill is used, so the value is (innate damage skill + unarmed) / 2. The offhand value of a dual wielder is (damage + 2 x dual-wielding) / 3 (R9).
3. **Defender's defence** (R2, R3) is the defender's defensive skill for the stance in force at this attack, scaled as R2/R3 say.
4. **Net roll = roll + offence - defence.** It is a whole number and can be below 0 or above 100.
5. **Miss.** A net roll **below the weapon's miss line** (R5) is a miss: nothing else happens, no body part is picked.
6. **Body part** (not for a miss): picked at random by the weights of specs/WOUNDS.md section 3 (extra weight to torso and limbs), unchanged: dice call `Next(20)`.
7. **Wound.** Look in the weapon's wound bands for the part (the bands are as built: `{ part, from, to, wound }` with `part` a body part or `any`, first matching band in list order wins) for the band that holds the net roll **with a net roll above 100 counted as 100**, so it falls in the top band (a band that reaches 100). No matching band (a gap, R6) = a **glancing blow**: the blow lands and wounds nothing (the existing "hit, no wound" texts). A band naming a wound type that is not in the library also wounds nothing, as built.
8. **Armor save** (R4) is rolled only when step 7 found a wound. A save means no wound.
9. Otherwise the wound is inflicted exactly as built: all of a round's wounds are applied after all blows are resolved, then the death check.

**Skill scale (Owner, confirmed).** A skill enters the roll as skill / 10: a skill of 300 adds 30, 1000 adds 100. The skill list has no cap (specs/SKILLS.md 3.3), so a skill above 1000 adds more than 100; nothing limits it. Effect, as arithmetic: +100 skill is +10 to the net roll, which moves every line of the weapon's bands by 10 points of the 0..99 roll (10 percent of attacks).

**Equal-skill baseline (arithmetic, no rule).** With offence equal to defence the net roll is the roll, uniform over 0..99, and each net value has chance 1 percent. R6's tables are given in these percentages.

## R2. Stances (Owner)

- A new command **`stance`** (a default command; file path chosen: `MUD.Core/Commands/Living/StanceCommand.cs`; any living issues it, NPCs the same way). Words: `dodge`, `parry`, `block`. The defence skill is **dodging**, **parrying** or **shields** (specs/SKILLS.md 3.1). The stance word for the shields skill is `block`.
- **Block needs a held `Shield`; parry needs a held `Weapon`.** Held means in the living's held items (the `IHoldable` list); an innate weapon (R6) does not count as a held Weapon. A torch, a wand or any item that is not class `Shield` / `Weapon` does not count. If the condition fails, the defence at that attack **falls back to dodge**. It is checked **at each attack**, against what the defender holds at that moment, so wielding or lowering an item in a fight changes the defence at once. The stored stance is not changed by a fallback.
- **Default stance dodge.** Stored on the living (R8 says where). An NPC template may carry a **starting stance** (`NpcTemplate.Stance`, `dodge`, `parry` or `block`, not set = dodge; specs/NPC_TEMPLATES.md): `ToNpc` sets the NPC's stored stance from it, so `clone npc` and every NPC made from a template starts in it. The fallback to dodge above is unchanged.
- With a dual wielder defending, parry works with either held weapon (the skill is parrying, not tied to a weapon). A living holding two Shields uses the first held Shield (chosen; hands allow two).
- **The command's sentences (all chosen, the owner gave none):**

| Case | Message to the actor |
|---|---|
| no argument | `Your stance is <word>.` |
| a word that is not `dodge`, `parry` or `block` | `Syntax: stance <dodge|parry|block>` |
| a stance set | `You take a <word> stance.` (also when it is already the stance: the same sentence) |

The command accepts `parry` with no weapon held and `block` with no shield held and says nothing more: the owner decided the fallback is checked at each attack, so the stance may be chosen first and wielded later. It does not reveal a hidden living, is not refused in or out of a fight, has no cooldown and costs nothing (nothing of those was asked). Only the actor is told; the room is not.

## R3. Block and shield scaling (Owner, factors chosen)

A **Shield** stores a **scaling factor** as a whole percent (80 means 80 percent, 100 means 100 percent). **Block defence = (shields skill / 10) x (factor / 100)**. Rounding **(chosen)**: computed as (shields skill x factor) / 1000 with the fraction dropped once at the end, not rounding the skill first. Example: shields 305, factor 80: 305 x 80 / 1000 = 24.4, so 24. (Rounding 305 / 10 down to 30 first and then scaling gives the same 24 here, but for shields 395 and factor 120 it gives 39 x 1.2 = 46.8 against 47.4 unrounded; one rounding at the end keeps the owner's formula exact.) Dodge defence = dodging / 10 and parry defence = parrying / 10, rounded down; neither is scaled by an item.

Starting factors (**all chosen**, the owner named only "about 80 percent" for a small shield and "about 120 percent" for a tower shield, taken as 80 and 120):

| Shield | Factor (percent) | Shields skill 600 blocks as |
|---|---|---|
| small wooden | 80 (owner's "about 80") | 48 |
| large wooden | 100 | 60 |
| large iron | 110 | 66 |
| tower | 120 (owner's "about 120") | 72 |

A Shield with no stored factor reads **100** (chosen: the neutral value, and no stored shield has a factor yet). The factor adds nothing to dodge or parry. **Shield fatigue (deferred, named place):** a shield will later also tire its user (the owner said fatigue effects of shields come later). This section name, "Shield fatigue", is the reserved place; no field, number or rule is added now (see Deferred).

## R4. Armor: a save, never a step down (Owner)

Owner: "a breastplate either deflects it or not, it should not turn a massive slash into a scratch." So armor **never changes the wound tier** and does **not** touch the roll any more. After the wound is chosen (R1 step 7):

- Every **worn `Armor` item whose `covers` list holds the hit body part** rolls **once** to save. `Clothing` and every other item class never save (a worn `Knapsack` is not `Armor`, as built).
- The item's **armor value is the percent chance to save**, reduced by the weapon's **penetration** (R5): **save chance = armor value - penetration, floor 0, ceiling 95** (Owner: accepted as sound). A save chance of 95 therefore always leaves 5 percent of blows through.
- **A save means no wound.** **Any one save stops the blow.** Items roll **separately**; chances are not added and not combined.
- Dice **(chosen)**: each rolling item draws `Next(99)` and **saves when the draw is below its chance**, so a chance of N percent is exactly N of the 100 draws. Items are taken in the order of the living's worn items; **rolling stops at the first save** (later items ask for no dice). **An item whose chance is 0 rolls nothing and asks no dice** (it cannot save).
- Text on a save: the existing deflection sentences (the "Outcome" table above), naming the item that saved: `Your blow at D's P is deflected by <armor item>.` and the other two lines. (They still say "deflected": the owner gave no new words. With a dual wielder the ` with <weapon>` suffix is kept as built.)
- Armor does not change the wound's tier, health effect, duration or bleed. An unsaved blow is exactly the wound the roll chose.

**What changes for existing armor items and tests.**
- Stored shape: **none**. `armor` stays an integer 0 or more on `Armor`; `covers` is unchanged; no migration of stored items or templates is needed. What changes is the **meaning**: the value was a number subtracted from the roll (a deflection threshold: armor 40 turned a roll below 70 into a deflection); it is now a percent chance to save (armor 40 saves 40 percent of the blows that reach it, before penetration). So every existing armor item changes its protection: a value of 20 was a modest threshold and is now a 20 percent save; a value above 100 was an extreme threshold and is now capped at the 95 ceiling (after penetration is subtracted). **The live database was not read here, so how many armor items exist and what values they carry is not known** (Open point 6).
- The armor value has no upper bound in the data today (specs/WOUNDS.md Open point 8) and none is added: the 95 ceiling is on the save chance only. The website label and hint change (R8).
- Tests that assert the old meaning (written by card t_a9736984 and later, list from a search of `MUD.Tests`, **not run and not verified**): in `CombatRoundTests` the four tests `AnAdjustedRollOf29IsDeflected_NamingTheArmorItem_AndAnAdjustedRollOf30Passes`, `TheArmorOfAllWornItemsThatCoverThePartAddsUp_AndItemsThatDoNotCoverItAddNothing`, `ArmorAbove71DeflectsEvenARollOf100` and `OnlyWornArmorProtects_ClothingAndPlainItemsNeverCount` are rewritten for saves. **Every test that feeds the dice** (`FixedDice`: `CombatRoundTests`, `CombatTests`, `DeathTests`, `FightingStyleTests`) changes: the roll is now `Next(99)` (0..99, not 0..100), the miss and the armor steps differ, and a saving armor item adds dice calls. Item property, template, container and web tests that only store `armor` and `covers` are unaffected by the meaning change (they gain tests for the new fields, R8). The code card states the exact list.

## R5. Per-weapon fields: miss line and penetration

Each weapon (class `Weapon`) and each innate weapon (R6) has:

- **Miss line** (whole number, the net roll below which an attack misses). **Replaces the global constant `Fight.MissBelow` = 30**, which is removed once built. A weapon with no stored miss line reads **30** (chosen: today's line, so a stored weapon behaves as before in this respect). Valid range **0 to 100 (chosen)**, the range of the bands; a rule for it is the only validation.
- **Penetration** (whole number 0 or more, subtracted from every armor save chance, R4). A weapon with no stored penetration reads **0** (chosen).
- The weapon's **wound bands** are as built. **Shape of the bands** is how the owner makes the damage types feel different (R6); nothing else in the code distinguishes a damage type: the `damage` field only picks the skill that enters the roll (specs/SKILLS.md 3.7).

## R6. Damage type feel: starting values (all chosen)

The owner's brief: **blunt** dependable but less damaging; **piercing** hit or miss and potentially lethal. Blunt bands cover the whole net range from the miss line with small and medium wounds and no catastrophic wound; piercing leaves a **gap** (glancing blows) between its miss line and its first band, with serious and catastrophic wounds at the top. **Everything below is chosen**, including the miss lines, penetrations, band edges and the wound ids used, and is written for the library of specs/WOUNDS.md 11c (ids exist there). Percentages are for an equal-skill fight (net roll = the roll, 100 values 0..99; counts of net values are the percent).

| Damage type | Miss line | Penetration | Bands (net roll -> wound), all `part: any` | Outcomes at equal skill |
|---|---|---|---|---|
| **blunt** | 15 | 15 | 15-59 `bruise`; 60-89 `contusion`; 90-100 `crushed_ribs` | miss 15, bruise 45, contusion 30, crushed ribs 10; no gap, no catastrophic |
| **slashing** | 25 | 10 | 25-54 `scratch`; 55-84 `gash`; 85-97 `nasty_slash`; 98-100 `savage_slash` | miss 25, scratch 30, gash 30, nasty slash 13, savage slash 2 |
| **cleaving** | 35 | 25 | 35-49 `chip`; 50-74 `chop`; 75-92 `deep_chop`; 93-100 `cleave` | miss 35, chip 15, chop 25, deep chop 18, cleave 7 |
| **piercing** | 40 | 35 | 55-69 `puncture`; 70-89 `deep_stab`; 90-100 `impalement` | miss 40, glancing (net 40-54, no wound) 15, puncture 15, deep stab 20, impalement 10 |

Why these shapes, as chosen (not owner rules): blunt has the lowest miss line (15, "dependable"), the highest hit rate (85 percent) and a thin serious band, and no catastrophic wound; piercing has the highest miss line (40), a 15 percent glance gap, but 30 percent serious or worse of all attacks (against blunt 10, slashing 15, cleaving 25), and the highest penetration (35); cleaving sits between slashing and piercing, with a penetration of 25 for axes against armor; slashing is the middle weapon with the lowest penetration (10). The `prick` (very small piercing) is deliberately not in the piercing bands: its place is the glancing gap. `pulverized` (catastrophic blunt) is in no band: "no catastrophic" (R6 **reading**: the owner's "small and medium wounds" for blunt is read as the library's very small, small and serious tiers, the owner's wording having no "medium" tier; the thin `crushed_ribs` band at the top is that reading's serious tier. If "medium" meant only the two lowest tiers, `crushed_ribs` is dropped and bruise 15-59, contusion 60-100 follows, an Open point.)

**Innate weapons (chosen), the "unarmed" weapons.** Both have `damage: blunt` (so unarmed attacks use the blunt skill in (innate damage + unarmed) / 2), no catastrophic wound, penetration 0:

| Innate weapon | Miss line | Penetration | Bands | Outcomes at equal skill |
|---|---|---|---|---|
| **fists** | 25 | 0 | 25-84 `bruise`; 85-100 `contusion` | miss 25, bruise 60, contusion 15 |
| **feet** | 30 | 0 | 30-69 `bruise`; 70-100 `contusion` | miss 30, bruise 40, contusion 30 |

**The burn of Fire Arrow (chosen shape; the spell itself is deferred).** A burn is a fire damage type; **the four fire wounds now exist (WOUNDS 11d, card t_609d18b6) with those ids**. Built: Fire Arrow (SPELLS 9.1) uses these values, with an offence of 0 and the target's stance defence. Miss line 20, penetration 60 (fire reaches through armor; chosen), bands `any`: 20-44 `singe` (very small), 45-74 `burn` (small), 75-94 `deep_burn` (serious), 95-100 `immolation` (catastrophic). At equal skill: miss 20, singe 25, burn 30, deep burn 20, immolation 5. How a spell's offence skill and the target's defence enter the roll is **not decided** (spell skills are deferred, Open point 5).

**Where the starting values live.** The shipped weapon templates (`MUD.Core/ItemTemplates/weapon-templates.json`, 16 templates) are updated by the code card to carry the row of their damage type (the same row for light and heavy weapons alike; a heavier weapon does not differ yet, Open point 7). The seeder never overwrites an existing template, so **a live database keeps its stored templates unchanged** until the owner decides a migration (Open point 8). An item or template with no `missLine` or `penetration` keeps behaving as a weapon with the defaults of R5 (miss line 30, penetration 0); its old bands start at 30 or above, so an old band set (scratch 30-60, gash 61-90, nasty slash 91-100) still works, only shifted by the new roll range and skills.

## R7. Worked examples

Skill reading used: a fighter with slashing 500 and single-weapon 300 has attack skill value (500 + 300) / 2 = 400, offence 40. **Net roll = roll + offence - defence.**

**A. A tower shield block, a plate save.** The attacker (slashing 500, single-weapon 300, offence 40) wields a sabre (slashing row of R6: miss line 25, penetration 10). The defender is in `block` stance, holds a tower shield (factor 120) and has shields 600: defence = 600 x 120 / 1000 = **72**. Wearing a plate cuirass (armor 70, covers torso). Dice: roll **88**, body part number **4** (torso), save roll **41**.
Net = 88 + 40 - 72 = **56**. 56 is not below the miss line 25. Torso. Slashing band 55-84 = **gash**. The cuirass covers the torso: save chance = 70 - 10 = **60** percent; draw 41 is below 60: **saved**, no wound. Text (the existing deflection line): `Your blow at <D>'s torso is deflected by a plate cuirass.` Dice asked: 88, 4, 41.
*Without the shield*: the same defender dodging (dodging 300, defence 30): net = 88 + 40 - 30 = 98, the band 98-100 = **savage slash**, and the same plate save (60 percent) is all that would stop it. The shield moved the wound from catastrophic to a small one.

**B. The same blow, the plate does not save.** As A with the save roll **83**: 83 is not below 60: not saved. The defender gets a **gash** (specs/WOUNDS.md 11c: health -100, fatigue -50, 45 heartbeats). Dice asked: 88, 4, 83. Armor did not turn the gash into a scratch; it only had a 60 percent chance to stop it entirely.

**C. Piercing, penetration beats thin armor.** The attacker (piercing 500, single-weapon 300, offence 40) wields a rapier (piercing row: miss line 40, penetration 35). The defender dodges (dodging 200, defence 20) and wears a leather jerkin (armor 30, torso) and chainmail (armor 50, torso). Dice: roll **60**, part **5** (torso), then saves.
Net = 60 + 40 - 20 = **80**. Piercing band 70-89 = **deep stab**. Leather: 30 - 35 = -5, floor 0: chance 0, **rolls nothing**. Chainmail: 50 - 35 = **15** percent; save roll **70** is not below 15: not saved. Deep stab inflicted (health -350, bleeds; peak 800, specs/WOUNDS.md 11c). Dice asked: 60, 5, 70. Against a slashing sabre (penetration 10) the same chainmail would save 40 percent and the jerkin 20.

**D. A glancing blow.** Same rapier and defender. Roll **20**: net = 20 + 40 - 20 = **40**. 40 is not below the miss line 40: not a miss, so a part is picked (head, number 0) and the bands are looked at: the first band starts at 55, none holds 40: **glancing blow**, no wound, no armor roll. Text: `You hit <D>'s head with ..., but wound nothing.` (the existing no-wound line). Dice asked: 20, 0.

**E. A miss.** Same, roll **10**: net **30** is below 40: `You miss <D>.` Dice asked: 10 only.

**F. A net roll above 100.** The attacker (blunt 900, single-weapon 800: value 850, offence 85) wields a mace (blunt row: miss line 15, penetration 15). The defender is in dodge stance (dodging 100, defence 10), unarmored. Roll **90**, part 4 (torso). Net = 90 + 85 - 10 = **165**, counted as 100: top band 90-100 = **crushed ribs** (health -300, fatigue -100, alacrity -50). Blunt has no catastrophic band, so a master of the mace never exceeds this. No armor to save. Dice asked: 90, 4.

## R8. Stored fields this adds (the later code card builds them)

All additive, omitted when default, a stored document without them loads as before.

| Field | On | Stored key | Default and omitted when | Rule (all chosen) |
|---|---|---|---|---|
| miss line | `Weapon` | `missLine` | 30 | whole number 0..100 |
| penetration | `Weapon` | `penetration` | 0 | whole number 0 or more |
| scaling factor (percent) | `Shield` | `scaling` | 100 | whole number 0 or more (80 = 80 percent) |
| stance | `Living` (players and NPCs) | `stance` | `dodge` | one of `dodge`, `parry`, `block`; an unknown stored word reads `dodge` |
| innate weapons | `Living` | `innate` | the shipped pair, fists and feet | list of records (below); a stored non-empty list replaces the pair |

An **innate weapon record**: `name` (the text in messages, `fists`, `feet`; chosen), `damage` (piercing, slashing, cleaving or blunt), `missLine`, `penetration`, `woundBands` (the same band list as a Weapon). The shipped pair is an embedded file (like `wound-types.json`; name chosen: `MUD.Core/Fighting/innate-weapons.json`) so it is data, not code. Which innate weapon an unarmed attack uses: the **first** of the living's innate weapons (fists by default) (**reading**: the owner did not say whether feet are a second attack, a kick command or nothing; Open point 3). A `stance` of a living is persisted with the player's document and saved with the player; NPCs are not stored today, so an NPC's stance is runtime only.

**Item field ownership.** `missLine` and `penetration` are owned by `Weapon` only; `scaling` by `Shield` only; a field a class does not own is cleared on save, as every kind rule says (specs/ITEM_KINDS.md section 2), flat in `ItemProperties` like `woundBands`, copied by `ItemTemplate` and `ToItem()`.

**Area file keys (item rewards, specs/ROOM_FILES.md).** `missLine` and `penetration` (weapon reward), `scaling` (shield reward; `kind: shield` is a kind word already), integers, a given key wins over the template's, written by `export` only when not the default, a key not for the reward's kind is a validation error in the same style as `polearm` and `damage`. These only matter with a `template:` reward or with bands: **wound bands, `armor` and `covers` still have no area-file key** (specs/ITEM_TEMPLATES.md), so an inline weapon reward has no bands; the keys are listed because the owner asked for the area keys, and the gap is Open point 9. There is no key for `stance` or `innate` (livings are not in area files).

**Admin API (specs/ADMIN_API.md "Item templates").** `ItemTemplateRecord` gets additive `optional int32 miss_line = 26`, `int32 penetration = 27`, `optional int32 scaling = 28` (the next numbers after `polearm` = 25; `optional` so an absent value is the default 30 / 100 and a client that does not send them leaves it); `INVALID` field errors `MissLine`, `Penetration`, `Scaling` with fixed sentences (chosen wording like the others); the audit lists the three. The NPC template record `NpcTemplateRecord` (last field `version` = 18) gets additive `repeated InnateWeaponRecord innate = 19` with `InnateWeaponRecord { name, damage, miss_line, penetration, repeated WoundBandRecord wound_bands }`, copied to the NPC by `clone`. No admin record carries `stance` (nothing in the owner's decisions asked to edit it): neither `PlayerDetail` nor `NpcTemplateRecord` gets it (Open point 4).

**Website (specs/WEB_BLAZOR.md Appendix G, item template page).** *Weapon wounds* section (`#it-wounds-section`): two number fields beside `#it-polearm` and `#it-damage`, `#it-miss-line` (0..100, hint "Net roll below this misses") and `#it-penetration` (0 or more, hint "Subtracted from the armor save chance"). *Armor* section: `#it-armor` is relabelled "Armor (percent chance to save)" with a hint that the weapon's penetration is subtracted and the chance never exceeds 95; the field, `covers` and the rules are otherwise unchanged. A new collapsible *Shield* section (`<details id="it-shield-section">`, Shield kind only, pinned Save bar, arrow at the left as every section) with `#it-scaling` ("Scaling (percent)", whole number 0 or more, hint "100 = no change; 80 small wooden, 120 tower"); the presenter applies the same rules as core before sending, like the other fields. Changing the kind away from Weapon or Shield drops these fields with the existing kind note. **No editor exists for innate weapons**: the NPC templates page is a read-only placeholder (specs/WEB.md "NPC templates page"), so the `innate` section waits for the NPC template editor card (Open point 4). The player editor shows no stance.

## R9. Offhand attacks and the roll (Owner decision of 2026-12-17, in prose)

A fighter whose held items make the style dual wielding (specs/SKILLS.md 3.7) attacks with **each** held weapon in a round, the main hand weapon (the first held weapon) and then the offhand weapon (the second). **Each attack is a complete, separate resolution of R1**: its own roll, its own net roll, its own miss line, its own body part, its own band lookup, its own armor saves and its own penetration, the weapon's. The two blows of one hand pair can miss and hit independently, land on different body parts, and the second can be saved by armor that did not save the first (every blow rolls its own saves). The defender's defence is the **same number for both blows** (one stance, one defensive skill, worked out at each attack from what the defender holds at that moment: a defender who parries or blocks gets the same defence value against each of the two). The **offhand attack counts the dual-wielding skill twice**: its offence is built from (damage skill of the offhand weapon + 2 x dual-wielding skill) / 3 rounded down, then divided by 10, while the main hand uses (damage skill + dual-wielding skill) / 2 as every other style does. Example: damage skills slashing 500 (main sabre) and piercing 400 (offhand stiletto), dual-wielding 600: main value (500 + 600) / 2 = 550, offence 55; offhand value (400 + 2 x 600) / 3 = 533, offence 53. Against a dodger of defence 30, a main roll of 50 gives net 75 (sabre: gash), an offhand roll of 20 gives net 43 (stiletto piercing row: miss line 40, not a miss; first band at 55: a glancing blow). All blows of the round, both sides, are applied together and only then does each defender's death check run (as built). Dice are asked in the order: attacker main hand attack (roll, part, saves), attacker offhand attack (same), then the defender's attacks (**new order inside one attack: roll, then part, then the saving rolls of the covering armor items in worn order**). Skills therefore **do** change every roll now: the sentence "Skills do not change any roll" of the built text is superseded.

## R10. The round, in order (summary)

For one attack: (1) roll `Next(99)`; (2) net = roll + offence - defence; (3) net below the weapon's miss line: miss, stop; (4) body part `Next(20)`; (5) the band for the part holding min(net, 100): none = glancing blow (no wound), stop; (6) for each worn `Armor` covering the part, in worn order, with chance = clamp(armor - penetration, 0, 95) above 0, draw `Next(99)`: below the chance = saved (deflected), stop; (7) otherwise the wound is inflicted (applied after all blows of the round). Fights, `attack`, `yield`, the tick, simultaneity, death and the texts not named here are unchanged.

## R11. Deferred (not decided, nothing invented)

- **Fatigue of shields** (the owner said it comes later): "Shield fatigue" is the reserved name for a section here and for later Shield fields; no number, field or rule exists.
- **Spell skills** (the skill that powers a spell and how the spell's attack enters the roll): the Fire Arrow burn above is only a shape for the wound side; its offence, defence, miss line source and the spell's cost are not decided.
- **Armor layers** beyond separate saves: no layering order, no wear-and-tear, no armor that is damaged by a save, no coverage ranking and no cap on how many items may cover one part (a living can save with several items; each rolls separately).
- Also not built: a kick command or any use of feet (Open point 3), a message that names the stance or the fallback, any display of the stance, damage or wear of weapons and shields, and the website editor for innate weapons.

## R12. Open points (nothing here is decided; the code card must not guess silently)

1. **"Small and medium wounds" for blunt.** The library has tiers very small, small, serious and catastrophic, no "medium". I read it as every tier below catastrophic and gave blunt a thin `crushed_ribs` (serious) band. If the owner meant only the two lowest tiers, drop `crushed_ribs` (blunt then only bruises and contusions; the 10 percent becomes contusion).
2. **Rounding.** The owner confirmed "skill divided by 10" and gave no rounding for a skill that is not a multiple of 10; chosen: round down once (R1, R3). A fraction would change only a few net points.
3. **Feet and fists.** The owner asked for starting values for fists and feet but not when feet are used. Chosen: an unarmed attack uses the first innate weapon (fists) once per round; feet are stored but nothing uses them. Also undecided: whether an unarmed fighter attacks with two fists like a dual wielder (the style table gives `unarmed` one attack).
4. **Where stance and innate weapons are edited.** No admin record or page edits a living's stance or innate weapons (the player editor and the NPC template placeholder carry neither). Does an NPC template store a starting stance? Does the player editor show a player's stance? Not asked.
5. **Spell attacks.** Which skill a spell uses for offence, whether the target's stance defends against a spell (dodging a Fire Arrow is plausible, blocking with a shield too) and whether a burn is saved by armor at all (the owner's save rule is for "each worn Armor item covering the hit body part", which a burn would meet) are undecided. The Fire Arrow row above is a shape only, and the fire wounds do not exist.
6. **Live armor values.** Meaning changes from threshold to percent with no migration; I could not read the live database. If items carry values chosen as thresholds (for example 40 to stop most blows), they are now weaker or stronger than intended; the owner may want to re-set them.
7. **Weapon variety within a damage type.** The starting rows give a stiletto and an estoc the same bands, miss line and penetration; only the damage type differs. The owner asked "per damage type"; per-weapon tuning is possible through the stored fields.
8. **Live weapon templates.** The seeder never overwrites, so live templates keep their old bands and the default miss line 30 and penetration 0. A one-time migration that sets `missLine`, `penetration` and bands from the damage type (like `FightingStylesMigration`) would change website edits; whether to run one, and whether it may replace bands, is the owner's call. Not specified here.
9. **Bands, armor and covers have no area-file key** (specs/ITEM_TEMPLATES.md), so the new `missLine`, `penetration` and `scaling` keys do not make an inline reward a usable weapon by themselves. The owner asked for the keys; whether to add the rest is not decided.
10. **The stance command's silences.** It accepts `parry` and `block` with nothing wielded and does not say the defence will fall back; fallback produces no message; the stance word list could later gain more. Whether a creator or the player wants a warning was not asked, so none is invented.
11. **Armor with a save chance of 0.** An item whose chance after penetration is 0 asks no dice (chosen, saves a call). If the owner wants one dice call per covering item whatever its chance (simpler for tests), say so.
12. **Specs not touched by this card.** specs/ITEM_KINDS.md ("a Shield has no numbers", "the shield's numbers and the stance command (owner's next step)"), specs/ITEM_TEMPLATES.md (armor and weapon field descriptions, the shipped weapon band table) and the index README describe the pre-revision state; the code card updates them with the build.
