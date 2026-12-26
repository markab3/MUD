# Integration tests: item templates

Pass 2026-12-25 #1 (card t_545f97ad, branch idletest-2026-12-25-1). Automated in `MUD.Tests/ItemTemplatesIntegrationTests.cs` (ids IT-nn are in the test
comments). A typed line goes into `Player.DataReceivedHandler` of a real creator `Player` in a real `Room` of a real `World`; the world's creator commands
get the real `ImportCommand` and `CloneCommand` on in-memory repositories, and a real `AdminApi` (real token login, roles, audit) works on the same item
template, area and room repositories. So a template written through the admin API is what `clone` reads and what a file reward copies. Seeded cases use the
shipped seed files (weapon, armor and general templates: 33 templates of the default area). No Mongo, no network.

Why this feature: `COVERAGE.md` listed "Item templates" as not covered (the other not-covered features are bigger groups); the feature has an admin API,
a creator command, an area file key and seed data, so one pass crosses all of them. Sources of expected results: `specs/ITEM_TEMPLATES.md`,
`specs/ADMIN_API.md` "Item templates", `specs/ROOM_FILES.md` 4.5, the help text and messages of `CloneCommand`. Unit level checks already exist
(`ItemTemplateTests`, `TemplateReferenceTests`, `ItemKindTests`, `WeaponTemplateTests`, `ArmorTemplateTests`, `AdminApiTests.*`); this pass adds the flows across
them.

Common precondition: Ann is a logged-in creator and Bob a logged-in plain player, both in the lobby. Areas `default` and `lib` exist. "Empty library" means no
seeded templates; "seeded library" means the 33 shipped ones.
Run: `dotnet test MUD.Tests --filter ItemTemplatesIntegrationTests`.

Result of the run on 2026-12-25 (hermes at 93803ed plus this branch): **24 passed (15 methods; IT-03 is a theory with 10 rows), 0 failed, 1 skipped
(IT-08b, finding IT-F1; fails when run unskipped)**. Since then IT-F1 is fixed and IT-08b is unskipped and passes.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| IT-01 | admin round trip | create `lib.dagger` (weight 400, value 12); get; list all and by area; update the short; update again unchanged; delete | create Ok, version 1, audit `*create*`; get returns the fields; list ordered by id and filtered by area; update Ok, version 2, audit rows `short` and `version`; unchanged update `NO_CHANGE`, version stays 2, no audit row; delete Ok, get says not found, audit `*delete*` | as expected | passed |
| IT-02 | other results | create an existing id; update and delete an unknown id | `ALREADY_EXISTS`, `NOT_FOUND`, `NOT_FOUND`; stored template unchanged; nothing audited | as expected | passed |
| IT-03 | field rules | create with: upper case local key; prefix not the area; area without record; weight -1; hands 3; kind `gizmo`; broken components JSON; pouch with capacity 0; food with uses above max uses; empty short | `INVALID` with the error on field `Id` (twice), `Area`, `Weight`, `Hands`, `Kind`, `ComponentsJson`, `Capacity`, `Uses`, `Short`; nothing stored, nothing audited | as expected (10 rows) | passed |
| IT-04 | roles | create with a plain player's token; list with an unknown token; get with the plain token | `AdminCallException` Forbidden, Unauthenticated, Forbidden; nothing stored or audited | as expected | passed |
| IT-05 | version on any field | update only `weight`, then only `value` | version 2, then 3 (ITEM_TEMPLATES: "+1 on every update that changes a field") | as expected | passed |
| IT-06 | clone refusals | Bob `clone default.sabre`; Ann `clone`, `clone item`, `clone item default.nothing`, `clone default.nothing`, `clone npc default.sabre` | Bob `Command not recognized.` and no item; `Syntax: clone [item\|npc] <area>.<local key>` twice; `No such item template.`; `No such item or NPC template.`; `No such NPC template.`; no item appears, nobody else hears anything | as expected | passed |
| IT-07 | clone | Ann `clone default.sabre`, then `clone item default.sabre` | `You clone sabre (default.sabre, version 1).`; Bob hears nothing; a `Weapon` in the inventory with weight 400, hands 1, value 120, damage slashing, handles and adjectives of the template; no template id on the item; player saved; second clone is a separate item | as expected | passed |
| IT-08 | cloned kinds work | clone sabre, leather jerkin, bread, wooden shield; `wield sabre`, `wear jerkin`, `wield shield` | kinds `Weapon`, `Armor`, `Food`, `Shield`; `You hold a sabre in your right hand.`; `You wear ...`; `You hold ...` | as expected | passed |
| IT-08b | cloned shipped bread can be eaten | clone `default.bread`; `eat bread` | `You eat some of the loaf of bread.` (a cloned food starts with the uses of its template) | `There is nothing left of the loaf of bread.`: the template has no `uses` | **passed** (finding IT-F1 fixed) |
| IT-09 | copy not link | create `lib.lamp`; clone; edit short and weight; clone again; delete the template; clone again | first copy unchanged; second clone says `version 2` and carries the new text and weight; after the delete `No such item or NPC template.` and the two copies stay | as expected | passed |
| IT-10 | fields the kind does not own | food template with count and capacity; a non-wearable cloak with slots, armor and covers | count and capacity not stored, uses stored; the cloned cloak is not wearable, has no slots and armor 0; `wear cloak` answers `That can't be worn.` | as expected | passed |
| IT-11 | pouch template | create a pouch template with capacity 100 through the API; clone it, a stiletto (60) and a sabre (400); `put stiletto in pouch`, `put sabre in pouch` | a `Pouch` item; the stiletto goes in; the sabre is refused with the capacity sentence | as expected | passed |
| IT-12 | search reward from a template | template `lib.dagger` at version 2; import `study.yaml` whose search reward is `template: lib.dagger`; again with an empty library | stored reward carries `templateId` lib.dagger, `templateVersion` 2, the template's short and weight; with the empty library the import stores nothing, names the template and does not report `Import complete` | as expected | passed |
| IT-13 | references, stale, delete refusal | with the imported room as stored: list references; edit the template; delete; remove the room's reward; delete | one reference (room `study.desk`, entry `drawer`, not stale); after the edit stale; delete `REFUSED` with `This item template is still used by 1 search reward. Nothing was changed.`, nothing audited; after the reward is gone the delete is Ok | as expected | passed |
| IT-14 | the seeded library | seeded library: list the default area; send every record back unchanged; `clone` each of the 33 | 33 templates (16 weapons, 11 armors, 3 shields); every unchanged update is `NO_CHANGE` (the stored shape survives the record round trip); every clone answers `You clone ...`; 33 items with a short description | as expected | passed |
| IT-15 | delete an area that has templates (observation) | `DeleteArea lib` with `lib.rock` stored; list; create `lib.stone` | documented in specs/ADMIN_API.md and ITEM_TEMPLATES.md open question 3: the delete is allowed, the template stays, a new template in the gone area is `INVALID`. Not a defect; it is the decision still open in the spec | as documented | passed (observation, pins current behavior) |
| IT-16 | harness `scripts/e2e/run.sh`, item template editor (kinds food, torch, weapon) | `E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh` | the step `item template: kinds` passes | run 2026-12-25: `item template: kinds` PASS on desktop and phone360. The run as a whole: 53 steps passed, 2 failed (`map view` on both viewports, the known website finding WE-F1, not this feature) | passed (for the item template step) |

