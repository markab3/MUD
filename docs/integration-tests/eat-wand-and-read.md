# Integration tests: eat, wands and read

Pass 2026-12-22 #2 (card t_ea7ee880, branch idletest-2026-12-22-2). Automated in `MUD.Tests/EatWandAndReadIntegrationTests.cs` (ids EW-nn are in the
test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (fake clock, fake
repositories, no Mongo, no network): Ann and Bob in the hall, Cy in the cellar, so who hears what is checked too. Sources of expected results:
`specs/ITEM_TEMPLATES.md` section "Usable items (Food and Wand)" (commands, wording, supplied verb), `specs/ITEM_KINDS.md` (rules 6 and 10: contents of a
container are not on the person), `specs/SPELLS.md` section 6 (books), the help text and messages of `EatCommand`, `WandCommand`, `ReadCommand`,
`CommandsCommand`. `MUD.Tests/FoodWandTests.cs` and `SpellTests.cs` already unit test these commands one at a time on a single player; this pass adds the multi
player flows (who hears what, get and drop moving the verb), the pouch rule, every sentence, mixed case, ordinals, the saved document and the commands list.

Not in this pass: the `item.used` event and behaviors on it (covered by `FoodWandTests`; behaviors pass), NPCs eating and zapping (NPC templates pass),
the website item template page for the food and wand kinds (website pass), casting and spell effects (Spells pass: only `read` is here), a Mongo round trip
(the saved player document is deserialised from the fake repository). Book is not an item template kind yet (Book.cs), so there is no creator route to make one.
The end-to-end harness `scripts/e2e/run.sh` (**not executed**): it drives website circuits (sign in, creator and admin pages, disconnect, core down), and
`driver.mjs` has no eat, zap or read step. The host has mongod, mongo and playwright, so it is not blocked by environment; there is simply no case for it.

Common precondition: Ann and Bob are logged-in players in the hall, Cy is a logged-in player in the cellar, nothing carried. Food has a handle `bread`
(unless stated), a wand `wand`. `World.Spells` holds two test spells, `test-bolt` (Test Bolt) and `test-glow` (Test Glow).
Run: `dotnet test MUD.Tests --filter EatWandAndReadIntegrationTests`.

