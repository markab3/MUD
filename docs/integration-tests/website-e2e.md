# Integration tests: website end-to-end harness (scripts/e2e)

Pass 2026-12-24 (card t_1caa9c8a, branch e2edriver). The harness is `scripts/e2e/run.sh`: a throwaway mongod (port 27391), core, the website and a
telnet host on spare ports, two seeded accounts with random passwords, a generated land (`genmap sample_land`, `import default`), then headless
Chromium (Playwright) through `scripts/e2e/driver.mjs` at 1280x800 (desktop) and 360x640 (phone360). It touches no live database, port or service.
Run: `cd ~/Repos/MUD && E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh` (about 10 minutes; report in `$E2E_OUT/report.md`).
The default phases are `main,disconnect,roles,coredown`.

## What was wrong with the driver

The run on hermes 5f68a83 failed 12 checks on both viewports. Reading the pages (`MUD.Web/Components/Pages`, `Layout/NavShell.razor`,
`specs/WEB_BLAZOR.md`) and running the new driver against the real site, **11 of the 12 were a stale driver and 1 is a website defect** (WE-F1). The
`roles` and `coredown` phases never ran in that observed run (the shared `login` helper threw first); they had stale steps too.

| Check | Why it failed | Driver change |
|---|---|---|
| login, character page, and every phase that logs in | the Character page no longer says `Hello (name)!`; its `h1` is the name | wait for `h1` with the name |
| creator: create room (and disconnect: save works after reconnect) | Area is a native `<select>` of existing areas (`fill` on it is the "not an input" error); the area did not exist; Create room goes to the world page with a `Created <key>` line and an Edit room link, not to the room editor | create the area on `/creator/areas/new` first, `selectOption`, click `#cr-save`, wait for `#map-created`, follow its link |
| room edit: save | cascade of the step above; Save room goes back to the world page with the notice | click `#re-save`, expect the notice, reload and compare |
| generated room: update, regen (confirm) | the Generated room section is a closed `<details>`; the old update check ignored its own timeout | open `#re-generated-h` first; now require `Updated:` / `Regenerated:` in the page (the update check could not fail before) |
| logout | the menu is a drawer at every width and Log out is inside it | open `#mud-menu-button`, click Log out in `.mud-drawer` |
| terrain create, edit, delete | entries belong to an area and a terrain type (`?area=&terrain=`), `#te-extra` is gone, saving returns to the area's terrain types list, rows are a table or cards with the terrain type's own Delete button first | open with area and terrain, `#te-save`, expect the list and `Saved.`, delete from the row that holds the id |
| roles phase | Players pages are admin-only; the creator in the scenario cannot open them | the same scenario with creator pages: Modules and `nav a[href="/creator/world"]`, and a room editor opened inside the old circuit |
| core down phase | the Filter button is a live filter (`#pl-q`); the username link replaced the nav Character link; no `Hello` text | type in `#pl-q`; idle page is Change password (the Character page calls core and shows its own sentence) |
| map view | **not stale: website defect WE-F1** | unchanged, left failing |

## Result of the final run (hermes 5f68a83 plus this branch)

`bash scripts/e2e/run.sh` from the worktree: **55 steps, 53 passed, 2 failed** (map view on both viewports). Driver exit code 1. Per check:

| Check | desktop | phone360 |
|---|---|---|
| login | pass | pass |
| character page | pass | pass |
| creator: create room | pass | pass |
| room edit: save | pass | pass |
| room edit: world clock fields (new) | pass | pass |
| room edit: shop and bank room types (new) | pass | pass |
| generated room: update | pass | pass |
| generated room: regen (confirm) | pass | pass |
| map view | **FAIL (WE-F1)** | **FAIL (WE-F1)** |
| player list | pass | pass |
| player edit: save | pass | pass |
| player edit: skills (new) | pass | pass |
| modules page | pass | pass |
| terrain: create | pass | pass |
| terrain: edit | pass | pass |
| terrain: delete | pass | pass |
| npc template: create (new) | pass | pass |
| item template: kinds (new) | pass | pass |
| password change (and back) | pass | pass |
| logout | pass | pass |
| disconnect: banner shows and mutating buttons disabled | pass | pass |
| disconnect: reconnect keeps input | pass | pass |
| disconnect: save works after reconnect | pass | pass |
| roles: creator sees creator navigation | pass | n/a (desktop only) |
| roles: admin lowers the creator to player | pass | n/a |
| roles: stale circuit call is refused by core | pass | n/a |
| roles: within one revalidation interval creator UI is gone | pass | n/a |
| roles: creator pages now refused after navigation | pass | n/a |
| core down: an action shows the fixed unreachable sentence | pass | n/a |
| core down: shared core-down banner on an idle page | pass | n/a |
| core down: user is not signed out while core is away | pass | n/a |
| core restarted: state observed after the revalidation window | pass (observation: session ended, now at /login) | n/a |

## Disconnect phase: `save works after reconnect` was intermittent, driver fixed

