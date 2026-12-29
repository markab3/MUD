# Integration tests: modules

Pass 2026-12-29 #2 (card t_c02aa768, branch idletest-2026-12-29-2). Automated in `MUD.Tests/RealMongo/ModulesRealProcessTests.cs` (category `RealMongo`; ids
MOD-nn are in the test comments). Run: `MUD_REALMONGO=1 dotnet test MUD.Tests --filter ModulesRealProcessTests` (about 1.5 minutes; without `MUD_REALMONGO=1`
the six tests are reported as skipped, so CI is unaffected).

What is real: the core process (`MUD.Main.dll`), a throwaway mongod, **the supervisor starting REAL module processes** (the build output of
`MUD.Modules.ThievesGuild`, `MUD.Modules.Temple` and `MUD.Modules.Desert`, copied to `<work>/modules/<name>/<name>`, D67), the module host on `modules.sock`, the
grants file (a temporary file named by `ModuleHost:GrantsFile`; the live `~/.config/mud/module-grants.yaml` is never read), the Session service (characters log in
and type lines, as the telnet host does) and the Admin service (`ListModules`, `StartModule`, `StopModule`, `GetModuleLog`, as the website does). The earlier
module tests (`ThievesGuildModuleTests`, `TempleModuleTests`, `DesertModuleTests`, `ModuleSupervisorTests`) run the module code against a fake or in-process
host; the documents themselves list as not covered: "a published module started by core's supervisor, real telnet play" (MODULE_TEMPLE.md, Tests). This pass
covers exactly that. Each test starts from an empty database (the core is stopped and the database dropped first); nothing live is touched.

Sources of expected results: `specs/MODULES.md` (3 supervision, 5.2 dormant behaviors, 5.4 module-declared commands, 8 the temple), `specs/MODULE_THIEVESGUILD.md`,
`specs/MODULE_TEMPLE.md`, `specs/STEALTH.md`, `specs/ADMIN_API.md` (module calls), `contracts/mud/admin.proto` (`ModuleInfo`, `ModuleActionReply`).

Why this feature: it was one of two features with a spec and no row run yet in `COVERAGE.md` (the other is creator building, a much larger group). The specs name
the real-process path as untested.

