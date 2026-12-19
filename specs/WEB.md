# Web site (MUD.Web)

> **Cutover done (card t_2375c78f):** the site is a Blazor Server UI (.NET 8, interactive server rendering, Fluent UI) and the Razor Pages are gone.
> Design and per-page notes are in [WEB_BLAZOR.md](WEB_BLAZOR.md). The URLs below are unchanged. Behaviour differences, stated: a missing room, a refused role
> and an unreachable core are in-page views with HTTP 200 (not 404/403/503); notices no longer survive a hard reload (they were TempData); `/` and
> `/login` are static pages, everything else runs in one SignalR circuit. Where the text below names `Pages/*.cshtml` or a `*Model`, read the
> component in `Components/Pages/*.razor` and the `*Presenter` in `Pages/`.

ASP.NET Core (Blazor Server, net8.0) site for logging in with the same character
accounts the telnet game uses. It does not start the World or the telnet
server and does not reference MUD.Core. It is a client of core's Admin service on `frontends.sock` and has no
database access: `MongoDB.Driver` is not referenced by `MUD.Web` and no Mongo setting is read (core is the only process
that talks to MongoDB).

## Configuration

| Setting | Source | Default |
|---|---|---|
| Listen URL | env `MUD_WEB_URL` | `http://127.0.0.1:5080` |
| Core socket | env `MUD_FRONTENDS_SOCKET` (full path), else `MUD_RUN_DIRECTORY`, else `$XDG_RUNTIME_DIR/mud`, else `~/.local/share/mud/run`, plus `frontends.sock` | see left |
| Default room key | no longer read by the web; core reads `WorldSettings:StartRoomKey` for the room delete rule | none; when unset core refuses every room delete |

Run: `dotnet run --project MUD.Web` (core must be running for any page that needs it).

## Deployment

`scripts/deploy.sh` publishes the site into `web/` of each release and the systemd user unit
`planar-realms-web.service` runs it, reading only the optional `~/.config/mud/web.env`
(`MUD_WEB_URL`, `MUD_FRONTENDS_SOCKET`); the unit no longer reads `mongo.env`. Default bind is `127.0.0.1:5080`. Install steps and
rollback behaviour are in [DEPLOYMENT.md](DEPLOYMENT.md).

## Routes

| Route | Access | Behaviour |
|---|---|---|
| `/` | anyone | redirects to `/character` if signed in, else `/login` |
| `/login` | anyone | name + password form, antiforgery protected |
| `/logout` | POST only | antiforgery protected sign-out; GET just redirects |
| `/character` | signed in | the signed-in player's own details (name, role, race, gender, class, location, descriptions) from `GetOwnPlayer`; never another player, never a credential; core down shows the "not reachable" message |
| `/account/password` | signed in | change-password form (current, new, confirm), antiforgery protected; see below |
| `/creator/players` | `AdminOnly` | player list (see "Player pages") |
| `/creator/players/{nameKey}` | `AdminOnly` | player edit page (see "Player pages") |
| `/creator/behaviors` | `CreatorOrAdmin` | the behavior catalogue (see "Behaviors page") |
| `/creator/modules` | list: `CreatorOrAdmin`; update, start, stop, restart buttons and the log: admin only | the branch's modules with their deployment status and Update module / Update all modules (see "Modules page") |
| `/creator/terrain?area=&terrain=&tab=` | `CreatorOrAdmin` | terrain library by area and terrain type: dropdowns, collapsible sections (`tab` opens one), Delete (see "Terrain library pages") |
| `/creator/terrain/edit?kind=&id=&area=&terrain=` | `CreatorOrAdmin` | create or edit one library entity (see "Terrain library pages") |
| `/creator/world?area=&z=` | `CreatorOrAdmin` | the live room map of the game world (see "Room map"); `/creator/map` and `/creator/map/export` redirect here (308, query kept) |
| `/creator/areas` | `CreatorOrAdmin` | the areas hub: list, delete, and what each area contains (see "Areas page") |
| `/creator/areas/new`, `/creator/areas/edit?id=` | `CreatorOrAdmin` | new-area and edit-area pages with the pinned Save bar (see "Areas page") |
| `/creator/terrain-types?area=` | `CreatorOrAdmin` | the terrain types of one area with counts; New and Open (see "Areas page") |
| `/creator/seed-maps?area=` | `CreatorOrAdmin` | seed maps of one area: the list (see "Seed maps pages") |
| `/creator/seed-maps/edit?name=` or `?area=` | `CreatorOrAdmin` | one seed map (new or existing): YAML, Check/preview, generated rooms, delete |
| `/creator/seed-maps/download?name=` | `CreatorOrAdmin` | the saved seed map's YAML as the file `<name>.map.yaml` (endpoint, not a page) |
| `/creator/wound-types` | `CreatorOrAdmin` | the wound library: list with a live filter (see "Wound types pages") |
| `/creator/wound-types/edit?id=` | `CreatorOrAdmin` | one wound type (new without `id`): fields, per-heartbeat select, texts, delete |
| `/creator/items?area=` | `CreatorOrAdmin` | item templates grouped by area (with `area`: only that area), filter, delete (see "Item templates pages") |
| `/creator/items/edit?id=&area=` | `CreatorOrAdmin` | create or edit one item template (see "Item templates pages") |
| `/admin/update` | `AdminOnly` | the Update page: Update Core, Update Website, Branch, progress and the log tail (see "Update page") |
| `/admin/usage` | `AdminOnly` | the Claude usage page: Now bars, History charts, About (see "Usage page") |
| `/admin/style-guide` | `AdminOnly` | the Style guide page: every named element of the artwork, drawn with its name (see "Style guide page") |

The pull-out menu has four labelled sections, in this order: **Player** (every signed-in user): Change password, Character; **Creator** (the `CreatorOrAdmin` policy): Create room (`/creator`), Modules, World (`/creator/world`); **Areas** (`CreatorOrAdmin`): see "Areas menu section" below; **Admin** (admins only): Players, Style guide (`/admin/style-guide`), Update (`/admin/update`), Usage (`/admin/usage`). Within each fixed section the links are sorted by visible label, case-insensitive ordinal, in code (`NavMenu.Sorted`); the sections keep the order Player, Creator, Areas, Admin. A fixed section with no visible links is not rendered; the Areas section always is (its heading row shows even when core is down). Log out is a POST form after the sections. The Players link is shown to admins only, and the player pages and their core rpcs are admin only too (policy `AdminOnly`), so a creator who opens `/creator/players` by URL gets the access-denied page.

The owner calls the live room map of the game world **World** and the generator ASCII map files **Seed maps**; in the UI "map" no longer names the room map. The code and the generator specs keep their names (`MapGenerator`, genmap, `RegenerateMap`, `x-gen.map`, "map file"). RoomEdit shows the x-gen map as "seed map <name>".



## Create room page (`/creator`, room creation)

`/creator` is protected by the `CreatorOrAdmin` policy (admin implies creator). Anonymous users are
redirected to `/login`; signed-in players get a 403 page at `/access-denied` (no redirect loop).

- The form has fields named after `specs/ROOM_FILES.md`: `Key` (local room key), `Short`, `Long`,
  `Area` (area prefix), optional `X`/`Y`/`Z` (blank = unplaced, stored as null, never 0), up to 4
  exit rows `Dir` + `To` (target room key) and a "save exits to rooms that do not exist" checkbox. The Area field is a real
  `<select id="cr-area">` with a label, listing the area records (`ListAreas`, "prefix - Name"; none when core cannot answer) and shown BEFORE
  the room key. Picking an area shows its prefix as fixed text (`default.`, `#cr-prefix`, read with the field through `aria-describedby`)
  in front of the local key input `#cr-key`, so the key prefix and the area cannot disagree. A free-typed area is no longer possible; new
  areas are made on the Areas page.
- The stored room key is `<Area>.<Key>`. POST validates server side with antiforgery, then calls
  `IRoomCreationService.CreateAsync`. `RoomCreationService` checks the local key and area prefix with
  `MUD.Data.RoomRules`, then sends `CreateRoom` on the Admin service with the session token from the cookie. Core
  re-checks the caller's current role, validates the whole room with the same rules the area importer uses, audits it
  and inserts it; it never overwrites an existing room (`ALREADY_EXISTS`). On success the browser goes to
  `/creator/rooms/{key}`. Failures show fixed messages only; no submitted value or exception text is echoed. When core
  cannot be reached the page says so.

## Room key autocomplete (card t_6241b5a2)

