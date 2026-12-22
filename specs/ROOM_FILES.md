# Planar Realms — Room Content Files and Import Semantics

> **SUPERSEDED IN PART by the V2 owner decisions (D39); see [ARCHITECTURE_V2.md](ARCHITECTURE_V2.md) and [OPEN_QUESTIONS_V2.md](OPEN_QUESTIONS_V2.md).**
> The area YAML is only an optional, manually triggered one-off import/export format; the database is the sole source of truth and there is no recurring sync.
> Obsolete: section 4.5 and section 7 (properties and the behavior registry; replaced by behavior entries on entities), section 6 (re-import semantics) and section 9 (`local_modified`, `source_hash`, `--force`/`--adopt`).
> Section 8 (`class:` room subclass) is superseded by the plain room kind plus behavior entries. Import must be collision-safe (never silently overwrite). The rest of this file is unchanged and still describes the format and today's code.
> Still accurate (describe the file format): sections 3 (identity), 4.1 to 4.4 (area header, room, exits, features), 5 (definition versus state), 10 (area, X, Y, Z) and 11 (text normalization). Section 2 describes the code at its base commit and is historical. Since card P2-5 `WorldSettings:ImportOnStartup` defaults to `false`; see CONFIGURATION.md, "Importing area files".
> Since card P2-4 the `search` property is stored as the room's core `search` component (`search.entries[]`: `id`, `target`, `refreshMilliseconds`, `reward`, `nextRewardAt`), not in `ExtendedProperties`, which no longer exists. The YAML `properties:` form of 4.5 is unchanged for rooms; features no longer accept `properties:`. The cooldown (`nextRewardAt`) is stored, so it survives a restart (section 7.4).
> `ExtendedProperty` and `GameObject.ExtendedProperties` were deleted in P2-4. Every remaining mention of them below (sections 2, 5, 6 and 7) is historical description of the pre-P2-4 code and design, not current behavior; read "property" there as a component or behavior entry (ARCHITECTURE_V2.md section 5).

Status: DRAFT specification. Docs only; nothing here is implemented.
Task: t_2c9f6235. Branch: roomspec (based on `hermes`).

Conventions in this document:
- MUST / SHOULD / MAY have their RFC 2119 meaning.
- "Today" describes the code at base commit cf8b7df, with file references.
- "Proposed" describes what this spec requires of future work.

## 1. Purpose and non-goals

Purpose: define one YAML file format (one file per area) for authored room
content, and the import ("upsert") rules that load it into MongoDB without
destroying runtime state or in-game edits.

Non-goals (separate work, not specified here): the importer code, the
`locally modified` implementation, a generator, a web backend, items/NPC
files. Those are only constrained where this spec says so.

## 2. Grounding: what the code does today

Facts established by reading the code:

- `Room : GameObject : Entity` (MUD.Core/GameObjects/Room.cs, GameObject.cs,
  MUD.Data/Entity.cs).
- Persisted-looking members of Room: `Items` (List<InventoryItem>),
  `Features` (List<Feature>), `Exits` (List<Exit>). Inherited from
  GameObject: `ShortDescription`, `LongDescription`, `Plurals`, `Adjectives`,
  `Handles`, `ExtendedProperties` (List<ExtendedProperty>). Inherited from
  Entity: `Id`.
- Non-persisted Room members: `Occupants`/`_occupants`, `RoomCommandSource`
  (`[BsonIgnore]`), and the private fields. Entity has `[BsonIgnoreExtraElements
  (Inherited = true)]`, so unknown stored fields are tolerated on read.
- `Exit` has only `Name` and `DestinationId`. `DestinationId` is annotated
  `[BsonRepresentation(BsonType.ObjectId)]`. `Entity.Id` carries the same
  annotation.
- `Feature : GameObject` is an empty subclass. Features have their own
  descriptions, handles and extended properties, but no key.
- `ExtendedProperty : Entity` (MUD.Core/Properties/ExtendedProperty.cs) has a
  public field `objectContext` and abstract `InitializeProperty()` /
  `RemoveProperty()`.
- `BasicSearchProperty` (Properties/RoomProperties) has public fields
  `SearchTarget` (string), `Reward` (InventoryItem), `RefreshInterval` (int,
  milliseconds), and a private `_nextReward` (DateTime) used as the cooldown.
  `_nextReward` is private, so it is not persisted today, and it is runtime
  state.
- `MUD.PlanarRealms/.../TowerOfAellioc_1.cs` is a `Room` subclass whose
  constructor adds `new SearchProperty(lambda)`. The lambda says that
  searching "table" gives "a really cool sword", and anything else gives
  "nothing of any value". No `SearchProperty` type exists in
  MUD.Core/Properties (only `BasicSearchProperty`), and the file's namespace
  (`...Planes.Neutral.Rooms`) does not match its folder. So this example is
  already stale relative to the property model.
- `Repository<T>` (MUD.Data/Repository.cs): `Update` is `ReplaceOne` of the
  whole document, and returns false unless `ModifiedCount == 1` (so an
  unchanged document reads as failure). There is no upsert, no partial
  update, and no bulk operation. It keeps a per-process `_modelCache` of live
  objects keyed by Id; `Update` and `Delete` do not refresh a stale cached
  instance, so after an out-of-band write the cache still holds the old
  object.
- `Room.Save()` inserts when `Id` is blank and replaces otherwise. Creator
  commands (e.g. Terraform) mutate `Exits`, descriptions etc. on live rooms
  and save them. Terraform LINK adds the reverse exit as a separate manual
  step with its own name.
- Nothing today models Area, X, Y or Z.
- Mongo class maps are created through DI (MongoDBClassMapManager), so room
  subclasses resolve their constructors from the container.

Consequences this spec depends on (each needs follow-up implementation work;
see section 14):
1. Human-readable string `_id`s (`castle.throne_room`) conflict with the
   `BsonType.ObjectId` representation on `Entity.Id` and `Exit.DestinationId`.
   Those annotations must be changed to plain string (rooms without an
   authored key then need an explicit generated ObjectId-hex string).
2. Whole-document `ReplaceOne` cannot be used by the importer; it would wipe
   state. Field-level `$set` is required.
3. Live cached `Room` objects must be refreshed after an import.
4. Cooldown state of properties must live somewhere persistable and separate
   from configuration (see 7.4).

## 3. Identity

- Room identity is a string `_id`. For authored rooms `_id` equals the room's
  full key: `<area.prefix>.<local_key>`, e.g. `tower_of_aellioc.entry`.
