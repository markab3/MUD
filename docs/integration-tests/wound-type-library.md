# Integration tests: the wound type library (shipped types, admin API edits, effect in the game, seeder and backfill)

Pass 2026-12-30 #3 (card t_536a429e, branch idletest-2026-12-30-3). Automated in `MUD.Tests/WoundTypeLibraryIntegrationTests.cs` (ids WL-nn are in the
test comments). Why this feature: it is a row that was missing from COVERAGE.md, and the wounds pass left it open (WC-30 the admin calls and WC-31 the
pages as "not executed", WC-19 only one edit). The unit tests (`WoundTypeAdminTests`, `WoundDamageTypeTests`) check the admin calls and the data
alone; this pass checks what a player sees in the game after a creator changes the library.

Setup: the real `AdminApi` (creator login through `WebAuthenticate`, audit, item template store) and a real `World` with players Ann (creator) and Bob
in one hall share ONE `WoundLibrary` and one wound type store (fake repositories, fake clock, no Mongo, no network). The store is filled by the real
`WoundTypeSeeder` from the shipped `wound-types.json`. The wound clock is the world's own heartbeat (no waiting). Sources of expected results:
`specs/WOUNDS.md` sections 2, 5, 7.1, 7.2, 8, 11b, 11c, 11d and `specs/ADMIN_API.md` "Wound types". Run:
`dotnet test MUD.Tests --filter WoundTypeLibraryIntegrationTests`.

