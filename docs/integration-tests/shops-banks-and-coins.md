# Integration tests: shops, banks and coins

Pass 2026-12-29 #1 (card t_f0ebf877, branch idletest-2026-12-29-1). Automated in `MUD.Tests/ShopsBanksAndCoinsIntegrationTests.cs` (ids SBC-nn are in the
test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects who WALK (`north`, `east`, `west`, `south`) through real
`Room`s of a real `World`: a street, a `ShopRoom`, two `BankRoom`s and a far room (Cy, who must hear nothing); fake clock, fake repositories, no Mongo, no
network. The fake repositories let the cases check what was saved (the player's `purse` and the room's `stock`).

Sources of expected results: `specs/SHOPS.md` (sections 1 to 4), `specs/BANKS.md` (sections 1 and 2), `specs/ITEM_KINDS.md` section 16 (coins, `coins`
command), the help text and messages of `ListCommand`, `BuyCommand`, `SellCommand`, `ValueCommand`, `DepositCommand`, `WithdrawCommand`, `BalanceCommand`,
`CoinsCommand`. `ShopTests` and `BankTests` already unit test the same rules; this pass adds the multi player flows across rooms (walk in, trade, walk to a
bank, a second bank, a second player), the interplay with wear, containers and the purse, and the player visible sentences, each checked against the spec
text, not copied from the code.

Why this feature: it was the one feature with commands (`list`, `buy`, `sell`, `value`, `deposit`, `withdraw`, `balance`, `coins`) and a spec but no row in
`COVERAGE.md`, and no integration pass (only unit tests, one RealMongo stored-shape test and one harness step).

Common precondition: Ann and Bob are logged-in players in the street, Cy a logged-in player in the far room. The street leads north to the shop, east to
bank 1; bank 1 leads east to bank 2. A handle is the LAST word of the short description (so `iron sword` is found by `sword`, `tin ring` by `ring`).
Run: `dotnet test MUD.Tests --filter ShopsBanksAndCoinsIntegrationTests`.