- Rooms created in-game or without an authored key get a generated ObjectId
  string (24 hex chars). The importer never touches these unless a file
  explicitly names them (it MUST NOT, and SHOULD warn if a full key matches
  the 24-hex pattern).
- Key grammar: lowercase letters, digits, `_`; segments joined by `.`.
  Regex for a local key: `^[a-z0-9_]+$`. Area prefix: `^[a-z0-9_]+(\.[a-z0-9_]+)*$`.
  Full key = prefix + "." + local key. Keys are case-sensitive in storage but
  the grammar forbids uppercase, so this is moot for authored data.
- Keys are permanent. Renaming a key is a different room (old one becomes an
  orphan, see 9.5). There is no rename operation in the file format.
- Exits within a file MAY use a local key (`entry`) or a fully qualified key
  (`castle.gate`) to reference another area. Resolution: if the value
  contains a `.` it is a full key; otherwise it is prefixed with this file's
  area prefix. (Local keys cannot contain `.`, so this is unambiguous.)

## 4. File layout

- One file per area, UTF-8, extension `.yaml`. Suggested location:
  `MUD.PlanarRealms/Areas/<prefix>.yaml` (location is not normative).
- Top level has the keys `area` and `rooms`, and optionally `npcs` (4.7). Unknown top-level or
  unknown room-level keys are a validation error (typos must not silently
  drop content). Keys beginning with `x-` are ignored (free-form metadata).
- `schema_version: 1` is REQUIRED in the `area` block.

### 4.1 Area header

```
area:
  schema_version: 1          # required, integer
  prefix: tower_of_aellioc   # required, key prefix (section 3)
  name: "Tower of Aellioc"   # required, display name
  description: "..."         # optional, one line, at most 200 characters; stored on the area record (see below)
  defaults:                  # optional, shared defaults applied to each room
    coords:
      z: 0                   # default z (see section 10)
    properties: []           # property configs added to EVERY room (rare)
```

**The area record (collection `area`).** An area is also a stored entity: `_id` is the prefix, plus `name` and `description`
(specs/ADMIN_API.md "Areas"). The website lists and edits these records and offers them in every area dropdown. The importer treats the
header like this:

- `AreaDefinition` carries `Prefix`, `Name` and `Description` (the parser now keeps `description`; it used to be read and dropped).
- When a file is imported for real (not a dry run) and no record with that prefix exists, the importer **creates** it from the file's `name`
  and `description`. A name or description that the record rules refuse (name over 100 characters, description over 200, control
  characters) does not fail the import: the record gets a readable name made from the prefix (`desert_oasis` -> `Desert oasis`) and/or an empty
  description, and the import report says so.
- When a record already exists the importer **never overwrites it**: web edits win over the file, on every import, whatever the file says.
  The report line for the area shows no change. To change a stored name or description, use the Areas page.
- A dry run, and an import that fails validation, write no record. The record is written just before the rooms; if it cannot be
  written the rooms are still imported and the report carries a note (re-run the import to create it).
- The same rule holds for the generators and `regen`: they never touch the record.
- Core also makes sure every distinct `Room.Area` has a record on start (after the startup import, so the file's own name and description
  win over the readable-name fallback); see specs/ADMIN_API.md "Areas".
- **The default area.** An area with id `default` and name `Default` always exists: core creates it at start when it is missing
  (`DefaultArea.Ensure`; description `The default area.`), never overwriting a record's edited name or description. It cannot be deleted
  (`DeleteArea` answers `REFUSED`, "The default area cannot be deleted."), its id is fixed like every area id, and its name and description
  stay editable. Wherever the website needs an area and no link or query string supplied one (Create room, New item template, the terrain
  library page and a new terrain entry), `default` is preselected. The shipped sample file `MUD.Main/Content/default.yaml` (prefix `default`,
  rooms `default.hall`, `default.city_square` south of the hall, `default.general_store` east of the square, ...) and the sample map `maps/sample_land.map.yaml` (generator prefix `default`; the map keeps its file name, a map name
  is independent of its area) belong to it. `maps/sample_city.map.yaml` (prefix `sample_city`) is not part of it.
- **Consolidation of the earlier sample areas.** `sample_area` and `sample_land` were folded into `default` by a one-off startup migration, removed
  after completion on 2026-11-29.
- Renaming an area's prefix is not an operation: it means moving the rooms (`MoveRoom`), and the old record is then deleted by hand once
  it has no rooms.
- **Export writes the header from the area record.** `AreaExporter` (the creator command `export area` and the website's Export YAML
  button) writes `name` and, when it is not empty, `description` from the area record, so an exported file re-imports to the same name.
  With no record (or when the record store cannot be read) `name` is the prefix and there is no `description`. No other header field is
  written, and importing a file still never overwrites an existing area record.

**What an area export contains (scope rules).** Every stored room whose `Area` is the prefix: every level and every room, placed or not
(rooms with no `coords`). Definition fields only (section 5): descriptions, handles, coords, permanent exits, features, search entries
(including a search reward, which is exported inline as an item DEFINITION, with `x-gen: {templateId, templateVersion}` when it was
copied from a template, section 4.5) and behaviors. Never exported: items on the floor, occupants (players and creatures), search
cooldowns (`nextRewardAt`), found-flags, and runtime-only exits such as an open secret exit. A room's own generator provenance (`x-gen`
on the room) is not exported either: an exported generated room reads back as an ordinary room, so re-importing the file keeps its text as
it is and never lets the generator replace it (section 12). The website's export adds a note line when the area has generated rooms
(`ExportAreaReply.notes`, specs/ADMIN_API.md "Area export").

`defaults` rules:
- Only the listed sub-keys are allowed. A default applies to a room only when
  the room omits that field entirely. Lists are not merged: if a room
  specifies `properties`, the default is not used for it. (Deliberate: merging
  rules hide where a value came from.)
- Defaults are resolved at parse time into concrete room values before
  validation and before diffing. The database stores resolved values only;
  it never stores "inherited from default".

### 4.2 Room

```
rooms:
  - key: entry                     # required, local key
    short: "the entrance hall"     # required
    long: "..."                    # required, may be multi-line
    handles: [hall]                # optional (GameObject.Handles)
    adjectives: [grand]            # optional (GameObject.Adjectives)
    plurals: []                    # optional (GameObject.Plurals)
    coords: {x: 0, y: 0, z: 0}     # optional, see section 10
    exits: [...]                   # optional, see 4.3
    features: [...]                # optional, see 4.4
    properties: [...]              # optional, see 4.5
    class: null                    # optional, see section 8
```

