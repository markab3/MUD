# Integration tests: account and session (score, save, quit, term, help, commands, chpwd)

Pass 2026-12-24 #2 (card t_08bbf600, branch idletest-2026-12-24-2). Automated in `MUD.Tests/AccountAndSessionIntegrationTests.cs` (ids AS-nn are in the
test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects, attached to a recording front end sink (the interface
the telnet host sits behind: output, prompts, echo hiding, terminal pushes, close, session end), in a real `Room` of a real `World` (fake clock, fake
player repository with `$set` semantics, no Mongo, no network). Ann and Bob are in the hall, so who hears what is checked too. The players share the
world's own command queue, as they do live.
Sources of expected results: the `HelpText` and messages of `ScoreCommand`, `SaveCommand`, `QuitCommand`, `TermCommand`, `HelpCommand`, `CommandsCommand`,
`ChpwdCommand`; `specs/GAME_LOOP.md` 8.4 (logout), `specs/SESSION_API.md` (sink, terminal, session end), `specs/ARCHITECTURE_V2.md` and `specs/SKILLS.md` 4.4
(`commands`, `help <word>`), `PlayerAccounts.ValidatePassword` (the password rules, shared with the website). Unit level checks exist in `PasswordChangeTests`, `PlayerQuitTests`,
`TerminalHandlerTests`, `GuildAndScoreTests`, `LearnedCommandTests`; this pass adds the typed, multi player flows, the stored document after each
command, and the reload of that document.

Login and character creation (the pre-session steps of this feature in COVERAGE.md) are covered by `LoginSessionTests`, `CoreLoginApiTests`,
`RetiredLoginTests` and `LoginThrottleBehaviorTests` and are **not** repeated here. The website account page (password change there) belongs to the website pass.

Common precondition: Ann and Bob are logged-in players in the hall, each with a stored document. Run:
`dotnet test MUD.Tests --filter AccountAndSessionIntegrationTests`.

