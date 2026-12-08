# MUD.Core code review: folders, outliers, responsibility creep, dead code, restructuring

Status: report, not a spec. Written from `hermes` at `111e506` (card t_32f89efa). Docs only: nothing was changed or fixed.
Judged against the owner's rules: (1) no helper grab bags, repetition means a missing abstraction; (2) commands are the unit of behavior;
(3) the Player/Room repository pattern; (4) modules are assumed running; (5) personal and local, simple setups.

Facts versus judgement: counts, sizes and reference numbers come from the commands in the appendix. Role sentences and "belongs in" calls are my reading
of the code. Anything I did not verify is in section 6.

Totals: 292 `.cs` files, 32,696 lines in MUD.Core (19 top-level folders and 6 root files). Largest files: `AdminApi.cs` 1620, `World.cs` 1053, `Living.cs` 781,
`EventDispatcher.cs` 749, `MapGenerator.cs` 702, `ModuleDispatcher.cs` 701.

## Summary (read this if nothing else)

1. **Six zero-byte `.cs` files are tracked** (`Commands/Admin/ShutdownCommand.cs`, `Commands/Creator/{Dest,Edit,LS,Proto,RM}Command.cs`). Nothing references them.
2. **`Components/` is mostly not machinery.** `Search.cs` (192 of 315 lines) and `Roles.cs` are data/rules of a room and a living. `ComponentRegistry` is registered in `World`
   and resolved by nothing in production code (only tests call it).
3. **`World` (1053 lines) and `AdminApi` (1620 lines in its main file, 4795 over 18 files) are the two classes that hurt.** `World` does composition, login/session
   handling, startup seeding, shutdown and the heartbeat. `AdminApi.cs` still holds rooms, players, audit, module control and sign-in in one file, while its 17 siblings are one file per area.
4. **`Living.MoveToRoom` (about 250 lines of movement, Before-chain and item-move rules) lives on the class, and exits are `AnonymousCommand` lambdas in `Room`.**
   That is the largest breach of rule 2 I found.
5. **Dead code is small and mostly cheap to delete**: 6 empty files, 3 `Extensions`-style classes (one of which is mostly unused), about 14 unreferenced members, 2 completed
   startup migrations (210 + 92 lines plus their repository members and 2 `Program.cs` blocks), about 55 lines of commented-out code, and write-only fields.
   The compiler analyzers found only 27 private-member findings; everything public rests on a name search, with the limits in 4.1.
6. **No `D` number or spec path in Core comments dangles.** All 59 `D` numbers appear in `OPEN_QUESTIONS_V2.md` and every `specs/*.md` path in Core exists. No card ids appear in Core.
7. **Namespaces:** 56 files do not match their folder. 47 are the deliberate flat `MUD.Core.Commands` namespace, 6 are the empty files, 3 are the `AdminApi` partials in
   `Deployment/` (they cannot have another namespace).

---

## 1. FOLDER ROLES

Counts are `.cs` files and lines including subfolders. "Uses" and "used by" count (file, type) pairs: a file in folder A mentioning a type declared in folder B
counts 1 per distinct type per file (comments stripped, type names unique across Core, names of 5+ letters; see appendix A.4). They are approximate; use them for shape, not for exact numbers.
`(root)` is the six root files.

| Folder | Files | Lines | Role as the code shows it | Uses (top) | Used by (top) |
|---|---:|---:|---|---|---|
| `Administration/` | 21 | 5137 | The Admin gRPC service: `AdminService` maps results to status codes, `AdminApi` (18-file partial class, 3 of them in `Deployment/`) holds the calls and rules for every web edit, plus admin sessions, the audit record and four static validators | Generation 37, Behaviors 20, Modules 15, Repositories 15, GameObjects 14 | Deployment 5, Commands 5, Repositories 4, root 3 |
| `Areas/` | 3 | 69 | The `Area` entity, the default area, and a start-up backfill that creates area records for existing rooms | Repositories 2 | root 2 |
| `Behaviors/` | 10 | 1184 | Behavior plumbing: the `BehaviorRef` entry, hook names, holders, the in-process registry; `Catalogue/` describes and validates behaviors; `Rooms/` and `Livings/` hold two core behaviors (secret exit, bleeding) | Events 13, GameObjects 7 | Administration 20, GameObjects 9, Events 8, Modules 7, Commands 6 |
| `Commands/` | 61 | 4063 | The command machinery at the top (`ICommand`, queue, source, execution; 369 lines) and one class per command in four subfolders by who may use it | GameObjects 103, root 24, Components 20, Repositories 15, Generation 14 | GameObjects 13, root 6, Modules 4, Administration 3 |
| `Commands/Living/` | 15 | 933 | Commands any living can issue (wear, wield, get, drop, look, attack, eat, wand, wound...) | (as Commands) | |
| `Commands/Creator/` | 23 | 1913 | Creator commands (build, tweak, clone, import/export, generation, modules, teach...); 5 of the 23 files are empty | | |
| `Commands/Player/` | 13 | 726 | Player-only commands (say, tell, chat, who, score, save, chpwd, search...) | | |
| `Commands/Admin/` | 2 | 122 | `PromoteCommand` only; the other file is empty | | |
| `Components/` | 5 | 315 | Name/kind/registry of "components" (`ComponentRegistry`, `ComponentName`, `ComponentKind`), plus two data classes that are not machinery: `Roles` (a living's creator/admin flags) and `Search` (a room's search entries, 192 lines) | GameObjects 4 | Commands 20, Import 3, GameObjects 3, Administration 3 |
| `Deployment/` | 20 | 2964 | Update and deploy: update manager and runner, status service, release/run records, module hand-over driver, a writer for `operations.json`, git inspection, and three `AdminApi` partials | Modules 6, Administration 5 | Modules 8 |
| `Events/` | 11 | 1678 | The event model: `GameEvent`, `EventDispatcher` (queue, Before chains, module verdicts, heartbeat delivery), `BeforeChain`, verdicts, limits | Behaviors 8, GameObjects 7 | Modules 19, GameObjects 18, Behaviors 13 |
| `Fighting/` | 7 | 336 | The combat round: `Combat` (the set of fights, ticked by the world), `Fight`, `Blow`, dice, plus two data types stored on items (`BodyPart`, `WoundBand`) | Wounds 5, GameObjects 4 | GameObjects 5, Commands 3, Administration 2 |
| `Formatting/` | 2 | 178 | `EFormatOptions` (terminal markup options, name shared with Telnet) and `StringExtensions` (list text, article, plural, number words); the code's own comment says the latter "aren't really string extensions" | none | GameObjects 1, Administration 1 (plus 20+ files by `using`) |
| `GameObjects/` | 20 | 2460 | The runtime world objects: `GameObject`, `Room`, `Living`, `Player`, `NPC`, `InventoryItem`, `Feature`, items types (`UsableItem`, `Food`, `Wand`), `Concealment`, `GuildName`, `VitalReading` | Events 18, Commands 13, Behaviors 9, Fighting 5, Wounds 5 | Commands 103, Administration 14, Repositories 7, Events 7, Behaviors 7 |
| `Generation/` | 21 | 2756 | Map generation from seed-map YAML: `MapGenerator`, `GenerationService`, map sources, the `SeedMap` entity and seeder; `Terrains/` is the terrain *library* (terrain types, description fragments, feature templates, neighbour phrases, seed from YAML, validation) | Import 10, Repositories 9 | Administration 37, Repositories 14, Commands 14, root 8 |
| `Generation/Terrains/` | 12 | 1143 | See above | | |
| `Import/` | 7 | 2081 | Area YAML files in and out: `AreaParser`, `AreaImporter`, `AreaExporter`, the definition types, and the file services behind the import/export commands | GameObjects 6, Repositories 5, Behaviors 4 | Generation 10, Commands 6, Administration 5 |
| `ItemTemplates/` | 3 | 269 | The item template entity, its validation rules and reference checks | GameObjects 5, Behaviors 3 | Administration 6, Repositories 3, Import 2 |
| `Modules/` | 46 | 5287 | Core's side of the module system: scan/describe, supervisor, process launch and stale-process check, hand-over planning, registry and tokens, event/command/state/timer dispatch over gRPC, state store | Events 19, Deployment 8, Behaviors 7, GameObjects 7 | Administration 15, root 9, Deployment 6, Commands 6 |
| `NpcTemplates/` | 2 | 88 | The NPC template entity and its rules | root 1, ItemTemplates 1 | Repositories 2, Administration 2 |
| `Repositories/` | 30 | 927 | One class per stored entity (15 in `Interfaces/`, 176 lines), plus things that are not repositories: `PlayerAccounts` and two migrations (see 2) | Generation 14, root 12, GameObjects 7 | Commands 15, Administration 15, root 11, Generation 9 |
| `Repositories/Interfaces/` | 15 | 176 | One `I<Entity>Repository` each | | |
| `Sessions/` | 7 | 844 | The front-end side of core: Session gRPC service, registries of front ends and sessions, connection objects, prompt channel, the front-end token file | Fighting 1, GameObjects 1 | root 2, GameObjects 2, Commands 1 |
| `Usage/` | 5 | 298 | Reads the Claude plan usage log file the cron job appends to and shapes it for the web page; nothing in it is game logic | none | Administration 4 |
| `Wounds/` | 5 | 204 (+ `wound-types.json`) | Authored wound types (`WoundType`, `WoundLibrary`, seeder), the runtime `Wound`, and `WoundedNpcs` (a set of NPCs whose wounds age, ticked by the world) | Repositories 2 | Administration 7, Commands 6, Fighting 5, GameObjects 5 |
| root (6 files) | 6 | 1558 | `World` (composition, `ICoreApi`, login, shutdown, heartbeat), `GameLoop`, `WorldSettings`, `ShutdownCoordinator`, `LoginThrottle`, `EPlayerConnectionStatus.cs` (see below) | Repositories 11, Modules 9, Generation 8, Commands 6 | Commands 24, Repositories 12, GameObjects 6 |

