# Integration tests: terrain and generators (seed maps to rooms)

Pass 2026-12-27 #1 (card t_a9d6494b, branch idletest-2026-12-27-1). Automated in `MUD.Tests/TerrainAndGeneratorsIntegrationTests.cs` (ids TG-nn are in
the test comments). The creator workflow is driven end to end: the shipped terrain library is seeded by the real `LibrarySeed.SeedIfFresh`, the creator
commands `genmap`, `import`, `regen` and `update` are the real classes built with their public constructors (the ones the world's DI scan uses) over
in-memory repositories (`FakeLibraryStore`, `FakeSeedMapRepository`, `SyncRoomRepo`, a recording audit store), the shipped `sample_land` and `sample_city`
maps are the input, the stored rooms become live `Room`s of a real `World`, and real `Player`s look and walk through `Player.DataReceivedHandler`.
The creator commands are called as `ICommand` (`ParseCommand` + `DoCommand`) and not typed, because the world's discovery would build them over the Mongo
that is not there; the player side is typed. No Mongo, no network.
Sources of expected results: `specs/TERRAIN_GENERATORS.md` (sections 3, 5, 6.2, 9, 15 to 18 and "Seed maps"), the `HelpText` of `GenMapCommand`, `ImportCommand`,
`RegenCommand` and `UpdateCommand`, `specs/ROOM_FILES.md`. Existing coverage: many unit tests (`TerrainGeneratorTests`, `MapReimportTests`, `RegenUpdateTests`,
`GenerationCommandTests`, `SeedMapTests`, `TerrainLibraryTests`); they test the pieces separately. This pass adds the chain a creator uses and what a player then
sees, which no test joined (`genmap` to `import` to walking the rooms, `regen` and `update` on rooms with a player and items in them).

Common precondition: the library is seeded from the embedded seed, plus one feature template `rock` on `default.grass` with chance 1 (so no case depends on a
dice roll); `sample_land.map.yaml` (8 x 6 cells, prefix `default`, seed `sample-land-1`, 48 rooms) is in the content directory's `maps` folder; Cy is a creator,
Ann a plain player. Run: `dotnet test MUD.Tests --filter TerrainAndGeneratorsIntegrationTests`.

Result of the run on 2026-12-27 (hermes at 0d1dfb6 plus this branch): **32 passed, 0 failed, 0 skipped** (25 test methods; two theories give the extra rows).
Whole `MUD.Tests` without RealMongo: 3630 passed, 0 failed, 1 skipped (NT-04b, an existing skip for NT-F2). Corrections made to my own test code while writing
it (not production changes): the command objects want the line with its keyword (the helper now adds it), `look` lists a feature only when it has a `roomLine`
(the seeded `rock` has none, so the case looks at the rock instead), and the `regen map` message for an unknown map (TG-O1) and for a map regen with the stored
seed (TG-F1) were different from what I had assumed.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| TG-01 | the generation commands are creator only | Ann runs `genmap sample_land`, `import default`, `regen here`, `update here` | `This is a creator only command. How did you get this?!`; no file, no room, no audit row | as expected (4 rows) | passed |
| TG-02 | genmap dry run | Cy `genmap sample_land dry` | one line `would write 48 rooms ... (dry run)`; no file | as expected | passed |
| TG-03 | genmap writes the file named by the map's prefix; same run again | Cy `genmap sample_land` twice | `wrote 48 rooms to <dir>/default.yaml. Run 'import default' to load them.`; then `unchanged (48 rooms)` and the file's timestamp is untouched; legend colours not in the file | as expected | passed |
| TG-04 | determinism across creators | two scenes, same map, seed and library, `genmap` | byte-identical files | as expected | passed |
| TG-05 | genmap argument errors | `genmap`, `a b c`, `sample_land wet`, `../sample_land`, `Sample_Land` | the syntax line, or `Invalid map name. ...`; nothing written | as expected (5 rows) | passed |
| TG-06 | unknown map | `genmap nowhere` | `No such map file: <dir>/maps/nowhere.map.yaml` | as expected | passed |
| TG-07 | no library | the library store has no `terrain_meta` document | `sample_land: the terrain library is not available, nothing written.` | as expected | passed |
| TG-08 | broken map | legend names an unknown template | `broken: map has errors, nothing written.` plus an `error:` line; no file | as expected | passed |
| TG-09 | the shipped `sample_city` map | `genmap sample_city` with the seeded library (`wall` has no terrain type record) | writes the file, no error, no warning (spec 18: no record, no content, no warning) | as expected | passed |
| TG-10 | import of the generated file | `import default`, then again | 48 rooms stored, each with `gen.map` `sample_land`, `gen.seed`, area `default`, all four terrains; second import `0 inserted, 0 updated, 48 unchanged` and the stored documents are identical | as expected | passed |
| TG-11 | the area record | after the library seed and after the import | area `default` exists | as expected (made by the library seed) | passed |
| TG-12 | the startup import (`ImportAll`) of the generated file over a hand-edited room | hand-edit a room's description, add a hand feature and an item; `AreaFileService.ImportAll` | spec 17: plain merge, a restart does not regenerate rooms | description is restored from the file (plain overwrite, spec 3.6), the hand feature is dropped, the item and `gen` stay; one room updated, 47 unchanged. Matches 3.6; the sentence in spec 17 "a restart never wipes hand edits" is true only for what the file does not author | passed (observation TG-O2) |
| TG-20 | what a player sees in a generated room | Walker in a grass room next to a river types `look` | `<short> (<key>)`, the long description with `A river flows just <dir> of here.` from a neighbour phrase, the exits line | as expected | passed |
| TG-21 | walking the whole generated land | typed exit names from one room, depth first, with the way back | every exit has the opposite exit back, leads inside the map; all 48 rooms reached; Walker ends where he started | as expected | passed |
| TG-22 | a generated feature | `look rock` | `A grey rock, version 1.` | as expected | passed |
| TG-30 | `regen here` on a hand-edited room with a player and an item in it | hand-edit description, add a hand feature; Cy `regen here` | `<key>: regenerated`; description and features back to the generator's output; exits, item and player kept; one audit row, marked applied; the player's `look` shows the generated text | as expected | passed |
| TG-31 | whole map regen with the stored seed; dry run with a new seed | `regen map sample_land`; `regen map sample_land dry seed another` | `0 regenerated, 48 unchanged`; the dry run says `Dry run:` and changes and audits nothing | as expected | passed |
| TG-32 | whole map regen with a new seed, then without | `regen map sample_land seed another`; `regen map sample_land` | new seed rewrites rooms and is stored; the plain regen "uses the stored seed" (the command's help) and changes nothing | the new seed rewrites rooms (stored `gen.seed` `another`); the plain `regen map` then regenerates all 48 rooms back to the map file's seed `sample-land-1`: it does not use the stored seed | **passed as an observation of TG-F1** (the assertion records present behaviour) |
| TG-33 | regen of a hand-authored room, of an unknown map and area | `regen default.study`, `regen map nowhere`, `regen area nowhere` | nothing changes, nothing audited | `default.study: not a generated room`; `regen map nowhere` prints `error: No such map: nowhere` then the count line; `regen area nowhere` prints `No generated rooms found for area 'nowhere'.`; nothing changed (observation TG-O1) | passed |
| TG-34 | `regen here seed another`, then `regen here` | | new seed stored in the room; a plain regen of the room uses it and changes nothing | as expected | passed |
| TG-40 | `update` after a library editor raised a feature template to version 2 | dry run, then `update <key>`, then again; a hand feature in the room | dry run changes nothing; `a grey rock [rock]: updated v1->v2`; the player's `look rock` shows version 2; description and hand feature untouched; second run `unchanged` | as expected | passed |
| TG-41 | `update` after the template was deleted | | `template deleted, left unchanged`; the player still sees the feature | as expected | passed |
| TG-42 | `update` of a hand-authored room and of an unknown map | | `not a generated room`; `No generated rooms found for map 'nowhere'.`; nothing audited | as expected | passed |
| TG-50 | the shipped library seed | `LibrarySeed.SeedIfFresh` twice | area `default`; 4 terrain types, 13 fragments, 4 feature templates, 12 phrases (spec 18); the second start does not reseed and keeps an admin's deletion | as expected | passed |
| TG-51 | scoping | every seeded fragment, feature and phrase | exactly one existing terrain type; a phrase's neighbour exists; the phrase text has `{dir}` | as expected | passed |
| TG-60 | harness `scripts/e2e/run.sh` (whole run) | `E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh` | all steps pass | exit code 1, **53 of 55 steps passed**; the 2 failures are `map view` on desktop and phone360, the open finding WE-F1 (overlapping coordinates, not stale checks, not this feature). The steps of this feature all passed: `generated room: update`, `generated room: regen (confirm)`, `terrain: create`, `terrain: edit`, `terrain: delete`, on both viewports. The harness's own `genmap sample_land` and `import default` succeeded (48 generated rooms) | passed for this feature (the 2 failures belong to WE-F1) |

## Findings

| Id | Kind | Expected | Actual | Steps | Likely cause | Status |
|---|---|---|---|---|---|---|
| TG-F1 | observation, possible defect (spec and help text unclear) | the help of `regen` says "The stored seed is used unless you give 'seed <value>'" for all its forms, so after `regen map M seed X` a plain `regen map M` would change nothing | `regen map M` takes the seed of the map file (`generator.seed`), so it regenerates every room and puts the old seed back; `regen <room>` does use the stored seed. A creator can give a whole map a new seed only through `regen map M seed X` and each later plain map regen undoes it (the rooms of one map can also end up with different seeds) | `genmap`, `import`, `regen map sample_land seed another`, `regen map sample_land` (TG-32) | `GenerationService.RegenerateMap` passes `newSeed` (null for a plain call) to `MapGenerator.Generate`, which then falls back to the map text's seed; the spec (section 9) names the stored seed for room regen only, so it may be intended for a map (a map regen is "like genmap then import") | hypothesis that it is intended and only the help text is loose; deciding it (make a plain map regen keep the stored seed, or say so in the help) is a behaviour decision, **no card filed, the owner is asked** |
| TG-O1 | observation | `regen map nowhere` and `update map nowhere` say the same thing | `update map nowhere` says `No generated rooms found for map 'nowhere'.`; `regen map nowhere` says `error: No such map: nowhere` followed by a `0 regenerated, 0 unchanged, ...` count line | TG-33, TG-42 | `RegenerateMap` goes straight to the service; the other forms select the keys first | cosmetic, no card |
| TG-O2 | observation (spec wording) | `specs/TERRAIN_GENERATORS.md` 17: "the startup `ImportAll` keeps the plain merge, so a restart never wipes hand edits" | the plain merge restores the file's description and drops hand-added features of a generated room at every start (TG-12); the items and the provenance stay (the only things checked) | TG-12 | the sentence means "does not replace generated rooms wholesale"; section 3.6 documents the merge | wording only; a creator who hand-edits a generated room must know a restart restores the file's text; no card |

No defect with a trivial fix was found, so no fix card was filed. No test is skipped.

## Not executed

- Real MongoDB: `StoreLibrary`, `TerrainLibraryRepositories`, `SeedMapRepository` and `RoomRepository.UpsertFields` of `gen` run only against fakes here (the RealMongo fixture in `MUD.Tests/RealMongo` has no terrain case). Not run; nothing claimed.
- The commands typed through the world's command discovery (the world builds `regen` and `update` over a real Mongo): the creator side is driven through `ICommand`; the typed path of `genmap`/`regen` is therefore not exercised (`GenerationCommandTests.WorldsCommandScanCanConstructRegenAndUpdateWithTheHostRegistrations` builds them from the scan).
- Admin API calls for regen, update, library and seed maps (`AdminApi`): covered by the existing unit tests `RegenUpdateTests`, `SeedMapTests`, `TerrainLibraryTests`; not driven again here.
- Website pages other than the harness steps above: the seed map pages (`/creator/maps`), terrain page filters and the map colouring by `gen.terrain` have no case in the default harness run.
- Bespoke terrain classes: `TerrainRegistry` ships empty (spec 15), so only the generic `Terrain` was exercised. Neighbour phrase merging and caps and the `Slots` order are covered only by the existing `TerrainGeneratorTests`.
- Export of generated rooms (spec 17: `AreaExporter` does not export `gen`/`templateId`): see the area import and export record.
- A map with rooms that left the grid (orphans after `regen map`): covered by `RegenUpdateTests.Regen_OfTheWholeMapReplacesEveryRoomAndReportsOrphans`.
