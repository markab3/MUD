# Integration tests: behaviors

Pass 2026-12-30 #2 (card t_733d32df, branch idletest-2026-12-30-2). Automated in `MUD.Tests/BehaviorsIntegrationTests.cs` (ids BH-nn are in the test
comments). A typed line goes into `Player.DataReceivedHandler` of a real `Player` in a real `Room` of a real `World`; the world's own command discovery
supplies `behavior` and `apply`. The test binds the world's event dispatcher the way `World.Start` does (`Events.Bind()`), so a heartbeat entry puts its holder
in the heartbeat index, and the heartbeat is delivered by `Events.DeliverIndexedHeartbeats()` (rooms, NPCs) and `Player.DoHeartbeat()` (players) with the fake clock.
Rooms live in the in-memory `SyncRoomRepo`, players in `FakePlayerRepo`, the area commands `import` and `export` over the in-memory area repositories and a
temporary content directory. No Mongo, no network.

Sources of expected results: `specs/BEHAVIOR_CATALOGUE.md` (the model, core behaviors, "The editor" for what the in-game path does not check),
`specs/ROOM_FILES.md` (`behaviors:` list of a room), the `HelpText` and usage of `BehaviorCommand` and `ApplyStatusCommand`, the class comments of
`SecretExitBehavior` and `BleedingBehavior`, `specs/STEALTH.md` (the search component that grants the discovery flag).
Existing coverage: unit tests of the catalogue, the parser, the validator and editor (`BehaviorCatalogueTests`, `BehaviorEditorTests`, `BehaviorRefTests`,
`BehaviorStoredFormTests`, `BehaviorSourceFileTests`) and of the secret exit alone (`SecretExitBehaviorTests`); module behaviors in [modules.md](modules.md).
This pass adds the flows: a creator attaches behaviors by typing, players then meet them in the game, and what is stored.

Why this feature: it had no row in `COVERAGE.md` (derived from `specs/BEHAVIOR_CATALOGUE.md` and `MUD.Core/Behaviors`); all the listed features were covered
or have findings still open.

Commands in scope: `behavior <target> list|add|remove`, `apply bleeding to <living>`, the core behaviors `secretexit.SecretExit` and `status.Bleeding`,
dormant entries, the `behaviors:` list of an area file (import and export). Out of scope (covered elsewhere or not run, see the end): the website pages
`/creator/behaviors` and the behavior editor, admin API `ListBehaviors` and `behaviors_set`, module behaviors (temple, desert).

Common precondition: `t.hall` (no exits, a search entry `floor` that grants the flag `hidden_button`) and `t.vault` (exit `up` to the hall) are stored rooms;
Cy (creator), Ann and Bob (players) are in the hall. Run: `dotnet test MUD.Tests --filter BehaviorsIntegrationTests`.

