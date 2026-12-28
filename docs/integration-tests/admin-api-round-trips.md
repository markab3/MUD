# Integration tests: admin API round trips (the Admin service over the real wire)

Pass 2026-12-28 #2 (card t_c73e667d, branch idletest-2026-12-28-2). Automated in `MUD.Tests/RealMongo/AdminApiWireTests.cs` (ids AW-nn are in the test
names and comments). Each case is what the website does: an `Admin.AdminClient` over `frontends.sock` of a REAL core process (`MUD.Main.dll`) with a
throwaway `mongod`, through the `RealMongoCore` fixture (how to run: [README.md](README.md)). What a call answers is checked against what Mongo stored
(read back with the driver) and against `ListAudit`. Players are seeded with `scripts/seed-admin.sh`. Nothing touches the live database, services or ports.

Sources of expected results: `specs/ADMIN_API.md` (session tokens, status codes, calls and roles, rules, audit first, areas), `specs/WEB_EDITING.md`
(retirement, roles and authority), `contracts/mud/admin.proto`.

Existing coverage and why this pass is different: `AdminApiTests*.cs` and `AdminServiceHostTests` drive `AdminApi` in process with fake
repositories and a fake host; they never cross gRPC, never use a real Mongo and never see a restarted core. Earlier RealMongo tests used the wire only for
NPC templates, import and export and the purse. This pass covers the calls that every website page depends on: login and tokens, the role table, room and
area and player edits, audit rows, password change, the throttle, and what a live player sees.

Run: `MUD_REALMONGO=1 dotnet test MUD.Tests --filter "FullyQualifiedName~AdminApiWireTests"` (about 30 seconds). Without `MUD_REALMONGO=1` all nine are reported
as skipped (the CI run has no Mongo).

