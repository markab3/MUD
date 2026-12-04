# Modules: manifest, launch entries, lifecycle, deployment, worked examples, failure modes, testing

> **Superseded in part (decisions D50-D74, see [OPEN_QUESTIONS_V2.md](OPEN_QUESTIONS_V2.md)).** Where this document disagrees with those rows, the rows govern. Known disagreements in this file: launch entries and `modules reload` are replaced by directory discovery with a `--describe` option and `modules rescan/list/start/stop/restart` (D67); stale processes are killed by executable path at start (D68); there is no development token and no hand-run module (D69); snapshots carry core components only and modules read the rest with `GetEntity` and `QueryEntities` (D57, D58), so examples A and B (sections 7 and 8) that read module components from snapshots must call those reads instead; `look` is unchanged and a storm is shown by messages plus an added and removed room Feature (D71, D72); `SchemaVersion` is not checked (D51); change events are not hookable (D59); one `command.entered` line goes to one behavior (D63, D64). The worked examples have not been rewritten.


Part of [ARCHITECTURE_V2.md](ARCHITECTURE_V2.md). Message and event names refer to [CORE_API.md](CORE_API.md). D-numbers are the owner's
decisions ([OPEN_QUESTIONS_V2.md](OPEN_QUESTIONS_V2.md)); G-numbers are the "Gaps found while revising" in CORE_API.md section 9.
Status: REVISED to D1..D39. Docs only.

Contents: 1 Manifest, 2 Launch entries and grants, 3 Start-up, health and supervision, 4 Development workflow, 5 Load, unload, upgrade,
6 Packaging and systemd, 7 Example A (desert), 8 Example B (temple), 9 Child processes (decided), 10 Failure modes, 11 Testing.

Things this revision removed from the draft because a decision reverses them: manifest subscriptions and filters (D5/D6), overlay
leases and `on_disconnect` (D11), `start.mode` / `areas:` / area-header module binding (confirmed assumptions, D39), the single
bidirectional `Connect` stream (D16), and any `core-admin` CLI (D32).

## 1. Manifest

