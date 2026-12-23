# Integration tests: spells and casting

Pass 2026-12-23 #4 (card t_04c3a3b7, branch idletest-2026-12-23-4). Automated in `MUD.Tests/SpellsIntegrationTests.cs` (ids SC-nn are in the test
comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (fake clock, fake
repositories, dictionary room lookup, no Mongo, no network): Ann and Bob in the hall, Cy in the cellar, so who hears what is checked too. The spell
library is the REAL one (Fire Arrow, Nebulosity), not test doubles, and time passes through the world's own `doHeartbeat` (players' casting steps and
alacrity recovery, the skill modifiers, `World.WoundedNpcs` for NPCs), so the casting clock runs as it does live. Sources of expected results:
`specs/SPELLS.md` (sections 1 to 6 and 9), the help and message strings of `CastCommand`, `SpellsCommand`, `TeachCommand`, and `specs/SKILLS.md` 3.8 (skill
modifiers). `SpellTests.cs` and `FireSpellTests.cs` already unit test the framework with test doubles and one living at a time; this pass adds the typed,
multi player flows with the shipped spells: who hears each step, the typed teach route, the interruptions by typed commands, the clock, the saved document.

Not in this pass: spells that target an item or need components (no shipped spell does; `SpellTests` covers them with doubles), a book made and read
through the creator route (Book is not an item template kind yet, SPELLS.md 6; `read` is in eat-wand-and-read.md), armor against Fire Arrow and each tier
with a worn armor (FireSpellTests), the NPC template `knownSpells` through the area file, admin API and website editor (NPC templates pass), a stored
Mongo round trip (the player document is deserialised from the fake repository), fighting back when hit by a spell (the spec says the spell does not start a
fight).

The end-to-end harness `scripts/e2e/run.sh`: **blocked by environment** (see SC-23).

Common precondition: Ann and Bob are logged-in players in the hall, Cy is a logged-in player in the cellar, nobody knows a spell, the hall has the exit
`north` to the cellar. Learning is done through `Spell.TeachTo` (as `teach` and books do) unless the case is about teaching.
Run: `dotnet test MUD.Tests --filter SpellsIntegrationTests`.

