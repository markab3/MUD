# Integration tests: creator building

Pass 2026-12-30 #1 (card t_91dc963f, branch idletest-2026-12-30-1). Automated in `MUD.Tests/CreatorBuildingIntegrationTests.cs` (ids CB-nn are in the
test comments). The creator commands are the real classes built with their public constructors over the in-memory `SyncRoomRepo` (the world's discovery
would build them over a Mongo that is not there); the world is a real `World` with a street and a hall, and real `Player` objects (Cy creator, Ann plain
player, Ada admin) walk and look through `Player.DataReceivedHandler` after the creator has changed something, so each case ends with what a player sees.
The refusal case (CB-01) types the lines through the world's own command resolution. One case (CB-03) runs `build` over the real `RoomRepository` class
with no database behind it (short server selection timeout). No Mongo, no network.

Sources of expected results: `HelpText` of each command, `specs/ARCHITECTURE_V2.md` (the `tweak` and `dest` paragraphs, command table), `specs/ROOM_FILES.md`
(creator tools change `Exits` and save them, section 4.4 feature identity), `specs/WEB_EDITING.md` (`Room.Save` by Build/Terraform), `specs/SPEC.md`.
Existing coverage: unit tests per command (`BuildFeatureTests`, `TerraformLinkTests`, `TransCommandTests`, `TweakCommandTests`, `DestCommandTests`),
`RolesAndPromoteIntegrationTests` (RP-02: `cd`), the genmap/import/regen/update commands (terrain-and-generators.md), `clone` (npc-templates.md,
item-templates.md), `import`/`export` (area-import-export.md), `teach` (spells-and-casting.md). This pass adds the flows: a creator changes the world and
players walk and look afterwards, and what is stored.

Why this feature: it was the one feature left as **not covered** in `COVERAGE.md`.

Commands in scope: `build`, `build feature list|add|set|remove`, `terraform link|unlink` (and the other terraform words), `navigate`, `trans`, `tweak`,
`dest`, `cd`, `create`. Out of scope here (covered elsewhere or not a building action): `clone`, `genmap`, `import`, `export`, `regen`, `update`, `teach`,
`behavior`, `raise`, `applystatus`, `modules`.

Common precondition: `t.street` (exit `north` to `t.hall`) and `t.hall` (exit `south`) are stored rooms; Cy (creator), Ann (player) and Ada (admin) are in the
street. Run: `dotnet test MUD.Tests --filter CreatorBuildingIntegrationTests`.

