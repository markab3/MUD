# World clock, day and night (card t_d74a4942)

Owner request (2026-12-16): an internal clock for the world, one real minute is one game hour, day and night, an outside flag on rooms,
night descriptions for rooms and features, and a message to players in outside rooms at sunrise and sunset. Light levels are a separate,
later request: nothing here adds a light level.

## 1. The clock (`MUD.Core/WorldClock.cs`)

- `World.WorldClock` is owned by the world and reads real time through the world's `IClock`, so tests control it.
- One real minute is one game hour; a game minute is one real second; a game day is 24 real minutes (1440 seconds).
- The game time is derived, not stored: seconds since the epoch (`WorldClock.Epoch`, 1970-01-01 00:00 UTC) modulo 1440, read as minute of day. Hour
  is 0 to 23, minute 0 to 59. Nothing is persisted, so it carries on across a restart and two processes on the same real time agree.
  The Unix epoch was chosen because it is fixed, zone free (`IClock.Now` is local time and is converted to UTC first, so no daylight saving
  shift moves the game time) and 1440 divides it cleanly into days. At the epoch it is hour 0.
- Sunrise is game hour 6 and sunset game hour 18 (`WorldClock.SunriseHour`, `SunsetHour`, the one place they are named). The owner gave no hours:
  these are chosen. Night is from sunset up to sunrise (hours 18 to 23 and 0 to 5): `IsNight`. Day is the rest.
- `ForTimeOfDay(day, night)` gives the night text at night when there is one, otherwise the day text. Every night description goes through it.

## 2. Sunrise and sunset

- `World.doHeartbeat` (every 2 s) calls `WorldClock.Poll()`, which returns the crossing that happened since the previous poll, or null.
  A crossing is returned once.
- Missed beats are not caught up. The first poll, a poll after more than `WorldClock.MaxAnnounceGap` (one game hour, 60 real seconds, chosen) since
  the previous one, and a poll after the clock went backwards only remember the time and return nothing. So after a pause or a stall nothing
  is announced, not even the crossing inside the gap, and never a burst.
- On a crossing every player whose current room has `Outside` true gets the room's own message or the default; players in other rooms get nothing.
  Defaults: `The sun slips below the horizon as the day ends.` and `The sun rises to the east and begins a new day.` (`Room.DefaultSunsetMessage`,
  `Room.DefaultSunriseMessage`). `Room.SunsetMessage` / `Room.SunriseMessage` replace them; null or empty means the default.
- The crossing is also raised as the event `world.sun` (`EventNames.SunCrossing`), After phase, no parties, payload `crossing` = `sunrise` or
  `sunset`. It has no hook name, so no behavior entry can intercept it (like the change events); observers (`EventDispatcher.AddObserver`) receive
  it. A behavior hook for it is future work.

## 3. Room fields (all definition fields, stored only when set)

| Field | Type | Area file key | Stored | Meaning |
| --- | --- | --- | --- | --- |
| `Outside` | bool, default false | `outside` | omitted when false | open to the sky: affected by day and night |
| `NightDescription` | text | `nightDescription` | omitted when null | the long description at night |
| `SunsetMessage`, `SunriseMessage` | text | `sunsetMessage`, `sunriseMessage` | omitted when null | own sun messages |

A `Feature` also has `NightDescription` (file key `nightDescription` in the feature, stored with the feature). Night descriptions follow the long
description rules (`RoomRules.CheckLong` is reused: required-ness aside, 4000 characters, no control characters except line feed and tab, normalised per
ROOM_FILES.md section 11). Empty means unset. The two sun messages follow the optional text rule (`RoomRules.CheckFeatureOptionalText`).

Looking: a room is shown with `NightDescription` instead of `LongDescription` at night when it has one; a feature is shown with its
`NightDescription` instead of its look text at night when it has one. This applies to every room with a night description, indoor or outside (the
card reads the owner's "rooms and features have a night description" that way). The room line of a feature is unchanged.

## 4. Where it is stored and edited

- Area files: ROOM_FILES.md section 4.6. The importer clears a stored value when the file no longer sets it; a room that never had it stays without
  the key. The exporter writes the keys only when set; import, export, import is stable.
- Admin API: ADMIN_API.md, "World clock fields". Website: WEB_BLAZOR.md, "Appendix: world clock fields on the room edit page".

## 5. Light (not built)

There is no light level in the code. `WorldClock.IsNight` and `Room.Outside` are what a light card can read to lower an outside room's effective
light at night. Nothing else is provided.

## 6. `time` command

`time` (`MUD.Core/Commands/Player/TimeCommand.cs`, default category; the card named `Commands/Default`, which does not exist: default commands live in
`Commands/Player`) tells the game hour and day or night: `It is 9:00 in the game, and it is day.`

## 7. Not verified

No real MongoDB, no running server, no real browser (the layout at 360px and the 44px targets are by the shared classes, as for the other fields). The
timing of the real heartbeat against the real clock was not watched; tests drive `World.doHeartbeat` with a fake clock.
