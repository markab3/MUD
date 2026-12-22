# Admin service (phase 6, card P6-1)

The Admin service is the web front end's whole view of the game. It is served by core on `frontends.sock` only (D22, D66); a call to it on
`modules.sock` is answered 404 by the host. Contract: `contracts/mud/admin.proto`. Logic: `MUD.Core/Administration/AdminApi.cs` (constructor, token check) and the `AdminApi.<Area>.cs` partials beside it; the gRPC layer
is `AdminService.cs` and only maps refusals to status codes. Core is the only process that talks to MongoDB (the Admin service reads and
writes it from core), and everything that changes live game objects runs on the single game thread.

This card built the service. Cards P6-2 to P6-4 moved every `MUD.Web` page onto it, and card P6-5 removed the poll, `Rev` and the web's Mongo
reference, so the web no longer reads or writes the database itself.

## Session tokens (D31)

- `WebAuthenticate(name, password, remote_key)` checks the password, the retirement flag and the login throttle, and returns an opaque token.
  The result is `AUTH_OK`, `AUTH_BAD_CREDENTIALS`, `AUTH_RETIRED` (right password, the character cannot be played), `AUTH_THROTTLED` or
  `AUTH_TRY_AGAIN_LATER`. The token is empty unless `AUTH_OK`.
