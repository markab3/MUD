# Planar Realms — Project and folder layout

Status: current. Written from the tree on `hermes` at commit `236d23d` (card t_05a883cc). Derived from `MUD.sln`, the `.csproj` `ProjectReference`
entries and `ls` of every folder named here. It replaces the old "Solution layout" tree in [ARCHITECTURE.md](ARCHITECTURE.md) section 1.

How to use it: when you add a file, find the folder below whose **belongs** column describes it. If a **does not belong** entry names it, it goes where
that entry says. If no folder fits, the concept probably has no home yet: name the concept and give it a folder with an entry here, do not drop it in
a catch-all (`Helpers`, `Utils`, `Common`, `Extensions`; DESIGN_PRINCIPLES.md section 8, the rule for repeated code).

`MUD.Tests/ProjectLayoutTests.cs` checks that every path written in backticks in this file exists. A path you rename or delete breaks that test until
this file is updated. Paths written with `<angle brackets>` are patterns and are not checked.

## 1. Projects

The repository has 16 project folders. `MUD.sln` lists 15 of them: **`MUD.Data` is not listed in `MUD.sln`**; it is built because other projects reference it. (A stale-layout finding, left alone: listing it would change IDE behaviour and is outside this card.) `scripts/touch-audit/StandinCore/StandinCore.csproj` is a throwaway tool project and is not in the solution either (see 6.3).

| Project | What it is | References (from its `.csproj`) |
|---|---|---|
| `MUD.Contracts` | The wire contract: compiles `contracts/mud/*.proto` into C# (messages and gRPC client and server code, `GrpcServices=Both`), plus `BuildStamp`, `ContractVersion`, `RunningRecord`, `SourcePaths` | nothing (package Google.Protobuf) |
| `MUD.CoreApi` | The front-end-neutral in-process surface: `ICoreApi`, `IFrontEndSink`, `SessionId`, `OutputChannel`, `LoginResult`, `SessionEndReason` | nothing |
| `MUD.CoreApi.Client` | `GrpcCoreApi`: implements `ICoreApi` over the front-end gRPC socket, for a front end that runs in its own process | `MUD.CoreApi`, `MUD.Contracts` |
| `MUD.Data` | Generic MongoDB data access: `Entity`, `Repository<T>`, the authored and template bases, persistence worker, class-map manager, shared validation rules (`RoomRules`, `AreaRules`) | nothing (Mongo packages) |
| `MUD.Core` | The game: `World`, game loop, domain objects, commands, the admin API, behaviors, events, module supervision, generation, import, deployment status, sessions. Implements `ICoreApi` and serves the Admin, Session and ModuleHost gRPC services | `MUD.CoreApi`, `MUD.Contracts`, `MUD.Data` |
| `MUD.PlanarRealms` | Legacy world content: one C# room class (`Planes/AstralCentrum/Rooms/TowerOfAellioc_1.cs`). `World.LoadTypes` loads `MUD.PlanarRealms.dll` by name; the project is not referenced by `MUD.Main`; `scripts/deploy.sh` publishes it next to core | `MUD.Core` |
| `MUD.Telnet` | The telnet front end library: socket `Server`/`Client`, option negotiation, limits, login dialogue, markup to ANSI, `TelnetFrontEnd`, `TelnetSessionSink` | `MUD.CoreApi` |
| `MUD.Telnet.Host` | The telnet front end as its own executable: connects to core over gRPC (`GrpcCoreConnection`, `ReconnectingCoreApi`) and runs `MUD.Telnet` | `MUD.Telnet`, `MUD.CoreApi`, `MUD.CoreApi.Client`, `MUD.Contracts` |
| `MUD.Main` | The core executable and composition root: `Program.cs` builds `World`, hosts Kestrel on the Unix sockets (`ModuleHostRunner`), starts the module supervisor, carries `Content/` | `MUD.Contracts`, `MUD.Core`, `MUD.Data`, `MUD.CoreApi`, `MUD.Telnet` |
| `MUD.Web` | The website: Blazor Server (interactive server rendering) with Fluent UI. Talks to core only over the Admin and Session gRPC services; no database access | `MUD.Data` (validation rules only), `MUD.Contracts` |
| `MUD.Modules.Sdk` | What a module author builds against: `ModuleDefinition`, `ModuleBehavior`, `ModuleCommand`, `ModuleContext`, `ModuleRunner` (gRPC client to core), payload and event types | `MUD.Contracts` |
| `MUD.Modules.Hello` | Sample module, one behavior | `MUD.Modules.Sdk` |
| `MUD.Modules.Desert` | Module: desert storm (two behaviors, state) | `MUD.Modules.Sdk` |
| `MUD.Modules.Temple` | Module: temple lever and trap (two behaviors, state) | `MUD.Modules.Sdk` |
| `MUD.Modules.ThievesGuild` | Module: thieves guild, the hide command (one learned command, no state; MODULE_THIEVESGUILD.md) | `MUD.Modules.Sdk` |
| `MUD.Tests` | xunit tests for everything except the website | `MUD.Core`, `MUD.Data`, `MUD.CoreApi`, `MUD.PlanarRealms`, `MUD.Telnet`, `MUD.Main`, `MUD.Contracts`, `MUD.CoreApi.Client`, `MUD.Telnet.Host`, `MUD.Modules.Sdk`, `.Hello`, `.Desert`, `.Temple`, `.ThievesGuild` |
| `MUD.Web.Tests` | xunit tests for the website (components, presenters, services) | `MUD.Web`, `MUD.Core` |

