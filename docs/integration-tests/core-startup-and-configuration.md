# Integration tests: core start-up and configuration

Pass 2027-01-01 #2 (card t_c69d3f43, branch idletest-2027-01-01-2). Automated in `MUD.Tests/RealMongo/CoreStartupConfigurationTests.cs` (ids CF-nn are in the
test comments). Each case starts the REAL core process (`MUD.Main.dll` from the test output directory) against the throwaway mongod of the RealMongo
fixture (see [README.md](README.md)), with its own run directory, token file, deploy root and database, and with every `MUD_*` variable of the test process
removed first. What is checked: what the core prints, whether it starts or leaves (and its exit code), what it wrote to the database, and what the Admin
service says about the settings it read. No website, no telnet host, no module processes.

Why this feature: `COVERAGE.md` had no row for the settings of `specs/CONFIGURATION.md` (connection string, database name, start room, content directory,
import on start-up, the usage log path, the website Update switch) and the start-up refusals (second core, missing settings, unreachable database); every earlier
pass started the core with a fixed good environment. Every other feature row was already covered; no fix of an open finding had merged since the last pass
that would justify going back (the rows that list fixes, CB-F1, RP-F2 and IT-F1, were re-tested by their fix PRs).

Sources of expected results: `specs/CONFIGURATION.md` sections 1, 7 and 8, `specs/ADMIN_API.md` "Claude usage", `specs/CORE_API.md` 3 and 7.3 (run directory
lock), `specs/ROOM_FILES.md` (start room, import), the messages in `MUD.Main/Program.cs`.

Run: `MUD_REALMONGO=1 dotnet test MUD.Tests --filter CoreStartupConfigurationTests` (about 1.5 minutes; needs `mongod`, `bash`, the mongo shell; touches no live
service). Without `MUD_REALMONGO=1` the 13 tests are reported as skipped (so the CI run, which has no Mongo, skips them).

Common precondition: a throwaway mongod; the content directory is a copy of `MUD.Main/Content` (default, desert and temple areas). "Fresh database" means a new
database name on that mongod.

