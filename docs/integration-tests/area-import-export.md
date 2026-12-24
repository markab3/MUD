# Integration tests: area import and export (creator commands `import` and `export`)

Pass 2026-12-24 #3 (card t_ebfa9e7b, branch idletest-2026-12-24-3). Automated in `MUD.Tests/AreaImportExportIntegrationTests.cs` (ids IE-nn are in the
test comments). Each case types a line into `Player.DataReceivedHandler` of a real creator `Player` (Ann) or a non creator (Bob) in a real `Room` of a
real `World` (fake clock, no Mongo, no network). The world's creator command source gets the real `ImportCommand` and `ExportCommand`, built as the DI
container builds them but on in-memory repositories: `SyncRoomRepo` (stored documents with `$set`/`$setOnInsert` upsert semantics and a live room
cache that is refreshed after a write), `FakeAreaRepository`, `FakeNpcTemplateRepository`, `FakeItemTemplateRepository`. The content directory is a
throwaway directory under the scratch directory, deleted after each test.
Sources of expected results: `specs/ROOM_FILES.md` (file format, the area record, collision and re-import rules, what an export contains, light, night
text, room types), the `HelpText` and the message strings of `ImportCommand`, `ExportCommand`, `AreaFileService`, `AreaExportService`. Unit level checks
exist (`AreaImporterTests`, `AreaExporterTests`, `AreaExportRpcTests`, `AreaEntityTests`, `RoomKindTests`); this pass adds the typed creator flow and the
file on disk: what the creator sees, what is written to the store and to the content directory, in order.

Run: `dotnet test MUD.Tests --filter AreaImportExportIntegrationTests`.