Common precondition: characters stand in `temple.antechamber` (the shipped `MUD.Main/Content/temple.yaml`, imported at startup): Madm (admin, used only for the
website's calls, so a web login never touches a playing character), Mcre (creator), and plain players. The antechamber leads east to `corridor_2`, then
`corridor_3`; `temple.pit` is below the antechamber (`up` returns). Temple entries are attached with the creator command `behavior here add` (the documented way,
MODULE_TEMPLE.md). One front end connection is shared by the characters of a test (see MOD-O2).

Result of the run on 2026-12-29 (hermes at 76a16fc plus this branch): **6 of 6 tests passed** (MOD-01 to MOD-12 below), 0 failed, 0 skipped. The first runs
failed only on my own test code (listed after the table); no production code was changed. Whole RealMongo category: 21 passed, 1 skipped (AW10b, finding AW-F1,
skipped before this pass). Plain run (`Category!=RealMongo`): 3666 passed, 1 skipped (NT-04b, finding NT-F2), 0 failed. Harness (`scripts/e2e/run.sh`): 53 of 55
steps passed, the 2 failures are `map view` on both viewports (WE-F1, known, unrelated); the steps `modules page - loads with modules` passed on desktop and phone360.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| MOD-01 | the supervisor discovers and starts every enabled module | core started with `EnabledModules=thievesguild,temple,desert`, grants for all three; `ListModules`; `GetModuleLog thievesguild` | three modules, each `Ready`, running, no failure text, version `1.0.0`; the log holds a `core` line `process started: pid N, build unstamped` (MODULES 3b) | `desert=Ready v1.0.0, temple=Ready v1.0.0, thievesguild=Ready v1.0.0`; the log shows found, started, connected (granted `emit:living.conceal`), ready | passed |
| MOD-02 | a living that was never taught a learned command has no record of it | Mthief types `hide`, then `commands` | `Command not recognized.`; `hide` is not in the command list (MODULE_THIEVESGUILD "Who can hide") | as expected | passed |
| MOD-03 | `hide` through the real process: taught, bare verb only, the actor is told and is hidden from the others | Mcre `teach mthief hide`; Mthief `hide sword`, `commands`, `hide`, `HIDE`; Mbob `look` before and after; Mthief `look` | `hide sword` is not taken (`Command not recognized.`); `hide` is now listed; `You slip into the shadows.`; Bob's room line names Mthief before and not after; a second `HIDE` (any case, already hidden) gives the same message; the hidden thief still sees the others (`Mcre and Mbob are here.`) | as expected | passed |
| MOD-04 | core ends hiding (STEALTH) | Mthief `say hello`, then Mbob `look` | `You are no longer hidden.`; Mthief is listed again | as expected | passed |
| MOD-05 | a stopped module: the command stays known and answers at once | after a taught `hide` worked: admin `StopModule thievesguild`; wait for `Stopped`; Mthief `hide`, `commands`, `help hide`; `StopModule` again; `StopModule nomodule` | `OK`; state Stopped; `That command is unavailable right now.`; `hide` still listed; `help hide` is not "not recognized"; second stop `NO_CHANGE`; unknown name `NOT_FOUND` (MODULES 5.4 "Module down", ADMIN_API) | as expected | passed |
| MOD-06 | start again | `StartModule thievesguild`; Mthief `hide` | `OK`, `Ready`, `hide` works with no re-teaching; the module log keeps both `process started` lines (the log belongs to the name) | as expected | passed |
| MOD-07 | no grant, no hide | grants file without thievesguild; core started; taught Mthief types `hide` | the module still starts and is `Ready` (partial grant, MODULES 2); `Command not recognized.`, no hiding; the module log names the missing `emit:living.conceal` (MODULE_THIEVESGUILD "Capability") | `WARNING: module 'thievesguild' starts with a partial grant. Not granted: emit:living.conceal.`, `The thievesguild module needs 'emit:living.conceal' in module-grants.yaml; without it the hide command is not handled.`; `Command not recognized.` | passed |
| MOD-08 | an armed temple trap, through the real temple process | Mcre attaches the lever and a trap to each corridor with `behavior here add` (far corridor first, so the walk back springs nothing); Mwalk `east`; `look`; Mseer (still in the antechamber) | `The floor gives way!`; Mwalk is in `a dusty pit` and not in the corridor; the room left hears `Mwalk vanishes through the floor!` (MODULE_TEMPLE table) | as expected | passed |
| MOD-09 | a spent trap lets the next walker in; the second corridor has its own trap | Mwalk `up`, `east`, `east` | corridor_2 is entered normally (`narrow corridor`); corridor_3 drops Mwalk into the pit again | as expected | passed |
| MOD-10 | the lever | Mwalk `pull rope`, `pull lever`, `PULL LEVER`, then `east`, `east` | `pull rope` is not taken (`Command not recognized.`); `You haul the lever. Somewhere deep in the stone, gears grind.`; the second pull (any case) `The lever will not budge.`; after the pull corridor_3 no longer drops anyone (`archway`, no pit) | as expected | passed |
| MOD-11 | a trap is flavor: with the module down nobody is blocked (MODULES 8.4, fail open) | traps authored; admin `StopModule temple`; Mwalk `east`, `east` | no `The floor gives way!`; Mwalk walks into corridor_2 and corridor_3 | as expected | passed |
| MOD-12 | a crashed process is restarted by the supervisor | taught Mthief hides; `kill -9` of the thievesguild pid read from the module log; wait | the supervisor starts a new process (first backoff step, 1 s here): exactly two `process started` lines with different pids in one log; state `Ready`; `hide` works again, still taught (MODULES 3, 10 "Module crash") | as expected | passed |
| MOD-20 | the desert storm (spawn timer, drift, scouring, end) | start rooms in `desert-settings.json`, wait for the spawn timer (default 1800 s), walk into the storm | a `desert.storm` component and a `a wall of swirling sand` feature, the scour message and `desert.sand_blind` on an entering living, the storm ends by itself | the desert process starts and reaches `Ready` (MOD-01) but nothing of the storm is driven: the spawn interval is 30 minutes by default and the settings file lives beside the program | not executed |
| MOD-21 | hand-over to a new build (`StartModuleHandOver`), module update from the website, the overlapping `restart` | needs a deploy root with `current` and a second build | see MODULES 5.3a to 5.3c | needs a deploy root and two builds of a module; covered by `ModuleHandOverTests`, `ModuleUpdateTests`, `ModuleSupervisorTests` only | not executed |
| MOD-22 | grants reload on a live core, contract mismatch, a `required` capability refused (REFUSED), the required-module start gate | see MODULES 2, 3, 10 | | no admin call for `grants reload` is in the Admin service used here (the in-game `modules` command was not typed); covered by unit tests only | not executed |
| MOD-23 | the website Modules page beyond its first load (module log panel, start, stop, update buttons) | | | the harness step `modules page - loads with modules` passed on desktop and phone360; no harness step presses the buttons. The same calls were exercised over the Admin wire in MOD-01, 05, 06 | not executed (buttons) |
| MOD-24 | the hello module | | | the hello module is a test fixture of the SDK, not a game feature; its own tests are `HelloModuleTests` | not applicable |

## Findings

None. No defect was found in the modules feature by this pass.

Observations (not findings):

- **MOD-O1 (environment, not a defect).** The module programs are apphosts and find the .NET runtime through `DOTNET_ROOT`. A core started without it on this
  host (no `/etc/dotnet/install_location`) answers `--describe exited with code 131` for every module and they stay `Stopped`; the supervisor passes
  `DOTNET_ROOT` on only when core has it. The shipped unit (`planar-realms.service`) sets it and `specs/DEPLOYMENT.md` says so, so the live service is not
  affected; the tests set it from the running .NET runtime. Anyone starting `MUD.Main` by hand with modules enabled needs the variable.
- **MOD-O2 (test harness).** `RealMongoCore.ConnectFrontEnd` opens a front end named `telnet`; a newer connection with the same name replaces the older and
  ends its sessions with `WorldStopping` (SESSION_API: "A newer connection with the same front end name replaces..."; as documented). A test with several
  characters must share one front end connection: `PlayerSession` has a new constructor for that (the old one is unchanged). My first runs lost the first
  character's output for this reason; it was my test code, not a defect.
- **MOD-O3 (test code).** My first run expected a hidden thief to see herself in the `look` room line; a viewer is never listed to herself, hidden or not, so the
  assertion was wrong and was changed to the others being still listed. The first temple setup also let the creator's own walk back through `corridor_2` spring the
  new trap; the setup now attaches the far corridor first.

## What was not covered

MOD-20 to MOD-23 above. Also not run: the desert module's behaviors (`DesertStormRoom`, `DesertStormExposure`) with a live storm; the Behaviors page and the module
catalogue (`--describe` `behaviors`); module `required` flag; the core stopping with modules running (the tests stop the core with SIGTERM and found no leftover
module process afterwards: a `pgrep` for processes under the throwaway work directories found none after the runs (the live modules under `~/.local/share/mud` are other processes and were not touched), observed, not asserted); module state documents in Mongo (`running/modules`
records, `module_state`).

## Changes to the test infrastructure (test code only)

`RealMongoCore.StartCore` and `RestartCore` take an optional environment dictionary (the default is unchanged: no module processes). `PlayerSession` has a second
constructor that shares an open front end connection. No existing test was changed.
