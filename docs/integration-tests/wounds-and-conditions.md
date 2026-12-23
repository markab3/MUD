# Integration tests: wounds and conditions (wound, condition, status and score vitals, stacking, bleed, healing, death by the clock, raise, NPC wounds)

Pass 2026-12-23 #2 (card t_81761415, branch idletest-2026-12-23-2). Automated in `MUD.Tests/WoundsIntegrationTests.cs` (ids WC-nn are in the test
comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (fake clock, fake
repositories, no Mongo, no network) with the shipped wound library (`wound-types.json` through the real `WoundTypeSeeder` and `WoundLibrary`). Ann
(a creator) and Bob are in the hall, Cy is in the cellar (hall --north--> cellar); Dan joins the hall where a bystander is needed. The wound clock is the
world's own heartbeat (`World.doHeartbeat`, 2 seconds of game time each, no waiting). Sources of expected results: `specs/WOUNDS.md` (sections 1 to 5,
8, 10, 10c, 11b: the library, derived vitals, the wound clock, `condition`, `wound`, death, `raise`) and the messages of `WoundCommand`,
`ConditionCommand`, `RaiseCommand`, `Living.AgeWounds` and `Living.Die`. Unit level checks already exist (`WoundsTests`, `DeathTests`,
`WoundTypeAdminTests`, `WoundDamageTypeTests`); this pass adds the typed, multi player, multi heartbeat flows. Fighting, which inflicts wounds, is
`fighting.md` (FT-33 pointed here).

Library values used (shipped): scratch -10 health, 15 heartbeats; gash -100 health -50 fatigue, 45; nasty slash -300, 20, bleeds `blood_loss` (-30
health -40 fatigue, 15); savage slash -800, 20, bleeds `blood_loss`. Common precondition: logged-in players as above. Run:
`dotnet test MUD.Tests --filter WoundsIntegrationTests`.