What the dependency counts say:
- **Cycles between folders:** `GameObjects` <-> `Commands` (103 / 13), `GameObjects` <-> `Events` (18 / 7), `GameObjects` <-> `Behaviors` (9 / 7), `Modules` <-> `Events` (19 / 2),
  `Modules` <-> `Deployment` (8 / 6), `Generation` <-> `Import` (10 / 3). `Living` owns a `CommandSource`, so GameObjects <-> Commands is natural; `Modules` <-> `Deployment` is not (the hand-over classes in `Modules/` use `Deployment/` types, and `Deployment/ModuleUpdateDriver` uses `Modules/`).
- **Layer inversions:** `Repositories` uses `Administration` (4, the audit record) and `Generation` (14, terrain library entities); `Wounds` and `Areas` use `Repositories` (2 each).
  Entities whose repositories live in `Repositories/` are declared in four different folders.
- **Biggest consumers:** everything in `Commands/` depends on `GameObjects` (103) and `Components` (20, all of it `Roles`).

### 1.1 Where a folder's name and its contents disagree

| Folder | Disagreement (evidence) |
|---|---|
| `Components/` | Named for machinery, but 207 of 315 lines are `Search` (192, a room feature with entries, cooldowns, discovery flags) and `Roles` (26, living permissions). `ComponentRegistry` appears in `World.cs:198-200` (registers `Roles` only) and in tests; no production code resolves it. `Classify`: 1 reference outside the folder (`ModuleDeployment.Classify` is a different method), `TryGetCoreType`: 0 outside tests |
| `Behaviors/` | Fits as plumbing, but holds exactly two behaviors of its own (`BleedingBehavior`, `SecretExitBehavior`). `BleedingStatus` is a status component on a living, not a behavior. `Catalogue/BehaviorInfo.cs` holds 4 static classes in a file named for one |
| `Fighting/` | Fits `Combat`/`Fight`/`Blow`/dice. `BodyPart` and `WoundBand` are data stored on items (`InventoryItem.WoundBands`, `ItemProperties`), and `WoundBand` is the weapon's wound table. They are about the item, not the fight |
| `Wounds/` | Fits, but it mixes authored data (`WoundType`, library, seeder), a runtime wound, and `WoundedNpcs`, a world-ticked registry that does the same job shape as `Combat` (World calls both, `World.cs:1048` and `:1051`) |
| `Sessions/` | Fits for front-end sessions. The login code a session needs (`World.DoLogin`, `DoCreateUser`, `TakeOverSession`, `PlayerAccounts`, `LoginThrottle`) is not here; it is in `World.cs` and `Repositories/` |
| `Usage/` | Name says nothing about what it holds (Claude plan usage). It is not game logic; it is a host-monitoring feature that happens to be in the game project. Self-contained, so I would leave it |
| `Deployment/` | Fits "update and deploy". It also holds the module hand-over driver (which belongs to the module story) and three `AdminApi` partials whose namespace is `Administration` |
| `Formatting/` | `EFormatOptions` is formatting (terminal markup). `StringExtensions` is English text (list text, article, plural, number words) used by 20+ files. The type name `EFormatOptions` and the file `EFormatOption.cs` disagree |
| `Repositories/` | 4 of its 15 non-interface files are not repositories: `PlayerAccounts` (name/password rules, authenticate), `UsableItemMigration`, `ThievesGuildHideMigration`. `TerrainScopedRepository.cs` holds 4 types (a base and 3 repositories) against "one file each" |
| `Generation/Terrains/` | Holds the *library* (description fragments, feature templates, neighbour phrases, validation, seed), not only terrains. `Generation.cs` holds `Dir`, `Neighbour`, `TerrainTemplate`, `GenContext`, none named `Generation`. `Generation/Library/` holds only a YAML file |
| `Administration/` | `AdminRules.cs` holds 4 validators (`AdminPlayerRules`, `AdminPlayerValidator`, `AdminFeatureValidator`, `AdminRoomValidator`) that are rules about a room or a player. `PROJECT_LAYOUT.md` says rules about an entity live with the entity |
| `Commands/Creator/` | 5 of 23 files are empty. `GenerationCommands.cs` holds three commands |
| root | `EPlayerConnectionStatus.cs` holds `PlayerConnectionStatuses` (name differs; the type comment says "Do I need this?"). `ShutdownCoordinator` has no Core dependency and its only callers are `MUD.Main/Program.cs` and its test |

### 1.2 Files whose namespace does not match their folder (56 of 292)

