# Integration tests: stealth (hidden state) and search

Pass 2026-12-22 #4 (card t_0aa9d1fe, branch idletest-2026-12-22-4). Automated in `MUD.Tests/StealthIntegrationTests.cs` (ids SL-nn are in the test
comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (fake clock, fake
repositories, no Mongo, no network): Ann and Bob in the hall, Cy in the cellar (hall --north--> cellar), so who hears what is checked too. The players
share the world's own command queue, as they do live, so the timed `search` runs through the real `CommandQueue.DelayThen`.
Sources of expected results: `specs/STEALTH.md` (the flag, the visibility rule, the reveal rule), the messages of `AttackCommand`, `YieldCommand`,
`SearchCommand`, and the search component (`MUD.Core/Components/Search.cs`, ROOM_FILES). Unit level checks already exist in `StealthTests.cs`,
`ConcealActionTests.cs` and `SearchBleedingComponentTests.cs`; this pass adds the typed, multi player flows (including attack, which StealthTests does not
drive through the command, and `search` through the queue with the delay).

The hide command is a learned command of the thievesguild module (MODULES 5.4); core only provides the state. Cases put Ann into the hidden state with
`Living.Hide()`, the call made by the module's `living.conceal` action. The module command itself (`hide`, learned command, module host) is **not
executed** here (module pass).

Common precondition: Ann and Bob are logged-in players in the hall, Cy is a logged-in player in the cellar. Run:
`dotnet test MUD.Tests --filter StealthIntegrationTests`.

Result of the run on 2026-12-22 (hermes at 88fc896 plus this branch): **21 passed, 0 failed, 0 skipped**. Whole `MUD.Tests`: 3323 passed, 0 failed,
1 skipped (the existing `StanceIntegrationTests...GoingBackToDodge...`, finding ST-F1, not from this pass). No findings. Note: the first runs had
failures that were wrong expectations or harness set up in my own test, corrected from the code, not from a production change: (a) the players used their
own command queue while `SearchCommand` is built on the world's DI queue, so the delayed search never ran (fix: players share the world's queue);
(b) a fixture item short description carried the article (`a brass key`), but the convention is no article (`brass key`: the messages add it); (c) a
join message was not cleared before the look in SL-14.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| SL-01 | hidden player is left out of the room view | Ann hidden; Bob `look`; Ann `look` | Bob sees the hall without Ann or any "is here" line; Ann sees `Bob is here.` and not herself; Ann still hidden; nobody else hears | as expected | passed |
| SL-02 | look at a hidden player | Ann hidden; Bob `look ann`; Ann `look ann` | Bob: `There is no ann to look at.`; Ann can look at herself; still hidden | as expected | passed |
| SL-03 | attack a hidden player | Ann hidden; Bob `attack ann` | `There is no ann here to attack.`; no fight; Ann hears nothing and stays hidden | as expected | passed |
| SL-04 | walking reveals | Ann hidden; Ann `north` | Ann told `You are no longer hidden.` once; Bob hears the leave, Cy the arrival; Cy `look` now shows `Ann is here.` | as expected | passed |
| SL-05 | say reveals; empty say does not | Ann hidden; `say`, `say   `, `say hello` | first two: still hidden, no reveal text; `say hello`: revealed once, Bob hears hello, Cy nothing; Bob `look` shows Ann | as expected | passed |
| SL-06 | tell reveals | Ann hidden; `tell cy hello` | revealed, Cy hears it, Bob nothing | as expected | passed |
| SL-07 | chat reveals | Ann hidden; `chat hello all` | revealed, Cy hears it | as expected | passed |
| SL-08 | attack reveals before the attack messages | Ann hidden; `attack bob` | Ann hears `You are no longer hidden.` then `You attack Bob.`; Bob told `Ann attacks you!`; a fight exists | as expected | passed |
| SL-09 | attack refusals do not reveal | Ann hidden; `attack`, `attack nobody`, `attack ann` | `Attack whom? Syntax: attack <target>`, `There is no nobody here to attack.`, `You can't attack yourself.`; still hidden; Bob silent | as expected | passed |
| SL-10 | yield does not reveal | Ann attacks Bob, then hides; `yield` | `You yield to ...`; still hidden | as expected | passed |
| SL-11 | other actions do not reveal | Ann hidden; get, inventory, wear, drop, look, exits, stance | still hidden, no reveal text, Bob never sees Ann | as expected | passed |
| SL-12 | who and tell by name are unchanged | Ann hidden; Cy `who`; Cy `tell ann ...` | who lists Ann; Ann receives the tell; stays hidden | as expected | passed |
| SL-13 | not stored; quit clears | Ann hidden; `save`; `quit` | saved document equals the one from before hiding and contains no "hidden" text; after `quit` not hidden | as expected | passed |
| SL-14 | hidden NPC | creator clones an NPC rat; Bob `look` (shows rat); rat hidden; Bob `look`, `attack rat` | rat leaves the view; `There is no rat here to attack.`; the rat is still in `Room.Occupants` | as expected | passed |
| SL-20 | search with a reward | room entry target `table`, reward brass key, refresh 60 s; Ann `search table`; 3 s pass | at once `You begin your search.`; nothing carried yet; after the delay `You search the table and find a brass key!` and the key is carried; Bob hears `Ann searches around a bit.`; Cy nothing | as expected | passed |
| SL-21 | cooldown belongs to the room | Ann finds the key; Bob searches at once; 60 s later Bob again | Bob: `You finish your search.`, nothing; after the refresh time Bob finds the key | as expected | passed |
| SL-22 | no target or unknown target | `search`, `search chair` | `You finish your search.` each time, nothing found; the room hears the search each time | as expected | passed |
| SL-23 | target without case | `search OLD Table` for target `old table` | reward found | as expected | passed |
| SL-24 | discovery flag is per player and saved | entry with a discovery id and no reward; Ann searches twice, Bob once | Ann first `A lever clicks.` (player saved), then the `again` text; Bob gets the first text for himself | as expected | passed |
| SL-25 | stop cancels a search | `search table`, `stop`, 3 s pass | nothing found, no result message | as expected | passed |
| SL-26 | busy while searching | `search table`, then `say hi` | `Command queued.`; the room hears nothing yet | as expected | passed |
| SL-30 | the `hide` command through the module host | thievesguild module running, hide learned | n/a | module host not in this pass | **not executed** |
| SL-31 | harness `scripts/e2e/run.sh` | `E2E_PHASES=main bash scripts/e2e/run.sh` (it has no stealth case; tried to record the status) | n/a | mongod, core and land generation started, then the driver died: `browserType.launch: Executable doesn't exist at /home/mark/.cache/ms-playwright/chromium_headless_shell-1259/chrome-headless-shell-linux64/chrome-headless-shell` (installed under `~/.cache/ms-playwright`: `chromium-1228`, `chromium_headless_shell-1228`; the playwright package wants build 1259). The script stopped its services | **blocked by environment** |

Not exercised: the spec's negative statements (no skill checks, no detection, no hidden items); the creator commands `behavior` and `applystatus`
finding a hidden living (unit level in `StealthTests.TheCreatorToolsCanStillFindAHiddenOccupant`); the admin API and website showing a hidden occupant
(website pass); the search reward saved with the room in Mongo (`SearchBleedingComponentTests.ASearchCommandRewardIsSavedWithTheRoom`).