Result of the run on 2026-12-24 (hermes at f96e148 plus this branch): **36 passed, 0 failed, 0 skipped** (the help theory counts as 10). Whole `MUD.Tests`:
3471 passed, 1 failed, 2 skipped. The failure is `ModuleHandOverTests.IfTheNewBuildExitsTheOldOneKeepsServingTheTailIsReportedAndNothingElseChanges`
(timing of a module process, nothing to do with this pass): it passed 3 of 3 times when `ModuleHandOverTests` was run alone, so it is flaky under the load of
the whole suite (hypothesis, not investigated). The 2 skipped are the existing ST-F1 and SK-F1 cases. No findings. One wrong expectation in my own
first run, corrected from the spec, not from a production change: AS-23 first expected `help <unknown word>` to say something; `specs/ARCHITECTURE_V2.md`
says it says nothing (so a learned command the player does not know is not revealed), and the code does exactly that.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| AS-01 | score shows the sheet | Ann has guild thieves, 1234 experience; `score` | one message: `Score for Ann`, race, guild, experience, the six ability scores in the two documented lines, Health/Fatigue/Alacrity as `cur/max (pct%)`, `Coins: none`; Bob hears nothing | as expected | passed |
| AS-02 | score with no race or guild, with coins | race unset; `score`; 25 coins in the purse; `score` | `Race: none`, `Guild: none`, `Experience: 0`; later `Coins:` shows 25, `Health ... (100%)` | as expected | passed |
| AS-03 | save writes the character | experience 77; `save`; change experience and guild; `save` | `Saving...` (bold yellow markup) once per save; the stored document carries the new experience and guild each time and the unchanged password; Bob hears nothing | as expected | passed |
| AS-04 | save stores place and belongings | key in inventory; `save`; read the document back | stored location `t.hall`, the key in the inventory | as expected | passed |
| AS-05 | quit | experience 5; `quit` | `Thanks for playing!` only; status Offline; out of `World.Players` and the room; Bob hears `Ann leaves the game.` and `[Ann left Planar Realms]`; sink closed once and ended as `Quit`; the final save holds experience 5 (one field-level write) | as expected | passed |
| AS-06 | quit twice | `quit` twice | one farewell, one close, one end, one write | as expected | passed |
| AS-07 | quit in a fight | `attack bob`; Ann `quit` | the fight is gone for both | as expected | passed |
| AS-08 | quit in the middle of a prompt | `chpwd`; `quit` | prompt dropped, password unchanged in memory and in the store | as expected | passed |
| AS-10 | term, no argument | term `mudlet`; `term` | `Terminal currently set to: mudlet` | as expected | passed |
| AS-11 | term sets, pushes, saves | `term ansi`; `terminal MUDLET`; `save` | `Terminal type set to ansi.`, then `... mudlet.` (capitals and the alias accepted); the sink was told `ansi` then `mudlet`; the stored player has `mudlet`; Bob silent | as expected | passed |
| AS-12 | term, unknown type | `term vt100` | `Terminal type vt100 not recognized. Current types include: ansi, default, gmud and mudlet`; setting and sink unchanged | as expected | passed |
| AS-13 | terminal restored at login | `term gmud`; `save`; reload the document; attach to a new session | the new session's sink is told `gmud` at attach | as expected | passed |
| AS-20 | help, no argument | `help` | `What did you need help with?` | as expected | passed |
| AS-21 | help for default commands | `help save/quit/score/term/terminal/commands/chpwd/help/look/attack` | the framed `Help System` text with each command's `Syntax:` line (alias `terminal` resolves to term); Bob silent | as expected (10 rows) | passed |
| AS-22 | help term lists the types | `help term` | `Current types include: ansi, default, gmud and mudlet` | as expected | passed |
| AS-23 | help for an unknown word | `help nonesuchcommand` | nothing is said, to anyone (`ARCHITECTURE_V2.md`) | as documented | passed |
| AS-24 | help for a creator command | player `help build`; as creator `help build` | a player gets nothing; a creator gets the help frame | as expected | passed |
| AS-30 | commands for a player | `commands` | `Default Commands:` listing look, say, score, save, quit, term, help, commands, chpwd, attack, get, drop; no Learned, Item, Creator or Admin section | as expected | passed |
| AS-31 | commands for creator and admin | creator `commands`; add admin `commands` | `Creator Commands:` (with build) for a creator, no Admin section; both sections for a creator who is also admin | as expected | passed |
| AS-32 | commands lists learned commands first | known `hide`, `pick-pocket`; mastery 340 and 1000; `commands` | starts `Learned Commands:` then `hide (340/1000) and pick-pocket (mastered)`, before the default list | as expected | passed |
| AS-40 | chpwd full flow | `chpwd`; old password; new; new again | prompts `Current password: `, `New password: `, `Confirm new password: `, each with echo off then on; `Your password has been changed.`; no prompt left; memory and store hold the new password; neither password ever appears in what the player is shown | as expected | passed |
| AS-41 | password typed on the command line | `chpwd brandnew1` | `Do not type a password on the command line. You will be prompted for it.`, the prompt starts, nothing changed, the text never echoed back | as expected | passed |
| AS-42 | lines at the prompt are not commands | `chpwd`; `say oldsecret` | the line is taken as the (wrong) current password: `Password not changed.`; Bob hears no say | as expected | passed |
| AS-43 | wrong current password, throttle | three times `chpwd` + wrong password; then `chpwd` | `Password not changed.` each time; the fourth `chpwd` says `Too many failed password attempts. Please try again later.` with no prompt; password unchanged | as expected | passed |
| AS-44 | refused new passwords | too short; same as current; confirmation differs | `Passwords must be ... characters long.`, the same-password message, the mismatch message; password unchanged in memory and store each time | as expected | passed |
| AS-45 | password changed on the website meanwhile | store edited behind the player; `save`; `chpwd` with the old password; `chpwd` with the website password | the save does not put the old password back; the old password is refused; the website password works as the current one | as expected | passed |
| AS-46 | chpwd for a character with no stored document | document removed from the store; `chpwd` flow | success, and the whole character is stored | as expected | passed |
| AS-50 | login with the changed password, real Mongo write | seeded character logs in over the Session service; `chpwd`, old password, new, new again; read the stored player; quit; log in with the old password, then the new; restart the core and log in with the new | the stored `Password` is the new one and `_id`, `NameKey`, `roles` are unchanged; the old password is refused (`BadCredentials`), the new one works, also after a restart; the password never appears in what the player is shown | as expected (`AS50_ChangedPassword_IsWrittenWithAFieldLevelSetAndUsedAtTheNextLogin`). The stored document after the change holds the new password and every other field it had | **passed** |
| AS-51 | item commands in `commands` (a wand, a worn item supplying a verb) | n/a | `Item Commands:` section with the supplying item | the verbs of items are covered by the eat, wand and read pass; the section was not asserted here | **not executed** |
| AS-52 | `help` for a learned command through the module host; telnet bytes of `term` and `chpwd` (echo negotiation) | n/a | n/a | module host and telnet front end are not in this pass | **not executed** |
| AS-53 | harness `scripts/e2e/run.sh` | `E2E_PHASES=main bash scripts/e2e/run.sh` (it has no case for these commands; tried to record the status) | n/a | mongod, core, two seeded accounts and 48 generated rooms started, then the driver died: `browserType.launch: Executable doesn't exist at /home/mark/.cache/ms-playwright/chromium_headless_shell-1259/chrome-headless-shell-linux64/chrome-headless-shell` (installed: build 1228 only; the playwright package wants 1259). The script stopped its services | **blocked by environment** |

Not exercised: the website account page and password change on the website (website pass); a real telnet session; the autosave timer (`Player.DoHeartbeat`,
game loop pass); a save that fails in the persistence worker (`Saving failed; it will be retried.`, unit level in `PersistenceWorker` tests).