Result of the run on 2027-01-01 (hermes at 71b7e7c plus this branch): **13 of 13 passed**. The whole RealMongo category (38 tests) on the final code: 37 passed,
1 skipped (`AW10b_TheLastAdminCannotBeRetired`, the existing skip for finding AW-F1), 0 failed. The plain run `dotnet test MUD.Tests --filter "Category!=RealMongo"`:
3776 passed, 3 skipped, 0 failed.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| CF-01 | no connection string | start the core with `MUD_MONGO_URI` unset, empty, and spaces only | message `MUD_MONGO_URI is not set ...` on stderr, exit code 1, no `Checking databases`, no `SERVER STARTED` (CONFIGURATION 1) | as expected for all three | passed |
| CF-02 | connection string on the command line | start with `--db <uri>` and no environment variable | never accepted (CONFIGURATION 1: "the old `--db` option is gone") | the host's argument parser refuses the option (`Unrecognized command or argument '--db'`, its usage text), exit code 1, `Main` never runs, no database touched; the message differs from CF-01 | passed |
| CF-03 | no start room | `WorldSettings:StartRoomKey` set to empty in the environment | the core does not start; the start room is "required" | prints `WorldSettings:StartRoomKey is not configured in appsettings.json!` and leaves **with exit code 0**; nothing touched | passed (observation CF-O1) |
| CF-04 | Mongo not reachable | `MUD_MONGO_URI` of a port nobody listens on, 1.5 s selection timeout | the core says so and does not start | prints `Could not connect to suitable database!` and the driver exception, leaves **with exit code 0**, no `SERVER STARTED` | passed (observation CF-O1) |
| CF-05 | a second core | start a core, then a second with the same `MUD_RUN_DIRECTORY` and database; then log in to the first over the Admin wire | the second fails fast before the database (CORE_API 3, 7.3) and the first is not disturbed | second: `Could not take the run directory: ...`, exit 1, no `Checking databases`; the first still runs and a `WebAuthenticate` succeeds | passed |
| CF-06 | database name | named database: collections appear there and `testmud` does not exist; then `WorldSettings:DatabaseName` empty | a blank name falls back to `testmud` (CONFIGURATION 1) | as expected (`testmud` dropped again afterwards; it is the throwaway mongod) | passed |
| CF-07 | import on start-up | fresh databases with `ImportOnStartup` unset, `false`, `maybe`, empty; then `true` | only a true boolean imports (CONFIGURATION "Importing area files": missing or not a valid boolean means false) | unset, false, maybe, empty: 0 rooms and the core runs; true: default (6 rooms), desert (4) and temple (5) imported, `default.hall` present | passed (observation CF-O2) |
| CF-08 | start room that does not exist; environment beats the file | `StartRoomKey=zz.nowhere` | the core names the missing start room on the console and keeps running; the environment wins over `appsettings.json` (`default.hall`) (CONFIGURATION 7) | `ERROR: the start room 'zz.nowhere' (WorldSettings:StartRoomKey) does not exist in the database.`; started; `default.hall` not named | passed |
| CF-09 | content directory | relative `Content` with import on; a directory that does not exist with import on | relative is taken from the executable's directory; a missing directory does not stop the core | relative: `default.hall` imported from the output directory's `Content`; missing: the core starts, 0 rooms | passed |
| CF-10 | usage log path over the Admin wire | `GetClaudeUsage` with `WorldSettings:Usage:LogPath` unset; pointing at a file that is not there; pointing at a file of two good lines, a non-JSON line and a half-written last line; a creator (not admin), no token, an invented token; a line appended while the core runs | unset: `configured=false`, nothing else; missing file: `configured=true`, 0 samples; file: 2 samples, newest values, reset time `2030-01-01T00:00:00Z` as epoch seconds, queue 3 known, series min 10 max 40 for `session`; creator `PermissionDenied`, no or invented token `Unauthenticated`; the appended line shows at once (read on each call) | as expected in all steps | passed |
| CF-11 | website Update switch | `GetUpdateStatus` with the default settings; `Enabled=true` with a repository path that does not exist; `Enabled=maybe`; admin, creator, no token | `REFUSED` with `Updating from the website is not configured on this host.`, `enabled=false`; creator `PermissionDenied`; no token `Unauthenticated`. Nothing is started | as expected in all three settings | passed |
| CF-12 | running record | start a core with its own `MUD_DEPLOY_ROOT` | `running/core.json` under that root, component `core`, the process id | as expected | passed |
| CF-13 | the shared RealMongo fixture keeps the record in its work directory | `RealMongoCore.RestartCore`; look for `<work>/deploy/running/core.json` | exists | exists; run once with the fixture line removed it failed with `no running record at <work>/deploy/running/core.json` (finding CF-F1) | passed |
| CF-14 | harness `scripts/e2e/run.sh` | `E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh` (with the `MUD_DEPLOY_ROOT` line of this pass) | the whole run passes and the live records stay as they were | exit code 1, **53 of 55 steps passed**, the 2 failures are `map view` on both viewports (the known website finding WE-F1, not this feature); `md5sum` of `~/.local/share/mud/running/*.json` identical before and after | passed for this feature (the 2 failures are WE-F1) |

## Findings

