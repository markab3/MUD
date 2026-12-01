# Combat, first slice

Purpose: the smallest start of combat. A living can `attack` another living, core remembers who fights whom, and while two fighters share a room core reports every few heartbeats that they continue fighting. Nothing is hurt yet.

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

On success the target (if it has output) sees `<Actor> attacks you!` and the rest of the room sees `<Actor> attacks <name>.`. Names are short descriptions; the capital is applied only at the start of a sentence (`Living.SentenceName`).

## The tick

`World.doHeartbeat` calls `Combat.Heartbeat()` after the players and the indexed heartbeats, so a fight with an NPC needs no NPC heartbeat entry. For each fight whose two are in the same room, a per-fight counter goes up by one. Every `Combat.HeartbeatsPerRound` (3, about 6 s) heartbeats the room hears two lines, one per side, e.g. `Maurlorn continues fighting giant rat.` and `Giant rat continues fighting Maurlorn.`, and the counter restarts. While the two are in different rooms the fight is kept, silent, and the counter does not move; it continues from where it was when they meet again.

## Ending

A fight ends when either living leaves the world: `World.RemovePlayer` (which Quit and disconnect go through) calls `EndFightsOf`. There is no NPC removal path yet; when there is, it must call the same method.

## Deliberately missing

Damage and stat changes, death, fleeing or any command to stop fighting, Before/After hooks and events, NPC creation, and any effect of concealment (attacking while hidden does not reveal). `look`, `who`, `status` and the website do not show fights.
