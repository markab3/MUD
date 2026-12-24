# Integration test coverage by feature

Index of what a player, creator or admin can do, end to end, and whether an integration pass has covered it. "Covered" here means a case list in
`docs/integration-tests/<feature>.md` that was run; unit tests under `MUD.Tests` and `MUD.Web.Tests` exist for many features and do not count as an
integration pass. Features were derived from `specs/` and from the command classes in `MUD.Core/Commands` (Living, Player, Creator, Admin).

Statuses: **not covered**, **covered** (date, PR), **findings open** (date, PR, finding ids). Pick a not-covered feature next; return to a feature
only after a fix for its findings has merged on hermes.

| Feature | Commands / surface (source) | Status |
|---|---|---|
| Communication | say, tell, chat, who, time (Player commands; SESSION_API channels) | **findings fixed**: 2026-12-20, PR in card t_29f12fd5 (see below); COM-F1, COM-F2 fixed with the casekeyword PR |
| Move and look | look, exits, room entry text, light too dark/bright (ROOM_LIGHT, ROOM_FILES) | **covered**: 2026-12-21, PR in card t_5fb93261; no findings; [move-and-look.md](move-and-look.md) |
| Get, drop, inventory | get, drop, inventory (ITEM_KINDS) | **findings fixed**: 2026-12-20, PR in card t_6a3c97c1 (see below); GDI-F1 fixed with the ordinal PR, COM-F1 (confirmed for get and drop) fixed with the casekeyword PR; [get-drop-inventory.md](get-drop-inventory.md) |
| Containers | put, get ... from, pouch/knapsack weight (ITEM_KINDS) | **covered**: 2026-12-21, PR in card t_b2ff6543; no findings; CON-20 (NPC death drops contents) and CON-21 (e2e harness) not executed; [containers.md](containers.md) |
| Wear and wield | wear, wield, remove, lower (LIVING_STATS Equipment, ITEM_KINDS) | **covered**: 2026-12-22, PR in card t_d561d9ab; no findings; WW-21 (e2e harness, no case for it) not executed; [wear-and-wield.md](wear-and-wield.md) |
| Eat, food and wands | eat, zap/use (wand verb), read (ITEM_TEMPLATES Usable items, ITEM_KINDS, SPELLS section 6) | **covered**: 2026-12-22, PR in card t_ea7ee880; no findings; EW-20 (e2e harness, no case for it) not executed; [eat-wand-and-read.md](eat-wand-and-read.md) |
| Fighting | attack, yield, stop, innate weapons, death (COMBAT) | **covered**: 2026-12-23, PR in card t_3948e861; no findings; FT-30 to FT-33 (dual wielding, offence by skill, NPC template innate weapons, wound command) not executed, FT-34 (e2e harness, no case for it) blocked by environment: Playwright wants chromium build 1259, only 1228 is installed; [fighting.md](fighting.md) |
| Wounds and conditions | wound, condition, status, healing (WOUNDS, LIVING_STATS) | **covered**: 2026-12-23, PR in card t_81761415; no findings; WC-30 to WC-33 (admin API calls, website pages, save and login round trip, offline players) not executed, WC-34 (e2e harness, no case for it) blocked by environment: Playwright wants chromium build 1259, only 1228 is installed; [wounds-and-conditions.md](wounds-and-conditions.md) |
| Stances | stance command, NPC starting stance (COMBAT, NPC_TEMPLATES) | **findings open**: 2026-12-22, PR in card t_6883641f; ST-F1 (no fix card, waits for the owner); ST-15 (e2e harness, no case for it) not executed; [stances.md](stances.md) |
| Spells and casting | cast, spells, components, books, teaching (SPELLS) | **covered**: 2026-12-23, PR in card t_04c3a3b7; no findings; SC-22 (website, not a feature) not applicable, SC-23 (e2e harness, no case for it) blocked by environment: Playwright wants chromium build 1259, only 1228 is installed; items and components, books by the creator route and NPC template file/API/editor not exercised; [spells-and-casting.md](spells-and-casting.md) |
| Skills and mastery | skills, skill modifiers, mastery, knowledge (SKILLS) | **findings open**: 2026-12-24, PR in card t_be2ce504; SK-F1 (no fix card, waits for the owner); SK-50 (website and admin API skills) not executed, SK-51 (e2e harness) blocked by environment: Playwright wants chromium build 1259, only 1228 is installed; [skills-and-mastery.md](skills-and-mastery.md) |
| Stealth | hide, search, reveal (STEALTH; search component of ROOM_FILES) | **covered**: 2026-12-22, PR in card t_0aa9d1fe; no findings; SL-30 (`hide` through the module host) not executed, SL-31 (e2e harness) blocked by environment: Playwright wants chromium build 1259, only 1228 is installed; [stealth.md](stealth.md) |
| Day, night and light | world clock, sunrise/sunset messages, night descriptions, light at night, `time` (WORLD_CLOCK, ROOM_LIGHT) | **covered**: 2026-12-23, PR in card t_947b27c2; no findings; DN-30 to DN-32 (area file keys, admin API and edit page fields, real heartbeat timer) not executed, DN-33 (e2e harness, no case for it) blocked by environment: Playwright wants chromium build 1259, only 1228 is installed; [day-night-and-light.md](day-night-and-light.md) |
| Account and session | score, save, quit, term, help, commands, chpwd (SESSION_API, GAME_LOOP 8.4) | **covered**: 2026-12-24, PR in card t_08bbf600; no findings; login and character creation left to the existing unit tests (`LoginSessionTests`, `CoreLoginApiTests`), AS-50 to AS-52 (real Mongo write, `Item Commands:` section, module host and telnet bytes) not executed, AS-53 (e2e harness, no case for it) blocked by environment: Playwright wants chromium build 1259, only 1228 is installed; [account-and-session.md](account-and-session.md) |
| Creator building | create, edit, build, clone, cd, ls, rm, dest, trans, tweak, proto, terraform, genmap, regen (ROOM_FILES, WEB_EDITING) | not covered |
| Area import and export | import, export, area YAML round trip (ROOM_FILES) | not covered |
| NPC templates | clone npc, template editor, behaviors (NPC_TEMPLATES, BEHAVIOR_CATALOGUE) | not covered |
| Item templates | item template library and clone (ITEM_TEMPLATES) | not covered |
| Terrain and generators | terrain types, generators, seed maps (TERRAIN_GENERATORS) | not covered |
| Admin commands | promote, shutdown, roles (ADMIN_API, ARCHITECTURE) | not covered |
| Admin API round trips | gRPC admin calls, audit rows (ADMIN_API) | not covered |
| Website pages | account, creator and admin pages, command catalogue (WEB, WEB_BLAZOR) | not covered |
| Modules | module host, supervisor, desert, temple, thieves guild, hello (MODULES, MODULE_*) | not covered |
| Game loop and runtime state | heartbeat, regen, persistence of runtime state (GAME_LOOP, RUNTIME_STATE) | not covered |