**CF-F1 (confirmed; test infrastructure, fixed in this pass): the RealMongo fixture, the telnet host test and `scripts/e2e/run.sh` overwrote the LIVE running
records.** Every core, website and telnet host writes `running/<component>.json` under `MUD_DEPLOY_ROOT`, else `~/.local/share/mud` (`RunningRecord.DefaultDeployRoot`,
`MUD.Main/Program.cs` after `SERVER STARTED`, `MUD.Web/Program.cs`, `MUD.Telnet.Host/Program.cs`). The harness and the fixtures set `MUD_RUN_DIRECTORY` and a throwaway Mongo
but not `MUD_DEPLOY_ROOT`, so each run wrote its own process id into the live files. Evidence: at the start of this pass the live
`~/.local/share/mud/running/core.json` read `{"component":"core","branch":"","commit":"","release":"","pid":1717110,"startedAt":"2027-01-01T05:18:55Z"}`, the live
core being pid 1481095 (started Dec 31 01:08, running from `current/MUD.Main`) and pid 1717110 not existing; `web.json` and `telnet.json` carried the times of the
previous pass's harness run. The deployment status page therefore shows a wrong running core (no branch, no commit, no release, a dead pid) until the live services are
restarted or redeployed. Fix (test code and harness script only, one environment variable, no change of behaviour): `MUD_DEPLOY_ROOT` is now set to a directory in the work
directory by `RealMongoCore.StartCore`, the telnet host test, `scripts/e2e/run.sh`, and the new tests. Verified: the RealMongo category (38 tests) and the whole
e2e harness ran with the fix and `md5sum` of the three live files was identical before and after; CF-13 was run with the fixture line removed and failed (`no running record at <work>/deploy/running/core.json`), and passes with it.
**Side effect to disclose:** that one run without the line wrote the live `core.json` once more (pid 1739760, startedAt 2027-01-01T05:55:15Z, now also a dead process); the file had
already been wrong before the pass, and it was not restored by hand. **Not repaired here:** the live `core.json` still names the dead process; it is live state
(not touched by this card). Owner action: it is rewritten by the next live core start (deploy or restart).

## Observations (not defects of the tests; the owner decides)

- **CF-O1 (exit codes).** CONFIGURATION 1 says a missing connection string exits 1 (it does, CF-01). A missing start room (CF-03) and an unreachable Mongo (CF-04) print
  their message and leave with exit code **0**. `planar-realms.service` has `Restart=on-failure`, so systemd does not restart after either; that may be intended (a
  restart loop against a broken setting) and may not be. The spec does not say. No card.
- **CF-O2 (misleading error at the first start with an import).** With `ImportOnStartup=true` on a fresh database the core prints `ERROR: the start room 'default.hall'
  (WorldSettings:StartRoomKey) does not exist in the database.` and then imports that very room (the check runs in `PrepareDefaultArea`, before `ImportContent`). A creator
  reading the console sees an error that is already resolved. Fix would move the check after the import, a change of start-up order: no card, the owner is asked.
- **CF-O3 (live read).** The core started by these tests prints `Module grants loaded from /home/mark/.config/mud/module-grants.yaml` although the run is throwaway:
  it reads the live grants file (read only; nothing written). Not a test-isolation defect of this pass, noted because the rule is that nothing live is touched; reading is
  harmless here.
- **CF-O4.** An `Enabled=maybe` update switch is treated as off without a message (CF-11); an `ImportOnStartup` that is not a boolean likewise (CF-07). Matches the spec
  ("not a valid boolean means false").

## Not executed

- `WorldSettings:Update:Enabled=true` with a real checkout (the Update page starting a deploy): would run `scripts/deploy.sh` against a repository; never run from a card.
- `GetDeploymentStatus`: it runs git against the checkout of the host (`~/Repos/MUD` by default), so it is not run from a card.
- Telnet port and bind address settings (`MUD_TELNET_*`): covered by the telnet front end pass ([telnet-front-end.md](telnet-front-end.md)).
- The start-up steps that only run against a database with old data (`ShopRoomMigration`, `ThievesGuildHideMigration`, `UsableItemMigration`, the player index): they need seeded
  legacy documents and belong to [game-loop-and-runtime-state.md](game-loop-and-runtime-state.md) or a persistence pass.
- Mongo with authentication, a replica set, and the spool directory (`WorldSettings:SpoolDirectory`, a snapshot that could not be written at shutdown): not run.
- A core killed hard while holding the run directory lock (the stale lock file): the lock is a file lock, so a killed core releases it; not run.
- The website pages of the settings (Usage, Update): no step in the default harness run drives them (see [website-e2e.md](website-e2e.md)).
