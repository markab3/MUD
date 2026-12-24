# Integration tests: get, drop, inventory

Pass 2026-12-20 #2 (card t_6a3c97c1, branch idletest-2026-12-20-2). Automated in `MUD.Tests/GetDropInventoryIntegrationTests.cs` (ids GDI-nn are in
the test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (fake clock,
fakes for repositories, no Mongo, no network), so command resolution, object matching, the `ItemMove` path, weight rule and output are exercised
together. Sources of expected results: help text and messages of `GetCommand`, `DropCommand`, `InventoryCommand` (`MUD.Core/Commands/Living`),
`specs/ITEM_KINDS.md` section 3 rules 2 to 5 (carry limit 6400 = 40 lb, total weight), `specs/LIVING_STATS.md` (only `get` enforces the limit),
and the comments in `Living.Match` (quantity `2 swords`, ordinal `sword 2`).

Not in this pass: `put` and `get ... from` (own Containers pass), wear/wield/remove/lower (own pass; here a held or worn item is only used to check the
refusal hints of `drop`), the `item.take` / `item.drop` behavior hooks, write-through saving to Mongo (no Mongo; the fakes accept saves silently).

Common precondition: Ann and Bob are logged-in players in the hall, Cy is a logged-in player in the cellar; all three are in `World.Players`.
Items are plain `InventoryItem`s (handle = last word of the short description) unless stated.
Run: `dotnet test MUD.Tests --filter GetDropInventoryIntegrationTests`.

Result of the run on 2026-12-20 (hermes at d28257e plus this branch): **29 passed, 3 skipped (open findings), 0 failed** (the skipped ones were run
before skipping: they failed as described below). Whole `MUD.Tests` project: 3003 passed, 5 skipped (these 3 plus the 2 of the Communication pass), 0 failed.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| GDI-01 | get from the floor | floor has grey rock; Ann: `get rock` | Ann `You get grey rock.`; Bob `Ann gets grey rock.`; Cy nothing; rock in Ann's inventory, gone from the room | as expected | passed |
| GDI-02 | get something not here | rock in the cellar; Ann: `get rock` | `You can't get any rock.`; Bob nothing; nothing moves | as expected | passed |
| GDI-03 | get with no object | Ann: `get`, `get   ` | `Get what? Syntax: get <object>`; floor unchanged | as expected | passed |
| GDI-04 | get by plural | two coins (plural `coins`) and a rock; Ann: `get coins` | both coins taken, rock stays, one message `You get iron coin and iron coin.` | as expected | passed |
| GDI-05 | get with quantity | three coins; Ann: `get 2 coins` | two taken, one stays | as expected | passed |
| GDI-06 | get with trailing ordinal | two short swords; Ann: `get sword 2` | the second sword only (the code comment in `Living.Match`: "sword 2 would get the second sword") | **both swords are taken** | **failed**, now **fixed** (GDI-F1 fixed with the ordinal PR), test runs |
| GDI-07 | weight limit, exactly reached | Ann carries 6300; floor brick 100; `get brick` | taken (limit is "not more than" 6400) | as expected, carried 6400 | passed |
| GDI-08 | weight limit, one over | Ann carries 6301; brick 100; `get brick` | `You can't carry any more: a brick is too heavy.`; brick stays; Bob hears nothing | as expected | passed |
| GDI-09 | partial take | Ann carries 6150; bars 200, 200, 40; `get bars` | first and third bar taken, the second refused with the too-heavy line, carried 6390 | as expected | passed |
| GDI-10 | another player's item | Bob carries a rock; Ann: `get rock` | `You can't get any rock.`; Bob keeps it | as expected | passed |
| GDI-11 | own carried item | Ann carries a rock; `get rock` | `You can't get any rock.`; no change | as expected | passed |
| GDI-12 | drop | Ann carries rock; `drop rock` | Ann `You drop grey rock.`; Bob `Ann drops grey rock.`; Cy nothing; rock on the floor | as expected | passed |
| GDI-13 | drop what is on the floor only | floor rock, Ann carries nothing; `drop rock` | `You don't have any rock to drop.`; floor unchanged; Bob nothing | as expected | passed |
| GDI-14 | drop with no object | Ann: `drop`, `drop   ` | `Drop what? Syntax: drop <object>`; inventory unchanged | as expected | passed |
| GDI-15 | drop by plural | Ann carries two coins and a rock; `drop coins` | both coins dropped, rock kept, one message | as expected | passed |
| GDI-16 | drop a held item | Ann holds a torch; `drop torch` | `You are holding a torch: lower it first.`; nothing moves | as expected | passed |
| GDI-17 | drop a worn item | Ann wears a robe; `drop robe` | `You are wearing a robe: remove it first.`; nothing moves | as expected | passed |
| GDI-18 | round trip and weight | rock 250 on the floor; `get rock`, `drop rock` | carried weight 250 then 0; floor and inventory as at the start | as expected | passed |
| GDI-19 | hand over through the floor | Ann drops, Bob gets | rock ends with Bob; Ann is told `Bob gets grey rock.` | as expected | passed |
| GDI-20 | an occupant is not an item | Ann: `get bob` | `You can't get any bob.`; Bob stays in the room | as expected | passed |
| GDI-21 | inventory, nothing | Ann: `inventory` | `You have nothing.` + CRLF | as expected | passed |
| GDI-22 | inventory sections and aliases | Ann holds a torch (left hand), wears a robe, carries rock and coin; `inventory`, `i`, `eq`, `equipment` | `Holding: a torch (left hand)`, `Wearing: a robe`, `Carrying: a grey rock and an iron coin`, in that order, one line each | as expected for all four words | passed |
| GDI-23 | empty sections omitted | Ann carries a rock; `i` | only `Carrying: a grey rock` | as expected | passed |
| GDI-24 | inventory follows get and drop | get, `i`, drop, `i` | `Carrying: a grey rock`, then `You have nothing.` | as expected | passed |
| GDI-25 | inventory is private | Ann: `i` | Bob hears nothing | as expected | passed |
| GDI-26 | capitalised keyword, get | `Get rock`, `GET rock` | takes the rock (commands resolve case-insensitively) | rock stays on the floor, Ann is told `Get what? Syntax: get <object>` (argument lost) | **failed**, now **fixed** (COM-F1 fixed with the casekeyword PR), test runs |
| GDI-27 | capitalised keyword, drop | `Drop rock`, `DROP rock` | drops the rock | rock stays in the inventory (argument lost) | **failed**, now **fixed** (COM-F1 fixed with the casekeyword PR), test runs |

