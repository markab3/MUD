# Room light level (card t_d61afc00)

Owner request (2026-12-16): rooms have a light level stored as a byte, 0 is complete darkness, 120 an average well-lit room. Below 30 the room is too
dark to see anything and the look returns "It is too dark here and you are unable to see anything." instead of the room description. Above 210 is too
bright, with a similar message. From the world clock request: night drops the light level of Outside rooms (specs/WORLD_CLOCK.md).

## 1. Stored level

| Where | Name | Default | Stored |
|---|---|---|---|
| `Room.Light` (byte) | `Light` in Mongo | 120 | omitted when 120 (`BsonDefaultValue`, `BsonIgnoreIfDefault`); a stored room without it loads as 120 |
| Area YAML | `light` | 120 | exporter writes it only when not 120 |
| Admin API | `RoomDetail.light` (17), `RoomEditRequest.optional light` (19) | 120 | see specs/ADMIN_API.md |
| Room edit page | `Light level` number field `#re-light` | 120 | see specs/WEB_BLAZOR.md |

It is a definition field (`ApplyDefinition` copies it; the importer lists it in `DefinitionFields`). A file that no longer has `light` puts a stored room
back to 120 (the stored value is written as 120, as for `Outside`); a room that never had it is not given the key. Validation, everywhere: a whole number
from 0 to 255. In a file: `'light' must be a whole number from 0 to 255.` (`-1`, `256`, `1.5`, `bright` are refused). Through the admin API and the
page: `Light level must be a whole number from 0 to 255.`

## 2. Effective light (`Room.EffectiveLight(WorldClock)`)

The stored level; for an Outside room at night the stored level lowered by `Room.NightLightDrop`, not below 0. An indoor room ignores the clock. A null
clock counts as day. `NightLightDrop` is 100 (CHOSEN by the card; the owner gave no amount), defined once on `Room`. With the average 120 an Outside room
is 20 at night, which is too dark.

## 3. Seeing (`Room.Examine`)

`Room.Examine(examiner)` is the one place that decides. The look command, the room shown on entering or moving (`Living.CommitMove`) and the room shown
to an admin who teleports a player all call it, so none has its own copy. With effective light below `Room.TooDarkBelow` (30) it returns exactly
`It is too dark here and you are unable to see anything.`; above `Room.TooBrightAbove` (210) it returns `It is too bright here and you are unable to see
anything.` (text CHOSEN by the card). So 29 and 211 are hidden, 30 and 210 are seen.

OWNER ANSWER (2026-12-17): in either case ONLY that sentence is shown: no room name line, no description, no exits, no other livings, no items. The same
single check hides all of it. Looking at a feature, item or living by name (`look window`) is not changed by this card.

Immortals (creator, admin) are treated like everyone else: no exception (owner answer 2026-12-17, "leave as is for now").

## 4. Tests

`MUD.Tests/RoomLightTests.cs` (thresholds 0, 29, 30, 120, 210, 211, 255; everything hidden; outside room day versus night with a fake clock; floor at 0;
indoor room at night; look and entry texts; YAML import, refusal, export and re-import; Mongo document and old rooms; `ApplyDefinition`),
`AdminApiTests` (record, update with audit row, refusal at -1 and 256, create), `RoomEditPresenterTests` (load, send, empty field, old draft) and
`RoomEdit_RendersTheLightLevelNumberFieldWithItsHint_ShowingTheStoredValue`.

## 5. Not verified

No real MongoDB, no running server, no real browser (360px layout and 44px targets rely on the shared `.mud-field` and `.mud-hint` classes).
