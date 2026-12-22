# Shops: gold, item values, shop rooms with real stock, and list, buy, sell and value

Card t_f4484e07. Status: **built.** Owner request 2026-12-21: "Implement shops that have an inventory and you can buy or sell things!" and (earlier,
specs/ITEM_KINDS.md section 11) "a shop that is also a room".

Wording marked **(chosen)** is a rule the card had to choose because the owner gave none; the owner may change it.

## 1. Gold (the purse)

- A living (player or NPC) has a **purse** (`Living.Purse`, specs/ITEM_KINDS.md section 17): its coins are real items, a stack of gold coins (section 16), each
  worth 1 gold. The whole number `Living.Gold` is **gone**. The price of everything is paid in coins from the purse and what a shop pays goes into it.
- A new player starts with no coins **(chosen)**. `score` ends with a line `Coins: <n> gold coins` for every coin the living has (the purse and the containers
  on the person), or `Coins: none` **(chosen)**. A player's field-level save writes `purse` even when it is empty (an empty list), because the snapshot omits it
  and a `$set` of only the fields present would leave the old coins stored.
- The website player editor and the admin API have a **Coins** number (section 6): it replaces the purse contents with that many gold coins.
- **One-time migration** `GoldToCoinsMigration` (wired with the other start-up steps in `MUD.Main/Program.cs`, to be deleted later): a stored player with `gold`
  n above 0 gets a purse of n gold coins (n gold = n coins) and `gold` is set to 0 (the repository can only set fields, so the old field stays stored as 0 and
  is never read; a second run finds nothing above 0 and writes nothing). Item and template values are **not** rescaled: `value` stays in gold.

## 2. Value

- Every item and item template has a whole-number **value** in gold, 0 or more, default 0. It is one more field of `ItemProperties`
  (specs/ITEM_TEMPLATES.md "Item properties"), so an item made from a template copies it and an area-file reward takes it from the file or the template.
- Stored flat as `value`, omitted when 0, on every kind (it is not owned by a kind, like `weight`). Item template: `value` in Mongo, `value` in the
  admin API (`ItemTemplateRecord.value`, field 29, additive), **Value (gold)** in the template editor (Equipment section). Area YAML: the `value` key of
  a search reward (an inline reward or on top of `template:`).

## 3. Shop

- A **Shop** (`MUD.Core/GameObjects/Shop.cs`) holds a stock of items for sale. It implements `IContainer` (`Contents` is the stock; the capacity is
  unlimited), so a stocked shop could be handled with the container rules.
