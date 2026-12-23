# Integration tests: day, night and light (world clock, sunrise and sunset, night descriptions, light at night, `time`)

Pass 2026-12-23 #3 (card t_947b27c2, branch idletest-2026-12-23-3). Automated in `MUD.Tests/DayNightLightIntegrationTests.cs` (ids DN-nn are in the
test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (a `World`
subclass whose `GetRoom` reads a dictionary instead of Mongo), and time is moved by setting the world's `IClock` and running the world's real
heartbeat (`World.doHeartbeat`, called by reflection as the game loop does), so `WorldClock.Poll`, the sun announcement to players in outside rooms, the
`world.sun` event, `Room.Examine`, `Room.EffectiveLight`, `Feature.Examine` and the `time` command are exercised together. No Mongo, no network, no sleeping.
Sources of expected results: `specs/WORLD_CLOCK.md` sections 1 to 3 and 6, `specs/ROOM_LIGHT.md` sections 2 and 3.

Why this feature: the Day, night and light row of COVERAGE.md was "not covered" (Move and look touched night descriptions and light at night only in
ML-19 to ML-21; sunrise and sunset messages, the heartbeat and the `time` command through a player were not driven). Unit tests in `WorldClockTests` and
`RoomLightTests` exist and were not changed; these cases add the player's view and the whole heartbeat to look chain.

Common precondition: Street (outside, light 120, exit north to Hall), Lane (outside), Hall (indoors, exit south to Street). Ann in the street, Bob in
the hall, Cy in the lane. Real time is `WorldClock.Epoch` plus game days and hours (one game hour is 60 real seconds). Run:
`dotnet test MUD.Tests --filter DayNightLightIntegrationTests`.

Result of the run on 2026-12-23 (hermes at 43b39b8 plus this branch): **26 passed (20 test methods, theory rows counted), 0 skipped, 0 failed**. Whole
`MUD.Tests`: 3395 passed, 1 skipped (the existing ST-06b, finding ST-F1), 0 failed. No findings. (A first run had one failure, DN-17, caused by my own
test setup: the `Join` arrival message was still in a player's list; fixed in the test, not in production code.)

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| DN-01 | `time` by hour | clock at hours 0, 5, 6, 12, 17, 18, 23 (minute 30); Ann (outside) and Bob (indoors) type `time`; Cy hears nothing | `It is H:00 in the game, and it is night.` for 0 to 5 and 18 to 23, `... day.` for 6 to 17; private | as expected | passed (7 rows) |
| DN-02 | `time` follows the clock; capitals | 17:59 then 18:00 `Time` then next day 6:00 `TIME` | day at 17, night at 18, day at 6; the keyword works with capitals | as expected | passed |
| DN-03 | sunset message | beats at 17:59 and 18:01 | Ann (street) and Cy (lane) hear `The sun slips below the horizon as the day ends.`; Bob (hall) nothing; two more beats add nothing | as expected | passed |
| DN-04 | sunrise message | beats at 5:59 and 6:01 | Ann and Cy hear `The sun rises to the east and begins a new day.`; Bob nothing | as expected | passed |
| DN-05 | own messages, empty means default, gaps | Street has its own sunset and sunrise texts, Lane has empty ones; sunset, then a 4 hour jump to 5:59 (gap), then 6:01 | Ann hears her own two texts; Cy the defaults; the jump itself announces nothing | as expected | passed |
| DN-06 | two game days of real two second beats | 1440 beats of 2 s from hour 12 (48 game hours) with `Events.Pump` | each outside player hears sunset, sunrise, sunset, sunrise in that order and nothing else; Bob nothing; the `world.sun` observer sees `sunset, sunrise, sunset, sunrise` | as expected | passed |
| DN-07 | first beat | first beat at 18:00 exactly | nothing announced (the time is only remembered); `time` says night | as expected | passed |
| DN-08 | a stall over one game hour | beats at 17:30 and 19:00 (sunset inside the gap), then 19:00:02, then 5:59 and 6:01 next day | nothing for the stalled sunset; the next sunrise is announced once | as expected | passed |
| DN-09 | clock going back | beats at 18:30 then 17:50 | nothing announced; `time` says day | as expected | passed |
| DN-10 | moving before the crossing | at 17:59 Ann walks `north` indoors and Bob `south` outdoors; beat at 18:01 | Ann nothing; Bob hears the sunset text | as expected | passed |
| DN-11 | light around sunset and sunrise by `look` | outside room light 120; `look` before sunset, after sunset, just before sunrise, after sunrise | room before sunset; only the too-dark sentence at night (120 - 100 = 20); the room again after sunrise | as expected | passed |
| DN-12 | indoor room and night description | hall night description set; hour 23 then hour 9 next day | not dark indoors; night text at night, day text by day | as expected | passed |
| DN-13 | walking out into the night | Bob (hall) walks `south` into the street at 22:00; Lane light 200 with a night description | Bob moves and sees only the too-dark sentence; the lane (200 - 100 = 100) shows its night description, not the day one | as expected | passed |
| DN-14 | feature night description | window with `NightDescription`; `look window` at 12:00, 23:00, next day 7:00; `look` at night | bright text, black text, bright text; the room line unchanged | as expected | passed |
| DN-15 | feature in a dark outside room | a well in the street at 23:00 | `look` gives the too-dark sentence; `look well` still gives the well's night text (ROOM_LIGHT 3, looking at a thing by name unchanged) | as expected | passed |
| DN-16 | no night description | hall without one at 23:00 | day description shown | as expected | passed |
| DN-17 | a player with no location | a player in the world with `CurrentLocation` null at sunset | no exception, nothing for them, the others are told | as expected | passed |
| DN-18 | zone independence | the same instant as a UTC and as a Local `DateTime` | same game time (`18:00`, night) | as expected | passed |
| DN-19 | restart agreement | two separate worlds on the same real time | same `time` answer (the game time is derived, not stored) | as expected | passed |
| DN-20 | the `world.sun` event | beats inside a day (no crossing), then across sunset | no event without a crossing; one `world.sun` with `crossing` = `sunset` and no parties | as expected | passed |
| DN-30 | area file keys `outside`, `nightDescription`, `sunsetMessage`, `sunriseMessage` through import, export, import | n/a | n/a | covered at unit level by `WorldClockTests` (importer, exporter, validation, Mongo document); not driven here (area import and export pass) | **not executed** |
| DN-31 | admin API and room edit page world clock fields | n/a | n/a | covered at unit level by `AdminApiTests` and `RoomEditPresenterTests`; not driven here (admin API and website pass) | **not executed** |
| DN-32 | real heartbeat against the real clock (timer, two processes) | n/a | n/a | needs a running core; the beat is driven by calling `doHeartbeat` with a settable clock | **not executed** |
| DN-33 | harness `scripts/e2e/run.sh` | `E2E_PHASES=main bash scripts/e2e/run.sh` (the harness has no day and night case; tried to record the status) | n/a | mongod and core started, then the driver died: `browserType.launch: Executable doesn't exist at /home/mark/.cache/ms-playwright/chromium_headless_shell-1259/chrome-headless-shell-linux64/chrome-headless-shell` (installed builds are 1228; same as FT-34, SL-31, WC-34). The script stopped its services | **blocked by environment** |

## Observations (no requirement found, not failures)

- A player who is connected but not logged in (any `ConnectionStatus`) is told the sun message if their room is outside: `AnnounceSun` iterates
  `World.Players` and does not look at the connection status. Not exercised (no requirement says otherwise).
- `Player.Heard` after `Join` contains the arrival text, so cases clear it before the beat (test setup, not behavior).