Result of the run on 2026-12-30 (hermes at d317de1 plus the merged fix commits up to 9d968fc, plus this branch): **22 passed, 0 failed, 0 skipped**
(4 runs of the feature, the last three identical). The full `dotnet test MUD.Tests --filter "Category!=RealMongo"`: 3717 passed, 3 skipped (existing skips of
other features), 0 failed. Corrections made to my own test code while writing it (not production changes): the dispatcher must be bound (`Events.Bind()`)
or a heartbeat entry added in a test never reaches the index; the stored player calls the inventory `Inventory` and keeps components nested
(`components.status.bleeding`); an area import stores rooms and does not cache them; an item is found by its adjective only when it has `Adjectives`.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| BH-01 | a plain player cannot use the creator commands | Ann types `behavior here list`, `behavior me add heartbeat status Bleeding`, `apply bleeding to me` | `Command not recognized.`; no entry added; Ann does not bleed | as expected (3 rows) | passed |
| BH-02 | list, add, store | Cy `behavior here list`; `behavior here add heartbeat demo Pulse {"n": 3}`; `behavior here list` | `No behavior entries on room t.hall.`; `Added ... to room t.hall.`; `1 behavior entry on room t.hall:` with hook, module, type, priority 0 and the config; the stored room has the entry with the config | as expected | passed |
| BH-03 | add refusals | unknown hook; bad JSON; too few words; no action; extra word after `list`; unknown target; the same entry twice | `Not added: ...` naming the problem; `The config is not a valid JSON object: ...`; the usage text; `You cannot find 'unicorn'...`; the duplicate is refused with `... already exists; remove it first.` and the first entry keeps its config | as expected | passed |
| BH-04 | remove | `remove heartbeat demo Other` (absent), then `remove heartbeat demo Pulse` | `No entry heartbeat demo Other on room t.hall.`; `Removed heartbeat demo Pulse from room t.hall.`; the live and the stored room have none; `list` says none | as expected | passed |
| BH-05 | an item you carry, and yourself | add `item.used demo Glow` on `lamp`; `behavior me add heartbeat demo Aura`; list both; `behavior sword list`; remove from the lamp | the entries are kept and listed; the stored player has `behaviors` (Aura) and the inventory item with Glow; an unknown item `You cannot find 'sword'...`; `Removed ... from a brass lamp.` | as expected | passed |
| BH-05b | an item lying in the room | add `item.take demo Curse` on `rock`; list `grey rock` | stored with the room state (`SaveState`); `1 behavior entry on a grey rock:` | as expected | passed |
| BH-05c | capital keyword | `Behavior here add ...`, `BEHAVIOR here list` | accepted (the COM-F1 fix) | as expected | passed |
| BH-05d | observation: the in-game add path does not check config keys | `behavior here add heartbeat secretexit SecretExit {"discovry":"typo"}` | the spec says the in-game add does not use the catalogue validator, so the key is stored | stored, `Added ...` | passed as an observation (BH-O1) |
| BH-06 | a feature cannot carry behaviors | feature `oak chair` in the room; `behavior chair list` | refused; no entry list | `You cannot find 'chair'. Features cannot carry behaviors.` | passed |
| BH-10 | secret exit, the whole story | Cy adds the two entries (command.entered and heartbeat) with `open_for_s` 30; Ann `press button` (not found yet); Ann `search floor` and the delay; Ann `press button`; Bob `down`; Ann `press button` again; heartbeats at 29 s and at 31 s; Ann `down`; Bob `up` | before the discovery `Command not recognized.` and no exit; after it Ann and Bob are told the open message and the exit `down` exists; anyone may walk it; pressing again says it is already open; still open at 29 s; at 31 s both rooms are told the close messages, the exit is gone, `down` is not recognized, Bob in the vault can walk `up` | as expected | passed |
| BH-11 | the opened exit is runtime only | open the exit, `Room.Save()`, read the stored room, deserialize it | the stored `Exits` has no `down`; the two entries are stored; the reloaded room has no open exit and keeps both entries | as expected | passed |
| BH-12 | the room needs both entries | only the heartbeat entry: press; then only the command entry: press and 10 minutes of heartbeats | with only the heartbeat entry nothing opens (`Command not recognized.`); with only the command entry the exit opens and nothing closes it | as expected | passed |
| BH-13 | a target room that does not exist | config `to` = `t.nowhere`; press | `You press the button, but nothing happens.`; no exit | as expected | passed |
| BH-20 | dormant entries | entries of `typo.SecrtExit` under both hooks; Ann finds the button, presses, heartbeats run | stored and listed (`2 behavior entries`); the typed line is not handled; no handler failure; `look` still works | as expected | passed |
| BH-30 | bleeding on yourself | Cy `apply bleeding to me`; again; set the duration to 3; three heartbeats | `Blood begins to flow...`, `Applied bleeding.`; the heartbeat entry `status.Bleeding` is added; a second apply says `already bleeding`; `You continue to bleed from your wounds.` each heartbeat; after the third `The flow of blood slows to a trickle and then stops.`, the component and the entry are gone, no more messages | as expected | passed |
| BH-31 | bleeding on another player and an NPC, refusals | `apply bleeding to ann`, `to rat`, again, `to zed`, `apply bleeding`, `apply poison to me` | Ann is told `Blood begins to flow from your wounds.`; both bleed; `already bleeding`; `You cannot find 'zed'.`; the usage `Syntax: apply <status name> to <living>. Statuses: bleeding.` | as expected | passed |
| BH-32 | the world heartbeat bleeds an NPC | rat bleeding with duration 2; two world heartbeats (`DeliverIndexedHeartbeats`); one more | duration 1, then stopped with the closing message; the third heartbeat causes no handler failure | as expected | passed |
| BH-33 | bleeding is saved with the player | Ann bleeding (duration 2); `Save`; read the stored player; two heartbeats; `Save`; read again | the stored player has `components.status.bleeding.duration` 2 and the behavior entry; after it ends neither is stored (the savedfields fix) | as expected | passed |
| BH-40 | an area file with behaviors | import a file whose room has two SecretExit entries; list them in the game; import again; export the area | `Import complete`; the stored room has two entries with the config; `behavior here list` shows two; a second import does not duplicate; the exported YAML has both entries (`module: secretexit`, `type: SecretExit`, the config) | as expected | passed |
| BH-41 | an area file with an unknown hook | the same file with `hook: nosuchhook` | the import is refused (no `Import complete`); no room stored | as expected | passed |