## Finding

**IT-F1 (FIXED: `default.bread` now has `"uses": 3, "maxUses": 3`; IT-08b is unskipped and passes. Originally confirmed in the harness; data only): the shipped template `default.bread` cannot be eaten.** `MUD.Core/ItemTemplates/general-templates.json` defines
`default.bread` with `"kind": "food"` and no `uses` / `maxUses`. `ToItem()` copies the template's uses (ITEM_TEMPLATES "Usable items"), so a clone, a search reward
or a shop item made from it has 0 uses and `eat bread` answers `There is nothing left of the loaf of bread.` Expected: a loaf can be eaten (the unit tests in
`FoodWandTests` use 3 servings). Steps: seeded library, creator types `clone default.bread` then `eat bread`. Likely cause: the template was made on the website
before food had uses and its stored shape was copied into the seed file without them (hypothesis for the history; the missing field is confirmed in the file).
The General Store stocks one `default.bread` (`MUD.Main/Content/default.yaml` line 193), so a bought loaf is probably equally empty (hypothesis; not run:
the shop stock path is not part of this pass). The seeder never overwrites an existing template, so the live database keeps the bread it has: a fix to the seed
file only reaches a fresh database. Fix is one data line (`"uses": 3, "maxUses": 3`, the count is a chosen value) and changes no behavior, so a fix card was filed
(see COVERAGE.md and the PR).

## Not executed

- Search reward taken in a room (`search` command with a template reward end to end): the reward is checked as stored; taking it is covered by the stealth and search
  passes at the unit level.
- Item template pages in the website beyond the harness step `item template: kinds` (edit and delete, kinds wand, shield, armor, clothing, pouch, knapsack,
  coins are listed in `website-e2e.md` as not driven).
- Real Mongo and the gRPC wire for item templates: not run (the RealMongo fixture has no item template case).
- `proto` (an empty stub per the spec), refreshing stale copies (spec: out of scope), shop stock from templates (shops pass).
