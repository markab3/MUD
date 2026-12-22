# Integration tests: wear and wield

Pass 2026-12-22 #1 (card t_d561d9ab, branch idletest-2026-12-22-1). Automated in `MUD.Tests/WearAndWieldIntegrationTests.cs` (ids WW-nn are in the
test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a real `World` (fake clock, fake
repositories, no Mongo, no network): Ann and Bob in the hall, Cy in the cellar, so who hears what is checked too. Sources of expected results:
`specs/LIVING_STATS.md` section "Equipment" (rules, display, messages), `specs/ITEM_KINDS.md` (kinds, rule 10 contents not accessible, section 6 weight),
the help text and messages of `WearCommand`, `RemoveCommand`, `WieldCommand`, `LowerCommand`, `DropCommand`, `InventoryCommand`.
`MUD.Tests/EquipmentTests.cs` already unit tests the `Apply` rules and a few messages; this pass adds the multi player, multi command flows, every
player visible sentence, the saved document, and the display.

Not in this pass: the effect of worn armor and held weapons in a fight (Fighting pass), NPCs wearing and wielding through `Living.ResolveCommand`
(NPC templates pass), the website item template page for armor, clothing and weapon kinds (website pass), a Mongo round trip (the saved player document is
deserialised from the fake repository, not read from Mongo). The end-to-end harness `scripts/e2e/run.sh` (**not executed**): it drives website
circuits (sign in, creator and admin pages, disconnect, core down) and has no wear or wield step, so it exercises nothing of this feature. This machine now
has `mongo`, `mongod` and the playwright npm package, so it is not blocked by environment; there is simply no case for it here.

Common precondition: Ann and Bob are logged-in players in the hall, Cy is a logged-in player in the cellar, all with empty hands, dominant hand right.
A handle is the LAST word of the short description (`steel breastplate` is found by `breastplate`). Items: armor and clothing with the slots named;
a `Weapon` or `Torch` with hands 1, a two-handed weapon with hands 2.
Run: `dotnet test MUD.Tests --filter WearAndWieldIntegrationTests`.