Result of the run on 2026-12-24 (hermes at 09ff7a2 plus this branch): **25 passed (15 facts and 2 theories with 10 rows), 0 failed, 0 skipped**.
Whole `MUD.Tests`: 3497 passed, 0 failed, 2 skipped (the existing `StanceIntegrationTests...GoingBackToDodge...` (ST-F1) and
`SkillsAndMasteryIntegrationTests.Modifier_AfterItRanOut...` (SK-F1), not from this pass). No findings. Note: the first runs had failures that were wrong
expectations in my own test, corrected from the code and the spec, not from a production change: (a) the file key for night text is `nightDescription`,
not `night_long`; (b) a search property in `properties:` is the obsolete path and needs a reward, the skip/replace rule is about `behaviors:` entries;
(c) removing an exit from a room makes the hall `updated` (not `unchanged`) in the summary.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| IE-01 | non creator cannot import or export | Bob (no creator role) types `import t` and `export area t` with `t.yaml` in the content directory | no import or export result is shown; nothing stored; the file is as it was | as expected | passed |
| IE-02 | syntax errors | Ann types `import`, `import t fast`, `import t dry dry`, `import t dry replace dry`, `export`, `export area`, `export thing t`, `export area t extra` | one syntax line (`Syntax: import <area> [dry] [replace]` or `Syntax: export area <prefix>  \|  export room <full key>`); nothing stored, no area record | as expected (8 rows) | passed |
| IE-03 | bad name, missing file, no content directory | `import ../etc`, `import T.x`, `import nosuch`; a world with no `ContentDirectory`: `import t`, `export area t` | `Invalid area name. Use the area prefix, e.g. 'tower_of_aellioc'.` (twice); `No such area file: <dir>/nosuch.yaml`; `No content directory is configured (WorldSettings:ContentDirectory).` (twice) | as expected | passed |
| IE-04 | import a fresh file | file with rooms hall (exit north to study, reverse south, coords, feature) and study, header name and description; `import t` | `t: Import complete: 2 inserted, 0 updated, 0 unchanged, 0 orphaned.`, `created the area record for 't'.`, one `insert` line per room; stored rooms with Area, text, exits (the reverse exit `south` on the study), empty Items; area record with the file's name and description; Bob hears nothing | as expected | passed |
| IE-05 | dry run | `import t dry` | `Dry run: 2 inserted ...` with the insert lines; no rooms, no area record, no upsert at all | as expected | passed |
| IE-06 | re-import is idempotent | `import t` twice | second: `0 inserted, 0 updated, 2 unchanged, 0 orphaned.` and no further upsert; stored documents identical | as expected | passed |
| IE-07 | re-import keeps state, refreshes the live room | stored hall gets an item on the floor and an unknown field; a live hall is cached; file changes the short description; `import t` | `1 updated, 1 unchanged`; `update t.hall (ShortDescription...)`; stored text new; the item and the unknown field kept; the cached live room shows the new text | as expected | passed |
| IE-08 | invalid file | file with an exit to a missing room and a duplicate room key; `import t`; a file that is not YAML; `import bad` | `Import failed with N error(s); nothing was written.` with every error listed (at least 2); nothing stored; no area record | as expected | passed |
| IE-09 | rooms removed from the file | file loses the study and the hall's exit; `import t` | `0 inserted, 1 updated, 0 unchanged, 1 orphaned.`; `orphaned (kept): t.study`; the study is still stored | as expected | passed |
| IE-10 | area record never overwritten | area record `t` edited on the web; `import t` | no `created the area record` line; name and description unchanged | as expected | passed |
| IE-11 | behaviors skip and replace | hall with a `behaviors:` entry; change its config in the file; `import t`; `import t replace` | plain import: `already exists; skipped.` with the hint `Use 'import <area> replace' to replace stored entries.`, stored config kept; with `replace`: `behavior (...) replaced.` and the stored config is the file's | as expected | passed |
| IE-12 | export area | imported area, an item on a stored room's floor; `export area t` | `Exported 2 room(s) to <dir>/t.yaml`; the file has prefix, the area record's name and description, both rooms, no item; written without a byte order mark | as expected | passed |
| IE-13 | export never overwrites; unknown or invalid area | `t.yaml` exists; `export area t`; `export area nothing`; `export area Bad.Name` | `Not overwriting existing file: <path>. Move it aside and export again.` and the file unchanged; `Export failed; nothing was written.` + `error: No rooms belong to area 'nothing'.`; invalid prefix error; no file written | as expected | passed |
| IE-14 | export room | `export room t.hall`; `export room t.nothing` | the room's YAML lines shown, no file written; the unknown room: `Export failed; nothing was written.` + an `error:` line | as expected | passed |
| IE-15 | import, export, import into a fresh store | rich file (light 200, outside, night text, handles, adjectives); import; `export area t`; import the exported file in a second world | second import inserts 2; every `DefinitionFields` value equal between the two stores; importing the exported file again: `0 inserted, 0 updated, 2 unchanged` | as expected | passed |
| IE-16 | export keeps light, outside and night text, omits the default | as IE-15; read the exported file | `light: 200`, `outside: true`, the night text present; `light:` appears once (the study has the default 120) | as expected | passed |
| IE-17 | shop room round trip | study `type: shop` with `shop: {sellPercent: 120, buyPercent: 40}`; import; export | stored with the shop class name; the export has `type: shop`, `sellPercent: 120`, `buyPercent: 40`; importing the file again: 0 changes | as expected | passed |
| IE-20 | harness `scripts/e2e/run.sh` | `E2E_PHASES=main timeout 1200 bash scripts/e2e/run.sh` (the harness has no import or export case; tried to record the status) | n/a | mongod, core and land generation (48 rooms) started, then the driver died: `browserType.launch: Executable doesn't exist at /home/mark/.cache/ms-playwright/chromium_headless_shell-1259/chrome-headless-shell/...` (installed: `chromium-1228`, `chromium_headless_shell-1228`; the playwright package wants build 1259). The script stopped its services | **blocked by environment** |

Not executed (outside what the in-memory run can show; each needs the real repositories or another surface):
- IE-30: the real `RoomRepository` write (`UpsertFields` and `ReplaceDocument` against Mongo) and the refresh of a room a player stands in, through the live cache (the in-memory repository mirrors the documented refresh; the real one is not run).
- IE-31: the website's Export YAML button, the admin API `ExportArea` and its note line for generated rooms (`AreaExportRpcTests` covers the call at unit level; no website pass yet).
- IE-32: import of NPC templates, item template rewards (`x-gen`) and shop starting stock from a file, and `export` of the same; map re-import of generated rooms (`import` with `ReplaceGenerated`). Covered at unit level by `NpcTemplateTests`, `TemplateReferenceTests`, `ShopTests`, `MapReimportTests`; they belong to the NPC template, item template and terrain passes.
- IE-33: the startup import (`WorldSettings:ImportOnStartup`) and `ImportAll`.
- IE-34: import over a stored bank holding money (`KindChanges` refusal) and a kind change from room to shop.
