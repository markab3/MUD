# Integration tests: game loop and runtime state

Pass 2026-12-28 #1 (card t_5942fa47, branch idletest-2026-12-28-1). Automated in `MUD.Tests/GameLoopRuntimeIntegrationTests.cs` (ids GL-nn are in the test
comments). Run: `dotnet test MUD.Tests --filter GameLoopRuntimeIntegrationTests`.

What is real: a `World` with its real `GameLoop` (heartbeat every 20 ticks, ticks of 100 ms, command dispatch, event pump), the real session API a front end
uses (`OpenSession`, `SubmitLine`, `CloseSession`, `Post`, `Stop`), real `Player`, `Room` and `CommandQueue` objects, and the real `PersistenceWorker` with the
real `RepositoryPersistWriter` over in-memory snapshot repositories (`SyncPlayerRepo`, `SyncRoomRepo`). What is fake: the clock (`FakeClock`, advanced by the
test; the test starts it at the wall clock, see GL-O1), the repositories (no Mongo, no network) and the front end (`FakeSink`). The game thread is the test
thread (`GameLoop.RunOnce`), except GL-14, which runs the real `World.Start` on its own thread and the real persistence thread.

Sources of expected results: `specs/GAME_LOOP.md` (sections 1, 5, 5.1, 8.2, 8.4, 9), `specs/RUNTIME_STATE.md` (section 1, write-through and flush on a clean
shutdown), `specs/WOUNDS.md` and `specs/SKILLS.md` for the timed modifier beat. The loop and the worker have unit tests (`GameLoopTests`, `ShutdownCoordinatorTests`,
`PlayerSavedFieldsTests`, `RuntimeStateTests`, `CoreApiSessionTests`); this pass adds the flows that join them: typed line to command to output to save to stored
document, and logout and shutdown end to end. Existing coverage of the same ground that this pass does not repeat: the per-session line cap and flood close
(`CoreApiSessionTests`), write-through of get, drop and put (`GetDropInventoryIntegrationTests`, `ContainersIntegrationTests`, the RealMongo tests), the sun message
on the heartbeat (`DayNightLightIntegrationTests`), fights driven from the heartbeat (`FightingIntegrationTests`).

Common precondition: Ann (and where named Bob) are logged-in players in the hall, each with a session on a `FakeSink`, sharing the world's own command queue.

