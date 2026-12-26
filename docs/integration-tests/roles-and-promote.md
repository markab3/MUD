# Integration tests: roles and the admin command promote

Pass 2026-12-25 #2 (card t_51655173, branch idletest-2026-12-25-2). Automated in `MUD.Tests/RolesAndPromoteIntegrationTests.cs` (ids RP-nn are in the
test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects (Ada admin, Bob plain player, Cy creator) in a real
`Room` of a real `World` (fake clock, fake repositories, no Mongo, no network); the commands are the ones the world discovers itself. A saved character
is read back from the fake player repository's stored BSON document.
Sources of expected results: `MUD.Core/Components/Roles.cs` (creator, admin, currentDirectory; admin is the highest role), the `HelpText` of
`PromoteCommand` (`promote <player> to <rank>`, ranks player, creator, admin), the command resolution (`Living.ResolveCommand`: admin commands only for
admins, creator commands for creators), the `commands` listing, `specs/ARCHITECTURE_V2.md` (command discovery, `promote` is an Admin command),
`specs/CONFIGURATION.md` 4 (admin command `shutdown`). Existing coverage: the website's role change through the admin API (`AdminApiTests.Players.cs`)
and the harness phase `roles`; this pass adds the in-game command, which had no test at all (`grep promote MUD.Tests` found only module and API tests).

Common precondition: Ada (admin), Bob (player) and Cy (creator) are logged in, in the same room. Run:
`dotnet test MUD.Tests --filter RolesAndPromoteIntegrationTests`.