Result of the run on 2026-12-23 (hermes at 7962037 plus this branch): **19 passed, 0 failed, 0 skipped**. Whole `MUD.Tests`: 3369
passed, 0 failed, 1 skipped (the existing `StanceIntegrationTests...GoingBackToDodge...`, finding ST-F1, not from this pass). **No findings.**
Three of my own cases failed on the first run and were corrected from the code and the spec, not from a production change: WC-02 (I had forgotten that
the rest of the room hears the room text when a creator wounds himself, as the spec says), WC-12 (a status line left in the message list) and WC-19
(the fake store hands out the very object the library snapshot holds, so my edit changed it before the refresh; the edit now stores a new record).

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| WC-01 | no wounds | Bob `condition`, `status` | `You have no wounds.`; Health, Stamina, Alacrity 1000/1000 | as expected | passed |
| WC-02 | creator wounds himself | Ann `wound me gash`; `condition`; `status` | Ann: `You give Ann a gash.`, `You are gashed!`; Bob (room): `Ann is gashed.`; Cy nothing; `Your condition:` / `  gash: 1 minute 30 seconds left`; Health 900, Stamina 950, Alacrity 1000 | as expected | passed |
| WC-03 | wound someone in the room | Dan in the hall; Ann `wound bob gash` | Ann `You give Bob a gash.`; Bob `You are gashed!`; Dan `Bob is gashed.`; Cy nothing; Bob has one wound, Ann none | as expected | passed |
| WC-04 | wound an online player in another room | Ann `wound cy scratch` | Ann `You give Cy a scratch.`; Cy `You are scratched.`; Bob nothing | as expected | passed |
| WC-05 | type by id or by name, any case, several words | `wound bob nasty slash`, `wound bob nasty_slash`, `Wound Bob NASTY SLASH` | three nasty slashes on Bob; `You give Bob a nasty slash.` three times | as expected | passed |
| WC-06 | bad input | `wound`; `wound bob`; `wound bob foo bar`; `wound zed gash` | `Syntax: wound <living> <wound type>` twice; `There is no wound type 'foo bar'.`; `You cannot find 'zed'.`; nobody wounded, Bob hears nothing | as expected | passed |
| WC-07 | a non-creator | Bob `wound ann gash`; `raise ann` | the commands do not run: Ann has no wound and hears nothing | as expected | passed |
| WC-08 | stacking and the floor | Bob: gash, gash, scratch; then nine more gashes | Health 790, Stamina 900; condition lists the three in order added (`gash`, `gash`, `scratch: 30 seconds left`); after eleven gashes Health 0/1000 (not negative), Stamina 450 | as expected | passed |
| WC-09 | countdown and healing | Bob scratch; 1 heartbeat; 13 more; 1 more | `scratch: 28 seconds left`; `2 seconds left` with Health 990; then `Your scratch heals.`, no wounds, Health 1000; Ann hears nothing | as expected | passed |
| WC-10 | the bleed over a whole nasty slash | Bob nasty slash; heartbeats 1, 2, 15, 19, 20, 35 | hb 1: Health 670, Stamina 960, `nasty slash: 38 seconds left` + `blood loss: 30 seconds left`; hb 2: 640 / 920; hb 15: 16 wounds, Health 250 (spec: 300 + 15 x 30 = 750 lost), Stamina 400; hb 19: 250; hb 20: `Your nasty slash closes.`, 15 wounds, Health 550; hb 35: no wounds, Health 1000; not dead at any point | as expected | passed |
| WC-11 | wounds not in score or look | Ann and Bob gashed; Ann `look bob`, `score`, `look` | none of them mentions the gash or wounds; `score` shows Health | as expected | passed |
| WC-12 | a wound whose type is gone | Bob gets a wound of type `ghost` | `condition` says `You have no wounds.`; Health full; removed on the next heartbeat with no message | as expected | passed |
| WC-13 | death by the clock | Bob: savage slash + 2 gashes (Health 0); heartbeat | Health 0 but not dead before the heartbeat; after it: Bob `You have died.`, Ann `Bob dies.`, Cy nothing; corpse in the hall; the room view shows `Bob (dead)`; not announced again on later heartbeats, one corpse | as expected | passed |
| WC-14 | a dead player stays dead when the wounds heal | as WC-13, then 46 heartbeats | all wounds gone, Health 1000/1000, still dead, `look` shows `Bob (dead)` (WOUNDS 12.11 as written) | as expected | passed |
| WC-15 | `raise` | as WC-13 plus 1 heartbeat (wounds present); Ann `raise bob`; 5 heartbeats; `raise bob` | Ann `You raise Bob.`; Bob `You are raised.`; not dead, no wounds, Health full, `(dead)` gone; not dead again after 5 heartbeats; `Bob is not dead.` | as expected | passed |
| WC-16 | `raise` bad input | `raise`; `raise zed`; `raise bob`; `raise BOB` | `Syntax: raise <player>`; `You cannot find 'zed'.`; `Bob is not dead.` twice; Bob hears nothing | as expected | passed |
| WC-17 | a wounded NPC is aged by the world | Ann clones npc rat; `wound rat gash`; 44 and 1 heartbeats | `You give a rat a gash.`; tracked in `WoundedNpcs` (0 before, 1 after); Health 900, fatigue -50; one wound left after 44; healed after 45, untracked, Health full, alive | as expected | passed |
| WC-18 | an NPC dies of its wounds | rat: savage slash + 2 gashes; heartbeat | Health 0 and alive before; after: `A rat dies.`, rat gone from the room, a corpse in the room, `attack rat` then `There is no rat here to attack.` | as expected | passed |
| WC-19 | a library edit reaches wounds already on a living | Bob gash (Health 900); the gash record is replaced in the store (-250); status; `WoundLibrary.Refresh()`; status | 900 until the refresh, 750 after (WOUNDS 7.2 and 8: a wound stores only type and remaining; Open point 3) | as expected | passed |
| WC-30 | the Admin API wound type calls (list, create, update, delete, refusals, audit) | n/a | n/a | covered at unit level by `WoundTypeAdminTests`; not driven here (website and admin API pass) | **not executed** |
| WC-31 | the wound library pages `/creator/wound-types` | n/a | n/a | website pass | **not executed** |
| WC-32 | wounds stored and loaded with the player (save, login) | n/a | n/a | needs a Mongo round trip; not driven here (game loop and runtime state pass) | **not executed** |
| WC-33 | wounds of a player who is offline (they do not age; Open point 4) | n/a | n/a | not driven here | **not executed** |
| WC-34 | harness `scripts/e2e/run.sh` | `E2E_PHASES=main bash scripts/e2e/run.sh` (wounds have no website surface in the harness; tried to record the status) | n/a | mongod and core started, then the driver died: `browserType.launch: Executable doesn't exist at /home/mark/.cache/ms-playwright/chromium_headless_shell-1259/chrome-headless-shell-linux64/chrome-headless-shell` ("Looks like Playwright was just installed or updated"; installed builds are 1228; same as FT-34 and SL-31). The script stopped its services | **blocked by environment** |

Observations (not findings): death is decided only by the wound clock or a combat round, so a living at Health 0 between a `wound` command and the
next heartbeat is alive (WC-13; matches WOUNDS 10c: `CheckDeath` is called from `AgeWounds` and `Combat.Heartbeat`). `wound me` tells the creator `You give Ann a gash.`, then
the wounded one (the same person) the target text, and the rest of the room the room text (as specified). The messages for the
non-creator cases (WC-07) were not asserted beyond "nothing happens to the target".
