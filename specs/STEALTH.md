# Stealth: the hidden state

The core half of hiding (owner request 2026-11-30: a hidden living does not appear in the room description, cannot be targeted by normal
commands such as `look`, and stops hiding when it moves or talks). The guild module and its `hide` command are a separate card; this
document is what core provides to it.

## The flag

`Living.IsHidden`, with `Hide()` and `Reveal()`, is a **runtime** flag held by one small type, `Concealment` (`MUD.Core/GameObjects/Concealment.cs`),
which also holds the visibility rule. Nothing about it is stored: a restart, a quit or a disconnect leaves everyone visible, and a saved player
document is byte-for-byte what it was before (a test checks both). Players and NPCs can both be hidden.

## The visibility rule

A hidden living is invisible to **others**, never to itself (`Living.IsVisibleTo(viewer)`). It is used in exactly two places:

- `Room.Examine(examiner)` leaves a hidden occupant out of the "is here / are here" line for anyone but that occupant.
- `Living.MatchObjects` leaves a hidden occupant out of the searched room occupants unless the searcher is that occupant. So `look`, `attack`
  (when it exists), or anything else that resolves a room occupant finds nothing ("There is no ann to look at.").

Not changed: the hider sees the room normally and can look at itself; say, leave and arrive messages are heard as before; `who`, `tell <name>`
and `chat` do not target a room occupant and are unchanged; `Room.Occupants` still holds everyone, so the admin API and the website show every
occupant. The creator commands `behavior` and `applystatus` pass `seeHidden: true` to `MatchObjects` so creators can still find a hidden living.

## The reveal rule

Core ends hiding, so a stopped module can never leave someone hidden for good:

- **Move**: `Living.MoveToRoom` (any reason: walk, teleport, forced) reveals when the move is committed, before the leave message.
- **Talk**: `say`, `tell` and `chat` reveal before the words are delivered. An empty message (refused) does not.
- **Quit**: `Player.Quit` clears it.

The living is told once, "You are no longer hidden." Nothing else reveals: get, drop, look, wear and attack leave the state alone.

## The module action

`living.conceal`: target one living (player or NPC) by entity id, no payload. Idempotent (concealing a hidden living changes nothing). Refused when
the target is missing or is not a living. Gated by the grant `emit:living.conceal`; runs on the game thread like the other actions; it is not a
Before/After event and writes nothing to the log beyond the usual refusal line. SDK: `ModuleEvents.ConcealLiving(id)` and
`ModuleContext.ConcealLivingAsync(id)`. There is no reveal action. A new string-named event is additive under MODULES.md (any other event name is
accepted as a plain event; core adds actions without a contract version bump), so the contract version is unchanged.

## What it does not do

No skill checks or chance of failure, no detection or perception of hidden livings, no hidden items, no restriction on hiding in a fight, and
no rule for attacking while hidden (an attack does not reveal; the combat card decides nothing about it).
