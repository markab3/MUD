# Integration tests: move and look (look, exits, walking, light)

Pass 2026-12-21 #1 (card t_5fb93261, branch idletest-2026-12-21-1). Automated in `MUD.Tests/MoveAndLookIntegrationTests.cs` (ids ML-nn are in the
test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (a `World`
subclass whose `GetRoom` reads a dictionary instead of Mongo; settable clock; fakes for repositories; no Mongo, no network), so exit command
resolution (`Room.RoomCommandSource`), `Living.MoveToRoom`, `Move`, `Room.Examine`, light and the world clock are exercised together.
Sources of expected results: `LookCommand` help text and messages, `Room.Examine` exit grammar, `specs/ROOM_LIGHT.md` sections 2 and 3 (thresholds
29/30 and 210/211, only the one sentence is shown, immortals no exception, looking at a thing by name unchanged), `specs/WORLD_CLOCK.md` (night
description, night is hour 18 up to 6, Outside rooms), `specs/STEALTH.md` (moving ends hiding).

Common precondition: Hall (exits north to Cellar, east to Garden), Cellar (exit south to Hall), Garden; Ann and Bob are logged-in players in the hall,
Cy in the cellar; clock at game hour 12 unless stated; room light 120, indoor.
Run: `dotnet test MUD.Tests --filter MoveAndLookIntegrationTests`.

Result of the run on 2026-12-21 (hermes at fb60f2c plus this branch): **39 passed (26 test methods, theory rows counted), 0 skipped, 0 failed**. Whole
`MUD.Tests`: 3061 passed, 0 skipped, 0 failed on the second full run; the first full run had one failure, `ModuleHandOverTests.IfTheNewBuildExitsTheOldOneKeepsServingTheTailIsReportedAndNothingElseChanges`
(unrelated, passed alone twice and on the rerun: looks timing flaky, hypothesis, not investigated).
No findings.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| ML-01 | look shows the room | Ann: `look` (Bob present, a lamp on the floor) | `a hall (t.hall)`, description, `There are two obvious exits: north and east`, `Bob is here.` (not Ann), the lamp; nobody else hears | as expected | passed |
| ML-02 | look aliases | Ann: `l`, `look room`, `look at room` | same text as `look` | as expected | passed |
| ML-03 | exit line forms | Cy (one exit), a player in a room with none | `There is one obvious exit: south`; `There are no obvious exits.` | as expected | passed |
| ML-04 | no others, no items | Cy: `look` | no `is here` / `are here` line | as expected | passed |
| ML-05 | walk by exit name | Ann: `north` | Ann moves to the cellar and sees it; Bob `Ann leaves.`; Cy `Ann arrives.` | as expected | passed |
| ML-06 | direction abbreviation | Ann: `n`, `north` | both walk | as expected | passed |
| ML-07 | no such exit | Ann: `west` | `Command not recognized.`; stays; Bob nothing | as expected | passed |
| ML-08 | exit to a missing room | exit south to `t.nowhere`; Ann: `south` | `The way is blocked.`; stays | as expected | passed |
| ML-09 | there and back | Ann: `n`, `s` | back in the hall, sees Bob; Cy `Ann leaves.`; Bob `Ann arrives.` | as expected | passed |
| ML-10 | moving ends hiding | Ann hides, `north` | no longer hidden; Bob hears `Ann leaves.` | as expected | passed |
| ML-11 | hidden player not listed | Bob hidden; Ann: `look` | Bob not in the text | as expected | passed |
| ML-12 | look at item, at a player | `look lamp`, `look at lamp`, `look bob` | the item's long description; some text for Bob | as expected | passed |
| ML-13 | look at nothing | `look dragon` | `There is no dragon to look at.` | as expected | passed |
| ML-14 | no location | Ann's room and id cleared; `look` | `You are nowhere, adrift in a sea of nothing!` | as expected | passed |
| ML-15 | light thresholds | light 0, 29, 30, 210, 211, 255; `look` | 0 and 29 only the too-dark sentence, 211 and 255 only the too-bright sentence, 30 and 210 the room | as expected | passed (6 rows) |
| ML-16 | walk into a dark room | cellar light 5, a lamp inside; Ann: `north` | Ann moves, sees only the too-dark sentence; Cy hears `Ann arrives.` | as expected | passed |
| ML-17 | walk into a bright room | cellar light 250 | only the too-bright sentence | as expected | passed |
| ML-18 | look at a thing in the dark | hall light 0; `look lamp` | item description still shown (ROOM_LIGHT section 3) | as expected | passed |
| ML-19 | outside at night | hours 12, 23, 3; Outside or indoor | Outside at 23 and 3 (120-100=20) too dark; Outside by day and indoor at night seen | as expected | passed (4 rows) |
| ML-20 | night description | hour 23, `NightDescription` set | night text, not the day text | as expected | passed |
| ML-21 | day description | hour 12, `NightDescription` set | day text only | as expected | passed |
| ML-22 | immortals no exception | Ann is a creator, hall light 0 | too-dark sentence | as expected | passed |
| ML-23 | temporary exit | `OpenTemporaryExit("up")` on the hall; `look`, `up` | listed; walkable | as expected | passed (expiry not exercised here) |
| ML-24 | keyword with capitals | `Look`, `LOOK`, `Look at lamp` | works like lower case (COM-F1 fixed on hermes by 3c97c5d) | as expected | passed |
| ML-25 | exit typed with a capital | `North`, `N` | walks | as expected | passed |

## Not covered by this pass

- Doors/locks (none in the exit model), room features' `look` text and the feature `GetRoomLine` (Features), movement hooks (`living.exit`/`living.enter`
  Before chains: owned by the behaviors/module passes), sunrise and sunset messages to outside rooms and the world clock heartbeat (the Day, night and light pass),
  expiry of temporary exits (SecretExitBehavior), moving NPCs, admin `trans`/`navigate` teleport (Creator building pass).
- `scripts/e2e/run.sh`: **not executed**. It drives the signed-in website circuits (Playwright) and does not cover move and look; in addition the `playwright`
  npm package is not installed in this sandbox (no `node_modules` found, `E2E_NODE_MODULES` unset). Telnet play over a socket was not run either (no running core).

## Observations (no requirement found, not failures)

- A hidden or dark-room `look` of a living by name still works while the room look is refused; this matches ROOM_LIGHT section 3 ("not changed by this card").
- Walking into a room with no entrance message uses the room default `X arrives.`; leaving says `X leaves.` with no direction.