- A room has an optional `Room.Shop` (null = not a shop). Stored on the room as `shop`, omitted when none. The stock is **kept apart from the items
  lying in the room** (`Room.Items` is unchanged and a shop's items are never in it).

| Stored field of `shop` | Kind | Meaning |
|---|---|---|
| `sellPercent` | int, default 100 | what a player pays, as a percent of the item's value |
| `buyPercent` | int, default 50 | what the shop pays a player, as a percent of the value |
| `startingStock` | list of `{ template, count }` | item template keys and counts; **definition** (omitted when empty) |
| `stock` | list of items | the items in stock now; **state**; always stored |
| `stocked` | bool | true once the stock has been made; **state** |

- **Real counts.** Buying removes the item (the object itself) from `stock`, selling adds it. The same item can be bought again at the sell percent.
- **First stocking, not a restock.** The stock is made from `startingStock` (one item per count, `ItemTemplate.ToItem()`; a missing template is skipped)
  only when the shop has not been stocked (`stocked` false): when the importer first writes the shop, when the admin API first makes a room a shop, or
  when a room is created as a shop. After that the stock lives in the stored room and changing `startingStock` does not change it.
- **Percents and price.** Price = value x sell percent / 100, **rounded to the nearest whole gold, halves up** (integer arithmetic, no overflow for
  values up to `int.MaxValue`). Payment = value x buy percent / 100, rounded the same way. Examples: value 3 at 50 percent is 2; value 1 at 50 percent
  is 1; value 10 at 33 percent is 3.

## 4. Commands (MUD.Core/Commands/Living, default category)

The commands act on the shop of the room the living is in. An NPC uses the same commands (no special case). Items inside a container are not
accessible (specs/ITEM_KINDS.md section 3), so they are not found. Each save is a write-through as `get` and `drop` do (buy: player then room, so a
crash duplicates rather than loses; sell: room then player). The room hears `<name> buys <items>.` and `<name> sells <items>.`

| Command | Behaviour | Refusals (one plain sentence each) |
|---|---|---|
| `list` | One line per kind of item (same short description and price): `<name> - <price> gold (<count>)` | `There is no shop here.`; `There is nothing for sale here.` |
| `buy <item> [count]` | Takes `count` (default 1) of the first matching kind from the stock, takes the total **in coins from the purse only** (not from other containers; **chosen**) and puts the items in the inventory: `You buy <items> for <n> gold coins.` A trailing whole number is the count | no shop; `The shop has no <x> for sale.`; `The shop has only <n> of <item>.`; `You must buy at least one.`; `You need <n> gold coins for that and you have only <m> gold coins in your purse.`; `You can't carry that much: it is too heavy.` (the weight rule of the carry check: `CarriedWeight` minus the price (the coins leave the purse) plus the total weight of what is bought must not pass `MaxCarriedWeight`) |
| `sell <item>` | Every matching **carried** item (not worn, not held) whose payment is above 0 goes to the stock; pays the total in gold coins into the purse: `You sell <items> for <n> gold coins.` Coins are matched and refused: `The shop does not buy coins.` | no shop; `You don't have any <x> to sell.`; `You are wearing\|holding a <item>: remove\|lower it first.`; `The shop will not buy <item>: it is worth nothing.` |
| `value <item>` | `The shop would pay <n> gold for <item>.` for a carried item; sells nothing | no shop; `You are not carrying any <x>.`; `The shop will not buy <item>: it is worth nothing.` |

Chosen: an item is "worth nothing" to a shop when its payment rounds to 0 (value 0, or a buy percent that is too low). A container sold with things
inside it goes to the shop with its contents **(chosen: no extra rule)**. A purse that would pass `int.MaxValue` coins is held at `int.MaxValue`. Shops have no coins of their own and add none to their stock; `list` and `value` still show prices in gold.

## 5. Area files (specs/ROOM_FILES.md)

```
- key: store
  short: a store
  long: A store.
  shop:
    sellPercent: 100        # default 100
    buyPercent: 50          # default 50
    stock:                  # the STARTING stock
      - template: town.sword
        count: 2            # default 1
```

- Keys are checked (unknown key, a negative percent and a count below 1 are errors). Every `template` must exist in the item template library, or the
  import is refused (and so is an import with no library to check against).
- `shop` is a definition field (`AreaImporter.DefinitionFields`, an optional one: a file without it clears a stored shop; a room that never had one is
  not given the key). The percents and `startingStock` are written from the file on every import.
- **No coins in a shop (specs/ITEM_KINDS.md section 16).** A shop does not stock coins: `StockFrom` skips a `coins` template, an import or an admin room edit that names one in `stock` is refused, and `sell` refuses a stack of coins with `The shop does not buy coins.` (a coin is not worth gold to a shop; the purse is card 2).
- **No duplicate stock on re-import.** The stock list of the file is applied only if the stored shop has not been stocked: the importer reads
  `shop.stocked` of the stored room; when true it keeps the stored `stock` (and `stocked`) exactly and writes only the percents and the starting stock.
  A shop that sold out (`stock` empty, `stocked` true) stays sold out. A file with no `shop` for a stored shop removes the shop and its stock.
- The exporter writes `shop` with the percents and the starting stock; the items in stock are state and are not exported. The export check needs the
  item template library (`AreaExporter(store, areas, npcs, templates)`), so a shop room can be exported.

## 6. Admin API and website

- `RoomDetail.shop` (18, `RoomShop`: `sell_percent`, `buy_percent`, `starting_stock` as `ShopStockLine { template, count }`, read-only `items_in_stock`),
  absent when the room is no shop. `RoomEditRequest.shop_set` (20) and `shop` (21): applied only when `shop_set` is true (a caller that predates them
  leaves the shop alone); `shop` present makes or keeps the room a shop with those percents and starting stock, `shop` absent removes it. The first time
  a room becomes a shop it is stocked; a shop that has been stocked keeps its stock. `UpdateRoom` writes one audit row `shop` (old and new definition:
  percents and starting stock, not the items). `CreateRoom` takes it too. Refused with a field error on `Shop`: a percent outside 0 to 10000, more than
  50 stock lines, a count outside 1 to 1000, a template that does not exist (or an empty one).
- `ItemTemplateRecord.value` (29); an error on `Value` when negative; audit row `value`.
- `PlayerDetail.coins` (13) and `UpdatePlayerRequest.optional coins` (13) (the field `gold` renamed, same number, so the wire form is unchanged): the whole
  number of gold coins in the purse, applied only when sent; it **replaces the purse contents** with one stack of that many coins; negative is refused with a
  field error on `Coins`; audit row `coins` (old and new total) and the stored `purse` list is written.
- Website: the room editor has a collapsed **Shop** section (checkbox "This room is a shop", the two percents, and starting stock lines each a native
  select of the item templates plus a count; no Cancel; saved by the pinned Save bar; the draft keeps the section). The item template editor has the
  **Value (gold)** field in Equipment. The player editor has a **Coins (gold coins in the purse)** field (`#pe-coins`).

## 7. Not built / left open

- No restock timer, no per-shop currency other than gold, no haggling, no shopkeeper NPC, no selling of worn or held items without taking them off.
- `buy` takes the first matching kind only; `sell` sells every match of the typed words that is carried and worth something.
- Not verified here: nothing was run against MongoDB (the repositories' real field-level writes of `shop` and `purse`, and the migration); the in-memory fakes of the tests
  model `$set` per top-level field, which is what the code writes.