- **No namespace at all (empty files, 6):** `Commands/Admin/ShutdownCommand.cs`, `Commands/Creator/DestCommand.cs`, `EditCommand.cs`, `LSCommand.cs`, `ProtoCommand.cs`, `RMCommand.cs`.
- **`MUD.Core.Administration` in `Deployment/` (3):** `AdminApi.Deployment.cs`, `AdminApi.ModuleUpdate.cs`, `AdminApi.Update.cs`. A partial class must stay in one namespace, so these cannot change; only the folder can.
- **`MUD.Core.Commands` where the folder says `Commands.<X>` (47):**
  - `Admin/`: `PromoteCommand`.
  - `Living/` (15): Attack, Condition, Drop, Eat, Get, Inventory, Look, Lower, Remove, Stop, Wand, Wear, Wield, Wound, Yield.
  - `Player/` (13): Chat, Chpwd, Commands, Help, Quit, Save, Say, Score, Search, Status, Tell, Term, Who.
  - `Creator/` (18 non-empty): ApplyStatus, Behavior, Build, BuildFeatureEditor, CD, Clone, Create, Export, GenMap, GenerationCommands, Import, Modules, Navigate, Raise, Teach, Terraform, Trans, Tweak.
  - This is consistent (47 of 47) and the namespace also covers the machinery files at `Commands/` top. Every other folder, including `Behaviors/Rooms`, `Generation/Terrains` and `Repositories/Interfaces`, matches.

---

## 2. OUTLIERS

Files that do not belong where they are. "To" is where I would put them. Evidence is what the file does and what references it.