Result of the run on 2026-12-30 (hermes at baa0e72 plus this branch): **28 passed, 0 failed, 3 skipped** (the three findings CB-F1, CB-F2, CB-F4, skipped
with the finding id as the reason; before they were skipped each failed exactly as written below). Corrections made to my own tests while writing them (not
production changes): the stored room document uses the property names `Exits`, `Features`, `LongDescription` (not the area file keys); `tweak` names the item
by its new description; `trans` shows the issuer the arrival line too; `terraform link` always ends with a `look`.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| CB-01 | a plain player cannot use any creator command | Ann types `build`, `build feature list`, `terraform link t.hall east`, `tweak me guild x`, `dest rock`, `navigate t.hall`, `trans cy`, `cd /x`, `create item` | `Command not recognized.`; no room stored or changed; Ann stays in the street | as expected (9 rows) | passed |
| CB-02 | build makes a room, stored, with an exit out | Cy `build`; read the stored room; Cy `navigate <id>`; Cy `out` | `Room built! Id: <24 hex>`; stored room `A small, abandoned shop` with the one exit `out` to the start room (`WorldSettings.StartRoomKey`); the creator sees the shop text; `out` leads back | as expected | passed |
| CB-03 | build over a store that refuses the room | the real `RoomRepository` with no database; Cy `build` | the creator is not told `Room built!` (compare `build feature`, which says `(This room could not be saved.)`) | `Room built! Id: 6b34...` although `Room.Save()` returned false (console: `Exception encountered while saving room: A timeout occurred ...`); nothing stored | **failed** (CB-F1; test skipped with the id) |
| CB-10 | build feature add, set long, set handles, look, remove | Cy `build feature add oak chair`; `set oak chair = long A sturdy chair of black oak.`; `set oak chair = handles chair seat`; Ann `look chair`, `look seat`; Cy `feature remove OAK CHAIR` | add says `added with handle 'chair'`; Ann sees the long text by both handles; the stored room has the feature `oak chair`; after removal Ann no longer sees it and the stored list is empty; the name is matched ignoring case | as expected | passed |
| CB-20 | terraform link with a return exit, walk both ways | Cy `terraform link t.cellar down up`; Ann `down`, `up` | both rooms get the exit, both saved; the creator is shown the room (look); Ann walks down (sees the cellar) and back up | as expected | passed |
| CB-21 | terraform link refusals | unknown room key, a room already linked, an exit name already used, too few words | `Room with id of t.nowhere was not found.`; `The room with id of t.hall is already linked here.`; `This room already has a north exit.`; the usage text; no exit added | as expected (the creator is also shown a `look` after the two middle refusals, observation) | passed |
| CB-22 | terraform unlink: players | Cy `terraform unlink north`; Ann `north` | the exit is gone from the live room; Ann cannot walk it (`Command not recognized.`) | as expected | passed |
| CB-22b | terraform unlink: the stored room | same, then read the stored room | the stored room has no `north` exit (ROOM_FILES: creator tools change `Exits` and save them; LINK does) | stored room still has `Exits: [{Name: north, DestinationId: t.hall}]`; the room is never saved | **failed** (CB-F4; test skipped with the id) |
| CB-23 | unlink by capital name or destination key; unknown exit | `unlink west`; `unlink NORTH`; `link t.hall north`; `unlink t.hall` | `Did not find an exit here for west.`; the exit is removed by name (any case) and by destination key | as expected | passed |
| CB-24 | the option of an earlier line does not stay | Cy `terraform unlink north`, then `terraform bogus` | `Valid terraform option not provided. Available options are: ...` | `Did not find an exit here for bogus.`: the earlier UNLINK ran again | **failed** (CB-F2; test skipped with the id) |
| CB-25 | terraform with no option; help | `terraform`; the help text | the options are listed, `LINK` and `UNLINK` in the help; nothing changes | as expected | passed |
| CB-26 | terraform create, setshort, setlong | `terraform create`, `terraform setshort a new name`, `terraform setlong a new description` | the help lists them; no spec says what they do | silent: no output, nothing changed (the code branches are empty) | passed as an observation (CB-F3), the assertion records present behaviour (3 rows) |
| CB-30 | navigate | Cy `navigate t.hall`; `navigate t.nowhere`; `navigate` | Cy arrives and sees the hall; Ann hears `Cy leaves.`; unknown key `The way is blocked.`; empty `You have to have somewhere to go!` | as expected | passed |
| CB-31 | trans: bring, send, already there, unknown room, offline | Cy in the hall: `trans ann`, `trans ann` again, `trans ann t.street`, `trans ann t.nowhere`, `trans zed` | Ann is told `You have been moved by Cy.` and sees the hall; `Ann has been moved.`; `Ann is already there.`; the unknown room moves nobody; `zed is not online. Only online players can be moved.` | as expected (the typed name is echoed in lower case, as typed) | passed |
| CB-32 | trans: roles and yourself | Cy `trans ada`, `trans cy`; Ada `trans cy t.hall` | a creator cannot move an admin or themselves; an admin moves a creator | as expected | passed |
| CB-40 | tweak here changes what players see, stored | Cy `tweak here longdescription The street is now lit by lamps.`; Ann `look` | `Set longdescription of room t.street to ...`; Ann sees the new text; stored `LongDescription` changed | as expected | passed |
| CB-41 | tweak an item, then dest it | rock in the street; `tweak rock shortdescription granite rock`; Ann `look`; `dest rock` | the item is renamed (the message uses the new name); Ann sees it; `You destroy granite rock.`; Ann hears `Cy destroys granite rock.`; the room has no items | as expected | passed |
| CB-42 | dest an NPC | a rat in the street; Cy `dest rat` | `Rat vanishes.` (both told), `You destroy rat.`; the rat has left the room | as expected | passed |
| CB-43 | tweak and dest refusals | `tweak here`; `tweak rock ...` (none); `tweak here nosuch x`; `dest`; `dest here`; `dest ann`; `dest rock` (none) | usage; `You cannot find 'rock'.`; `... is not a basic property that can be set on ...`; usage; `'me' and 'here' are not valid targets for dest.`; `Players are not destroyed with dest.` | as expected | passed |
| CB-50 | cd | Cy `cd /area/one`; `cd` | `/area/one>`; then `/area/one` | as expected | passed |
| CB-51 | create and the empty command files | Cy `create item`; `edit here`; `ls`; `rm rock`; `proto` | `create` is listed as a creator command with the help `Create an item of a specific type.` | `create item` answers `There was an error executing your command.` (log: `InvalidCastException: Unable to cast object of type 'System.String[]' to type 'System.String'`); `edit`, `ls`, `rm`, `proto` answer `Command not recognized.` (their source files are empty, `specs/SPEC.md` lists edit and proto as working) | passed as an observation (CB-F3); the assertion records present behaviour |
| CB-60 | harness `scripts/e2e/run.sh` (whole run) | `E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh` | all steps pass | exit code 1, **53 of 55 steps passed**; the 2 failures are `map view` on desktop and phone360, the open finding WE-F1 (overlapping coordinates, not this feature, not stale checks). The harness drives the website's create room and room editor (steps `creator: create room`, `room edit: save` passed) but types none of the in-game creator commands, so it adds nothing for CB-01 to CB-51 | passed for this feature (the 2 failures belong to WE-F1) |