Every FULL room key input on the website (the exit target on Create room and Room edit, and the new room's key on Create room) is the shared `RoomKeyInput`:
type one character and a list of at most 8 matching rooms appears (match on any part of the key or on the short description, key-prefix matches first; each row shows key, short description and area). Arrow keys, Enter, Escape and a tap select; a typed full key plus Enter works without choosing. Exit targets must be existing rooms: "No room has this key." shows on leaving the field or pressing Enter (core still validates on save; the "Save exits to rooms that do not exist" checkbox is the explicit override). The Create key is a new key: matching rooms in the chosen area are only a warning, "A room with this key already exists." shows for a taken key, and nothing is forced. The Move room local key stays a plain input with the area prefix beside it. The list comes from `ListRooms`, loaded once per circuit and again when the page loads (no rpc per keystroke). Design and numbers: `specs/WEB_BLAZOR.md` Appendix H.

## Room edit page (`/creator/rooms/{key}`)

Implements `specs/WEB_EDITING.md` for rooms. Policy `CreatorOrAdmin`; reached by clicking a room on the map.

- Edits `Short`, `Long`, `X`, `Y`, `Z` and the exit list. `Area` is shown read-only: it must equal the key's prefix, and keys cannot be renamed. The key is read-only and comes from the route only
  (it is not a bound form field). Blank X/Y/Z is saved as null (unplaced), never 0. Exit rows are added and removed
  with buttons (server round trip, no JavaScript); reverse-exit creation is not included.
- Validation is `MUD.Data.RoomRules`, shared with the importer (`MUD.Core` consumes it too): key and area patterns,
  short 100 / long 4000 characters, no control characters, direction letters and spaces (max 32), no duplicate
  direction. Exits must point at an existing room; otherwise the page asks for the confirmation checkbox
  (dangling exit). At most 32 exit rows.
- Save (card P6-3, `specs/ADMIN_API.md`): the page loads the room with `GetRoom` and saves with `UpdateRoom`, sending the
  whole form and the session token. Core re-checks the caller's current role, validates, diffs the form against the
  live room, writes one audit row per changed field (audit first) and applies the change to the live room on the game
  thread. The reply carries the room as it is now, which the page shows. The web holds no `Rev`, no allow-list and no
  Mongo access for rooms.
- Move: a second form on the page gives the room a new key (`<area prefix>.<local key>`; the area is a real `<select id="re-newarea">` of the area records, preselected to the room's current one, and its prefix is shown as fixed text `#re-newprefix` before the local key input `#re-newlocal`; the room's own area `#re-area` above is plain text) through the Admin
  `MoveRoom` call. Core inserts the room under the new key, deletes the old one, repoints exits in other rooms and players'
  stored locations, keeps occupants inside, and audits a `Key` change. Refused for the default room and for a key that
  already exists.
- Features: a Features fieldset below Exits (card "Website: features editor"). Per feature: short, look text (the `long` field,
  textarea, labelled "Look text (shown when a player looks at it)" with a helper line saying the room line is the separate sentence added to
  the room description; there is no Detail field any more, and an old saved draft that still has one is ignored), room line, handles, adjectives, plurals (each one text field, words separated by commas or spaces, stated on the page), and Move up,
  Move down and Remove buttons; Add feature adds an empty row. These are form round trips (handlers `AddFeature`, `RemoveFeature`,
  `MoveFeatureUp`, `MoveFeatureDown`, no write, no JavaScript); at most 64 rows. The same Save sends the whole list in the same `UpdateRoom`
  call with `features_present` true (an empty list removes all Features). Core's field errors (`Features[i].*`, duplicate short) are shown
  in the page's error summary, prefixed "Feature N:" (1-based). Behavior and component config is not in the contract: core keeps it for a
  feature whose short is unchanged (`specs/ADMIN_API.md`), so the page shows one general note that renaming or removing a feature drops it
  (it cannot mark individual rows, because `RoomFeature` does not say which have behavior).
- Link Adjacent Rooms (card "Website: 'Link Adjacent Rooms' button on the room edit page"): a button in the Exits section. A click
  ADDS exit rows to the form and writes nothing: no confirm, no new rpc, no `UpdateRoom`. The user reviews the rows (each is marked
  "New, not saved yet") and presses Save room; the normal `UpdateRoom` path validates and audits them then. The rule: rooms in the same
  area (null area = ""), placed, at the same Z (null = 0), one step away in one of the **8 compass directions** (north = +Y, east = +X, as
  `RoomMapLayout`), for each direction this room has no exit with in the current form (any spelling the map knows, so `n` blocks
  `north`; includes rows typed or added but not saved). **Up and down are intentionally excluded**, whatever rooms lie above or below. An
  existing row is never changed, whatever it points at. Two rooms on the same coordinates add nothing for that direction and show a
  warning naming them. One-way: neighbours are never edited. Rooms come from the `RoomDirectory` list the key inputs already use (no
  per-click rpc beyond a first read if it is not loaded). The status line ("Added N exits to the form: north -> key, ... Save to apply."
  or "No adjacent rooms to link.") is `aria-live`. Unsaved added rows are kept in the browser draft like any other exit edit and are lost
  on reload unless the draft is restored. The 32-row form limit applies; extra exits are reported, not added.
- Save pinned, Back at the bottom (cards "Website: room edit Save at the bottom ..." and "Website: terrain page as collapsible sections, pinned
  Save bar ..."): the page content ends with a full-width `Back to the world` link (`#re-back`, in the page flow, not pinned). The primary
  `Save room` button (`#re-save`) is the shared **pinned Save bar** (`PinnedSave`, `.mud-pinbar`): fixed to the bottom of the viewport, as wide as the
  content column, full width, 44px, disabled while a write runs, last in the page. The form has `id="re-form"` and holds only Basics, Exits and Features; the Save button is
  outside it and joins it with `form="re-form"` (no script; Enter in a form text field still submits through it).
  Back goes to `WebRoutes.MapFor(<area>, <Z>, center: <room key>)` with the area and Z the room has as loaded or last saved (not unsaved form
  edits; a null Z is level 0, as `RoomMapLayout.LevelOf`); a room with no area goes to the bare map. Centering on the room is an addition so
  the user lands where they were. Leaving with unsaved changes just leaves (the browser draft keeps them). The link in the room-not-found view
  is unchanged (bare map).
- Save, then the map: when Save succeeds (including "Nothing was changed.") the draft is removed, the saved text is set as a notice and the
  page goes to the map of the room's saved area and level (the Z may have just changed), centred on it, as the Create room flow does but
  without the word "Created" (the map shows the notice once through `NoticeService`). A problem keeps the user on the page with the sections
  opened as before. Move, Delete, Regen and Update behave as before.
- The room's own area (`#re-area`) is plain text ("prefix - Name"), not an input. No text box chooses an existing area anywhere; the only
  free-text area field is the new area's prefix on the Areas page.
- Collapsible sections (card "Website: collapsible sections on the room edit page"): every section (Basics, Exits, Features, Behaviors,
  Generated room when present, Move room, Delete) is a native `<details>` whose `<summary>` holds the section's `<h2>` (44px target, chevron,
  focus ring, palette variables only; no script). Basics starts open, all others closed. Collapsing is display only: the fields stay in the page
  and the whole form is still sent on Save. A save, move, delete, regen or update that fails opens the section that holds the problem (by core's
  field name) and Basics, and the section of the action that failed.
- Behaviors (editable since card t_970c5e48, see "Behaviors editor" below; the paragraph that follows describes the original read-only list, kept for the search entries, which stay read-only): a "Behaviors" section after the form, from `RoomDetail.behaviors` and
  `searches` (`specs/ADMIN_API.md`). Each room-level behavior in stored order is a card with hook, module, type, priority and a collapsed
  "Config" block with the config as indented JSON. A "Search" subsection appears only when the
  room has search entries. Each entry shows a one-line summary first (e.g. "Typing `search floor` records the discovery 'hidden_button' for the player (once per player)."), then id, target, refresh in readable units (10 minutes; the raw ms in the title attribute and a muted note), the Reward row only when there is an item reward (short description), and, when the entry has a discovery, its id, found message and already-found message ("(default text)" when empty). Read-only; search entries are not listed elsewhere (the room list has no natural place for them). Empty: "No behaviors attached." A core that sends neither (older) gives the empty state and the page works as
  before. A help line says behaviors are managed with the in-game `behavior` creator command (`behavior here list|add|remove`, see
  `BehaviorCommand`) or the `behaviors:` list of the area file. No controls: Save, Regen, Update, Move and Delete never send them
  (`RoomEditRequest` has no such field; core ignores them on update).
- Last write wins (D30): there is no revision, no hidden `Rev` field and no conflict page. Two edits in a row both
  apply; the audit rows hold the previous value of every changed field.
- Core's answers map to fixed page messages: `OK` (saved), `NO_CHANGE`, `INVALID` (core's field errors are shown and the
  user's input stays in the form), `NOT_FOUND` (404 page), `AUDIT_FAILED`, `FORBIDDEN`, anything else a generic
  failure. A token core no longer accepts, or a role that was lowered since the request was authorised, shows the
  "not allowed" message (403 page for a read). When core cannot be reached the page says so (503 for a read).
- Regen and Update (generated rooms only): when `RoomDetail.gen` is set the page shows a "Generated room" block (map and terrain) with
  two more POST forms, each with an antiforgery token (so the page has five forms: save, move, regen, update, delete; the last four have
  an `action`). Handlers `Regen` (`RegenerateRooms`) and `Update` (`UpdateRooms`), each for the route's one room key only; nothing is bound
  from the form, and provenance is read-only (`GenMap`, `GenTerrain` are not bound). Regen's form asks `confirm(...)` in the browser first
  (`RoomEditModel.RegenWarning`: it replaces description, ALL features including hand-added ones, and properties; hand edits are lost; exits
  and occupants stay). There is no lock. Update touches only features made from a library template whose template is newer, never the
  description. The result is a notice with core's counts: regen "N room replaced, M unchanged"; update "N features updated, M already current,
  K whose template was deleted (left as they are)". A room that is not generated shows a fixed error; `REFUSED` (no library), `AUDIT_FAILED`,
  `FORBIDDEN` and failures show fixed messages (core's text and errors are never echoed); core down is 503, a refused token 403. The page then
  reloads the room from core. The confirm is a browser nicety; core is the authority.
- Delete: the page has a delete button (`DeleteRoom`). Core refuses to delete the default room
  (`WorldSettings:StartRoomKey`, which core reads from its own configuration; the web no longer reads it) and refuses when
  the room has no usable exit and the default room does not exist; the page shows core's fixed sentence. Exits in other
  rooms that point at the deleted room are removed by core and audited, and core moves everything inside the room.
- Re-import caveat: `local_modified` is NOT built (owner decision). A later area re-import can overwrite web
  edits of an imported room. The audit rows hold the previous values of every field, so a lost edit can be
  recovered from the audit log.

### Game side

Room edits made on this page change the live room in core at once (`AdminApi`). There is no poll: `RoomWebSync`,
`Room.ApplyWebEdit` and `Room.Rev` were removed in card P6-5, and so was the stored `Rev` read (D30).

### Not run

No MongoDB in the build sandbox: nothing here was run against a mongod, and no live browser session against a running
core was done. The pages are tested over the per-area fakes, the real clients over a Unix socket against a stand-in
Admin service, and (in `MUD.Tests`, card P6-1) core's `AdminApi` over in-memory fakes.

## Player pages (`/creator/players`, `/creator/players/{nameKey}`)

Implements `specs/WEB_EDITING.md` section 15 for players. Policy `AdminOnly` (`WebPolicies.AdminOnly`: authenticated and role claim Admin; anonymous -> `/login`, plain player
or creator -> `/access-denied`). Owner decision: creators have no access to the player pages or to the player rpcs. The web cannot create, delete or rename players. Both pages call core's Admin service (`ListPlayers`,
`GetPlayer`, `UpdatePlayer`, see `specs/ADMIN_API.md`) with the cookie token; the web reads and writes no player or audit data itself.

- List: name, race, class, gender, current location, role (Player/Creator/Admin), online and status (Active/Retired).
  Sortable by name (A-Z / Z-A), case-insensitive substring filter on the name (cut to 64 characters here), 50 per page; core filters,
  sorts and pages. The name filter is live (see WEB_BLAZOR.md "Live filters"): it applies as you type, one core call per settled value, and keeps the sort. "Online" always reads `unknown`: the list reply carries no online flag.
- Edit: `ShortDescription`, `LongDescription`, `Race`, `Gender`, `Class` (free text, max 32 characters, no control
  characters, no fixed vocabulary; descriptions follow the room rules), `Retired`, and the role. `CurrentLocationId` is NOT
  editable (owner decision Q12). The name key comes from the route only. There is no password, name, inventory or
  equipment field in the contract's player messages or on the page model.
- Authority is core's: it re-reads the editor's CURRENT role on every call (D31). Only an Admin may edit players, and an Admin may edit any
  player, Admins and themselves included.
  Only an Admin may change roles (nobody grants a role above their own) or retire/un-retire another player. A last-Admin check
  refuses lowering the only Admin. The page only hides controls the editor may not use (`PlayerRules`); core re-checks every change
  and answers with a result (`Ok`, `NoChange`, `Invalid` with field messages, `Forbidden`, `LastAdmin`, `AuditFailed`, `NotFound`, `Failed`).
- Last write wins (D30): no revision number, no conflict page. Core writes one audit row per changed field, audit first, and refuses
  the edit if the rows cannot be written (D34: web and creator edits are audited, module changes are not).
- Retirement: a retired character cannot log in on the web or on telnet. An Admin can retire any player of lower role and only an
  Admin can reverse it. Retiring ends that player's web sessions and an online player is told and disconnected by core.
  A player retiring themselves has no control yet, neither on the web nor in-game; that is a separate backlog card.
- Core down: the pages show a fixed "not reachable" message (503). A refused token or role shows a fixed "not allowed" message (403).

### Not run (players)

No MongoDB in the build sandbox: core's Mongo-backed player list, field update and audit store were not exercised against a mongod,
and no signed-in browser render against a running core was done. The pages are tested over the per-area fakes; core's rules over
in-memory fakes (`MUD.Tests/AdminApiTests.cs`).

## Room map, called World in the UI (`/creator/world`)

Map of the rooms, protected by `CreatorOrAdmin` (anonymous -> `/login`, plain
player -> `/access-denied`). Rooms come from `ListRooms` on the Admin service (via `IRoomClient`, with the session token),
mapped to `RoomRecord`; only definition fields are used (short description, area, `X`, `Y`, `Z`, exits). A coordinate
absent in the message is unplaced, never 0. The page does not reference MUD.Core. **The page is no longer purely read-only:** the line
end clicks and the gray link arrow (below) write one exit through the audited `UpdateRoom`, so they need the same authorisation as editing
a room (`CreatorOrAdmin`) and run on the interactive circuit like the other edit pages (antiforgery and circuit rules unchanged). Every
other control on the map only navigates.

**Line ends** (`MapLine.Ends`, revised by the map-lines card; the black x of the earlier arrows card is retired). Each line between two
placed rooms has two ends, one at each room, and each end acts on the exit that leads TO the room at that end:
- End with an arrowhead (that exit exists): a click REMOVES it. Example: study (top) and hall (bottom) joined by a two-way line: clicking
  the arrowhead at the study end removes hall -> study and keeps study -> hall; the line then has an arrowhead only at the hall end.
- End without an arrowhead (that exit does not exist): a click ADDS it, from the other room, named by the direction from the other room to
  this one (the full-word opposite of the existing exit's direction). Clicking the plain end at the study restores hall -> study.
- Both removed: the line disappears and the gray arrows appear in that direction on both rooms.
- The two halves are separate click zones split at the midpoint (butt ends, so they never overlap); they sit under the arrows and room
  squares, which win any overlap. The zone is an invisible stroke at least 44 CSS px wide across the line at any zoom (`--map-hit-w`, set
  by `roommap.js`); along the line it is short when zoomed out, which is accepted. Each zone is `role="button"`, focusable, with
  `aria-label` "Remove exit <dir> from <short> to <short>" or "Add exit ...", a visible focus ring, Enter/Space. A drag, pan or pinch that
  starts on a zone never fires its click (`roommap.js`: 6px threshold, `dragMoved`, a click right after a drag is swallowed).
- Dashed warning (mismatch) lines have no zones: removing or adding there is ambiguous (use the edit page). Stubs are not removable
  from the map either (use the edit page).
- **Removal just removes**: no confirm dialog, no undo, and whatever other properties an exit may have in future go with it. The page shows
  the fixed notice "Removed exit <name> from <room> to <room>" (adds: "Added exit ..."). The audit rows core writes through `UpdateRoom`
  are the record; nothing else is added.
- Write path (`CreatorMapPresenter.ApplyAsync`, one path for add and remove, line ends and gray link arrows): `GetRoom` the room that OWNS
  the exit just before writing; remove exactly one exit (match on name AND target) or add exactly one; send the whole form through
  `UpdateRoom` so core diffs and audits only that exit. One exit per click; the room at the other end is never touched. Fixed messages: exit
  gone or room gone, or core `Refused`/`NotFound`/`NoChange` -> "The exit or the room changed in the meantime..."; add where the direction
  (under any alias) now has an exit -> "That direction is no longer free..." and nothing is overwritten; `Invalid` -> fixed text (core's text
  is not echoed); `Forbidden` or a refused session -> "You are not allowed to edit rooms."; `AuditFailed`; core unavailable. The map is then
  redrawn from core. While a write is in flight the page passes `Busy` to the map: zones and arrows are disabled (`aria-disabled`,
  `pointer-events: none`, dimmed), so a double tap cannot send two writes.

**Expansion arrows** (`MapArrow`, built by `RoomMapLayout`; palette variables only: black = `--mud-text`, gray = `--mud-muted`):
- Every room gets eight compass arrows (north, northeast, east, southeast, south, southwest, west, northwest) in the gap just outside its
  side or corner, shifted along the edge so the line or stub stays visible. They are SVG triangles (`RoomMapLayout.ArrowPath`, rotated per
  direction), as big as a line's arrowhead (`ArrowSize` = 16 SVG units across; the `#arrow` marker is derived from the same constant), not
  font glyphs. Each has an `aria-label` and a visible focus ring; the hit area is an invisible circle kept at least 44 CSS px across by
  `roommap.js` at any zoom.
- **No duplicate arrows**: a compass exit that is drawn as a line between two placed rooms gets NO arrow; the line's arrowheads are the
  only arrows for linked rooms (mismatch lines too).
- **Black arrow**: only for a stub exit (target off the grid, on another level or area, unplaced, or missing): the way to navigate there.
  It goes to the target's edit page when the target is on this level (or unplaced), else to the map of the target's area and level
  (`&center=<key>`); a target room that does not exist leaves the arrow unlinked.
- **Gray arrow, room there (link)**: no exit that way, and a placed room of the same area and level at the adjacent coordinates. A click
  ADDS one exit from this room to that room (direction name = the arrow's direction, same write path as the line ends); the other end is
  then a plain line end that makes it two-way. `aria-label` "Link <dir> to <short>"; still gray (only the label/tooltip differ).
- **Gray arrow, no room there**: links to `/creator?area=&x=&y=&z=` with the origin's area, X/Y plus the direction offset (north = +Y,
  east = +X) and the same Z. No exit is prefilled and nothing is linked back; nothing is created until the form is saved. `aria-label`
  "Add room <dir> of <short>".
- A room elsewhere (off the grid, other level or area) with a one-way exit into this room is a stub on its own map; nothing is offered on
  this side. (The old black x rule (b) is gone.)
- **Up and down** arrows sit inside the box (up top-left, down bottom-right; black when the room has such an exit), the same 16-unit triangles (up points up, down points down); the top edge of the up triangle may touch the first title line by about 2 units, nothing else is covered. They only switch the
  map level, never create or write an exit: black = level (and area) of the target room, gray = Z+1 / Z-1 of the same area. The link carries
  `gx`/`gy` (the origin X,Y); if the destination level has no room there, a dashed ghost square "No room here" with a "Create room here"
  link (prefilled area, X, Y, Z) is drawn; the ghost is display only. The Level dropdown includes a level reached this way even with no
  rooms. These replace the old up/down badges; named non-compass exits keep their badge.
- **After Create room** saves (every creation) the browser goes to `/creator/world?area=&z=&center=<key>&created=1`: the new room is centred
  by `roommap.js` and outlined until the next touch or key press, with the notice "Created <key>" and an "Edit room" link. A room without
  X and Y has no level in the link; the notice says it is not on the grid and is in the Unplaced list.
- Create room reads `area`, `x`, `y`, `z` from the query string (area only if it is an existing area). If core
cannot be reached the page shows a fixed message instead of a map; a token core refuses goes to `/access-denied`.
Query string: `?area=<prefix>&z=<level>` (defaults to the first area and level 0), driven by the Area and Level selectors. The Area select
(`#map-area`) lists the area records (`ListAreas`, "prefix - Name") plus any room area that has no record, so an area with no rooms yet
appears (its map is empty); when core cannot list the records the rooms alone give the list.

- Layout lives in `RoomMapLayout` (pure; returns rects, polylines with arrowhead flags, stubs, badges,
  mismatches and the unplaced list). The page renders it as inline SVG, no JavaScript or external requests.
- Orientation per ROOM_FILES.md section 10: +x east, +y north, +z up. NORTH IS UP: screen y = -Y.
- Each placed room (X and Y set, Z defaults to level 0) is a square showing its short description and key.
  Clicking it goes to `/creator/rooms/{key}` (the room edit page, below).
- Compass exits (`north/n`, `northeast/ne`, `east/e`, `southeast/se`, `south/s`, `southwest/sw`,
  `west/w`, `northwest/nw`) are lines from the matching side or corner, with an arrowhead at the
  destination. An exit A->B plus a compass exit B->A in the opposite direction is one two-way line
  (arrowheads at both ends); otherwise it is a one-way line with one arrowhead.
- If the destination's coordinates disagree with the exit direction, the line is dashed in the warning
  colour and listed under the map as a mismatch. Coordinates never create movement; exits are the truth.
- Non-compass exits (e.g. `enter hut`) cannot be placed on the grid: they appear as badges
  on the square (the exit name) with the destination key. `up`/`down` are the arrows inside the square (above).
- A compass exit to a missing room, another area, another level or an unplaced room is a short stub with
  the target key as a label (red when the room does not exist).
- Rooms in the area with null X or Y are listed in the Unplaced panel and are still clickable.
- The nav shows a "World" link (`/creator/world`) under the same policy as the `/creator` link. The old `/creator/map` and `/creator/map/export` answer 308 to the new paths with the query string kept (`LegacyRedirects`).
- **Export YAML.** A button beside the area and level dropdowns (a plain link, so it works without JavaScript; 44px high, palette variables
  only; under the dropdowns on a phone, beside them from 600px). It downloads `<area>.yaml` for the selected area's WHOLE state (every level,
  every room including unplaced ones; rooms only, no floor items or creatures). Its tooltip shows the area's room count from the area record.
  Help line under it: "Exports every room of this area as an area file (rooms, exits, features, searches). Items on the floor and creatures
  are not included." (A search reward is part of a room's definition and is exported.) The link goes to the plain GET endpoint
  `/creator/world/export?area=<prefix>`: `CreatorOrAdmin` policy with the session cookie (anonymous -> login redirect, plain player -> 403), calls
  core's `ExportArea` (read-only, so no antiforgery), answers `text/yaml; charset=utf-8` with `Content-Disposition: attachment` and
  `Cache-Control: no-store`. The file name is the area prefix and nothing else: anything that does not match the area prefix grammar is refused
  before core is called. On exporter errors, an unknown or empty area, core unavailable or refused, nothing is downloaded: the endpoint redirects
  to `/creator/world?area=<prefix>&export=<kind>&errors=<n>&e=<line>...` and the page shows fixed text for the kind plus at most the first 5 error
  lines and the count. Generated-room notes are not shown after a download (the browser leaves the page as it is); the core note is in the reply.
- **Generated rooms are coloured by terrain.** A room with provenance (`RoomDetail.gen`: map and terrain) is filled with the `color` of its
  terrain from the legend of its map file (`MapRect` carries `GenMap`/`GenTerrain`; `CreatorMapModel.FillFor` picks the fill). The colours
  come from core's `ListTerrainColors` (creator or admin; reads `<content>/maps/*.map.yaml` legends through `MapGenerator.ReadLegendColors`;
  nothing is stored). They are asked for only when the level shows a generated room. A colour is used only when it is exactly `#RRGGBB`
  (the value ends up in an SVG attribute). Generated room with no colour for its terrain, or colours unavailable (core down, refused):
  neutral grey `#d6d3d1`; the map still renders. Rooms without provenance keep the plain `#f5f5f4` fill, so authored maps look as before.
  The terrain shows in the room's hover title. Colour is a hint, never the only signal: the terrain is also in the title text.