Result of the run on 2026-12-22 (hermes at 7bf945b plus this branch): **22 passed (19 methods; the theories EW-07 and EW-09 have 2 and 3 rows), 0 failed, 0
skipped**, run twice. Whole `MUD.Tests`: 3282 passed, 0 failed, 0 skipped. **No findings**: no production behavior contradicted the spec. (Two failures on
the first run were mistakes in my test setup, wrong handles on the test items and a forgotten `put` message heard by Bob; fixed in the test, not in
production.)

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| EW-01 | eat one serving | Ann carries bread (3 servings); `eat bread` | Ann `You eat some of the loaf of bread.`; Bob `Ann eats some of the loaf of bread.`; Cy nothing; 2 servings left; item stays; no save | as expected | passed |
| EW-02 | eat to the last serving | bread with 3; `eat bread` three times; then once more | on the third Ann `You eat some ...` then `You finish the loaf of bread.`, Bob only the eats line; item gone; player saved with empty inventory; fourth: `You aren't carrying any bread to eat.`, others silent | as expected | passed |
| EW-03 | eat refusals | `eat`; `eat cake`; `eat wand` (a wand carried); `eat cheese` (cheese on the floor) | `Eat what? Syntax: eat <object>`; `You aren't carrying any cake to eat.`; `... any wand to eat.`; `... any cheese to eat.`; Bob silent; nothing spent, floor cheese stays; no save | as expected | passed |
| EW-04 | food in a pouch is not on the person | bread put in a pouch; `eat bread`; `get bread from pouch`; `eat bread` | first refused `You aren't carrying any bread to eat.`, Bob silent, servings unchanged; after taking it out it is eaten | as expected | passed |
| EW-05 | food on the worn list | bread (1 serving) worn; `eat bread` | eaten and finished; removed from the worn list, not added to the inventory | as expected | passed |
| EW-06 | food with no servings | bread with 0; `eat bread` | `There is nothing left of the loaf of bread.`; Bob silent; item stays | as expected | passed |
| EW-07 | mixed case | `Eat bread`, `EAT Bread` (two runs; regression check for COM-F1) | bread eaten | as expected | passed (2 rows) |
| EW-08 | two foods match the noun | stale roll and fresh roll; `eat roll`; `eat roll 2` | first match only; then the ordinal 2 selects the second (GDI-F1 semantics) | as expected | passed |
| EW-09 | zap and use | wand with 2 charges; `zap wand`, `use wand`, `Zap Wand` (three runs) | Ann `You zap the wand of missiles. Nothing happens.`; Bob and Cy silent (spec gives no room message); one charge spent; wand stays | as expected | passed (3 rows) |
| EW-10 | empty wand | wand with 2; `zap wand` x3, `use wand` | two zaps, then `The wand of missiles fizzles; it has no charges left.` twice; 0 charges; wand stays; Bob silent | as expected | passed |
| EW-11 | the verb follows the wand and the person | wand on the floor; `zap wand`; `get wand`; `zap wand`; Bob `zap wand`; `drop wand`; `zap wand`; Bob `get wand`, `use wand` | `Command not recognized.` while not on the person; works for the holder; Bob unrecognized until he has it; unrecognized again after the drop; charges 5, 4, then 3 | as expected | passed |
| EW-12 | wielded wand supplies the verb; a pouch does not | `wield fire`, `zap fire`; second player `put wand in pouch`, `zap wand`, `get wand from pouch`, `zap wand` | held wand zaps; pouch contents: `Command not recognized.` (the carrier has no other wand) and charges unchanged; after taking it out it zaps | as expected | passed |
| EW-13 | two wands | wand of fire and wand of ice, both also `wand`; `zap ice`; `zap`; `zap staff`; `zap wand` | ice zapped; `Use what? Syntax: zap <object>`; `You aren't carrying any staff to zap.`; the noun both match: first in the list answers | as expected | passed |
| EW-14 | food is not a wand | bread and a wand carried; `use bread` | `You aren't carrying any bread to zap.`; nothing spent | as expected | passed |
| EW-15 | commands and help | `commands` without and with a wand; `help zap`; `help eat`; Bob `commands` | no `zap` without a wand; with one an `Item Commands:` block with `zap, use (from the wand of missiles)`; `eat` and `read` among the default commands; help texts have their syntax lines; Bob's list has no `zap` | as expected | passed |
| EW-16 | save and load | bread 3, wand 4; eat once, zap twice; `Save`; deserialise the document | Food with 2 servings and Wand with 2 of max 4 charges, as their own types, nothing else | as expected | passed |
| EW-17 | read a book | book of `test-bolt`, `test-glow`, `no-such-spell`; reader knows `test-bolt`; `read book` twice; drop; Bob gets it and reads | `You read a spellbook and learn Test Glow.`; second `You read a spellbook but learn nothing new.`; unknown key skipped; book stays; Bob silent while Ann reads; saved; Bob then learns both: `learn Test Bolt and Test Glow.` | as expected | passed |
| EW-18 | read refusals | `read`; `read scroll`; book put in a pouch, `read book`; `read bread` | `Read what? Syntax: read <book>`; `You aren't carrying any scroll to read.`; `... any book to read.`; `... any bread to read.`; nothing learned; Bob hears only the put | as expected | passed |
| EW-19 | read, mixed case | `Read book` | learns the spell | as expected | passed |
| EW-20 | harness `scripts/e2e/run.sh` | run the end-to-end harness | n/a: no eat, zap or read step in any phase | not executed (no case; not blocked) | **not executed** |

Not exercised: eating or zapping while fighting, casting or otherwise busy; weight change after eating (an item's weight does not change with servings);
a wand with `Hands` 2 (Fighting pass, wield rules are in the wear and wield pass).