Result of the run on 2026-12-28 (hermes at a753931 plus this branch): **14 passed, 0 failed, 0 skipped**, five repeated runs the same (no flakiness seen). Whole
`MUD.Tests`: 3644 passed, 8 skipped (7 RealMongo without `MUD_REALMONGO`, NT-04b), 0 failed. No findings. Two observations (GL-O1, GL-O2) below.
Note: the first runs failed on wrong expectations in my own test code, corrected from the code, not from a production change: (a) the fixture entered the player into
the room twice (the world's `AddPlayer` does it); (b) `CloseSession` detaches the sink before the logout, so a disconnected player hears no farewell: the order
check was moved to what Bob hears; (c) `Entity._lastSave` starts at the wall clock, so with a fake clock far from it the autosave never came due (GL-O1).

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| GL-01 | a typed line is run by the game thread, not the caller | Ann: `SubmitLine "say hello"` | nothing is output until the game thread pass; then one line is handled and Ann hears her say | as expected | passed |
| GL-02 | order of lines; a disconnect does not overtake them | Ann submits `say one`, `say two`, `say three`, then the session closes; one pass | Bob hears one, two, three in that order; then Ann is logged out; exactly one snapshot is posted (the final) | as expected | passed |
| GL-03 | heartbeat cadence | 19 ticks, then 1, then 80 more | 0 beats after 1.9 s, 1 at 2.0 s, 5 at 10 s | as expected | passed |
| GL-04 | no catch-up burst after a stall | clock +1 hour, three passes | at most one heartbeat and two ticks, not 1800 | as expected | passed |
| GL-05 | a timed skill modifier lasts its beats of game time | modifier of 3 beats; 4 s, then 2 s | after 4 s one beat is left (`Remaining` 1); after 6 s it is gone | as expected | passed |
| GL-06 | autosave every 10 minutes, only for logged-in players | Ann logged in, Bob offline; run 9 min 50 s, then 12 s, then 5 min, then 5 min 5 s | nothing before 10 min; then one non-final `SetFields` snapshot (`player save`) for Ann and Ann is shown `Saving...`; nothing again until 10 min later; none for Bob | as expected | passed |
| GL-07 | autosave through the real worker reaches the stored document | Ann takes the parry stance; run 10 min 5 s; pump the worker, then the game thread | the stored player gets `stance`; Ann is told `Saved.` (completion comes back on the game thread) | as expected | passed |
| GL-08 | search takes 3 game seconds; later commands wait in order | `search`; `say first`; `say second`; run 3.3 s | `You begin your search.` at once; two `Command queued.`; after 3 s `You finish your search.` and then first, then second | as expected | passed |
| GL-09 | one failure does not stop the loop or other players | a posted work item throws; Ann's heartbeat throws; Bob types and beats | the item is logged and Bob's line still runs; Bob gets his beat every time (2 of 2) although Ann's throws | as expected | passed |
| GL-10 | typed `quit` | Ann `quit` and then `say after the end`; one pass | farewell; final snapshot (`Final`) posted once; Ann removed from the world and the room; session ended `Quit`, one close; the later line is ignored (nobody hears it) | as expected | passed |
| GL-11 | login is refused until the final save is written | Ann has a stance; her session closes; pass; then the worker is pumped | `IsFinalSavePending` is true and the stored player has no `stance` until the worker runs; afterwards it is false and `stance` is stored | as expected | passed |
| GL-12 | disconnect logs out on the game thread, once | `CloseSession` twice | nothing posted on the caller's thread; after one pass exactly one final snapshot, player removed, no open session | as expected | passed |
| GL-13 | `Post` from another thread runs on the game thread | a second thread posts; test pumps | not run by the poster; run in the pump, on the game thread | as expected | passed |
| GL-14 | graceful shutdown (real `World.Start`, real persistence thread, `World.Stop`) | Ann and Bob online with stances; `Stop` | both told `The server is shutting down.` and `Thanks for playing!`; both final snapshots written to the stored players; sessions end `WorldStopping`; `Start` returns; `Post` is refused afterwards; the spool directory is empty | as expected | passed |
| GL-20 | a killed core loses only queued writes; the spool replays an unwritten snapshot at next start | `kill -9` the real core, restart | the spec says a few queued writes can be lost, spooled ones are replayed | needs the real core process; the RealMongo tests only restart with SIGTERM | **not executed** |
| GL-21 | real Mongo behind the worker (retry and backoff against a stopped mongod) | stop the throwaway mongod, save, start it again | the worker retries and writes | not run; the retry and backoff are unit tested with a fake writer (`GameLoopTests`) | **not executed** |
| GL-22 | harness `scripts/e2e/run.sh` | see below | n/a | `E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh`: it started (own mongod, core, website, headless Chromium) and finished: 53 of 55 steps passed, the 2 failures are `map view` on desktop and phone360 (WE-F1, known, a world page error with overlapping rooms, not this feature). The run exercises login, character creation, saves, disconnect and reconnect, core stop and restart, which use the loop, but it has no case that checks heartbeat, autosave or shutdown | **passed** for the steps that touch the loop; no case for this feature; the 2 failures are WE-F1, not stale and not this feature |

## Observations (no card, no fix needed)

- **GL-O1** `Entity._lastSave` starts at `DateTime.Now` (the wall clock, `MUD.Data/Entity.cs:18`), and the synchronous save path writes `DateTime.Now`
  (`Player.cs:260, 272`), but `DoHeartbeat` compares it with the injected `Clock.Now` (`Player.cs:373`) and the queued path writes `Clock.Now` (`Player.cs:209`).
  The spec (GAME_LOOP 8.2) says the autosave uses a `NextAutosaveAt` on the injected clock. Live the clock is the wall clock, so there is no effect; with a fake
  clock that is not near the wall clock a player's first autosave is wrong (never, or at once). Confirmed by reading the code and by the failed first run of GL-06.
  Hypothesis: spec drift only. Not a defect for the running game; no card.
- **GL-O2** the autosave prints `Saving...` to the player every ten minutes (non-quiet `Player.Save`), then `Saved.`. The spec (8.2) says the message is sent when the
  request is enqueued, so it matches; whether a player should be interrupted that way every ten minutes is a design question for the owner, no card.

## Not exercised

Telnet bytes and the writer queue of the front ends (`MUD.Telnet.Tests` territory, `CoreApiSessionTests` has the slow front end case); module calls on the loop
(`PostModuleCall`, module pass); `NpcTemplate` or room heartbeat entries (`DeliverIndexedHeartbeats`, behaviors, not covered yet); the Mongo-backed repository lock
(`Repository<T>._sync`, RealMongo).