- The throttle is the one telnet uses (D43), keyed by the `remote_key` the web passes in (the browser's address). A right password, even for a
  retired character, clears the count; anything else counts as a failure.
- The token is 256 random bits as URL-safe text. The table is in memory in core and is lost on a restart: every web user signs in again.
- Every call except `WebAuthenticate` and `Logout` carries the token. Core reads the player's CURRENT role on every call, never a role cached
  in the session, so a promotion or demotion applies to the next call with the same token. A session whose player is retired or gone is ended.
- Retiring a player through the service revokes all of that player's sessions at once, as does lowering their role.
- `Logout` always succeeds, also for a token that is already gone.

## Status codes

| Situation | gRPC status |
|---|---|
| Token empty, unknown, revoked, or its player is retired or gone | `Unauthenticated` |
| Token good, current role too low for the call | `PermissionDenied` |
| The game thread did not run the call (stopping, queue full, took too long) | `Unavailable` |
| A rule refused an edit (invalid field, editing an admin, default room) | status OK, reason in the reply's `result` |

Messages are fixed sentences. No token, password or stored value is put in a status or a log line.

## Calls and roles

| Call | Role |
|---|---|
| `WebAuthenticate`, `Logout` | none |
| `GetSession`, `GetOwnPlayer`, `ChangePassword` | any signed-in player |
| `ExportArea`, `ListRooms`, `GetRoom`, `CreateRoom`, `UpdateRoom`, `DeleteRoom`, `MoveRoom`, `ListModules`, `GetModuleLog`, `ListBehaviors`, `ListCommands`, `ListAreas`, `GetArea`, `CreateArea`, `UpdateArea`, `DeleteArea`, `ListItemTemplates`, `GetItemTemplate`, `CreateItemTemplate`, `UpdateItemTemplate`, `DeleteItemTemplate`, `ListItemTemplateReferences`, `ListNpcTemplates`, `GetNpcTemplate`, `CreateNpcTemplate`, `UpdateNpcTemplate`, `DeleteNpcTemplate` | creator or admin |
| `ListPlayers`, `GetPlayer`, `UpdatePlayer`, `ListAudit`, `StartModule`, `StopModule`, `RestartModule`, `StartModuleHandOver`, `GetUpdateStatus`, `StartUpdate`, `AbortUpdate`, `SetUpdateBranch` | admin only |

## The web's view of the Admin service: one interface per area

The web does not have one client for the whole service. `MUD.Web/Services` has one small interface per area, each with one gRPC-backed class
(`Grpc<Area>Client`, deriving from `GrpcCoreClient`, which owns the call deadline and the mapping of a failed call to `CoreRefusedException` /
`CoreUnavailableException`) and, in `MUD.Web.Tests/Support`, one fake (`Fake<Area>Client`). A page, presenter or service injects only the interfaces it
uses. All the classes share one `Admin.AdminClient` (one channel); `Program.cs` registers each interface.

| Interface (file) | Rpcs |
|---|---|
| `ISessionClient` (`SessionClient.cs`) | `WebAuthenticate`, `Logout`, `GetSession`, `ChangePassword`, `GetOwnPlayer` |
| `IRoomClient` (`RoomClient.cs`) | `ListRooms`, `GetRoom`, `CreateRoom`, `UpdateRoom`, `DeleteRoom`, `MoveRoom`, `ExportArea` |
| `IPlayerClient` (`PlayerClient.cs`) | `ListPlayers`, `GetPlayer`, `UpdatePlayer` |
| `IAreaClient` (`AreaClient.cs`) | `ListAreas`, `GetArea`, `CreateArea`, `UpdateArea`, `DeleteArea` |
| `IItemTemplateClient` (`ItemTemplateClient.cs`) | the item template calls and `ListItemTemplateReferences` |
| `INpcTemplateClient` (`NpcTemplateClient.cs`) | the NPC template calls |
| `ITerrainLibraryClient` (`TerrainLibraryClient.cs`) | terrain types, fragments, feature templates, neighbor phrases, `ListTerrainColors` |
| `ISeedMapClient` (`SeedMapClient.cs`) | the seed map calls, `ValidateSeedMap`, `RegenerateMap` |
| `IWoundTypeClient` (`WoundTypeClient.cs`) | the wound type calls |
| `IBehaviorClient` (`BehaviorClient.cs`) | `ListBehaviors` |
| `ICommandClient` (`CommandClient.cs`) | `ListCommands` |
| `IGenerationClient` (`GenerationClient.cs`) | `RegenerateRooms`, `UpdateRooms` |
| `IModuleClient` (`ModuleClient.cs`) | `ListModules`, `GetModuleLog`, `StartModule`, `StopModule`, `RestartModule`, `StartModuleUpdate`, `StartModulesUpdateAll` |
| `IDeploymentClient` (`DeploymentClient.cs`) | `GetDeploymentStatus`, `GetUpdateStatus`, `StartUpdate`, `AbortUpdate`, `SetUpdateBranch` |

There is no interface for audit: the website has no audit page and the web client has never called an audit rpc; the audit rows are written by core
(`ListAudit` is in the table above only because the service has it). The first web page that reads it adds an `IAuditClient` by the rule below.
There is no composed interface and no `IAdminClient`: nothing needs the whole service. The login flow takes `ISessionClient`; the circuit's token
handling (`SessionAuthenticationStateProvider`, `SessionRevalidator`, the authentication handler, the logout endpoint) takes `ISessionClient`.

**The touch points for a new rpc.** `admin.proto`, `AdminApi.*.cs`, `AdminService.cs`, the `AdminApi` constructor / `World.CreateAdminApi`, and the web side:
the method on the interface of its area (or a new `I<Area>Client` with its `Grpc<Area>Client`, its registration in `Program.cs` and its `Fake<Area>Client`
in `MUD.Web.Tests/Support`, when it opens a new area), plus the page that calls it. A fake implements exactly the one interface; a page test that
renders a page over several interfaces builds a `FakeCore` (`Support/FakeCore.cs`), which only groups one fake per interface and registers them.
In the area sections below, "the web client" means the interface named there.

Not in this card: `GetRoomMap` (the map is laid out by the web from `ListRooms`, as `RoomMapLayout` does today), `GetStats` and `Flush` (sketched in
CORE_API 7.2, not needed by any page). Each is a later addition if a page turns out to need it.

## GetOwnPlayer (website player page)

`GetOwnPlayer(TokenRequest) returns (OwnPlayerReply)`: read-only, any signed-in role. The player is the one behind the token; the request has no name, so a caller cannot ask for anyone else (`GetPlayer` is admin only). The reply: `name`, `role` (current), `short_description`, `long_description`, `race`, `gender`, `class`, `location` (current room key). It never carries a password, token, inventory or the retired flag. Token failures are `Unauthenticated` as for every call. Logic: `AdminApi.GetOwnPlayer`; tests in `AdminApiTests`.

## Rules (carried over from `specs/WEB_EDITING.md` section 15)

- Room validation is `MUD.Data/RoomRules.cs`, the same rules the importer applies. Player fields use `RoomRules` for the descriptions; race,
  gender and class are free text, 32 characters, no control characters. `guild` (`UpdatePlayerRequest.guild`, `PlayerDetail.guild`, field 10, additive) follows
  `GuildName`: trimmed, at most 40 characters, letters digits spaces and hyphens, empty clears it; a bad value is `INVALID` with a field error named `Guild`;
  the audit row is field `guild`, old -> new (null when none).
  `known_commands` (`UpdatePlayerRequest.known_commands`, `PlayerDetail.known_commands`, field 11, additive) is always the whole list: each word is trimmed
  and lower-cased, blanks and repeats are dropped, the order is kept, and an empty list clears it. Every word must be a command of the category Learned
  (`World.AllCommands`); otherwise the call is `INVALID` with one field error named `KnownCommands` per word (`There is no learned command called <word>.`)
  and nothing is saved. The audit row is field `KnownCommands`, old -> new as arrays. The live player follows the saved list at once.
  `skills` (`PlayerDetail.skills`: repeated `PlayerSkill { key, level }`, field 12; `UpdatePlayerRequest.skills`: repeated `SkillSetting { key, level }`, field 12; both
  additive) carries presence. The record lists only the skills the player HAS (stored, level 0 included), in `Skill.All` order; a never-given skill is not
  listed. The request is the whole list of skills the player will have, the level as typed text (so core judges it). Refused as `INVALID` with a field error
  named `Skills`, nothing saved: an unknown key (`Skill.Refusal`: `There is no skill called 'x'. The skills are: ...`), a level that is not a whole number
  0 or more (`The level of <Skill> must be a whole number, 0 or more.`), a level above 2147483647 (`The level of <Skill> cannot be more than 2147483647.`).
  A skill in the list the player does not have is ADDED, even at 0 (audit row field `skills.<key>`, old null, new `added, level N`); a skill whose level
  differs is changed (same field, old and new level as numbers); an equal one is neither written nor audited. A skills-only change is `OK`, not `NO_CHANGE`.
  A skill left out of the list is left as stored: removal does not exist. The `skills` document is written whole (field-level `$set`, the shape
  `Living.StoredSkills` writes), then the live player's `Skills.Set` follows, so a later `Player.Save` keeps the edit. Same role rule as the other player fields.
- Only an admin may edit players, and an admin may edit any player, admins and themselves included. Only an admin sets roles or retires, nobody grants above their own role, and the last
  admin cannot be demoted.
- Exits to a room that does not exist need `confirm_dangling`.
- The default room (`StartRoomKey`) can never be deleted. A deleted room's contents go to a random usable neighbour, else the default room; if
  neither exists the delete is refused before anything changes. Exits that led to the deleted room are removed from the other rooms.
- Last write wins (D30): there is no revision number, no conflict result (this holds for room Features too). Two edits in a row both apply; the audit keeps the history.
- Audit is per changed field and audit first: rows are written with `Applied` false, the edit is applied, and the rows are then marked applied or
  rejected. If the rows cannot be written the edit is refused (`ADMIN_RESULT_AUDIT_FAILED`). Only web and creator edits are audited (D34).
- Passwords are plaintext by earlier owner decision. They are never logged, audited, listed or returned; player reads use an inclusion projection
  that does not name the password.

## Room features

`detail` is retired (one look text per feature, `long`). `RoomFeature.detail` (field 4) and `FeatureTemplateRecord.detail` (field 8) are
`reserved` by number and by name in `admin.proto`, never reused (the additive rule). A client that still sends them is ignored by the wire
format, so nothing breaks; core compares and audits on `long` only. (The one-off merge of stored `detail` into `long` was removed after completion on 2026-11-29.)

Owner decision (supersedes `specs/WEB_EDITING.md` Q3): a creator can add, edit, remove and reorder a room's Features. Rules are
`specs/ROOM_FILES.md` section 4.4 and are enforced by `MUD.Data/RoomRules.cs` (`CheckFeature*`, `DuplicateFeatureShorts`) through
`AdminFeatureValidator`, the importer's rules.

- Contract (`contracts/mud/admin.proto`): `RoomFeature { short, long, room_line, detail, handles, adjectives, plurals }`. `RoomDetail.features`
  carries the room's Features in stored order (`GetRoom`, `ListRooms` and every reply). `RoomEditRequest.features` is the FULL replacement list.
- **`features_present` flag.** A caller that predates the field sends nothing, which proto3 cannot tell from an empty list. So the list is applied
  only when `RoomEditRequest.features_present` is true; false leaves every Feature exactly as it is (and writes no `Features` audit row). True
  with an empty list removes all Features. The web always sets it true.
- Identity is `short`, case-insensitive. Order of the list is the stored order, so reordering is sending the list in the new order. `CreateRoom`
  ignores the fields (a new room has no Features).
- Validation (field names in `FieldError`: `Features[i].Short|Long|RoomLine|Handles|Adjectives|Plurals`, `Features`): text is normalised per
  ROOM_FILES.md section 11 (trailing whitespace trimmed, LF); short required, one line, 100 characters; long required, 4000 (it is the one look text a player sees); room_line
  optional, 4000, empty stored as null; two Features with the same short (any case) are refused. The importer has no handle requirement and no
  pattern for handles, adjectives and plurals, so neither does the web: a Feature may have no handles, and each word only has to be non-empty, at most
  64 characters and free of control characters. Guards the importer lacks: at most 64 Features per room and 32 words per list.
- Audit: one `Features` row per edit (entity `room`), old and new value both the whole list as an array of `{Short, Long, RoomLine,
  Handles, Adjectives, Plurals}`. Audit first, then persist, then the live room, as for other room fields. An identical list is `NO_CHANGE`.
- Revision check: there is none (D30, last write wins), so features follow the same rule and there is no Rev conflict result. The audit row
  holds the previous list.
- Behavior and component config: a Feature can carry `components` (for example a module's storm Feature) that the web cannot represent. A requested
  Feature that matches a stored one by short keeps that Feature object and stored document: only short, long, room_line, handles,
  adjectives and plurals are overwritten, so its id, components and any other field survive. A Feature absent from the list is removed with
  everything on it; a new short creates a new Feature with id `<room key>#<short lowercased>`, as the importer does. The audit shows only the
  web-representable fields.
- Never touched: `Items`, occupants. The live change is applied with the other room fields on the game thread; occupants get the usual
  "Something feels different..." message.

## Room behaviors and search entries (read-only)

`RoomDetail` carries two read-only lists so the website's room page can show what is attached to a room. Logic: `AdminApi.RoomFrom` (live room and stored document).

- `behaviors = 11`: `RoomBehavior { hook, module, type, priority, config_json }`, one per `BehaviorRef` in the room's stored order. `config_json` is the entry's config as compact JSON text (no whitespace; string escaping is the .NET default, so `"` and non-ASCII appear as `\uXXXX`); `"{}"` when the config is empty or cannot be converted, never empty or null. `schemaVersion` is not exposed.
- `searches = 12`: `RoomSearchEntry { id, target, refresh_ms, reward_short, discovery }`, one per entry of the room's core `search` component in stored order (the sample hall's table search is a component, not a behavior entry). The reward item is exposed only as its short description (empty when there is no reward). `discovery = 5` (additive, `RoomSearchDiscovery { id, found, again }`) is the entry's per-player discovery (flag id and the two messages); it is unset when the entry has none, and a message that was not authored is an empty string (core then uses its default text). An entry may have a reward, a discovery or both. A client that does not know field 5 ignores it; a core that does not send it leaves it unset. The cooldown `nextRewardAt` is runtime state and not exposed.
- Filled by `GetRoom` and `ListRooms`, from the live room when it is loaded and from the stored document otherwise. Authorisation is unchanged (creator or admin).
- **UpdateRoom and search entries.** `RoomEditRequest` has no searches field, so a client cannot send them; search entries survive any edit and no audit row mentions them. **Behaviors are written only when the caller sets `behaviors_set`** (editor card, below). A caller that sends neither field keeps the stored behaviors untouched (tests `UpdateRoomKeepsDiscoverySearchEntries`, `RoomWithBehaviorsSetFalseKeepsTheStoredBehaviorsEvenWhenSomeAreSent`). Replies to updates carry the lists as they are after the call.

### Editing behaviors (card t_970c5e48, `specs/BEHAVIOR_CATALOGUE.md` "The editor")

- **`RoomEditRequest.behaviors_set = 13`, `behaviors = 14`** (additive; `RoomBehavior` shape). `behaviors_set=true` replaces the room's whole list with the sent one (true with none removes every entry); false leaves the stored list alone. **`ItemTemplateRecord.behaviors`** (already on the wire) is checked the same way. **`RoomEditReply.warnings = 5`** and **`ItemTemplateEditReply.warnings = 5`**: fixed sentences for things that do not stop the save.
- **Checks (`BehaviorValidator`, `MUD.Core/Behaviors`, one place for both entities).** Each entry is first parsed as before (hook known, names, JSON object, 4096 bytes; at most 64 entries on a room, 20 on an item template). Then: an entry sent back **exactly as stored** (same hook, module, type, priority and config by value) is kept without any check, so a dormant entry or one stored before the catalogue never blocks a save. A new or changed entry must be in the catalogue with metadata, list the entity kind in `applies_to`, use a hook the behavior declares, and pass `BehaviorSchema.ConfigProblems(..., allowExtraKeys: false)`; a behavior the catalogue does not describe (dormant, unknown module, no metadata) can only be kept or removed. The same (hook, module, type) twice is refused. Any bad entry refuses the whole save as `INVALID`, one `FieldError` per problem: field `Behaviors[i]`, `Behaviors[i].Type` (kind), `Behaviors[i].Hook` or `Behaviors[i].Config` (0-based `i`), message `Behavior N: ...` (N is 1-based). The only text taken from the input is a config key name.
- **Warning, not refusal.** A behavior with a `required` hook whose entry is missing from the sent list gets a warning (`Behavior 1 (Secret exit) also needs a command.entered entry; ...`).
- **Audit.** Entity `room` / `item_template`, field `behaviors`, one row per entry added (old null), removed (new null) or changed (old and new), matched by (hook, module, type); each value is `{hook, module, type, priority, config_json}`. A pure reorder of an item template is one whole-array row; rooms keep their order only when something else changed. Audit-first as for every write: if the audit cannot be written nothing changes.
- **Live effect.** The room save goes through the same `PersistRoomFields` as the other room fields and applies the list to the live room (a heartbeat entry puts the room in the heartbeat index); item templates are definitions and take effect for copies made afterwards.
- The in-game `behavior` command is not changed (its add path stays unchecked, as before): wiring the validator into it is a separate, small card.
- **Contract version.** The additions are new optional fields, so old and new callers interoperate on the wire; `ContractVersion.Current` stays 1, as it did for `gen`, `template_id` and the earlier additive fields (see the open point below).

## Live objects

An edit to a room or player that is loaded changes the live object on the game thread after the database write was handed over (room edits go
through the persistence worker like every other room save; player edits are a field-level `$set` of the edited fields, and the live
object is set afterwards; the game's own save writes the whole live player, since core is the only writer). Online players in the room or the player edited are told, as the poll told them: "Something feels
different...", "Something about you feels different...", "Your status has changed.", and the retired message followed by the normal quit path.

## Modules (`ListModules`, `StartModule`, `StopModule`, `RestartModule`)

Backend of the website Modules page. All logic stays in `ModuleSupervisor` (D67, MODULES section 3); `AdminApi` reaches it through the small
`IModuleControl` seam (`SupervisorModuleControl` in production, a fake in tests).

- `ListModules` (creator or admin) returns every module the supervisor knows from its directory scan: stopped, never-started, failed and
  invalid ones included, ordered by name. Each `ModuleInfo` has `name`, `version` (from `--describe`; empty if it could not be described),
  `state` (STOPPED, STARTING, CONNECTED, READY, BACKOFF, FAILED, REFUSED, STOPPING), `running` (derived: CONNECTED or READY), `required`,
  `last_failure` (the scan problem, else the refusal reason, else the supervisor's last detail) and `folder_missing`. The supervisor has no
  QUARANTINED state; in the code the spec's FAILED/QUARANTINED are FAILED and REFUSED. With no supervisor the list is empty.
- `StartModule`, `StopModule` and `RestartModule` (admin only; the role is re-read per call and checked on the game thread together with the call) queue the request
  on the supervisor with `RequestStart` / `RequestStop` / `RequestRestart`, which do the process work on the supervisor's own thread, never the game thread. `OK`
  therefore means "queued"; `ListModules` shows the outcome. Start clears FAILED, REFUSED and the crash history, exactly like `modules start`.
- Results: `OK` queued; `NO_CHANGE` already running or starting (start), already stopped or stopping (stop), with a message; `NOT_FOUND` unknown
  module; `REFUSED` a module that cannot start (its scan problem is in the message), a start or restart while it is stopping, or no supervisor
  (the "unavailable" message); `AUDIT_FAILED`. Nothing is audited for a refusal or a no-change. The messages for the UI are: requested
  (`OK`), unknown module (`NOT_FOUND`) and unavailable (`REFUSED`, no supervisor).
- Audit first: one row per action (`entity` `module`, `entity_id` the module name, field `Action`, new value `start`, `stop` or `restart`, source `web`, actor
  from the session), inserted before the request is queued and marked applied once queued. No row, no request.
- `RestartModule` calls `RequestRestart` (the in-game `modules restart`). A Ready module is replaced by an overlap: the new instance starts
  first and the old one ends only after the new one is Ready (MODULES 5.3a); a failed restart leaves the old instance running. Restart of
  a stopped module is a start: it is audited and answered as a start (`start` row, start message). A restart of a module that cannot start
  (scan problem, folder gone) is refused like a start, and a restart while it is stopping is refused. `rescan` is not exposed.
- `StartModuleHandOver(ModuleRequest)` (card C of the deploy series; admin only, role re-read on the game thread) replaces a RUNNING module with the build in the release `current` points at,
  without a gap (MODULES 5.3b). The request is the token and the module name and nothing else: core resolves the folder itself, so no field reaches a path or a command line. Order: the
  name must be a module the supervisor knows (`NOT_FOUND` otherwise, nothing is passed on); the supervisor checks the new build and reserves the one hand-over slot (it runs the new build's
  `--describe`, on its own thread, never the game thread); then on the game thread the audit row is written, and only then the hand-over starts. No row, no hand-over: an audit failure answers
  `AUDIT_FAILED` and gives the slot back. Audit row: entity `module`, entity id the module name, field `handover`, old value the running version, new value the new version, source `web`.
  Results: `OK` queued (progress is in `operations.json`: `kind` handover, `component` `module:<name>`, phases `start-new`, `switch`, `stop-old`, states running, ok, failed, cancelled; the website
  reads it through `GetDeploymentStatus`); `NO_CHANGE` already the running version; `NOT_FOUND`; `REFUSED` with a fixed message: not running or not enabled (build only: nothing runs, nothing to hand
  over), not Ready, stopping, another hand-over running, no current release, no build of the module in it, not executable, `--describe` failed, name or contract mismatch, not configured on this host,
  no game thread, or the supervisor is not running; `AUDIT_FAILED`. Refusals and no-change write no audit row. `OK` only means queued: a new build that fails to start leaves the old module serving and
  shows as a failed operation with the new process's last output.
- Required modules: every module, required ones included, can be started, stopped and restarted. `ListModules` still returns `required`
  so the UI can mark them. D21/D70 gate only start-up (`ModuleSupervisor.WaitForRequiredModules`, called once from `Program.cs`): after the
  game is open nothing watches the required flag, so stopping a required module does not make core exit. The game keeps running without
  the module and whatever the module provided (its commands, rooms behaviour and timers) is simply absent until it is started again. Core
  restart is the only place a missing required module is fatal.

## Module log (`GetModuleLog`)

The log page of the Modules page: what each module printed and what core said about it, from core's memory (specs/MODULES.md "Module log"). Logic: `MUD.Core/Administration/AdminApi.ModuleLog.cs`.
The five touch points: `admin.proto` (`GetModuleLog`, `ModuleLogRequest`, `ModuleLogReply`, `ModuleLogLine`), `AdminApi.ModuleLog.cs`, `AdminService.cs`, the `IModuleControl` seam (`GetLog`, so no new constructor
parameter), and the web side (`IModuleClient.GetModuleLogAsync`, `FakeModuleClient`, the Modules page).

- **Role.** Creator or admin, like `ListModules`; a player gets `PermissionDenied`, a bad token `Unauthenticated`. Read-only: nothing is audited or written.
- **Request.** The token, the module `name`, `since_id` and `max_lines`. `since_id` 0 asks for the newest `max_lines` lines; otherwise only lines with a larger id (the newest `max_lines` of them), so the page polls with the last id it has.
  `max_lines` 0 means 200; core never answers more than 1000 lines.
- **Reply.** `result` `OK`, `NOT_FOUND` (the name is not a module the supervisor knows from its scan; nothing else is checked, the name reaches no path), or `REFUSED` (no supervisor, the "unavailable" message).
  `lines` are oldest first, each with `id` (rises by one per line while core runs), `time` (UTC, `2026-11-30T12:00:00.123Z`), `source` (`out`, `err`, `core`) and `text`. `has_older` is true when the log still holds
  lines older than the first one returned; it is only answered when `since_id` is 0 (a poller already has the older ones). "Show more" asks again with a larger `max_lines` and replaces what it shows.
- **Size.** A reply carries at most about 200 KB of text (200 * 1024 characters of line text): the oldest lines of the answer are dropped first, the newest are always kept. A line is at most 2000 characters (cut by the log itself).
- **Content.** Plain text, exactly what the module printed; nothing is redacted (the module's output is the owner's own code). The page prints it as text, never as markup.
- Ids start again from 1 when core restarts (the log is memory only). A poller whose next reply starts at an id not above its last one treats the log as new (`ModuleLogView`).

## Terrain library (`List/Get/Create/Update/Delete` of fragments, feature templates and neighbour phrases)

Backend of the terrain library editor (specs/TERRAIN_GENERATORS.md section 6). Logic: `MUD.Core/Administration/AdminApi.Library.cs`; repository
`TerrainLibraryRepositories` (the fragment, feature, phrase, terrain type and library-meta repositories; in-memory fakes in tests); the seed file and loader are in `MUD.Core/Generation/Terrains/LibrarySeed.cs`.

**Deviation from TERRAIN_GENERATORS.md section 10.** That section sketched one `ListTerrainLibrary` plus `Save*` (with a `create` flag) and a single
`DeleteLibraryEntity`. This card exposes the explicit set the card asked for instead: for each of `Fragment`, `FeatureTemplate` and `NeighborPhrase` the
rpcs `List<X>s`, `Get<X>`, `Create<X>`, `Update<X>`, `Delete<X>` (15 rpcs). `ResetTerrainLibrary`, the map rpcs and the regen/update rpcs are not part of this card.

- **Roles.** All fifteen calls: creator or admin (token checked per call, the role re-read; status codes as in the table above). Writes run on the game thread together with the token check, like every other mutation.
- **Reads** answer from the stored documents (`ListFragments` etc. also return `library_version`, ordered by id; `Get*` answers `found = false` for an unknown id). If the library store is not available they answer empty/not found; if the database throws, the call answers gRPC `Unavailable` (not an empty list).
- **Scope: `terrain` is exactly one terrain type id (owner decision 2026-11-27, TERRAIN_GENERATORS.md section 18).** It is required and must name an existing terrain type (`INVALID`, field `terrain`: "There is no terrain type with that id. Create the terrain type first."). A phrase's `terrain` is the ROOM terrain; its `neighbor_terrain` must exist and be in the SAME area (`INVALID`, field `neighborTerrain`). The retired `repeated string terrains = 2` is `reserved` (number and name) in `FragmentRecord`, `FeatureTemplateRecord` and `NeighborPhraseRecord`; the new fields are `terrain` (fragment 7, feature 13, phrase 7) and the read-only `area` (fragment 8, feature 14, phrase 8; core fills it from the terrain on every read and reply, ignored on input). An update may change `terrain` (a move; audited as a `terrain` change); a moved phrase must still have its neighbour in the new terrain's area. Entry ids are globally unique and never renamed. There is no empty-list rule any more and no unscoped entity; weight 0 means never picked.
- **List filters.** `ListFragments`, `ListFeatureTemplates` and `ListNeighborPhrases` take `ListLibraryRequest { token = 1, terrain = 2, area = 3 }` (wire compatible with the former `TokenRequest`); both filters are optional and combine (`terrain` = one terrain type id, `area` = every terrain type of that area). The web client passes them as optional trailing parameters.
- **Results** (in `LibraryEditReply.result`; nothing is audited for a refusal or a no-change):

  | result | when |
  |---|---|
  | `OK` | written; `library_version` is the new counter value; the entity as stored is in `fragment` / `template` / `phrase` |
  | `NO_CHANGE` | update where every field equals the stored one (no audit, no version bump) |
  | `INVALID` | field rules broken; `errors` lists `field` + fixed sentence (nothing echoed from the input) |
  | `NOT_FOUND` | update or delete of an unknown id (also when the entity vanished between the check and the write) |
  | `ALREADY_EXISTS` | create with a taken id (also when another writer created it between the check and the write) |
  | `REFUSED` | the library is not available (core started without a store, e.g. the database or the seed failed at start) |
  | `AUDIT_FAILED` | the audit rows could not be written; nothing was changed |
  | `FAILED` | the database write failed after the audit; the audit rows are marked rejected |

- **Field rules** (`LibraryValidation`): `id` required, letters/digits/`-`/`_`/`.`, at most 100; `weight >= 0`; `text` required (neighbour phrase: `{dir}` exactly once, `neighbor_terrain` required); fragment `slot` required; feature `short` and `long` required, `chance` in [0,1]; `terrain` required and shaped like a terrain type id (`<area>.<local>`), and `neighbor_terrain` likewise; every handle/adjective/tag entry a non-empty string.
- **Feature template version.** Server-owned; the client value is ignored. Create sets 1. Update sets `stored + 1` when any of `short`, `long`, `room_line`, `handles` or `adjectives` changed; edits to `weight`, `chance`, `terrain` and `tags` leave it. (This is the number `templateVersion` of generated features is compared with.)
- **Library version.** `terrain_meta.library.version` is incremented (`$inc`) once per successful create/update/delete. After a write the cached snapshot (`StoreLibrary`) is refreshed so the next generator run sees the edit.
- **Audit first.** One audit row per changed field for an update (`entity` `terrain_fragment`, `terrain_feature` or `terrain_neighbor_phrase`; `entity_id` the id; field = the document field name such as `text` or `terrain`; old and new values). Create writes one row, field `*create*`, new = the whole document; delete one row, field `*delete*`, old = the whole document. Rows are inserted before the write and marked applied (or rejected) after. No row, no write.
- **Collections** (Mongo, written by core only): `terrain_fragments`, `terrain_features`, `terrain_neighbor_phrases` (`_id` = entity id, plus `updatedAt`, `updatedBy`; index on `terrain`) and `terrain_meta` (`_id: "library"`, `version`, `seededAt`).
- **Seeding.** On core start, if `terrain_meta` has no `library` document, the embedded `terrain-library.yaml` (source: `MUD.Core/Generation/Library/terrain-library.yaml`, `schema_version: 2`) is validated and loaded: first the area `default` and its terrain types (inserts that never overwrite an existing record), then the entries scoped to them; the meta document is written last. (The conversion of legacy `terrains`-list documents, `LibraryMigration`, was removed after completion on 2026-11-29.) If the meta document exists the file is not read again, so admin edits survive restarts. A file that fails validation seeds nothing and is logged; the Admin service still starts (library calls then see an empty library). An unreachable database at start leaves the service without a library (calls answer `REFUSED`).
- **Web.** `ITerrainLibraryClient` has the same fifteen calls (`ListFragmentsAsync(token, terrain?, area?)`, `GetFragmentAsync`, `CreateFragmentAsync`, ...); `Get*` returns null for an unknown id; the reply result carries every branch above; exceptions as for rooms (`CoreRefusedException`, `CoreUnavailableException`). `FakeTerrainLibraryClient` (MUD.Web.Tests) implements them with in-memory dictionaries and the same version rule.

## Areas (`ListAreas`, `GetArea`, `CreateArea`, `UpdateArea`, `DeleteArea`)

Backend of the website Areas page and of every area dropdown. Logic: `MUD.Core/Administration/AdminApi.Areas.cs`; repository `IAreaRepository`
(`AreaRepository` in production, an in-memory fake in tests) in `MUD.Core/Repositories/AreaRepository.cs`, entity `MUD.Core/Areas/Area.cs`; field rules `MUD.Data/AreaRules.cs`.

- **Entity.** Mongo collection `area`: `_id` = the area prefix (a `RoomRules.CheckAreaPrefix` prefix, immutable), `name` (required, one line,
  at most 100 characters, no control characters), `description` (optional, one line, at most 200, no control characters), plus `updatedAt`
  and `updatedBy`. Text is normalised like room text (trailing whitespace trimmed). Areas are organisational for the back end and usually
  line up with regions of the game; `Room.Area` stays a string equal to the key prefix.
- **Roles.** All six calls: creator or admin (token checked per call, role re-read; status codes as in the table above). Writes run on the
  game thread with the token check, via `Mutate`.
- **Contract.** `AreaRecord { id, name, description, room_count }`; `room_count` is filled by core on every read and reply and ignored on
  input. `ListAreas(TokenRequest) -> ListAreasReply` (ordered by id), `GetArea(AreaIdRequest) -> GetAreaReply { found, area }`,
  `CreateArea` / `UpdateArea(SaveAreaRequest) -> AreaEditReply`, `DeleteArea(AreaIdRequest) -> AreaEditReply`.
- **Reads** answer from the stored records; `room_count` counts the rooms whose `Area` equals the id (the live room wins over a stored copy that
  is still queued for the database, as in `ListRooms`). With no area store the list is empty and `GetArea` says not found; if the database
  throws, the call answers gRPC `Unavailable` (not an empty list).
- **Results** (`AreaEditReply.result`; nothing is audited for a refusal or a no-change; messages are fixed sentences, no input echoed):

  | result | when |
  |---|---|
  | `OK` | written; `area` is the record as stored |
  | `NO_CHANGE` | update where name and description equal the stored ones |
  | `INVALID` | field rules broken; `errors` lists `Id`, `Name`, `Description` with fixed sentences (nothing echoed) |
  | `NOT_FOUND` | update or delete of an unknown id (also when the record vanished between the check and the write) |
  | `ALREADY_EXISTS` | create with a taken id (also when another writer created it between the check and the write) |
  | `REFUSED` | delete of the area `default` (always, fixed message "The default area cannot be deleted.", checked before anything else); delete while rooms or terrain types still use the area (the message names the counts: "3 rooms still use this area. ...", "1 room and 4 terrain types still use this area. ..."); or no area store is available |
  | `AUDIT_FAILED` | the audit rows could not be written; nothing was changed |
  | `FAILED` | the database read or write failed (the audit rows are marked rejected for a failed write) |

- **Update changes name and description only.** The id is the key: an update of an id that has no record is `NOT_FOUND`, never a rename. Renaming
  an area means moving its rooms (`MoveRoom`), which is out of scope here and said so on the page.
- **Delete is refused while any room, terrain type or NPC template uses the area.** The counts are the number of rooms with `Area` equal to the id, the number of terrain types of the area (`terrain_type`) and the number of NPC templates of the area (`INpcTemplateRepository.CountInArea`; the message names them: "1 NPC template still uses this area. ..."). Item templates are NOT
  counted yet (a one-line addition to `RemoveArea` using `IItemTemplateRepository.CountInArea`, which exists; left out because no card asked for it,
  so an area that still has item templates can be deleted and leaves them with an area that has no record: open question in specs/ITEM_TEMPLATES.md).
- **Audit first**, entity `area`, `entity_id` = the prefix. Update: one row per changed field (`name`, `description`, old and new text). Create:
  one `*create*` row, new = the whole document. Delete: one `*delete*` row, old = the whole document. Rows are inserted before the write and
  marked applied or rejected after; no row, no write.
- **Rooms need a record.** `CreateRoom` and `MoveRoom` answer `INVALID` (field `Area` / `NewArea`, "There is no area with that prefix. Create the
  area first.") when the area has no record. The website uses dropdowns, so this is a backstop. It is checked only after the prefix itself is
  valid, and not at all when core runs without an area store. `UpdateRoom` does not change a room's area, so it is not checked.
- **The default area.** The area `default` (name `Default`, description `The default area.` when created) always exists: `World.CreateAdminApi`
  ensures it on start (`DefaultArea.Ensure`, an insert that refuses an existing id, so an edited name or description is never overwritten), and
  `DeleteArea` of it answers `REFUSED` with the fixed message "The default area cannot be deleted." (nothing audited, nothing removed). Update
  of its name and description works like any area. (The consolidation of `sample_area` and `sample_land` into it was removed after completion on 2026-11-29.)
- **Backfill on start.** `World.CreateAdminApi` runs `AreaBackfill.Run` after the startup import: every distinct `Room.Area` without a record
  gets one (`name` = a readable form of the prefix, `desert_oasis` -> `Desert oasis`; empty description). `IAreaRepository.Insert` refuses an id that
  exists, so it is idempotent and never overwrites. A room area that is not a valid prefix (legacy data) gets no record and is counted in
  the log line. The importer creates the record for a file's area on its own, using the file's name and description (specs/ROOM_FILES.md 4.1);
  it never overwrites one either.
- **Web.** `IAreaClient` has `ListAreasAsync`, `GetAreaAsync` (null for an unknown id), `CreateAreaAsync`, `UpdateAreaAsync`, `DeleteAreaAsync`; the reply
  result carries every branch above; exceptions as for rooms. `FakeAreaClient` (MUD.Web.Tests) implements them with an in-memory dictionary.

## Terrain types (`ListTerrainTypes`, `GetTerrainType`, `CreateTerrainType`, `UpdateTerrainType`, `DeleteTerrainType`)

Backend of the terrain type editor (specs/TERRAIN_GENERATORS.md section 18). A terrain type belongs to an area and owns fragments, feature templates and
neighbour phrases. Logic: `MUD.Core/Administration/AdminApi.TerrainTypes.cs`; repository `ITerrainTypeRepository` (`TerrainTypeRepository` in
production, an in-memory fake in tests); entity and id rules `MUD.Core/Generation/Terrains/TerrainType.cs`. Built by copying the Areas pattern (the five
touch points: `admin.proto`, `AdminApi.*.cs`, `AdminService.cs`, the `AdminApi` constructor / `World.CreateAdminApi`, and the web client `IAreaClient` /
`GrpcAreaClient` / `FakeAreaClient`).

- **Entity.** Mongo collection `terrain_type`: `_id` = `<area>.<local>` (the area is the part before the last `.`, a valid area prefix that has a record; `local`
  matches `^[a-z0-9_]+$` and equals the map legend template name; at most 128 characters), `area`, `name` (required, one line, at most 100), `description`
  (optional, one line, at most 200), plus `updatedAt` and `updatedBy`. The id and so the area never change; update changes name and description only.
- **Roles.** All five calls: creator or admin (token checked per call). Writes run on the game thread via `Mutate`.
- **Contract.** `TerrainTypeRecord { id, area, name, description }` (`area` read-only: filled by core, ignored on input). `ListTerrainTypes(ListTerrainTypesRequest { token, area })`
  (ordered by id; empty `area` = all) `-> ListTerrainTypesReply`, `GetTerrainType(TerrainTypeIdRequest) -> GetTerrainTypeReply { found, terrain_type }`,
  `CreateTerrainType` / `UpdateTerrainType(SaveTerrainTypeRequest) -> TerrainTypeEditReply`, `DeleteTerrainType(TerrainTypeIdRequest) -> TerrainTypeEditReply`.
- **Reads** answer from the stored records; with no library store the list is empty and `GetTerrainType` says not found; if the database throws, the call answers gRPC `Unavailable`.
- **Results** (`TerrainTypeEditReply.result`; nothing is audited for a refusal or a no-change; messages are fixed sentences):

  | result | when |
  |---|---|
  | `OK` | written; `terrain_type` is the record as stored |
  | `NO_CHANGE` | update where name and description equal the stored ones |
  | `INVALID` | field rules broken (`Id`, `Name`, `Description`); also create in an area that has no record (field `Id`) |
  | `NOT_FOUND` | update or delete of an unknown id (also when it vanished between the check and the write) |
  | `ALREADY_EXISTS` | create with a taken id (also when another writer created it between the check and the write) |
  | `REFUSED` | delete while fragments, feature templates or phrases are scoped to it, or phrases name it as neighbour terrain (the message names the counts: "This terrain type is still in use by 2 description fragments, 1 feature template and 1 neighbour phrase (as neighbour terrain). ..."); or no library / area store is available |
  | `AUDIT_FAILED` | the audit rows could not be written; nothing was changed |
  | `FAILED` | the database read or write failed (the audit rows are marked rejected for a failed write) |

- **Audit first**, entity `terrain_type`, `entity_id` = the id. Update: one row per changed field (`name`, `description`). Create: one `*create*` row, new = the whole document. Delete: one `*delete*` row, old = the whole document. Rows are inserted before the write and marked applied or rejected after; no row, no write. (Terrain type writes do not bump the library version: they do not change generated text; the entries do.)
- **Web.** `ITerrainLibraryClient` has `ListTerrainTypesAsync(token, area?)`, `GetTerrainTypeAsync` (null for an unknown id), `CreateTerrainTypeAsync`, `UpdateTerrainTypeAsync`, `DeleteTerrainTypeAsync`; the reply result carries every branch above; exceptions as for rooms. `FakeTerrainLibraryClient` (MUD.Web.Tests) implements them with an in-memory dictionary (`AddTerrainType`).

## Item templates (`ListItemTemplates`, `GetItemTemplate`, `CreateItemTemplate`, `UpdateItemTemplate`, `DeleteItemTemplate`, `ListItemTemplateReferences`)

Backend of the website Item templates pages. The entity, its rules and open questions are in `specs/ITEM_TEMPLATES.md`; this section is the
rpc surface. Logic: `MUD.Core/Administration/AdminApi.ItemTemplates.cs`; repository `IItemTemplateRepository` (`ItemTemplateRepository` in production,
an in-memory fake in tests) in `MUD.Core/Repositories/ItemTemplateRepository.cs`, entity `MUD.Core/ItemTemplates/ItemTemplate.cs`; field rules `MUD.Core/ItemTemplates/ItemTemplateRules.cs`. Built
by copying the Areas pattern above (five touch points: `admin.proto`, `AdminApi.*.cs`, `AdminService.cs`, the `AdminApi` constructor and
`World.CreateAdminApi`, and the web client `IItemTemplateClient` / `GrpcItemTemplateClient` / `FakeItemTemplateClient`).

- **Roles.** All six calls: creator or admin, token checked per call (status codes as in the table above). Writes run on the game thread via `Mutate`.
- **Contract.** `ItemTemplateRecord { id, area, short, long, handles, adjectives, plurals, components_json, behaviors (RoomBehavior), version, weight, hands, wearable, slots }`.
  `ListItemTemplates(ListItemTemplatesRequest { token, area }) -> ListItemTemplatesReply` (ordered by id; empty `area` = all areas),
  `GetItemTemplate(ItemTemplateIdRequest) -> GetItemTemplateReply { found, template }`, `CreateItemTemplate` / `UpdateItemTemplate(SaveItemTemplateRequest) ->
  ItemTemplateEditReply`, `DeleteItemTemplate(ItemTemplateIdRequest) -> ItemTemplateEditReply`. `version` is ignored on input.
- **Item properties** (card t_960a360e; rules `ItemProperties.Check`, specs/ITEM_TEMPLATES.md "Item properties"). `ItemTemplateRecord` also has
  `weight` (int32 = 11, units of 0.1 oz), `hands` (int32 = 12), `wearable` (bool = 13) and `slots` (repeated string = 14): additive, so a client
  that does not know them sends and reads 0 / 0 / false / none. `INVALID` with `FieldError` fields `Weight` (not 0..32767), `Hands` (not 0..2)
  and `Slots` (more than 8, a name that is not lower-case letters with single spaces or underscores, over 30 characters, or a repeat; entries
  are trimmed); slots sent for a template that is not wearable are not an error and are not stored. The update audit has one row per changed
  field among `weight`, `hands`, `wearable` and `slots` (old -> new; a default is not stored, so its old or new value is null) and bumps the
  version like any other field; the create row carries them in the whole document.
  **Combat fields** (card t_a9736984, specs/ITEM_TEMPLATES.md "Armor, covered body parts and wound bands"): `armor` (int32 = 18), `covers`
  (repeated string = 19, entries trimmed) and `wound_bands` (repeated `WoundBandRecord { body_part = 1, first_roll = 2, last_roll = 3,
  wound_type = 4 }` = 20; `body_part` is a body part name or `any`): additive, a client that does not know them sends and reads 0 / none /
  none. `INVALID` with `FieldError` fields `Armor` (negative), `Covers` (a name that is not one of the eight body parts, or a repeat) and
  `WoundBands` (an unknown part, a roll outside 0..100, or a first roll above the last). `armor` and `covers` sent for a template that is not
  wearable are not an error and are not stored; the wound type id of a band is not checked. The update audit adds the fields `armor`,
  `covers` and `woundBands`.
  `uses` (int32 = 16) and `max_uses` (int32 = 17): additive, so a client that does not know them sends and reads an ordinary item. Field 15 was
  `usable` (`food`, `wand` or empty); it became `kind` (23) and is removed and reserved (specs/ITEM_KINDS.md). `INVALID` with `FieldError` field `Kind`
  (a word that is no kind) or `Uses` (a negative number, or `uses` above `max_uses`); the numbers of a kind that is not food or wand are ignored and
  not stored. The update audit adds the fields `kind`, `uses` and `maxUses` (specs/ITEM_TEMPLATES.md "Usable items").
- **Reads** answer from the stored documents. With no store the list is empty and `GetItemTemplate` says not found; if the database throws, the
  call answers gRPC `Unavailable`. Lists are never null: a stored document with a missing or null list is returned with an empty list.
- **Fields** (`INVALID` lists every broken field; messages are fixed sentences, nothing echoed): `Id` is `<area>.<local>` with the area prefix
  grammar before the dot and `^[a-z0-9_]+$` after it (`ItemTemplateRules.CheckId`, at most `RoomRules.MaxKey` characters) and must start with `area + "."`;
  `Area` must have an area record (not checked when core runs without an area store); `Short` and `Long` follow the room rules (`RoomRules.CheckShort`,
  `CheckLong`); `Handles`, `Adjectives`, `Plurals` are null-safe lists (null = empty) of words (`RoomRules.CheckFeatureWord`), at most 32 entries,
  no repeats, entries trimmed; `ComponentsJson` is empty (= none) or a JSON object of at most `BehaviorRef.MaxConfigBytes` (4096) BSON bytes;
  `Behaviors` at most 20, each validated as `BehaviorRef.Validate` does (known hook, module and type names without spaces, config a JSON object within
  4096 bytes; empty config = `{}`); an unknown hook is answered without echoing it. Behavior errors read "Behavior N: ...".
- **Results** (`ItemTemplateEditReply.result`; nothing is audited for a refusal or a no-change):

  | result | when |
  |---|---|
  | `OK` | written; `template` is the record as stored (with its version) |
  | `NO_CHANGE` | update where no field differs from the stored template (the version is not bumped) |
  | `INVALID` | field rules broken (above), including an unknown area |
  | `NOT_FOUND` | update or delete of an id that has no record (an update is never a rename; the id is the key) |
  | `ALREADY_EXISTS` | create of an id that exists (also when another writer created it between the read and the write) |
  | `REFUSED` | no item template store is available; or (delete) a stored search reward still carries the template's id: the message is the fixed sentence "This item template is still used by N search reward(s). Nothing was changed." and nothing is audited or written |
  | `AUDIT_FAILED` | the audit rows could not be written; nothing was written |
  | `FAILED` | the database write failed |

- **Version.** 1 on create; an update that changes any of short, long, handles, adjectives, plurals, components or behaviors sets stored + 1 in the same
  write. The id and the area cannot change (an update whose area disagrees with the id prefix is `INVALID`).
- **Audit first**, entity `item_template`, `entity_id` = the id. Update: one row per changed field (old and new value) plus a `version` row. Create:
  one `*create*` row, new = the whole document. Delete: one `*delete*` row, old = the whole document. Inserted before the write and marked applied or
  rejected after; no row, no write.
- **Collection** `item_template`: `_id` = the id, `area`, `short`, `long`, `handles`, `adjectives`, `plurals`, optional `components` (a document),
  `behaviors` (array of `{hook, module, type, priority, config, schemaVersion}`, the `BehaviorRef` shape), `version`, `updatedAt`, `updatedBy`.
  Nothing is seeded.
- **References** (card t_0c2a2723; specs/ITEM_TEMPLATES.md "References"). A search reward the importer copied from a template carries
  `templateId` and `templateVersion`. `ListItemTemplateReferences(ItemTemplateIdRequest) -> ListItemTemplateReferencesReply { current_version,
  references[] { room_key, entry_id, template_version, stale } }`, creator or admin, read-only, ordered by room key then entry id; `stale` =
  `template_version < current_version` (a missing or non-numeric version is 0). An unknown or blank id, or no store, answers an empty list and
  `current_version` 0. If the template library or the rooms cannot be read the call answers gRPC `Unavailable`. The delete refusal above uses the
  same scan (`IRoomRepository.WithTemplateReward(templateId)`: the rooms whose `search.entries` has an element with `reward.templateId` equal
  to the id; `_id` and `search` only); a failing scan makes the delete `FAILED` with the template kept. The count is of rewards, not rooms.
  Not refused (nothing is stored for them): an item taken from a reward, or made by `clone`, never carries a reference.
- **Web.** `IItemTemplateClient` has `ListItemTemplatesAsync(token, area?)`, `GetItemTemplateAsync` (null for an unknown id), `CreateItemTemplateAsync`,
  `UpdateItemTemplateAsync`, `DeleteItemTemplateAsync`, `ListItemTemplateReferencesAsync`; exceptions as for rooms. `FakeItemTemplateClient` implements them
  with an in-memory dictionary (references: a settable reply, and `CrashOnReferences`).
- Tests: `MUD.Tests/ItemTemplateTests.cs` (rules, documents, every rpc branch, roles, audit failure, races, null lists, bad key prefix, unknown area,
  oversize config, delete refusal and its count, the references call and the scan, the template copy), `MUD.Tests/TemplateReferenceTests.cs`
  (the importer with a reward template, `clone`).

## NPC templates (`ListNpcTemplates`, `GetNpcTemplate`, `CreateNpcTemplate`, `UpdateNpcTemplate`, `DeleteNpcTemplate`)

A data library only (entity, rules, deliberate gaps and open questions: `specs/NPC_TEMPLATES.md`). Copy of the Item templates section above without
components, behaviors and references. Logic: `MUD.Core/Administration/AdminApi.NpcTemplates.cs`; repository `INpcTemplateRepository` (`NpcTemplateRepository`,
an in-memory fake in tests) in `MUD.Core/Repositories/NpcTemplateRepository.cs`, entity `MUD.Core/NpcTemplates/NpcTemplate.cs`; rules `NpcTemplateRules.cs`. The five touch points: `admin.proto`,
`AdminApi.NpcTemplates.cs`, `AdminService.cs`, the `AdminApi` constructor and `World.CreateAdminApi`, and the web client (`INpcTemplateClient`,
`GrpcNpcTemplateClient`, `FakeNpcTemplateClient`).

- **Roles.** All five calls: creator or admin; writes run on the game thread via `Mutate`.
- **Contract.** `NpcTemplateRecord { id, area, short, long, handles, adjectives, plurals, optional max_health, max_stamina, max_alacrity, optional int64 experience,
  optional strength, dexterity, intelligence, wisdom, constitution, charisma, version, repeated InnateWeaponRecord innate_weapons = 19 }` (additive; `InnateWeaponRecord { name,
  damage, repeated WoundBandRecord wound_bands }`, the band record of item templates; empty = not set, the default fist and foot apply; an update that changes the list is audited
  as the field `innateWeapons` and raises the version; the fields' errors are on `InnateWeapons`, "Innate weapon N: ..."); also additive `string stance = 21` (the starting stance `dodge`, `parry` or `block`, trimmed and lower-cased; empty = not set = dodge; dodge is not stored, so it is returned as empty; any other word is `INVALID` on field `Stance`; a change is audited as the field `stance`; specs/COMBAT.md R2, specs/NPC_TEMPLATES.md); also additive `repeated string known_spells = 20` (spell keys: trimmed, lower-cased, blanks and repeats dropped, order kept; empty = not set;
  only the form of a key is checked, error on field `KnownSpells`; a change is audited as the field `knownSpells`; specs/SPELLS.md 5.1). `ListNpcTemplates(ListNpcTemplatesRequest { token, area }) ->
  ListNpcTemplatesReply` (ordered by id; empty `area` = all), `GetNpcTemplate(NpcTemplateIdRequest) -> GetNpcTemplateReply { found, template }`,
  `CreateNpcTemplate` / `UpdateNpcTemplate(SaveNpcTemplateRequest) -> NpcTemplateEditReply`, `DeleteNpcTemplate(NpcTemplateIdRequest) -> NpcTemplateEditReply`.
  `version` is ignored on input. A stat that is not set stays unset (proto3 `optional`, presence); 0 is a value.
- **Reads.** With no store the list is empty and `GetNpcTemplate` says not found; a database failure answers gRPC `Unavailable`. Lists are never null.
- **Fields** (`INVALID` lists every broken field; fixed sentences): `Id` as for item templates (`<area>.<local>`, `^[a-z0-9_]+$`, prefix equals `Area`); `Area` must have an
  area record (unchecked without an area store); `Short`/`Long` the room rules; `Handles`, `Adjectives`, `Plurals` null-safe word lists (32 max, no repeats);
  `MaxHealth`, `MaxStamina`, `MaxAlacrity` 0-1000; `Experience` 0 or more; `Strength`, `Dexterity`, `Intelligence`, `Wisdom`, `Constitution`, `Charisma` 0-255
  (errors are on the field of that name).
- **Results** (`NpcTemplateEditReply.result`): `OK` (with `template` as stored); `NO_CHANGE` (update, nothing differs; no bump, no audit); `INVALID`; `NOT_FOUND`
  (update/delete of an unknown id; never a rename); `ALREADY_EXISTS` (create of a taken id, also on a race); `REFUSED` (no store available; a delete is never refused for
  use: **nothing references an NPC template yet**, so there is no reference protection until a room or spawner does); `AUDIT_FAILED`; `FAILED`.
- **Version.** 1 on create; an update that changes any field sets stored + 1 in the same write (clearing a stat counts as a change).
- **Audit first**, entity `npc_template`, `entity_id` = the id: one row per changed field plus `version` on update, `*create*` / `*delete*` with the whole document.
- **Collection** `npc_template`: `_id`, `area`, `short`, `long`, `handles`, `adjectives`, `plurals`, the stats that are set (`maxHealth`, `maxStamina`, `maxAlacrity`,
  `experience`, `strength`, ...), `version`, `updatedAt`, `updatedBy`. Nothing is seeded.
- **Area delete** counts NPC templates (see "Areas").
- **Web.** `INpcTemplateClient` has `ListNpcTemplatesAsync(token, area?)`, `GetNpcTemplateAsync` (null for unknown), `CreateNpcTemplateAsync`, `UpdateNpcTemplateAsync`,
  `DeleteNpcTemplateAsync`; `FakeNpcTemplateClient` implements them (`AddNpcTemplate`, `NpcTemplateResult`).
- Tests: `MUD.Tests/NpcTemplateTests.cs` (rules, documents, every rpc branch and role, validation, version bump, area delete refusal), `MUD.Web.Tests/NpcTemplateWebTests.cs` (gRPC client over a socket, fake client).

## Update (`GetUpdateStatus`, `StartUpdate`, `AbortUpdate`, `SetUpdateBranch`)

Backend of the website's Admin > Update page. How the update itself runs, its configuration, the branch and recovery: `specs/DEPLOYMENT.md` "Updating from the website".
Logic: `MUD.Core/Administration/AdminApi.Update.cs` over `UpdateManager` (`MUD.Core/Deployment/UpdateManager.cs`), `UpdateBranchStore` and `CountdownAnnouncer` (`MUD.Core/Deployment`); the host seam is `IUpdateRunner`
(`SystemUpdateRunner` in production, a fake in tests) and `IBranchInspector` (the repository inspector). Touch points: `admin.proto`, `AdminApi.Update.cs`, `AdminService.cs`, `AdminApi.WithUpdates` and
`WithBranchInspector` (called from `MUD.Main/Program.cs`), and the web client (`IDeploymentClient`, `GrpcDeploymentClient`, `FakeDeploymentClient`).

- **Roles.** All four calls: **admin only** (`PermissionDenied` for a creator or player, `Unauthenticated` for a bad token). The role is checked before anything else, so a non-admin cannot make core ask the remote.
- **`GetUpdateStatus(TokenRequest) -> UpdateStatusReply`**: read-only, nothing is audited or written. `REFUSED` with "Updating from the website is not configured on this host." when disabled, the branch or a path is
  invalid, or a script is missing. Otherwise `OK` with `enabled`, `running`, `configured_ref` / `branch` (the effective branch) and `branch_source` ("config default" / "set on the website"), `remote_branches[]` (cached
  `git ls-remote --heads`, empty when unknown), `live_ref` / `live_sha` / `live_release`, the latest `state` (`""`, `running`, `ok`, `failed`, `up_to_date`, `cancelled`; a stale running state reads as failed),
  `component` (`core` | `web`), `phase` (`check` | `build` | `countdown` | `cutover` | `health`), `phase_message`, `target_commit`, `countdown_ends_at` and `countdown_seconds` (while counting), `can_abort`
  (the countdown has more than 2 s left), `result_message`, `configured_countdown_seconds`, `started_at`, `finished_at`, `from_release`, `to_release`, `exit_code`, `problems[]` (at most 10, 200 characters each),
  `log_tail[]` (60 lines, secrets filtered), `remote_head` and `players_online` (-1 when unknown).
- **`StartUpdate(StartUpdateRequest) -> StartUpdateReply`**: the request is the token and `component` (enum `UPDATE_COMPONENT_CORE` | `UPDATE_COMPONENT_WEB`; nothing else, no ref, no path). Role check, refusals and audit run on
  the game thread through `Mutate`; the launch does not. Result: `OK` (started), `INVALID` (no component; fixed message), `REFUSED` (not configured / "An update is already running." / "An update was started a moment
  ago. Wait two minutes before starting another."), `AUDIT_FAILED` (nothing started, the reservation is given back), `FAILED` ("The update could not be started."; the audit row is marked rejected). Audit first:
  entity `deployment`, `entity_id` `update`, field `update`, old null, new `<core|web> at <head sha10> on <branch> by <admin>`, marked applied after a successful launch. One operation at a time (the in-process
  reservation and the status file), at most one start per 2 minutes.
- **`AbortUpdate(TokenRequest) -> AbortUpdateReply`**: cancels the restart countdown. `OK` (the marker was written; the wrapper ends with state `cancelled` at its next look), `REFUSED` ("There is no restart
  countdown to cancel." / "The restart is about to happen and can no longer be cancelled." when 2 s or less are left / not configured), `AUDIT_FAILED` (no marker), `FAILED`. Audit first (field `update-abort`).
- **`SetUpdateBranch(SetUpdateBranchRequest{token, branch}) -> SetUpdateBranchReply{result, message, branch, branch_source}`**: `OK`, `NO_CHANGE` (already that branch), `INVALID` (pattern `^[A-Za-z0-9._/-]+$`, no
  leading dash, no `..`, at most 100 characters), `NOT_FOUND` (not on the remote), `REFUSED` (an operation is running / not configured), `AUDIT_FAILED`, `FAILED` (the remote could not be asked within 15 s, or the file
  could not be written). Audit first (field `branch`, old -> new). Builds and restarts nothing, writes no operations record. The reply carries the effective branch and its source.
- **`GetDeploymentStatus`** (above) also carries `head_subject` (first line of the head commit's message, at most 200 characters) and `branch_source`.
- Messages are fixed sentences: no stack trace, path, token or environment value is put in a reply.
- During a core restart the web's calls throw `CoreUnavailableException` for a while and the session table is lost (the web user signs in again).
- Tests: `MUD.Tests/UpdateTests.cs`, `MUD.Tests/UpdateComponentTests.cs`. Not verified: `SystemUpdateRunner` (real `systemd-run`, `systemctl`) and the real `git ls-remote` of a live remote were not run by the tests.

## Module updates (`StartModuleUpdate`, `StartModulesUpdateAll`; card D of the deploy series)

Backend of the Modules page's **Update module** and **Update all modules**. How an update runs: `specs/DEPLOYMENT.md` "Module updates". Logic: `MUD.Core/Administration/AdminApi.ModuleUpdate.cs` over `UpdateManager`
(`LaunchModules`), `DeploymentStatusService.GetFresh`, `ModuleDeployment` / `ModuleUpdateFiles` / `ModuleUpdateDriver` (`MUD.Core/Deployment`). Touch points: `admin.proto`, `AdminService.cs`, `IModuleClient` and `IDeploymentClient`.

- **Roles.** Both calls: **admin only**, checked before anything else on the calling thread and again on the game thread (`Mutate`); a creator or player gets `PermissionDenied`, a bad token `Unauthenticated`. A non-admin cannot make core fetch.
- **`StartModuleUpdate(ModuleRequest{token, name}) -> StartUpdateReply`**: the request carries ONLY a module name. It must match `^[a-z0-9_]{1,60}$` (`INVALID`, "That is not a module name.", before anything else) and be in the module list of the
  branch's head AFTER a fresh fetch (`NOT_FOUND`, "That module is not in the branch."; a deployed orphan is not in the list). `NO_CHANGE` ("That module does not need updating.") when its status is not Out of date, Not deployed or
  Deployed-not-running.
- **`StartModulesUpdateAll(TokenRequest) -> StartUpdateReply`**: no arguments. Core fetches the branch itself (the inspector's `Refresh`, up to 30 s, off the game thread) and takes the modules whose status needs an update, in alphabetical order.
  `NO_CHANGE` ("All modules are up to date.") when there are none. The targets never come from the request.
- **Common.** `REFUSED` with a fixed sentence: not configured ("Updating from the website is not configured on this host."), an operation is running ("An update is already running."; the lock is the Update page's lock, so a core or website
  update refuses a module update and the other way round), started less than two minutes ago, or the repository could not be fetched ("The repository could not be fetched, so nothing was started."). `AUDIT_FAILED` (nothing started, the
  reservation is given back). `FAILED` ("The update could not be started."; the audit row is marked rejected). Audit first, on the game thread, before anything launches: entity `deployment`, `entity_id` `update`, field `update`, old null, new
  `module:<name> at <head sha10> on <branch> by <admin>` or `modules:<a>,<b>,<c> at <head sha10> on <branch> by <admin>` (ONE row for an update of several modules), marked applied after the unit started.
- **What starts.** `systemd-run --user --collect --quiet --unit=planar-realms-update-<stamp> --property=RuntimeMaxSec=3600 --setenv=MUD_DEPLOY_ROOT=<root> <RepoPath>/scripts/update-run.sh <branch> <stamp> <module:n | modules:a,b> <countdown> <hand-over-only list or ->`.
  An argv, never a shell string; the names pass the pattern again in `UpdateManager.ModulesComponent` (sorted, no duplicates, at most 20). The last argument names the targets whose deployed build already is the head's (status Deployed-not-running): the
  wrapper does not build those.
- **`GetUpdateStatus` additions.** `state` may be `partial` (a module update where some hand-overs failed); `component` is `module:<name>` or `modules:<a>,<b>`; `module_results[]` (`ModuleUpdateResult {name, state, step, message}`, alphabetical;
  `state` is `pending|built|running|ok|placed|failed|skipped`, `step` one of `check|build|verify|start-new|switch|stop-old|health`, `message` one filtered line of at most 200 characters), `current_module` and `current_step` (while core hands a module over).
  `phase` for a module operation is `check|build|verify|place|handover|health`. The module files (`module-update.json`, `module-handover.json`) must name the unit of the status file's operation, else they are ignored. The log tail is admin only (this call is).
- **`GetDeploymentStatus` additions** (modules only; empty or false for core, web and telnet): `repo_path` (`MUD.Modules.<X>`, empty for an orphan), `enabled`, `module` (`ModuleInfo` from the supervisor; not present when core has no record),
  `module_status` (`up_to_date|out_of_date|not_deployed|wrong_place|deployed_not_running|orphan|unknown`) and `update_needed`. `components[]` now also lists every module the supervisor knows.
- Tests: `MUD.Tests/ModuleUpdateTests.cs` (classification, the list, the files, the argv, both calls: target selection, audit first, lock, roles, name checks; the hand-over driver), `scripts/tests/update-module-test.sh` (the wrapper).
  Not verified: a real update on the live host.

## Deployment status (`GetDeploymentStatus`)

Read-only status of what runs, what is deployed and what the configured branch holds. Records and rules: `specs/DEPLOYMENT.md` "Deploy records and component deploys".
Logic: `MUD.Core/Administration/AdminApi.Deployment.cs` over `DeploymentStatusService` (`MUD.Core/Deployment/`). Touch points: `admin.proto`, `AdminApi.Deployment.cs`,
`AdminService.cs`, `AdminApi.WithDeploymentStatus` (called from `MUD.Main/Program.cs`), and the web client (`IDeploymentClient.GetDeploymentStatusAsync`, `GrpcDeploymentClient`, `FakeDeploymentClient`).
The Update page (card B) and the Modules page (card D) use it.

- **Role.** Creator or admin (like `ListModules`); a player gets `PermissionDenied`, a bad token `Unauthenticated`. The request is the token only. Nothing is audited or written (the first
  call may fetch into `repo-cache.git`, which is core's own cache).
- **`GetDeploymentStatus(TokenRequest) -> DeploymentStatusReply`**: `branch`, `head_commit` (full sha, empty when the repository was never read), `fetched_at`, `repo_error` (non-empty = the
  last fetch failed and everything is the last good data), `current_release`, `components[]` and `operations[]` (newest first, at most 20).
  `components[]` holds `core`, `web`, `telnet`, then every module found in the repo, in the manifest of `current` or in a running record, by name. Each has `name`, `kind` (`core|web|telnet|module`),
  `state` (`up_to_date|out_of_date|deployed_not_running|not_deployed|orphan|unknown`), `running {present, alive, branch, commit, release, started_at, pid}`,
  `deployed {present, branch, commit, source_tree, release, legacy}`, `head_source_tree`, `commits_behind` (-1 unknown), `changed_areas[]` (top-level folders and files) and `touches_own_paths`.
- Compare rule: core, web by commit; telnet and modules by source tree. See DEPLOYMENT.md for the states.
- **Results.** `OK` always when it could answer (an unreachable repository is `OK` with `repo_error` and `unknown` states). `REFUSED` with "Deployment status is not available on this host." when the
  host did not attach it; `FAILED` with the same sentence if building the answer threw (nothing else is put in the reply: no path, command, exception text or environment value).
- Tests: `MUD.Tests/DeploymentFoundationTests.cs` (roles, the full read path over a real temp repository and records, read-only check, unreachable repo, thrown inspector).

## Area export (`ExportArea`)

Logic: `MUD.Core/Administration/AdminApi.Export.cs` over `MUD.Core/Import/AreaExporter.cs` (the exporter behind the creator command `export area`).
Rules for the file: specs/ROOM_FILES.md section 4.1 "What an area export contains".

- **`ExportArea(ExportAreaRequest{token, area}) -> ExportAreaReply{found, yaml, room_count, errors[], notes[]}`**. Creator or admin; the token is
  re-checked on the game thread inside the call (same hop as the other room reads, so cached live rooms and the database agree: a room whose live
  copy is cached is read from the live room, the others from their stored document). **Read-only**: no audit row, nothing written, no file on the
  server (the in-game command is the one that writes `<content>/<prefix>.yaml`).
- `found=false` for an empty area, one that does not match the prefix grammar, or one with no rooms. `found=true` with `errors` and an empty `yaml`
  when the exporter refuses (for example a room with no long description): the messages are the ones the command prints. Success: `yaml`,
  `room_count`, no `errors`. The header name and description come from the area record (ROOM_FILES.md 4.1).
- **Size limit: 3 MB** (UTF-8 bytes of the YAML), below gRPC's default 4 MB message limit. A larger file is not returned; `errors` holds one line
  telling the owner to export by room range with the in-game `export` command, and `yaml` is empty.
- `notes` holds warnings that do not stop the export. When the area has generated rooms (stored provenance): `N rooms are generated. The file keeps
  their text as ordinary rooms without generator provenance; re-importing does not regenerate them.` (the exporter writes no room `x-gen`, so a
  re-import neither regenerates nor wipes them).
- Failures are the usual codes: bad or ended session `UNAUTHENTICATED`, a plain player `PERMISSION_DENIED`, the game thread not running the call
  or the store not readable `UNAVAILABLE` (a generic message; no stored values or exception text).
- Tests: `MUD.Tests/AreaExportRpcTests.cs` (header with and without a record, scope, no runtime state, round trip, every rpc branch and role).
- Not verified against a real MongoDB (none in the authoring sandbox); the tests use in-memory stores.

## Seed maps (`ListSeedMaps`, `GetSeedMap`, `CreateSeedMap`, `UpdateSeedMap`, `DeleteSeedMap`, `ValidateSeedMap`)

The generator's ASCII map files, stored in MongoDB so website edits survive a deploy (entity, seeding and the one map source: `specs/TERRAIN_GENERATORS.md` "Seed maps").
Logic: `MUD.Core/Administration/AdminApi.SeedMaps.cs`; repository `ISeedMapRepository` (`SeedMapRepository` in production, an in-memory fake in tests) in
`MUD.Core/Repositories/SeedMapRepository.cs`, entity `MUD.Core/Generation/SeedMap.cs`. Built from the Areas pattern (touch points: `admin.proto`, `AdminApi.SeedMaps.cs`, `AdminService.cs`, the `AdminApi` constructor
(`seedMaps`) and `World.CreateAdminApi`, and the web client `ISeedMapClient` / `GrpcSeedMapClient` / `FakeSeedMapClient`).

- **Roles.** All six calls: creator or admin (token checked per call). Create, update and delete run on the game thread via `Mutate`, audit first, entity `seed_map`,
  `entity_id` = the name. `ValidateSeedMap` and the reads write and audit nothing.
- **Contract.** `SeedMapRecord { name, area, yaml, version, source, width, height, room_count, legend[ {glyph, terrain, color} ], generated_count, updated_by, updated_at_unix }`
  (`area`, `version`, `source` are read-only: core fills them). `ListSeedMaps(ListSeedMapsRequest { token, area })` (ordered by name; empty `area` = all; **no yaml**;
  `generated_count` = rooms whose `gen.map` is the name, -1 when the area has too many rooms to count) -> `ListSeedMapsReply`. `GetSeedMap(SeedMapNameRequest) ->
  GetSeedMapReply { found, seed_map (with yaml), generated_keys (sorted, at most 200) }`. `CreateSeedMap` / `UpdateSeedMap(SaveSeedMapRequest { token, name, yaml }) -> SeedMapEditReply
  { result, problems[ {message, line} ], message, seed_map (without yaml) }`, `DeleteSeedMap(SeedMapNameRequest) -> SeedMapEditReply`.
  `ValidateSeedMap(ValidateSeedMapRequest { token, name, area, yaml }) -> ValidateSeedMapReply { valid, problems, warnings, room_count, prefix, preview, legend }`; `preview` is the grid as the
  generator trims it (rows joined by `\n`), `area` (optional) is the page's area and is checked against the prefix.
- **Validation** (create, update and validate, in this order): name `^[a-z0-9_]+$` at most 64; text at most 200 KB (`MaxYamlBytes`); then `MapGenerator.Generate(yaml, name, library)` with the
  current terrain library; its error messages are returned **verbatim** as `problems` (`line` is the number parsed out of a "line N" in the message, else 0); then the prefix must have an
  area record ("There is no area with that prefix. Create the area first.") and, on update, equal the record's area (an area change is not an operation, a rename is not an operation).
  Without a library, create and update answer `REFUSED` (a map that cannot be checked is not stored); `ValidateSeedMap` checks without the library and says so in `warnings`.
- **Results** (`SeedMapEditReply.result`; nothing is audited for a refusal or a no-change):

  | result | when |
  |---|---|
  | `OK` | written; `seed_map` is the record as stored (version 1 on create, +1 on update, `source` web) |
  | `NO_CHANGE` | update with text identical to the stored one (no bump) |
  | `INVALID` | name, size, generator errors (verbatim), unknown area, prefix differing from the record's area |
  | `NOT_FOUND` | update or delete of an unknown name (also when it vanished between the check and the write) |
  | `ALREADY_EXISTS` | create of a taken name (also on a race) |
  | `REFUSED` | delete while generated rooms exist (message: "2 generated rooms still exist from this seed map. Delete those rooms first. Nothing was changed."); or no store, area store or library |
  | `AUDIT_FAILED` | the audit rows could not be written; nothing changed |
  | `FAILED` | the database read or write failed (generic message, audit rows marked rejected) |

- **Audit.** Create: one `*create*` row, new = the document (yaml included). Update: a `yaml` row (old and new text) and a `version` row. Delete: one `*delete*` row, old = the whole document.
- **Reads** answer from the stored records; with no store the list is empty and `GetSeedMap` says not found; a database failure answers gRPC `Unavailable`.
- **Related changes.** `TerrainColor` gained `area` (the map's generator prefix); `ListTerrainColors` now reads the same source (collection first, files as fallback) and answers `Unavailable` on a database failure instead of an empty list.
  `RegenerateMap` / `RegenerateRooms` / `UpdateRooms` read the map text from the same source. The web client gained `RegenerateMapAsync(token, map, dryRun)` (the rpc already existed).
- **Web.** `ISeedMapClient` has `ListSeedMapsAsync(token, area?)`, `GetSeedMapAsync` (null for an unknown name), `CreateSeedMapAsync`, `UpdateSeedMapAsync`, `DeleteSeedMapAsync`, `ValidateSeedMapAsync`, `RegenerateMapAsync`;
  `FakeSeedMapClient` (MUD.Web.Tests) implements them (`AddSeedMap`, `SeedMapResult`, `ValidateResult`, `RegenMapResult`).
- **Not verified here:** `SeedMapRepository` and the startup seeding were not run against a real MongoDB (no database in the authoring sandbox); the fakes cover every branch.

## Wound types (`ListWoundTypes`, `GetWoundType`, `CreateWoundType`, `UpdateWoundType`, `DeleteWoundType`)

The wound library (`specs/WOUNDS.md` 7.1 and 8), card t_e6aa6b5c. Logic: `MUD.Core/Administration/AdminApi.WoundTypes.cs`; repository `IWoundTypeRepository`
(`WoundTypeRepository` in production, `FakeWoundTypeRepository` in tests), entity `MUD.Core/Wounds/WoundType.cs`. Touch points: `admin.proto`, `AdminApi.WoundTypes.cs`,
`AdminService.cs`, the `AdminApi` constructor (`woundTypes`, `woundLibrary`) and `World.CreateAdminApi`, and the web client `IWoundTypeClient` / `GrpcWoundTypeClient` / `FakeWoundTypeClient`.

- **Roles.** Every call needs a creator or admin (a player gets `Forbidden`, no session `Unauthenticated`). Writes go through `Mutate` (game thread) and are audited first, entity `wound_type`,
  `entity_id` = the id. The reads write and audit nothing.
- **Contract.** `WoundTypeRecord { id, name, health, fatigue, alacrity, duration, per_heartbeat, inflicted_actor, inflicted_target, inflicted_room, healed, version, damage_type }` (`damage_type = 13`, additive: a client that does not know it reads and sends an empty string, which an update refuses as `DamageType`)
  (`version` is read-only: 1 on create, +1 on every edit that changes something; empty `per_heartbeat` = none). `ListWoundTypes(TokenRequest) -> ListWoundTypesReply { wound_types }` (ordered by id),
  `GetWoundType(WoundTypeIdRequest { token, id }) -> GetWoundTypeReply { found, wound_type }`, `CreateWoundType` / `UpdateWoundType(SaveWoundTypeRequest { token, wound_type }) -> WoundTypeEditReply
  { result, errors[ {field, message} ], message, wound_type }`, `DeleteWoundType(WoundTypeIdRequest) -> WoundTypeEditReply`.
- **Rules (`INVALID`, fields named in `errors`).** `Id`: `^[a-z0-9_]+$`, at most 64. `Name`: required, at most 64. `DamageType` (card t_46fa41ca): required, trimmed and stored lower case, letters, digits and underscores, at most 30, no fixed list; the sentences are "The damage type is required.", "The damage type is at most 30 characters." and "The damage type may only use letters, digits and underscores."; an update that changes it audits the field `damageType`. `Health`, `Fatigue`, `Alacrity`: each -32768..32767. `Duration`: 1 or more.
  `PerHeartbeat`: when set, the id of another existing wound type (not the type itself). The texts are trimmed. An update never changes the id.
- **Results.** `OK`; `NO_CHANGE` (update with nothing changed; no audit, no write); `INVALID`; `NOT_FOUND` (update or delete of an unknown id); `ALREADY_EXISTS` (create of a taken id);
  `REFUSED` (delete of a type in use, the message names the users: "This wound type is still used by: item template t.sword, wound type nasty_slash. Nothing was changed.", users sorted;
  or no store); `AUDIT_FAILED`; `FAILED` (the database write failed; fixed message, no values).
- **Users of a type** are the other wound types whose `perHeartbeat` is the id and the item templates with a wound band naming it. Items already stored in rooms or on players are not scanned.
- **Audit.** Create: one `*create*` row, new = the document. Update: one row per changed field (`name`, `health`, `fatigue`, `alacrity`, `duration`, `perHeartbeat`, `messages`) and a `version` row. Delete: one `*delete*` row, old = the document.
- **Library refresh.** After a successful create, update or delete the game's `WoundLibrary` snapshot is refreshed, so the edit applies to the running game. A seeded default that was edited stays edited
  (`WoundTypeSeeder` inserts only ids that have no record).
- **Reads** answer from the stored records; with no store the list is empty and `GetWoundType` says not found; a database failure answers gRPC `Unavailable`.
- **Web.** `IWoundTypeClient` has `ListWoundTypesAsync(token)`, `GetWoundTypeAsync` (null for an unknown id), `CreateWoundTypeAsync`, `UpdateWoundTypeAsync`, `DeleteWoundTypeAsync`;
  `FakeWoundTypeClient` (MUD.Web.Tests) implements them (`AddWoundType`, `WoundTypeResult`, `WoundTypeMessage`, `WoundTypeErrors`).
- **Start-up backfill (card t_46fa41ca).** `WoundDamageTypeBackfill` runs after `WoundTypeSeeder`: it sets only `damageType` on stored wound types that have none, from the shipped `wound-types.json`, stamped `startup` (specs/WOUNDS.md 11c). One-time; a later card deletes it.
- **Not verified here:** `WoundTypeRepository` was not run against a real MongoDB (no database in the sandbox); the fake covers every branch. Nothing was run against a live game.

## Behavior catalogue (`ListBehaviors`)

Card t_76412a51; the model, sources and rules are in `specs/BEHAVIOR_CATALOGUE.md`. Logic: `MUD.Core/Administration/AdminApi.Behaviors.cs`. Five touch points:
`admin.proto` (`ListBehaviors`, `BehaviorEntry`, `BehaviorHookInfo`, `BehaviorConfigField`, `BehaviorUsage`, `BehaviorSourceInfo`, `BehaviorSourceState`), `AdminApi.Behaviors.cs`,
`AdminService.cs`, the `AdminApi` constructor (no new dependency: it uses the module control, the queries and the item template store it already has) and the web client
`IBehaviorClient.ListBehaviorsAsync`. `IRoomRepository.ListBehaviors()` (Mongo reads only `_id` and `behaviors`).

- **`ListBehaviors(TokenRequest) -> ListBehaviorsReply`**: creator or admin, read-only, no audit. `behaviors[]` are the entries (core first, then modules by name,
  then dormant), each with the authored metadata, `source` (`core`, `module:<name>`, `dormant`), `state` and `usage` (`room_count`, `item_template_count`, and at
  most 50 `room_keys` and 50 `item_template_ids`, ordinal order, the totals exact). `sources[]` lists core and every module the supervisor knows, so a module
  with no behaviors, or never described (`described` false), still shows. `usage_unavailable` is true when the stored rooms or templates could not be read.
- A (module, type) core ships cannot be shadowed by a module. `has_metadata` is false for a type a module named without describing it.
- All strings are length-capped (the limits in `BehaviorLimits`) and free of `<` and `>`. The catalogue is small (a few dozen entries), so there is no paging and
  no message cap beyond those limits.
- A module that is stopped keeps its last successful `--describe`: its behaviors show with the state `Stopped` or `Not started`, never as dormant.
- Tests: `MUD.Tests/BehaviorCatalogueTests.cs`, `ModuleSupervisorTests.cs`. Not verified here: `RoomRepository.ListBehaviors` (no MongoDB in the sandbox).

## Command catalogue (`ListCommands`)

Card t_f9ca1102; the rules are in `specs/COMMAND_CATALOGUE.md`. Logic: `MUD.Core/Administration/AdminApi.Commands.cs`. Touch points: `admin.proto` (`ListCommands`,
`ListCommandsReply`, `CommandSourceGroup`, `CommandEntry`, `CommandCategoryKind`; additive, no contract version bump), `AdminService.cs`, the web client `ICommandClient.ListCommandsAsync`, and one new optional
constructor parameter of `AdminApi`, `commands` (what `World` passes: every command of `AllCommands`).

- **`ListCommands(TokenRequest) -> ListCommandsReply`**: creator or admin, read-only, no audit. Runs on the game thread (the token check and the read in one hop), like the calls that read live world state.
- `sources[]`: the first is `core` (label "Built into the game", state `AVAILABLE`), then one per module the supervisor lists, by name, with the module's state (the `BehaviorSourceState` words of `ListBehaviors`). A module that provides no commands has an empty `commands`. A command that names a module the supervisor does not list gets a group of its own (state `UNSPECIFIED`) instead of being lost.
- `commands[]` (inside a source, by first keyword): `keywords` (all aliases, in the command's order), `category` (`DEFAULT`, `LEARNED`, `CREATOR`, `ADMIN`), `help_text` (as written, `\r\n` kept, cut at 4000 characters), `source_file` (repo-relative with `/`, empty when the command does not say or the path is not a safe relative one).
- Tests: `MUD.Tests/CommandCatalogueTests.cs`. Not verified here: the gRPC wire itself and a live module command (see COMMAND_CATALOGUE.md).

## Not verified here

NPC templates: `NpcTemplateRepository` (the collection, duplicate-key handling, the area filter, `CountDocuments`) and its wiring in `World.CreateAdminApi` were
not run against a database; the tests use an in-memory `INpcTemplateRepository`. No index is created (as for item templates).

Item templates: `ItemTemplateRepository` (the collection, duplicate-key handling on insert, the area filter) and its wiring in `World.CreateAdminApi`
were not run against a database; the tests use an in-memory `IItemTemplateRepository`. No unique or area index is created: `_id` is unique by Mongo,
and the area filter scans (the collection is small).

Areas: `AreaRepository` (the collection, duplicate-key handling on insert) and the real backfill on start in `World.CreateAdminApi` were not run
against a database; the tests use an in-memory `IAreaRepository`.

Terrain library: the terrain library repositories (collections, the multikey indexes, `$inc` of the version, duplicate-key handling) and the real seed-on-start path in `World.CreateAdminApi` were not run against a database; the library tests use in-memory repositories (`FakeLibraryStore`).

Room features: the Mongo write of the `Features` field through the persistence worker was not run against a database; the in-memory fake
stores the same `$set` document.

MongoDB is not available in the sandbox. The Mongo-backed `RoomRepository` and `PlayerRepository` listings and `AuditRepository` were not run against a database, and neither
was the persistence-worker path of a real room edit. Everything else is tested over in-memory fakes and over the real Kestrel host on a Unix
socket (`MUD.Tests/AdminApiTests.cs`, `AdminServiceHostTests.cs`).

## Open points for the owner

- Contract version: `ContractVersion.Current` stays 1. The note on that constant says to raise it with every `.proto` change, but the module
  tests use the literal 1 and `admin.proto` adds a service without touching the module wire. Raising it is a one-line change plus those tests.
- The poll is gone (card P6-5). A direct database edit made outside core is no longer noticed by a running core: a live room or player keeps
  its in-memory values until core restarts. This follows from D30 and from core being the only writer.
- No token file or `FrontEndHello` handshake guards `frontends.sock` yet. The socket is mode 0600 inside a 0700 directory, which is the same
  protection the module socket had before its token. The front-end token of D66 is card P7-1; the web card (P6-2) decides whether the web
  presents one earlier.

## Regen and update of generated rooms (`RegenerateMap`, `RegenerateRooms`, `UpdateRooms`)

Logic: `MUD.Core/Administration/AdminApi.Generation.cs` over `MUD.Core/Generation/GenerationService.cs` (shared with the creator commands `regen` and `update`). Design: specs/TERRAIN_GENERATORS.md section 9.

- **Roles.** Creator or admin; token re-checked per call; run on the game thread (so the repository write that refreshes live rooms is on the right thread).
- **Audit first.** One audit row per changed room (entity `room`, field `*regen*` or `*update*`, a short summary as the new value, not the old text), written before the room, marked applied or rejected after. If the rows cannot be written nothing is written (`AUDIT_FAILED`). `dry_run` writes and audits nothing.
- **Writes** go through the importer (`ReplaceGenerated` for regen; a features-only field write for update). The repository refreshes the cached live room from the stored one, so players in the room see the change at once.
- **Regen** replaces description, ALL features (hand-added too), properties and behaviors with the generator output; exits follow the map; items and occupants stay. Seed: the stored `gen.seed`, or `new_seed`. A room needs its map file (`<content>/maps/<gen.map>.map.yaml`) else `ROOM_GEN_MAP_NOT_FOUND`. A hand-authored room is `ROOM_GEN_NOT_GENERATED`; a room of another map at a map key is `ROOM_GEN_NOT_OWNED`.
- **Update** touches only features carrying a `templateId`: newer template -> rewritten (`FEATURE_UPDATED`); same -> `FEATURE_CURRENT`; template deleted -> `FEATURE_TEMPLATE_DELETED` (left as is); older template -> `FEATURE_NEWER_IN_ROOM`; a rename that would duplicate a short in the room -> `FEATURE_CONFLICT`. Description, provenance, exits, properties, behaviors and unreferenced features are never read for change.
- **Reply counts** `updated_count`, `unchanged_count`, `deleted_template_count`: for regen rooms replaced / unchanged; for update features updated / current / template deleted.
- `RoomDetail` gains `gen` (provenance) and `RoomFeature` gains `template_id`, `template_version` (read-only).
- **`ListTerrainColors(TokenRequest) -> TerrainColorsReply`** (creator or admin, read-only, no audit): legend colours for the website map view. One `TerrainColor {map, terrain, color}` per map file under `<content>/maps/*.map.yaml` and terrain whose legend entry has a valid `color: "#RRGGBB"` (upper case in the reply; the first colour of a terrain wins). The map name is the file name without `.map.yaml`, i.e. what `RoomGen.map` records. Read from the legend only (`MapGenerator.ReadLegendColors`), so a map with other errors still gives its colours; files that are not YAML maps give nothing. Empty when no content directory is configured. The colour never reaches room data.
- Not verified against a real MongoDB (none in the authoring sandbox); tests use in-memory fakes.

### World clock fields (card t_d74a4942, specs/WORLD_CLOCK.md)

Additive in `contracts/mud/admin.proto`; nothing existing changes.

- `RoomDetail` gains `night_description` (13), `outside` (14), `sunset_message` (15), `sunrise_message` (16); empty text means unset.
  `RoomFeature` gains `night_description` (10). `GetRoom`, `ListRooms` and every reply carry them.
- `RoomEditRequest` gains `optional night_description` (15), `optional outside` (16), `optional sunset_message` (17), `optional sunrise_message`
  (18). Each is applied only when the caller sent it (proto3 field presence): a caller that predates them leaves the stored value alone. An empty
  text clears; `outside` false clears the flag. `UpdateRoom` writes one audit row per changed field (`NightDescription`, `Outside`, `SunsetMessage`,
  `SunriseMessage`) and the live room changes at once. `CreateRoom` takes them too. The website always sends all four.
- Light level (card t_d61afc00, specs/ROOM_LIGHT.md): `RoomDetail.light` (17, `int32`, always sent, 120 when none is stored) and `RoomEditRequest.optional
  light` (19), applied only when sent. A value outside 0 to 255 is refused with field `Light` and `Light level must be a whole number from 0 to 255.`
  `UpdateRoom` writes one audit row `Light` when it changes; `CreateRoom` takes it too (120 when not sent).
- Room kind (card t_4a306a01, specs/ROOM_FILES.md section 4a): `RoomDetail.kind` (19, a string, `room`, `shop` or `bank`, always sent; a stored document with no discriminator is `room`) and `RoomEditRequest.optional kind` (22), applied only when sent. A word that is no kind is refused with field `Kind` (`The room type must be one of room, shop, bank.`); a `shop` sent with a kind other than `shop` is refused with field `Shop` (`Only a room of type shop has a shop.`). A caller that predates `kind` is read as before: `shop_set` with a shop makes the room a shop, `shop_set` without one makes it a plain room, and a request with neither leaves the kind alone. `CreateRoom` makes the class of the kind (a shop made with no `shop` part has the default percents 100 and 50 and no stock) and `MoveRoom` makes the same class under the new key. **Changing the kind of an existing room** makes a new room of the new class in place (its people, items and heartbeat entry follow), keeps every shared field and drops what only the old kind owns, and rewrites the whole stored document with the new class name; one audit row `kind` (old and new word), and the `shop` row when the shop part changes.
- Bank (card t_0217a307, specs/BANKS.md): `RoomDetail.bank` (20, `RoomBank { int64 vault_total; int32 accounts }`), present only for a bank (its presence is the bank flag), **read-only** (`UpdateRoom` ignores it). `kind` takes `bank`. `UpdateRoom` refuses changing a bank whose vault holds money to another kind with field `Kind` (`The vault holds 30 gold, so this bank cannot become a room of type shop.`) and writes nothing; an empty bank changes kind like a shop. `CreateRoom` with `bank` makes an empty bank; `MoveRoom` carries the vault and the balances.
- Shop (card t_f4484e07, specs/SHOPS.md): `RoomDetail.shop` (18, `RoomShop`), `RoomEditRequest.shop_set` (20) and `shop` (21), applied only when `shop_set` is true and the room is a shop; audit row `shop`; field errors on `Shop`. The shop is now the room itself (a `ShopRoom`), not a part of it; the wire shape is unchanged. `ItemTemplateRecord.value` (29, field error `Value`, audit row `value`). `PlayerDetail.coins` (13) and `UpdatePlayerRequest.optional coins` (13) (the former `gold`, renamed in card t_98f7aac0: the total of gold coins, replacing the purse contents), applied only when sent, field error `Coins`, audit row `coins`.
- `RoomFeature.night_description` travels with the feature list (`features_present`); empty clears it. A matched feature keeps its other stored data.
- Validation: the night description uses `RoomRules.CheckLong` when not empty (field `NightDescription`, a feature's `Features[i].NightDescription`
  with `CheckFeatureLong`), the sun messages `CheckFeatureOptionalText` (fields `SunsetMessage`, `SunriseMessage`), all after the normal text
  normalisation. The audit row for the Features list is the existing `Features` row.
- Not verified against a real MongoDB; tests use in-memory fakes.

### `BehaviorEntry.source_file` (card t_30857e54)

`string source_file = 16` on `BehaviorEntry`: the file that declares the behavior, relative to the repository root with `/` separators (`MUD.Core/Behaviors/Livings/BleedingBehavior.cs`). Optional and additive (a client built before it ignores it, an entry from an older module leaves it empty); empty for dormant entries; capped at 200 characters; core only forwards a module's value when it is a plain relative path. Captured at build time (see `specs/BEHAVIOR_CATALOGUE.md` "Source file"), never typed by hand.

## Claude usage (`GetClaudeUsage`)

Card t_65d91276. The Claude plan usage history for the Usage page (`/admin/usage`, specs/WEB.md "Usage page"). A cron script outside the repository (`~/.hermes/scripts/kanban_usage_gate.py`) samples the plan usage every 3 minutes and appends one line per sample to a
log file; core only **reads** that file. Core never calls the Claude usage endpoint, never holds the Claude login and never writes the file; the website never touches files. Logic: `MUD.Core/Administration/AdminApi.Usage.cs` over `MUD.Core/Usage/` (`IUsageLog`, `FileUsageLog`,
`UsageReport`, `UsageSample`). Touch points: `admin.proto` (`GetClaudeUsage`, `UsageRange`, `GetClaudeUsageRequest`, `ClaudeUsageReply`, `ClaudeUsageSeries`, `ClaudeUsagePoint`, `ClaudeUsageLimit`), `AdminApi.Usage.cs`, `AdminService.cs`, `AdminApi.WithUsageLog` (called from
`MUD.Main/Program.cs` with `FileUsageLog(WorldSettings:Usage:LogPath)`), and the web client (`IUsageClient.GetClaudeUsageAsync`, `GrpcUsageClient`, `FakeUsageClient`).

- **Role: admin only**, checked in `AdminApi` (a creator or player gets `PermissionDenied`, a bad token `Unauthenticated`) and again by the page's `AdminOnly` policy. The check runs before the file is touched. **Read-only and not audited**: it changes nothing and the log holds no secret (percentages only), so there is no audit row.
- **Configuration.** `WorldSettings:Usage:LogPath` (CONFIGURATION.md section 8); empty = not configured: the reply has `configured=false` and nothing else.
- **Log format** (one JSON object per line): `{"ts": <epoch seconds>, "pct": {"session": 3.0, "weekly_all": 67.0}}`. The keys under `pct` are data (whatever limit kinds the endpoint returned), not a fixed list. The log holds **no token counts and no cost**. Two optional fields were added later (card t_0e453b88), both written by the same cron script and absent on older lines: `"resets"`, an object kind -> ISO 8601 UTC reset time (`{"session": "2026-12-02T16:40:00.050220+00:00", "weekly_all": "2026-12-08T07:00:00.050252+00:00"}`; the `session` kind is the 5 hour window), and `"queue"`, an integer (Kanban cards in flight, running / ready / review / todo and not in the backlog tenant, plus cards created blocked that wait for the usage gate; cards parked by the backlog tenant or blocked by a worker for human input are not counted). A full line: `{"ts": 1796200000.1, "pct": {"session": 16.0, "weekly_all": 25.0}, "resets": {...}, "queue": 0}`.
- **Tolerant reading** (`FileUsageLog`, `UsageSample.TryParse`): a line that is not JSON, has no numeric `ts`, no `pct` object, or no numeric value is skipped; a non-numeric value under `pct` is dropped and the numeric ones kept; a half-written last line (the job appends while core reads) is skipped, never an error. `resets` and `queue` never make a line invalid: a missing or non-object `resets`, a reset time that is not a string or not a valid date, and a `queue` that is not a whole number of 0 or more (a string, a fraction, a negative, too big for 32 bits, null) are simply "not known" for that line; the other reset times of the line are kept. A time with no offset counts as UTC; a time with an offset is converted to epoch seconds. The file is opened with `FileShare.ReadWrite`.
  A missing file is configured-but-empty. Samples out of time order are sorted. **Bounded:** only the last 4 MB of the file and at most 20,000 lines are read (30 days at 3 minutes is about 14,400 lines); when the read starts inside the file, the cut first line is dropped. It reads on every call and keeps nothing (no cache: the file is small and the page asks once a minute).
- **`GetClaudeUsage(GetClaudeUsageRequest{token, range}) -> ClaudeUsageReply`.** `range` is `USAGE_RANGE_LAST_24_HOURS` (0, the default), `..._LAST_7_DAYS` or `..._LAST_30_DAYS`, counted back from core's clock. Reply: `result` (OK; FAILED with the fixed message "The usage log could not be read." when reading threw, nothing else
  in it), `configured`, `latest_ts` and `latest[]` (`{kind, percent}` of the newest sample of the WHOLE log, even when older than the range), `latest_age_seconds` (core's clock minus `latest_ts`, never negative; 0 with no sample), `series[]`, `first_ts` and `last_ts` (first and last sample inside the range; 0 when none) and `sample_count` (samples inside the range).
  **Reset times and queue count (additive, card t_0e453b88):** `latest[].reset_ts` (`double`, field 3 of `ClaudeUsageLimit`) is the reset time of that limit in epoch seconds, taken from the NEWEST sample of the whole log that has a valid reset time for that kind (so it can come from an older sample than `latest_ts`, and from outside the range); 0 when no sample has one (the page shows nothing). `queue_items` (`int32`, field 11) and `queue_known` (`bool`, field 12) come from the newest sample of the whole log that has a valid `queue`; `queue_known` is false and `queue_items` 0 when none has (zero is a real count only when `queue_known` is true). Nothing was renumbered or removed: a client built before these fields ignores them. The five touch points are `admin.proto` (the three fields), `UsageSample` / `UsageReport` / `FileUsageLog` (reading and the newest-sample rule), `AdminApi.Usage.cs` (`Map`), `UsageClient.cs` and `FakeUsageClient` (no change needed: they pass the reply through), and the page (`UsagePresenter`, `Usage.razor`).
  `series[]` has one entry per kind seen in the range, ordered by kind: `points[]` (`{ts, percent}`, time order, **at most 200**: the range is cut into 200 equal time buckets and each bucket keeps its HIGHEST value with that sample's time, so peaks survive), and `min`, `max`, `current` over **every** sample of the range, not only the kept points; `current` is the newest value of that kind in the range.
- **Percent values are not clamped in the reply**: a value over 100 stays as logged and shows as it is in the numbers; only the website's bar length and chart position are clamped to 0..100 for drawing.
- **No gate state** (`fail_streak`, `alerted`, `last_refresh_try`) is in the reply: the gate is not part of this repository.
- Tests: `MUD.Tests/UsageLogTests.cs` (parsing: garbage lines, partial last line, missing keys, extra kinds, out of order, empty and missing file, huge file bounded, file open for writing; range filtering, bucket maximum, series cap, stats, age; the rpc: roles, refusal before the read, range mapping, failure, the five touch points) and `MUD.Web.Tests/Components/Pages/UsagePageTests.cs`.
- Not verified here: the live log file and the live page (the tests use temp files and fakes). The new fields were read in the live log read-only to confirm the shape (lines with `resets` and `queue` are being written); the page was not opened against it.
