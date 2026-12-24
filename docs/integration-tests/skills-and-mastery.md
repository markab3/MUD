# Integration tests: skills, timed modifiers, mastery and knowledge

Pass 2026-12-24 #1 (card t_be2ce504, branch idletest-2026-12-24-1). Automated in `MUD.Tests/SkillsAndMasteryIntegrationTests.cs` (ids SK-nn are in the
test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (fake clock, fake
repositories, no Mongo, no network): Ann and Bob in the hall, Cy in the cellar, so who hears what is checked too. Heartbeats are the world's own
(`World.doHeartbeat`, which runs the players' `DoHeartbeat` and `WoundedNpcs.Heartbeat`). `save` goes through the real `Player.Save` into a fake
repository that applies a field-level `$set` as the real one does; the stored document is then deserialised into a new `Player`.
Sources of expected results: `specs/SKILLS.md` (sections 3.1 to 3.8, 4.3, 4.4, 5, 6), `SkillsCommand`, `CommandsCommand`, `HeldFightingStyle`. Unit level
checks already exist (`SkillsTests`, `SkillsCommandTests`, `SkillModifierTests`, `MasteryTests`, `KnowledgeTests`, `LearnedCommandTests`); this pass adds the
typed, multi player flows, the world heartbeat clock, the typed `wield` and `lower` driving the fighting style, and the save, stored document and load round
trip of the new fields. Not repeated here: the Nebulosity spell raising dodging and a cast raising spell mastery by 5 (spells pass, SC-nn); the stance
defence reading the defensive skills in a fight (stances and fighting passes).

Why this feature was picked: it was the first feature in COVERAGE.md with no pass and with a real core surface (the `skills` and `commands` commands and
three stored fields); the website and admin API parts of skills belong to the website passes.

Run: `dotnet test MUD.Tests --filter SkillsAndMasteryIntegrationTests`.

Result of the run on 2026-12-24 (hermes at 014ee42 plus this branch): **20 passed, 0 failed, 1 skipped** (SK-08, finding SK-F1; run once with the skip
removed to confirm that it fails). Whole `MUD.Tests`: 3436 passed, 0 failed, 2 skipped (SK-08 and the existing ST-06b, finding ST-F1).

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| SK-01 | `skills` on a fresh player | Ann `skills` | `Skills for Ann` then thirteen lines in the order of SKILLS 3.1, each `  <Name>: 0 (beginner)`; Bob and Cy hear nothing; nothing saved | as expected | passed |
| SK-02 | levels and band edges | skills 299, 300, 599, 600, 1000, 5000; `skills` | 299 beginner, 300 expert, 599 expert, 600 great master, 1000 and 5000 great master; untouched skills 0 beginner | as expected | passed |
| SK-03 | arguments and keyword case | `skills slashing`, `skills   `, `Skills`, `SKILLS now please` | each prints the same text as plain `skills` | as expected | passed (4 data rows) |
| SK-04 | effective level in the list | dodging 250 with modifiers +40 and +20 (same source twice), parrying 50 with -80; `skills` | dodging 310 (expert; the band follows the effective level), parrying 0, stored levels 250 and 50 unchanged, three modifier entries | as expected | passed |
| SK-05 | a modifier runs out on the world heartbeat | modifiers of 3 and 5 beats on dodging 100; 2 beats, `skills`; 1 beat, `skills`; 2 beats | 157 after two beats, 107 after the third (first gone), both gone after five; no message to anyone on expiry; back to 100 | as expected | passed |
| SK-06 | a modifier on an NPC | creator clones an NPC rat, dodging 30 plus a 100 modifier of 2 beats; two world beats | 130 after the first beat, 30 after the second; the list is empty; the stored level is 30 | as expected | passed |
| SK-07 | a modifier is stored with its remaining beats | Nebulosity-style +100 for 60 beats, 10 beats, `save`, load | stored `modifiers` entry `source, skill, amount, remaining` = Nebulosity, dodging, 100, 50; the loaded player has effective 200, stored 100, remaining 50 | as expected | passed |
| SK-08 | an expired modifier is gone from the stored player | `+100` for 3 beats, `save`; 3 beats; `save` | the stored document has no `modifiers` (or an empty list); a reloaded player has none | the stored document still has `[{ source: "Nebulosity", skill: "dodging", amount: 100, remaining: 3 }]`; a reload brings the spent modifier back | **was failed (finding SK-F1); fixed with the savedfields PR, now passing** |
| SK-10 | `commands` lists learned commands first with mastery | known `hide`, `pick-pocket`, `search-quietly`; mastery hide 340, pick-pocket 1000; Ann `commands` | text starts `Learned Commands:` then `hide (340/1000), pick-pocket (mastered) and search-quietly (0/1000)`, before `Default Commands:`; no creator list; Bob and Cy silent | as expected | passed |
| SK-11 | no learned commands, masteries of unknown words | `commands` with no learned commands; then masteries of `fire-arrow` and `lock-pick` that are not known commands; `commands` | no `Learned Commands` section either time; the unknown masteries and their scores are not shown | as expected | passed |
| SK-12 | the score at the moment of typing, and the clamps | known `hide`; `commands`; add 990 twice; `commands`; add -2000; `commands`; bad keys | `(0/1000)`, then `(mastered)` (1980 clamps to 1000), then `(0/1000)` (below 0 clamps); `Hide`, `two words` and an empty key are refused and change nothing | as expected | passed |
| SK-20 | save and load of skills, mastery and knowledge | set skills, masteries, two knowledge items; `save`; deserialise | stored `skills`, `mastery`, `knowledge` documents as in SKILLS 3.2, 4.2, 5.2 (int32, knowledge in the order added); loaded player has the same levels, scores, active count 1, alchemy total 15, herbs 12, metallurgy 0 | as expected | passed |
| SK-21 | nothing stored when nothing was given; a stored 0 is present | fresh player `save`; then dodging set to 0, `save`; load | no `skills`, `mastery`, `knowledge`, `modifiers` fields; after the 0: `skills.dodging` is 0 and reloads present, blunt stays absent | as expected | passed |
| SK-22 | old, null and broken stored values | document without the fields; with nulls; with out-of-range levels and scores, a stranger key, a repeated guid, a bad guid, a 0 amount | empty values (all 0, no knowledge, no modifiers) for the first two; for the third: levels and scores clamped (-5 to 0, int max stays, 5000 to 1000), unknown skill and bad mastery key ignored, only the first valid knowledge item kept | as expected | passed |
| SK-30 | knowledge rules | add a guid, add it again with other amounts, bad guid forms, no tags, bad or repeated tag, amount 0, -4 and int max + 1, then int max | second add refused `GuidAlreadyAdded` and nothing merged; each other refusal named and nothing added; totals are 64 bit (10 + int max) | as expected | passed |
| SK-31 | knowledge and mastery are not shown by other commands | knowledge item and a mastery set; `score`, `skills`, `status` | no tag, guid, mastery key or the word mastery in any output; Bob silent | as expected | passed |
| SK-40 | held style follows typed `wield` and `lower` | torch (not a weapon), sword, shield, dagger, axe, spear, with skills set; wield and lower in turn | unarmed; torch is still unarmed; sword single weapon (500+300)/2 = 400; with shield weapon and shield (500+200)/2 = 350; sword and dagger dual wielding, main sword 550, offhand dagger (100+2x600)/3 = 433; axe two-handed 600; spear polearm 500; unarmed innate value (0+40)/2 = 20; Cy silent | as expected | passed |
| SK-41 | a modifier counts in the attack skill value only while it lasts | sword, single weapon +200 for 2 beats; 2 beats | 100, then 200 (100+300)/2, then 100 again; the stored level 100 never changes | as expected | passed |
| SK-50 | the website player editor and the admin API for skills (SKILLS 3.6) | n/a | n/a | website and admin API are the website passes; unit level checks exist in `MUD.Web.Tests` (`BlazorPlayerModuleTests`, skills settable) and `AdminApiTests` | **not executed** (not this feature's core surface) |
| SK-51 | harness `scripts/e2e/run.sh` | `E2E_PHASES=main E2E_OUT=... bash scripts/e2e/run.sh` (it has no skills case; tried to record the status) | n/a | mongod, core, two seeded accounts and 48 generated rooms started, then the driver died: `browserType.launch: Executable doesn't exist at /home/mark/.cache/ms-playwright/chromium_headless_shell-1259/chrome-headless-shell-linux64/chrome-headless-shell` (installed under `~/.cache/ms-playwright`: `chromium-1228`, `chromium_headless_shell-1228`; the playwright package wants build 1259). The script stopped its services | **blocked by environment** |
| SK-52 | gaining skills, mastery limit, prerequisites, granting knowledge, books | n/a | not built (SKILLS section 8) | n/a | **not executed** (nothing to test; deferred by the owner) |

## Finding SK-F1: a modifier that has run out comes back after the next login (FIXED with the savedfields PR, same fix as ST-F1; the Mongo write is read from code, not run)

**Fixed:** the same general fix as ST-F1 (the save `$unset`s an omitted `modifiers` list); SK-08 is un-skipped and passes. The text below is the finding as it was found.

- **Case:** SK-08 (`Modifier_AfterItRanOut_IsNoLongerStoredByTheNextSave`, was skipped with this finding named; now passing).
- **Expected** (SKILLS 3.8: modifiers are stored as the list `modifiers`, "omitted when empty, exactly as `wounds` are"; a modifier is in force until its
  beats have passed): after the modifier ran out and the player saved, the stored player carries no such modifier.
- **Actual:** with the modifier stored by a first `save` and then run out (`AgeSkillModifiers` removed it), the second `save` leaves the stored player
  unchanged: `modifiers: [{ source: "Nebulosity", skill: "dodging", amount: 100, remaining: 3 }]`. A deserialised player has the modifier back. The player
  gets the bonus again after a login, for the beats it had left at the first save.
- **Steps to reproduce:** `dotnet test MUD.Tests --filter SkillsAndMasteryIntegrationTests`, remove the `Skip` argument of
  `Modifier_AfterItRanOut_IsNoLongerStoredByTheNextSave`; the failure text names the stored modifier. In play: cast Nebulosity, `save` (or let the
  autosave run) while it is in force, wait out the 60 heartbeats, `save`, quit and log in again: Nebulosity is active again.
- **Likely cause (confirmed by the harness for the snapshot and the `$set`, read from code for Mongo):** `Living.ShouldSerializeSkillModifiers` is false for
  an empty list, so the snapshot omits `modifiers`; `Player.SavedFields` builds a field-level `$set` of the fields present (and special cases only the
  purse). `$set` never removes a field. Same cause as ST-F1 (stance omitted at the default); a general fix touches the persistence of every
  omitted-when-default player field (hypothesis: `wounds` and `guild` may be affected the same way; not run in this pass, `WoundsIntegrationTests` covers
  wounds).
- **Fix kind:** a modifiers-only fix is one line in `SavedFields` (write an empty list when `modifiers` is absent, as for the purse), but the
  same cause hits other fields, so the right fix is a decision about persistence of omitted fields. **No fix card filed; the owner is asked** (same rule
  as ST-F1).

## Other observations (not defects of behaviour)

- `specs/SKILLS.md` section 7 (Card 2) and the name of `SkillsCommandTests.ALivingWithNoSkillsShowsAllElevenAtZeroInTheBeginnerBand` still say eleven
  skills; the list in 3.1, the command and the test body have thirteen. A documentation and test naming slip only.

Not exercised: skills of an NPC shown through a typed command (an NPC takes no typed input; covered at unit level by `SkillsCommandTests`); the dead mark
in the `skills` header; the telnet front end; mastery of spells in `commands` (a spell key is not a command word).

## Real database and wire (card t_29c1df3a)

Same test as in stances.md, `STF1_SKF1_StanceAndExpiredModifier_AreRemovedFromTheStoredPlayer`.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| SK-F1 / SK-08 (real) | an expired modifier is removed from the stored player | stored player with `skills.dodging` 100 and a `Nebulosity` modifier of +100 with 2 beats; log in; `save` (the modifier is stored); wait for the REAL world heartbeat to run it out (`skills` back to the base level); `save`; read; restart | the second stored document has no `modifiers` field and still `skills.dodging` 100; after the restart `skills` shows no bonus | as expected (the whole test took 12 s, so the beat is short) | **passed** |