Result of the run on 2026-12-29 (hermes at dba4e9d plus this branch): **22 passed (18 methods, three theories with 2, 2 and 3 rows), 0 failed, 0 skipped**.
No findings. The first run had 2 failures that were wrong expectations of my own test code (Bob also hears `Ann leaves.` when Ann walks away; a handle
is the last word only, so `sell tin` finds nothing); corrected from the code and the spec, not from a production change.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| SBC-01 | walk to a shop, list, buy two, pay, who hears | shop sells at 150 percent; stock 2 swords (10) and a hat (3); Ann has 40 coins; Ann and Bob `north`; `list`; `buy sword 2`; `coins` | list `iron sword - 15 gold (2)` and `wool hat - 5 gold (1)`; Ann `You buy iron sword and iron sword for 30 gold coins.`; Bob `Ann buys iron sword and iron sword.`; Cy nothing; purse 10; two swords carried; stock has the hat only; saved player has the 10 coins, saved room has one stock item and none in the room's own items; `coins` lists the purse and the total | as expected | passed |
| SBC-02 | sell, then another player buys it back | Ann carries a sword (value 10), Bob has 10 coins; both in the shop; `value sword`, `sell sword`; Bob `buy sword` | `The shop would pay 5 gold for iron sword.` (nothing sold, nothing paid); `You sell iron sword for 5 gold coins.`, Bob hears `Ann sells iron sword.`; Bob pays 10 (sell percent) and holds the same object; stock empty, `list` says `There is nothing for sale here.` | as expected | passed |
| SBC-03 | rounding through `value` and `sell` | buy percent 50: value 3, value 1; buy percent 33: value 10 | pays 2, 1 and 3 (nearest gold, halves up); `value` says the same number | as expected | passed (3 rows) |
| SBC-04 | sell refusals: worn, coins, in a container, worthless, a container with contents | Ann wears a cap, carries a pouch holding a gem, a ring (value 1) and 7 coins; `sell cap`, `sell ring`, `sell coins`, `sell gem`; buy percent 10; a tin ring (1); `sell ring`, `value ring`, `sell pouch` | `You are wearing a wool cap: remove it first.`; ring sells for `1 gold coin` (singular); `The shop does not buy coins.` and the 7 coins stay; `You don't have any gem to sell.` (inside a pouch is not accessible); `The shop will not buy tin ring: it is worth nothing.` for both commands; the pouch sells for 1 and goes to the stock WITH the gem inside | as expected | passed |
| SBC-05 | buy pays from the purse only; the carry rule | Ann has 500 coins in a coin pouch and none in the purse; then 500 in the purse and the stock holds an anvil (weight 6000, value 100) | `You need 10 gold coins for that and you have only 0 gold coins in your purse.`; `coins` shows the pouch line and the total 500; `You can't carry that much: it is too heavy.` (500 + 20 + 6000 after paying 100 is above the 6400 limit); nothing changes | as expected | passed |
| SBC-06 | shop and bank commands refuse in each other and in a plain room | in the street, in the shop, in bank 1: every shop and bank command | `There is no shop here.` for `list`, `buy`, `sell`, `value` anywhere but a shop; `There is no bank here.` for `deposit`, `withdraw`, `balance` anywhere but a bank (also in the shop) | as expected | passed |
| SBC-07 | bank round trip: deposit, balance, withdraw, withdraw all | Ann 30 coins; walk east; `balance`, `deposit 25`, `check balance`, `withdraw 15`, `withdraw all` | `You have no balance here.`; `You deposit 25 gold coins. Your balance here is 25 gold.` and Bob hears only `Ann makes a deposit.` (no amount); purse 5, vault 25, balance 25; `Your balance here is 25 gold.`; `You withdraw 15 gold coins. Your balance here is 10 gold.`, Bob `Ann makes a withdrawal.`; `withdraw all` takes the last 10; purse 30, vault 0, no accounts; player and bank room saved | as expected | passed |
| SBC-08 | balances are local to the room and to the player | Ann 100 and Bob 50 coins in bank 1: `deposit 60`, `deposit all`; Bob `withdraw 51`; Ann walks to bank 2 and back | vault 110 with 2 accounts; `You can't withdraw 51 gold: your balance here is 50 gold.`; in bank 2 Ann has `You have no balance here.` and `withdraw 1` is refused, her `deposit 10` gives balance 10 there and leaves bank 1's vault at 110; back in bank 1 her balance is still 60 | as expected | passed |
| SBC-09 | deposit and withdraw refusals | 10 coins; `deposit` (no amount), `0`, `-5`, `1.5`, `lots`, `99999999999`, `11`; `withdraw`, `withdraw abc`, `withdraw all` (no balance); then 0 coins and `deposit all` | the exact sentences of specs/BANKS.md section 2 for each; purse, vault and accounts unchanged; Bob hears nothing but Ann's movement | as expected | passed |
| SBC-10 | withdraw and the carry rule | vault and Ann's balance 8000; Ann carries a 1000 lead block; `withdraw 5401`, `withdraw 5400` | the first refused with `You can't carry that much: it is too heavy.` and nothing changes; the second succeeds, carried weight exactly 6400 (a coin weighs 1) | as expected | passed |
| SBC-11 | an edited vault that holds less than the balances | vault 20, balance 50; `withdraw 30` | `The vault does not hold that much.`; vault, balance and purse unchanged | as expected | passed |
| SBC-12 | the bank touches the purse only | 5 coins in the purse, 40 in a pouch; `deposit all`, `deposit 1` | deposits 5; second refused `You can't deposit 1 gold coin: you have only 0 gold coins in your purse.`; the pouch keeps its 40 | as expected | passed |
| SBC-13 | `coins` and `score` | none; 1 coin; 1 purse + 41 in a pouch | `You have no coins.` and `Coins: none` at the end of `score`; singular `1 gold coin`; the purse line, the container line `In your leather pouch, you have 41 gold coins.` and `All together, you have 42 gold coins.`; `score` ends `Coins: 42 gold coins` | as expected | passed |
| SBC-14 | the purse is not an item; coins on the floor | 20 coins; `drop purse`, `drop 5 coins`; Bob `get coins` | `You don't have any purse to drop.`; 15 left, a stack of 5 on the floor; Bob picks it up into his purse, the floor is empty | as expected | passed |
| SBC-15 | mixed case shop keyword (regression check for COM-F1) | `Buy sword`, `BUY sword` | buys | as expected | passed (2 rows) |
| SBC-16 | mixed case bank keyword | `Deposit 5`, `DEPOSIT 5` | deposits | as expected | passed (2 rows) |
| SBC-17 | purse at the largest whole number | purse `int.MaxValue - 2`; sell a 100 gold gem (pays 50) | the purse is held at `int.MaxValue` (SHOPS section 4) | as expected | passed |
| SBC-18 | two kinds with the same name and different value; count larger than the first kind | stock holds a sword at value 10 and one at 20; `list`, `buy sword 2` | two list lines (`10 gold (1)`, `20 gold (1)`); `The shop has only 1 of iron sword.` (`buy` takes the first matching kind only, SHOPS section 7) | as expected | passed |
| SBC-20 | an NPC trading, a shop made from an area file, admin API `shop` and `coins` fields | not run in this file | n/a | covered by the existing unit tests `ShopTests` (NPC buy and sell, import stock once, stock never repeated), `AdminApiTests.Shops`, `AdminApiTests.Coins`, `AdminApiTests.Banks`, and by IE-32 in [area-import-export.md](area-import-export.md); not repeated | not executed (existing unit coverage) |
| SBC-21 | real Mongo: purse, stock and bank documents after a save and reload | existing `RealMongoTests.PurseShopAndBank_StoredShapeAfterASaveAndAReload` (card t_29c1df3a) | see COVERAGE.md "Real database and wire" | see below | see below |
| SBC-22 | harness `scripts/e2e/run.sh` | step `room edit: shop and bank room types` | room type select, Shop and Bank sections persist | see below | see below |