Result of the run on 2026-12-30 (hermes at 9985497 plus this branch): **11 passed, 0 failed, 0 skipped**. Whole `MUD.Tests` without RealMongo: 3728
passed, 3 skipped (the existing ones), 0 failed. **No findings.** Two of my own cases failed on the first run and were corrected from the spec, not
from a production change (see the notes after the table).

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| WL-01 | the seeded library | seed an empty store from `wound-types.json`; read every type | 23 types; id, damage type, health, fatigue, alacrity, duration and per-heartbeat wound equal the tables of WOUNDS 2, 11c and 11d; version 1; no dangling per-heartbeat id; five damage types (slashing, piercing, cleaving, blunt, fire) with four tiers each | as expected | passed |
| WL-02 | every shipped type works in the game | for each of the 23 types: Ann `wound <victim> <id>` and `wound <victim> <NAME>`; victim `status` | each accepted by id and by name in any case; two wounds; Health, Stamina and Alacrity are 1000 plus twice the table value (not below 0) | as expected | passed |
| WL-03 | an admin edit of the numbers takes effect at once | Ann `wound bob gash` (Health 900); creator `GetWoundType gash`, `UpdateWoundType` with -250/-75/-5; Bob `status`; another `wound bob gash` | version 2; the wound already on Bob follows the edit (750, 925, 995; WOUNDS 7.2); the next gash adds: Health 500; no restart | as expected | passed |
| WL-04 | an admin edit of the texts | edit scratch (target text, room text, healed text, duration 2); Dan in the room; `wound bob scratch`; 2 heartbeats | Ann `You give Bob a scratch.` (the command's own sentence); Bob `Ouch!`; Dan `Bob winces.`; after the second heartbeat the wound is gone and Bob hears `The nick closes.` | as expected | passed |
| WL-05 | a new type created by the admin | `wound bob deep gouge` (unknown); `CreateWoundType` deep_gouge with per-heartbeat `scratch`; `wound bob Deep Gouge`; heartbeats 1, then 2 more; `wound bob deep_gouge` | `There is no wound type 'deep gouge'.` first; create Ok, version 1; wounded by name any case and by id; Health 940; after heartbeat 1 one `scratch` is added, after 3 heartbeats three; Health 910 (60 + 3 x 10) | as expected | passed |
| WL-06 | rules refuse bad records | create with a bad id, empty name, health 40000, duration 0, no damage type; per-heartbeat naming itself or an unknown id; create an id that exists | Invalid with fields `Id, Name, DamageType, Health, Duration`; Invalid; AlreadyExists; the store still has 23 types; no audit rows; the game does not know the bad id; gash still -100 | as expected | passed |
| WL-07 | delete an unused type | create `nick`; `wound bob nick`; `DeleteWoundType nick`; `wound bob nick`; `condition`; `status`; heartbeat | delete Ok; `There is no wound type 'nick'.`; the wound already on Bob no longer shows (`You have no wounds.`, Health 1000) and is removed on the next heartbeat with no message (WOUNDS 5) | as expected | passed |
| WL-08 | delete refused while used | delete `blood_loss`; put `singe` in a sword's wound bands and delete it; take the template away and delete again | Refused: `This wound type is still used by: wound type ...` naming nasty_slash and deep_stab and ending `Nothing was changed.`; Refused naming `item template t.sword`; the type is still in the library and `wound bob singe` still works; after the template is gone the delete is Ok and the type is unknown in the game; refused deletes leave no audit row | as expected | passed |
| WL-09 | who may edit | a player with no role and an unknown token call update, delete, list and create | Forbidden for the player, Unauthenticated for the unknown token; no audit rows; `wound bob gash` still -100; a creator can list | as expected | passed |
| WL-10 | audit and list | creator: create `nick`, update health, update with no change, delete | audit rows for entity `wound_type`: `*create*`, `health`, `version`, `*delete*`, actor Cora, applied; the no-change update adds nothing and answers NoChange; the list is in id order and does not hold `nick` | as expected | passed |
| WL-11 | restart: seeder and one-time backfill | edit gash (-250, version 2); delete chip; blank gash's damage type (a record stored before the field); run the seeder, the backfill twice | the seeder inserts only chip (23 again, -20); the backfill sets only the damage type of gash (`slashing`), keeps -250 and version 2, stamped `startup`; the second run changes nothing; the game uses -250 | as expected | passed |
| WL-30 | the pages `/creator/wound-types` and `/creator/wound-types/edit` | existing `MUD.Web.Tests` `WoundTypeWebTests` and related, re-run | pass | 30 tests of `FullyQualifiedName~WoundType` passed (component tests with a fake client, written by earlier cards, not by this pass); no driven browser case | passed (existing tests only); browser not executed |
| WL-31 | real Mongo and the gRPC wire for the wound type calls | n/a | n/a | the repository `WoundTypeRepository` and the wound type rpcs are not in `RealMongoTests`/`AdminApiWireTests`; not driven here | **not executed** |
| WL-32 | harness `scripts/e2e/run.sh` | `E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh` (about 5 minutes) | no step for the wound type pages exists | started fine; 53 steps PASS, 2 FAIL: `map view` on desktop and phone360 (`page.waitForSelector` timeout), the known WE-F1 in [website-e2e.md](website-e2e.md), not about this feature. No step visits the wound type pages (website-e2e.md lists them as not driven) | ran; no step for this feature |
| WL-33 | a weapon band using an edited wound in a fight | n/a | n/a | the fight and the bands are in `fighting.md`; the combat use of `inflictedActor` was not exercised here | **not executed** |

## Notes

- Two first-run failures were wrong expectations of mine: (a) I expected `inflictedActor` to be what Ann hears from `wound`; the spec (WOUNDS 11b) says the
  command tells the creator `You give <name> a <type>.`, and `inflictedActor` is the attacker text of combat, so the case now expects the command's
  sentence; (b) I first named my new type `deep bruise`; `wound bob deep bruise` then reads as the shipped type `bruise` on a living called `bob deep`
  (`You cannot find 'bob deep'.`), which is the documented way the command splits the words (first split whose rest names a type), so the type was renamed
  `deep gouge`.
- Observation, not a finding: because the command takes the first split whose rest names a type, a multi-word type whose last word is also a type id or
  name (a new `deep bruise` next to `bruise`) cannot be reached by name from the command, only by id (`deep_bruise`) or by the first split that works.
  The spec does not say what should happen; no card.
- Not driven: the website wound type pages in a browser, the real Mongo repository, the gRPC wire for the five rpcs, and the combat use of the texts.