## Password change (`/account/password`)

- Anonymous users are redirected to `/login`. The nav shows a "Change password" link when signed in.
- POST (antiforgery) fields: `Current`, `New`, `Confirm`. Rules match the game's `chpwd`: 6 to 64
  characters, no control characters, new must equal confirm and differ from current
  (`PlayerAccounts.ValidatePassword` in core; the web's duplicate `PasswordRules` and its parity test were removed).
- The change is made by core (`ChangePassword` on the Admin service, sent with the session token). Core checks the
  current password first. Wrong current shows one generic error and counts toward the page's own limit (`LoginThrottle`,
  per IP, plus the 500 ms delay); a locked-out IP sees the same error and core is not asked.
- Core stores the new password through the player. Still plaintext (see the caveat below). The session stays signed in; a
  confirmation is shown.
- Game side: a player online in the game holds a cached `Player`. `Player.Save` and `chpwd` re-read the stored
  `Password` first and adopt it if it differs, so a later game save never writes back an older password.

## Modules page (`/creator/modules`)

**Card D of the deploy series replaced the table below with a list driven by the repository** (the older description follows it, kept for the Start/Stop/Restart rules, which did not change).

Built (`Components/Pages/Modules.razor`, `ModulesPresenter`, `UpdateProgress`). Policy `CreatorOrAdmin`. Backend: `specs/ADMIN_API.md` "Module updates" and "Deployment status"; the page reaches it
through `IDeploymentClient` and `IModuleClient` (`GetDeploymentStatusAsync` for everyone, `GetUpdateStatusAsync`, `StartModuleUpdateAsync`, `StartModulesUpdateAllAsync`, `StartModuleAsync`, `StopModuleAsync`, `RestartModuleAsync` for admins).