## Real database (SBC-21) and harness (SBC-22), run 2026-12-29

SBC-21: `MUD_REALMONGO=1 dotnet test MUD.Tests --filter "Category=RealMongo"`: 15 passed, 1 skipped (`AW10b`, finding AW-F1, not this feature), 0 failed.
`PurseShopAndBank_StoredShapeAfterASaveAndAReload` (buy `cap` in the seeded General Store with coins given through the admin API; deposit 50 in a bank; restart
the core; balance, coins, list; startup import does not restock) **passed** (21 s). Status: **passed** (written earlier by card t_29c1df3a, re-run here).

SBC-22: `E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh`.

- Run 1 did not start the driver: `no answer to login` then `e2e: could not generate rooms` (the throwaway telnet host accepted the connection but the
  one-line login got no answer within the script's read window; the cause is a hypothesis: a startup race of the telnet host). Environment or timing problem of the setup phase, **blocked by environment** for that run.
  Not reproduced: run 2 started normally from the same commands with no change.
- Run 2: `e2e: generated rooms: 48`, **53 steps passed, 2 failed**. The two failures are `map view` on desktop and on phone360, which is the open finding
  **WE-F1** (see [website-e2e.md](website-e2e.md)); not a finding of this feature. The steps that touch this feature passed on both viewports:
  `room edit: shop and bank room types` (the Room type select takes `shop` and `bank`, the Shop section keeps the sell percent 130 (checked) across a
  reload, the room becomes a bank and shows the Bank section with the vault text) and `player edit: save` (the player editor form that holds the Coins
  field). Stale selectors in the driver: none seen in this run.
- The harness has no step that types a shop or bank command (they need a telnet or session login), and no step for the item template Value field or the
  player Coins number beyond what `player edit: save` posts. Status: **passed** for the steps named, the rest **not executed (no case)**.

## Not covered by this pass

- An NPC buying or selling, the area file `shop:` import (stock once, never again after a restart), the admin API `shop` and `coins` calls: only by the
  existing unit tests listed in SBC-20.
- Concurrency (two players buying the last item in the same heartbeat): commands run on the game thread one at a time, not verified here.
- A real Mongo kill in the middle of the write-through pair (player then room, room then player): the duplication-not-loss claim of the specs is read from
  `BuyCommand`, `SellCommand`, `DepositCommand` and `WithdrawCommand` (the order of `Save` and `SaveState`), not run.
- The website item template Value field, the player editor Coins field value and the bank kind-change refusal in a browser.
