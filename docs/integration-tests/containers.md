# Integration tests: containers

Pass 2026-12-21 #2 (card t_b2ff6543, branch idletest-2026-12-21-2). Automated in `MUD.Tests/ContainersIntegrationTests.cs` (ids CON-nn are in the
test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (fake clock, fake
repositories, no Mongo, no network): Ann and Bob in the hall, Cy in the cellar, so who hears what is checked too. Sources of expected results:
`specs/ITEM_KINDS.md` sections 3 (rules 1 to 13) and 7 (command sentences), the help text and messages of `PutCommand`, `GetCommand`, `DropCommand`,
`WearCommand`, `WieldCommand`, `EatCommand`. `MUD.Tests/ContainerTests.cs` already unit tests the same rules; this pass adds the multi player, multi
command flows and the player visible sentences.

Not in this pass: the stored shape and the Mongo round trip (executed later in card t_29c1df3a, see the table at the end), a dead NPC dropping a pouch with its
contents (spec rule 12; `NPC.Die` is protected and needs a fight: **not executed**), the website item template page for the pouch and knapsack kinds
(website pass), the end-to-end harness `scripts/e2e/run.sh` (**not executed**: this machine has no `mongosh` and no `playwright` npm package; the
harness covers website circuits and has no container case anyway).

Common precondition: Ann and Bob are logged-in players in the hall, Cy is a logged-in player in the cellar. Items are plain `InventoryItem`s unless
stated; a handle is the LAST word of the short description (so `leather pouch` is found by `pouch`, not by `leather`).
Run: `dotnet test MUD.Tests --filter ContainersIntegrationTests`.