Mapping to the model: `short` -> `ShortDescription`, `long` ->
`LongDescription`. `handles`/`adjectives`/`plurals` map one-to-one. A missing
optional list is treated as empty (and so, on import, clears the stored list;
see 6.2). Note `Plurals` has no initializer in GameObject today (null), so
the importer MUST write an explicit empty list, and `IsPluralMatchForString`
needs a null guard — follow-up (section 14).

### 4a. Room kinds (`type`; card t_4a306a01)

Owner decision 2026-12-21: "Shops and banks shouldn't overlap. Let's make them each subclasses of room." A room has exactly one **kind**, and the kind is a
concrete class, the pattern of the item kinds (specs/ITEM_KINDS.md): `Room` (a plain room), `ShopRoom : Room` or `BankRoom : Room` (card t_0217a307, which added
the bank and nothing else to the mechanism).

| Kind word | Class | Owns (besides the common fields) |
|---|---|---|
| `room` | `Room` | nothing |
| `shop` | `ShopRoom` | `sellPercent`, `buyPercent`, `startingStock` (definition), `stock`, `stocked` (state); specs/SHOPS.md |
| `bank` | `BankRoom` | `vault`, `balances` (both state, never in a file); specs/BANKS.md |

- **Stored.** The class discriminator `_t` stored with the room document names the kind (the last name is the class, as for items). **A room document with no
  discriminator is a plain `Room`**: the live rooms have none (or the plain chain `["Entity","GameObject","Room"]`) and keep loading. The importer writes no
  discriminator for a plain room it inserts. Fields a kind does not own are not stored. The class name of a kind is unique across the solution and the test
  projects (a test checks the kind classes), as for items.
- **`Room.Kinds`** lists the words; `Room.Create(kind, repository)` makes the class of a word (null for a word that is no kind); `Room.KindOfClass(name)` is the
  word of a stored class name. Every creation path makes the room from its kind: the importer's carrier, `AdminApi` create and relocate, and the creator's `build`
  command (a plain `Room`, as before).
- **Area file key `type`.** `room` (the default; it is omitted by the exporter), `shop` or `bank`. Any other value is an import error naming the allowed ones
  (`room 'hall': 'type' must be one of room, shop, bank.`). A bank has no key of its own: its vault and balances are state (specs/BANKS.md). An import that
  would change a bank holding money to another kind is refused as a whole (`t.hall: the bank holds 30 gold and cannot become a room of type shop.`). The key `shop:` is only for a room of type shop: on a room whose `type` is not shop it is an import error
  (`room 'hall': 'shop' is only for a room of type shop.`). **Chosen:** a `shop:` key with **no** `type` is read as type shop, so a file written before
  this card still imports; `default.yaml` says `type: shop` now. A shop with no `shop:` key has the default percents (100 and 50) and no starting stock.
- **Changing the kind of a stored room (chosen).** The importer's field-level upsert of a room that exists as another kind **changes its kind in place**: the
  stored document is rewritten with the new class, keeping the shared fields and everything stored that belongs to both kinds (descriptions, exits, features,
  search state, behaviors, `Items`) and dropping what only the old kind owns (a shop becoming a plain room loses its prices, starting stock and stock). The
  import summary says so: `Import complete: 0 inserted, 1 updated, 0 unchanged, 0 orphaned. Room type changed: t.hall: room to shop.` (`ImportResult.KindChanges`).
  A live (cached) room of the old class is replaced by a room of the new class: the people in it and the heartbeat entry follow, and its items stay.
- **Export.** The exporter reads the kind from the stored class, writes `type: shop` for a shop (and nothing for a plain room) and the `shop:` key for a shop;
  an exported file imports again with no change.
- **Definition fields.** `AreaImporter.DefinitionFields` lists `sellPercent`, `buyPercent` and `startingStock` (they were under `shop`) instead of `shop`; they
  are written for a shop room only. The stock and `stocked` are state, set once when the room is first stocked (specs/SHOPS.md section 5).
- **Website and admin API.** `RoomDetail.kind` (19) and `RoomEditRequest.optional kind` (22); the room editor's "Room type" select (specs/ADMIN_API.md,
  specs/WEB_BLAZOR.md, the room editor).
- **One-time migration.** `ShopRoomMigration` (wired in `MUD.Main/Program.cs` before the content import; delete it and its call once it has run on the live
  database) rewrites every stored room that has the old field `shop` (a shop as an optional part) as a `ShopRoom` document: the fields move up to the room, the
  `shop` field is gone and the class name is written; a room whose `shop` is null loses the field and stays plain. A second run finds no `shop` field and writes
  nothing. Live database, read-only, read by card t_4a306a01: 6 rooms in total, 0 with a `shop` field (3 with no discriminator, 3 with the plain chain), so the step converts
  nothing there today.

### 4.3 Exits

```
exits:
  - dir: north                 # required; maps to Exit.Name
    to: great_hall             # required; local or full room key
    reverse: south             # optional; creates/maintains the return exit
  - dir: out
    to: town.gate              # cross-area full key
```

- `dir` is the exit name as typed by the player (`Room.RebuildExitCommands`
  keys commands from `Exit.Name`; it already knows the 10 compass names and
  their short aliases). Within one room, `dir` MUST be unique (case
  insensitive). Today nothing enforces this.
- `to` resolves to `Exit.DestinationId`.
- `reverse` is the name of the exit on the destination room that points back
  here. Semantics: the importer expands it, in memory before validation, into
  an exit on the destination room `{dir: <reverse>, to: <this room's full
  key>}`. Rules:
  - If the destination room is in the same file and ALSO declares an exit
    with the same `dir` back to this room, the two must agree; otherwise
    a conflicting explicit exit is a validation error.
  - If the destination room is in the same file and does not declare it, the
    importer synthesizes it as if it had been written.
  - If the destination is in another area (full key), `reverse` is a
    validation error. A file only has authority over its own rooms; the other
    area's file must declare its own exit. (Avoids one import editing
    rooms owned by another file.)
  - A synthesized reverse exit is attributed to this file; for ownership
    and 6.2 it is treated exactly like an authored exit on the destination
    room.