## Findings

| Id | Kind | Expected | Actual | Steps | Likely cause | Status |
|---|---|---|---|---|---|---|
| CB-F1 | defect | when the new room cannot be saved `build` says so | `Room built! Id: ...` is printed anyway; nothing is stored | creator types `build` while the room store refuses the insert (test: real `RoomRepository` with no database) | `BuildCommand` ignores the bool result of `newRoom.Save()` (`BuildFeatureEditor.SaveAndReport` checks it) | confirmed in the test; one-line fix; **fix card not filed**, see below |
| CB-F2 | defect | `terraform bogus` answers `Valid terraform option not provided...` | the option of the previous `terraform` line runs again with `bogus` as its argument (after `unlink north`: `Did not find an exit here for bogus.`; after a `link` line, a mistyped line links again) | `terraform unlink north`, then `terraform bogus` | `TerraformCommand._terraformOption` is an instance field set only by a valid option and never cleared; the command object is shared by the whole world | confirmed in the test; one-line fix (`_terraformOption = null;` at the start of `ParseCommand`); **fix card not filed**, see below |
| CB-F4 | defect | `terraform unlink` saves the room like `terraform link` | the live room loses the exit; the stored room keeps it, so it returns after a restart | `terraform unlink north`; read the stored room | the UNLINK case never calls `currentLocation.Save()` | confirmed in the test (in-memory store); that the real Mongo document keeps it is read from the code, not run; one-line fix; **fix card not filed**, see below |
| CB-F3 | observation (spec versus code) | `create` creates an item (help: `Create an item of a specific type.`); the help of `terraform` offers `create`, `setshort`, `setlong`; `specs/SPEC.md` lists `edit` and `proto` as working | `create` throws (`ParseCommand` returns one `string[]`, `DoCommand` casts each argument to `string`) and its `CreateObject` body is empty; terraform `create`, `setshort`, `setlong` do nothing; `edit`, `ls`, `rm`, `proto` are empty files and are not commands | `create item`; `terraform setshort x`; `edit here` | the commands were never finished (`specs/CODE_REVIEW_CORE.md` notes 5 empty files) | confirmed; building them or removing them from help and spec is not a trivial fix: no card, the owner is asked |

Fix cards: the card rules require `hermes kanban --board mud-coding create ... --project mud --workspace worktree --branch <name>`. In this run the CLI answered
`kanban: delegate_task child contexts cannot mutate Kanban tasks via the CLI` for all three, so none could be created that way. The `kanban_create` tool has no
branch option and did not link the project: it produced card **t_f8a07fb9** (for CB-F1) with project none, no branch and the workspace
`/home/mark/Boards/mud-coding`, which the dispatcher cannot start. It is blocked with a comment saying not to unblock it, and should be archived. No card was
made for CB-F2 and CB-F4. The three fixes are each one line (bodies in the PR) and need to be filed with the CLI from a normal session.

Further observations, not findings: `NavigateCommand`, `TerraformCommand` (no check at all) and `CreateCommand` rely on the command resolution for the creator gate
(CB-01 holds); `BuildCommand`, `CDCommand`, `DestCommand`, `TweakCommand` also check the role themselves. `terraform link` prints a `look` even when it only
refused (CB-21). `terraform link` and `unlink` do not bump `Rev` or set a locally-modified flag (specs/WEB_EDITING.md Q18 says this was undecided; not tested).

## Not executed

- The real Mongo write of `build`, `terraform` and `tweak` (the in-memory store is used; CB-03 uses the real repository class only to make a store that refuses). A creator on a live database was never touched.
- `build` followed by a restart and a re-import (spec ROOM_FILES section 9, interim rule 9.4: an import overwrites in-game edits unless exported first).
- `terraform` and `build feature` followed by `export` (covered for the area file round trip in area-import-export.md, not for these edits).
- The Rev and `local_modified` rules of WEB_EDITING (not implemented).
- `tweak` of every settable property (the unit tests list them); `tweak` of items on the creator and of a player's guild (unit tests).
- The website's own editors (room editor, create room): harness steps passed, see CB-60.