Result of the run on 2026-12-23 (hermes at daa3adc plus this branch): **21 passed, 0 failed, 0 skipped**, run twice. Whole `MUD.Tests`: 3416 passed, 0
failed, 1 skipped (the skip is the existing ST-06b, finding ST-F1, in stances.md). **No findings**: no production behavior contradicted the spec.
(One failure on the first run was a mistake in my test setup, the NPC template's `KnownSpells` list is null until set; fixed in the test, not in
production. Note for the spec reader: the world heartbeat, not a separate NPC call, ticks a casting NPC, as SPELLS.md 3.4 says.)

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| SC-01 | nobody knows a spell by default | Ann `spells`; Ann `cast fire arrow at bob` | `You know no spells.`; `You don't know a spell called fire arrow at bob.`; Bob and Cy silent; nothing spent | as expected | passed |
| SC-02 | teach a spell by its key | Ann (creator) `teach bob fire-arrow`; Bob `spells`; again; `teach bob nebulosity` | Ann `Bob has learned the fire-arrow spell.`; Bob `You have learned the Fire Arrow spell.`; Cy silent; Bob's `KnownSpells` holds the key, not a command; the saved document has `knownSpells`; `spells` shows `Spells you know` and `  Fire Arrow: 0/1000`; repeat `Bob already knows the fire-arrow spell.`; the second spell is appended in order | as expected | passed |
| SC-03 | teach refusals | `teach bob fireball`; `teach dan fire-arrow` (offline); `teach bob`; Bob (not a creator) `teach ann fire-arrow` | `There is no learned command called fireball.`; `dan is not online. Only online players can be taught.`; `Syntax: teach <player name> <command word>`; Bob: `Command not recognized.`; nobody learns anything | as expected | passed |
| SC-04 | every cast refusal, worded as specified, spends nothing | Ann knows both; `cast`; `cast fireball`; `cast fire`; `cast fire arrow`; `cast fire arrow at`; `cast fire arrow at dragon`; `cast fire arrow at cy` (in the other room); Bob (does not know it) `cast nebulosity` | the sentences of SPELLS.md 3.1 (`Cast what? ...`, `You don't know a spell called <words>.`, `Cast Fire Arrow at whom? ...`, `You don't see any <target> here.`); alacrity 1000, no cast in progress; others silent | as expected | passed |
| SC-05 | Fire Arrow end to end at a player | roll 60, part 4; Ann `cast fire arrow at bob`; one heartbeat; `spells` | at once: Ann the first step, Bob `Ann holds out a hand and flame gathers in it.`, Cy nothing, alacrity 850, no wound yet; next heartbeat: second step to Ann and to Bob (`The flame in Ann's hand stretches into an arrow.`), a `burn` wound on Bob with the `with a fire arrow` text to both, cast over, Ann's mastery 5 (Bob's 0), Ann saved; `Fire Arrow: 5/1000` | as expected | passed |
| SC-06 | a miss still finishes the cast | roll 10 (below the miss line 20) | `You miss Bob with a fire arrow.`; no wound; mastery +5; cast over | as expected | passed |
| SC-07 | burn tiers at the edges of the bands | rolls 20, 44, 45, 74, 75, 94, 95 against a target with no dodging skill | singe, singe, burn, burn, deep_burn, deep_burn, immolation | as expected | passed (7 runs in one method) |
| SC-08 | Nebulosity end to end | `cast nebulosity`; one heartbeat; 57 more; 3 more | at once: Ann the first step, Bob `Ann murmurs a word and a pale mist begins to rise.`, Cy nothing, alacrity 900, dodging unchanged; next heartbeat the second step to both, effective dodging +100, stored dodging unchanged, mastery 5; stays +100 until the 60th heartbeat of the modifier, then drops back; nothing said when it ends | as expected | passed |
| SC-09 | Nebulosity ignores trailing words, stacks, shows in `skills` | `cast nebulosity at bob please`, `cast nebulosity` (each finished) ; `skills` | dodging +200; mastery 10; the `Dodging:` line in `skills` shows the raised level | as expected | passed |
| SC-10 | a second cast while casting | Ann starts Fire Arrow; `cast nebulosity`; `cast fire arrow at bob` | both `You are already casting Fire Arrow.`; only 150 spent; the first cast finishes with its wound; no mastery for the refused spell; casting is allowed again afterwards | as expected | passed |
| SC-11 | too little alacrity, then recovery | 950 spent (50 left); `cast nebulosity`; 5 heartbeats; cast again | `You can't seem to focus on this spell right now.`; nothing spent; no cast; after 5 heartbeats 900 spent; the next cast starts and brings it to 1000 | as expected | passed |
| SC-12 | alacrity recovery and its stored form | cast nebulosity; heartbeats; `save` | 90 spent after the finishing heartbeat (10 come back per heartbeat), 60 three beats later; the saved document holds `alacritySpent` 60; after the rest 0 spent, alacrity 1000, and the field is omitted from the snapshot | as expected | passed |
| SC-13 | interruption by moving, `get`, `wield` | for each: start Nebulosity, then `north` / `get rock` / `wield sword` | `Your Nebulosity spell is interrupted because you moved.` / `... you picked something up.` / `... you took hold of something.`; no cast; nothing refunded (100 spent); three heartbeats later no effect, no step 2, no mastery, Bob hears no step 2 | as expected | passed (3 runs in one method) |
| SC-14 | what does not interrupt | start Nebulosity; `drop rock`, `look`, `say hello`, `inventory` | no interruption message; the cast is still in progress, then finishes with its second step and mastery 5 | as expected | passed |
| SC-15 | being moved by someone else interrupts | Ann casting; Bob (creator) `trans ann t.cellar` | Ann hears `... because you moved.`; cast ended; no mastery | as expected | passed |
| SC-16 | mixed case | `Cast FIRE Arrow AT Bob`; `CAST Nebulosity` | both cast (the spell name and `at` are matched ignoring case; regression check for COM-F1) | as expected | passed |
| SC-17 | mastery lowers the cost | mastery 1000: `spells`, cast; mastery 400, cast | `Fire Arrow: mastered`; 75 spent (the floor); mastery stays 1000; at 400 150 x 0.8 = 120 spent | as expected | passed |
| SC-18 | the target has left before the effect | cast at Bob; Bob walks north; heartbeat | per SPELLS.md 9.1 (flagged by the spec): the attack is still resolved against Bob, `burn` wound, mastery +5 | as the spec says (behavior pinned; the spec itself flags it as a gap for the owner) | passed |
| SC-19 | commands and help | `help cast`; `help spells`; `commands` | the syntax lines `Syntax: cast <spell name> [at <target>]` and `Syntax: spells`; both in the default commands | as expected | passed |
| SC-20 | save and load | learn both, cast Fire Arrow (a miss), `save`, deserialise the document | `knownSpells` in order, mastery 5 for fire-arrow and 0 for nebulosity, no cast in progress (runtime only) | as expected | passed |
| SC-21 | an NPC casts through the same command | creator `clone npc t.mage` (template `knownSpells: [fire-arrow]`); the NPC resolves and runs `cast fire arrow at ann`; one world heartbeat | the clone knows the spell; Ann and Bob hear `A grey mage holds out a hand and flame gathers in it.`; the NPC's alacrity 850; the world heartbeat finishes the cast (via `WoundedNpcs`), Ann gets a `burn`, the NPC's mastery 5 | as expected | passed |
| SC-22 | spells on the website or admin API | n/a | SPELLS.md: no website editor for spells and none for `KnownSpells` on the player editor or player admin API; only the NPC template editor field | not a feature (spec says not built) | not applicable |
| SC-23 | harness `scripts/e2e/run.sh` | `E2E_PHASES=main timeout 1200 scripts/e2e/run.sh` | the harness has no spell step; tried anyway for the environment record | the throwaway mongod, core and 48 generated rooms started; the driver then failed at launch: `browserType.launch: Executable doesn't exist at /home/mark/.cache/ms-playwright/chromium_headless_shell-1259/chrome-headless-shell-linux64/chrome-headless-shell` (Playwright wants chromium build 1259, only 1228 is installed); exit 1. The same error as in fighting, wounds and day-night passes | **blocked by environment** |

Not exercised: spells with components or an item target through typed lines (no shipped spell uses them), Fire Arrow against an NPC target by a player and
a worn armor (FireSpellTests), casting while fighting or wounded beyond what the alacrity derivation does (WOUNDS pass), `cast ... at` with ordinals or
adjectives (the matching is `MatchObjects`, shared with the get and drop pass), whether a Nebulosity bonus changes the defence in a fight (SPELLS.md 9.2 says
nothing reads the dodging level in combat; stances have since been built, so the spec text may be out of date: **not tested here, not confirmed**).