### 1.1 Dependency graph (arrows are `ProjectReference`; checked against the `.csproj` files)

```
MUD.Contracts   MUD.CoreApi   MUD.Data              <- leaves, reference no project
      ^   ^          ^  ^         ^
      |   |          |  |         |
      |   |   MUD.CoreApi.Client (CoreApi, Contracts)
      |   |          |
      |   |   MUD.Telnet (CoreApi)  <---------- MUD.Telnet.Host (Telnet, CoreApi, CoreApi.Client, Contracts)
      |   |
MUD.Core (CoreApi, Contracts, Data) <---- MUD.PlanarRealms (Core)
      ^
MUD.Main (Contracts, Core, Data, CoreApi, Telnet)

MUD.Web (Data, Contracts)

MUD.Modules.Sdk (Contracts) <---- MUD.Modules.Hello | .Desert | .Temple | .ThievesGuild

MUD.Tests      -> every project above except MUD.Web
MUD.Web.Tests  -> MUD.Web, MUD.Core
```

Rules this graph encodes (the ones that are still true and are tested or checked in CI):

1. **Core and the telnet front end meet only in `MUD.CoreApi`.** `MUD.Core` has no reference to `MUD.Telnet`; `MUD.Telnet` references neither `MUD.Core` nor `MUD.Data`; `MUD.CoreApi.Client` references neither core, data nor telnet (`MUD.Tests/ProjectBoundaryTests.cs`; CI also greps core for the text `MUD.Telnet`).
2. **The website never touches Mongo.** `MUD.Web` references `MUD.Data` for validation rules only, never `MUD.Core`, and carries no Mongo package (`MUD.Web.Tests/NoDatabaseAccessTests.cs`). Core is the only process that talks to MongoDB.
3. **Modules see core only through the SDK and the wire.** A module project references `MUD.Modules.Sdk` and nothing else; `MUD.Core` and `MUD.Main` do not reference any module project. Modules are separate processes found by directory discovery and run with `--describe` (MODULES.md and MODULE_SDK.md; MODULES.md is partly superseded, see section 7).
4. **`MUD.Contracts` and `MUD.CoreApi` have no project references**, so everything may depend on them.
5. **`MUD.Main` is the composition root.** Wiring (building `World`, Kestrel, the supervisor) lives there and in `World`; domain logic does not.

Processes that ship (DEPLOYMENT.md): core = `MUD.Main` (+ `MUD.PlanarRealms.dll` and `MUD.Core.dll`), web = `MUD.Web`, telnet = `MUD.Telnet.Host`, one process per module.
`scripts/lib/source-tree.sh` and `MUD.Core/Deployment/RepoInspector.cs` hold the same rule for which top-level folders belong to which component; a new top-level project must be added to both.