- There is no shorthand for automatic compass opposites. The author states
  the reverse name; this avoids guessing for non-compass exits ("up the
  ladder" / "down the ladder").
- Doors, locks, hidden flags etc. do not exist on `Exit` today and are
  out of scope. When added they become definition fields of an exit; unknown
  keys are rejected until then.

### 4.4 Features

A feature is a described, matchable thing in a room that is not an item
(table, statue). It is a `Feature : GameObject`.

```
features:
  - short: "a heavy oak table"
    long: "The table is scarred by years of use."                 # the one look text
    room_line: "A heavy oak table stands against the far wall."   # optional
    handles: [table]
    adjectives: [oak, heavy]
    plurals: [tables]
    properties: [...]          # optional, same form as 4.5
```

Feature text fields (all independent; any may be omitted):
- `handles` / `adjectives` / `plurals`: the nouns a player can target
  (`look table`).
- `room_line` -> `Feature.RoomLine`: appended to the room description (after
  the room's `long`, one space between pieces). Omitted or empty means the
  feature adds nothing to the room description.
- `long` -> `LongDescription`: required. The ONE look text of the feature:
  shown for `look <noun>`. (A feature used to have a second text, `detail`;
  it was merged into `long`, see the deprecation note below.)

`room_line` follows the text rules of section 11. An empty value
is the same as an omitted one and is stored as null. Features are replaced as
part of the `Features` list (6.2): a feature is matched by `short`; for a
matched feature the file's `long` and `room_line` replace the stored values,
and omitting `room_line` clears it. Removing a feature from the file removes it
from the room on the next import. The creator `export` command writes
`room_line` only when set, and import -> export -> import is stable.

### 4.6 Outside, night descriptions and sun messages (card t_d74a4942, specs/WORLD_CLOCK.md)

Optional room keys, all omitted when unset (an empty text is the same as omitted):

```
- key: glade
  short: "a glade"
  long: "A sunny glade."
  nightDescription: "A moonlit glade."     # shown instead of long at night
  outside: true                            # open to the sky; default false
  sunsetMessage: "Gold light fades."       # default: The sun slips below the horizon as the day ends.
  sunriseMessage: "Birds greet the dawn."  # default: The sun rises to the east and begins a new day.
  features:
    - short: "a pond"
      long: "A bright pond."
      nightDescription: "A black pond."    # optional, shown instead of long at night
```

A room can be a shop: the key `type: shop` (section 4a) makes it one, and the optional key `shop` (`sellPercent`, `buyPercent`, `stock` of `template` and `count`) then holds its prices and its STARTING stock. These are definition fields of the shop room; the stock of the file is made only when the stored shop has not been stocked, so a re-import never duplicates it (specs/SHOPS.md section 5). A search reward also takes `value` (gold).

`outside` must be `true` or `false`. A night description follows the `long` rules (section 11, 4000 characters). They are definition fields
(`NightDescription`, `Outside`, `SunsetMessage`, `SunriseMessage` on the room, `NightDescription` on a feature): an import writes the file's value, and
a file that no longer sets one clears the stored value; a room that never had it is not given the key. The exporter writes them only when set.

`light` (card t_d61afc00, specs/ROOM_LIGHT.md) is an optional whole number 0 to 255, default 120, omitted by the exporter when 120; anything else is
refused with `'light' must be a whole number from 0 to 255.` It is a definition field (`Light`): a file without it puts the stored room back to 120.

**Deprecated alias `detail` (accepted for one more release).** Old area files
may still carry `detail:` on a feature. The parser accepts it as an alias of
`long`: a non-empty `detail` WINS and becomes `long` (it is what players have
been seeing, so old files keep behaving the same), and `long` is then not
required. When both are present the import report gets a warning line
`feature <short>: detail merged into long; remove detail`. An empty `detail`
is ignored. The exporter and the creator `export` command write only `long`.
The alias will be removed in a later release (the key then becomes an unknown
key error like any other).

**Stored data.** The one-off merge of a stored `DetailDescription` into `LongDescription` (rooms and terrain feature templates) was removed after
completion on 2026-11-29; a stored `DetailDescription` element is ignored on read.

Features have no key, so identity within a room is the `short` string
(case-insensitive, unique within the room; duplicates are a validation
error). Feature order in the file is the stored order.

### 4.5 Extended properties (named, parameterized behaviors)

Extended properties are written as a behavior name plus parameters. The name
resolves through the behavior registry (section 7).

```
properties:
  - behavior: search           # required, registered behavior name
    id: table_search           # required, unique among this owner's properties
    params:                    # behavior-specific, validated by the behavior
      target: table
      refresh_ms: 60000
      reward:
        short: "a really cool sword"
        long: "A sword that is really, truly cool."
        handles: [sword]
        adjectives: [cool]
```

For `search` the params correspond to `BasicSearchProperty`:
`target` -> `SearchTarget`, `refresh_ms` -> `RefreshInterval`, `reward` ->
`Reward` (an InventoryItem definition; fields as in 4.4 minus `properties`).
`id` is new: it is what makes field-level upsert of a list element possible
(see 6.2). It is stored with the property.

**Reward from an item template.** Instead of an inline definition, a reward may point at an item template of the library
(specs/ITEM_TEMPLATES.md) by id:

```
      reward:
        template: lib.steel_sword   # <area>.<local key>, the template's id
        short: "a cursed sword"     # optional override
        long: "It hums softly."     # optional override
```

- **Item property keys** (a reward, inline or with `template`): `weight` (integer, units of 0.1 oz: `40` = 4 oz, 0..32767), `hands` (0 not
  wieldable, 1 one-handed, 2 two-handed), `wearable` (`true`/`false`) and `slots` (list of slot names, see specs/ITEM_TEMPLATES.md "Item
  properties"). All optional; an absent key means 0 / 0 / false / none. With `template` an absent key takes the template's value and a given
  key wins (as `short` / `long` do). `slots` on an item that is not wearable are dropped. A broken value is a validation error in the same
  style as the other keys. `export` writes a key only when it is not the default, and export then import is stable.
  A weapon reward also takes `kind: weapon`, `polearm` (`true`/`false`, needs `hands: 2`) and `damage` (specs/ITEM_KINDS.md); `polearm` and `damage` are only for a weapon.
- `template` takes the place of the inline fields. `short`, `long` and the item property keys may accompany it as overrides; `handles`, `adjectives` and `plurals`
  may not (a validation error), and an inline reward still needs `short` and `long`. `template` must look like a template id
  (area prefix grammar, a dot, a local key `^[a-z0-9_]+$`).
- The importer **copies**: at import time it reads the template and writes the template's current short, long, handles, adjectives, plurals,
  components and behaviors into the stored reward (the file's `short` / `long` win), and records `templateId` and `templateVersion` on the
  reward (the same idea as a generated feature's `x-gen`, TERRAIN_GENERATORS.md 5.2). The stored reward is an ordinary item definition: play
  never looks the library up, so deleting or editing a template cannot break a room. A later import takes the template as it is then
  (a re-import is the only refresh; there is no `update` for rewards).
- An unknown template id is a validation error naming the id, found in phase 1 with every other error, so nothing is written
  ("validate everything, then write" holds). The same error appears when the importer has no library to look in (for example the importer used
  by `regen` / `update` / the export check, which only see generator output or already stored files).
- `export` writes a copied reward inline, plus `x-gen: {templateId, templateVersion}` on it, so the export of an imported room imports back
  (checked without a library) and keeps its provenance. Components and behaviors of a reward are not part of the file form: an exported
  and re-imported reward loses them. Re-import the original file (with `template:`) to get them.
- Deleting a template that rewards still point at is refused (specs/ADMIN_API.md "Item templates"); the template's edit page lists them.

An entry may instead (or also) grant a **discovery**, a named per-player flag:

```
      - behavior: search
        id: floor_search
        params:
          target: floor
          refresh_ms: 0                # required, but a discovery has no room cooldown
          discovery:
            id: hidden_button          # required: the flag's id (global to the world)
            found: "You search the floor and find a small hidden button!"   # optional
            again: "You have already found the button here."               # optional
```

An entry needs a `reward`, a `discovery`, or both (neither is a validation error). All entries of a room are consulted: the first whose
`target` matches the typed target answers (`search table` and `search floor` coexist). A discovery is stored on the player as the component
`search.found` `{ ids: [ "<id>" ] }`, saved with the player (survives relog and restart); it is player state, so an area re-import never
touches it. The first search tells `found`, later searches tell `again`. Behaviors read the flag with `DiscoveryFlags.Has(player, id)`.

Unknown `behavior` or invalid `params` is a validation error.

### 4.6 Behavior entries (`behaviors:`) and the secret exit

A room may carry a `behaviors:` list (owner decisions D5, D53): `hook`, `module`, `type`, optional `priority`, `config` (a mapping) and
`schema_version`. The importer validates the shape (known hook, names, config size, no duplicate hook+module+type) but not the config contents.
Room-file behaviors shipped in core:

| module / type | Hooks (one entry each, same `config`) | Config | What it does |
|---|---|---|---|
| `secretexit` / `SecretExit` | `command.entered` and `heartbeat` | `discovery` (required: the id of the per-player flag, see 4.5), `to` (full room key, required), `verb` (`press`), `noun` (`button`), `dir` (`down`), `open_for_s` (60), texts `press_msg`, `open_msg`, `already_open_msg`, `close_msg`, `close_dest_msg` | A hidden control. `<verb> <noun>` is handled only for a player who has the discovery flag and is in the room; it opens a runtime-only exit `dir` to `to` for `open_for_s` seconds, tells the room, and tells both rooms when it closes. Any other line, and `<verb> <noun>` from a player without the flag, is not handled, so core answers as usual and nothing leaks that the control exists. It does not search: the flag is granted by core's `search` entry with a `discovery` (4.5), so `search floor` keeps core's 3 s delay and messages. |

Discovery is per player (the `search.found` component of 4.5), not room state. The open exit is a runtime-only exit of the room
(`Room.OpenTemporaryExit`): it is not in `Exits`, is never exported, stored or imported, and a restart starts closed. The way back from the
destination is an ordinary permanent exit written in the file (see `default.secret_vault` in `MUD.Main/Content/default.yaml`). The `heartbeat` entry closes the exit (at most one
heartbeat late); without it the exit would stay open.

### 4.7 NPC templates (`npcs:`; card t_81fa50ab)

An optional top-level list of the area's NPC templates (specs/NPC_TEMPLATES.md; collection `npc_template`). Each entry is a mapping; unknown keys are an error. The id is the area `prefix`, a dot and `key` (`^[a-z0-9_]+$`), so a template always belongs to the file's area.

| key | meaning |
|---|---|
| `key` | required, the local part of the id |
| `short`, `long` | required, the room text rules (`long` may be a `|` block, written like a room's) |
| `handles`, `adjectives`, `plurals` | word lists, as for a room |
| `maxHealth`, `maxStamina`, `maxAlacrity` | optional, 0-1000 |
| `experience` | optional, 0 or more |
| `strength`, `dexterity`, `intelligence`, `wisdom`, `constitution`, `charisma` | optional, 0-255 |
| `knownSpells` | optional list of spell keys (`^[a-z0-9]+(-[a-z0-9]+)*$`, specs/SPELLS.md 5.1); written by the exporter only when the template has some |
| `stance` | optional starting stance `dodge`, `parry` or `block` (any case; specs/COMBAT.md R2); written by the exporter only when it is `parry` or `block` (dodge is the default and reads as not set); another word is a parse error |
| `innateWeapons` | optional list of `{ name, damage, woundBands }`; `damage` piercing, slashing, cleaving or blunt; `woundBands` a list of `{ part, from, to, wound }` (`part` a body part or `any`, default `any`; `from` and `to` 0-100; the wound type id is not checked). When present it replaces the default fist and foot. |

A stat that is not given is not set (the default of `Living` applies). The same rules as the admin API (`NpcTemplateRules`, `InnateWeapon.Check`); any broken rule is a validation error and nothing is written (all or nothing, 6.1).

Import: with the NPC template library available (`import` and the startup import have it), a key not in the library is inserted at version 1, a stored template whose definition differs from the file's is replaced and its version goes up by one (the file wins for the template; an edit made on the website to a template that is in a file is overwritten by the next import: chosen, the file is the authored source as for rooms), one that is equal is left alone (no version bump, so importing twice changes nothing). The write is stamped `updatedBy: import`. Templates stored for the area that are not in the file are kept (never deleted, as rooms). A file with `npcs` and no library is a validation error. A dry run writes nothing. The summary line counts rooms only; the plan lists the templates (`ImportResult.NpcPlan`). Duplicate keys in one file are an error.

Export (`export area`, the website's download): when the library is available, the area's templates are written after the rooms as `npcs:`, sorted by id, only the stats that are set, and `innateWeapons` only when the template has its own. The export is checked with a dry-run import as for rooms, and importing it into an empty library gives the same definitions (tested). `export room` writes no `npcs`.

## 5. Definition versus state

Authoritative classification. The importer writes definition fields only.

Definition (authored; overwritten by import, subject to 6.4 and section 9):
- `ShortDescription`, `LongDescription`, `Handles`, `Adjectives`, `Plurals`
- the kind of the room (`type`, section 4a: the stored class discriminator) and the definition fields of the kind (a shop's `sellPercent`, `buyPercent`, `startingStock`)
- `Exits` (name, destination)
- `Features` (all their own descriptive fields and their property configs)
- `ExtendedProperties` configuration (behavior, id, params: `SearchTarget`,
  `RefreshInterval`, `Reward` template)
- `Area`, `X`, `Y`, `Z` (section 10), `class` (section 8)
- Import bookkeeping fields (section 9): `source`, `source_hash` — written by
  the importer, never by hand.

State (never touched by import):
- `Items` (everything on the floor, including items dropped by players)
- Property runtime state, e.g. `_nextReward` / cooldown timestamps
- Anything not named in this document (unknown stored fields, thanks to
  `BsonIgnoreExtraElements`; also fields later added by game systems)
- Transient, never persisted: `Occupants`, `RoomCommandSource`

Rule: a field is state unless it appears in the Definition list. New fields
default to state until this table is amended.

## 6. Import semantics

### 6.1 Overview: validate everything, then write

Import runs in three phases. Nothing is written unless phase 1 passes
completely for the whole file.

Phase 1 — Parse and validate (read-only; may read the DB):
1. YAML parses; `schema_version` supported; no unknown keys; types correct.
2. Area prefix valid. Every room `key` matches the grammar.
3. Duplicate keys: no two rooms in the file with the same full key; no
   two features with the same short in a room; no two exits with the same
   `dir` in a room; no two properties with the same `id` per owner. All
   duplicates are reported, not just the first.
4. Defaults resolved; `reverse` expanded.
5. Dangling exits: every exit `to` must resolve to either a room in this
   file, or (full key) a room that already exists in the database. Anything
   else is an error naming room, `dir`, and the missing key.
6. Every `behavior` is registered and its `params` validate. Every `class`
   (section 8) resolves.
7. Cross-file check: a room in this file whose full key is already in the
   database with a different `source` (owned by another file) is an error
   (key collision between files), never an overwrite.
8. All errors are collected and reported together; any error aborts with
   zero writes.

Phase 2 — Plan (read-only): compute per-room diff against the DB:
`insert`, `update` (list the changed definition fields), `unchanged`, and
`orphaned` (section 9.5). A `--dry-run` mode stops here and prints the plan.

Phase 3 — Apply: execute the plan.
- Rooms are written with field-level `$set` of only the changed definition
  fields (and `$setOnInsert` for state defaults, e.g. `Items: []`, when
  inserting). Never `ReplaceOne`. Never `$set` a state field on an existing
  room.
- Order: all rooms are upserted before any live-cache refresh.
- Atomicity: Mongo has no multi-document guarantee without replica-set
  transactions, so the guarantee is "validate everything first" rather than
  "all or nothing". If apply fails midway the run is safe to re-run
  (idempotent) and the error reports which rooms were written. Use a
  transaction when the deployment supports one (open question, section 15).
- After apply, live objects are refreshed (6.5).

### 6.2 Field-level upsert rules

- Idempotent: importing the same file twice produces no changes the second
  time (diff reports all `unchanged`; zero writes).
- Authoritative per field, not per document: a definition field present in
  the file replaces the stored value of that field completely (lists included:
  `Exits`, `Features`, `Handles` etc. are replaced as a whole list in file
  order, subject to the element-merge exception below). A definition field
  omitted from the file is treated as its empty value and cleared. This is
  what lets removing an exit from the file remove it from the world.
- Never touch state. The `$set` document is built only from the definition
  list in section 5.
- Element-level merge exception (needed to protect state inside definition
  lists): `Features` and `ExtendedProperties` elements can carry runtime
  state inside the element (cooldown, later). Matching is by identity —
  feature by `short`, property by `id` — and for a matched element only the
  definition sub-fields are replaced; its state sub-fields are kept.
  Elements in the DB with no match in the file are removed (definition
  removal) unless flagged locally modified (section 9). Elements in the
  file with no match are added with default state.
- Exits carry no state today and are replaced wholesale as a list, except that
  exits flagged locally added (section 9) are retained.
- Unchanged detection compares resolved values; whitespace in `long` is
  compared after normalization (section 11).
- The importer never deletes a room document. Rooms removed from a file
  become orphans (9.5).

### 6.3 Why exits that players added in-game need care

Creator tools (Terraform LINK/UNLINK) change `Exits` directly in the DB.
A strict "file is authoritative" re-import would silently undo those edits.
That is exactly what the locally-modified mechanism in section 9 exists to
prevent. Until it is implemented, the interim rule is in 9.4.

### 6.4 Which wins

Order of authority per definition field, highest first:
1. If the field is flagged locally modified (section 9): the DB value, and
   the importer reports the divergence instead of writing.
2. The file.
There is never a merge of two edits of the same field.

### 6.5 Interaction with the repository and live objects

- The importer needs new repository operations (proposed, not present
  today): `UpsertDefinition(id, setDocument, insertDefaults)` and a bulk
  lookup of existing ids. The existing `Update` (ReplaceOne) MUST NOT be used
  by the importer.
- After a successful write of a room, any `Repository._modelCache` entry for
  that id MUST be refreshed (reload from DB and swap definition fields onto
  the live instance, preserving `Items`, `Occupants` and runtime state) or
  evicted if no one is in the room. A cached stale `Room` that is later
  `Save()`d with `ReplaceOne` would otherwise write old definitions back and
  undo the import.
- Players currently in an updated room stay in it. `RebuildExitCommands()`
  MUST be called after exits change.

## 7. Behavior registry

### 7.1 Principle

Data describes configuration; code supplies behavior. The file never contains
code. A property in a file is `behavior: <name>` plus `params`; the name is
looked up in a registry that maps it to a concrete `ExtendedProperty` type.

### 7.2 Registry contract (proposed)

A behavior registration provides:
- `name` (stable, lowercase, e.g. `search`) — part of the public file format.
- The .NET type to instantiate (an `ExtendedProperty` subclass; must be DI
  resolvable like other entities).
- A param schema/validator: required and optional params, types, ranges,
  producing validation errors for phase 1.
- A `FromParams(params) -> property` factory and the reverse
  `ToParams(property) -> params` (needed for diffing and for generators and
  the web backend to read config back).
- Which of the property's members are definition vs state (so 6.2 element
  merge knows what to keep). For `BasicSearchProperty`: definition =
  `SearchTarget`, `RefreshInterval`, `Reward`; state = next-reward time.

Registration happens by attribute or by explicit table in the content
assembly; discovery piggybacks on the existing assembly scan in
`World.LoadTypes()`. Mechanism is an implementation choice; the name
and param contracts are normative.

### 7.3 Initial behavior set

Only behaviors that exist as classes today are specified:
- `search` -> `BasicSearchProperty` (params in 4.5).
Other existing properties (Bleeding, Creator, Admin) are Living/Player
properties and are not room-file behaviors.

### 7.4 State for property cooldowns

`_nextReward` is private and unpersisted today, so cooldowns reset on every
boot. To keep "state is never touched by import" meaningful once cooldowns are
persisted, property state must be stored apart from its config, e.g. a
`state` sub-document on the property element that the importer never writes.
Exact shape: implementation task. Requirement: import must not reset it.

### 7.5 Behavior that cannot be data: TowerOfAellioc_1

The tower's search lambda has two parts:
1. `table` -> reward "a really cool sword": this IS data. It is the `search`
   behavior with `target: table` and a `reward` (see worked example). No
   code needed.
2. Anything else -> "You search the X but find nothing of any value.": this
   is the default miss message. `BasicSearchProperty.DoSearch` simply returns
   false on a miss; the caller's generic "nothing" message handling replaces
   the lambda branch. If custom miss text per room is wanted, add an optional
   `miss_message` param to `search`. Not required by this spec.

True arbitrary code (puzzles, scripted events) cannot be expressed as data.
Two mechanisms, in order of preference:

A. Custom registered behavior. Write a new `ExtendedProperty` subclass in the
   content assembly, register it under a new name (e.g. `tower_riddle`), and
   configure it from YAML via `params`. Preferred: it works with any room and
   keeps the room a plain `Room`.

B. Room subclass named in the file. For logic that is really about the room
   as a whole (override of `Examine`, custom enter/exit hooks), the room
   specifies:
   ```
   - key: entry
     class: MUD.PlanarRealms.Planes.AstralCentrum.Rooms.TowerOfAellioc_1
   ```
   Rules: `class` is a full .NET type name that MUST resolve to a `Room`
   subclass in a loaded content assembly (checked in phase 1). The class is
   stored as a Bson discriminator/`class` field so the Mongo class map
   (DI-created via MongoDBClassMapManager) instantiates the right type on
   load. It is a definition field. Changing `class` on an existing room is
   allowed and is reported as a notable change in the plan. A room subclass
   MUST NOT add data in its constructor that duplicates what the file
   defines; constructors are for code-only wiring. Properties added in a
   constructor are not persisted and are not touched by import (they are
   "code-owned").

Existing `TowerOfAellioc_1` should migrate to approach (data), because its
only behavior is expressible as `search` data; its C# class is then
removable. This migration is out of scope here.

## 8. Room subclass resolution (summary)

- The kind of a room (section 4a, key `type`) is resolved first: `room` is a plain `Room`, `shop` is a `ShopRoom`.
- No `class`: instantiated as plain `Room`.
- `class` given: validated in phase 1 as above. Importer never loads
  assemblies; it only looks in assemblies the World already loaded.

## 9. Locally-modified flag (future; describe only — DO NOT IMPLEMENT)

Problem: in-game edits (Terraform setshort/setlong/link/unlink, future
creator tools) change definition fields in the DB. A later re-import would
overwrite those edits. Conversely, some changes should win.

Design (to implement later):
- Each room (and optionally each list element) has `local_modified`: a set of
  definition field names changed in-game since the last import. Example:
  `local_modified: [long, exits]`. In-game edit code adds the field name; the
  importer is the only thing that clears it, and only with an explicit
  operator choice.
- 9.1 Default import behavior with the flag present: for fields in
  `local_modified`, DO NOT write; report `skipped (locally modified)` with a
  field-level diff of file vs DB values in the plan output.
- 9.2 Operator options per import run: `--respect-local` (default),
  `--force` (overwrite flagged fields and clear the flag), `--force-field
  <room>:<field>` (targeted), and `--adopt` (leave DB value but
  record file-hash so it no longer reports divergence — for when the edit
  is to be exported back to the file).
- 9.3 Export back: a future export command writes the DB's current
  definition fields to YAML, so in-game edits can be captured into the file
  and the flag cleared. (There is an `ExportCommand` in Creator commands
  today; its relation to this format is a follow-up question.)
- 9.4 Interim rule until implemented: with no flag, the file wins entirely.
  Importing over a world that has been edited in-game will lose those edits.
  The importer MUST therefore print a loud warning when the DB `source_hash`
  of a room differs from the hash of what the importer last wrote (it can
  detect a divergence even without the flag), and SHOULD require
  `--force` to proceed on such rooms. This is a cheap way to avoid the flag
  while still not destroying work silently.
- 9.5 Orphans: a room in the DB whose `source` is this file but whose key is
  no longer in the file. Never deleted by import. Reported in the plan.
  Later, an explicit `--prune` could remove them if empty of players and
  items. Exits from other rooms still pointing at an orphan are reported as
  dangling references.
- Bookkeeping fields to support this: `source` (area prefix / file id that
  owns the room, set on insert and checked in phase 1.7) and `source_hash`
  (hash of the resolved definition last written).

## 10. Area / X / Y / Z

Fields on a room (definition): `area` (string, the area prefix), `x`, `y`,
`z` (integers). Neither exists on `Room` today; they are proposed.

- `area` is set from the file's `area.prefix` for every room in the file. It
  is not written per room in the YAML.
- Coordinates are optional. In YAML: `coords: {x: .., y: .., z: ..}`, with
  `z` defaulting from `area.defaults.coords.z`, otherwise absent. A room with
  no coordinates stores none (null) rather than 0, so "unplaced" is
  distinguishable from the origin.
- Coordinates are per-area (local grid); not global. The pair (area, x, y, z)
  SHOULD be unique among placed rooms in an area; a duplicate is a
  validation warning, not an error (intentional overlays, e.g. a maze).
- Convention (not enforced): +x east, +y north, +z up. An optional importer
  check may warn when a compass exit's destination coordinates disagree
  with the exit direction.
- Purpose: mapping/minimap, generators placing rooms, web editor layout. Exits
  remain the only movement truth; coordinates never create movement.

## 11. Text normalization

- `short`: single line, trimmed. No trailing period requirement.
- `long`: YAML block scalars (`|` or `>`) allowed. The importer trims
  trailing whitespace on each line and the whole value, converts line endings
  to `\n`, and stores the result. Rendering (wrapping, `\r\n` for telnet) is
  not the importer's concern.
- Formatting markup such as `%^GREEN%^` is passed through untouched.

## 12. Generator output contract

Procedural and tool generators (maze builders, dungeon makers, converters
from other MUD formats) MUST emit this same YAML format, and nothing else:
- They produce an area file (section 4) and never write to MongoDB directly.
  The importer is the only writer of authored content.
- Output must pass phase 1 validation unmodified. A generator SHOULD run the
  validator on its own output.
- Deterministic and stable: the same input and seed give byte-identical
  output, and local keys are derived from stable inputs (not random or
  positional counters that shift when one room is added), so re-generation
  produces small diffs and idempotent upserts. Randomness is seeded; seed
  recorded in `x-generator` metadata.
- Generated areas use their own prefix, so hand-written files and generated
  files never collide (phase 1.7 will catch it if they do).
- Generated files are authoritative and regenerable: do not hand-edit them. If
  hand-edits are wanted, copy to a new hand-authored area.
- A generator MAY include `x-generator: {name, version, seed}` under `area`.
- Coordinates SHOULD be emitted by generators (they know the layout).
- Terrain generators (ASCII maps with a library of fragments, feature templates and neighbour phrases) additionally emit
  `x-gen` provenance on each room (`map`, `terrain`, `seed`, `libVersion`) and on each generated feature (`templateId`,
  `templateVersion`). The parser and importer must read and store these (today `x-` keys are skipped and `x-generator` is not stored).
  For rooms that carry `x-gen`, a map re-import REPLACES features, properties and behaviors instead of merging them (the merge rules
  of section 6.2 stay for hand-authored rooms). Regen and update of generated rooms go through the importer too. See
  [TERRAIN_GENERATORS.md](TERRAIN_GENERATORS.md) (proposed, not implemented).
  `x-gen.terrain` stays the PLAIN legend name (for example `grass`): the room's key prefix is its area, and the library terrain type is
  `<area>.<terrain>` (TERRAIN_GENERATORS.md section 18). Existing generated rooms need no change.

## 13. Future web backend

The web backend (admin/builder UI, future) uses the same upsert, not a second
write path:
- The backend edits rooms as structured data (the same schema), and calls
  the same validate/plan/apply code as the file importer, with the same
  field-level rules and the same state protection.
- A UI edit of a room is a one-room, one-field import: `source` becomes
  `web` (or the file's area when the file is the owner), and the locally-
  modified flag (section 9) applies exactly as for in-game edits.
- Web edits must be exportable back to YAML (9.3) so files stay the
  source of truth where used.
- Concurrency: the backend and the running MUD process both write rooms. Both
  MUST use the field-level `$set` path; neither may use whole-document
  replace on rooms. The MUD process must refresh or evict cached rooms on
  change (6.5), by polling a change marker or via change streams — decision
  deferred (open question).
- Authentication/authorization is out of scope.

## 14. Required follow-up work (separate tasks; not part of this spec task)

1. Change `Entity.Id` and `Exit.DestinationId` Bson representation from
   ObjectId to String; keep generated-ObjectId-string for unauthored rooms.
2. Add `Area`, `X`, `Y`, `Z`, `Class`/discriminator, `Source`, `SourceHash`
   to the Room model; initialize `Plurals` and null-guard
   `IsPluralMatchForString`.
3. Repository: field-level upsert, bulk id lookup, cache refresh/evict.
4. Behavior registry and `search` registration; property `id` and separated
   property state.
5. Importer (validate / plan / apply, `--dry-run`).
6. Locally-modified flag (section 9) and hooking Terraform and other
   creator edits to it.
7. Migrate `TowerOfAellioc_1` to data.

## 15. Open questions

1. Do we have replica-set Mongo available for transactions on apply, or do
   we accept validate-first plus idempotent re-run?
2. Cache coherence between a separate web process and the MUD process:
   change streams, polling a version field, or restart-only?
3. Should `reverse` be allowed to target other areas if both files agree? (Spec
   currently forbids it.)
4. Should miss messages for `search` be configurable (`miss_message`)?
5. Are items (InventoryItem templates) going to get their own keyed files? The
   `reward` is currently an inline template; a keyed item catalog would let
   rewards reference by key. Partly answered: item templates now exist as Mongo
   documents keyed `<area>.<local>` (specs/ITEM_TEMPLATES.md), not as files,
   and a search `reward` can reference one with `template:` (section 4.5).
   Whether they also get a file form, and whether features (or room items)
   can reference them, are still open.
6. Relationship of this format to the existing Creator `ExportCommand`.
7. Do creator edits that arrive via a future `local_modified` flag apply to
   feature/property elements as well as room-level fields? (Spec says
   optionally yes.)

## 16. Worked example

File: `tower_of_aellioc.yaml`. It uses all constructs, and reproduces the
TowerOfAellioc_1 search as data. Cross-area exit `to: town.gate` assumes the
area `town` is already imported (otherwise phase 1.5 reports it dangling).

```yaml
area:
  schema_version: 1
  prefix: tower_of_aellioc
  name: "Tower of Aellioc"
  description: "A lone wizard's tower on the edge of the Astral Centrum."
  defaults:
    coords:
      z: 0
  x-generator: null            # hand-authored

rooms:
  - key: entry
    short: "the entrance hall of the Tower of Aellioc"
    long: |
      Pale light spills through high windows onto a worn stone floor.
      A heavy oak table stands against the far wall, and a spiral
      stair winds upward into the tower.
    handles: [hall, entrance]
    adjectives: [entrance]
    coords: {x: 0, y: 0}
    exits:
      - dir: north
        to: study
        reverse: south
      - dir: up
        to: landing
        reverse: down
      - dir: out
        to: town.gate          # cross-area; no reverse allowed here
    features:
      - short: "a heavy oak table"
        long: "A heavy oak table, scarred by years of use. Something might be hidden on it."
        handles: [table]
        adjectives: [heavy, oak]
        plurals: [tables]
    properties:
      - behavior: search
        id: table_search
        params:
          target: table
          refresh_ms: 600000
          reward:
            short: "a really cool sword"
            long: "A sword that is really, truly cool."
            handles: [sword]
            adjectives: [cool]
            plurals: [swords]

  - key: study
    short: "a cluttered study"
    long: >
      Books lie in drifts on every surface. A narrow window overlooks
      the astral void.
    coords: {x: 0, y: 1}
    exits: []                  # south exit is created by 'reverse' on entry

  - key: landing
    short: "a drafty landing"
    long: "The spiral stair opens onto a small landing. The air is cold here."
    coords: {x: 0, y: 0, z: 1}
    exits: []                  # down exit is created by 'reverse' on entry
```

What an import of this file does, on a fresh DB: validates (all keys unique,
`study` and `landing` exist, `town.gate` exists in the DB, `search` is
registered), expands reverses (`study.south -> entry`, `landing.down ->
entry`), then inserts three rooms with `_id`s `tower_of_aellioc.entry`,
`tower_of_aellioc.study`, `tower_of_aellioc.landing`, all with `Items: []`.
On a second run it reports three `unchanged` rooms and performs no writes. If
a player has dropped a rope in `entry`, and `long` of `study` is edited in the
file, a re-import updates only `study.LongDescription` and `source_hash`;
the rope in `entry` and the search cooldown are untouched.