## Open findings

| Id | Feature | Summary | File |
|---|---|---|---|
| COM-F1 | Communication | A command keyword typed with a capital (`Say hi`, `SAY hi`, `Chat hi`) is accepted but the argument is lost: `StripKeyword` is case-sensitive, command resolution is not. Confirmed. **Fixed with this PR (casekeyword):** `StripKeyword` now matches the keyword ignoring case; the argument keeps the player's letters. | [communication.md](communication.md) |
| COM-F2 | Communication | `Tell cy hi` throws NullReferenceException in `TellCommand.ParseCommand` (same cause as COM-F1). Confirmed in the test harness. **Fixed with this PR (casekeyword):** same cause as COM-F1, and `ParseCommand` no longer reads a null. | [communication.md](communication.md) |
| GDI-F1 | Get, drop, inventory | A trailing number (`get sword 2`) is treated as a zero based index with an off-by-one bound in `Living.Match`: with two swords both are taken, `sword 1` means the second. Confirmed. Shared by every command that names an object. **Fixed with this PR (ordinal):** a trailing number N selects the Nth match counting from 1; 0 or a number beyond the count still returns all matches. | [get-drop-inventory.md](get-drop-inventory.md) |
| COM-F1 (extended) | Get, drop, inventory | Confirmed for `Get rock` / `Drop rock` too (argument lost); see COM-F1. **Fixed with this PR (casekeyword).** | [get-drop-inventory.md](get-drop-inventory.md) |
| ST-F1 | Stances | Going back to `stance dodge` and saving leaves the old `stance` (block or parry) in the stored player: dodge is omitted from the snapshot and `Player.SavedFields` writes a field-level `$set`, which never removes a field. The next login restores the old stance. Confirmed in the harness; the real Mongo write is read from code. Likely shared with other omitted-when-default player fields (hypothesis). Stance-only fix: one line in `SavedFields` as for the purse; a general fix touches persistence, so no card was filed and the owner is asked. | [stances.md](stances.md) |
| SK-F1 | Skills and mastery | A timed skill modifier that has run out stays in the stored player: the empty `modifiers` list is omitted from the snapshot and `Player.SavedFields` writes a field-level `$set`, which never removes a field. The next login brings the spent modifier back with the beats it had at the first save (e.g. Nebulosity active again). Confirmed in the harness; the real Mongo write is read from code. Same cause as ST-F1 (hypothesis that `wounds` and `guild` are affected too, not run). A modifiers-only fix is one line in `SavedFields`, but the shared cause is a persistence decision, so no card was filed and the owner is asked. | [skills-and-mastery.md](skills-and-mastery.md) |

Skipped automated cases: `StanceIntegrationTests.Stance_GoingBackToDodge_ReplacesTheStoredStance_ThroughTheFieldLevelSave` (ST-06b, finding ST-F1; fails when run unskipped);
`SkillsAndMasteryIntegrationTests.Modifier_AfterItRanOut_IsNoLongerStoredByTheNextSave` (SK-08, finding SK-F1; fails when run unskipped).
Earlier passes: `GetDropInventoryIntegrationTests.Get_WithTrailingNumber_TakesTheSecondOfTwoSwords` (GDI-F1) is no longer skipped. The COM-F1 and COM-F2 cases
(`MixedCaseKeyword_RunsTheCommandWithItsArgument`, `Tell_MixedCaseKeyword_DoesNotThrow_AndDelivers`, `Get_MixedCaseKeyword_TakesTheItem`, `Drop_MixedCaseKeyword_DropsTheItem`) are no longer skipped.