Result of the run on 2026-12-25 (hermes at 7682a5a plus this branch): **25 passed, 0 failed, 2 skipped** (the two findings RP-F1 and RP-F2, skipped with the
finding id as the reason). Whole `MUD.Tests`: 3592 passed, 0 failed, 10 skipped (7 RealMongo, NT-04b, and these 2) before RP-40 was added; the RP file
was re-run alone after it. Before they were skipped, the two finding cases failed exactly as written below. Corrections made to my own tests while writing
them (not production changes): `Player.Save` shows the saved player a `Saving...` line (RP-F3), and an admin promoting themselves gets both lines.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| RP-01 | promote is not available to a player or a creator | Bob and Cy type `promote bob to creator` and `promote` | `Command not recognized.`; no role changes; Ada hears nothing | as expected | passed |
| RP-02 | creator commands are not available to a player | Bob `cd /area/one`; Cy `cd /area/one` | Bob: `Command not recognized.`; Cy: `/area/one>`, current directory stored | as expected | passed |
| RP-03 | an admin has the creator commands as well; a creator has no admin command | Ada `cd /x`, Ada `promote bob to player`; Cy `promote bob to player` | Ada runs both; Cy: `Command not recognized.` | as expected | passed |
| RP-04 | `commands` lists the sections by role | Bob, Cy, Ada `commands` | Bob: Default only; Cy: Default and Creator, no `promote`; Ada: Default, Creator and Admin, `promote` under Admin | as expected | passed |
| RP-05 | `help promote` | Ada, Bob, Cy `help promote` | Ada: syntax and `player, creator and admin`; Bob and Cy: nothing (help resolves through the caller's own commands, as `help` of an unknown command says nothing, see AS-23) | as expected | passed |
| RP-10 | promote a player to creator | Ada `promote bob to creator` | Ada: `Bob has been promoted to creator.`; Bob told `You have been promoted to creator.`; creator true, admin false; Bob may use `cd` at once; Bob still has no `promote`; the stored document has `roles.creator` true | as expected (Bob is also shown a `Saving...` line first, RP-F3) | passed |
| RP-11 | promote to admin | Ada `promote cy to admin`; Cy then `promote bob to creator`; Ada `promote bob to admin` | creator and admin both true, stored; the new admin can promote and sees the Admin section; a plain player promoted straight to admin gets both roles | as expected | passed |
| RP-12 | promote to player (demote) | Cy `cd /area/one`; Ada `promote cy to player` | both roles false, current directory cleared, stored; `cd` no longer recognized; `commands` has no Creator section | as expected | passed |
| RP-13 | admin to creator | Ada `promote cy to admin`; Cy `cd /keep`; Ada `promote cy to creator` | creator true, admin false, current directory kept, no `promote` any more, stored | as expected | passed |
| RP-14 | an admin promotes and demotes themselves | Ada `promote ada to admin`; `promote ada to player`; `promote ada to admin` | allowed (no last admin guard in the command, unlike the website's `LastAdmin` rule); Ada gets both message lines; after demotion `Command not recognized.` | as expected | passed |
| RP-20 | unknown player | Ada `promote nobody to admin` | `Could not find player nobody.` | as expected | passed |
| RP-21 | a stored character who is not logged in | Bob removed from the world's players; Ada `promote bob to creator` | `Could not find player bob.`; stored roles unchanged (only logged-in players are searched) | as expected | passed |
| RP-22 | invalid rank | Ada `promote bob to wizard` | `wizard is not a valid rank. Available ranks include player, creator and admin.`; nothing changes | `bob is not a valid rank. Available ranks include player, creator and admin.`; nothing changes | **failed** (finding RP-F1; test skipped) |
| RP-23 | missing or misplaced parts | `promote`, `promote bob`, `promote bob to`, `promote bob admin`, `promote to admin` | `Could not match input. Syntax: promote <player> to <rank>`; nothing changes | as expected | passed |
| RP-24 | case of name and rank | `promote BOB to CREATOR`, `promote bOb to Creator` | promoted to creator (lowercased) | as expected | passed |
| RP-25 | capital keyword | Ada `Promote bob to creator` | same as the lowercase line | `Could not match input. Syntax: promote <player> to <rank>`; nothing changes | **failed** (finding RP-F2; test skipped) |
| RP-26 | trailing space | Ada `promote bob to creator ` (trailing space) | observed behaviour recorded | `Could not match input...`; nothing changes (the regex is anchored; the line is not trimmed) | passed (observation of present behaviour, not asserted by a spec) |
| RP-27 | promote to the rank already held | Ada `promote cy to creator` | announced again, state unchanged | as expected | passed |
| RP-30 | roles survive a save and reload | Ada `promote bob to admin`; Bob `save` | stored `roles.creator` and `roles.admin` true, also after an ordinary save; other fields kept | as expected | passed |
| RP-31 | privacy | Ada `promote bob to creator` | Cy, in the same room, hears nothing | as expected | passed |
| RP-40 | `shutdown` | Ada `shutdown`; Ada `commands` | `specs/CONFIGURATION.md` 4 names an admin command `shutdown`; the code has an empty `ShutdownCommand.cs` | `Command not recognized.`; the Admin section lists only `promote` | **passed as an observation of RP-F4** (the assertion records present behaviour and must change when the command is built) |
| RP-50 | the website role change and the live player following it | harness phase `roles`; `AdminApiTests.AnAdminPromotesAndTheLivePlayerFollowsWithoutNeedingToLogInAgain` | creator lowered to player in the editor: stale circuit refused, creator UI gone, creator pages denied | harness: 5 of 5 `roles:` steps **passed** (run below); the unit test belongs to the existing suite | passed |
| RP-51 | harness `scripts/e2e/run.sh` (whole run) | `E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh` | all steps pass | exit code 1, **53 of 55 steps passed**; the 2 failures are `map view` on desktop and phone360, the open finding WE-F1 of the website pass (overlapping coordinates, not this feature, not stale checks). The rest of the run: Chromium started normally (build 1259 is installed now; the earlier "only 1228" block is gone) | passed for this feature (the 2 failures belong to WE-F1) |

## Findings

| Id | Kind | Expected | Actual | Steps | Likely cause | Status |
|---|---|---|---|---|---|---|
| RP-F1 | defect | `promote bob to wizard` answers `wizard is not a valid rank. ...` | answers `bob is not a valid rank. ...` | log in as an admin; `promote bob to wizard` | `PromoteCommand.DoCommand` formats `commandArgs[0]` (the player) in the invalid rank message instead of `commandArgs[1]` | **confirmed** (test failed, code read); fix card **t_342e6fbb** filed blocked (one word) |
| RP-F2 | defect | `Promote bob to creator` behaves like the lowercase line | `Could not match input. Syntax: ...` | as an admin, `Promote bob to creator` | resolution ignores case (`CommandSource.GetCommandFromInput`) but `PromoteCommand.ParseCommand` uses a case-sensitive regex; same class as COM-F1 | **confirmed** (test failed, code read); fix card **t_64d6b887** filed blocked (`RegexOptions.IgnoreCase`) |
| RP-F3 | observation | not specified | the player being promoted is shown `Saving...` before `You have been promoted to ...` because `PromoteCommand` calls `recipient.Save()` and `Save` prints the save line | `promote bob to creator`, read Bob's output | `Player.Save` always tells the player; may be intended (same line as the `save` command) | hypothesis that it is acceptable; no card, owner may decide |
| RP-F4 | observation (spec versus code) | `specs/CONFIGURATION.md` 4: "Stop/shutdown in-game: admin command `shutdown`" | no such command: `Commands/Admin/ShutdownCommand.cs` is a 0 byte file; `specs/ARCHITECTURE_V2.md` lists it as not implemented | admin types `shutdown` | the command was never built; the configuration spec is out of date or the command is wanted | **confirmed**; building a command or editing the spec is not a trivial fix, so no card, the owner is asked |

A further observation, not a finding: `PromoteCommand` has its admin check commented out (`This is an admin only command. How did you get this?!`); the
role gate is the command resolution (RP-01), so it holds. A player cannot reach the command, but if another route ran it (a module, a behavior) there is no
second check in the command (hypothesis, not run).

## Not executed

- Admin API (`UpdatePlayer` with a role) and the website player edit page beyond the harness phase `roles`: existing unit tests (`AdminApiTests.Players.cs`) and the harness steps; no new cases.
- Promotion of a player in a core running against a real Mongo (the in-game command's `Save` write): the fake repository's stored document was read; the real `$set` of `roles` was not run here.
- Telnet bytes and the module host.