The reviewer's run failed phone360 `disconnect: save works after reconnect` ("The Long description field is required."): the driver cut the connection right
after the last `fill` + Tab, so the textarea's `@onchange` may not have reached the server (Creator.razor:53; cause not proven). The driver now waits, before
the cut, until the server has written the draft containing the long text to `localStorage` (the server saves the draft after handling each change). Since
then: 1 full run (55 steps, 53 passed, 2 failed, only the map view checks) and 3 runs of `E2E_PHASES=disconnect E2E_SKIP_GEN=1` all passed this step on both
viewports. Not proven that the race is gone: it was seen failing once in three earlier runs and has passed 8 of 8 step executions since.

## Findings

### WE-F1: the world page crashes when two rooms of an area share a coordinate (website defect, confirmed)

- **Check:** `map view` (both viewports).
- **Expected:** `/creator/world?area=default&z=0` draws the map with at least 25 room links (the generated land is 48 rooms).
- **Actual:** the page shows only "Something went wrong. Reload the page. [Reload]" (the page's error boundary). `MUD.Web` log:
  `System.ArgumentException: An item with the same key has already been added. Key: (0, 0)` at `RoomMapLayout.BuildArrows`
  (`MUD.Web/Services/RoomMapLayout.cs:252`, `level.ToDictionary(r => (r.X!.Value, r.Y!.Value))`), called from `RoomMapLayout.Build` and
  `CreatorMapPresenter.LoadAsync`.
- **Steps:** `bash scripts/e2e/run.sh`, or by hand: `genmap sample_land` then `import default`, log in as a creator, open `/creator/world?area=default`.
- **Data at the time (read from the throwaway Mongo):** two coordinates in `default` hold two rooms each: (0,0,0) has `default.hall` (imported sample) and
  `default.x00y00` (generated); (0,1,0) has `default.study` and `default.x00y01`. Other areas (`temple`, `sample_city`) render.
- **Likely cause (hypothesis, read from code):** `BuildArrows` assumes at most one room per (x, y) on a level and builds a dictionary with `ToDictionary`, which
  throws on a duplicate. Core accepted both rooms, so the website should draw or report the overlap instead of failing the whole page. Which side should
  refuse the overlap (the import, `genmap`, or the map) is a design decision; not decided here.
- **Not verified:** whether the Create room form or the room editor can produce the same overlap (core may refuse it); the same crash on `/creator/map` (redirects here).
- **Side effect:** the harness's own data triggers it on every run, so this check fails until the website is fixed. The `mapcss` phase (not in the default
  phases) uses the same page and is expected to fail the same way (not run).
- **Follow-up:** no website fix in this card. A backlog card is suggested for the owner to unblock.

## Pages now driven that were not (each a short step in the existing style)

Room editor: world clock fields (night description, Outside, light level, sunset and sunrise messages), shop type (sell and buy percent) and bank type (vault line);
admin player editor: add a skill and set its level; NPC template editor: create; item template editor: kinds food, torch and weapon.

## Left out (not driven)

- Shop starting stock lines (`#re-st<i>-template`, `#re-st<i>-count`), more than the sell and buy percentages, and the bank's behaviour for players.
- NPC template editor: stats, stance, spells, innate weapons, editing and saving an existing template; item kinds wand, shield, armor, clothing, pouch, knapsack,
  coins (pouch and knapsack need a capacity above 0); item template edit and delete.
- Player editor: known commands, changing a skill level downward.
- Phases that are not in the default run and were not run or updated: `worldnav`, `filters`, `spacing`, `shots`, `sweep`, `pinbar`, `seams`, `shade`, `mapcss`
  (the `worldnav` phase has its own login helper already).
- Seed map pages, wound types, area edit (apart from creating an area), behaviors, commands, usage, update and style guide pages in the default phases.

## Not verified

- Anything the harness does not look at: layout and touch targets are only checked for horizontal overflow at 360px (a WARN, none appeared).
- The run was done once to completion on this host (Chromium build chosen by the Playwright package under `~/.npm/_npx`); not repeated on another machine.
- `E2E_KEEP`, `E2E_SKIP_BUILD` and `E2E_SKIP_GEN` were not exercised in the final run.
- The step list is the driver's own: the driver's pass/fail is the evidence, not a second review of each screenshot (the map view screenshot was looked at).

## Phase `npcs` (card t_29c1df3a, NT-20)

`E2E_PHASES=npcs E2E_SKIP_GEN=1 bash scripts/e2e/run.sh`. Five steps per viewport on `/creator/npcs` and `/creator/npcs/edit`: sign in, the list shows the three imported default templates, create a template (read back from Mongo with the mongo shell: version 1, maxHealth 321, stance parry), edit it (version 2 in Mongo and on the page after a reload), a 150 character short is refused and the stored version stays 2. Result of the run: 10 steps, 10 passed (desktop and phone360). `run.sh` now exports `E2E_MONGO_PORT` and `E2E_DBNAME` for this phase.