One `module.yaml` per module build. It **ships with the module** and is sent to core in the first call (`Hello`, D18); it is not compiled
into core and carries no authority (grants come from core's own file, section 2). The `required` flag of a module is **not** here:
it lives in the launch entry (core config). Sketch:

```yaml
name: temple                      # unique; also the component namespace ("temple.*")
version: 0.1.0                    # semver of this build (informational)
contract_version: 1               # the number sent in Hello; core demands strict equality (D24)
behaviors:                        # the (Type, hooks, readable SchemaVersions) this module can handle (D5, D10)
  - type: DesertTempleTrap
    hooks: [living.move]            # hook ids are G25
    schema_versions: [1]
  - type: TempleLeverRoom
    hooks: [command.entered]
    schema_versions: [1]
components:                       # namespaces and optional schemas for module-owned component data (G13)
  - name: temple.trap
    schema: schemas/trap.schema.json      # optional; whether core validates writes is not decided (G13)
  - name: temple.lever
capabilities:                     # REQUESTED; core grants a subset from module-grants.yaml (D18)
  - { name: "emit:component.set:ns=temple" }
  - { name: "emit:entity.move:kind=player",  required: true }     # core refuses to start the module if this is not granted
  - { name: "emit:message.send:scope=room" }
  - { name: "emit:living.conceal" }                              # hide a player or NPC from the others in its room (STEALTH.md)
  - { name: "timer.schedule" }
  - { name: "state" }
```

No `exec`, no `restart`, no `health`, no `start` block: those are launch-entry settings (section 2). No `subscriptions`: routing is by the
behavior lists on entities (CORE_API 2.2). The capability vocabulary is G20. Fields that make a module risky (many requested
capabilities, ones flagged `required`) are shown by `modules diff` (optional helper, D18).

## 2. Launch entries and grants

Two files, both owned by the owner, neither writable by modules:

| File | Contents | Read |
|---|---|---|
| Launch entries (core config; path and format **not decided**, G26) | per module: executable, arguments, working directory, restart policy, `required` flag | re-read live (command `modules reload`) |
| `~/.config/mud/module-grants.yaml` (mode 600, read by core only; D18) | per module: granted capabilities | reloadable by an admin command without restarting core |

Illustrative launch entry (shape only; the numbers are **not set**):

```yaml
modules:
  - name: desert
    exec: dotnet
    args: ["Desert.dll"]
    required: false             # non-required modules start in the background (confirmed assumption)
    restart: { policy: on_failure }   # backoff list, crash-loop threshold: not set (open item)
  - name: temple
    exec: dotnet
    args: ["Temple.dll"]
    required: false
```

Every module in the launch entries always runs (confirmed assumption; there is no area trigger and no `manual`/`eager` mode). A hand-started
development module is a module with no launch entry that presents a dev token (section 4).

**Partial grant (D18).** The module starts with the granted subset and a logged warning. A manifest capability flagged `required: true`
that is not granted makes core refuse the start (logged, state `REFUSED`).

**Update flow (D18):** build the module, `modules reload <name>`; core diffs requested against granted and logs the difference; the owner edits the
grants, then runs `modules grants reload`: core re-reads the file and the affected modules restart (below). Optional helpers: `modules diff`, `modules grant`. What exactly `reload`
does to a running process (restart, or only re-read config) is G28.

**Grants reload restarts the affected modules.** A module keeps the grants it got at its handshake, so `modules grants reload` compares each
module's new granted set with the previous one (a module appearing in or leaving the file counts as changed; a missing file removes every grant)
and restarts exactly the running modules (Connected or Ready) whose set changed, with the same orderly restart as `modules restart` (not the
hand-over to a new build: the build is the same and the module must reconnect to get its new grants). The reply lists, per module, what changed
and what was done (`desert: +state +timer.schedule, restarting`). A module that is not running is left alone (its next start uses the new
grants). A module with a hand-over or module update running for it (an operations record in state running) is not restarted; the reply says so,
and the owner runs `modules restart <name>` once it has finished. A file that cannot be parsed keeps the earlier grants and restarts nothing; no
change says `No module grants changed.` The start-up load of the file is not a reload and restarts nothing.

## 3. Start-up, health and supervision

Start order of core: lock + sockets up -> persistence worker, spool replay -> world load (as today) -> supervisor starts every module
in the launch entries (token in the child's environment, D17/D20) -> **front ends are allowed to open sessions once every `required: true`
module has reported `Ready`** (D21). Non-required modules start in the background; core does not wait for them. If a required module
is not Ready within the **start-up timeout (not set)**, core exits with a clear error and stops the modules it already started (D21); the systemd
user unit needs a restart limit so a permanently failing required module does not loop forever (D21; values not set).

Supervisor: a small hand-written loop inside core, one state machine per module:

```
  STOPPED --start--> STARTING --Hello ok--> CONNECTED --Ready--> READY --stop--> STOPPING --exit--> STOPPED
     ^                  | no Hello within the start-up timeout          |
     |                  v                                               | process exit, stream lost, Ping misses
     |             BACKOFF <--------------------------------------------+
     |                  | wait backoff[n]; crash-loop threshold exceeded -> FAILED          (numbers: not set)
     +-- admin `modules start` clears FAILED / QUARANTINED;   REFUSED = a required capability was not granted (section 2)
```

- Liveness: the event stream is open AND `Ping` answers. `Ping` is a separate unary call (D16) so a handler stuck in a long computation is distinguishable
  from a dead process; the miss threshold is **not set**.
- Process exit is detected via `Process.Exited`; exit code logged; stdout/stderr captured and re-logged with a `[module:name]` prefix.
- Restart with backoff and crash-loop handling (D20): the numbers and the crash-loop policy are **open items**; the state machine above shows where they plug in.
- Modules exit after a grace period if the connection to core is lost (D20), so a hung or dead core does not leave orphans.
- Core checks for stale module processes at start (D20); the mechanism is G27.
- Connection watch also feeds dormancy: while a module is not READY, its behaviors on entities are dormant (D10, section 5.2).

### 3a. Code structure of the supervisor (`MUD.Core/Modules`)

`ModuleSupervisor` is the coordinator: it builds the parts below, owns their lifetime, and is the one public door (admin requests, `GetStatuses`, the required gate, hand-over, `Start`/`Stop`). Each part has one reason to change. All state lives in `ModuleTable` under one lock (`ModuleTable.Lock`); all process work runs on the one supervisor thread.

| Type | Concept (one reason to change) | Created by / called by |
|---|---|---|
| `ModuleTable`, `ModuleRecord` | the registry of module state; `Statuses()` is what `modules list` and the admin API read (`ModuleStatus`, `ModuleState`) | supervisor / everyone |
| `ModuleScanner`, `ModuleDescriber` | discovering module folders (D67) and running `--describe` with its timeout and output limit | supervisor / supervisor thread; the describer is also used by `HandOverPlanner` |
| `ModuleLifecycle` | start, stop, restart request and the watch of ONE module's process (refused, exited, connection lost, start-up timeout, hung) | supervisor / supervisor thread |
| `RestartPolicy`, `CrashHistory` | the start limit: backoff steps and the crash-loop window that ends in Failed (`ModuleSupervisorOptions` holds the numbers) | lifecycle |
| `ModuleProcessLauncher`, `ModuleProcess` | building a module process (clean environment, token, output re-logging), the stale-process check (D68, `StaleModuleProcesses`), and ending a process | lifecycle, overlap |
| `ModuleLog`, `ModuleLogs`, `ModuleLogEntry` | the module log: one in-memory ring buffer per module NAME (see "Module log" below); `ModuleLogs` is owned by `ModuleRegistry` (`registry.Logs`), which the supervisor and every part already hold | registry creates; launcher, lifecycle, overlap, scanner, planner, registry, dispatcher write; admin API reads through `ModuleSupervisor.GetLog` |
| `ModuleOverlap`, `StandbyInstance` | the orderly replacement of a running process by a second one: the overlapping restart (5.3a) and the hand-over phases start-new, switch, stop-old (5.3b), and their failure handling | lifecycle (restart, stop, core stop), supervisor (begin hand-over), watch each tick |
| `HandOverPlanner`, `HandOverPlan`, `HandOverPlanInfo` | the pre-check (rule a): refusals with fixed messages, same-build test, reservation | supervisor (`PrepareHandOver`) |
| `HandOverReservations` | the one hand-over slot and the expiry of an unbegun reservation | planner, overlap, supervisor |
| `ModuleConnectionTracker` | turns the registry's Connected/Ready/Disconnected/Refused events into record changes (main instance or standby instance) | supervisor subscribes it |
| `RequiredModuleGate` | the D21/D70 start-up gate | supervisor |
| `SupervisorThread`, `GameThreadBridge`, `ModuleReadyAnnouncer`, `OutputTail` | the thread and its request queue; the way back to the game thread; the host's Ready hook; the last lines a candidate printed | supervisor |

The split is structure only: the hand-over ordering (reserve, audit row, spawn standby, standby Ready, switch on the game thread, record update, drain, end old, release), every log line, the admin replies and the `running/modules` records are unchanged. The tests (`ModuleSupervisorTests`, `ModuleHandOverTests`, `HelloModuleTests`) go through `ModuleSupervisor`, so none of the parts needs an interface for a fake; the fixed hand-over messages moved from `ModuleSupervisor` to `HandOverPlanner`. Repeated process-ending code in the launcher (`End` and `EndDetached` differ in whether the record is touched) and the repeated Hand-over/Restart branches in the overlap were left as they are: no single concept spans them.

### 3b. Module log (card t_595d243b)

So the owner can see what went wrong without the journal, core keeps the recent lines of every module in memory and the website's Modules page shows them (ADMIN_API.md "Module log"; WEB.md "Modules page").

- **One log per module NAME** (`ModuleLog`, a ring buffer; `ModuleLogs` creates them on first use and is owned by the registry). Default 1000 lines (`ModuleHost:LogLinesPerModule`, `ModuleHostOptions.LogLinesPerModule`); the oldest line goes first. A line is cut to 2000 characters, the last three being `...`.
  Each entry has an id (rises by one for the life of the log), a UTC time, a source and the text.
- **Fed by** (a) the module process's standard output (`out`) and error (`err`), written by `ModuleProcessLauncher` next to the existing `[module:<name>] <line>` journal line; (b) core's own lines about the module (`core`):
  supervisor, lifecycle, overlap, scanner, hand-over planner and reservations, registry handshake, grant, ready and disconnect lines, the dispatcher's drop and refusal lines. These call `ModuleLogs.Report(module, line)`, which
  writes the line to the journal exactly as before and into the module's log. Lines that are about no one module (the grants file, the stop of all modules, a failed read of the modules directory) stay journal only.
  `--describe` output is not logged (it is not the running module).
- **Continuity.** The log belongs to the name, not the process: a restart, a crash restart and a hand-over append to the same log. When a process starts the launcher appends a `core` line
  `process started: pid N, build <commit>` (`unstamped` when `--describe` reported no build stamp). The log is lost when core restarts (the page says so).
- **Journal unchanged.** Every line that went to the journal before still goes there, with the same text.
- **Not verified** (needs the live host): the real output of Desert and Temple in the log; the next deploy shows it.

## 4. Development workflow (run a module by hand against a core)

1. Run a scratch core with its own run directory and scratch database (the run-directory override variable is a detail for the phase 4 cards).
2. Obtain a dev token for the module name (D17 requires "a dev tool"). The form is G28: recommended an admin game command `modules token <name>` that prints a
   one-time token, accepted only while the supervisor is not already running that module.
3. Start the module from the IDE or `dotnet run` with `MUD_MODULE_NAME`, `MUD_MODULE_TOKEN`, `MUD_CORE_SOCKET` set (the same three variables a spawned child receives).
4. Edit, rebuild, rerun: core sees the stream end; behaviors go dormant (flavor fail open); the new process says `Hello` and reconciles.
5. Tail core's log filtered by `trace_id` / `cause_id` to see the whole conversation of one command.
6. No core available: use the test harness (section 11).

Mongo is not available to agents in the sandbox, so none of this was run; it is the intended workflow.

## 5. Load, unload, upgrade

### 5.1 Load

Core reads the launch entry, spawns the child with a cleaned environment (`PATH`, `HOME`, `XDG_RUNTIME_DIR`, `DOTNET_ROOT`, plus the three `MUD_MODULE_*`
variables; **no** `MUD_MONGO_URI`), expects `Hello` (name, token, manifest, contract version) -> core checks token, strict contract equality (D24), the capability
grant (D18) -> `HelloReply` -> the module opens `Subscribe`, reads its state document with `GetState`, reconciles (idempotent, D13), schedules its timers, calls
`Ready`. Core logs `module.ready`.

### 5.2 Unload, crash, and dormant behaviors

Behavior entries and component data **stay on entities** whenever a module stops, for any reason (D10). Core's cleanup is small by design (D11: no overlays, no leases):

| Thing | Intentional stop (`modules stop`) | Crash / unexpected loss | Uninstall |
|---|---|---|---|
| Behavior entries on entities | stay; **dormant** | stay; dormant | stay; dormant until removed by a builder |
| Component data, module-state document | kept | kept | kept (purge of orphaned module data is a deferred item) |
| Timers | cancelled by core (scoped to the connection) | cancelled; the module recreates them at start (G16) | cancelled |
| Pending Before deliveries to it | resolved by the hook's fail policy | resolved by the fail policy | n/a |
| Effects the module applied (a storm component) | **stay** unless the module cleaned up in its grace period; core does not know they were temporary | stay until the module returns or someone removes them | stay |
| Players in its area | unaffected | unaffected | unaffected |

Dormancy detail (D10): an unresolved `(Module, Type)` is skipped under the hook's fail policy (flavor hooks fail open, rule hooks fail closed; per-behavior
override bounded by the core policy file); the skip is counted and logged once per interval; when the module returns it resumes from the stored `Config`; a module that cannot
read an entry's `SchemaVersion` refuses it and it counts as a miss.

### 5.3 Upgrade

Build, `modules reload <name>` (G28): the new process connects with a new manifest and the same contract number. Behavior entries written by an older build carry
their old `SchemaVersion`; the new build must read it or refuse it (a miss, dormant). Downgrade is the same operation in reverse. There is no hot reload of code; "hot swap"
in D5 means the `(Module, Type)` dictionary entry changes, not that a running process is patched.

### 5.3a Overlapping restart (`modules restart`: start new, then stop old)

Owner request: a restart must not interrupt the running game, so the new instance starts first and the old one ends only after the new one is Ready. What the decisions say: one module name has one active connection, one token entry and one supervisor record (D17, D20, D67); a `Hello` with a newer token used to replace the older connection at once, which leaves the module dormant until the new one is Ready (CORE_API 7.3); D68 ends every same-user process of the module's executable at start, which would kill the old instance; timers belong to the connection (D74), so a new instance's timers must not fire while the old instance still receives everything. No protocol change and no module change are needed:

1. **Only a Ready module overlaps.** A restart of a module that is Ready starts an overlap. In every other state (Stopped, Backoff, Failed, Refused, Starting, Connected) there is no live routing to protect: any old process is ended and the module is started plainly, which also cancels a pending backoff and clears the crash history (as `modules start` does).
2. **Start the new instance.** The supervisor records a handover on the module's record and tells the registry to expect one, runs the D68 check but skips the process id of the running instance (any other stray of the executable is still ended), issues a new token and spawns the process. The record keeps pointing at the old process and connection; the state stays Ready.
3. **Pending connection.** While a handover is expected, the `Hello` of the new token registers a *pending* connection: it is found by connection id (so Subscribe, Ready, Ping, Emit, state and timer calls work) but it is not the module's routing entry, and the old connection is not closed. Behavior entries keep resolving to the old connection only: no gap, and never two receivers.
4. **Timers.** The pending connection's timers are kept but not delivered. After the switch, a timer of a connection that is no longer the module's active one is dropped, never delivered. A timer fires on exactly one instance. The new instance creates its timers in its own start-up (G16); the old instance's timers die with it.
5. **Switch.** When the new instance has called Ready, the supervisor (its own thread, next tick) makes the new process and connection the record's and the registry atomically makes the pending connection the routing entry. From then on every delivery goes to the new instance.
6. **End the old process.** Terminate signal, grace period, kill, as for a stop. The old connection stays open until then, so a verdict or emit it is already working on is still accepted, but it gets no new deliveries. Its disconnect is ignored by the supervisor (the record no longer refers to it) and the usual cleanup runs.
7. **Failure leaves everything unchanged.** If the new process exits, is refused (contract or required capability), loses its connection, or is not Ready within the start-up timeout (D70, 30 s), the supervisor drops the pending connection, ends the new process, revokes the new token, logs the reason and shows `restart failed: <reason>` in `modules list`. The old instance keeps running and stays the routing entry; the crash history is untouched. If the old instance itself ends during the overlap, the overlap is abandoned the same way and normal crash handling (backoff) takes over. An admin `stop` during an overlap cancels it and stops the module; a second `restart` during an overlap is ignored with a log line. Core stop ends the new process too.

Residual risk (flagged to the owner; not blocking): module state is a whole document, last write wins (D73). The new instance reads its state document while the old one is still working, so during the overlap it can act on a document the old instance then changes. Component and state writes from the pending connection are applied as they arrive; core does not hold them. A module whose start-up reconciliation is idempotent (D13) repairs this on its next pass. A quiesce message to the old instance would remove the risk but needs a protocol change: recommended as separate work if it shows up in practice.

Not run: all of this was tested with shell-script stand-in modules and a real Unix socket (no Mongo, no real module build); see the pull request.

### 5.3b Hand-over to a new build (`StartModuleHandOver`; card C of the deploy series)

Owner request: a module that is running gets a new build (a component deploy puts it in a NEW release folder and switches `current`) without a gap: start the new
process, make sure it starts, point the game at it, kill the old one. This is the 5.3a overlap with three differences: the new process starts from a different
folder, it connects in STANDBY, and the switch is made on the game thread. Nothing in the Hello contract changes (see "Contract" below; the number is 2 since module commands, 5.4: a new instance declares its commands after the switch).

**Request.** The admin rpc `StartModuleHandOver(ModuleRequest)` carries only a module name (`ModuleRequest` has a token and a name and nothing else). Core finds the new
build itself: `<deploy root>/current` (`WorldSettings:Update:DeployRoot`) resolved to its release folder, then `modules/<name>/<name>`. No request field reaches a path or a command line.

**Checks (all before anything starts; a refusal changes nothing).** The module must be known, `Ready` and running (a stopped, failed, starting or stopping module is not
handed over; one that is not enabled and not running is "build only": the build exists in the release and nothing runs from it, and the rpc says so). The new folder must
exist, the file must be executable, `--describe` must run and parse, name the module and carry the current contract version (2 since module commands, 5.4). If the running build and the new build are the same
build (same release folder, or an equal source tree in the two manifests, or an equal commit in the two build stamps) the answer is `NO_CHANGE` "already the running version".
One hand-over runs at a time (a second request is refused as busy; so is an overlapping `restart` of the same module, and the other way round). Core needs the game
thread runner and the deploy root (`WorldSettings:Update:DeployRoot`, default `~/.local/share/mud`); without them hand-over is refused with a fixed message.
Other options: `ModuleSupervisorOptions.HandOverDrain` (code default 500 ms, not read from configuration yet).

**Phases** (each is written to `operations.json` by core, `kind` handover, `component` `module:<name>`, so the website can show progress):

1. `start-new`. The supervisor reserves the one hand-over slot, tells the registry to expect a *standby* Hello, runs the D68 check on the NEW executable only (the old
   process is a different file, so it is not touched), issues a new token and starts the process from the new folder. The old instance keeps routing and stays Ready.
   Core keeps the last lines the new process printed. The new process must connect, handshake, open its stream and call Ready within `ModuleHost:StartupTimeoutSeconds`.
   If it exits, is refused (contract, required capability), loses its connection or is late, core ends it, drops its connection and token, writes `hand-over failed: <why>
   (its last output: ...)` into the module's detail and the operation as `failed` in `start-new`, and **nothing else changes**: same process, same connection, same folder,
   same version, crash history untouched.
2. `switch`. On the game thread (`World.TryRunOnGameThread`, so no event is being dispatched) one registry step (`ModuleRegistry.SwitchTo`) makes the candidate the
   module's routing entry and queues the delivery `module.activated` as the first thing it is ever sent. Routing for a module is by name through the registry, and behavior
   entries are looked up by name at each dispatch, so that one step moves the registry, the dispatcher's behavior lookup, timer delivery and state ownership together. If the
   game thread does not run the switch within the call time, or the candidate is gone, the hand-over fails as in phase 1 (old keeps serving). After the step the supervisor's
   record points at the new process, the new folder and the new description (so the reported version is the new one), and `running/modules/<name>.json` is rewritten with the
   new pid and release (card A's record) through the same Ready hook a normal start uses.
3. `stop-old`. The old process is given `ModuleSupervisorOptions.HandOverDrain` (500 ms, longer than the 150 ms Before deadline) and is then ended with the existing sequence
   (terminate, `TerminateGraceSeconds`, kill). Its connection is closed and its token entry is already replaced. The operation ends `ok`.

**Failure after the switch.** From the switch on the new process is the module's process. If it crashes, hangs or loses its connection the normal supervisor policy applies
(backoff, crash loop, Failed) and **starts the new folder**: the record remembers the folder it runs from (`PinnedFolder`), and a rescan of the start-up modules directory
(`modules rescan`) does not move it back. `modules restart` and `modules start` also use it. At core start nothing is remembered (it is a fresh supervisor): modules start
from `current` as before, which is the same folder when the hand-over followed a deploy. If core stops during a hand-over both processes are ended and the operation is
marked `cancelled`; if core itself dies, the next core start marks every `handover` operation still `running` as `failed`.

**Standby (what the candidate can and cannot do).** A candidate's connection is *pending* (5.3a: no deliveries, no timers fire, behavior entries do not resolve to it) and
also *standby*: `Emit` is refused for every event ("standby") and `SetState` is refused, so it cannot change the world or the module's state documents while the old instance
is still live. `GetState`, `ScheduleTimer`, `CancelTimer`, `Ping` and `Ready` work; its timers are kept and start to count on the switch. This answers the 5.3a residual risk:
the candidate reads the state, but cannot overwrite it behind the old instance's back.

**Initial tasks run once.** The spec had no notion of "initial tasks" beyond `OnStart` (Desert reconciles storms, Temple rearms traps). The minimal rule: the candidate's `OnStart`
runs while on standby (it reads state, builds its in-memory picture; its writes and emits are refused and logged, and `OnStart` already treats a refused write as non-fatal), and
core then sends `module.activated` as the first delivery after the switch. The SDK runs `OnStart` again on that message, live, so the module reads the final state the old
instance left (the old instance kept working until the switch) and its reconcile, which is idempotent (D13), applies. The world-changing part of start-up (set components, add
features, schedule timers, save documents) therefore happens exactly once, after the switch, never on both instances. A module built with an SDK from before this message does not know it: that SDK logs "a delivery named the behavior type '' ... ignored" once and goes on,
so such a module keeps what it built during standby (its writes during standby were refused and logged) and does not reconcile live. A hand-over of such a module works but is only as complete as
its standby start-up; rebuild it with the current SDK (the hand-over builds every module from the same commit, so in practice they match).

**In-flight work at the switch.**
- *Deliveries the old instance was already given* (After notifications and timers queued before the step) are still written to its stream and handled; nothing is queued to it
  after the step. Nothing is delivered to both and none is lost: events before the step go to the old instance, events after it to the new one, each stream gap free (tested with a
  stream of events running while the switch happens).
- *Before deliveries awaiting a verdict.* The old connection stays open through the drain, and a verdict is accepted from any open connection that owns the delivery, so an in-flight Before
  **finishes on the old instance** (its verdict counts, tested). One that is not answered by the chain deadline is a miss under the hook's fail policy (D60), exactly as for a slow
  module; a verdict that arrives later is dropped (D16). Core does not re-send an in-flight delivery to the new instance (no retry), because a behavior may already have acted.
- *State writes.* After the switch the old instance's `SetState` is refused ("replaced by a newer one") so a late write cannot overwrite the new instance's document. Whole-document,
  last-write-wins stays as D73.
- *Timers.* Timers belong to the connection (D74). The old instance's timers are dropped (5.3a rule 4); the new instance's timers, created on standby and again by its live
  start-up, fire on the new instance only.

**Stale-process records.** Before the new spawn D68 ends other processes with the NEW executable's path only. The old process is never matched (different path), and after the switch
it is ended explicitly by its pid. `running/modules/<name>.json` holds one record per module name: it names the new pid after the switch and the old one before it.

**Single-instance assumption.** Unchanged: one core owns the modules directory and the run directory (`core.lock`); "two cores sharing one modules directory are not supported". A hand-over
adds a second process of one module for a few seconds inside that one core, which the registry's one-routing-entry-per-name rule (D17, D67) now allows explicitly through the pending
connection.

**Contract.** No new proto message or field is used by modules: `module.activated` is an ordinary `CoreEvent` delivery (name, no behavior, After phase, empty payload) on the existing stream,
`timer.fired` being the precedent. Section 5 of this file and D24 make `contract_version` the strict-equality number of the Hello contract; the Hello contract is unchanged, an old module
still says Hello and Ready exactly as before (it does not know it is on standby; its refused writes are logged by its own error handling), and an old core never sends the message. So that
message needed no version bump. (Contract version 2, module commands, 5.4, is a separate change: the activation message also makes the SDK declare its commands again, and a standby candidate's
declaration is refused until the switch.) `StartModuleHandOver` is an additive rpc on the admin service (website to core), which has its own forward-compatible rule (new rpcs are additive).

Not run with the real Desert and Temple modules against live state: see the pull request and DEPLOYMENT.md "Not verified".

### 5.3c Updating a module from the website (card D of the deploy series)

The Modules page (`/creator/modules`) lists the modules of the configured branch and updates them: build the module, put the new release in place, hand the running module over (5.3b). Full flow, statuses and failure rules: DEPLOYMENT.md
"Module updates". What this section adds to the module model:

- **A module exists when the branch has it** (a `MUD.Modules.*` project except `MUD.Modules.Sdk` whose `OutputType` is `Exe`; its name is the `AssemblyName`, else the lower-cased suffix). A module that is in the branch but has no folder in the
  current release is **Not deployed**; one deployed but no longer in the branch is an **orphan** (core keeps running it until it is stopped or core restarts; nothing offers to update it).
- **Deployment status** of a module, from the manifest of `current`, the `running/modules/<name>.json` record, the branch head and the folder: *up to date* (the deployed source tree is the head's), *out of date*, *not deployed*,
  *wrong place* (a folder exists but not `modules/<name>/<name>` or without an execute bit), *deployed, not running the deployed build* (the process runs a commit the deployed build does not have: it has to be handed over), *orphan*, *unknown*.
- **Only a running enabled module is handed over.** An enabled module that is not running, and a module that is not in `ModuleHost:EnabledModules`, is built and placed only; it starts from the new release when core next starts it
  (reported as "Deployed; not enabled, not started." / "Deployed; not running."). `SupervisorModuleControl.IsEnabled` answers the enabled question (a host with no list enables every module found).
- **One at a time.** The update of several modules hands them over sequentially in alphabetical order, each finished (ok or failed) before the next; a failure leaves that module on its old build and the others go on.

### 5.4 Module-declared commands (card t_3cf93e7a, owner direction 2026-12-03)

Commands are the unit of behavior; a module can provide one. Core scans its own assemblies for `ICommand`, and a module is another process that cannot hand core a class, so the module **declares** its commands and core keeps a **proxy** for each. Modules such as thievesguild are assumed to be running and available; nothing here is designed for operating without one. The first module command is `hide` (MODULE_THIEVESGUILD.md).

- **Contract version 2.** New rpc `DeclareCommands(DeclareCommandsRequest) -> DeclareCommandsReply` (`CommandDecl`: `keywords`, `help_text`, `category`; category `COMMAND_CATEGORY_LEARNED` is the only one), and a new string field `CoreEvent.command` (12). `ContractVersion.Current` is 2: the constant's own note says to raise it with every `.proto` change, and a module that declares commands needs a core that serves the rpc (a core of version 1 would answer `Unimplemented`). Every earlier message and field is unchanged and keeps its meaning; a module built for version 1 is refused at Hello (strict equality, D24), as the rule says. The shipped modules are rebuilt from the same commit.
- **Declaring.** `ModuleRunner` calls `DeclareCommands` after `Subscribe` and `OnStart` and before `Ready` (so a required module is Ready only once its commands are registered), and again when the instance receives `module.activated` after a hand-over. A restart is a new start, so it declares again. A standby candidate's call is refused (`ok = false`, "standby"; the SDK logs it); its declaration after the switch is the one that counts. Core runs the call on the game thread through the module-call queue, so registration happens on the game thread.
- **Proxy.** For each declared command core adds a `ModuleCommandProxy` (`MUD.Core/Modules`) to `World.AllCommands`, category `Learned`. So `ResolveCommand`, `commands`, `help` and the learned-command matching (CORE_API 2.3a) treat it with no special case: a living reaches it only through its own `KnownCommands`, creators and admins included. The proxy holds no connection: the module is found by name when a line is run, so a hand-over's switch (5.3b) is followed in one step with no gap and no second registration.
- **Running a line.** `DoCommand` starts a one-handler sequential Before chain on the event `command.entered` (`EventDispatcher.BeginBeforeFor`) and parks the living on it exactly as a `command.entered` behavior chain does (`Living.RunBefore`): the living's further lines wait in order ("Command queued."), `stop` ends the wait ("You stop."), and the chain has the usual per-hop deadline. The delivery is a `CoreEvent` with `command` set to the command's name (its first keyword), `phase` BEFORE, `payload.line` the typed line and `parties` the actor and the room. The module answers with `SubmitVerdict`: `handled` with a message and emitted events, which go through the same capability checks, quota and refusals as any verdict (D61). A delivery with `handled` unset (the module did not take the line, for example `hide sword`) is answered "Command not recognized."; a miss (deadline, queue full) is answered "That command is unavailable right now."
- **Module down.** A stop, a crash or a restart does **not** unregister anything: the keyword stays in the living's list and in `commands`, and a line for it is answered "That command is unavailable right now." at once, without parking, while the module is not connected and Ready. A thief does not lose a command because a process restarted.
- **Collisions.** A declaration whose keyword is already used by a core command or by an earlier module is refused for that command only (core wins, then first come), logged in the module's log (`Module 'x' command 'y' was refused: ...`) and listed in the reply; the module's other commands are registered. Declaring again the same command of the same module only replaces its help text.
- **Capabilities.** The command path needs nothing beyond what a behavior needs: the verdict's message is shown by core without `emit:message.send`, and the module's emitted events need their own `emit:<name>` grants as before. Hide needs `emit:living.conceal`, which the module already requests; `module-grants.yaml` is not touched.
- **Behaviors are unaffected.** A command is not a behavior: it has no entry on any entity, appears in no behavior catalogue and has no dormant state. The `(Module, Type)` dictionary, `command.entered` entries and `SubmitVerdict.handled` work as before (D63).

### 5.5 Data lifetimes in one sentence

Module data belongs to the world, not to the process: stopping a module never deletes world data; the module's live effects simply stop being maintained.

## 6. Packaging and systemd on this host

Facts: systemd 249 on this host; user lingering and user units are what the existing services use (`planar-realms.service`, `planar-realms-web.service`);
`/run/user/1000` exists (mode 0700); the installed .NET runtime is 8.0.28 under `/usr/share/dotnet`. The existing units do not set `DOTNET_ROOT`; the apphost presumably
finds `/usr/share/dotnet` by default **(unverified)**.

Modules are C# projects in this repo (confirmed assumption), built and published with the same runtime as core (framework-dependent). Core unit (changes from
`planar-realms.service` shown as comments; limits are not set):

```ini
[Service]
Type=simple
WorkingDirectory=%h/.local/share/mud/current
ExecStart=%h/.local/share/mud/current/MUD.Main
Environment=DOTNET_ROOT=/usr/share/dotnet           # new: forwarded by the supervisor to children
EnvironmentFile=%h/.config/mud/mongo.env            # ONLY the core unit reads this
KillMode=control-group                              # stopping core signals every module child too
TimeoutStopSec=60                                   # graceful module stop + persistence drain (ShutdownTimeout is 30 s today)
Restart=on-failure
# StartLimitIntervalSec= / StartLimitBurst=         # required by D21 (a failing required module must not loop forever); values not set
```

Front-end units (phase 7): `planar-realms-telnet.service`; the web unit loses `mongo.env` when phase 6 lands. No systemd launcher for modules in the first cut (D20).
Publishing modules: `scripts/deploy.sh` publishes every module project to `<release>/modules/<name>/` and checks `--describe` (see DEPLOYMENT.md "Modules"); `--component module:<name>` builds just one into a new release folder that hard-links the rest (DEPLOYMENT.md "Deploy records and component deploys"). A module reports its build stamp in `--describe` as `"build":{"branch","commit"}`, and core writes `running/modules/<name>.json` when the module reaches Ready (release folder it was started from, commit); the hand-over of a running module to a new release is a later card. `ModuleHost:EnabledModules` limits which of them core starts by itself.

## 7. Worked example A: the desert and its sandstorm

Goal: a sandstorm appears now and then, drifts room to room, scours players who are in the room, and ends by itself. It uses only the decided model:
behavior lists, string-named events, After-phase handlers, a component plus a module-state document, and a self-timed effect (D11). **No overlay, no lease, no
reads of the world** (G11 option A): everything the module knows comes from delivery snapshots, its own state document and its own bundled config.

### 7.1 Content and behavior entries

Exterior rooms (`desert.dune_1` ... `desert.dune_30`), built by a builder with the creator tools (how module-needed content gets created is an open item). Each carries two entries:

| Entry | Value |
|---|---|
| 1 | `Hook: heartbeat, Module: desert, Type: DesertStormRoom, Priority: 100, SchemaVersion: 1, Config: { "next": ["desert.dune_4", "desert.dune_2"], "step_s": 10 }` |
| 2 | `Hook: living.move, Module: desert, Type: DesertStormExposure, Priority: 100, SchemaVersion: 1, Config: { "blind_s": 30 }` |

`next` is authored adjacency: the module cannot query exits (G11 A). (The room snapshot also carries the core `Exits` component, so a variant could derive `next`
from it; the explicit list was chosen so the example does not depend on that.) Interior rooms carry neither entry. Both hooks are flavor hooks (fail open: a dead desert
module must not strand anybody; G3).

State, split by D13:

| Data | Home | Why |
|---|---|---|
| `desert.storm` on the room holding the storm: `{ storm_id: "s17", step_at: <ms>, intensity: "moderate" }` | room **component** | player-visible, and other behaviors (and builders) read it from a snapshot |
| `desert.sand_blind` on a scoured player: `{ until: <ms>, storm_id: "s17" }` | player **component** | player-visible |
| key `storms`: `{ "s17": { "room": "desert.dune_3", "ends_at": <ms> } }`, key `spawner`: `{ "next_spawn_at": <ms> }`, key `blind`: `{ "p17": <ms> }` | **module-state document** | scheduling detail nobody else reads |
| list of start rooms, 12-step max, spawn interval | the module's own bundled settings file | module-private config, not world data |

### 7.2 Sequence: connect, spawn, drift, end

Names: calls `Hello`, `Subscribe`, `GetState`, `ScheduleTimer`, `Ready`, `SubmitVerdict`, `Emit`; stream message `CoreEvent`; events `timer.fired`, `heartbeat`,
`component.set`, `component.remove`, `state.set`, `timer.schedule`, `message.send`.

```
Core (game thread)                                              desert module (own process, started by core)
------------------                                              ---------------------------------------------
supervisor spawns the child: env MUD_MODULE_NAME=desert, MUD_MODULE_TOKEN=T, MUD_CORE_SOCKET=.../modules.sock
                                  <------------------------------ Hello{module=desert, token=T, contract_version=1, manifest}
check token, contract == 1, grants
                                  ------------------------------> HelloReply{ok, connection_id=c1, granted=[...], rejected=[]}
                                  <------------------------------ Subscribe{c1}            (server stream stays open)
                                  <------------------------------ GetState{c1, key=storms}   -> {found:false}  (first run)
                                  <------------------------------ GetState{c1, key=spawner}  -> {found:false}
                                  <------------------------------ ScheduleTimer{c1, "storm-spawn", at=now+30min}   (= event timer.schedule)
                                  <------------------------------ Emit{c1, [state.set{key=spawner,doc={next_spawn_at}}]}
                                  <------------------------------ Ready{c1}                  -> required=false: nobody waits for it
 ... 30 minutes ...
timer fires on the game thread    ------------------------------> CoreEvent{name=timer.fired, payload{timer_id="storm-spawn"}}
                                  module picks start room desert.dune_3 from its settings
                                  <------------------------------ Emit{c1, cause=timer, events:[
                                       component.set{target=desert.dune_3, name=desert.storm, data={storm_id:s17, step_at:now+10s, intensity:moderate}},
                                       message.send{target=room desert.dune_3, channel=room, text="A sandstorm rolls in."},
                                       state.set{key=storms, doc={s17:{room:desert.dune_3, ends_at:now+4min}}},
                                       state.set{key=spawner, doc={next_spawn_at:now+30min}},
                                       timer.schedule{id="storm-s17-end", at=now+4min},
                                       timer.schedule{id="storm-spawn", at=now+30min} ]}
core: capability/quota checks, apply the batch atomically on the game thread; queue the room snapshot for persistence

 ... every 2 s, core delivers heartbeat to every entity that carries a heartbeat entry (G8) ...
                                  ------------------------------> CoreEvent{name=heartbeat, phase=AFTER, hook=heartbeat, event_id=e-7001,
                                       behavior{type=DesertStormRoom, config{next:[...], step_s:10}}, parties:[{role=self, desert.dune_3, components{desert.storm{...}}}]}
module: the room has desert.storm, step_at <= now  -> choose next = desert.dune_4
                                  <------------------------------ SubmitVerdict{c1, e-7001, ALLOW, emitted:[
                                       component.remove{target=desert.dune_3, name=desert.storm},
                                       component.set{target=desert.dune_4, name=desert.storm, data={storm_id:s17, step_at:now+10s, ...}},
                                       message.send{room desert.dune_3, "The storm moves on."},
                                       message.send{room desert.dune_4, "A sandstorm rolls in."},
                                       state.set{key=storms, doc={s17:{room:desert.dune_4, ends_at:...}}} ]}
core applies the batch atomically: the storm is never in two rooms or none. (For an After delivery the ALLOW is ignored; SubmitVerdict is used so the batch stays atomic.)
 ... end ...
timer fires                       ------------------------------> CoreEvent{timer.fired, "storm-s17-end"}
                                  module: GetState result cached at start says s17 is in desert.dune_4
                                  <------------------------------ Emit{[ component.remove{desert.dune_4, desert.storm},
                                       message.send{room desert.dune_4, "The sandstorm dies away."}, state.set{storms, {}} ]}
```

Idempotence (D13): if `storm-s17-end` fires and `storms` has no `s17`, the handler does nothing. If a `heartbeat` arrives for a room carrying `desert.storm` whose `storm_id` is not in
the module's state document (an orphan after a crash, a lost state document, a hand-edit), the handler answers `SubmitVerdict{ALLOW, emitted:[component.remove{that room, desert.storm}]}`. That is the whole
reconciliation: no read is needed because heartbeats deliver the snapshots.

Cost to note: with 30 rooms carrying a `heartbeat` entry the module receives about 15 deliveries per second all day, almost all of which do nothing. Variant: the module emits `behavior.add` /
`behavior.remove` for `DesertStormRoom` on the room the storm is in, so only one room has the entry. That adds writes to the entity documents and widens the temporary-state problem (a stale entry is harmless but visible
to builders). Which is better depends on the unset per-tick budget (D9) and G8's index; not decided here.

### 7.3 Players entering a stormy room

```
player p17 types "east"; core creates Before entity.move(parties: p17 mover, dune_3 from, dune_4 to). dune_4's entry 2 is for hook living.move -> a delivery.
phase BEFORE: CoreEvent{name=entity.move, phase=BEFORE, hook=living.move, behavior=DesertStormExposure, deadline_ms, parties[...]}
   module (entry type DesertStormExposure) is an After-only behavior: it answers SubmitVerdict{ALLOW, emitted:[]}  (nothing to say before)
no Deny -> re-validate -> commit. After phase: notifications to p17, dune_3, dune_4:
phase AFTER, to dune_4's entry: CoreEvent{name=entity.move, phase=AFTER, event_id=e-7102, parties:[{role=mover,p17}, {role=from,dune_3}, {role=to,dune_4 components{desert.storm{...}}}]}
   module: role of this entry's entity = to, desert.storm present -> scour
   SubmitVerdict{e-7102, ALLOW, emitted:[
        message.send{target=p17, channel=combat, text="Stinging sand scours your face."},
        component.set{target=p17, name=desert.sand_blind, data={until:now+30s, storm_id:s17}},
        state.set{key=blind, doc={p17: now+30s}},
        timer.schedule{id="blind-p17", at=now+30s, payload{player:p17}} ]}
 ... 30 s later ...
   CoreEvent{timer.fired, "blind-p17", payload{player:p17}}: state `blind` says p17 until <= now ->
   Emit{[ component.remove{p17, desert.sand_blind}, state.set{blind, {}} ]}      (idempotent: a second scour just moves `until` forward and reschedules)
```

The module does not need a distinct Before handler; a behavior entry's hook is `living.move`, and a handler that has nothing to do before the move answers ALLOW. (Whether an entry may declare the phase it cares about, to save the
Before round trip, is a refinement for the phase 3 card; it is not decided. With the all-handlers-wait rule of D15 an unnecessary Before delivery costs latency on every move into a desert room.)

**Variant: a storm that blocks leaving.** A `DesertStormRoom`-style entry on hook `living.move` where the room's role is `from`, with `desert.storm.intensity == "severe"`, answers
`SubmitVerdict{DENY, message="The wind drives you back."}` with no emitted events. That is a rule-flavored use: a dead module fails open (G3), so a player is never trapped by an unloaded module.

### 7.4 Crash, unload and core restart mid-storm

**Module crash.** The stream ends and `Process.Exited` fires. The supervisor goes `READY -> BACKOFF`. Rooms keep the `desert.storm` component and players keep `desert.sand_blind`; nobody removes them (D11).
The `DesertStormRoom` and `DesertStormExposure` entries are dormant: heartbeat and move deliveries to them are skipped by the flavor fail-open policy, counted and logged once per interval. Visible effect: no more
messages; nobody is blocked. Restart (backoff, numbers not set): `Hello` -> `Subscribe` -> `GetState storms/spawner/blind` -> recreate timers -> `Ready`; for each storm in the state document the module either re-schedules `storm-sN-end` or,
if `ends_at` is past, emits `component.remove` for it; for each `blind` entry past due it emits `component.remove` on the player. Heartbeats then resume stepping or reconcile orphans (7.2).

**Module never returns.** Components stay until a builder removes them (creator command or web editor, whose editing surface for module components is an open item). This is the price of D11.

**Unload (`modules stop desert`).** Core sends `world.shutdown`-style stop (name `module.stopping`, deadline); the module may clean up in its grace period (emit `component.remove` for its storms) or may not. The behavior entries become dormant.

**Core restart.** Components and the state document were persisted (write-through, as for any entity change); core timers were not (G16). On start the module recreates them from its state document exactly as after a crash. Players were saved and disconnected
with "world is restarting" (D29).

### 7.5 Rate

One storm step = one `SubmitVerdict` per 10 s; entering a stormy room = one per entry; a heartbeat with nothing to do = one `SubmitVerdict` with an empty batch. Limits for the per-module emission quota are not set (D9); the spike and phase 5 supply real numbers.

## 8. Worked example B: the temple, its lever and traps

Goal: walking into the trapped corridor drops you into the pit and the trap is spent; a lever in the antechamber disarms all traps in a group and they rearm after a while. This example exercises Before-phase Deny, redirect as Deny plus a new
`entity.move`, a command-entered behavior, Allow with emitted events, and state split between a component and a state document.

### 8.1 Content, behavior entries and state

| Where | Entry or component | Notes |
|---|---|---|
| `temple.corridor_2` (room) | behavior `{Hook: living.move, Module: temple, Type: DesertTempleTrap, Priority: 50, SchemaVersion: 1, Config: {effect:"pit", pit_room:"temple.pit", group:"main", actor_msg:"The floor gives way!", room_msg:"vanishes through the floor!", rearm_after_s:600}}` | authored, per D5. `Priority` is stored but has no ordering effect (D7) |
| `temple.corridor_2` | component `temple.trap {armed:true, group:"main"}` | runtime flag: affects behavior and other behaviors (the lever) change it -> component (D13) |
| `temple.antechamber` (room) | behavior `{Hook: command.entered, Module: temple, Type: TempleLeverRoom, SchemaVersion: 1, Config: {verb:"pull", noun:"lever", group:"main", traps:["temple.corridor_2","temple.corridor_3"], rearm_after_s:600}}` | **room-level lever (D14)**: features are inert, so the lever is not a feature. The room's long description mentions an iron lever. Alternative: an immovable item `iron lever` carrying the entry; that needs `command.entered` parties to include items matched by the line (G7 option B) |
| `temple.antechamber` | component `temple.lever {pulled:false}` | player-visible flag |
| module-state document key `rearm` | `{ "main": {rearm_at:<ms>} }` | scheduling detail |
| module memory only | set of trap rooms already fired and not yet rearmed | serialises the two-players race (G6 b); lost on crash, then the component is the truth |

The two hooks are `living.move` (rule-like: a trap that does not fire when the module is down is flavor, so fail open is the default, G3) and `command.entered` (flavor: `pull` simply does nothing when the module is down).

### 8.2 Sequence: walking into the trapped room (Before, Deny + redirect)

```
Player p17        Telnet front end            Core (game thread)                                            temple module
------------      -----------------           ------------------                                            --------------
"north" ---TCP--> line(session=17,"north")
                                              enqueue; game thread: Player P resolves exit north -> MoveCommand
                                              Before entity.move E1 {parties: p17 role=mover, temple.hall role=from, temple.corridor_2 role=to}
                                              entries matching hook living.move: temple.corridor_2 -> DesertTempleTrap  (1 delivery, no other entries)
                                              p17.Parked = true; chain deadline = now + chain budget (not set)
                                              ------------------------------------------------------------> CoreEvent{seq=88, event_id=e-5521, name=entity.move,
                                                     phase=BEFORE, hook=living.move, deadline_ms, trace_id=T9, cause_id="",
                                                     behavior{type=DesertTempleTrap, config{...}, schema_version=1},
                                                     parties:[{mover p17}, {from temple.hall}, {to temple.corridor_2 components{temple.trap{armed:true,group:main}}}],
                                                     payload{from:temple.hall,to:temple.corridor_2,via_exit:north,reason:walk}}
                                                                                                         module: this entry's entity has role "to"; armed:true;
                                                                                                         in-memory fired-set does not contain corridor_2 -> mark fired
                                              <------------------------------------------------------------ SubmitVerdict{c1, e-5521, DENY,
                                                     message="The floor gives way!", emitted:[
                                                       entity.move{entity:p17, from:temple.hall, to:temple.pit, reason:"trap"},
                                                       component.set{target:temple.corridor_2, name:temple.trap, data:{armed:false, fired_by:p17}},
                                                       message.send{target:room temple.hall, channel:room, text:"<mover name taken from the snapshot> vanishes through the floor!"},
                                                       state.set{key:rearm, doc:{main:{rearm_at:now+600s}}},
                                                       timer.schedule{id:"rearm-corridor_2", at:now+600s} ]}
                                              all handlers replied (one) -> chain done; Deny -> original move E1 aborted, nothing moved;
                                              the first Deny message to arrive ("The floor gives way!") goes to p17:
          <---- output(session=17, channel=system, "The floor gives way!")
                                              emitted events apply although E1 was denied (D8), in emission order, as one atomic batch, cause_id = e-5521:
                                              1. entity.move{p17 -> temple.pit, reason=trap}: a NEW Before event with its own chain.
                                                 Parties: p17, temple.hall (from), temple.pit (to). No entries match living.move there -> fast path -> re-validate -> commit
                                                 (core-originated, so the actor stays parked until the chain of emitted events is drained; G6 a)
                                              2. component.set temple.trap armed:false   3. message.send to the hall   4. state.set rearm   5. timer.schedule
                                              p17.Parked = false; queued commands drain
                                              After phase of the redirect: entity.move AFTER to p17, temple.hall, temple.pit  (no entries on them -> nothing sent)
          <---- output(session=17, channel=room, "<pit description>")
```

Names: the original event is `entity.move` (Before, reason `walk`); the redirect is a second `entity.move` (reason `trap`, `cause_id` = the delivery e-5521). There is no `entity.moved` and no MODIFY; the player never "arrives" at the corridor, so there is no After phase for the first move.

**Two players, one trap (G6 b).** p17 and p18 both enter `temple.corridor_2` before either commit. Both deliveries carry `armed:true`. The module, a single process, handles them one at a time with a lock: the first marks
`corridor_2` fired in its in-memory set and returns the Deny + redirect above; the second finds `corridor_2` in the set and returns `SubmitVerdict{ALLOW, emitted:[]}`, so p18 walks in safely. No transaction in core is involved (D7/D8). After a module crash the in-memory set is gone and
the persisted component (`armed:false` once the first batch applied) is the truth.

**Variant: Allow with emitted events (a dart trap in `temple.corridor_3`).** Entry `TempleDartTrap` on `living.move`:
Before: `SubmitVerdict{ALLOW, emitted:[message.send{p17,"You hear a click underfoot."}]}`. That message plays even if another handler on the same move denies (D8). Effects that must depend on the move committing go to the After phase:
After (role `to`): `SubmitVerdict{ALLOW, emitted:[component.set{p17, temple.poisoned, {until:now+30s}}, state.set{...}, timer.schedule{id:"poison-p17", at:now+30s}]}`, and `timer.fired poison-p17` removes the component idempotently (D11 pattern).

**Why Deny plus a new move rather than "modify the destination" (D6).** A redirect changes where the mover ends up, so the new destination's own entries must get their say. Making the redirect a normal event means the pit room could itself veto, redirect or react, with no special rule in core.

### 8.3 The lever (a `command.entered` behavior on the room, D14)

```
"pull lever" -> line(session=17,"pull lever")
Core: P has no prompt handler; Before command.entered C1 {parties: p17 (actor), temple.antechamber (room)}   (G7 option A)
      entries matching hook command.entered: TempleLeverRoom on the antechamber.  p17 parked.
CoreEvent{name=command.entered, phase=BEFORE, event_id=e-5600, hook=command.entered, behavior{type=TempleLeverRoom, config{verb:pull,noun:lever,group:main,traps:[...]}},
          parties:[{actor p17},{room temple.antechamber components{temple.lever{pulled:false}}}], payload{raw:"pull lever", verb:"pull", args:"lever"}}
module: verb/noun do not match Config -> SubmitVerdict{ALLOW}   (core then resolves the line as usual; for other lines the module is just a no-op handler)
        match, temple.lever.pulled == true  -> SubmitVerdict{DENY, message="The lever will not budge."}
        match, not pulled -> SubmitVerdict{DENY, message="You haul the lever. Somewhere deep in the stone, gears grind.", emitted:[
              component.set{target:temple.antechamber, name:temple.lever, data:{pulled:true}},
              component.set{target:temple.corridor_2, name:temple.trap, data:{armed:false, group:main}},     // one per room in Config.traps
              component.set{target:temple.corridor_3, name:temple.trap, data:{armed:false, group:main}},
              message.send{target:room temple.antechamber, channel:room, text:"<actor name from the snapshot> pulls a lever. Gears grind in the walls."},
              state.set{key:rearm, doc:{main:{rearm_at:now+600s}}}, timer.schedule{id:"rearm-main", at:now+600s} ]}
core: all handlers replied; Deny = "consumed, show this" (G7 (i): Deny is overloaded to mean handled; flagged for the owner); the original command is not resolved;
      the Deny message is shown, the emitted batch applies atomically (D8), p17 un-parked.
 ... 600 s ...
CoreEvent{timer.fired, "rearm-main"} -> Emit{[ component.set{each trap room, temple.trap, {armed:true}}, component.set{antechamber, temple.lever, {pulled:false}}, state.set{rearm,{}} ]}
```

The module needed no read: the trap rooms are named in the lever entry's `Config.traps`. The lever's entry is authored by a builder (open item: the editing surface for behavior entries).

If the lever were an immovable item (`iron lever`, an `item` with the same entry), the line `pull lever` must reach the item as a party; G7 option B (parties include items matched by `MatchObjects`) is then required. The example uses the room-level form so it works with option A.

### 8.4 When the temple module is down

| Situation | Behavior | Why |
|---|---|---|
| Move into `corridor_2`, module not READY | the `DesertTempleTrap` entry is dormant; hook `living.move` is flavor -> fail open (D10): the move proceeds, no trap; one log line per interval | a dead module must not make half the dungeon impassable |
| Owner wants "no trap = no entry" | per-behavior override in the core policy file marks `(temple, DesertTempleTrap)` fail closed: moves into `corridor_2` are denied with a core message | the override is bounded by the policy file (D10) |
| `pull lever` | entry dormant; hook `command.entered` flavor -> fail open: nothing happens, core falls through to "Command not recognized." | acceptable for a flavor feature |
| Module returns | resumes with stored Config; on start it reads `rearm`, and for any past `rearm_at` emits the rearm batch at once; otherwise reschedules `rearm-main` (timers do not survive core restarts, G16); traps keep their persisted `armed` | state is persisted component data plus the state document, not memory |
| Entry written with `SchemaVersion: 2` read by a build that knows only 1 | the module refuses the entry (a miss, treated as dormant) and logs it | D10 |

### 8.5 Latency note

Only a move into a room that carries the entry pays IPC; every other command takes the fast path (no matching entries). Because the chain waits for all handlers (D15), a move into `corridor_2` costs the one handler's round trip. Numbers are
unmeasured (the spike, V2_PHASES.md); the draft's 50 ms / 150 ms figures are proposals only.

## 9. Child processes (decided, D20)

Core spawns and supervises modules as child processes (token in env, connection watch, restart with backoff, crash-loop handling). There is no systemd launcher in the first cut. The draft's comparison with per-module systemd units
(`planar-realms-module@desert.service`) was an input to that decision and is not repeated; per-module systemd units remain a possible later hardening step, and neither the manifest nor the protocol would change.

## 10. Failure modes

| Failure | Detection | Behavior | Recovery |
|---|---|---|---|
| **Core crash** (exception beyond the loop's catch, OOM, kill -9) | systemd sees exit; front ends and modules see the connection end | Sessions drop (as a restart does today). Queued writes can be lost unless spooled (RUNTIME_STATE.md); modules are signalled by the cgroup stop and exit after the grace period | Core restarts, replays the spool, loads the world, starts modules; modules recreate timers from state; players log in again (D29) |
| **Module crash** | `Process.Exited` and stream end | Behaviors dormant (section 5.2); pending Before deliveries resolved by the hook's fail policy; components stay | Supervisor backoff restart (numbers not set); reconcile; FAILED after the crash-loop threshold (not set) |
| **Module hang** (alive, not answering) | `Ping` misses; Before deadline misses | Missing verdicts resolved by fail policy | Forced stop (SIGTERM, then SIGKILL) and restart |
| **Module slow** | late `SubmitVerdict` (event expired) | Late verdict matched by `event_id` and dropped (D16); counted | Owner fixes the module |
| **Required module not Ready** | start-up timeout (not set) | Core exits with a clear error and stops started modules (D21) | Owner fixes; the systemd restart limit prevents a loop |
| **Partial grant** | grants diff at `Hello` | Module starts with the granted subset and a warning; a `required: true` capability not granted -> REFUSED, not started (D18) | Owner edits the grants file, `modules reload` |
| **Contract mismatch** | `Hello.contract_version != core's` | Refused with a log naming both versions (D24, strict equality) | Rebuild the module against the current `MUD.Contracts` |
| **Dormant behavior** (module absent, unreadable SchemaVersion) | unresolved `(Module, Type)` at call time | Skipped under the hook's fail policy; counted; logged once per interval (D10) | Start the module or remove the entry |
| **Emission flood / cascade** | quota, cascade depth, per-tick budget, re-entrancy guard (numbers not set; D9) | The event is rejected and logged with module, event, targets, trace id, cause id; sustained -> quarantine | Admin clears after the fix |
| **State document too big / written too fast** | size and rate limit (not set; D12) | write rejected | Module fixes |
| **Stale socket file** | bind fails or file exists without an owner | Core holds the run-dir `flock`; if acquired the file is stale and is deleted and rebound | Automatic; if the lock is held, another core is running -> exit with a clear message |
| **Stale module process** at core start | core's start-up check (D20, mechanism G27) | The stale process is stopped | Automatic |
| **Duplicate module instance** | second `Hello` for a connected name | Refused unless it carries the token of a newer spawn issued by core | Supervisor kills the stray |
| **Front end crash** | connection loss; (web) HTTP errors | Sessions on it are logged out (`Player.Quit` path) until link-dead grace is decided (open item) | systemd restarts the front end; players log in again |
| **Core restart with front end up** | front end's connection breaks | Front end closes connections with "world is restarting" and clients reconnect (D29) | Players log in |
| **Mongo down** | persistence worker retries (existing) | Game continues from memory; snapshots queue/spool as today; module changes behave like player changes | Existing spool/replay |
| **Web edit vs module change** | none needed | Both are events on the one game thread; last write wins (D30); the web edit is audited per field, the module change only logged (D34) | n/a |
| **Parked actor disconnects** | session closed while the chain is pending | Chain cancelled; verdicts for its events discarded | none |
| **Game thread slow (tick > 100 ms)** | existing warning in `GameLoop.Tick` | Chain deadlines are checked on ticks; module work is a separate bounded share of each pass (CORE_API 1) | Same investigation as today |

## 11. Testing

- **Core with a fake module host**: an in-process double that records deliveries and returns scripted verdicts, delays, drops or garbage, driven by the existing fake `IClock` (the `GameLoopTests` pattern).
  Scenarios: trap Deny + redirect, redirect chain, timeout under both fail policies, two simultaneous entries, module death while an actor is parked, late verdict, dormant behavior skipped and logged once,
  SchemaVersion refusal, cascade/re-entrancy rejection, emitted events applying after a Deny (D8), required-module gate (D21), partial grant.
- **Module author without core**: a `ModuleTestHarness` library (phase 4 card): a fake core that feeds deliveries and timer events, captures `SubmitVerdict` / `Emit` batches, and offers a fake clock and an in-memory state document. A module's handler classes depend on
  contract DTOs only, so unit tests need no sockets.
- **Integration**: a test starting a real core against fake repositories (as `ServerLifecycleTests` does for telnet) with a real UDS in a temp dir and the trivial module of phase 4 (needs the gRPC packages restored).
- **No contract tests (D26)**: no golden files, descriptor diffs or `buf` until the contract settles after phases 3-5. **No conformance suite (D25).**
- **Module SDK helpers** (C#, optional, G1): connection loop, `Ping` loop, dev-token handling, a typed event router, a context wrapper (an object a behavior uses to call core: named methods that build event records). Deliberately small; the protocol can be spoken without it. Built in card P4-5: see `specs/MODULE_SDK.md` (no dev-token handling, D69).

## Optional behavior metadata in `--describe` (card t_76412a51)

The `--describe` document (D67) may carry an optional `behaviors` array: per behavior type a title, summary, description, hooks (with `required` and a note), the kinds
it applies to (`room`, `item`, `feature`, `living`), its config fields (name, type, required, default, min, max, values, description), an example config and notes.
Core shows it on the Behaviors page and keeps the last successful describe per module, also while the module is stopped. `behavior_types` is unchanged and still
decides which types the module provides.

**No contract version bump.** `contract_version` is the strict-equality number of the Hello contract (D24, section 5). The describe document is not part of that
contract: core's scan reads only the properties it knows and has never failed on others, and the new array is optional. An old module that prints no `behaviors`
is parsed as before; a new module's extra array is ignored by an old core. Bad metadata (wrong shape, unknown hook or kind, text over its limit, an example that
fails its own fields) is dropped per entry with one log line and never stops the module. Format, limits and the SDK builder: `specs/BEHAVIOR_CATALOGUE.md`.

## 12. Module project layout (card t_1e3bebce)

Every module project has the same shape: `<Name>Module.cs` (wiring: name, capabilities, registration of its behaviors, its own start and timers), settings in a module-level file if it has any,
a `Behaviors/` folder with one `ModuleBehavior` file per behavior type and a `Commands/` folder with one `ModuleCommand` file per command (5.4); `State/` holds a state type only when several behaviors share it. The sections 7 and 8 above describe what the
desert and temple modules do; the files are listed in MODULE_DESERT.md and MODULE_TEMPLE.md; the thieves guild module (one command, hide, a learned command; 5.4) is in MODULE_THIEVESGUILD.md. The abstraction and the rules for subfolders are in MODULE_SDK.md ("ModuleBehavior and the
module project layout"). The wire contract (manifest, `--describe`, deliveries) does not depend on the layout.
