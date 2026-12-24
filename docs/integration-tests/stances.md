# Integration tests: stances

Pass 2026-12-22 #3 (card t_6883641f, branch idletest-2026-12-22-3). Automated in `MUD.Tests/StanceIntegrationTests.cs` (ids ST-nn are in the test
comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in a real `Room` of a real `World` (fake clock, fake
repositories, no Mongo, no network): Ann and Bob in the hall, Cy in the cellar, so who hears what is checked too. Fights run through the world's
heartbeat (three beats a round) with `FixedDice`. Sources of expected results: `specs/COMBAT.md` R2 (the command, the fallback, the default), R3
(defence numbers), the stored-field table (`stance`, omitted for dodge), `specs/NPC_TEMPLATES.md` (`stance` field, `ToNpc`), the help text and messages of
`StanceCommand`. `CombatResolutionTests` already unit tests `Stance.Defence`, the command and the stored word; `CloneNpcTests` the starting stance of a
clone. This pass adds the typed flows, the room and other players, the change of defence when items are wielded and lowered in a running fight, save
and load, and a fight against a cloned NPC.

Not in this pass: damage and wounds as such (Fighting and Wounds passes), the shield scaling formula beyond one example (unit tested), a spell attack
against a stance (spec Open point 5, undecided), the NPC template editor (the website has no stance field; COMBAT.md Open point 4). The end-to-end harness
`scripts/e2e/run.sh` (**not executed**): the feature has no website surface (the player editor and the NPC template page show no stance) and the harness
has no stance step, so there is nothing for it to drive. The machine has mongod, the mongo shell and Playwright, so this is not blocked by environment;
there is simply no case for it.

Common precondition: Ann, Bob in the hall and Cy in the cellar are logged-in players with empty hands and default stance. Fight scene ("Duel"): Ann
wields a sharp sabre by typing `wield sabre` (slashing, miss line 25, bands scratch 25-54, gash 55-84, slashing 500 and single weapon 300, so offence 40)
and types `attack bob`. Bob has dodging 300 (defence 30), parrying 700 (defence 70), shields 600. The dice give Ann's roll 50: against dodge net 60 (a
gash), against a parry of 70 net 20 (below the miss line 25: a miss), against a tower shield (scaling 120, defence 72) net 18 (a miss). Bob's own attacks
are given a roll of 0 so that they miss.
Run: `dotnet test MUD.Tests --filter StanceIntegrationTests`.

Result of the run on 2026-12-22 (hermes at 305bdb0 plus this branch): **20 passed, 0 failed, 1 skipped** (the skipped case was ST-06b, finding ST-F1, run
once with the skip removed to confirm that it failed: `the stored stance is still block`). Whole `MUD.Tests`: 3302 passed, 0 failed, 1 skipped.
Update (ST-F1 fixed, branch savedfields): ST-06b is no longer skipped and passes; the save now removes every omitted-when-default player field from the
stored document (see the finding below).

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| ST-01 | default stance shown | `stance` with nothing set | `Your stance is dodge.` to Ann only; Bob and Cy silent; nothing saved | as expected | passed |
| ST-02 | set each word and read it back | `stance parry`, `stance`, `stance block`, `stance`, `stance dodge`, `stance` | `You take a <word> stance.` then `Your stance is <word>.`; Bob and Cy hear nothing; Bob stays dodge | as expected | passed |
| ST-03 | same stance twice | `stance block` twice | the same sentence twice (`You take a block stance.`) | as expected | passed |
| ST-04 | not a stance word | `stance run`, `stance parry now`, `stance dodge,parry`, `stance 1` after `stance parry` | `Syntax: stance <dodge\|parry\|block>`; the stance stays parry; Bob silent | as expected | passed (4 rows) |
| ST-05 | case and spaces | `Stance block`, `STANCE Block`, `stance BLOCK`, `stance   block  ` | `You take a block stance.` each (the first two are regression checks for COM-F1) | as expected | passed (4 rows) |
| ST-06 | stored with the player | `save`; `stance block`; `save`; the saved document is deserialised | dodge: no `stance` field; block: `stance` is `block`; the loaded player is in block | as expected | passed |
| ST-06b | going back to dodge is saved | `stance block`, `save`, `stance dodge`, `save` | the stored document no longer says block (field absent or `dodge`) | the stored document still said `block` (before the fix) | **was failed (finding ST-F1); fixed, now passing** |
| ST-07 | the command does not save | `stance parry` | nothing saved by the command itself (stored with the next save) | as expected | passed |
| ST-08 | parry with no weapon falls back | Duel; Bob `stance parry` (nothing held); one round, roll 50 | `You take a parry stance.`; defence is dodge 30, so net 60 is a gash on Bob; `stance` still says parry | as expected | passed |
| ST-09 | wield and lower change the defence at once | Duel; Bob parry; Bob `wield sword`, round; `lower sword`, round; `wield sword`, round (roll 50 each) | with the sword: parry 70, net 20, `You miss` to Ann, no wound; after lowering: a gash; wielded again: a miss again; stance stays parry | as expected | passed |
| ST-10 | block needs a Shield | Duel; Bob block; `wield torch` round; `lower torch`, `wield sword` round; `lower sword`, `wield shield` round | a torch and a sword are not shields: gash, gash; the tower shield (scaling 120) gives 600 x 120 / 1000 = 72: a miss, no third wound | as expected | passed |
| ST-11 | dodge ignores held items; switching | Duel; Bob holds the shield in dodge; `stance block`; `stance dodge` | dodge: a gash even with the shield; block: a miss; back to dodge: a gash | as expected | passed |
| ST-12 | an innate weapon is not a held weapon | Duel; Bob has his default fists and feet, `stance parry` | Bob attacks with his fists; his parry still falls back to dodge: gash | as expected | passed |
| ST-13 | cloned NPC starting stance | Ann (creator) `clone npc t.knight` (template stance block, no inventory); the knight has shields 900; Ann attacks it, one round, roll 50 | the knight starts in block (`Stance` block); holds nothing, so it defends as dodge (30): a gash; its stored stance stays block | as expected | passed |
| ST-14 | template with an explicit dodge | clone an NPC from a template with `Stance = "dodge"` | the NPC is in dodge and stores nothing (`ShouldSerializeStoredStance` false) | as expected | passed |
| ST-15 | harness `scripts/e2e/run.sh` | run the end-to-end harness | n/a: no website surface and no stance step in any phase | not executed (no case; not blocked) | **not executed** |