Result of the run on 2026-12-28 (hermes at 28a4f10 plus this branch): **8 passed, 0 failed, 1 skipped** (AW-10b, finding AW-F1, skipped with the finding id as
the reason; before it was skipped it failed exactly as written below). Plain `dotnet test MUD.Tests` (no `MUD_REALMONGO`): 3644 passed, 0 failed, 17 skipped
(the 9 here, 7 earlier RealMongo, NT-04b). Corrections made to my own tests while writing them (not production changes): the audit rows carry the player's id
in `entity_id` and the name in `entity_name`; a created room writes one audit row per field, so the update row is picked by its new value; the changed
password reaches Mongo through the persistence worker, so the test waits for it (as AS-50 does); the player list filter is a substring of all names in the shared
database.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| AW-01 | a good login returns a token, the name and the current role | `WebAuthenticate` for an admin (name typed as `  WADM `), a creator, a player | `AUTH_OK`, token of at least 40 characters, canonical name `Wadm`, role Admin / Creator / Player | as expected | passed |
| AW-02 | a bad login gives no token and says no more than that | wrong password; unknown name | `AUTH_BAD_CREDENTIALS` for both, empty token | as expected | passed |
| AW-03 | calls without a valid token | `GetSession` with an empty and an invented token; `ListRooms`; `UpdatePlayer` with an invented token | gRPC `Unauthenticated`; the player is not changed | as expected | passed |
| AW-04 | `GetSession` and `GetOwnPlayer` | player token and creator token | name and current role; the own-player reply does not contain the password | as expected | passed |
| AW-05 | the role table over the wire | player: `ListRooms`, `ListAreas`, `ListPlayers`, `ListAudit`, `ListModules`; creator: `ListRooms`, `ListAreas` (ok), `ListPlayers`, `ListAudit`, `UpdatePlayer`, `StartModule`; admin: `ListPlayers` with a name filter, `ListAudit` | player and creator calls above the role: `PermissionDenied`; creator calls in the role: answered; admin: answered | as expected | passed |
| AW-06 | `Logout` | log out the player token; log out again; log out a token that never existed; use the creator token | the token is `Unauthenticated` afterwards; both extra logouts succeed; the other token still works | as expected | passed |
| AW-07 | a room round trip with its audit trail | admin `CreateRoom` (new key, area, coordinates), `GetRoom`, the same create again, `UpdateRoom` (short), the same edit again, an edit with an empty short, `ListAudit` filtered by entity and id and paged, `DeleteRoom`, `DeleteRoom` again, `DeleteRoom` of `default.hall` | create `OK` and the room is in Mongo; again `ALREADY_EXISTS`; update `OK`, the same edit `NO_CHANGE`; empty short `INVALID` with a field error and nothing stored; the update has an audit row (field `ShortDescription`, old and new text, applied, not rejected, source `web`, actor name, time); the filter narrows, page size 1 returns one row; delete `OK` and the document is gone; delete again `NOT_FOUND`; the default room `REFUSED` and still stored | as expected (a create writes one row per field with old `null`; an update one row for the changed field) | passed |
| AW-08 | a player edit, a promotion and a demotion over the wire | admin `UpdatePlayer` (short description), the same again, `GetPlayer`, role Creator, role Player; `ListAudit` for players | `OK`, stored in Mongo, password untouched and in no audit row; the same edit `NO_CHANGE`; unknown name `Found=false`; after the promotion the SAME token may call `ListRooms` (role read on every call) and `roles.creator` is stored; after the demotion that token is `Unauthenticated` (spec: lowering a role revokes the sessions); audit rows `Role` Player to Creator and back, applied | as expected | passed |
| AW-09 | retirement ends sessions and blocks login | admin `UpdatePlayer retired=true` for a player with a live token; the token; `WebAuthenticate` with the right and the wrong password; a telnet login; audit | token `Unauthenticated`; stored `Retired` true; right password `AUTH_RETIRED` with no token; wrong password `AUTH_BAD_CREDENTIALS`; the Session service refuses the login; audit row `Retired` false to true, applied | as expected | passed |
| AW-10 | the last admin cannot be demoted | all other admins removed in Mongo, one admin seeded, core started; the admin lowers their own role to player and to creator | `LAST_ADMIN` for both; role and stored `roles.admin` unchanged | as expected | passed |
| AW-10b | the last admin cannot be retired | the same setup; the sole admin sets `retired=true` on themselves | refused (spec: the last admin is guarded; the test name `AnAdminMayChangeTheirOwnRoleOrRetireThemselvesOnlyWhileAnotherAdminExists_...` says the same); the admin still signs in | `UpdatePlayer` answered **OK**: `AdminApi.SavePlayer` guards only a lowered role (`WouldRemoveLastAdmin`), so a retirement of the sole admin goes through (the consequence for sign-in is expected from AW-09, not run for this case) | **failed**, skipped with the finding id AW-F1 |
| AW-11 | `ChangePassword` | wrong current; confirm not equal; same as current; one character; then a good change; then web login and telnet login with old and new; audit | `WRONG_CURRENT`, `MISMATCH`, `SAME`, `INVALID` with a message that does not contain the password, nothing written; `CHANGED`, the new password stored, the old one `AUTH_BAD_CREDENTIALS`, the new one `AUTH_OK` and a telnet login works; no audit row holds a password | as expected (the stored value changes a moment after the reply: it goes through the persistence worker) | passed |
| AW-12 | the login throttle is per remote key | bad passwords from one key until refused; then the right password from that key; the right password from another key | `AUTH_THROTTLED` after a number of failures; the throttled key gets no token even with the right password; another key signs in | throttled after 5 bad attempts (the sixth answer is `AUTH_THROTTLED`); right password from that key `AUTH_THROTTLED`, no token; another key `AUTH_OK` | passed |
| AW-13 | an area round trip | `CreateArea`, again, a bad id, `UpdateArea`, again, unknown id; a room in the area; `DeleteArea` with the room, of `default`, after the room is deleted; audit | `OK` and stored; `ALREADY_EXISTS`; `INVALID`; `OK`; `NO_CHANGE`; `NOT_FOUND`; room count 1; delete `REFUSED` with a message naming `1 room`; `default` `REFUSED` and still stored; then `OK` and gone; audit rows `*create*`, `name` old to new, `*delete*`, all applied | as expected | passed |
| AW-14 | a live player is told of a room edit | a player (telnet) stands in `default.hall`; the admin edits the long description over the wire; the player types `look` | the player is told `Something feels different...` and `look` shows the new text | as expected | passed |
| AW-15 | tokens do not survive a restart, edits do | core restarted (SIGTERM) after AW-14 | the old token is `Unauthenticated`; a new login works; the edited room text is in Mongo | as expected | passed |
| AW-16 | the Admin service is only on `frontends.sock` (a call on `modules.sock` is 404) | none | spec: 404 on `modules.sock` | not run: the harness starts no module host, so there is no `modules.sock`; covered in process by `AdminServiceHostTests` | not executed |
| AW-17 | audit first: if the rows cannot be written the edit is refused (`AUDIT_FAILED`) | none | `AUDIT_FAILED`, nothing changed | not run: needs a failing audit store; covered by the unit tests with a failing fake (`AdminApiTests*.cs`) | not executed |
| AW-18 | module start, stop, restart and the update and deployment calls over the wire | none | `OK` queued and the outcome in `ListModules` | not run: the core has no module processes and no deployment configured in this fixture; module cases belong to the Modules feature, which is still not covered | not executed |
| AW-19 | the website pages that call these rpcs (harness `scripts/e2e/run.sh`) | `E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh` | all steps pass | exit code 1, **53 of 55 steps passed**: login, character, create room, room editor, generated room update and regen, player list, player edit and skills, modules page, terrain, NPC and item template, password change, logout, disconnect, role change and core down all passed; the 2 failures are `map view` on desktop and phone360, the open finding WE-F1 (overlapping coordinates in the harness's generated land; not stale selectors, not this feature) | passed for this feature (the 2 failures belong to WE-F1) |

## Findings

| Id | Kind | Expected | Actual | Steps | Likely cause | Status |
|---|---|---|---|---|---|---|
| AW-F1 | defect or spec gap | the last admin cannot be retired: `UpdatePlayer retired=true` on the only admin is refused (`LAST_ADMIN`), as lowering the role is | answers `OK` (confirmed in the first run: `Expected: Not Ok, Actual: Ok`). What follows is taken from AW-09 for an ordinary player and from the code, not run for the sole admin (hypothesis): `Retired` is stored, the sessions of that admin end, and no admin can sign in (telnet or web) until `scripts/seed-admin.sh` is run | seed one admin, start core, sign in over the Admin service, `UpdatePlayer{name_key, retired: true}` for yourself (test AW-10b, skipped) | `AdminApi.SavePlayer` (`MUD.Core/Administration/AdminApi.Players.cs`) calls `AdminPlayerRules.WouldRemoveLastAdmin` only when `request.HasRole`; the retired change has no such check. Evidence: the failing assertion `Expected: Not Ok, Actual: Ok`, and the code path read. The spec text says "refuses lowering the only Admin" (`WEB.md`) and "Revoking the LAST Admin is refused" (`WEB_EDITING.md`), and the unit test name says retire is guarded too, so whether retiring counts as revoking is a **hypothesis** | **open**. No fix card filed: adding a refusal for retirement is a new rule (which result, whether a retired admin still counts in `CountAdmins`, what the page shows), so it is not a one-line guard; the owner is asked |

Observations, not findings: `ListAudit` rows for a new room list one row per field with old value `null` (no single `*create*` row as areas have), and an
`UpdatePlayer` from a form that sends race, gender and class writes rows for them (`null` to `"fighter"`) when the stored player had none; both match the spec's
"per changed field".

## Not executed

AW-16 to AW-18 above (no `modules.sock`, no failing audit store, no module processes or deployment in the fixture). Not covered at all by this pass: the item
template, NPC template, terrain, seed map, wound type, fragment, feature template and neighbor phrase calls beyond what earlier passes ran (the NPC template
wire is NT-20); `MoveRoom`, `ExportArea` (IE-31) and the room features, behaviors, shop and bank fields of `UpdateRoom`; `StartModuleHandOver` and the
update calls; `GetClaudeUsage`; concurrent callers; gRPC deadlines and `Unavailable` when the game thread is stopping; Mongo with authentication.
