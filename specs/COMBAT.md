# Combat, first slice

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
| hit, no wound (no weapon, or no band matches) | `You hit D's P, but wound nothing.` | `A hits your P, but wounds nothing.` | `A hits D's P, but wounds nothing.` |
| wound inflicted | `You inflict a <wound> on D's P.` | `A inflicts a <wound> on your P.` | `A inflicts a <wound> on D's P.` |

`<armor item>` is the short description of the worn item covering P with the highest armor value (the first of them when equal). `<wound>` is the wound type's name. The wound type's own `inflicted` messages (WOUNDS.md 7.1) are not used by a round; only the `wound` creator command sends them. **Dual wielding (owner 2026-12-17, specs/SKILLS.md 3.7).** A fighter whose held items make the style dual wielding attacks with EACH held weapon in a round: the main hand weapon (the first held weapon) and then the offhand weapon (the second), each resolved separately by `Fight.Resolve` with its own roll and body part. Every other fighter attacks once, with the first held weapon, as before. Every text of a dual wielder's attack names the weapon, `You miss <D> with <weapon short description>.`, `<A> misses you with <weapon>.`, `Your blow at D's P is deflected by <armor> with <weapon>.`, `You hit D's P with <weapon>, but wound nothing.`, `You inflict a <wound> on D's P with <weapon>.` (the same for the defender and the room). All blows of the round (both sides) are applied, and only then does each defender's death check run. Dice are asked in the order: attacker's main hand, attacker's offhand, defender's attacks. Skills do not change any roll: the attack skill value (specs/SKILLS.md 3.7) is not read by combat.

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
