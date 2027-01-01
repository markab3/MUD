# Integration tests: room features (look at a feature, room lines, night text, area file round trip)

Pass 2027-01-01 #1 (card t_85561c6a, branch idletest-2027-01-01-1). Automated in `MUD.Tests/RoomFeaturesIntegrationTests.cs` (ids RF-nn are in the test
comments). Why this feature: it is a feature of the game with no row in `COVERAGE.md` (every listed row was covered or had open findings awaiting the owner);
earlier passes touched it only at the edges (`build feature` in CB-10, a feature in a file in IE-04, features in the dark and the unchanged `look` of a thing in
ML-18, a feature's night text not at all).

A feature is a described, matchable thing in a room that is not an item (a table, a statue; `specs/ROOM_FILES.md` 4.4). The creator writes it in an area file,
`import` stores it, a player `look`s at it by a noun and the room description carries its room line. Setup: a real `World` (settable clock, `GetRoom` reads the
in-memory room store), a creator Cy and a plain player Ann in a lobby, the real `ImportCommand` and `ExportCommand` over in-memory repositories and a temporary
content directory. Cy types `import t` with a two-room area file (hall with a table, a statue, a bell; study with a table of its own); the live rooms are then
built from the stored documents as the repository does it, and the players type `look`, `get` and so on through `Player.DataReceivedHandler`. No Mongo, no
network. Sources of expected results: `specs/ROOM_FILES.md` 4.4, 4.6 and the `detail` note, `specs/WORLD_CLOCK.md` (night is hour 18 up to 6), `specs/ROOM_LIGHT.md`
section 3 (a thing looked at by name is shown as before), the help and message strings of `LookCommand`, `GetCommand`, `ImportCommand`, `ExportCommand`, and
`Feature.cs`, `Room.Examine`. Run: `dotnet test MUD.Tests --filter RoomFeaturesIntegrationTests`.

Result of the run on 2027-01-01 (hermes at a1a9724 plus this branch): **18 passed (17 test methods, theory rows counted), 0 skipped, 0 failed**, three runs in a
row. Whole `MUD.Tests` without RealMongo: 3776 passed, 3 skipped (the existing ones), 0 failed. **No findings.** One of my own cases failed on the first run
(RF-42) and was corrected from the spec, not from a production change (see the notes after the table).

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| RF-01 | import stores the features | Cy `import t` | hall has three features in file order; the table keeps long text, room line, handles, adjectives, plurals; the statue has no room line (null) and its night text | as expected | passed |
| RF-02 | look at a feature by noun | Ann: `look table`, `look at table`, `l table`, `examine table`, `exa oak table`, `look heavy table`, `look tables`, `look TABLE`, `look statue` | the feature's long text, each time; Cy (in the room) hears nothing | as expected | passed (8 forms plus the statue) |
| RF-03 | room description carries the room lines | Ann: `look` | `a hall (t.hall)`, then `A plain hall. A heavy oak table stands against the far wall. A brass bell hangs by the door.` (long text, room lines in feature order, one space); the statue adds nothing; the table's long text is not in the room view | as expected | passed |
| RF-04 | a feature belongs to its room | Ann: `look dragon`; walks north; `look statue`; `look table` | `There is no dragon to look at.`; in the study `There is no statue to look at.` and `look table` shows the study's own table, not the hall's | as expected | passed |
| RF-05 | item and feature share a noun | a toy table (item) on the hall floor; `look table` | both are shown, the item first, the feature after | as expected | passed |
| RF-06 | a feature is not an item | Ann `get table` | `You can't get any table.`; nothing in the inventory; the feature is still in the room and can be looked at | as expected | passed |
| RF-10 | night text of a feature | hours 12, 22, 5, 7; `look statue`, `look table` | the night text only in the night hours (18 to 6); the table (no night text) keeps its long text | as expected | passed |
| RF-11 | room lines at night | hour 22; `look` | the room lines are the same by day and by night (a feature has no night room line; the hall has no night description) | as expected | passed |
| RF-12 | features in the dark and in the glare | hall light 0, then 250; `look`; `look table` | the room view shows only the too dark / too bright sentence, so no room line; `look table` still shows the long text (ROOM_LIGHT 3) | as expected | passed (2 rows) |
| RF-20 | re-import changes a feature | the file changes the table's long text, drops its room line and rewords the bell's; Cy `import t` | `1 updated, 1 unchanged`; `look table` shows the new text; the room view has the new bell line and no table line; the stored room line is null; the live room took it without a restart | as expected | passed |
| RF-21 | re-import removes and adds | the file drops the bell and adds a font; `import t` | no bell any more (`There is no bell to look at.`), the font can be looked at and its room line shows, the table is unchanged; three features stored | as expected | passed |
| RF-22 | re-import of the same file | `import t` twice | `0 updated, 2 unchanged`; no write; the stored hall is identical | as expected | passed |
| RF-30 | export and round trip | Cy `export area t`; import the exported file into a fresh store; export again | `room_line` written twice (table, bell) and `nightDescription` once, not for features without them; the second store has the same features; the second export is byte for byte the first | as expected | passed |
| RF-31 | the stored document | read the stored hall back into a `Room`; write the live room to BSON | three features, the night text is kept; what the room writes equals what the import stored | as expected | passed |
| RF-40 | refusals | features with no `long`, with no `short`, with an unknown key `colour` | `Import failed with N error(s)`; no room, no area record stored | as expected | passed (3 files) |
| RF-41 | two features of one room with one short | the bell renamed to `a heavy oak table` | import fails naming the room; nothing stored | as expected | passed |
| RF-42 | the deprecated `detail` key | `detail:` instead of `long:`; then both keys | alone: imports, no warning, `look` shows the detail text; both: the report has `feature a brass bell: detail merged into long; remove detail` and the detail text wins | as expected | passed |

Notes on my own corrections: RF-42 first expected the warning for `detail` alone. `specs/ROOM_FILES.md` (and `AreaParser`) warn only when `long` and `detail` are
both present; the case now follows the spec.

Not executed in this pass (and why):

| Id | Purpose | Status |
|---|---|---|
| RF-50 | `build feature add/set/remove` then `look` | covered by CB-10 in [creator-building.md](creator-building.md); not repeated. The `roomline` field and night text of `build feature set` are covered at unit level by `BuildFeatureTests` only |
| RF-51 | the room edit page and admin API: feature fields | not executed (website and admin API pass; the harness has no step that edits features) |
| RF-52 | features of generated rooms (`x-gen` templates, `regen` and `update` replacing them) | not executed here; see [terrain-and-generators.md](terrain-and-generators.md) |
| RF-53 | features stored in a real Mongo | not executed: the stored document is checked as a BSON document only (RF-31), no `mongod` involved |
| RF-54 | end-to-end harness `scripts/e2e/run.sh` | see below |

## Harness run (RF-54)

`E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh` ran to the end on 2027-01-01 (it starts its own throwaway mongod and core; Chromium started):
**53 of 55 steps passed**, exit code 1. The 2 failures are `map view` on desktop and phone360 (`page.waitForSelector: Timeout 15000ms`), the known open finding
WE-F1 (world page throws on two rooms sharing a coordinate in the harness's generated land); not about features, not counted here. The harness has **no step that
types `look` at a feature or that edits a room's features** (the only feature text in the run is the `generated room: update` step, which reports `0 features
updated, 1 already current`, passed), so it adds no evidence for the cases above: **no case for it, status: not executed** for RF-51.

## Observations

None that need a card. Two behaviours recorded as observed, both consistent with the specs: a feature is not an item (`get table` says `You can't get any table.`,
the same sentence as for a thing that does not exist), and `look` of a noun that an item and a feature share shows both.