Result of the run on 2026-12-22 (hermes at 133bc27 plus this branch): **25 passed (20 methods; the theories WW-04, WW-06 and WW-13 have 3, 2 and 3
rows), 0 failed, 0 skipped**. Whole `MUD.Tests`: 3202 passed, 0 failed, 0 skipped. No findings: no production behavior contradicted the spec.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| WW-01 | wear carried armor | Ann carries a steel breastplate (torso armor); `wear breastplate` | Ann `You wear a steel breastplate.`; Bob `Ann wears a steel breastplate.`; Cy nothing; item moves from carried to worn; player saved with it | as expected | passed |
| WW-02 | slot taken | breastplate worn; Ann carries a leather vest (same slot); `wear vest` | `You can't wear a leather vest: a steel breastplate already covers torso armor.`; Bob silent; nothing moves | as expected | passed |
| WW-03 | any one of several slots blocks | mail sleeves (arms armor) worn; half plate (torso armor, arms armor) carried | `wear plate` refused naming the sleeves and `arms armor`; after `remove sleeves` the plate is worn | as expected | passed |
| WW-04 | remove and its aliases | worn cloak; `remove cloak`, `unwear cloak`, `Remove cloak` (three runs) | Ann `You remove a grey cloak.`; Bob `Ann removes a grey cloak.`; Cy nothing; cloak carried again; saved | as expected | passed (3 rows) |
| WW-05 | wear and remove refusals | `wear`, `wear hat`, `wear rope` (not wearable), `remove`, `remove cloak` (not worn) | `Wear what? Syntax: wear <item>`; `You aren't carrying any hat to wear.`; `That can't be worn.`; `Remove what? Syntax: remove <item>`; `You aren't wearing that.`; nothing moves; Bob silent; no save | as expected | passed |
| WW-06 | mixed case keyword | `Wear cloak`, `WEAR Cloak` | cloak worn (regression check for COM-F1) | as expected | passed (2 rows) |
| WW-07 | name matches two items | two cloaks, same slot; `wear cloak` | first worn, second refused naming the first, in one run; Bob hears only the first | as expected | passed |
| WW-08 | wearable with no slots | two charms with no slots; `wear charm` | both worn | as expected | passed |
| WW-09 | dominant hand, other hand, hands full | sword, torch, dagger carried; `wield` each in turn | `You hold a short sword in your right hand.`, `... a pine torch in your left hand.`, `Your hands are full: you are holding a short sword.` (names the dominant hand's item); Bob hears `Ann holds ...` twice; grips Right, Left; dagger stays carried; saved | as expected | passed |
| WW-10 | named side | `wield sword left`, `wield dagger LEFT`, `wield dagger right` | left hand; refused naming the sword although the right hand is free; then right hand | as expected | passed |
| WW-11 | left handed player, alias `hold` | `DominantHand` Left; `hold sword` | `You hold a short sword in your left hand.` | as expected | passed |
| WW-12 | two-handed item | dagger held: `wield axe` refused; `lower dagger`; `wield axe left`; `wield dagger` | refused naming the dagger; `You hold a great axe in both hands.` (side ignored), Bob `Ann holds a great axe.`; one entry grip Both; then the dagger is refused naming the axe | as expected | passed |
| WW-13 | lower and its aliases | held torch; `lower torch`, `unwield torch`, `unhold torch` (three runs) | Ann `You lower a pine torch.`; Bob `Ann lowers a pine torch.`; Cy nothing; hand free; torch carried; saved | as expected | passed (3 rows) |
| WW-14 | wield and lower refusals | `wield`, `wield spear`, `wield rope` (plain item), `wield cloak` (wearable only), `lower`, `lower rope` | `Wield what? Syntax: wield <item> [left\|right]`; `You aren't carrying any spear to wield.`; `That can't be wielded.` (twice); `Lower what? Syntax: lower <item>`; `You aren't holding that.`; nothing held; Bob silent; no save | as expected | passed |
| WW-15 | inventory display | empty; then holding two items, wearing two, carrying one; then a two-handed item only | `You have nothing.`; `Holding: a short sword (left hand) and a pine torch (right hand)` then `Wearing: a grey cloak and a steel helm` then `Carrying: a hemp rope`, in that order; `(both hands)`; empty lines omitted | as expected | passed |
| WW-16 | look at a player and at a held item | Ann holds a sword and wears a cloak; Bob `look ann`; Ann `look sword` | Bob sees the description then `Holding: a short sword (right hand)` and `Wearing: a grey cloak`; Ann `A short sword.` (held items are found by name) | as expected | passed |
| WW-17 | drop refuses worn and held | cloak worn, torch held; `drop cloak`, `drop torch`; then remove, lower, drop both | `You are wearing a grey cloak: remove it first.`, `You are holding a pine torch: lower it first.`; floor empty; Bob silent; after remove and lower both drop to the floor | as expected | passed |
| WW-18 | weight counts worn and held items | harness 2000 worn, axe 1900 held, rope 100 carried (4000); `get anvil` (2500) | `You can't carry any more: an anvil is too heavy.`; anvil stays; `lower`, `remove` and `wield` leave the carried weight at 4000 | as expected | passed |
| WW-19 | save and load | left handed Ann wears a helm, holds a sword (left) and a torch (right), carries a rope; the saved document is deserialised | hand Left; worn helm; held sword Left, torch Right; rope carried; weight 550 | as expected | passed |
| WW-20 | contents of a pouch are not wearable | cloak inside a pouch; `wear cloak`; `get cloak from pouch`; `wear cloak` | `You aren't carrying any cloak to wear.`; after taking it out it is worn | as expected | passed |
| WW-21 | harness `scripts/e2e/run.sh` | run the end-to-end harness | n/a: no wear or wield step in any phase | not executed (no case; not blocked) | **not executed** |

Not exercised: `InterruptCasting` when wielding during a cast (Spells pass); the `Apply` internals are covered by `EquipmentTests`; wearing an item with
`Wearable` false inside an `Armor` (the class forces true); two worn items that share no slot but one lists a slot twice.