## Finding ST-F1: a player who goes back to dodge gets the old stance back (FIXED with the savedfields PR; the Mongo write is read from code, not run)

**Fixed (owner decision 2026-12-24, a general fix):** a player save now makes the stored document equal the live player. `Player.AbsentFields` lists the document
fields of the Player class that the snapshot omits at their default; the save sends them as `PersistRequest.Unset` and the writer `$unset`s them in the same
update as the `$set`. The hand-written empty-purse patch is gone. Tests: `PlayerSavedFieldsTests` (every omitted-when-default field, both write paths) and
ST-06b, un-skipped. The text below is the finding as it was found.

- **Case:** ST-06b (`Stance_GoingBackToDodge_ReplacesTheStoredStance_ThroughTheFieldLevelSave`, was skipped with this finding named; now passing).
- **Expected** (COMBAT.md stored-field table: `stance`, default dodge, omitted when dodge; "persisted with the player's document and saved with the player"): after
  `stance dodge` and a save, the stored player says dodge or says nothing.
- **Actual:** the stored document still has `stance: "block"` after `stance block`, `save`, `stance dodge`, `save` (the harness's fake repository applies a
  field-level `$set` as the real one does). The next login loads the player in block (or parry) again, silently.
- **Steps to reproduce:** `dotnet test MUD.Tests --filter StanceIntegrationTests`, remove the `Skip` of ST-06b, run it. In game: `stance block`, `save`,
  `stance dodge`, `save`, log out, log in, `stance`: expected `Your stance is dodge.`, predicted `Your stance is block.` (the game run itself was not done).
- **Likely cause (confirmed by reading):** `Living.ShouldSerializeStoredStance` omits the field for dodge. `Player.SavedFields` copies the fields present in the
  snapshot into a `$set` (`Repository.UpdateFields`, `PersistKind.SetFields`), which never removes a field that is absent. The code already knows this for
  the empty purse (`SavedFields` writes an empty list "a field-level $set of what is present would leave the old coins stored"). The same hole very
  likely exists for every other field a player omits when empty or default (knowledge, skills, other `ShouldSerialize` fields); not tested here, a hypothesis.
- **Fix kind:** the stance only fix is one line in `SavedFields` (as for the purse: `if (!set.Contains("stance")) { set["stance"] = "dodge"; }`), but the cause is
  shared with other omitted fields, so a general answer touches how players are persisted. **No fix card filed**; this waits for the owner's confirmation.
- **Consequence in play:** a player who sets dodge again does not keep it across logins and is back in block or parry. It only changes the defence
  while a shield or weapon is held; otherwise the defence falls back to dodge anyway.

Not exercised: a stance set by an NPC behavior or script through `Living.ResolveCommand`; the stance of a living in a fight with a dual wielder (two blows
against one defence, COMBAT.md R8, unit tested); a stored stance word that is not valid on load (`CombatResolutionTests`).

## Real database and wire (card t_29c1df3a)

`STF1_SKF1_StanceAndExpiredModifier_AreRemovedFromTheStoredPlayer` (see [README.md](README.md)), real core and mongod, hermes at the savedfields merge (36fe6d8).

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| ST-F1 / ST-06b (real) | going back to dodge removes the stored stance | log in; `stance block`; `save`; read the player; `stance dodge`; `save`; read again; restart; `stance` | `stance: "block"` stored, then no `stance` field at all, then `Your stance is dodge.` after the restart | as expected: the `$unset` of the fix works against real Mongo | **passed** |