## Findings (open)

### GDI-F1: `get sword 2` does not pick the second sword; a trailing number is a zero based index with a bound that excludes the last (confirmed; FIXED with the ordinal PR)
- **Fixed with this PR (ordinal), owner decision 2026-12-21:** a trailing number N selects the Nth match counting from 1 (`sword 1` the first, `sword 2` the second). A number of 0, or larger than the number of matches, still returns all matches (unchanged fall-through). The text below describes the behaviour before the fix. `GetDropInventoryIntegrationTests.Get_WithTrailingNumber_TakesTheSecondOfTwoSwords` is no longer skipped; tests for `sword 1`, three swords, 0 and a number beyond the count were added.
- Expected: `sword 2` selects the second sword, per the comment in `Living.Match` ("so \"sword 2\" would get the second sword in the room"). `specs/SPEC.md` lists
  object matching with plurals and ordinals as "Partial", so there is no finer written requirement; the comment is the only statement of intent (the expectation is an assumption from it).
- Actual: with two swords on the floor `get sword 2` takes both. In general `ordinal < matches.Count` is tested and `matches[ordinal]` is returned, so `sword 1` returns the SECOND
  sword, `sword 0` the first, and `sword N` with N or fewer swords falls through to "all matches".
- Reproduce: remove the `Skip` on `Get_WithTrailingNumber_TakesTheSecondOfTwoSwords` and run `dotnet test MUD.Tests --filter GetDropInventoryIntegrationTests`.
- Likely cause (confirmed by reading `Living.Match`, MUD.Core/GameObjects/Living.cs): index not converted from 1-based to 0-based and the bound is off by one.
- Reach: `Match` is shared by every command that names an object (get, drop, look, wear, wield, eat, cast `at`, ...). The one-line change (`ordinalValue - 1`, `<=`) would change what
  `sword 1` means in all of them, and any content or habit relying on the current behaviour. That is a wider behaviour change, so NO fix card was filed: the owner decides.
  No existing test pins the current behaviour (searched `MUD.Tests` for ordinal forms).

### COM-F1 extends to get and drop (confirmed; FIXED with the casekeyword PR; see [communication.md](communication.md))
`Get rock`, `GET rock`, `Drop rock`, `DROP rock` are accepted as the commands but lose the argument (`StripKeyword` is case-sensitive). That confirms the hypothesis recorded in
COM-F1 that other `StripKeyword` commands are affected. Fixed with the casekeyword PR.

## Observations (no requirement found, not failures)
- `drop` of a plural that matches both a carried and a worn item tells the player about the worn one and drops the carried ones; not tested, no written requirement.
- Messages use the short description without an article (`You get grey rock.`) while `inventory` and the too-heavy line add one (`a grey rock`). Recorded as is (characterised by GDI-01 and GDI-22); no spec states the intended wording.

## Not executed
- `scripts/e2e/run.sh`: not executed. Get, drop and inventory have no website surface and the harness needs a throwaway Mongo, node and the playwright package; not attempted in this pass.
- Persistence (write-through `Player.Save` / `Room.SaveState` against Mongo): executed in card t_29c1df3a, see the last section. The in-memory fakes in this pass still do not verify what is written.
- Real Telnet input path: covered by existing `InputSanitiseTests`, not repeated.

## Real database and wire (card t_29c1df3a)

`GDI_CON_Persistence_GetDropAndPutAreWrittenThroughAndSurviveARestart` in `MUD.Tests/RealMongo/RealMongoTests.cs` against a real core and a throwaway mongod (see [README.md](README.md)).

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| GDI-P1 | `clone item` writes the player through, no `save` typed | creator clones a pouch, a stiletto and a hunting knife | the stored player's `Inventory` holds them | as expected | **passed** |
| GDI-P2 | `drop` writes the room (`Room.SaveState`) and the player | `drop knife` | the stored room has the knife in `Items`; the stored player no longer has it | as expected | **passed** |
| GDI-P3 | `get` empties the room again; the state survives a restart | `get knife`, `drop knife`, `save`, restart the core on the same database, log in, `look`, `inventory` | the room list shows the knife after the restart; the pouch is carried | as expected | **passed** |