- **The list is the branch.** One entry per module that exists in the CURRENT STATE of the configured branch (core's repository inspector), merged with what core's supervisor knows about it, plus modules
  core or the disk has that the branch no longer has (shown as orphans). Sorted by name. A module added to the branch appears as "Not deployed" with no restart; a removed one becomes "Not in the repo (orphan)"; a
  rename is both (the new name not deployed, the old one an orphan).
- **Header**: branch (and "config default" / "set on the website"), the head's short sha and subject, "fetched <time>", and an error line (`repo_error`) when the last fetch failed; the entries then show the last good
  data with the note "The repository could not be reached; this is the last data that was read." The head is read when the page opens and every 60 s while it is open and nothing runs (core fetches; the page only reads).
- **Entry** (`<details class="mud-section mud-collapse mud-module">`, arrow at the left, then the name and a state badge on the first line; open by default when it needs an update or is being updated): repo path
  (`MUD.Modules.<X>` or "not in the branch"), Enabled / Not enabled (`ModuleHost:EnabledModules`), the run state with `[+]`/`[-]` (core's state words, or "Not started by core" when it has no record), version, Required /
  Optional, last failure, and **Deployment** in words: *In place and up to date* | *Out of date* (with deployed and head short shas, commits behind and the changed paths) | *Not deployed* | *Wrong place* (a folder that
  is not `modules/<name>/<name>`, or no execute bit) | *Deployed, not running the deployed build* | *Not in the repo (orphan)* | *Unknown* (the repository was never reachable). Meaning and compare rule: DEPLOYMENT.md "Module updates".
- **Update module** (admin only; `mud-btn mud-btn-danger mud-btn-block`, `data-mutating`): shown when the status is Out of date, Not deployed or Deployed-not-running; asks first (`ConfirmDialog`); disabled while ANY
  operation runs (also a core or website update, and a second click: core's lock refuses it too). **Update all modules** (admin only, full width, at the top of the list): the label carries the count ("Update all modules (3)", only the
  modules that need it), and with nothing to do it is disabled and says "All modules are up to date". Both send nothing but the module name / nothing at all; core works the targets out from a fresh fetch.
- **In progress.** While an operation names a module its entry shows the badge "Updating", the phase list (`.mud-phases`: check, build, verify, place release, start new, switch, stop old, health check, the current one with
  `aria-current="step"`), "Updating for 1 min 05 s" and a link to the log (admin only). A box "Update" at the top shows the operation line ("Updating 3 modules: handing over desert: switch (1 of 3 modules)"), the overall
  phase list, the per-module results and the log tail. Start, Stop and Restart of a module being updated are disabled; the other modules keep theirs. A failure shows "Failed at <step>: <log line>. The old build keeps serving."
  A module that is not enabled shows "Deployed; not enabled, not started." The end state `partial` shows each module's result ("Updated", "Deployed; not enabled, not started.", "Failed at switch: ...").
- **Banner and resume.** The admin banner (UpdateBanner) shows module operations on every page ("Updating module desert: building...") with a link to this page. Polling is every 3 s while an operation runs; the page keeps the last
  good data when core cannot be reached (the world restarted, the circuit dropped), says so, keeps polling, and a new circuit rebuilds everything from core's files.
- **Creators** read the list and the deployment status; they get no update button, no Start/Stop/Restart and no log, and their circuit never asks for the update status. Core refuses non-admins on both update calls.
- Tests: `MUD.Web.Tests/ModulesPageTests.cs` (list, statuses, every phase and failing step, not-enabled, partial, disabled buttons, admin vs creator, polling, circuit loss and resume, banner, markup rules).
  Not verified: a real update on the live host (see DEPLOYMENT.md "Module updates").

### Older description (before card D; Start, Stop and Restart behave as described here)

- Table columns: name (with "(folder missing)" when core says so), version ("unknown" if empty), status text (the run state in words),
  Running / Not running (words with a `[+]`/`[-]` prefix, never colour alone), Required / Optional, and core's last-failure text.
- Admins also get an Actions column: **Stop** when the module is running, **Start** when it is not, and **Restart** always. Required modules
  get all of them too; the Required column tells the admin which are required. Creators see the list only. The buttons are three
  POST forms per row (handlers `Start`, `Stop`, `Restart`), each with an antiforgery token and the module name in a hidden field. Core
  re-checks the role on every call, so a forged POST from a creator is refused (403 page).
- The calls only queue the request on core's supervisor. A handler stores core's message (or a fixed default) in `TempData["Notice"]` and
  redirects back to the list; the GET reads it null-safely. Restart's default notice says it starts a new instance before it stops the old
  one. Result branches: `OK`, `NO_CHANGE`, `NOT_FOUND`, `REFUSED` show the notice (core's wording for a refusal); `FORBIDDEN` and other
  results show a fixed message.
- Core unavailable shows the usual "game is not reachable" message with a 503; a refused session shows a 403 message.
- Manual refresh only (a Refresh link); no auto refresh, no JavaScript, no CDN. All text is Razor-encoded.
- Tests: `MUD.Web.Tests/ModulesPageTests.cs`, over `FakeModuleClient` and `FakeDeploymentClient` (`AddModule`, `ModuleStarts`, `ModuleStops`, `ModuleRestarts`).

**Module log (card t_595d243b).** Each module entry has a second collapsible section, `Log` (`<details class="mud-section mud-collapse mud-modlog" id="mod-modlog-<name>">`, arrow at the left), closed at first and loading nothing until it is opened. The update run's own
log section, inside the Update box, is now labelled `Update log` so the two cannot be mixed up. An open Log shows: a note that core keeps the log in memory only and starts it empty when core restarts; the last 200 lines in a monospace box that
scrolls inside itself (`.mud-modlog-lines`, `overflow-y: auto`, lines wrap, so the page never scrolls sideways at 360px); each line as a small source label (`out`, `err`, `core`), the UTC time of day and the text, printed as plain text; error
lines (`err`, and any line containing `exception`, `fail`, `refused` or `not granted`, any case) in the palette's error colour (`.mud-error`); a full-width `Show more` (only when older lines exist; it asks for 200 more of the newest lines);
and a full-width `Refresh`. While at least one Log is open and the browser tab is visible (`document.visibilityState`, read through `window.mudPage` in `app.js`) the page asks core every 3 s for the lines after the last id it has and appends
them; collapsing the last open Log stops the timer. A core that cannot be reached, a refusal or an unknown module shows a notice inside that section and leaves the lines already shown; the rest of the page is untouched.
Backend: ADMIN_API.md "Module log" (`GetModuleLog`, creator or admin, read-only). Logic: `ModuleLogView` (one per module, held by `ModulesPresenter.LogOf`), the page's toggle/timer code in `Modules.razor`.

## Areas page (`/creator/areas`)

Built (`Components/Pages/AreaList.razor`, `AreaListPresenter`). Policy `CreatorOrAdmin`; the heading of the Areas menu section links here. Everything goes
through `IAreaClient` (`ListAreas`, `CreateArea`, `UpdateArea`, `DeleteArea`; backend in `specs/ADMIN_API.md` "Areas"). An area is an
organisational label for the back end that usually lines up with a region of the game: prefix (its id), name, short description.

- **Hub**: the page lists what an area contains TODAY, as links with counts: rooms (`ListAreas` room count, links to `/creator/world?area=<prefix>`), terrain types
  (`ListTerrainTypes`, links to `/creator/terrain?area=<prefix>`) and item templates (`ListItemTemplates`, links to `/creator/items?area=<prefix>`, which lists only
  that area's group and has a "Show all areas" link). No new rpc: the three lists are already available. A count that could not be loaded shows "?" instead of a
  wrong 0. NPC templates (`ListNpcTemplates`) are a fourth link with a count; it goes to `/creator/npcs?area=<prefix>`. Terrain types link to `/creator/terrain-types?area=<prefix>`; seed maps show "N seed maps" (the count from `ListSeedMaps`) and link to `/creator/seed-maps?area=<prefix>`. The hub has no inline form: a full-width "New area" link goes to `/creator/areas/new`, each row's Edit is a link to `/creator/areas/edit?id=<prefix>`, Delete stays a button with `ConfirmDialog` (core's refusal text verbatim) and tells the menu to reload.
- **New and edit pages**: `/creator/areas/new` (typed prefix, name, short description; same validators and messages as before) and `/creator/areas/edit?id=` (read-only prefix; the presenter writes the loaded id). Each has the pinned Save bar, a full-width "Back to areas" link and no Cancel button. Success goes to the hub with the notice ("Area created." / "Area saved." / "Nothing was changed.") and refreshes the menu list; a problem stays on the page with core's messages and the input. An unknown or missing id on the edit page says "That area does not exist." with the back link. The edit page also carries what belongs to the area: collapsed sections (count in the summary) for item templates, NPC templates, terrain types, seed maps and rooms (first 100 keys, then "and N more"), each with links to its entries, a full-width button to the area's list page and one to create a new entry prefilled with the area; a group that cannot be loaded says so without breaking the page. The side menu links each area to this page. Saving any record (item template, terrain entry, player, area, seed map, room) returns to its parent list with the notice, not to the edit page.
- **Area-scoped list pages** (the four menu links; each shows "Area: <name>" with an "All areas" link, or an "Unknown area" notice with a back link and HTTP 200): items (`/creator/items?area=`, the existing page: only that group, New prefilled with the area); NPC templates (`/creator/npcs?area=`: only that group, with Edit links and New prefilled with the area); terrain types (`/creator/terrain-types?area=`: one card per type with id, name, description and the fragment, feature template and phrase counts, "Open <id>" to `/creator/terrain?area=&terrain=<id>` and a full-width "New terrain type" to `/creator/terrain?area=&new=1`, which opens that section; the terrain page ends in a full-width "Back to the terrain types" link); seed maps (`/creator/seed-maps?area=`, the library: see "Seed maps pages").
- **List**: one row per area (prefix, name, description, room count, the contents links), sorted by prefix, as a table from 600px and the same rows as stacked cards
  below (CSS shows one of them). Help text under the heading says the prefix is fixed once created and that renaming an area means moving its rooms.
- **New area / Edit**: one form on each page (prefix typed for a new area, `#ar-id`; name `#ar-name`, required, 100 characters; short description
  `#ar-desc`, optional, 200 characters). On edit the prefix is read-only and the presenter writes the original id, so only name and description
  can change. Core validates and answers per field; the page shows core's messages and keeps the input.
- **Delete**: Delete asks first in `ConfirmDialog` ("Delete this area? Rooms must be moved out of it first. (prefix)"). Core refuses while rooms use
  the area; the page shows core's message, which names the count, and keeps the row.
- Palette variables only, 44px targets (shared `.mud-btn` / `.mud-field` rules), no horizontal scroll at 360px (cards under 600px).
- Tests: `MUD.Web.Tests/AreaWebTests.cs` (gRPC client over a socket, fake client, presenter branches, rendered pages).

## Item templates pages (`/creator/items`, `/creator/items/edit`)

Built (`Components/Pages/ItemTemplateList.razor`, `ItemTemplateEdit.razor`, `ItemTemplateListPresenter`, `ItemTemplateEditPresenter`). Policy
`CreatorOrAdmin`; Creator menu section, "Items", after Areas. Everything goes through the per-area clients (`IItemTemplateClient`, `IAreaClient`) (backend in `specs/ADMIN_API.md` "Item templates",
the entity in `specs/ITEM_TEMPLATES.md`).

- **List** (`/creator/items`): one native `<details>` per area, in prefix order, collapsed by default (open while a filter is applied). The summary
  (44px) shows the area name, its prefix and a count of the templates; inside are the area's description, one card per template (short, id, handles,
  version, Edit, Delete), and "New item in <prefix>" (opens the edit page with that area chosen). An area without templates is listed with
  count 0. A template whose area has no record gets a group named by its prefix. `#it-filter` is a live filter, applied as you type with no rpc (id, short, handles and adjectives,
  case-insensitive); areas with no match are hidden. Delete asks first in `ConfirmDialog`; core's refusal message is shown and the row stays.
- **Edit** (`/creator/items/edit`): new: `#it-area` dropdown of the area records (required), then the fixed prefix (`#it-prefix`, `.mud-keyrow`) and
  the local key `#it-local`; the full id is built from the two. Existing: the id and area are read-only and the page shows the version and what
  saving does to it. Fields: short `#it-short`, long `#it-long`, handles / adjectives / plurals (one text box each, comma or space separated, a
  null-safe list on the wire), component data `#it-components` (a JSON object, optional) and a Behaviors section (native `<details>`, one fieldset per
  entry: hook with a datalist of the known hooks, module, type, priority, config JSON; Add and Remove buttons). JSON that does not parse is reported
  by the page and nothing is sent; every other rule is core's and its messages are shown as they come, with the input kept. Core owns the version.
  The terrain editor has no list input component (its handles and adjectives are plain text boxes), so the same comma-or-space text box is reused.
- **Used by** (`#it-refs`, an existing template only, read-only): a summary (`#it-refs-summary`, "N search rewards use this template; M hold an
  older version."), then one card per stored copy (`.mud-refs`): the room (linked to its edit page), the search entry id and the version copied,
  with "older than the template's version V" on a stale one. It explains that copies are made at import and that refreshing them is not available
  yet (re-import the area file). No button or input. If the read fails the section shows `#it-refs-error` and the rest of the page still works.
  Delete on the list shows core's refusal ("still used by N search rewards") and keeps the row.
- **Preview** (`#it-preview`, updates as you type): the short description, the long description, and "A player can type: ..." built from the handles
  alone and each adjective in front of each handle (at most 12, then "..."); with no handle it says a player cannot name the item.
- Palette variables only, 44px targets (shared rules), no horizontal scroll at 360px (cards, wrapping text, `min-width: 0`). `.mud-itemgroup*` and
  `.mud-code` and `.mud-refs` in `mobile.css`.
- Tests: `MUD.Web.Tests/Components/Pages/ItemTemplate{Client,Presenter,PageRender}Tests.cs` (gRPC client over a socket, fake client, both presenters, rendered pages). Not verified: the layout
  at 360px in a real browser.

## NPC templates page (`/creator/npcs`)

The list (`Components/Pages/NpcTemplateList.razor`, `NpcTemplateListPresenter`); the editor is the next section. Policy `CreatorOrAdmin` (a plain player gets the access-denied page,
an anonymous visitor the login page); reached from each area's "NPC Templates" link in the Areas menu section (`?area=<prefix>` limits the list to that area). Entity, deliberate gaps and open
questions: `specs/NPC_TEMPLATES.md`; backend: `specs/ADMIN_API.md` "NPC templates".

- Heading "NPC templates"; after a save the notice of the edit page ("NPC template created." / "NPC template saved.", `#npc-notice`, shown once).
- List from `ListAreas` and `ListNpcTemplates`, so stored templates are visible: a count (`#npc-count`, "N NPC templates"), an empty state
  ("There are no NPC templates yet.") and one native `<details>` per area, in prefix order, collapsed, with the area name, prefix and count in the summary
  (44px), the area description, and one card per template (short, id, version). An area without templates says so; a template whose area has no record gets
  a group named by its prefix.
- Each template card has an **Edit** link (`/creator/npcs/edit?id=<id>`, `WebRoutes.NpcTemplateEdit`) and each area group a **New NPC template in <area>** link (`/creator/npcs/edit?area=<prefix>`). No delete control and no filter (the `DeleteNpcTemplate` rpc exists and is tested; a delete button is not built: not asked).
- A load failure shows the fixed error (unavailable, forbidden, failed).

## NPC template edit page (`/creator/npcs/edit`)

`Components/Pages/NpcTemplateEdit.razor`, `NpcTemplateEditPresenter` (card t_81fa50ab; **chosen: the owner asked for "only fields the NPC template already has"**, so no other field). Policy `CreatorOrAdmin`. Query `?id=<id>` edits, `?area=<prefix>` starts a new template in that area, neither starts a new one. Built like the item template editor and following the owner UI rules (specs/WEB_BLAZOR.md Website UI guidelines): phone first, 44px targets, one pinned full-width Save bar (`#npc-save`, form `#npc-form`) as the last thing on the page, no Cancel (a full-width "Back to the NPC templates" link `#npc-back` above the bar), every button alone on its line full width, page parts are `<details class="mud-section mud-collapse">` with the arrow at the left, native selects.

- New: area select `#npc-area` and key `#npc-local` with the fixed prefix `#npc-prefix`; edit: the id is read-only (`#npc-id`), with the area and version. Fields: short `#npc-short`, long `#npc-long`, handles, adjectives, plurals (comma or space separated).
- **Stats** section (closed unless a problem is shown): `#npc-maxhealth`, `-maxstamina`, `-maxalacrity`, `-experience`, `-strength`, `-dexterity`, `-intelligence`, `-wisdom`, `-constitution`, `-charisma`, number inputs; empty = not set (not sent; 0 is a value).
- Inside the Stats section (so it opens when core refuses the stance): **Starting stance**, one native select `#npc-stance` with the options dodge, parry, block (the label is the plain words "Starting stance"; dodge is selected when the template has none, and saving dodge stores nothing). Not in this page: editing a player's stance.
- **Innate weapons (N)** section (`<details id="npc-innate-section">`, closed when the template has none, open when it has some or a problem is shown): one card per weapon (`#npc-innate-<i>`) with name `-name` and a damage select `-damage` (piercing, slashing, cleaving, blunt), then its wound bands exactly as the weapon wound bands editor of the item template (body part select incl. `any`, first roll, last roll, wound type select from the wound library, "Remove band N", "Add wound band" `#npc-innate-<i>-wound-add`; the same `WoundBandRow`), "Remove weapon N" and an "Add innate weapon" button `#npc-innate-add`. None listed = the default fist and foot (the section says so).
- Save: the presenter checks what it can say better (numbers, a weapon needs a name and a damage, a band's rolls 0-100 and first not above last; shown on the row with the weapon and band numbered); core judges everything again (`InvalidReply` fields shown as "Field: message"). A good save sets the notice and goes to **that area's NPC list** (`/creator/npcs?area=<area>`), not back to the edit page; a failed one stays with the input. `NoChange` stays with "Nothing was changed.".
- An unknown id says "That NPC template does not exist." with the back link; a core that is down or refuses shows the fixed sentences of the list.
- The list's `Areas` page group (`/creator/areas/edit`) links each NPC template to this page and offers "New NPC template" prefilled with the area (the old stub line is gone).
- Palette variables only (the shared `.mud-itemgroup*`, `.mud-cardlist`, `.mud-facts` rules), no horizontal scroll at 360px.
- Tests: `MUD.Web.Tests/NpcTemplateWebTests.cs`. Not verified: the layout at 360px in a real browser.

## Terrain library pages (`/creator/terrain`, `/creator/terrain/edit`)

Built (`Components/Pages/TerrainList.razor`, `TerrainEdit.razor`, `TerrainListPresenter`, `TerrainEditPresenter`, helpers in `Pages/TerrainLibrary.cs`). Policy `CreatorOrAdmin`. Everything goes through
`ITerrainLibraryClient` (the Create/Update/Delete/List/Get calls for fragments, feature templates and neighbour phrases; backend in
`specs/ADMIN_API.md` and `specs/TERRAIN_GENERATORS.md` sections 6 and 11). Core validates every write and owns the feature version.

- **List** (`?area=&terrain=&tab=&q=&tag=`, the query string is the only state, so links and the Back button work): at the top an **Area** dropdown (`#tl-area`,
  native select, from `ListAreas`) and BENEATH it a **Terrain type** dropdown (`#tl-terrain`) that lists only the chosen area's terrain types (`ListTerrainTypes(area)`).
  Choosing another area drops the terrain, so the page picks the first terrain type of that area (or none); a terrain that is not in the chosen area is ignored.
  With no area chosen only the area dropdown is shown (the last choice is NOT remembered). Below the dropdowns and the live filters (`#tl-text` on id and the entry's own words,
  `#tl-tag` on tags; no submit; they narrow all three sections at once) come native `<details>` sections, heading inside the `<summary>`, in this order:
  **Terrain type** (`#tl-type`, open by default), **Fragments (n)**, **Feature templates (n)**, **Neighbour phrases (n)** (closed) and **New terrain type** (`#tl-newtype`, closed,
  open when the area has no terrain type; then the Terrain type and entry sections are not shown). The tabs, the `Show` select and the "Showing:" line are gone.
  While a text or tag filter is active the counts read "shown of total" (`Fragments (3 of 13)`) so matches in a closed section are visible; sections are never auto-opened.
  Each entry section has a full-width "New fragment / feature template / neighbour phrase" link (`#tl-fragments-new` etc.) that carries the area and terrain to the edit page, and
  the rows of that kind only (table from 600px, stacked cards below) with Edit and Delete sharing the row; Delete asks through `ConfirmDialog`. The `tab` query parameter
  (`fragment`, `feature`, `phrase`) means "open this section on load"; it is still accepted and written by links back from the entry edit page. Empty states: no areas, no area chosen,
  "No terrain types yet" (an area without terrain types, with the New terrain type section open), "No <kind> for this terrain type." per section.
- **Terrain types** (same page): the **Terrain type** section is always there for the current terrain type (no Edit button): the id read-only (`#tt-id`), name `#tt-name` and description
  `#tt-desc` editable (form `#tl-type-form`, saved through `UpdateTerrainType`, name and description only; the presenter writes the current id), and the danger Delete (`#tl-deltype`, full width,
  inside the section) with `ConfirmDialog`. The page's one pinned Save bar targets this form. A not-yet-saved edit lives in the page state; leaving the page drops it (no Cancel).
  The **New terrain type** section (id local part `#tn-local` typed, the area is the chosen one, so the id sent is `<area>.<local>`; name `#tn-name`; description `#tn-desc`) has its own full-width
  Save (`#tl-newtype-save`) inside the section, not in the pinned bar. **New mode**: opened with `?new=1` and no `terrain` named (the types list's New button), the page is only the heading,
  the Area dropdown and the open New terrain type form: no Terrain type dropdown, no filters or entry count, none of the type sections, and the page's one pinned Save bar
  (`#tl-newtype-pinsave`) submits the new form (its in-section Save is then not rendered). After a successful save the page goes to the new type (`?area=&terrain=<area>.<local>`, no `new`), as before.
  `?new=1` with a terrain named is the normal page with the New section open; an area with no terrain types shows the same form. Core's refusal message to a delete (it names how many entries still use the type) is shown verbatim. The local-part box has a suggestion list of the legend template
  names of the area's map file that are not terrain types yet (`ListTerrainColors`, map name = area prefix; any failure just means no suggestions).
- **Edit/create**: `kind` (`fragment`, `feature`, `phrase`) and `id` come from the query string only; no id means create. The form never
  binds the kind or the stored id, so a form cannot redirect a write to another entity. The form shows an **Area** dropdown (`#te-area`) and beneath it the
  **Terrain type** dropdown (`#te-terrain`, required) of that area; for a new entry both are pre-filled from `?area=&terrain=` (the list page's choice), for an existing entry
  from the stored terrain. Changing the terrain moves the entry; choosing another area moves to its first terrain type and drops a phrase's neighbour that is not in the area.
  A phrase's **Neighbour terrain** (`#te-neighbor`) is a dropdown of the SAME area's terrain types. A stored terrain (or neighbour) whose terrain type no longer exists
  is shown as "(missing: <id>)"; saving is refused (nothing is sent) until a valid one is chosen. There is no multi-select, no empty-list warning and no "empty = unused" text.
  Lists (tags, handles, adjectives) are comma or space separated.
- Feature templates show the stored version and "saving a change ... raises the version from N to N+1" (core decides; weight, chance,
  terrain and tags edits do not bump it). The template form has one look-text field, `Long` (`#te-long`, labelled "Look text (shown when a player
  looks at it)"); the former Detail field is gone.
- **Preview**: a phrase is previewed with `{dir}` filled in ("north"); a feature shows its room line (or short). This is a text preview of the
  entered values only. **No sample-room render for a chosen terrain**: the admin API has no such call (a dry-run generate of one cell would need a
  new rpc), so it is not built.
- Result handling: `OK` redirects to the edit page with `TempData["Notice"] = "Saved."` (read null-safely); `NO_CHANGE`, `INVALID` (core's
  field errors in the validation summary, form values kept), `ALREADY_EXISTS`, `NOT_FOUND` (404), `REFUSED`, `AUDIT_FAILED`, `FORBIDDEN` and
  other failures show fixed sentences. Core unavailable is a 503 message and a refused session a 403 message.
- Tests: `MUD.Web.Tests/BlazorTerrainTests.cs` (presenters) and `TerrainHierarchyPageTests.cs` (rendered pages, the grep that no trace of the retired terrains multi-select remains), over `FakeTerrainLibraryClient` and `FakeAreaClient` (`FakeCore` for the pages).

## Auth model

Accounts and sign-in go through core's Admin service on `frontends.sock` (card P6-2; contract
`contracts/mud/admin.proto`, behaviour in [ADMIN_API.md](ADMIN_API.md)). The web no longer reads the `player`
collection for sign-in and holds no password or role of its own.

- the per-area client interfaces (`MUD.Web/Services/<Area>Client.cs`; `Grpc<Area>Client` in production, `Fake<Area>Client` in tests; WEB_BLAZOR.md 4.1b) wrap the
  calls the pages need: `WebAuthenticate`, `Logout`, `GetSession`, `ChangePassword`, and for rooms `ListRooms`,
  `GetRoom`, `CreateRoom`, `UpdateRoom`, `DeleteRoom`. Room calls throw `CoreRefusedException` when core answers
  Unauthenticated or PermissionDenied and `CoreUnavailableException` when core cannot answer. The socket is
  `$MUD_RUN_DIRECTORY/frontends.sock`, else `$XDG_RUNTIME_DIR/mud/frontends.sock`, else
  `~/.local/share/mud/run/frontends.sock` (the same rule as core); env `MUD_FRONTENDS_SOCKET` overrides the full path.
- Login posts name, password and the browser address to core. Core checks the password and the retirement flag
  and applies the login throttle shared with telnet (D43), then returns an opaque session token. The page
  shows one generic message for bad credentials and for a throttled address, the retired message for a retired
  character (only after the password was right), and a "not reachable" message when core cannot be asked.
- The cookie `mud.session` holds only that token: HttpOnly, SameSite=Lax, Secure when the request is HTTPS, no
  expiry (a browser-session cookie). Core ends the session on logout, retire, demote and restart (D31), so a
  stale cookie is simply anonymous and is removed.
- On every request `SessionAuthenticationHandler` asks core `GetSession` for the player name and CURRENT role and
  builds the claims from the answer (`Name`, `Role` = Player/Creator/Admin). A demotion or retirement therefore
  applies on the next request. If core cannot be reached the request is anonymous and the cookie is kept.
- `IAccountService.GetByName` answers from those claims for the signed-in player only; the room, map and player pages call
  core with the token instead.
- Policy `CreatorOrAdmin` requires role Creator or Admin.
- Throttling of sign-in is core's (D43). The password page keeps its own small per-IP limit
  (5 failures in 5 minutes, 500 ms delay; in memory) in the web until core throttles password changes too.
- No token or handshake guards `frontends.sock` yet (see ADMIN_API.md, open points; the front-end token is P7-1).
- No page shows game output yet, so the markup-to-HTML converter of D28 is not built in this card.

## Caveat: plaintext passwords

Player passwords are stored and compared in plaintext by the game today, and the web login
inherits that. Over plain HTTP the password also crosses the network unencrypted, so keep the
site bound to localhost until HTTPS/a reverse proxy exists. Password hashing needs a migration that
also changes the telnet game; it is out of scope here.

## Tests

`MUD.Web.Tests` (xunit) uses the per-area fakes for the account, room, map and player pages (plus tests of the real client
over a Unix socket); no Mongo needed, and a test checks that the web assembly references no MongoDB assembly. Not run here: a browser
sign-in against a live core (needs MongoDB). CI builds and tests `MUD.sln`, which includes both projects.

## Seeding

`scripts/seed-admin.sh` creates (or repairs) an admin character in the local MongoDB so the same
login works for telnet and the web. Defaults: name `maurlorn`, password `moocow`.

    scripts/seed-admin.sh
    MUD_SEED_NAME=someone MUD_SEED_PASSWORD=secret scripts/seed-admin.sh

- Connection: `MUD_MONGO_URI` from the environment, else from `~/.config/mud/mongo.env`. It is never
  printed. Uses `mongosh` if installed, otherwise the legacy `mongo` shell.
- Other overrides: `MUD_SEED_DATABASE` (default `testmud`), `MUD_SEED_START_ROOM` (default
  `WorldSettings:StartRoomKey` from `MUD.Main/appsettings.json`; only used for a new character).
- Idempotent. If no player with that `NameKey` exists, a full `Player` document is inserted (string `_id`,
  `PlayerName`, `NameKey` = lowercase name, `Password`, `Race` human, `CurrentLocationId`, the embedded
  `roles` document `{ creator: true, admin: true, currentDirectory: null }`, D45). If it exists, only the password
  and `roles.creator` / `roles.admin` are ensured (`$set`); nothing else is reset.
- It ensures the unique index `NameKey_unique` on `player` (same definition as the game's
  `CreateUniqueStringIndex`: unique, partial on string `NameKey`).
- MongoDB is schemaless: the `player` collection and that index are all the website needs. No other
  collections are required at this stage.
- The password is stored in plaintext because the game stores and compares plaintext today.

## Seed maps pages

Seed maps are the generator's ASCII map files (`specs/TERRAIN_GENERATORS.md` "Seed maps"), stored in MongoDB; the pages replace the stub of the worldnav card.
Policy `CreatorOrAdmin`; all data through `ISeedMapClient` (`ListSeedMaps`, `GetSeedMap`, `CreateSeedMap`, `UpdateSeedMap`, `DeleteSeedMap`, `ValidateSeedMap`, `RegenerateMap`).

- **List** `/creator/seed-maps?area=<prefix>` (`SeedMapList.razor`, `SeedMapListPresenter`): "Area: <name>" with the "All areas" link (or the "Unknown area" notice, HTTP 200),
  a full-width "New seed map" button (`#sm-new`, to `/creator/seed-maps/edit?area=<prefix>`), a count, and one card per map of the area: name, version, source ("file (not edited yet)" or "web"),
  grid size with room count, generated rooms, a collapsible legend (glyph, colour swatch, terrain; a colour reaches the `style` attribute only when it is exactly `#RRGGBB`) and "Open <name>" (to
  `/creator/seed-maps/edit?name=<name>&area=<prefix>`). A notice set by the edit page is shown once.
- **Upload** (list page, known area only): a full-width **Upload a .map.yaml file** button (`#sm-upload-label`, a `label.mud-btn.mud-btn-block.mud-upload` around an invisible `InputFile` `#sm-upload`, `accept=".yaml"`) under New seed map. The map is named from the file (`<name>.map.yaml`, suffix case-insensitive; the name is trimmed and core's name rules apply). `SeedMapListPresenter.UploadAsync`: a file over 200 KB, a name not ending in `.map.yaml` or text that is not UTF-8 is refused with one plain sentence before any core call; otherwise `ValidateSeedMap` runs for the page's area (so a generator prefix that differs from the area is refused with core's message), then `CreateSeedMap`, then the page opens the new map on its edit page. Problems are listed inline under the button (`#sm-upload-problems`, "Line N: ..." when named), other failures as a sentence (`#sm-upload-error`), core's messages verbatim. Nothing is saved on any failure.
- **Edit** `/creator/seed-maps/edit?name=<name>` (existing) or `?area=<prefix>` (new) (`SeedMapEdit.razor`, `SeedMapEditPresenter`): one page, collapsible `<details>` sections.
  *Seed map* (open): the name (typed only for a new map, then read-only; a rename is not an operation) and the YAML in a monospace `<textarea>` (`mud-mapyaml`: no wrap, tab characters and long
  lines kept, `spellcheck`/`autocorrect` off, rows follow the text, 12 to 40). *Grid painter* (open, between Seed map and Preview): the grid as coloured cells (`#sm-paint`, `.mud-paintgrid`, one `.mud-cell` per glyph with `data-r`/`data-c`/`data-g`, background from the legend colour via `GridRun`, empty cells dashed), a palette of the legend's single-character glyphs (`#sm-palette`, each a `.mud-btn` with `aria-pressed`, swatch and terrain name) plus **Erase** (`#sm-erase`, paints a space). The grid is not parsed by the page: `SeedMapEditPresenter.LoadGridAsync` calls `ValidateSeedMap` (read-only) and takes `Preview` rows and `Legend` (`SeedMapGrid`); it runs on page load and again when the textarea's change event fires (blur). Painting: `seedmappaint.js` (module, attached from `OnAfterRenderAsync` like `roommap.js`) paints cells at once in the browser while the pointer is down and, on pointer up, calls `[JSInvokable] PaintCellsAsync(glyph, rowColPairs)`; `SeedMapEditPresenter.Paint` changes the rows and `SeedMapGrid.WriteInto` replaces only the `grid:` block of the text (one double-quoted list item per row, rows trimmed on the right, comments and the other keys untouched; CRLF kept), so the textarea follows each stroke. Nothing is saved by painting; the pinned Save bar and the 200 KB / generator-prefix-equals-area checks are unchanged. Cells are 28px, 44px with the **Large cells (44px)** toggle (`#sm-big`, `.mud-paintgrid-big`); the grid scrolls inside its own box (`max-height: 70vh; overflow: auto`), the page does not. Touch: a tap paints one cell and a one-finger drag scrolls the box (`touch-action: pan-x pan-y`); the **A finger drag paints** toggle (`#sm-dragpaints`, `touch-action: none`) makes a drag paint instead. A text with no grid says "The text has no grid to paint yet."; a failed read shows a fixed sentence. *Preview*: a full-width **Check** button runs `ValidateSeedMap` (nothing saved, nothing audited) and shows the result,
  the grid as preformatted text in colour (one `<span style="color:#RRGGBB">` per run of identical glyphs, built by `GridRun.Of`; a glyph with no legend entry, no colour or a colour that is not exactly `#RRGGBB` keeps the text colour; the text is the plain grid, so it copies unchanged), the legend with colour swatches, the generator's notes, and its errors as a list above the form ("Line N: ..." when the generator names a line; messages verbatim).
  *Generated rooms* (existing map only): the count and the keys (each a link to the room), and a full-width **Regenerate rooms** button: a dry run first (`RegenerateMap` with `dry_run`), the report
  (counts, per-room outcome, orphans), then a confirmation (`ConfirmDialog`: "Regenerate" / Cancel) that runs it for real; it uses the saved map, not unsaved text. *Delete* (existing only, danger):
  a full-width button, `ConfirmDialog`, core's refusal text verbatim (refused while generated rooms exist). The **pinned Save bar** ("Create seed map" / "Save seed map") saves the YAML: it runs the
  check first (so a generator prefix that differs from the page's area is shown before anything is written), then create or update; on success the page returns to the list with a notice.
  A new map starts from a template (`SeedMapEditPresenter.Template`: a 3x3 grid, one legend entry with a colour, the area's prefix). Failure messages are fixed sentences; the generator's
  messages and core's refusal sentences are shown as they are.
- **Download** (existing maps only): a full-width **Download** link (`#sm-download`, `data-enhance-nav="false"`) under the YAML field, outside the pinned Save bar, to `GET /creator/seed-maps/download?name=<name>` (`SeedMapDownloadEndpoint`, read-only, `GetSeedMap`). The file is the saved YAML (unsaved text in the textarea is not included), named `<name>.map.yaml` from the name core returned, `text/yaml; charset=utf-8`, `Content-Disposition: attachment`, `Cache-Control: no-store`. Anonymous is challenged, a player gets 403, an unknown name 404, core unreachable 503, core refusing the session 403. A new map has no Download button.
- **Hub** `/creator/areas`: the fifth link per area is "N seed maps" (`AreaListPresenter.SeedMapsIn`, from `ListSeedMaps`; "?" when it could not be loaded); the old "Seed maps (soon)" is gone.
- **One source.** The World's terrain colours (`ListTerrainColors`) and the terrain page's legend-name suggestions read the same seed maps (matched by the map's area), so a map saved here
  colours the World and feeds the suggestions with no deploy.
- **Not in this card:** a grid painter / visual editor, uploading or importing a map file, downloading a map file.

## Wound types pages

The wound library (`specs/WOUNDS.md`), not scoped to an area. Policy `CreatorOrAdmin`; all data through `IWoundTypeClient` (`ListWoundTypes`, `GetWoundType`, `CreateWoundType`, `UpdateWoundType`,
`DeleteWoundType`). Menu entry **Wound types** in the Creator section (alphabetical, after World).

- **List** `/creator/wound-types` (`WoundTypeList.razor`, `WoundTypeListPresenter`): the help text, a full-width "New wound type" button (`#wt-new`), a live filter (`#wt-filter`, over id, name and damage type,
  client side, with the result count) and one card per type, ordered by id: name, id, damage type ("-" when none), effects ("health -100, fatigue -50", only non-zero ones), duration in heartbeats, the type added each heartbeat
  ("-" for none), version, and "Open <name>" (to `/creator/wound-types/edit?id=<id>`). A notice set by the edit page is shown once.
- **Edit** `/creator/wound-types/edit` (new) or `?id=<id>` (`WoundTypeEdit.razor`, `WoundTypeEditPresenter`): one page, collapsible `<details>` sections, arrow at the left.
  *Wound type* (open): the id (typed only for a new type, then read-only), the name, the *Damage type* text field (`#wt-damagetype`, required, lower case letters, digits and `_`, at most 30; a plain string, no list), the duration in heartbeats. *Effects* (open): health, fatigue and alacrity (whole numbers, negative lowers the vital)
  and the wound added each heartbeat, a native `<select>` ("None" and every other type as "name (id)"; the type itself is not offered). *Texts* (closed): the four texts. *Delete* (existing only, danger):
  a full-width button, `ConfirmDialog` inside the section, and core's refusal text verbatim (it names the wound types and item templates that use the type). The **pinned Save bar** ("Create wound type" /
  "Save wound type") saves; on success the page returns to the list with the notice ("Wound type created." / "Wound type saved." / "Nothing was changed."). No Cancel; a full-width "Back to the wound types" link.
  A number field that is not a whole number is refused on the page before anything is sent; core's field messages are listed above the form. An unknown id says "That wound type does not exist." with the back link.
- **Item fields:** the armor value, covered body parts and weapon wound bands are on the item template edit page (card 6, specs/WEB_BLAZOR.md "Item template pages").

## Update page (`/admin/update`)

`AdminOnly` (web policy) and admin only in core (`GetUpdateStatus`, `GetDeploymentStatus`, `StartUpdate`, `AbortUpdate`, `SetUpdateBranch`, specs/ADMIN_API.md "Update"). Component
`Components/Pages/Update.razor`, logic in `UpdatePresenter` and `UpdateProgress`; menu item **Update** in the Admin section after Players (`WebRoutes.Update`). Title `Update - Planar Realms`. The request carries
the session token and either a fixed component (`core` / `web`) or a branch name that core validates; it cannot name a path or command. How an update runs on the host: specs/DEPLOYMENT.md "Updating from the website".

- Sections (collapsible `<details>`, arrow at the left): **Progress** (only when an operation exists: the last result, the phase line, the phase list check / build / countdown / cutover / health (website: no
  countdown) with the current one marked `aria-current="step"`, the problems after a failed one, and the **Abort restart** button while the countdown can still be cancelled), **Update Core**, **Update Website**,
  **Branch**, **Log** (read-only monospace tail in its own scrolling box, filtered by core). Update Core and Update Website start open only when that component is out of date (or is the one running); with
  nothing out of date they start closed.
- **Update Core / Update Website** each show: branch, RUNNING commit (the process's own record), DEPLOYED commit (the manifest of `current`), the branch head (short sha, subject, "N commits behind" / "up to date" /
  "unknown", when it was fetched), the derived state in words (up to date, out of date, deployed but the running process is older, not deployed, not in the branch any more, unknown) and the last operation for that
  component. One full-width danger button, `data-mutating`, disabled while any operation runs, while core restarts, when the page is not configured or while a dialog is open. "Check now" is its first step: the
  operation starts by fetching the branch, and an unchanged head ends as "Already up to date at <sha>" with nothing built or restarted. The page also asks core for the head when it opens and every 60 s while nothing runs.
- Confirmation (`ConfirmDialog`, Cancel / the button's name). Core: "This builds the latest <branch> (the game keeps running while it builds), then the game restarts after a N second warning to everyone. P
  players are online and will be disconnected after a save. You can cancel the restart during the warning." Website: "This builds the latest <branch> for the website and restarts it. This page will disconnect
  for a moment and come back by itself."
- **Branch** section: the branch and its source ("config default" / "set on the website"), a text input prefilled with the effective branch (strict pattern checked on the page too), an optional native
  select "Branches on the remote" (left out when core has none), and the full-width **Change branch** button with a `ConfirmDialog`: "Change the branch to <new>? Nothing is built or restarted. Core, website and modules
  will show as out of date until you update each one." Core's refusals (not on the remote, an operation running, invalid, the remote not reachable) are shown as core's fixed sentences. After a change the sections reload at once.
- Not configured: the sentence "Updating from the website is not configured on this host." replaces the sections.
- While an operation runs the page asks again about every 3 seconds (`PeriodicTimer`). The restarts drop the circuit; the page does not rely on it surviving. If core is unreachable after an operation was running or was
  started, the page and the banner say "Restarting... waiting for the game to come back" (a state, not an error). When core answers again the final state is shown (ok, up_to_date, cancelled, or failed with the
  problems and the rollback command). A restart of core ends the web sessions (core keeps them in memory): then the page says so and offers Sign in. After a reload the state is rebuilt from `GetUpdateStatus` and
  `GetDeploymentStatus`.
- **Banner** (every page, admins only): a slim `role="status" aria-live="polite"` strip under the top bar, "Updating core: building..." / "restart in 17 s" / "restarting..." / "health check", with a link to
  `/admin/update`. `UpdateBanner.razor` sits in `MainLayout`; its `AuthorizeView` uses the `AdminOnly` policy and only an admin's circuit starts the scoped `UpdateStatusService` (3 s while running, 30 s otherwise), so
  a creator or a player is never shown it and their circuit never asks core. Palette variables, 44px targets, wraps at 360px.
- Mutating buttons carry `data-mutating` (disabled while the circuit reconnects). Log text is Blazor-encoded, never raw HTML.
- Tests: `MUD.Web.Tests/UpdatePageTests.cs` (presenter over `FakeDeploymentClient`: every state, restart and circuit loss then resume, abort, branch change; the status service; the banner for admins only; page markup and
  rules; menu). Not verified: the page in a browser, the layout at 360px, a real circuit reconnect, a real update from the page.

## Behaviors editor (room and item template pages)

One shared component, `Components/Shared/BehaviorEditor.razor`, in the existing collapsible "Behaviors" section of `RoomEdit` and `ItemTemplateEdit` (it replaces the read-only list and the raw hook/module/type/priority rows). Nothing is written until the page's pinned Save: rooms send `UpdateRoom` with `behaviors_set=true` and the whole list, item templates the normal save. Rows are `BehaviorEditRow` (hook, module, type, priority, config text); the logic is in `BehaviorEditorModel` / `BehaviorConfigForm` / `BehaviorCatalogueView` (`Pages/BehaviorEditing.cs`), free of the renderer.
- **Each row** is a collapsible card: title, `module.type`, hook, state badge (Running/Available/Stopped/...; "Dormant" when nothing provides it), "new" while unsaved; inside, a link to the catalogue entry, one control per config field (string text input; integer number input with min and max; boolean checkbox; string with `values` a native select; stringlist one item per line in a textarea; json a monospace textarea), a required mark, the default as the placeholder, the field description as the hint, a "Raw JSON" sub-section with the whole config text, and a full-width Remove button. Form and raw box edit the same text. A number or JSON field that cannot be stored yet is kept as typed with its problem; invalid raw JSON, a field problem or a non-object blocks Save and names the entry and line. Priority is not shown: 0 for a new entry, as stored for an existing one.
- **Add behavior**: a full-width button that opens a native select of the behaviors whose `applies_to` has this kind (`room` / `item`) and that have metadata and are not dormant, grouped by source (core first), labelled `Title (module.type)`; a stopped module is offered with its state and the row says the entry stays dormant until the module runs. The new row has the default hook (the first `required` hook) and the example config. For each `required` hook the behavior has no row for, the row offers a full-width "Add the <hook> entry too" button (driven by the metadata, so SecretExit's pair works with no special case); it copies the config.
- **Remove** asks first (in-page `ConfirmDialog`). If the notes name a component the behavior manages (`component food.servings`), the text says the component data stays and is not deleted; the editor never deletes components. The removal happens on Save.
- **Item templates carry free component JSON**, so for a behavior that names a component the row offers "Add starting data for food.servings to the component data" (`{"servings":1}`; wand: `{"current":3,"max":3}`) which only edits the component data text. Rooms cannot carry components: the row says to set the component another way.
- **Dormant entries** (not provided by core or a module) and entries a module described by name only are listed with their read-only config, kept on Save and removable, never edited or added.
- **Errors** from core name the entry (`Behavior N: ...`); the row is marked (`mud-bh-bad`), opened, and the section opens. **Warnings** from core (a missing companion hook) are listed under the editor after a save.
- **Fallback**: if the catalogue cannot be read the section shows a notice and the old read-only list; the room save then sends `behaviors_set=false`, so nothing stored is lost.
- **Draft** (room page): the draft snapshot includes the rows (`Behaviors`); a draft saved before this card has none (null) and loads fine, leaving the stored rows.

## Behaviors page (`/creator/behaviors`)

Card t_76412a51 (`Components/Pages/Behaviors.razor`, `BehaviorsPresenter`). Policy `CreatorOrAdmin`; menu label "Behaviors" in the Creator section (alphabetical in
code). Read-only; the call is `ListBehaviorsAsync` (`specs/ADMIN_API.md` "Behavior catalogue"; the data model is `specs/BEHAVIOR_CATALOGUE.md`).

- Groups in this order: "Core", one group per module (by name, with its state badge and a note when it was never described), "Not provided (dormant)".
- Each behavior is a collapsed `<details id="bh-<module>--<type>">`; the `<summary>` holds the title, `module.type`, a state badge, the summary line, the hooks as small
  labels and the kinds it applies to. A link ending in `#bh-<module>--<type>` opens that entry (the page reads the fragment on load).
- Expanded: description paragraphs, the hooks table (required or optional, note), the settings (name, type, required, default, range or allowed values, description) as a table from
  600px and stacked cards under it (both rendered, CSS shows one), the example config in a monospace block with `user-select: all` (one click selects it; no script),
  the notes, and "Used on": the totals and up to 50 links (rooms to `/creator/rooms/{key}`, item templates to the item template edit page), "and N more" past 50.
- A behavior a module named without metadata shows "No description provided."
- Live filter (`LiveFilter`, 100 characters) over title, type, module, summary and setting names; entries are open while a filter is applied, groups with no match drop out.
- A banner says how to add one today ("in the game with the `behavior` creator command; adding from the website is coming"); it is shown while the editor card has not merged.
- Empty ("There are no behaviors to show."), core unavailable, refused, failed and usage-unavailable states carry fixed sentences like the other pages.
- The room edit page (`RoomBehaviors.razor`) and the item template edit page link each stored behavior's `module.type` to its entry and show "not in the catalogue (dormant)"
  when core or no module provides it. They load the catalogue best effort: when it cannot be read they show plain text and no label.
- Phone layout: palette variables, 44px summary and links, no horizontal scroll at 360px (text wraps; only the example block scrolls inside itself).
- Tests: `MUD.Web.Tests/BehaviorsPageTests.cs`.

## Commands page (`/creator/commands`)

Card t_f9ca1102 (`Components/Pages/Commands.razor`, `CommandsPresenter`). Policy `CreatorOrAdmin`; menu label "Commands" in the Creator section, next to Behaviors (alphabetical in code); title "Commands - Planar Realms".
Read-only; the call is `ListCommandsAsync` (`specs/ADMIN_API.md` "Command catalogue"; the rules are `specs/COMMAND_CATALOGUE.md`). It shows what exists, never who knows a command.

- Groups: "Built into the game", then one group per module by name, each with its state badge and the count at the right of the bar (`mud-itemgroup-count`); a module with no commands says "This module provides no commands."
- Each command is a collapsed `<details class="mud-collapse mud-bh mud-cmd">` (arrow at the left): the title is every keyword (`cd, chdir`), the summary is the first line of the help text that has text. Expanded: "Category:" in words (Default, Learned, Creator, Admin), "File:" with the repo path (or "path not provided"), and the full help text in a `<pre class="mud-cmd-help">` (line breaks kept, wraps, never scrolls sideways).
- Live filter (`LiveFilter`, 100 characters, same result count text as Behaviors: "N commands") over keywords, category word and help text. Under it a row of five plain buttons (`mud-actions`, `aria-pressed`), All, Default, Learned, Creator, Admin, as the Usage page's range buttons; the text and the category apply together. Entries are open while either narrows the list; groups with no match drop out.
- Phone: the buttons are the shared 44px `.mud-btn`; the row wraps; the group and entry rules are the Behaviors ones.

## Usage page (`/admin/usage`)

Card t_65d91276. Policy `AdminOnly`; menu item Usage in Admin (between Update and the end: Players, Update, Usage). Title `Claude usage - Planar Realms`. Backend: `specs/ADMIN_API.md` "Claude usage"; the page reaches it through `IUsageClient.GetClaudeUsageAsync(token, range)`. The page shows **percentages only**: the log the usage cron job writes holds no token counts and no cost, so the page cannot say those. It does carry the reset time of each limit and the Kanban queue count (card t_0e453b88; see the Now section).

- **Top.** A full-width `Refresh` button (`#us-refresh`). A core that is down or refuses shows a notice (`#us-error`: "The game is not reachable right now. Please try again later." / "You are not allowed to do that.") and keeps the last good data; the page never breaks. Not configured on the host: "Claude usage is not configured on this host." and nothing else.
- **Now** (`<details>`, open, arrow left): one row per limit kind of the newest sample, session first, then the week, then other kinds by key. Label: `Session (5 hours)` for `session`, `Week (all models)` for `weekly_all`, the raw key for any other kind. A horizontal bar (`role="progressbar"`) filled to the percent (clamped to 0..100 for the bar only), the number as logged (`67%`, `12.5%`; a value over 100 shows as it is, e.g. `103.5%`), and the sample age (`updated just now`, `updated 2 min ago`, `updated 3 h ago`, `updated 3 days ago`). The bar colour changes at 70% (warn) and 85% (high, the usage gate's hold threshold); the hint says "New work is held at 85%." **Reset line (card t_0e453b88):** under the bar of every kind that has a known reset time (the Session bar and the week bar, any other kind too), `Resets at Wed 2 Dec 11:40 EST (in 4 h 40 min)`: the day, date and 24 hour time in the **server's local time zone** (`TimeZoneInfo.Local`, the zone of the machine core and the website run on, not the browser's), then the zone's abbreviation, then the time left as whole hours and minutes (hours are not folded into days: the week reads `in 123 h 5 min`; minutes are cut, not rounded). The abbreviation is built from .NET's English zone name (EST, EDT, CET, CEST, UTC); a zone without a usable name shows its offset (`UTC+05:30`). When the reset time has passed (or is exactly now) the line reads `Window reset; waiting for the next sample` and no negative time is ever shown; when no reset time is known the line is not drawn. The text is worked out from the clock each time the page loads data, so the 60 second refresh moves it. The time comes from the newest sample that has one, so it can lag the bar's sample. **Queue line:** under the rows, `Kanban Queue Items: x` (x the whole number from the log; `Kanban Queue Items: unknown` when no sample has the count). It counts Kanban cards in flight or created blocked and waiting for the usage gate; backlog cards and cards blocked for human input are not counted (the script decides, not this page). A newest sample older than 15 minutes shows "No fresh sample for N minutes: the usage cron job may have stopped." No sample at all: "No usage samples yet."
- **History** (`<details>`, open): three range buttons `24 hours` / `7 days` / `30 days` (`#us-range-24h|7d|30d`, 44px, `aria-pressed`); a click asks core for that range. One chart per limit kind that has samples in the range, drawn as inline SVG with no JavaScript and no chart library: `viewBox="0 0 360 200"` scaled to the container width (so no sideways scroll at 360px), `role="img"` with an `aria-label` that carries the label, the range and the summary; the y axis 0..100% with gridlines at 25/50/75; the 85% line dashed; four time ticks (UTC: `HH:mm` for 24 hours, `d MMM` for longer ranges); the series as one `<polyline>` (one point per kept sample; a value over 100 is drawn at the top); a text summary underneath (`min 3%, max 82%, now 67%`, over every sample of the range); and a visually hidden table (`.mud-sr`, time and percent, at most 24 rows, the newest always included). An empty range: "No samples in this range."
- **About** (`<details>`, closed): what the numbers are (percentages of the plan limits as Claude reports them, sampled every few minutes by the usage cron job, no token counts or costs), where they come from (the log file core reads; the page never calls Claude and never handles the login), and that the Now section shows reset times (server local time zone) and the Kanban queue count when the log has them.
- **Refresh.** The page asks again every 60 seconds while the tab is visible (`mudPage.isVisible`; a hidden tab, a lost circuit or an unreachable core just skips the tick), on a range change, and on Refresh.
- Code: `Components/Pages/Usage.razor`, `UsagePresenter` (rows, labels, levels, stale notice, ranges, errors), `UsageChart` (geometry and texts of one chart, tested as numbers), style `.mud-usage-*` in `mobile.css` (palette variables only).
- Tests: `MUD.Web.Tests/Components/Pages/UsagePageTests.cs` (presenter, reset and queue text for future, passed, unknown and other zones, chart geometry, rendered markup, route, policy, menu, refresh and range). Not verified: the live page, a browser, the 360px layout, the real log file.

## Style guide page (`/admin/style-guide`)

Card t_b9ccdf98 (owner request 2026-12-02: "a style guide page under admin with all these individual elements listed with a text name next to them so I can communicate clearly about individual items"). Policy `AdminOnly` (a creator or a player gets the access-denied page); menu item **Style guide** in Admin, alphabetical: Players, Style guide, Update, Usage. Title `Style guide - Planar Realms`. The page reads nothing from core (no client is injected; the only service is `AssetVersions`, for the logo in the Stone header sample).

- **Layout.** One collapsible `<details>` section per group, open, arrow at the left (the site rule): Header and bars, Panels, Buttons, Form controls, Messages, Other. Inside, a list of entries (`StyleGuideEntry`): the rendered element on one side, the NAME in bold (`.mud-sg-name`, selectable text) and a one-line description of where the site uses it under it. At 600px and wider the sample and the text sit side by side; on a phone (360px) they stack and nothing scrolls sideways. Each entry has an id from its name (`sg-panel-border`).
- **Names, in page order.** Header and bars: Stone header, Section bar (closed and open; the Section arrow in it rotated right and down), Section arrow (alone: down and rotated right), Section plus, Quiet entries, Pinned Save bar. Panels: Panel (a short and a tall live one), Panel border, Panel corner (four), Panel edge (four), Panel fill. Buttons: Long teal button, Cream button (gold), Teal button (gold), Cream button (bronze), Teal button (silver), Danger button, each as the live control in normal, hover, pressed and disabled side by side (`StyleGuideButtonStates`). Form controls: Text input, Select, Checkbox (normal and disabled; checkbox also checked). Messages: Notice (ok, warning, error), Confirm dialog. Other: Badge (plain, ok, warning, bad), Link, Progress bar (low, warning from 70%, high from 85%), Drawer menu. The list is in `specs/STYLE_GUIDE.md` "Names"; the page is the one place a new name is added.
- **As the site really uses it.** Every sample is drawn by the site's own classes, not by an image of its file. Hover and pressed are the site's own rules held on by `.mud-sg-hover` / `.mud-sg-pressed` (brightness 1.12 and 0.82, the Danger button's deeper red), disabled is the real attribute. The sticky header, the fixed frame and the fixed Save bar are made static (`position: relative`) so they sit in the page; the drawer sample lists the real admin menu (`NavMenu.SectionsFor`) with the page marked current. Panel corner and Panel edge are shown from `panel-border.webp` at the size the site draws it (36px corners, 36px thick edges), cut by `background-position`.
- **Live controls do nothing.** Every button is `type="button"`, links are `href="#"` with the click prevented, no `<form>`, no submit.
- **2x phones.** Nothing here is drawn bigger than the site draws it, and the site never draws a slice bigger than its file (STYLE_GUIDE.md "Sliced artwork": each file is cut at twice its CSS size), so the samples are as sharp as the real pages; Panel corner and Panel edge use the same 144px-shown file as the Panel border.
- Code: `Components/Pages/StyleGuide.razor`, `Components/Shared/StyleGuideEntry.razor`, `StyleGuideButtonStates.razor`; style `.mud-sg-*` at the end of `mobile.css` (palette variables only).
- Tests: `MUD.Web.Tests/Components/Pages/StyleGuidePageTests.cs` (every name rendered, in group order, unique, with a description; the states; the live controls post nothing; `STYLE_GUIDE.md` lists the same names; admin only, creator and player refused; menu item for admins only). Not verified: the live page in a browser, the 360px layout, a real phone, Safari / Firefox.
