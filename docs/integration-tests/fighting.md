# Integration tests: fighting (attack, yield, rounds, innate weapons, armor, ending, death)

Pass 2026-12-23 #1 (card t_3948e861, branch idletest-2026-12-23-1). Automated in `MUD.Tests/FightingIntegrationTests.cs` (ids FT-nn are in the test
comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (fake clock, fake
repositories, fixed dice, no Mongo, no network): Ann and Bob in the hall (Dan joins it where a bystander is needed), Cy in the cellar
(hall --north--> cellar), so who hears what is checked too. Rounds run through the world's own heartbeat (`World.doHeartbeat`, three heartbeats a
round), so the tick, the order of the dice and the simultaneity are the live ones.
Sources of expected results: `specs/COMBAT.md` (command tables, the tick, texts, innate weapons, ending, yield, death, R1 to R10 for the roll, bands
and armor saves) and the messages of `AttackCommand`, `YieldCommand`, `Living.Die`, `NPC.Die`. Unit level checks already exist (`CombatTests`,
`CombatRoundTests`, `CombatResolutionTests`, `InnateWeaponTests`, `DeathTests`); this pass adds the typed, multi player, multi round flows.

Dice used by the cases (`FixedDice`, asked in the live order): per attack the roll `Next(99)`, then the body part `Next(20)` (3 = torso, 0 = head)
when the roll is not a miss, then one draw per covering armor item that has a save chance. Unarmed, with no skills, the net roll equals the roll;
fist misses below 25 (bruise 25-84, contusion 85-100), foot misses below 30 (bruise 30-69, contusion 70-100). A sabre (test item) misses below 25,
scratch 25-54, gash 55-84, penetration 10. Wounds used: bruise (-12 health), gash (-100), contusion (-80).

Common precondition: Ann and Bob are logged-in players in the hall, Cy is a logged-in player in the cellar. Run:
`dotnet test MUD.Tests --filter FightingIntegrationTests`.