## Observations (no card, the owner decides)

- **BH-O1** The in-game `behavior ... add` accepts a config the catalogue would refuse (a typo'd key, wrong types) and any hook/module/type: documented
  (BEHAVIOR_CATALOGUE.md: "The in-game `behavior` command's add path is unchanged (it does not use the validator)"). A typo such as `discovry` makes the
  secret exit silently inert (`SecretExitBehavior` reads `discovery` and answers "not handled" without it). Confirmed by BH-05d; whether the command should
  use `BehaviorValidator` is a design decision.
- **BH-O2** `BehaviorCommand.HelpText` still says "Entries are only stored for now; nothing runs them yet", which is no longer true (BH-10, BH-30 run
  them). Confirmed from the text; a wording fix, left to the owner.
- **BH-O3** Adding or removing a heartbeat entry on an NPC is not stored (an NPC is not persisted, the command's own comment says so) and the command
  answers `Added ...` all the same. Read from the code (`Save` returns true for a non-player living); not run as its own case.

## Not executed

| Id | What | Why |
|---|---|---|
| BH-50 | website `/creator/behaviors` page and the behavior editor on the room and item template pages | the default harness phases do not visit them (see [website-e2e.md](website-e2e.md)); the unit tests `BehaviorEditorTests` and `BehaviorCatalogueTests` cover the presenter and the validator |
| BH-51 | admin API `ListBehaviors` and `UpdateRoom behaviors_set` over the real wire | not run over RealMongo; covered by unit tests only |
| BH-52 | module behaviors (temple trap and lever, desert storm) | the temple trap and lever are covered in [modules.md](modules.md); the desert storm (MOD-20) was not executed there either |
| BH-53 | stored heartbeat entries re-indexed at startup (`IndexStoredHeartbeatEntries`) against a real Mongo | needs the real core and a restart; not run |
| BH-54 | end-to-end harness (`scripts/e2e/run.sh`) | ran: **53 of 55 steps passed**, the 2 failures are `map view` (WE-F1, known, not this feature); the harness has no step that touches behaviors. The first start of the run failed in the environment (`no answer to login`, then `e2e: could not generate rooms`, `gen_rooms.py` could not log in to the throwaway telnet host); a second start passed the same step (generated rooms: 48), so a transient start race, not a defect of this feature |