Result of the run on 2026-12-21 (hermes at d967181 plus this branch): **21 passed (19 methods, the mixed case theory has 3 rows), 0 failed, 0 skipped**.
Whole `MUD.Tests`: 3082 passed, 0 failed, 0 skipped. No findings. Note: the first run had 3 failures that were wrong expectations in my own test
(wear and wield sentences carry the article: `You wear a canvas knapsack.`; handle matching uses the last word only); corrected from the code, not
from a production change. No production behavior contradicted the spec.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| CON-01 | put into a carried pouch | Ann carries pouch (cap 800) and dagger (400); `put dagger in pouch` | Ann `You put steel dagger in leather pouch.`; Bob `Ann puts steel dagger in leather pouch.`; Cy nothing; dagger in the contents, not the inventory; player saved with the dagger inside | as expected | passed |
| CON-02 | get from a pouch | dagger in Ann's pouch; `get dagger from pouch` | Ann `You get steel dagger from leather pouch.`; Bob `Ann gets ... from ...`; Cy nothing; dagger carried | as expected | passed |
| CON-03 | put, mixed case | `Put dagger in pouch`, `PUT dagger IN pouch`, `put Dagger in Pouch` | works like the lower case line (regression check for COM-F1) | as expected | passed |
| CON-04 | get from, mixed case | `GET dagger FROM pouch` | dagger taken | as expected | passed |
| CON-05 | over capacity | pouch cap 800 holds dagger 400; `put hammer in pouch` (500) | `leather pouch can't hold iron hammer: it would hold more than its capacity.`; nothing moves; Bob hears nothing | as expected | passed |
| CON-06 | exactly full, own weight not counted | dagger 400 and sword 400 into cap 800 | both fit; contents weight 800, pouch total 840 | as expected | passed |
| CON-07 | many matches, each checked in turn | pouch cap 250; three coins of 100; `put coins in pouch` | first two move, third refused with the capacity sentence, one `You put iron coin and iron coin in ...`; Bob hears the same list | as expected | passed |
| CON-08 | get from by quantity and ordinal | pouch with 3 coins and 2 swords; `get 2 coins from pouch`, `get sword 2 from pouch` | first two coins; then the second sword only | as expected | passed |
| CON-09 | carried weight unchanged, limit not checked | Ann at exactly 6400; `put anvil in pouch`, `get anvil from pouch` | carried weight 6400 throughout; anvil back in the inventory | as expected | passed |
| CON-10 | pick up a full pouch from the floor | pouch with 4000 inside (total 4040) on the floor; Ann carries 2400 | Ann: `You can't carry any more: a leather pouch is too heavy.`, pouch and contents stay; Bob (empty handed) takes it, carried 4040 | as expected | passed |
| CON-11 | drop a pouch, hand over | Ann drops pouch with a dagger | pouch on the floor, dagger NOT a separate floor item; Bob `get dagger` refused; Bob gets the pouch then the dagger from it | as expected | passed |
| CON-12 | worn knapsack | Ann wears a knapsack, puts rope in it, tries to drop it, removes it, drops it | worn; rope inside; carried weight 260 (counted once); drop while worn: `You are wearing a canvas knapsack: remove it first.`; after remove and drop it lies on the floor with the rope inside; Ann carries 0 | as expected | passed |
| CON-13 | contents are not accessible | wand and bread inside a pouch | `eat bread`, `wield wand`, `drop bread` all say not found; after `get ... from pouch` eat and wield work | as expected | passed |
| CON-14 | put refusals | pouch only on the floor; target not a container; item absent; no ` in `; bare `put` | `You don't have any pouch to put things in.`; `You can't put anything in long stick: it is not a container.`; `You don't have any boulder to put away.`; `Put what? Syntax: put <object> in <container>` (twice); nothing moves; Bob silent | as expected | passed |
| CON-15 | get from refusals | empty pouch, non-container, no such container, `get from pouch` | `There is no rock in leather pouch.`; `You can't get anything from long stick: it is not a container.`; `You don't have any sack to get things from.`; `Get what from what? Syntax: get <object> from <container>`; Bob silent | as expected | passed |
| CON-16 | nesting and itself | `put pouch in pouch`; pouch (440) into knapsack cap 1000; purse total 600 into it | `You can't put leather pouch inside itself.`; pouch fits; carried weight 160+440+600 (counted once); purse refused with the capacity sentence (1040 over 1000) | as expected | passed |
| CON-17 | look at a container | knapsack on the floor holding a pouch and a rope; Bob `look knapsack`; Ann `look purse` (empty) | `A canvas knapsack.\r\nIt contains: leather pouch and hemp rope.` (inner pouch named, not opened); `A silk purse.\r\nIt is empty.`; `inventory` does not list the dagger inside | as expected | passed |
| CON-18 | capacity 0 | pouch capacity 0; `put feather in pouch` (weight 1) | capacity sentence; nothing inside | as expected | passed |
| CON-19 | held item | Ann wields a torch; `put torch in pouch`; `lower torch`; again | `You are holding a pine torch: lower it first.`; after lower the put succeeds | as expected | passed |
| CON-20 | dead NPC drops a pouch with its contents (rule 12) | NPC carrying a pouch with a dagger dies | pouch on the floor with the dagger inside | not run: `NPC.Die` is protected and needs a fight | **not executed** |
| CON-21 | harness `scripts/e2e/run.sh` | run the end-to-end harness | n/a | no `mongosh` and no `playwright` here | **not executed** (blocked by environment) |

Not exercised: spec rule 7 says an item of weight 0 may be put into a capacity 0 container (CON-18 uses weight 1).

## Real database and wire (card t_29c1df3a)

`MUD.Tests/RealMongo/RealMongoTests.cs`, `GDI_CON_Persistence_GetDropAndPutAreWrittenThroughAndSurviveARestart`, against a real core and a throwaway mongod (see [README.md](README.md)).

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| CON-P1 | `put` writes the player through; stored shape of a pouch | pouch (made through the admin API, kind pouch, capacity 8000) and stiletto carried; `put stiletto in pouch`; read the player | `Inventory` has one item, the pouch (`_t` ending in `Pouch`, `capacity`), whose `contents` list holds the stiletto | as expected | **passed** |
| CON-P2 | contents survive a restart | `save`, restart the core, log in, `inventory`, `get stiletto from pouch` | the pouch is carried and gives up the stiletto | as expected | **passed** |
| CON-20 | dead NPC drops a pouch with its contents | unchanged | pouch on the floor with its contents | still needs a fight; not attempted | **not executed** |
| CON-21 | harness `scripts/e2e/run.sh` | the harness has no container step | n/a | not run | **not executed** (no case) |