Result of the run on 2026-12-23 (hermes at 9ae599b plus this branch): **27 passed, 0 failed, 0 skipped** (xUnit test cases; FT-06 is one method with
three data rows). Whole `MUD.Tests`: 3350 passed, 0 failed, 1 skipped (the existing `StanceIntegrationTests...GoingBackToDodge...`,
finding ST-F1, not from this pass). **No findings.** Note: two of my own cases failed on the first run and were corrected from the code, not from a
production change: a bystander's message list was not cleared before the round (FT-08, FT-24), and in FT-24 I had expected 4 lines for Bob, but he also hears the room lines of Ann's
fight with Dan (4 own lines and 4 room lines).

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| FT-01 | attack with no target | Ann `attack`, `attack   ` | `Attack whom? Syntax: attack <target>` each time; no fight; nobody else hears | as expected | passed |
| FT-02 | attack nobody, or someone in another room | Ann `attack nobody`, `attack cy` | `There is no nobody here to attack.`, `There is no cy here to attack.`; no fight; Cy hears nothing | as expected | passed |
| FT-03 | attack yourself | Ann `attack ann` | `You can't attack yourself.`; no fight | as expected | passed |
| FT-04 | successful attack | Ann `attack bob` | Ann: `You attack Bob.`; Bob: `Ann attacks you!`; Cy nothing; one fight, Ann attacker, Bob defender, fighting each way | as expected | passed |
| FT-04b | the room hears it | Dan in the hall; Ann `attack bob` | Dan: `Ann attacks Bob.`; Cy nothing | as expected | passed |
| FT-05 | already fighting, either side began | Ann `attack bob`; Ann `attack bob`; Bob `attack ann` | `You are already fighting Bob.` / `You are already fighting Ann.`; the other side hears nothing; still one fight | as expected | passed |
| FT-06 | keyword and target in any case, extra spaces | `Attack bob`, `ATTACK BOB`, `attack    bob  ` | `You attack Bob.`; one fight (also guards COM-F1) | as expected, 3 rows | passed |
| FT-07 | the tick: a round every third heartbeat | attack; 2 heartbeats; 1 more; 2; 1 | nothing after 2; at the third the four lines (`You miss Bob with a fist.`, `... with a foot.`, `Bob misses you with a fist.`, `... a foot.`); counter restarts: nothing after 2 more, a round at the next | as expected | passed |
| FT-08 | unarmed round, three audiences | Dan present; Ann fist roll 10 (miss), foot roll 50 part torso (bruise); Bob misses twice | Ann: `You miss Bob with a fist.`, `You inflict a bruise on Bob's torso with a foot.`, then Bob's two misses; Bob and Dan get the matching second and third person lines; Cy nothing; Bob has one bruise, Ann none | as expected | passed |
| FT-09 | both sides wounded in one round | four hits of 40 on the torso | Bob and Ann each have two wounds | as expected | passed |
| FT-10 | a held weapon replaces the innate ones; no `with` suffix | Ann wields sabre; roll 60, torso; Bob misses with fist and foot | Ann one attack: `You inflict a gash on Bob's torso.`; Bob still attacks with fist and foot; Bob has a gash | as expected | passed |
| FT-11 | landed blow, weapon with no bands | Ann wields a bare stick; roll 60 | `You hit Bob's torso, but wound nothing.` / `Ann hits your torso, but wounds nothing.`; no wound | as expected | passed |
| FT-12 | armor save | Bob wears a cuirass (armor 90, torso); Ann sabre (penetration 10): save chance 80; draw 5, then 95; then a head hit | draw 5: `Your blow at Bob's torso is deflected by plate cuirass.` and the defender line, no wound; draw 95: gash; a head hit asks no save draw and wounds | as expected | passed |
| FT-13 | yield with no fight | Ann `yield` | `You are not fighting anyone.` | as expected | passed |
| FT-14 | yield ends the fight for both | Ann `attack bob`; Bob `yield`; 6 heartbeats | Bob: `You yield to Ann.`; Ann: `Bob yields.`; Dan: `Bob yields to Ann.`; Cy nothing; no fight; no round afterwards | as expected | passed |
| FT-15 | attack after yielding | attack, yield, attack | `You attack Bob.`; one new fight | as expected | passed |
| FT-16 | yield with two fights | Ann fights Bob and Dan; `yield cy`; `yield dan`; attack Dan again; `yield` | `You are not fighting cy.` (two fights kept); `You yield to Dan.`, Dan `Ann yields.`, Bob (room) `Ann yields to Dan.`, the Bob fight stays; plain `yield`: a line for each partner, no fights left | as expected | passed |
| FT-17 | yield to a partner in another room | Ann attacks Bob; Bob goes north; Ann `yield` | `You yield to Bob.`; Bob (in the cellar) hears `Ann yields.`; no fight | as expected | passed |
| FT-18 | fight kept while apart | attack; 2 heartbeats together; Bob north; 9 heartbeats; Bob south; 1 heartbeat | silent while apart, fight still listed; the round comes at the third heartbeat together (4 lines for Ann) | as expected | passed |
| FT-19 | quit ends fights | Ann attacks Bob; Bob `quit`; 6 heartbeats | no fight; Ann hears nothing | as expected | passed |
| FT-20 | death of a player | Bob with nine gashes (health 100); Ann sabre gash lands | Bob: `You have died.`; Ann and Dan: `Bob dies.`, Bob not; Cy nothing; Bob `Dead`; no fights; a corpse in the hall | as expected | passed |
| FT-21 | the dead | after FT-20: Ann `attack bob`; `look` | `Bob is already dead.`; no fight; the room view shows `Bob (dead)` | as expected | passed |
| FT-22 | both die in one round | both with nine gashes; each lands contusions (foot roll 90) | both `Dead`; no fights (the death checks run after all blows are applied) | as expected | passed |
| FT-23 | NPC death | creator clones npc rat (nine gashes, carrying a rusty knife); Ann sabre gash kills it | `A rat dies.`; the rat is out of the room; a corpse and the knife lie in the room; no fights; `attack rat` then `There is no rat here to attack.` | as expected | passed |
| FT-24 | two fights at once | Ann attacks Bob and Dan; one round | each fight has its round: 8 lines for Ann, Bob and Dan each get their own 4 and the 4 room lines of the other fight | as expected | passed |
| FT-30 | dual wielding attacks with each weapon (COMBAT, SKILLS 3.7) | n/a | n/a | not driven by a typed flow here; unit level in `FightingStyleTests` | **not executed** |
| FT-31 | skills change the roll (offence, stance defence) | n/a | n/a | covered at stance level in `StanceIntegrationTests` (ST-08 to ST-12); offence by skill not driven here | **not executed** |
| FT-32 | an NPC template's own innate weapons (wolf) | n/a | n/a | NPC template pass | **not executed** |
| FT-33 | the `wound` creator command and healing during a fight | n/a | n/a | wounds pass | **not executed** |
| FT-34 | harness `scripts/e2e/run.sh` | `E2E_PHASES=main bash scripts/e2e/run.sh` (fighting has no website surface and the harness has no fighting case; tried to record the status) | n/a | mongod, core and land generation started, then the driver died: `browserType.launch: Executable doesn't exist at /home/mark/.cache/ms-playwright/chromium_headless_shell-1259/chrome-headless-shell-linux64/chrome-headless-shell` (installed under `~/.cache/ms-playwright`: `chromium-1228`, `chromium_headless_shell-1228`; the playwright package wants build 1259; same as stealth SL-31). The script stopped its services | **blocked by environment** |

Not exercised: the `stop` command (a no-op in `StopCommand`, the queue clear is outside combat); real random dice; fighting through telnet or the
module host; a player's death consequences beyond the flag and the corpse (no respawn exists in the spec; `raise` is a creator command, wounds pass).
