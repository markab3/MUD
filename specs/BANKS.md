# Banks: BankRoom, the vault, per-room balances, and deposit, withdraw and balance

Card t_0217a307. Status: **built.** Owner request 2026-12-21: "Create a Bank room subclass (the shop is a subclass of Room, I assume). At a bank, players can
"deposit", "withdraw" or "check balance". The bank should have a vault. Balances are local to that particular room." Owner decision 2026-12-21: "Shops and banks
shouldn't overlap. Let's make them each subclasses of room."

A bank is a **kind of room** (specs/ROOM_FILES.md section 4a), the class `BankRoom : Room`, exactly as a shop is `ShopRoom : Room` (specs/SHOPS.md). A room is
plain, a shop OR a bank, never two of them. Wording marked **(chosen)** is a rule the card had to choose because the owner gave none; the owner may change it.

## 1. The room

- `BankRoom` (`MUD.Core/GameObjects/BankRoom.cs`), kind word `bank`, stored with the class discriminator `BankRoom`. It implements `IContainer` for its
  vault (`Contents` is the vault, the capacity is unlimited). The vault is **never** in `Room.Items`.
- **Vault.** The coins held for the depositors: a list of `Coins` stacks (specs/ITEM_KINDS.md section 16; they merge into one), stored as `vault` (always
  stored, an empty list when empty). `VaultTotal` is the number of coins.
- **Balances.** A whole number of gold per depositor, keyed by the **stored id** of the depositor (`Living.Id`: the player's id, or an NPC's id), stored as
  `balances`. **Local to the room:** the same player has a separate balance in every bank. A depositor with nothing has no entry. **(chosen)** `balances` is
  stored as a list of `{ k: <id>, v: <gold> }` documents (the driver's array-of-documents form) instead of a document keyed by id, because an id may hold
  characters a document key cannot. `Accounts` is the number of depositors with a balance above 0.
- **State, not definition.** The vault and the balances are state (like a shop's `stock`): an area file never holds or writes them, and importing an area
  file never overwrites them. `BankRoom.SaveState` writes them with the items of the room (field-level, the definition is not rewritten).
- **Invariant.** The vault holds **at least the sum of the balances** after any deposit or withdrawal: a deposit adds the same number to both, a withdrawal
  removes the same from both. A room whose vault was edited to hold less (a hand edit of the stored document) is **not guarded**: the withdrawal that the vault
  cannot cover is refused with `The vault does not hold that much.` and nothing changes.

## 2. Commands (`MUD.Core/Commands/Living`, category Default)

Usable only in a bank room: anywhere else (a plain room, a shop) each says `There is no bank here.` NPCs may use them too. Only the **purse** is used; coins in
other containers are not touched (as in shops). All sentences are **(chosen)**.

| Command | What it does | Refusals (nothing changes) |
|---|---|---|
| `deposit <amount>` | takes the coins out of the purse, puts them in the vault, adds the same to the balance here: `You deposit 25 gold coins. Your balance here is 25 gold.` | no amount: `Deposit how much? Syntax: deposit <amount> or deposit all`; a bad amount (0, negative, text, a fraction, too large for a whole number): `That is not an amount of gold. Syntax: deposit <amount> or deposit all`; more than the purse holds: `You can't deposit 11 gold coins: you have only 10 gold coins in your purse.` |
| `deposit all` | the same for every coin in the purse | no coins: `You have no coins in your purse to deposit.` |
| `withdraw <amount>` | takes the coins out of the vault into the purse, takes the same from the balance: `You withdraw 15 gold coins. Your balance here is 25 gold.` | no amount: `Withdraw how much? Syntax: withdraw <amount> or withdraw all`; a bad amount: `That is not an amount of gold. Syntax: withdraw <amount> or withdraw all`; more than the balance: `You can't withdraw 11 gold: your balance here is 10 gold.`; the carry rule: `You can't carry that much: it is too heavy.` (the coins weigh 1 each and count against `Living.MaxCarriedWeight`, as in buy); the vault cannot cover it: `The vault does not hold that much.` |
| `withdraw all` | the same for the whole balance | no balance: `You have no balance here.` |
| `balance`, `check balance` | `Your balance here is 25 gold.` | none: `You have no balance here.` |

- Saving is write-through. Deposit saves the room first, then the player (a crash between the two duplicates coins rather than loses them); withdraw saves the
  player first, then the room, as `sell` and `buy` do.
- The room is told `<name> makes a deposit.` / `<name> makes a withdrawal.` (not the amounts) **(chosen)**.
- A balance that would pass the largest whole number is not guarded (the purse is a whole number too).

## 3. Rooms, files and editing

- **Area file.** `type: bank` (specs/ROOM_FILES.md section 4a). There is no `bank:` key: the vault and the balances are state and are not in the file. The
  exporter writes `type: bank` and nothing else of the bank; an exported file imports again with no change, and importing never touches the state. A `shop:`
  key on a bank is an import error as on any room that is not a shop.
- **Changing the kind.** A room may become a bank and a bank may become another kind (the importer, the admin API and the website all use the same in-place
  change as for shops). **(chosen)** A bank whose vault holds money does **not** become another kind: the admin API refuses it with a field error on `Kind`
  (`The vault holds 30 gold, so this bank cannot become a room of type shop.`) and the importer refuses the whole import (`t.hall: the bank holds 30 gold and
  cannot become a room of type shop.`, nothing written). An empty bank changes as a shop does and its (empty) fields are dropped.
- **Admin API (additive, `contracts/mud/admin.proto`).** `RoomDetail.bank` (20), a `RoomBank { int64 vault_total = 1; int32 accounts = 2; }`, present only for a
  bank (its presence is the bank flag; `kind` also says `bank`), **read-only**: `UpdateRoom` ignores it. `RoomDetail.kind` and `RoomEditRequest.kind` take `bank`.
  `CreateRoom` with kind `bank` makes an empty bank; `MoveRoom` carries the vault and the balances to the new key.
- **Website.** The room editor's **Room type** select has `Bank`. For the bank type a **Bank** section (a collapsible `<details>`, arrow at the left) shows the
  read-only text `The vault holds N gold in M accounts.` (`1 account` for one); it has no input and no button of its own, the pinned Save bar saves the form.
  Choosing another type for a bank that holds money shows `This bank cannot become a shop: the vault holds 30 gold in 2 accounts.` before saving; core refuses
  it anyway. The rooms list shows `bank` after the key.
- No bank room is added to the default area.

## 4. Tests

`MUD.Tests/BankTests.cs` (each command and refusal, NPCs, balances local per room with two banks, the invariant, the unguarded edited vault, a bank is not a
shop and the shop commands refuse in a bank and the bank commands in a shop, the document round trip, `SaveState`, the area file `type: bank`, the state kept on
re-import, the export round trip, the kind change and its refusal), `MUD.Tests/AdminApiTests.Banks.cs` (the bank record live and stored, create, change of
kind, the refusal with the total, move), `MUD.Web.Tests/BankWebTests.cs` (presenter, the note, the rendered Bank section and select).

## 5. Not verified

Real MongoDB writes and reads of `vault` and `balances` (the tests use in-memory repositories and the driver's serializer on documents), the live
`RoomRepository` cache swap when a bank is turned into another kind with players in it, and the website in a browser.