## 2. MUD.Core

Files directly in `MUD.Core/`: `World.cs` (the composition of the game and the `ICoreApi` implementation), `GameLoop.cs`, `WorldSettings.cs`, `ShutdownCoordinator.cs`, `LoginThrottle.cs`, `EPlayerConnectionStatus.cs`. New top-level files are for things that are the whole world; anything about one concept goes in its folder.

| Folder | Belongs | Does NOT belong | Key types |
|---|---|---|---|
| `MUD.Core/Administration/` | The Admin gRPC service: `AdminService` (maps refusals to status codes only), `AdminApi.<Area>.cs` partial classes holding the rules and the calls for one area (`AdminApi.cs` keeps the constructor, the token check and the shared document readers; `.Session`, `.Rooms`, `.Players`, `.Audit`, `.Modules` and the update and deploy rpcs `.Update`, `.ModuleUpdate`, `.Deployment` sit beside it), admin sessions and token checks, the audit record | Rules about an entity itself (those live with the entity: `Areas/`, `ItemTemplates/`, ...); update or deploy logic itself (`Deployment/`; only its admin rpcs live here) | `AdminApi`, `AdminService`, `AdminSessions`, `AuditRecord` |
| `MUD.Core/Areas/` | The `Area` entity and what makes the default area and backfills it | Room, item or terrain content; import of an area file (`Import/`) | `Area`, `DefaultArea` |
| `MUD.Core/Behaviors/` | Behavior plumbing: `BehaviorRef` (the entry stored on an entity), hook names, who holds entries, the in-process registry. Subfolders hold the core behaviors by what they attach to | A behavior of a module (that is in the module project); component machinery (`Components/`); event dispatch (`Events/`) | `BehaviorRef`, `IBehaviorHolder`, `InProcessBehaviorRegistry` |
| `MUD.Core/Behaviors/Catalogue/` | Describing and validating behaviors: `BehaviorInfo`, the description parser, `BehaviorValidator` (BEHAVIOR_CATALOGUE.md) | A behavior's own code | `BehaviorInfo`, `BehaviorValidator` |
| `MUD.Core/GameObjects/UsableItem.cs` | The interface `IUsable` (uses, verb, what happens when the uses run out) | Command rules | `IUsable` |
| `MUD.Core/GameObjects/IHoldable.cs`, `IWearable.cs`, `IContainer.cs`, `ContainerAddResult.cs` | The item capabilities as interfaces, and the rules of adding to a container (specs/ITEM_KINDS.md) | Command rules | `IHoldable`, `IWearable`, `IContainer` |
| `MUD.Core/GameObjects/Weapon.cs`, `Shield.cs`, `Torch.cs`, `Armor.cs`, `Clothing.cs`, `Food.cs`, `Wand.cs`, `Pouch.cs`, `Knapsack.cs` | The item kinds (specs/ITEM_KINDS.md) | Command rules | the kind classes |
| `MUD.Core/Behaviors/Rooms/` | Core behaviors that attach to rooms | Item or living behaviors | `SecretExitBehavior` |
| `MUD.Core/Behaviors/Livings/` | Core behaviors that attach to players and NPCs, with their own data class | Anything attaching to an item or room | `BleedingBehavior`, `BleedingStatus` |
| `MUD.Core/Commands/` | The command machinery: `ICommand`, queue, execution, source, categories | One command's code (the subfolders) | `ICommand`, `CommandQueue`, `CommandExecution` |
| `MUD.Core/Commands/Living/` | Commands any living, player or NPC, can issue (wear, remove, wield, lower, get, drop, inventory, look, attack, yield, stop); the rules of the action live in the command | Commands that need a player (saving, passwords, chat, terminal) | `WearCommand`, `GetCommand` |
| `MUD.Core/Commands/Player/` | Commands only a player has (say, tell, chat, who, score, save, ...) | Creator or admin commands; commands an NPC can issue | `SayCommand`, `SaveCommand` |
| `MUD.Core/Commands/Creator/` | Commands for creators (build, edit, import, export, generate, modules, ...) | Player commands; rules the web page also needs (those go to `Administration/` or the entity's folder, so the command and the rpc share one implementation) | `BuildCommand`, `ImportCommand`, `GenMapCommand` |
| `MUD.Core/Commands/Admin/` | Commands for admins only (promote, shutdown) | Creator commands | `PromoteCommand`, `ShutdownCommand` |
| `MUD.Core/Components/` | Component machinery only (the owner is reconsidering whether components stay): registry, names, kinds, `Roles`, `Search` | Behaviors (`Behaviors/`); per-entity data classes | `ComponentRegistry`, `Roles` |
| `MUD.Core/Deployment/` | Everything core knows about updates and deploys: status service, update manager and runner, module update driver, repository inspection, countdown announcer | The scripts themselves (`scripts/`); admin rpcs (the `AdminApi.Deployment/Update/ModuleUpdate` partials are in `Administration/`) | `UpdateManager`, `DeploymentStatusService`, `RepoInspector`, `IUpdateRunner` |
| `MUD.Core/Events/` | The event model: `GameEvent`, `EventDispatcher`, before chains and verdicts, change events, snapshots, limits, the heartbeat index | Handlers of a particular behavior | `EventDispatcher`, `GameEvent`, `IEventHandler`, `BeforeChain` |
| `MUD.Core/Formatting/` | Text formatting options and the string extension methods they need | Anything unrelated to formatting output text (do not grow this into a catch-all) | `EFormatOption`, `StringExtensions` |
| `MUD.Core/GameObjects/` | The runtime world objects and their types | Authored template entities (`ItemTemplates/`, `NpcTemplates/`); storage (`Repositories/`) | `GameObject`, `Room`, `Living`, `Player`, `NPC`, `Exit`, `Feature` |
| `MUD.Core/Generation/` | Map generation: reading seed maps, `MapGenerator`, `GenerationService`, map sources, the seed-map entity and its seeder | Terrain types themselves (`Generation/Terrains/`); importing a finished area (`Import/`) | `MapGenerator`, `GenerationService`, `SeedMap` |
| `MUD.Core/Generation/Terrains/` | The terrain library: `TerrainType`, registry, library entities and their repositories, validation, seed from YAML | Map-level logic | `TerrainType`, `TerrainRegistry`, `LibrarySeed` |
| `MUD.Core/Generation/Library/` | The embedded seed data `terrain-library.yaml` (an `EmbeddedResource` in `MUD.Core/MUD.Core.csproj`) | Code | `terrain-library.yaml` |
| `MUD.Core/Import/` | Area YAML files: parse, import, export, definitions (ROOM_FILES.md) | Generating rooms; the room entity | `AreaImporter`, `AreaExporter`, `AreaParser`, `AreaDefinition` |
| `MUD.Core/ItemTemplates/` | The item template entity, its rules and reference checks (ITEM_TEMPLATES.md) | Item instances (`GameObjects/`) | `ItemTemplate`, `ItemTemplateRules` |
| `MUD.Core/NpcTemplates/` | The NPC template entity and rules (NPC_TEMPLATES.md) | NPC instances (`GameObjects/`) | `NpcTemplate`, `NpcTemplateRules` |
| `MUD.Core/Modules/` | Core's side of the module system: scanning and describing modules, supervisor, process launch, tokens and grants, dispatch of events and calls over gRPC, hand-over planning, module state store | The module SDK and module behaviors (`MUD.Modules.*`) | `ModuleSupervisor`, `ModuleDispatcher`, `ModuleScanner`, `ModuleRegistry` |
| `MUD.Core/Repositories/` | One class per stored entity, one file each (`<Entity>Repository.cs`), plus the in-core account helpers for players | Entities (their folders); Mongo plumbing (that is `MUD.Data`) | `RoomRepository`, `PlayerRepository`, `AreaRepository` |
| `MUD.Core/Repositories/Interfaces/` | One `I<Entity>Repository` per repository; tests fake these | Implementations | `IRoomRepository`, `IAreaRepository` |
| `MUD.Core/Usage/` | The Claude plan usage history: `UsageSample` (one log line), `UsageReport` (a range as the page needs it: buckets, min, max, current, age), `IUsageLog` and `FileUsageLog` (reads the log file the usage cron job appends to; the `AdminApi.Usage.cs` partial lives in `Administration/`) | Calling Claude or holding its login (core only reads the file) | `FileUsageLog`, `UsageReport`, `UsageSample` |
| `MUD.Core/Startup/` | The world's named start-up steps in the order they run (`WorldStartup`, `StartupStep`) | Steps the admin host runs; anything that runs after the game loop starts | `WorldStartup`, `StartupStep` |
| `MUD.Core/Sessions/` | Front-end sessions: the Session gRPC service, registries of front ends and sessions, connections, the prompt channel | Anything telnet specific (`MUD.Telnet`) | `SessionService`, `SessionRegistry`, `FrontEndRegistry` |

## 3. MUD.Data

`MUD.Data` has no subfolders; every file is at the top. It knows nothing about game concepts, only about stored entities in general. A class that names a game concept (a room, a player) belongs in `MUD.Core`, with two exceptions that exist on purpose: `RoomRules`, `AreaRules` and `PlayerFields` are validation rules the website shares with core.

| File group | Belongs | Does NOT belong | Key types |
|---|---|---|---|
| Entity bases: `Entity.cs`, `AuthoredEntity.cs`, `TemplateEntity.cs` | The base classes a stored thing derives from: `Entity` (runtime), `AuthoredEntity` (authored definition), `TemplateEntity` (authored template library) | Concrete entities | `Entity`, `AuthoredEntity`, `TemplateEntity` |
| Repository bases: `Repository.cs`, `AuthoredRepository.cs`, `TemplateRepository.cs`, `IRepository.cs`, `IAuthoredRepository.cs`, `ITemplateRepository.cs` | Generic Mongo repositories and their interfaces | A repository for one entity (`MUD.Core/Repositories/`) | `Repository<T>`, `AuthoredRepository<T>` |
| `Persistence.cs`, `IClock.cs`, `Database.cs`, `MongoDBClassMapManager.cs`, `DuplicateKeyException.cs` | Write-behind persistence worker and spool, clock, database handle, BSON class maps | Game logic | `PersistenceWorker`, `MongoDBClassMapManager` |
| `RoomRules.cs`, `AreaRules.cs`, `PlayerFields.cs` | Validation limits and rules both core and the website must apply the same way | Rules only core needs | `RoomRules`, `AreaRules` |

## 4. MUD.Web

Blazor Server with Fluent UI (WEB_BLAZOR.md, WEB.md). The website reaches core only through the `I<Area>Client` interfaces over the Admin and Session gRPC services (ADMIN_API.md). Top level files: `MUD.Web/Program.cs` (service registration, auth, routes, the circuit setup) and `MUD.Web/MUD.Web.csproj`.

| Folder | Belongs | Does NOT belong | Key types |
|---|---|---|---|
| `MUD.Web/Components/` | The Blazor root: `App.razor`, `Routes.razor`, `_Imports.razor` | Pages and shared parts (the subfolders) | `App.razor`, `Routes.razor` |
| `MUD.Web/Components/Layout/` | The shell: main layout, the pull-out navigation (`NavMenu` decides links and sections, free of the renderer) | A page | `MainLayout.razor`, `NavShell.razor`, `NavMenu` |
| `MUD.Web/Components/Pages/` | One routed page per `<Page>.razor` with a `<Page>Presenter.cs` beside it that holds the page's logic and is tested without rendering; drafts and section models for the page | Parts used by several pages (`Shared/`); calls to core (`Services/`) | `Character.razor`, `CharacterPresenter`, `RoomEditPresenter` |
| `MUD.Web/Components/Shared/` | Components and small view types used by more than one page: confirm dialog, pinned save bar, room map, live filter, behavior editor | A routed page | `PinnedSave.razor`, `ConfirmDialog.razor`, `BehaviorEditor.razor` |
| `MUD.Web/Services/` | Everything that is not a component: one `I<Area>Client` and its `Grpc<Area>Client` per admin area (all derive from `GrpcCoreClient`), authentication and circuit handling, login throttle, route constants, notices, endpoints | A Mongo or `MUD.Core` reference (forbidden, rule 2); markup | `ISessionClient`, `IAreaClient`, `GrpcCoreClient`, `WebRoutes` |
| `MUD.Web/wwwroot/css/` | Static style: `mobile.css` (palette variables, mobile-first rules) | Component-specific style that belongs in a component | `mobile.css` |
| `MUD.Web/wwwroot/js/` | The small scripts (`app.js`, `roommap.js`) | Logic that can live in a presenter | `app.js` |
| `MUD.Web/wwwroot/img/` | Images (the sliced artwork as WebP, a few SVGs) | Anything else | `section-bar-caps.webp` |
| `MUD.Web/art/` | The owner's UI sheet (`ui-slices/`) and `slice-ui.py`, the recipe that cuts it into `wwwroot/img` | Anything the site serves | `slice-ui.py` |

UI rules for any page: see the owner's rules in WEB_BLAZOR.md (Website UI guidelines).

## 5. Modules and the SDK

### 5.1 MUD.Modules.Sdk

No subfolders. Belongs: the types a module author uses (`ModuleDefinition`, `ModuleBehavior` with one subclass per behavior type, `BehaviorMetadata`, `ModuleContext`, `ModuleEvents`, `Payloads`) and `ModuleRunner`, the module's process entry (connects to core over gRPC, serves `--describe`). Does NOT belong: anything a particular module needs, or anything from `MUD.Core`. A new SDK type must be useful to every module; if only one module uses it, it lives in that module. Key types: `ModuleDefinition`, `ModuleBehavior`, `ModuleRunner` (MODULE_SDK.md).

### 5.2 MUD.Modules.\<Name\> (Hello, Desert, Temple, ThievesGuild)

| Path | Belongs | Does NOT belong | Key types |
|---|---|---|---|
| `MUD.Modules.Desert/Program.cs` (and the same file in the others) | One call: `ModuleRunner.RunProcessAsync(<Name>Module.Define(), args)` (`--describe` prints the description and exits) | Logic | `Program` |
| `MUD.Modules.Desert/DesertModule.cs` | Wiring: module name, capabilities, registering the behaviors, the module's own start and timers | A behavior's handler or metadata | `DesertModule` |
| `MUD.Modules.Desert/DesertSettings.cs` | Settings, only if the module has any | | `DesertSettings` |
| `MUD.Modules.Desert/Behaviors/` | One file per behavior type: `<Type>Behavior.cs` holds the class, its metadata and its handler | Shared state types (`State/`); wiring | `DesertStormRoomBehavior` |
| `MUD.Modules.Desert/State/` | State types shared by several behaviors of the module, only when more than one behavior needs it | State used by one behavior (keep it in that behavior's file) | `DesertState`, `Storm` |

Hello has `HelloModule.cs`, `Behaviors/HelloGreeterBehavior.cs` and no state or settings. Temple has `TempleModule.cs`, `Behaviors/` (`TempleLeverBehavior`, `TempleTrapBehavior`) and `State/TempleState.cs`. Where a module's behaviors get subfolders (by what they attach to, as in `MUD.Core/Behaviors/`) is the rule in ARCHITECTURE_V2.md 5.4b: not before about five behaviors. Module details: MODULE_SDK.md, MODULE_DESERT.md, MODULE_TEMPLE.md.

## 6. Content, scripts, contracts, tests

### 6.1 MUD.Main/Content

Sample content the host copies to its output (`None Include="Content\**\*.yaml"`, copy if newer). Belongs: area YAML files (`default.yaml`, `desert.yaml`, `temple.yaml`) and seed ASCII maps in `MUD.Main/Content/maps/` (`sample_city.map.yaml`, `sample_land.map.yaml`). Does NOT belong: code, secrets, or the terrain library seed (that is embedded in core: `MUD.Core/Generation/Library/terrain-library.yaml`). Format: ROOM_FILES.md, TERRAIN_GENERATORS.md.

### 6.2 contracts/

`contracts/mud/` holds the three service definitions plus shared messages, compiled by `MUD.Contracts` (`Protobuf Include=..\contracts\mud\*.proto`): `admin.proto` (Admin service: the website's rpcs; ADMIN_API.md), `frontend.proto` (Session service: front ends talk to core; SESSION_API.md), `module.proto` (ModuleHost service: modules talk to core; CORE_API.md, MODULE_SDK.md), and `common.proto` (messages shared by the three). Belongs: `.proto` only. A change to a message must stay compatible with running processes (`ContractVersion`).

### 6.3 scripts/

| Path | What it is |
|---|---|
| `scripts/deploy.sh` | Builds a release and switches `current`; the only thing that deploys (DEPLOYMENT.md). Cards never run it |
| `scripts/update-run.sh` | Run by the update machinery in core (`SystemUpdateRunner`) to update a component |
| `scripts/seed-admin.sh` | Seeds an admin character in the local Mongo |
| `scripts/telnet_session.py`, `scripts/phase5-builder.txt`, `scripts/phase5-player.txt` | Scripted telnet play-through used for the phase 5 acceptance run (ACCEPTANCE_PHASE5.md) |
| `scripts/lib/` | Sourced or called by `deploy.sh`: `ops.sh` (operations record), `source-tree.sh` (component source tree sha; kept in step with `RepoInspector.cs`), `manifest.py` (release manifest) |
| `scripts/tests/` | Shell tests of the scripts (`deploy-components-test.sh`, `update-component-test.sh`, `update-module-test.sh`, `update-scripts-test.sh`). Run by hand; CI runs only `dotnet build` and `dotnet test` |
| `scripts/e2e/` | End-to-end run of website circuits against a real core and a throwaway Mongo (WEB_BLAZOR.md Appendix F). Not run by CI |
| `scripts/touch-audit/` | Touch-target audit of the site against the stand-in core in `scripts/touch-audit/StandinCore/` (a tool project, not in `MUD.sln`). Not run by CI |

A script does not belong in the repository root. The root holds `MUD.sln`, the project folders, the three `planar-realms*.service` units, `README.md`, `build.ps1`, `appveyor.yml`, and `docs/` (screenshots only: `docs/screenshots/`).

### 6.4 specs/

One markdown file per subject, named in capitals with underscores (`ROOM_FILES.md`). Module specs are `MODULE_<NAME>.md`; the V2 redesign is `ARCHITECTURE_V2.md` with `CORE_API.md`, `MODULES.md`, `V2_PHASES.md`, `OPEN_QUESTIONS_V2.md` and `V2_SPIKE_RESULTS.md`. `specs/README.md` is the index; a new spec is added there. Documents are living: change them when the behaviour changes. The decision record is `OPEN_QUESTIONS_V2.md` (D1..D74, the rows govern where a document disagrees).

Superseded or partly superseded, each carries a banner at its top: `MODULES.md` (superseded in part by D50-D74), `ROOM_FILES.md` (in part by D39), `WEB_EDITING.md` (in part by D30), `V2_PHASES.md` (a proposed plan), `LIVING_STATS.md` (describes intent; not implemented). `WEB.md` describes the site as it was before the Blazor cutover in places; `WEB_BLAZOR.md` is the current description of the site.

### 6.5 Tests

| Project and folder | What goes here | Mirrors |
|---|---|---|
| `MUD.Tests/` (top level) | One `<Subject>Tests.cs` per subject, named for the class or feature it tests (`EventDispatcherTests.cs`, `SessionServiceTests.cs`). Shared fakes: `InMemoryRepositories.cs`, `FakeAuthoredRepositories.cs`, `ModuleTestHarness.cs`, `ClientSink.cs` | The folder of the code under test is not mirrored at the top level; the name of the subject says where it lives |
| `MUD.Tests/Behaviors/` (+ `Items/`, `Rooms/`) | Tests of behaviors and of the catalogue | `MUD.Core/Behaviors/` and its subfolders |
| `MUD.Tests/Modules/` | Tests of the three module projects and the `--describe` golden test | `MUD.Modules.*` |
| `MUD.Tests/Golden/` | Pinned `--describe` outputs, `describe-<module>.json` | the three modules |
| `MUD.Web.Tests/Components/{Layout,Pages,Shared}/` | Page and component tests | `MUD.Web/Components/{Layout,Pages,Shared}/` |
| `MUD.Web.Tests/Support/` | One `Fake<Area>Client` per `I<Area>Client`, and `FakeCore`, which groups them | `MUD.Web/Services/` |
| `MUD.Web.Tests/` (top level) | Tests of services and site-wide rules (`NoDatabaseAccessTests`, `ProxyHeadersTests`, `UiGuidelinesTests`) | `MUD.Web/Services/` and `Program.cs` |

Tests use in-memory repositories and fakes; no Mongo is needed to run `dotnet test MUD.sln`.

## 7. Adding a new ...

**A behavior in core.** One file `<Type>Behavior.cs` in `MUD.Core/Behaviors/<Items|Rooms|Livings>/` (the kind of thing it attaches to; a data class goes in the same file or beside it, like `BleedingStatus`). It implements `IEventHandler`/`IBeforeHandler` and is registered with its `Info()` in the default registration list in `MUD.Core/Behaviors/InProcessBehaviorRegistry.cs`. Add its test under `MUD.Tests/Behaviors/`. Moving a behavior between folders never changes stored data (`BehaviorRef` has no type discriminator). Details: ARCHITECTURE_V2.md 5.4b.

**A behavior in a module.** One file `Behaviors/<Type>Behavior.cs` in the module project: a `ModuleBehavior` subclass (constructor says `: base()`), its metadata and its handler. Register it in `<Name>Module.cs`. Add a test in `MUD.Tests/Modules/` and refresh the golden `MUD.Tests/Golden/describe-<module>.json`. Details: MODULE_SDK.md.

**A new entity and its repository.** Entity class in the folder of its concept (`MUD.Core/<Concept>/<Entity>.cs`, deriving from `AuthoredEntity` or `TemplateEntity` if it is authored, else `Entity`); `I<Entity>Repository` in `MUD.Core/Repositories/Interfaces/`; `<Entity>Repository` in `MUD.Core/Repositories/`; an in-memory fake in `MUD.Tests/InMemoryRepositories.cs` or `FakeAuthoredRepositories.cs`; a shape test (`AuthoredEntityShapeTests.cs`). Ids are strings (DESIGN_PRINCIPLES.md).

**An admin rpc.** Five touch points (ADMIN_API.md, "The touch points for a new rpc"): `contracts/mud/admin.proto`; the `AdminApi.<Area>.cs` partial in `MUD.Core/Administration/`; `MUD.Core/Administration/AdminService.cs`; the `AdminApi` constructor and `World.CreateAdminApi`; and the web side: the method on the area's `I<Area>Client` and `Grpc<Area>Client` in `MUD.Web/Services/` (a new area also needs its registration in `MUD.Web/Program.cs` and a `Fake<Area>Client` in `MUD.Web.Tests/Support/`), plus the page that calls it.

**A web page.** In `MUD.Web/Components/Pages/`: `<Page>.razor` and `<Page>Presenter.cs`; a route constant in `MUD.Web/Services/WebRoutes.cs` used by `@page`; a menu entry in `MUD.Web/Components/Layout/NavMenu.cs` in the right section (and its authorisation policy); the calls it needs through an `I<Area>Client` (see the admin rpc entry); tests in `MUD.Web.Tests/Components/Pages/` and, if it adds a link, `WorldAndAreasMenuTests.cs`. Follow the Website UI guidelines in WEB_BLAZOR.md.

**A module.** A new project `MUD.Modules.<Name>` referencing only `MUD.Modules.Sdk`, with the files of 5.2 (copy `MUD.Modules.Hello`); add it to `MUD.sln` (`dotnet sln add`) and to the `MUD.Tests` references and `MUD.Tests/Modules/`; add a `MODULE_<NAME>.md` spec and an index row in `specs/README.md`; the deploy tooling picks `MUD.Modules.*` folders up by name (`scripts/lib/source-tree.sh`), so no script change is needed for a module.