| File | Now in | To | Evidence |
|---|---|---|---|
| `Components/Search.cs` | Components | `GameObjects/` (a room's feature) | A room's search entries and cooldowns; users: `Room`, `SearchCommand`, `AreaImporter`, `BuildCommand`, `AdminApi`, `PlayerAccounts`. No machinery |
| `Components/Roles.cs` | Components | `GameObjects/` | Data class of creator/admin flags; users: `Living`, `PlayerRepository`, 8+ creator commands. Field names are a contract with the web |
| `EPlayerConnectionStatus.cs` | root | `GameObjects/` (beside `Player`), file renamed `PlayerConnectionStatuses.cs` | Only `Player`, `Living`, `World` use it; `Authenticating` is never used outside the file, `Guest` only by one test |
| `LoginThrottle.cs` | root | `Sessions/` | Failed-login memory for front ends; used by `World.IsThrottled/RecordLoginOutcome` and wired in `Program.cs`. (The web has its own, different, 35-line class of the same name) |
| `Repositories/PlayerAccounts.cs` | Repositories | `Sessions/` (with the login code) or `GameObjects/` | Name and password rules, `Authenticate`, retired check; not a repository (it wraps `IPlayerRepository`). Callers: `World.DoLogin/DoCreateUser` |
| `Repositories/UsableItemMigration.cs`, `ThievesGuildHideMigration.cs` | Repositories | delete (section 4.5); if kept, a start-up folder | One-time start-up steps run from `MUD.Main/Program.cs:232-246`; they use repositories but are not one |
| `Generation/Terrains/MapAreaReader.cs` | Generation/Terrains | `Generation/` | Reads a seed map's header; users: `FileMapSource`, `GenerationService`, `SeedMapSeeder`, all in `Generation/` |
| `Administration/AdminRules.cs` (4 validators) | Administration | the entity folders (`GameObjects/` for room, feature, player) | Rules about a room, a feature and a player; `PROJECT_LAYOUT.md` section 2 says this belongs with the entity. 4 reference sites, all `AdminApi` |
| `Deployment/AdminApi.{Deployment,ModuleUpdate,Update}.cs` | Deployment | `Administration/` | Namespace must be `Administration`; 17 sibling partials live there. `PROJECT_LAYOUT.md` places them in `Deployment/` on purpose, so this is a layout-spec change too |
| `Modules/HandOverPlanner`, `ModuleOverlap`, `OutputTail` | Modules | stay, but note the cycle | Use `Deployment/` types (`using MUD.Core.Deployment`); `Deployment/ModuleUpdateDriver` uses `Modules/`. Needs a look at which of the 8 shared types is the shared concept |
| `Fighting/BodyPart.cs`, `WoundBand.cs` | Fighting | `GameObjects/` beside `ItemProperties`, or `Wounds/` | Data stored on a weapon or armour (`InventoryItem.WoundBands`, `Covers`); read by `ItemProperties` and `Fight.Resolve` |
| `Commands/CommandExtensions.cs` | Commands | dissolve (see section 3, 3.10) | `TruncateMessage`/`MessageShortenedNotice` used only by Say, Tell, Chat; `StripKeyword` used by 36 command files. A static `Extensions` class |
| `Behaviors/IBehaviorHolder.cs` (`BehaviorHolderExtensions`) | Behaviors | move onto the holder (see 3.10, rec. 9) | live: `AddBehavior`/`RemoveBehavior` are called from `BleedingStatus`, `BehaviorCommand`, `ModuleEmitActions`, and `FindBehavior` is called by `AddBehavior` (`IBehaviorHolder.cs:29`) plus two tests; a grab bag by name, the missing concept is add/find/remove of behaviors on a holder |
| `Commands/Creator/GenerationCommands.cs` | Commands/Creator | three files | One base class and two commands (`RegenCommand`, `UpdateCommand`) in a file named for none; every other command file holds one command |
| `Repositories/TerrainScopedRepository.cs` | Repositories | three files plus the base | Holds `TerrainScopedRepository` and three subclasses; the folder rule is one file each |
| `Generation/Terrains/Generation.cs` | Terrains | one file per type | Holds `Dir`, `Neighbour`, `TerrainTemplate`, `GenContext` |
| `Behaviors/Catalogue/BehaviorInfo.cs` | Catalogue | split | `BehaviorLimits`, `BehaviorKinds`, `BehaviorFieldTypes`, `BehaviorSchema` and the info type in 296 lines |
| `ShutdownCoordinator.cs` | root | (leave) | Only `MUD.Main` and its test use it and it has no Core type in it. The root rule says "things that are the whole world"; it is a process concern. Moving it means leaving Core, so I do not recommend it |

Folder-level outlier: `Usage/` (298 lines) is the only folder with nothing to do with the game. It reads one file and feeds one rpc. Not worth moving; named here because the owner asked what does not fit.

---

## 3. RESPONSIBILITY CREEP

### 3.1 Size ranking (lines, `wc -l`; classes over 600 marked)

| Rank | Class (file) | Lines | Over 600 | Note |
|---:|---|---:|:---:|---|
| 1 | `AdminApi` (`Administration/AdminApi.cs`) | 1620 | yes | partial class; 18 files, 4795 lines in all |
| 2 | `World` (`World.cs`) | 1053 | yes | |
| 3 | `Living` (`GameObjects/Living.cs`) | 781 | yes | |
| 4 | `EventDispatcher` (`Events/EventDispatcher.cs`) | 749 | yes | |
| 5 | `MapGenerator` (`Generation/MapGenerator.cs`) | 702 | yes | also holds `SeededRandom` (29 lines) |
| 6 | `ModuleDispatcher` (`Modules/ModuleDispatcher.cs`) | 701 | yes | also holds `CompositeEventHandlerResolver` |
| 7-10 | `AreaExporter` 575, `AreaParser` 570, `AreaImporter` 558, `UpdateManager` 537 | | no | not examined for jobs (section 6) |
| 11 | `Player` | 486 | no | |
| 12 | `RepoInspector` 453, `GenerationService` 451 | | no | not examined for jobs |
| 14 | `Room` | 423 | no | |
| 16 | `ModuleRegistry` | 320 | no | |
| 21 | `ModuleSupervisor` | 261 | no | |
| 2xx | `GameObject` 132, `NPC` 50, `Combat` 75, `InventoryItem` 84 | | no | |

### 3.2 Ranking by how much it hurts (job count, how mixed the jobs are, how often it is touched)

1. **World** (jobs: 9, see 3.3) 2. **AdminApi.cs** (6) 3. **Living** (7) 4. **EventDispatcher** (6) 5. **Player/Room persistence** (shared concept, 3.8)
6. **ModuleDispatcher** (5) 7. **MapGenerator** (3 plus duplication) 8. the rest below, which are acceptable.

### 3.3 World (1053 lines, about 65 members)

Jobs it does, with where the code is:
1. Composition: the DI container and assembly scans (`LoadTypes`, 158-250).
2. `ICoreApi` for front ends: sessions, lines, authentication, create (`OpenSession` 404 .. `CreateAdminApi` 500).
3. Login and player lifecycle: `DoLogin`, `DoCreateUser`, `AddPlayer`, `RemovePlayer`, `TakeOverSession`, `AttachPlayer`, `RetireConnection`, `MoveToDefaultRoomIfLocationMissing` (about 200 lines, 757-950).
4. Start-up sequence: area backfill, default area, seeders, import, heartbeat index (`PrepareDefaultArea`, `ImportContent`, `IndexStoredHeartbeatEntries`, `World.cs:500-540`).
5. Game-thread work queue: `Post`, `PostModuleCall`, `TryRunOnGameThread`, `RunOnGameThread`.
6. Persistence worker start, final-save bookkeeping (`startPersistence`, `BeginFinalSave`, `IsFinalSavePending`).
7. Shutdown (`Stop`, `beginShutdown`, `DescribeUnsaved`).
8. The heartbeat tick (`doHeartbeat`: Combat, WoundedNpcs, event heartbeats).
9. Admin wiring: `CreateAdminApi` builds an `AdminApi` and its host (about 90 lines, 500-592), plus three repository accessors that exist only for the migrations in `Program.cs` (`GetPlayerRepository/GetRoomRepository/GetItemTemplateRepository`; `GetItemTemplateRepository` has one caller).

Belongs elsewhere: 3 (login/session), 4 (start-up), 9 (admin wiring: `WorldAdminHost` already exists in `Administration/AdminHost.cs`).
Missing abstractions (named types, not helpers):
- **`PlayerSessions`** (or `Logins`): the set of online players and their sessions with `DoLogin`, `DoCreateUser`, `TakeOverSession`, `AttachPlayer`, `RetireConnection`, `PlayerAccounts` and `LoginThrottle`. Lives in `Sessions/`.
- **`WorldStartup`**: the ordered list of start-up steps (backfill, seeders, import). It is a sequence with a name; today it is a block in `World`.
First cut (smallest first): move the body of `CreateAdminApi` into `WorldAdminHost`; then move items 3 into `PlayerSessions` with World holding one instance. Structure only; `ICoreApi` stays implemented by `World` and forwards.

### 3.4 AdminApi (partial, 4795 lines in 18 files; `AdminApi.cs` alone 1620 with about 110 members)

17 of the 18 files are one area each (`.ItemTemplates`, `.SeedMaps`, `.Library`, ...). The main file is the 18th "area" and is actually five areas plus statics:
- sign-in and session (`WebAuthenticate`, `Authenticate`, `Logout`, `GetSession`, `ChangePassword`, 130-230);
- rooms (list/get/update/create/move/delete and their helpers, 232-700, about 470 lines);
- players (`ListPlayers` .. `SavePlayer`, 705-860);
- audit (`ListAudit` and `BuildEntries`, `TryAudit`, `Finish`, `TrySetOutcome`, 862 and 1283-1330);
- module control (`ListModules` .. `StartModuleHandOver`, 904-1050);
- wire-shape conversions and diff rows (static `RoomFrom` x2, `DetailFrom`, `SummaryFrom`, `ToBson`, `CompactJson`, `WriteJson`, `DiffText/DiffNumber/DiffOptionalText`, 1157-1620, about 460 lines).
Missing abstraction: the repeated `DiffText`/`DiffNumber`/`DiffOptionalText` and the audit-row building are the same concept three times: **a `FieldChange`** (field, old, new → audit row and BSON `$set` entry). Introduce it as a type used by the audit and the update.
First cut: split `AdminApi.cs` by area into `AdminApi.Session.cs`, `.Rooms.cs`, `.Players.cs`, `.Audit.cs`, `.Modules.cs`, following the 17 existing partials. Move only; no signature or text change. Largest payoff for least risk in this report.

### 3.5 Living (781 lines)

Jobs:
1. Stats, vitals, experience (top of file).
2. Wounds and death (`AddWound`, `AgeWounds`, `CheckDeath`, `Die`, 94-150).
3. Known commands and command resolution (`LearnCommand`, `ResolveCommand`, `GetItemCommandSource`, `GetKnownCommandSource`, 724-770).
4. Belongings: inventory, worn items, held items, carry limit, description (`ItemsOnPerson`, `IsOnPerson`, `RemoveFromPerson`, `CanCarryMore`, `HeldIn`, `DescribeBelongings`, 241-310).
5. **Movement rules**: `MoveToRoom`, `StillCanMove`, `CommitMove`, `MoveParties`, `MovePayload`, `AnnounceMove`, **`MoveItemsThrough`**, `AnnounceItemMoves`: the Before chain, re-validation, messages (466-720, about 250 lines).
6. Target matching (`MatchAmong`, `Match`, 407-480).
7. Event-chain bookkeeping (`RegisterWaitingChain`, `CancelWaitingChains`, `RunBefore`).
Jobs 5 and 4 break rule 2. The rules of moving through an exit sit on `Living` and the exit command is a lambda created in `Room.RebuildExitCommands` (`Room.cs:190-220`, `AnonymousCommand`). The rules of getting and dropping are in `GetCommand`/`DropCommand` but delegate the Before-chain part to `Living.MoveItemsThrough`.
Missing abstractions: an **exit command class** (`ExitCommand`, replacing the `AnonymousCommand` lambda and holding the movement rule); a **`Belongings`** type (inventory, worn, held, carry limit, description; the stored lists keep their field names).
First cut: introduce `ExitCommand` (a real `ICommand`) and move `MoveToRoom`/`CommitMove`/`StillCanMove` rules into it, with `Living` keeping only "put me in this room". Medium risk (Before chains, the secret-exit behavior, `TransCommand` and `NavigateCommand` call `MoveToRoom`).

### 3.6 EventDispatcher (749 lines)

Jobs: the event queue and `Pump`; creating events and cascade checks; Before-chain lifecycle (`BeginBefore*`, `StartBefore`, `ExpireChains`, deliveries, `SubmitVerdict`, 320-565); applying emitted events and requests; heartbeat delivery (`DeliverHeartbeat`, `DeliverIndexedHeartbeats`, 664-718); the dormant-entry counter and its log (`NoteDormant`, `ReportDormant`, 615-660); handler resolution; observers (`AddObserver` is called only by tests).
Missing abstractions: **heartbeat delivery** belongs with `HeartbeatIndex` (50 lines, same folder); **`BeforeChains`** (the table of chains and deliveries) next to `BeforeChain` (334 lines, already a class).
First cut: move `DeliverHeartbeat`/`DeliverIndexedHeartbeats` into the heartbeat index type. Move only. `EventDispatcher.Current` is a static used by `NPC.RemoveFromWorld`; leave it for now, flagged.

### 3.7 ModuleDispatcher (701 lines), MapGenerator (702 lines)

- **ModuleDispatcher:** delivery to modules, verdicts, command declaration/registration/run (`DeclareCommands`, `RegisterCommand`, `RunCommand`, 271-400), emit (`Emit`, `Prepare`), module state (`SetState`, `TryGetState`), **timers** (`ScheduleTimer`, `CancelTimer`, `Tick`, 582-690, about 110 lines, `TimerCount` is test-only). Missing: **`ModuleTimers`**. First cut: move the timers and the nested `CompositeEventHandlerResolver` (own file). Low risk.
- **MapGenerator:** the generator (134-420) and the YAML reading of templates, legend, grid and overrides (423-585), plus `CheckKeys`, `Scalar`, `Text`, `Int`, `StringList` (606-660) which are **duplicated** with `AreaParser.cs:478-545` (identical `CheckKeys` bodies; `Scalar`/`StringList` the same shape) and partly with `LibrarySeed.Scalar`. Repetition signals a concept: **a typed reader over a YAML mapping that records errors with a context path** (a `YamlMapReader`, with `_errors` and `ctx` as state). If the owner agrees that is a concept and not a helper, introduce it; if not, leave the three copies and say so. Not a quick win.

### 3.8 Player (486) and Room (423): the same persistence code twice

`Player.PostSnapshot` (169-211) and `Room.Post`/`Save`/`SaveState`/`SaveSearchState` (255-360) both build a `PersistRequest` from `((ISnapshotRepository)_repo).CollectionName`, a field-level `$set` kind with a whole-document fallback, and call `Sink.Post`. Same shape in two entity classes: the missing concept is **"a stored entity queues its own save through its repository"**, a method on the repository (`Queue(entity, kind, reason)`), not on the entity. This is the repository pattern the owner named (rule 3) applied one step further. Needs an owner decision before a card (it changes who builds the request); stored shape and queueing behavior would not change.
Other Player jobs: password sync and change (`SyncPasswordFromStore`, `TryChangePassword`, 256-300), terminal and prompt handlers, **input-line handling** (`DataReceivedHandler`, `RunLine`, `OfferLineToBehaviors`, `FinishLine`, 355-486, about 130 lines: this is how a typed line becomes a command, and an NPC does not have it). Missing: **`LineInput`** or similar for the line-to-command path; leave until NPCs need it.
Room other jobs: temporary exits, exit commands (3.5), `ApplyDefinition`, description and examine. Acceptable apart from the exit commands.

### 3.9 The rest of the named list

| Class | Lines | Verdict |
|---|---:|---|
| `NPC` | 50 | Small. Smell: `RemoveFromWorld` reaches into three world registries (`_world.Combat`, `EventDispatcher.Current.Heartbeats`, `_world.WoundedNpcs`); copy of `TemplateId`/`TemplateVersion` (see 5.12) |
| `GameObject` | 132 | Fine: component bag (`TryGetComponent`..), `Examine`, matching |
| `InventoryItem` | 84 | Fine. It forwards 6 properties to `ItemProperties` to keep the stored shape flat; leave |
| `Combat` | 75 | Fine and clean (fights, `Heartbeat`). The attack rules live in `Fight.Resolve`/`Blow`, not in `AttackCommand`, because combat is world-ticked; rule 2 would put them in a command, which is a design change for the owner, not a refactor |
| `ModuleSupervisor` | 261 | Fine. Its own summary says it was reduced to a coordinator (17 public methods, mostly delegating to 7 parts) |
| `ModuleRegistry` | 320 | Acceptable: one 120-line method (`Hello`, 141-260, the handshake) and hand-over bookkeeping (`ExpectHandover`, `Promote`, `SwitchTo`). Watch `Hello` |
| `WoundedNpcs` vs `Combat` | 34 / 75 | Two world-ticked registries of NPCs; same shape. Keep, note it |

### 3.10 Classes named for a grab bag (rule 1)

By name: `StringExtensions` (140 lines, 4 of its 8 methods have callers outside the folder; `GetNumberText`, `IsPlural` and `GetPlural` do not, see 4.2), `CommandExtensions` (37), `BehaviorHolderExtensions` (live: `AddBehavior`/`RemoveBehavior` have production callers and `FindBehavior` is used by `AddBehavior`; the concept is behavior add/find/remove on a holder), `ModuleProcessSupport` ("Support"). The rest of the 45 static classes in Core (appendix A.5) hold one rule set each (`*Rules`, `*Validator`, `*Seeder`) and are not flagged.
- `StringExtensions`' live methods are English text for names (list text, article, number words). The concept is a noun phrase for a thing; today it is spread across `Room`, `Living`, `GetCommand` and `DropCommand`. I cannot name it with confidence from the call sites, so I recommend only deleting the dead methods and leaving the rest.
- `CommandExtensions.TruncateMessage` + notice is the same three lines in `SayCommand`, `TellCommand` and `ChatCommand`: the concept is **a spoken line that has a length limit** (`SpokenLine`). `StripKeyword` is how a command takes its argument from the typed line; it is an `ICommand` operation used by 36 of 47 command files, so it belongs on a command base type if one is introduced (5, "considered").

---

## 4. DEAD CODE

### 4.1 Method and what it cannot see

1. **Compiler analyzers** (appendix A.3): a scratch copy of the repo outside the worktree, `MUD.Core` built with IDE0051, IDE0052, IDE0059, IDE0060, CA1812, CA1823, CA1801, CS0169, CS0414, CS0649 on. The build succeeded. This is exact for **private and local** items only. It cannot judge anything `public` or `internal` because other assemblies (tests, Main, web) use them.
2. **Solution-wide name search** (appendix A.2): every identifier token in every `.cs` and `.razor` file of the whole solution (all projects, tests, modules, web, comments stripped) counted per file. A public type or member whose name appears nowhere else is "no references". A name that appears only in `MUD.Tests`/`MUD.Web.Tests` is "test-only". A member's use inside its own file can be mistaken for its definition, which is how `FindBehavior` (called by `AddBehavior` in the same file) was wrongly listed as test-only; same-file callers were rechecked for every 4.3 item. This is name-based, so a common name can look used (false negative) but a zero-reference result is reliable except for the blind spots below.
3. **Blind spots:** reflection and serialization (BSON class maps and discriminators, `[BsonElement]` fields, YAML), the DI assembly scan (`Scrutor` in `World.LoadTypes`, repositories and commands are discovered this way and look unreferenced), the command scan (`CommandSource.LoadCommandsFromAssembly` and the `AssignableTo<ICommand>` scan), gRPC/rpc message members, `InternalsVisibleTo(MUD.Tests)`, string-built names. The scan hits for commands and repositories (about 60 types) are all loaded by those scans and are **not** dead; I do not list them.

### 4.2 Unreferenced (no reference anywhere in the solution, tests included)

| What | Where | Evidence |
|---|---|---|
| 6 empty files | `Commands/Admin/ShutdownCommand.cs`, `Commands/Creator/{Dest,Edit,LS,Proto,RM}Command.cs` | 0 bytes, tracked in git (`ce8f7b9`), no namespace, no type; the names appear nowhere in the solution |
| `StringExtensions.GetNumberText` | `Formatting/StringExtensions.cs:32` | 0 references anywhere |
| `StringExtensions.IsPlural` and `GetPlural` | `:124`, `:111` | `IsPlural` has 0 callers; `GetPlural` is called only from `IsPlural` |
| `GameLoop.ForConnected` | `GameLoop.cs:36` | 0 references |
| `GameLoop.IsStopRequested` | `GameLoop.cs:175` | 0 references |
| `FailPolicy.MarkOpen` | `Events/FailPolicy.cs:23` | 0 references (`MarkClosed` has 1, a test) |
| `UpdateBranchStore.DefaultBranch` | `Deployment/UpdateBranchStore.cs:45` | 0 references |
| `RepoInspector.CachePath` | `Deployment/RepoInspector.cs:213` | 0 references |
| `TerrainRegistry.IsRegistered` | `Generation/Terrains/TerrainRegistry.cs:18` | 0 references |
| `StoredRoomLine` | `Generation/Terrains/Library.cs:78` | 0 references |
| `CommandSource.LoadCommandsFromAssembly` | `Commands/CommandSource.cs:71` | 0 references (the live scan is in `World.cs:185`) |
| `WandCommand.Supplier` | `Commands/Living/WandCommand.cs:20` | 0 references |
| `FrontEndConnection.PendingEvents`, `SessionCount` | `Sessions/FrontEndConnection.cs:51,80` | 0 references |
| `AdminApi.MaxGenerationKeys` | `Administration/AdminApi.Generation.cs:15` | 0 references (a constant) |
| `PlayerConnectionStatuses.Authenticating` | `EPlayerConnectionStatus.cs` | 0 references outside the enum, tests included. `Guest` is the enum default (0) and one test asserts it (`RetiredLoginTests.cs:73`), so it stays. Check `Player.ConnectionStatus` is not stored by value before removing (not checked) |

### 4.3 Referenced only from tests (candidates, not certain)

`IEventObserver` and `EventDispatcher.AddObserver` (3 test files), `ComponentRegistry` (`Classify`, `TryGetCoreType`; both `RegisterCore` overloads are live through `World.cs:201`) and `ComponentKind`
(2 test files; the only production line is `World.cs:198-200`), `FailPolicy.MarkClosed`, `GameLoop.PendingModuleCalls`, `EventDispatcher.WaitingChains`/`QueuedCount`, `GameEvent.FindParty`, `InProcessBehaviorRegistry.HasInfo`/`RegisterHeartbeat`, `Combat.Fights`, `Player.HasPrompt`, `GuildName.IsSameGuild`, `MapAreaReader.ReadDirectory`, `CommandQueue.HasMoreCommands`, `FrontEndRegistry.ConnectionCount`, `ModuleSupervisor.IsRequiredGateOpen`, `ModuleConnection.PendingDeliveries`, `ModuleDispatcher.PendingVerdictCount`/`TimerCount`.
`BehaviorHolderExtensions.FindBehavior` was first listed here in error and is removed: it has a same-file production caller (`AddBehavior`). Every item above was rechecked for same-file callers: a word search of non-test code finds only the declaration line for each.
Many of these are counters kept for tests to observe. Whether a test seam in a production type counts as dead is the owner's call; I would delete the ones whose only caller is a test about that very member and keep counters tests need to assert.

### 4.4 Private and local findings from the compiler (exact)

| Rule | Finding |
|---|---|
| IDE0051 unused private member | `AdminApi.EntryArray` (`AdminApi.EntityBehaviors.cs:90`), `AreaImporter.ById` (`AreaImporter.cs:493`) |
| IDE0052 written, never read | `TermCommand._world`, `HandOverPlanner._log`, `HandOverReservations._log`, `ModuleDispatcher._log`, `ModuleOverlap._log`, `SessionConnection._worldIsStopping` |
| IDE0060 parameter never read | `AdminApi.cs:1126` `room` (`RegisterLiveRoom`), `AdminApi.Library.cs:310` `id`, `LibrarySeed.cs:84` `warnings`, `ModuleDispatcher.cs:171` `party`. (`Player.cs:355 sender` and `World.cs:1027 state` are event/timer signatures: keep) |
| IDE0059 value assigned, never used | `SecretExitBehavior.cs:106 lineValue`, `SearchCommand.cs:53 success`, `SystemUpdateRunner.cs:46 ignored`, `EventDispatcher.cs:407 handler`, `AreaImporter.cs:348 template`, `AreaParser.cs:54 defaultZ`, `ModuleEmitActions.cs:69 local`, `RequiredModuleGate.cs:45 error`, `World.cs:413 connection`, `World.cs:715 ignored` |
| Others | CA1806 `OperationsWriter.cs:104` (the `flock` result is not checked), CA1062 `LibrarySeed.Parse` (null check on `errors`): not dead code, noted only |

CA1812, CA1823, CS0169, CS0414, CS0649 reported nothing: no unused internal classes, no unused fields declared but never assigned.

### 4.5 Code kept for completed migrations

The comments on both say "delete it, and this call, once it has run on the live database". **I cannot see the live database, so I do not know that either has run.** The owner has to confirm before they are deleted.

| Item | Size | Where it is wired / what else exists only for it |
|---|---|---|
| `UsableItemMigration` | 210 lines | `MUD.Main/Program.cs:241-246`; `IPlayerRepository.ListStoredItems` (+ `PlayerRepository.cs`), the room-documents method on `IRoomRepository`, `World.GetItemTemplateRepository` (one caller: this), a test file |
| `ThievesGuildHideMigration` | 92 lines | `MUD.Main/Program.cs:232-237`; `IPlayerRepository.ListGuildCommandsAndBehaviors`, `PlayerRepository.cs`, `MUD.Tests/ThievesGuildHideMigrationTests.cs` |
| The learned-command and wound migrations | not found | There is no separate learned-command migration beyond `ThievesGuildHideMigration` (it teaches `hide`), and no wound migration in Core |
| Retired behavior types | none left | No class or constant for `ThievesGuildHide`, `UsableBehavior`, `FoodBehavior`, `WandBehavior` or `BleedingProperty` remains in Core except the string `RetiredBehaviorType = "ThievesGuildHide"` inside the migration and comments |
| Start-up seeders and backfills (not one-time) | | `AreaBackfill` (`World.cs:510`, creates area records for rooms that predate areas), `WoundTypeSeeder`, `SeedMapSeeder`: run on every start. `AreaBackfill` is the one that could retire once the owner knows no pre-area rooms remain; not dead today |
| "Legacy" deploy support | | `DeployRecords.cs:17-31,118-128` (`Legacy`, `DescribeLegacy`): reads releases made by the old script. Alive while any such release exists on disk; not checked |

### 4.6 Commented-out code and stale comments

- `Commands/Admin/PromoteCommand.cs:46-47` and `:93-99`: 33 of its 122 lines are comments, mostly a retired approach (re-creating the player as another class) the author says "I am keeping it here for the neat regex stuff".
- `Commands/Player/StatusCommand.cs:25-30`: 6 commented lines (statuses list).
- `Commands/Player/SearchCommand.cs:37-41`: commented calls.
- My regex only catches statement-shaped lines; there may be more.
- `EPlayerConnectionStatus.cs`: `// Do I need this?` on the enum.
- `Formatting/StringExtensions.cs:31`: "these just aren't really string extensions".
- **Spec references:** 244 `D<number>` mentions of 59 distinct numbers in Core comments; every one of the 59 appears in `specs/OPEN_QUESTIONS_V2.md`. All 24 distinct `specs/*.md` paths named in Core exist. There are no card ids (`t_xxxxxxxx`) in Core. So nothing dangles; the references are dense (`EventDispatcher`, `Verdict`, `World` carry 10-16 each) and a reader needs the spec open to follow them, but I count that as noise, not dead code.

### 4.7 Settings read by nothing

`WorldSettings` (6 properties), `UpdateSettings` (6), `ModuleHostOptions`, `ModuleSupervisorOptions` and `EventLimits` properties were each searched by name across Core and Main: none is read by nothing. Observations:
- `UpdateSettings.Ref` and `Branch` both name the default branch (`UpdateManager.cs:99`: Branch if set, else Ref). Two settings for one value; harmless, but one can go.
- `WorldSettings.SpoolDirectory` is read by `World.SpoolDirectory` and is not in `appsettings.json` (it defaults to a path), as is intended.

### 4.8 Unreferenced files other than the empty ones

None found beyond 4.2. Every non-empty `.cs` file declares at least one type that is used (or loaded by the DI or command scan).

---

## 5. RECOMMENDATIONS

Ordered cheapest first. **Kind:** delete, move, split, introduce. **Structure only:** yes means no stored shape, rpc, route or user-visible text changes. Size is in cards; one card is one agent run with tests.

| # | Step | Kind | Files affected | Risk | Structure only | Size |
|---:|---|---|---:|---|---|---|
| 1 | Delete the six empty files | delete | 6 | none (nothing references them) | yes | 0.25 card; fold into 2 |
| 2 | Delete the unreferenced members in 4.2 and the private findings in 4.4 (`StringExtensions` 3 methods, `ForConnected`, `IsStopRequested`, `MarkOpen`, `DefaultBranch`, `CachePath`, `IsRegistered`, `StoredRoomLine`, `LoadCommandsFromAssembly`, `Supplier`, `PendingEvents`, `SessionCount`, `MaxGenerationKeys`, 2 private members, 6 write-only fields, unused parameters) | delete | about 25 | low; compile and test | yes | 1 card |
| 3 | Delete the commented-out code in `PromoteCommand`, `StatusCommand`, `SearchCommand` and the stale `// Do I need this?` and `// not really string extensions` comments | delete | 5 | none | yes | fold into 2 |
| 4 | **Confirm with the owner, then delete both migrations**, the two `Program.cs` blocks, `ListStoredItems`, `ListGuildCommandsAndBehaviors`, the room-documents method, `GetItemTemplateRepository` and the tests of the two | delete | about 11 | low once confirmed; wrong if either has not run | yes (the data stays as written) | 1 card |
| 5 | Split `AdminApi.cs` into `.Session`, `.Rooms`, `.Players`, `.Audit`, `.Modules` partials. Move `AdminApi.{Deployment,ModuleUpdate,Update}.cs` to `Administration/` and record it in `PROJECT_LAYOUT.md` | split, move | 1 → 6 and 3 moved | low (pure move; tests unchanged) | yes | 1 card (the spec edit is a second, doc-only card because this one may not touch other specs) |
| 6 | Move `Search` and `Roles` to `GameObjects/` (namespace changes; the BSON field names `search`, `roles` do not). Decide what to do with `ComponentRegistry`/`ComponentKind` (delete, or wire it to a real consumer). If deleted, `Components/` has one file (`ComponentName`) and goes into `GameObjects/` too | move, then delete | about 35 for the `using` updates (Roles 15+, Search 7+) | low; check no class discriminator carries the namespace | yes | 1 card |
| 7 | Move `EPlayerConnectionStatus.cs` to `GameObjects/PlayerConnectionStatuses.cs`; move `LoginThrottle` and `PlayerAccounts` to `Sessions/`; move `MapAreaReader` to `Generation/`; move `BodyPart`/`WoundBand` beside `ItemProperties` | move | about 25 | low; unused enum values stay until stored use is checked | yes | 1 card |
| 8 | Tidy file-per-type: split `GenerationCommands.cs`, `TerrainScopedRepository.cs`, `Generation/Terrains/Generation.cs`, `BehaviorInfo.cs`, `AdminRules.cs`; move the 4 validators to their entities | split, move | 5 → 15 | low | yes | 1 card |
| 9 | Dissolve `CommandExtensions` and `BehaviorHolderExtensions`: introduce `SpokenLine` (text plus its limit and the notice) for Say/Tell/Chat; put `StripKeyword` on the command type (see considered below); move behavior add/find/remove onto the holder (a base type or the interface's implementers; `FindBehavior` stays, `AddBehavior` uses it) and drop the extension class | introduce, move | about 6 plus tests | low; the notice text is unchanged | yes | 1 card; needs the owner's yes on `SpokenLine` |
| 10 | Move timers out of `ModuleDispatcher` (`ModuleTimers`) and the nested resolver and `SeededRandom` to their own files; move heartbeat delivery to `HeartbeatIndex` | split | 3 → 6 | low | yes | 1 card |
| 11 | `World`: move the `CreateAdminApi` body into `WorldAdminHost`; introduce `PlayerSessions` (login, create, take-over, attach, retire, final-save) and `WorldStartup` (the ordered start-up steps); `World` keeps `ICoreApi` and forwards | introduce, split | about 10 | **medium**: game-thread rules, login tests, `ICoreApi`; stays behavior-neutral | yes | 2-3 cards |
| 12 | Introduce `FieldChange` in `AdminApi` (the three `Diff*` helpers and audit-row building) | introduce | 3-4 | low-medium | yes (audit rows keep their shape) | 1 card, after 5 |
| 13 | Introduce `ExitCommand` (a real command holding the movement rule), then move movement out of `Living` and `Belongings` out of `Living` | introduce, split | about 20 | **medium-high**: Before chains, secret exits, trans/navigate, many tests | yes if events and messages are kept | 2-3 cards |
| 14 | Repository queues the entity's save (`Player` and `Room` share the same code); needs an owner decision | introduce | about 6 | medium (persistence ordering, final save) | yes | 1-2 cards |
| 15 | YAML reader duplicated in `MapGenerator`, `AreaParser`, `LibrarySeed` (3.7); needs owner agreement that it is a concept, not a helper | introduce | 3 | low-medium | yes | 1 card |
| 16 | Optional: `Modules/` has 46 files in four groups (process, hand-over, dispatch, state); subfolders would match `Commands/` and `Repositories/` | move | 46 plus `using` | low, noisy | yes | 1-2 cards |
| 17 | Look at the `Modules` <-> `Deployment` cycle and decide which of the 8 shared types is the shared concept | analysis first | about 6 | unknown | n/a | 0.5 card |

Cards 1-4 can be one or two cards in practice. Steps 5, 6 and 10 are the best payoff for the risk. 11 and 13 are where the real design debt is and should not be started until 5 and 12 are done, because both touch `World` and `Living` in ways the other steps do not.

### Considered and not recommended

- **A `Command` base class for the 47 command files that repeat keywords/category/`SourceFile`/`HelpText`.** The repetition is real, but `SourceFile = SourcePaths.Capture()` uses `[CallerFilePath]` at the declaration, so a base class cannot hold it. I could not find a name for the concept that removes the copies without losing that. Leave and revisit if `SourceFile` changes.
- **`TemplateOrigin` for the `TemplateId` + `TemplateVersion` pair** copied on `NPC`, `InventoryItem` and `Feature` (and in two import definitions). Nameable, but the stored fields are flat on three documents; a type would need forwarding properties like `ItemProperties`. Cost exceeds value for 2 fields. Leave the copies.
- **Merging `Fighting/` and `Wounds/`**. The names fit; the shared piece is the world-ticked registry shape, which is two small classes. Leave.
- **Changing the flat `MUD.Core.Commands` namespace.** 47 of 47 agree; every test and the scan use it. Record it in `PROJECT_LAYOUT.md` instead.
- **Moving `ShutdownCoordinator` out of Core.** It would leave the project; no gain.

### What I would NOT change

`Repositories/` one-per-entity with `Interfaces/` (the pattern the owner named; only the non-repositories go), `Commands/` four subfolders, `ModuleSupervisor` (already a coordinator), `Combat`, `GameLoop`, `Events/` as a folder, `Usage/`, `InventoryItem`'s forwarding properties, `Generation/Library/terrain-library.yaml`, and the static `*Rules`/`*Validator` classes (each holds one rule set).

---

## 6. WHAT WAS NOT CHECKED

- **Reflection, serialization and scans:** BSON class maps and discriminators, `[BsonElement]` names, YAML keys, protobuf messages, the Scrutor scans. I did not run the game, a test or a build of the whole solution; I built `MUD.Core` only in a scratch copy for the analyzers. I did not run the tests.
- **Whether `PlayerConnectionStatuses` values are stored**, so I do not claim `Authenticating` is removable.
- **Whether the two migrations have run on the live database.** I have no access to it.
- **Moves and namespace changes:** I did not check whether any BSON class discriminator or serialized name includes a namespace, so the "low risk" on moves 6 and 7 assumes it does not. I did not build the moves.
- **Roles read line by line:** I read the member lists and file heads of the large classes and the files named in the findings; I did not read every one of the 292 files in full. Role sentences for `Import/`, `Generation/`, `ItemTemplates/`, `NpcTemplates/`, `Sessions/`, `Usage/` and `Deployment/` come from headers and member lists, not a line-by-line read.
- **Not examined for jobs:** `AreaExporter`, `AreaParser`, `AreaImporter`, `UpdateManager`, `RepoInspector`, `GenerationService` (all 450-575 lines).
- **Rule 2 for NPCs:** I did not check whether any NPC issues commands today; I only read `NPC.cs`. The `KnownCommands`/learned-command design was read in `Living` and `Commands/CommandSource` and not tested.
- **Name-based reference counts** miss real references hidden behind common names and over-count when two types share a name. Zero-reference results are reliable apart from the blind spots in 4.1; the test-only list is a lower bound.
- **Dependency counts** use type names unique across Core of 5+ letters; shorter and duplicated names were not counted.
- **Other projects** (`MUD.Web`, `MUD.Main`, modules, `MUD.Data`, scripts) were searched for references to Core items only; their own dead code and layout are out of scope. `scripts/touch-audit/StandinCore` was not scanned.
- **CI, appveyor and the deploy scripts** were not read for references to Core files.
- **The `.csproj` embedded resources** (`terrain-library.yaml`, `wound-types.json`) were noted, not audited.

---

## Appendix: commands and scripts

All run from the worktree (`/home/mark/Repos/MUD/.worktrees/t_32f89efa`), `MUD.Core` unless noted.

**A.1 Sizes and counts**
```
for d in */; do d=${d%/}; f=$(find $d -name '*.cs' | wc -l); l=$(find $d -name '*.cs' -print0 | xargs -0 cat | wc -l); echo "$d $f $l"; done
wc -l *.cs
find . -name '*.cs' -not -path './obj/*' -not -path './bin/*' | xargs wc -l | sort -rn | head -60
find . -type d | while read d; do n=$(ls $d/*.cs 2>/dev/null | wc -l); [ $n -ge 5 ] && echo "$d $n"; done
cat Administration/AdminApi*.cs Deployment/AdminApi*.cs | wc -l        # 4795, 18 files
```
Results: 292 files, 32,696 lines; 19 top-level folders (286 files) + 6 root files; second-level folders with 5+ files: `Commands/Living` 15, `Commands/Creator` 23, `Commands/Player` 13, `Repositories/Interfaces` 15, `Generation/Terrains` 12.

**A.2 Reference scan (dead code).** A Python script (3 passes) over every `.cs`/`.razor` under the repo root, skipping `bin`, `obj`, `.git`:
1. strip `//` comments; tokenize `\b[A-Za-z_]\w+\b` into a count per (name, file);
2. for every `public`/`internal` type declared in MUD.Core, print it if no file other than its own declares or uses the name outside the tests (`MUD.Tests`, `MUD.Web.Tests`);
3. for every `public`/`internal` member with a name of 4+ letters, print it if the name occurs once in its own file and in no other non-test file (and say how many test files use it).
The member regex was `^\s*(public|internal)\s+(modifiers)*[\w<>\[\],\.\?\(\)]+\s+(\w+)\s*(\(|\{|=|;)`. Results are 4.2 and 4.3. Each finding I list was then read in its file.

**A.3 Analyzer build (scratch copy, never committed)**
```
rsync -a --exclude .git --exclude bin --exclude obj ./ $TMPDIR/scratch/        # repo root
# Directory.Build.props: EnforceCodeStyleInBuild=true, AnalysisLevel=latest-all
# MUD.Core/.editorconfig: severity=warning for IDE0051 IDE0052 IDE0059 IDE0060 IDE0005 CA1823 CA1812 CA1801 CS0169 CS0414 CS0649
dotnet build MUD.Core/MUD.Core.csproj -v q -nologo      # in the scratch copy, .NET SDK 8.0.128; Build succeeded
```
The worktree has no analyzer files added. Output is the table in 4.4.

**A.4 Namespaces and folder dependencies.** Python over `MUD.Core`: read the first `namespace` line of every `.cs`, compare to `MUD.Core.<folder path with dots>` (56 mismatches, section 1.2). For dependencies, map every declared type name (class, interface, enum, struct, record) to its folder (names declared in one folder only, 5+ letters), then for every file count the distinct mapped type names it mentions (comments stripped) that belong to another folder; sum by folder pair. Counts are in the section 1 table.

**A.5 Static classes and spec references**
```
grep -rnE "^\s*(public|internal)\s+static\s+class\s+\w+" --include=*.cs .                 # 45 classes
grep -rnoE "\b(D[0-9]{1,3}|t_[0-9a-f]{8})\b" --include=*.cs .                              # 244 D mentions, 59 distinct, 0 card ids
for d in <each D number>; do grep -qE "\b$d\b" ../specs/OPEN_QUESTIONS_V2.md || echo MISSING $d; done   # none missing
for f in $(grep -rhoE "specs/[A-Za-z_0-9]+\.md" --include=*.cs . | sort -u); do [ -f ../$f ] || echo MISSING $f; done   # none missing
git ls-files -s Commands/Admin/ShutdownCommand.cs; ls -la Commands/Creator/{Dest,Edit,LS,Proto,RM}Command.cs   # all 0 bytes, tracked
grep -rniE "migrat|one-time|legacy|retired|backfill|obsolete|deprecated" --include=*.cs .   # section 4.5
grep -rnE "^\s*//\s*(var|if|foreach|return|await|_\w+\.)[^/]*[;{}]\s*$" --include=*.cs .    # commented-out code (4.6)
```
